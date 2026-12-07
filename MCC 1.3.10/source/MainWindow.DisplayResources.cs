using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private async Task<DisplayResourcesStatus> DisplayResourceCall(string path,uint connection,byte[] body,int timeout,byte acceptedStatus=0,byte[] themeWindow=null,bool retryBusy=true)
        {
            var controller=serviceTransport.Controller;
            // Retry only an explicit BUSY rejection, at most ten attempts for
            // this requested command. An uncertain transfer is never replayed.
            for(int attempt=0;;attempt++){
                if(closing)throw new OperationCanceledException("ПО закрыто.");
                var completion=new TaskCompletionSource<DisplayResourcesStatus>();
                if(!controller.DisplayResourcesRequest(path,connection,body,delegate(DisplayResourcesStatus status){completion.TrySetResult(status);},themeWindow))throw new IOException("Канал ресурсов дисплея KD недоступен.");
                using(var timer=new CancellationTokenSource()){
                    var first=await Task.WhenAny(completion.Task,Task.Delay(timeout,timer.Token));
                    timer.Cancel();
                    if(first!=completion.Task){
                        controller.DisplayResourcesTimedOut(path,connection);
                        throw new IOException(controller.Error(path)??"Истекло ожидание установки ресурсов дисплея KD.");
                    }
                }
                if(closing)throw new OperationCanceledException("ПО закрыто.");
                var result=await completion.Task;
                if(result.Status==4&&retryBusy&&attempt<9){await Task.Delay(100);continue;}
                if(result.Error!=null&&(acceptedStatus==0||result.Status!=acceptedStatus))throw new IOException(result.Error);
                return result;
            }
        }
        private static void DisplayResourceReceipt(DisplayResourcesStatus state,uint crc,uint total,uint revision,bool complete)
        {
            if(state==null||state.Error!=null||state.Crc!=crc||state.Total!=total||state.Revision!=revision||complete&&!state.Ready)
                throw new IOException("KD не подтвердила целостность ресурсов дисплея.");
        }
        private static void ValidateLcdSystemResource(byte[] blob,DisplayResourcesStatus expected)
        {
            if(blob==null||expected==null||expected.Total<33||expected.Total>4056||
                blob.Length!=expected.Total||Wire.Crc(blob,blob.Length)!=expected.Crc||
                Wire.U32(blob,0)!=0x31524c4du||Wire.U32(blob,4)!=0x00200001u||
                Wire.U32(blob,8)!=KdFirmwareImage.BoardId||Wire.U32(blob,12)!=expected.Revision||
                Wire.U32(blob,16)!=(uint)blob.Length-32u||Wire.U32(blob,24)!=0||Wire.U32(blob,28)!=0)
                throw new InvalidDataException("Комплект системных надписей не соответствует запросу KD.");
            byte[] pixels=new byte[blob.Length-32];Buffer.BlockCopy(blob,32,pixels,0,pixels.Length);
            if(Wire.Crc(pixels,pixels.Length)!=Wire.U32(blob,20))
                throw new InvalidDataException("Неверная контрольная сумма системных надписей KD.");
        }
        private byte[] FindLcdSystemResource(DisplayResourcesStatus expected)
        {
            // Match the exact content requested by KD. Neither the application
            // version nor a guessed firmware filename selects a resource.
            if(firmwareKd!=null&&firmwareKd.HasDisplayResources){
                byte[] selected=firmwareKd.DisplayResourcesSnapshot();
                if(selected.Length==expected.Total&&Wire.Crc(selected,selected.Length)==expected.Crc){
                    ValidateLcdSystemResource(selected,expected);return selected;
                }
            }
            string resources=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Resources");
            string catalog=Path.Combine(resources,"LcdSystemResources");
            string path=Path.Combine(catalog,expected.Crc.ToString("X8")+"-"+expected.Total+".bin");
            try{
                foreach(string part in new[]{resources,catalog,path})
                    if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)
                        throw new InvalidDataException("Папка системных надписей KD не должна быть ссылкой.");
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(stream.Length!=expected.Total||stream.Length<33||stream.Length>4056)
                        throw new InvalidDataException("Неверный размер системных надписей KD.");
                    byte[] blob=new byte[(int)stream.Length];int used=0;
                    while(used<blob.Length){int count=stream.Read(blob,used,blob.Length-used);if(count==0)throw new EndOfStreamException();used+=count;}
                    if(stream.ReadByte()!=-1)throw new InvalidDataException("Размер системных надписей изменился.");
                    ValidateLcdSystemResource(blob,expected);return blob;
                }
            }catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
            throw new IOException("В комплекте ПО отсутствуют системные надписи, запрошенные KD. Выберите соответствующий образ .md в настройках и повторите применение темы. Прошивать повторно не требуется.");
        }
        private async Task UploadLcdSystemResource(string path,uint connection,byte[] blob,
                                                   DisplayResourcesStatus expected,Func<string,Task> progress)
        {
            ValidateLcdSystemResource(blob,expected);
            var controller=serviceTransport.Controller;bool begun=false,committed=false;Exception failure=null;
            try{
                byte[] begin=new byte[12];begin[0]=1;begin[1]=1;
                Wire.Put(begin,4,expected.Crc);Wire.Put(begin,8,expected.Total);
                begun=true;
                DisplayResourceReceipt(await DisplayResourceCall(path,connection,begin,120000),expected.Crc,expected.Total,expected.Revision,false);
                int lastProgress=-1;
                for(int offset=0;offset<blob.Length;){
                    if(closing)throw new OperationCanceledException("ПО закрыто.");
                    int count=Math.Min(26,blob.Length-offset);byte[] chunk=new byte[6+count];
                    chunk[0]=1;chunk[1]=2;chunk[2]=(byte)offset;chunk[3]=(byte)(offset>>8);chunk[4]=(byte)count;
                    Buffer.BlockCopy(blob,offset,chunk,6,count);
                    DisplayResourceReceipt(await DisplayResourceCall(path,connection,chunk,10000),expected.Crc,expected.Total,expected.Revision,false);
                    offset+=count;int percent=offset*100/blob.Length;
                    if(percent!=lastProgress){lastProgress=percent;if(progress!=null)await progress("Установка системных надписей KD: "+percent+"%.");}
                }
                DisplayResourceReceipt(await DisplayResourceCall(path,connection,new byte[]{1,3,0,0},120000),expected.Crc,expected.Total,expected.Revision,true);
                committed=true;
            }catch(Exception ex){failure=ex;}
            if(begun&&!committed&&!closing&&controller.Connection(path)==connection&&controller.Error(path)==null){
                try{await DisplayResourceCall(path,connection,new byte[]{1,4,0,0},5000);}catch(Exception){}
            }
            if(failure!=null)throw failure;
        }
        private async Task<DisplayResourcesStatus> WaitForSettledLcdResources(string path,uint connection)
        {
            var current=await DisplayResourceCall(path,connection,new byte[]{1,0,0,0},5000);
            for(int attempt=0;current.Pending&&attempt<120;++attempt){
                await Task.Delay(100);
                current=await DisplayResourceCall(path,connection,new byte[]{1,0,0,0},5000);
            }
            return current;
        }
        // The caller owns an op39 session. It must release that session before
        // acquiring op40; resource writes never run inside a theme transaction.
        private async Task EnsureStoreThemeResources(string path,uint connection,int requestId)
        {
            var current=await WaitForSettledLcdResources(path,connection);
            if(current.Pending)throw new IOException("KD ещё устанавливает системные надписи. Повторите применение темы после завершения.");
            if(current.Ready)return;
            byte[] blob=FindLcdSystemResource(current);
            await UploadLcdSystemResource(path,connection,blob,current,
                delegate(string message){return ReportStoreTheme(requestId,false,true,message,0);});
        }
        private async Task InstallStockBetaResources(KdFirmwareImage image)
        {
            if(image==null||!image.IsStockBeta||!image.HasDisplayResources)throw new InvalidDataException("В образе отсутствуют ресурсы дисплея KD.");
            string path=firmwareUserPath;uint connection=firmwareUserConnection;var transport=serviceTransport;
            if(closing||path==null||transport==null||transport.Controller.Connection(path)!=connection)throw new IOException("Подтверждённый канал установки ресурсов KD недоступен.");
            firmwareGraphicsBusy=true;bool acquired=false,legacyPaused=false;
            try{
                legacyPaused=true;await PauseLegacyLcdForDisplay();
                if(!transport.Controller.BeginDisplayResources(path,connection))throw new IOException("Подтверждённый канал установки ресурсов KD недоступен.");
                acquired=true;
                byte[] blob=image.DisplayResourcesSnapshot();uint crc=Wire.Crc(blob,blob.Length),total=(uint)blob.Length;
                firmwareMessage="Проверка ресурсов дисплея KD.";await PublishFirmware();
                var current=await WaitForSettledLcdResources(path,connection);
                DisplayResourceReceipt(current,crc,total,image.StockBetaRevision,false);
                if(current.Ready)return;
                if(current.Pending)throw new IOException("KD ещё выполняет предыдущую установку ресурсов. Повторите операцию после её завершения.");
                await UploadLcdSystemResource(path,connection,blob,current,delegate(string message){firmwareMessage=message;return PublishFirmware();});
            }finally{
                if(acquired)transport.Controller.EndDisplayResources(path,connection);
                firmwareGraphicsBusy=false;
                if(legacyPaused)ResumeLegacyLcdAfterDisplay();
                PublishService();
            }
        }
    }
}
