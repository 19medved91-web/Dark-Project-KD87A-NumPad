using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private async Task PublishSystemSettings(int id,uint connection,string status,string message,
            bool? supported,KdSystemSettings state)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeSystemSettings&&window.__nativeSystemSettings("+
                Program.Json.Serialize(new{requestId=id,connection,status,message,supported,
                    os=state==null?null:state.Os,winLock=state==null?(bool?)null:state.WinLock})+")");}
            catch(Exception){}
        }

        private async Task<KdSystemSettings> SystemSettingsCall(string path,uint connection,byte[] body)
        {
            var controller=serviceTransport.Controller;var completed=new TaskCompletionSource<KdRemapReply>();
            if(!controller.KeyRemapRequest(path,connection,41,body,reply=>completed.TrySetResult(reply)))
                throw new IOException("Канал настройки системы KD занят или изменился.");
            using(var timeout=new CancellationTokenSource()){
                try{
                    var first=await Task.WhenAny(completed.Task,Task.Delay(15000,timeout.Token));
                    if(first!=completed.Task&&!completed.Task.IsCompleted){
                        controller.KeyRemapTimedOut(path,connection);
                        throw new TimeoutException("KD не подтвердила системную настройку вовремя.");
                    }
                }finally{timeout.Cancel();}
            }
            var result=await completed.Task;
            if(result.Error!=null)throw new IOException(result.Error);
            if(controller.Connection(path)!=connection)throw new IOException("Подключение KD изменилось.");
            var state=KdSystemSettings.Decode(result.Packet);
            controller.ObserveSystemSettings(path,connection,result.Packet);
            return state;
        }

        private async Task SystemSettingsFromUi(Dictionary<string,object> message)
        {
            object raw;int id=message.TryGetValue("requestId",out raw)&&raw is int?(int)raw:0;
            if(id<1||closing||Program.TestMode||Program.OfflineUi)return;
            string path=null,error=null,action=null;uint connection=0,requested=0;
            bool owned=false,ownsBusy=false;bool? supported=null;KdSystemSettings actual=null;
            byte[] body=new byte[]{1,0,0,0};
            try{
                // Echo the request scope even for failures before a lease is
                // acquired, so the matching UI operation always terminates.
                requested=NumRgbUint(message,"connection",false);
                if(requested==0)throw new IOException("Подключение KD ещё не подтверждено.");
                if(!message.TryGetValue("action",out raw)||!(raw is string))throw new InvalidDataException("Неизвестная системная настройка.");
                action=(string)raw;
                if(action=="set"){
                    if(!message.TryGetValue("field",out raw)||!(raw is string))throw new InvalidDataException("Не выбрана системная настройка.");
                    string field=(string)raw;object value;
                    if(!message.TryGetValue("value",out value))throw new InvalidDataException("Не задано значение системной настройки.");
                    if(field=="os"&&value is string&&((string)value=="Windows"||(string)value=="macOS")){
                        body[1]=1;body[2]=(byte)((string)value=="macOS"?1:0);
                    }else if(field=="winLock"&&value is bool){body[1]=2;body[3]=(byte)((bool)value?1:0);}
                    else throw new InvalidDataException("Недопустимая системная настройка.");
                }else if(action!="read")throw new InvalidDataException("Неизвестная операция системной настройки.");
                if(FirmwareBusy||lightingOperation!=null||serviceTransport==null||serviceDiscovery==null)
                    throw new IOException("Дождитесь завершения операции с устройством.");
                int count=0;foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){path=entry.Path;count++;}
                if(count!=1)throw new IOException("Для настройки системы подключите одну KD87A.");
                var controller=serviceTransport.Controller;connection=controller.Connection(path);
                if(connection==0||requested!=connection)throw new IOException("Подключение KD ещё не подтверждено или изменилось.");
                // Reuse the current endpoint owner. No second HID handle or
                // continuous read/polling loop is introduced for these controls.
                kdKeyRemapBusy=true;ownsBusy=true;
                await PublishSystemSettings(id,requested,"pending","Ожидание подтверждения KD…",null,null);
                PublishService();
                for(int attempt=0;!controller.BeginKeyRemap(path,connection);attempt++){
                    if(attempt>=100||closing||controller.Connection(path)!=connection)
                        throw new IOException("Канал KD занят. Повторите настройку после завершения текущей операции.");
                    await Task.Delay(25);
                }
                owned=true;
                actual=await SystemSettingsCall(path,connection,body);supported=true;
                if(action=="set"){
                    // Confirm the effective state with an independent read;
                    // do not store a local preference as a device result.
                    actual=await SystemSettingsCall(path,connection,new byte[]{1,0,0,0});
                    if(body[1]==1&&actual.Os!=(body[2]==0?"Windows":"macOS")||
                        body[1]==2&&actual.WinLock!=(body[3]!=0))
                        throw new IOException("Состояние KD изменилось до подтверждения настройки.");
                }
            }
            catch(NotSupportedException ex){supported=false;error=ex.Message;}
            catch(Exception ex){error=ex.Message;}
            finally{
                if(owned&&serviceTransport!=null)serviceTransport.Controller.EndKeyRemap(path,connection);
                if(ownsBusy)kdKeyRemapBusy=false;
            }
            await PublishSystemSettings(id,requested,error==null?"ok":"error",error??
                (action=="read"?"Системные настройки KD прочитаны.":"Настройка применена на KD."),supported,actual);
            if(ownsBusy)PublishService();
        }
    }
}
