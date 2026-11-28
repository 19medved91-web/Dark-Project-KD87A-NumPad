using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private CancellationTokenSource mediaCancel;
        private async void PublishMedia(int id,string state,string message,int progress,KdMediaStatus status=null)
        {
            if(closing||IsDisposed||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeMediaResult&&window.__nativeMediaResult("+Program.Json.Serialize(
                new{requestId=id,status=state,message=message,progress=progress,power=status==null?(bool?)null:(status.Flags&2)!=0})+")");}catch(Exception){}
        }
        private async Task<KdMediaStatus> MediaCall(string path,uint connection,byte[] body,int timeout=15000)
        {
            var transport=serviceTransport;if(transport==null)throw new IOException("Канал KD отключён.");
            var result=new TaskCompletionSource<KdMediaStatus>();
            if(!transport.Controller.MediaRequest(path,connection,body,delegate(KdMediaStatus status){result.TrySetResult(status);}))
                throw new IOException("Канал LCD занят или отключён.");
            if(await Task.WhenAny(result.Task,Task.Delay(timeout))!=result.Task){
                transport.Controller.MediaTimedOut(path,connection);throw new IOException("Клавиатура не завершила команду LCD.");
            }
            var value=await result.Task;if(value.Error!=null)throw new IOException(value.Error);return value;
        }
        private async void MediaFromUi(Dictionary<string,object> message)
        {
            object raw;string action=message.TryGetValue("action",out raw)?raw as string:null;
            int id=message.TryGetValue("requestId",out raw)&&raw is int?(int)raw:0;
            if(id<1)return;
            if(action!="refresh"&&action!="power"){PublishMedia(id,"error","Неизвестная команда LCD.",0);return;}
            if(Program.TestMode||closing||FirmwareBusy||serviceTransport==null||serviceDiscovery==null||KdFirmwareRecovery.Pending(Program.DataRoot)){
                PublishMedia(id,"error","Клавиатура занята или недоступна.",0);return;
            }
            uint requested=0;
            if(message.TryGetValue("connection",out raw)&&(raw is int||raw is long)){
                long token=Convert.ToInt64(raw);if(token>0&&token<=uint.MaxValue)requested=(uint)token;
            }
            string path=null;
            foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1&&serviceTransport.Controller.Connection(entry.Path)!=0){
                if(path!=null){PublishMedia(id,"error","Подключено несколько KD.",0);return;}path=entry.Path;
            }
            uint connection=path==null?0:serviceTransport.Controller.Connection(path);
            if(path==null||requested==0||requested!=connection||!serviceTransport.Controller.MediaSupported(path)){
                PublishMedia(id,"error","LCD недоступен на этом подключении.",0);return;
            }
            var cancellation=new CancellationTokenSource();mediaCancel=cancellation;bool leased=false;
            try{
                bool power=message.TryGetValue("enabled",out raw)&&raw is bool&&(bool)raw;
                if(action=="power"&&!(raw is bool))throw new InvalidDataException("Неверная команда питания LCD.");
                cancellation.Token.ThrowIfCancellationRequested();
                if(!serviceTransport.Controller.BeginMedia(path,connection))throw new IOException("Дождитесь завершения текущей операции KD.");
                leased=true;
                var status=await MediaCall(path,connection,action=="power"?new byte[]{7,(byte)(power?1:0)}:new byte[]{0});
                cancellation.Token.ThrowIfCancellationRequested();
                if(action=="power"&&((status.Flags&2)!=0)!=power)throw new IOException("KD не подтвердил питание дисплея.");
                PublishMedia(id,"done","Состояние дисплея получено.",100,status);
            }
            catch(Exception ex){
                PublishMedia(id,ex is OperationCanceledException?"cancelled":"error",
                    ex is OperationCanceledException?"Операция отменена.":ex.Message,0);
            }
            finally{
                if(leased)serviceTransport.Controller.EndMedia(path,connection);
                if(mediaCancel==cancellation)mediaCancel=null;cancellation.Dispose();
                if(path!=null&&serviceTransport.Controller.Error(path)!=null)RecoverKdConnection(path,connection);
                PublishService();
            }
        }
    }
}
