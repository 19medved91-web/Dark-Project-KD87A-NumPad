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
        private bool kdKeyRemapBusy;
        private KdKeyRemapState kdKeyRemapActual;
        private string kdKeyRemapPath;
        private uint kdKeyRemapConnection;
        private async Task PublishKdKeyRemap(int id,string operation,bool ok,bool pending,string error,uint connection,KdKeyRemapState state)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeKdKeyRemapState&&window.__nativeKdKeyRemapState("+
                Program.Json.Serialize(new{requestId=id,operation,ok,pending,error,connection,state})+")");}catch(Exception){}
        }
        private async Task<byte[]> KdKeyRemapCall(string path,uint connection,byte operation,byte[] body)
        {
            var controller=serviceTransport.Controller;var completed=new TaskCompletionSource<KdRemapReply>();
            if(!controller.KeyRemapRequest(path,connection,operation,body,reply=>completed.TrySetResult(reply)))
                throw new IOException("Канал настройки клавиш KD87A занят или изменился.");
            using(var timeout=new CancellationTokenSource()){
                try{
                    var first=await Task.WhenAny(completed.Task,Task.Delay(15000,timeout.Token));
                    if(first!=completed.Task&&!completed.Task.IsCompleted){
                        controller.KeyRemapTimedOut(path,connection);throw new TimeoutException("KD87A не подтвердила настройку клавиш вовремя.");
                    }
                }finally{timeout.Cancel();}
            }
            var result=await completed.Task;
            if(result.GameReceiptLost)throw new GameUploadProtocol.ReceiptLostException(result.Error);
            if(result.Error!=null)throw new IOException(result.Error);
            if(controller.Connection(path)!=connection||result.Packet==null)
                throw new IOException("Подключение KD87A изменилось.");
            return result.Packet;
        }
        private static void KdKeyRemapAccepted(byte[] packet)
        {
            if(packet[28]!=0)throw new IOException(packet[28]==4?
                "Отпустите клавиши KD87A и дождитесь завершения сохранения других настроек.":
                packet[28]==3||packet[28]==8?"Назначения KD87A изменились. Прочитайте их заново.":
                "KD87A отклонила настройку клавиш: "+packet[28]+".");
        }
        private async Task<KdKeyRemapState> ReadKdKeyRemap(string path,uint connection)
        {
            var query=new byte[4];Wire.Put(query,0,0x103);
            string epoch=serviceTransport.Controller.KeyRemapEpoch(path);
            byte[] meta=await KdKeyRemapCall(path,connection,11,query);
            if(epoch==null||epoch!=serviceTransport.Controller.KeyRemapEpoch(path))throw new IOException("Сеанс KD87A изменился.");
            if(meta[28]==1||meta[28]==6||meta[28]==0&&meta[29]!=3)
                return new KdKeyRemapState{Supported=false,Epoch=epoch,
                    Message="Установленная прошивка KD87A не поддерживает переназначение обычных клавиш."};
            KdKeyRemapAccepted(meta);
            if(meta[7]!=32||meta[29]!=3||meta[30]!=88||meta[31]!=1||Wire.U32(meta,32)!=KdKeyMap.Id||
                Wire.U32(meta,36)!=96||Wire.U32(meta,40)==0||meta[52]!=1||meta[53]!=0||meta[54]!=2)
                throw new InvalidDataException("KD87A не подтвердила формат и сохранение назначений.");
            for(int at=44;at<52;at++)if(meta[at]!=0)throw new InvalidDataException("Неизвестное расширение назначений KD87A.");
            for(int at=55;at<60;at++)if(meta[at]!=0)throw new InvalidDataException("Неизвестное расширение назначений KD87A.");
            uint revision=Wire.U32(meta,40);var data=new byte[96];
            for(int offset=0;offset<data.Length;){
                var body=new byte[8];Wire.Put(body,0,0x103);Wire.Put(body,4,(uint)offset);
                byte[] packet=await KdKeyRemapCall(path,connection,19,body);KdKeyRemapAccepted(packet);
                int count=Math.Min(20,data.Length-offset);
                if(packet[7]!=12+count||packet[29]!=3||packet[30]!=0||packet[31]!=0||
                    Wire.U32(packet,32)!=revision||Wire.U32(packet,36)!=(uint)offset)
                    throw new InvalidDataException("Назначения KD87A изменились во время чтения.");
                Array.Copy(packet,40,data,offset,count);offset+=count;
            }
            if(epoch!=serviceTransport.Controller.KeyRemapEpoch(path))throw new IOException("Сеанс KD87A изменился.");
            bool extended;
            byte[] map=KdKeyRemapState.Decode(data,out extended);
            return new KdKeyRemapState{Supported=true,ExtendedTargets=extended,Epoch=epoch,Revision=revision,Map=map};
        }
        private async Task KdKeyRemapFromUi(Dictionary<string,object> message,string operation)
        {
            object raw;int id=message.TryGetValue("requestId",out raw)&&raw is int?(int)raw:0;
            if(id<1||closing||Program.TestMode)return;
            string path=null,error=null;uint connection=0;bool ownsBusy=false,owned=false,started=false,committing=false;
            KdKeyRemapState result=null;byte[] desired=null;string expectedEpoch=null;uint expectedRevision=0;
            bool expectedExtended=false;
            try{
                if(FirmwareBusy||lightingOperation!=null||serviceTransport==null||serviceDiscovery==null)
                    throw new IOException("Дождитесь завершения операции с устройством.");
                int count=0;foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){path=entry.Path;count++;}
                if(count!=1)throw new IOException("Для настройки подключите одну KD87A.");
                var controller=serviceTransport.Controller;connection=controller.Connection(path);
                if(connection==0)throw new IOException("KD87A ещё не подтвердила подключение.");
                if(operation=="write"){
                    uint wantedConnection=NumRgbUint(message,"connection",false);
                    expectedRevision=NumRgbUint(message,"revision",false);
                    if(!message.TryGetValue("epoch",out raw)||!(raw is string))throw new InvalidDataException("Неизвестный сеанс назначений KD87A.");
                    expectedEpoch=(string)raw;desired=NumRgbByteList(message,"map",88,0,255);
                    if(wantedConnection!=connection||kdKeyRemapConnection!=connection||kdKeyRemapPath!=path||
                        kdKeyRemapActual==null||!kdKeyRemapActual.Supported||kdKeyRemapActual.Epoch!=expectedEpoch||kdKeyRemapActual.Revision!=expectedRevision)
                        throw new IOException("Прочитайте актуальные назначения KD87A перед изменением.");
                    expectedExtended=kdKeyRemapActual.ExtendedTargets;
                    KdKeyRemapState.Validate(desired,expectedExtended);
                }else if(operation!="read")throw new InvalidDataException("Неизвестная операция назначения KD87A.");
                kdKeyRemapBusy=true;ownsBusy=true;PublishService();
                for(int attempt=0;!controller.BeginKeyRemap(path,connection);attempt++){
                    if(attempt>=100||closing||controller.Connection(path)!=connection)
                        throw new IOException("Канал KD87A занят. Повторите настройку после завершения текущей операции.");
                    await Task.Delay(50);
                }
                owned=true;
                var previous=kdKeyRemapPath==path&&kdKeyRemapConnection==connection&&
                    kdKeyRemapActual!=null&&kdKeyRemapActual.Epoch==controller.KeyRemapEpoch(path)?kdKeyRemapActual:null;
                await PublishKdKeyRemap(id,operation,true,true,null,connection,previous);
                result=await ReadKdKeyRemap(path,connection);
                if(operation=="write"){
                    if(!result.Supported)throw new NotSupportedException(result.Message);
                    if(result.Epoch!=expectedEpoch||result.Revision!=expectedRevision||result.ExtendedTargets!=expectedExtended)
                        throw new IOException("Назначения KD87A изменились. Прочитайте их заново.");
                    if(!KdKeyRemapState.Same(result.Map,desired)){
                        // The existing MVE2 stream carries the durable final
                        // receipt. Check it before BEGIN, never after mutation.
                        if(!controller.CanConfirmKeyRemapSave(path,connection))
                            throw new IOException("Канал подтверждения сохранения KD87A ещё не готов. Повторите применение после подключения.");
                        byte[] data=KdKeyRemapState.Object(desired,expectedExtended);var begin=new byte[20];
                        Wire.Put(begin,0,0x103);Wire.Put(begin,4,KdKeyMap.Id);Wire.Put(begin,8,(uint)data.Length);
                        Wire.Put(begin,12,Wire.Crc(data,data.Length));Wire.Put(begin,16,expectedRevision);
                        started=true;byte[] ack=await KdKeyRemapCall(path,connection,16,begin);KdKeyRemapAccepted(ack);
                        if(ack[7]!=5)throw new InvalidDataException("KD87A не подтвердила начало записи назначений.");
                        for(int offset=0;offset<data.Length;){
                            int amount=Math.Min(28,data.Length-offset);var chunk=new byte[4+amount];Wire.Put(chunk,0,(uint)offset);Array.Copy(data,offset,chunk,4,amount);
                            ack=await KdKeyRemapCall(path,connection,17,chunk);KdKeyRemapAccepted(ack);
                            if(ack[7]!=5)throw new InvalidDataException("KD87A не подтвердила блок назначений.");offset+=amount;
                        }
                        committing=true;ack=await KdKeyRemapCall(path,connection,18,new byte[0]);
                        if(ack[28]!=0)committing=false;KdKeyRemapAccepted(ack);started=false;
                        uint revision=Wire.U32(ack,32);
                        if(ack[7]!=16||ack[29]!=3||ack[30]!=0||ack[31]!=0||expectedRevision==uint.MaxValue||revision!=expectedRevision+1||
                            Wire.U32(ack,36)!=Wire.Crc(data,data.Length)||ack[40]!=2||ack[41]!=0||ack[42]!=0||ack[43]!=0)
                            throw new InvalidDataException("KD87A не подтвердила сохранение назначений.");
                        result=await ReadKdKeyRemap(path,connection);
                        if(!result.Supported||result.Epoch!=expectedEpoch||result.Revision!=revision||
                            result.ExtendedTargets!=expectedExtended||!KdKeyRemapState.Same(result.Map,desired))
                            throw new IOException("Сохранённые назначения KD87A отличаются от отправленных.");
                    }
                }
                kdKeyRemapActual=result;kdKeyRemapPath=path;kdKeyRemapConnection=connection;
            }catch(Exception ex){error=ex.Message;if(ownsBusy)kdKeyRemapActual=null;}
            if(owned&&serviceTransport!=null){
                if(started&&!committing&&!closing){try{await KdKeyRemapCall(path,connection,20,new byte[0]);}catch(Exception){}}
                serviceTransport.Controller.EndKeyRemap(path,connection);
            }
            if(ownsBusy)kdKeyRemapBusy=false;
            await PublishKdKeyRemap(id,operation,error==null,false,error,connection,result);
            if(!closing&&ownsBusy){PublishService();await PublishFirmware();}
        }
    }
}
