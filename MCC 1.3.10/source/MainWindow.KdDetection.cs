using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private sealed class KdDetection
        {
            internal readonly ulong UsbRevision;
            internal readonly TaskCompletionSource<bool> Completed=new TaskCompletionSource<bool>();
            internal bool Checking=true;
            internal KdUsbLocation Source;
            internal uint Connection;
            internal string Model="",Version="",Memory="",Message="Читаем данные KD87A…";
            internal KdDetection(ulong usbRevision){UsbRevision=usbRevision;}
        }

        private KdDetection kdDetection;
        private KdBootBinding kdDetectedBootBinding;
        private string kdDetectedBootModel;

        // Retain a proven USER model on this exact live handoff, never on a
        // subsequently recovered/direct ROM or on a port number alone.
        private void RememberKdModelForBoot(KdBootBinding binding,KdUsbLocation source,uint connection)
        {
            kdDetectedBootBinding=null;kdDetectedBootModel=null;
            var detected=kdDetection;
            if(binding==null||source==null||source.Rom||connection==0||detected==null||
                !CurrentKdDetection(detected)||detected.Checking||detected.Connection!=connection||
                !KdBootBinding.SameEndpoint(source,detected.Source)||
                (detected.Model!="GMS"&&detected.Model!="GAM"))return;
            kdDetectedBootBinding=binding;kdDetectedBootModel=detected.Model;
        }

        private bool CurrentKdDetection(KdDetection request)
        {return !closing&&request==kdDetection&&request.UsbRevision==firmwareUsbRevision;}

        private string ConnectedKdCatalogTarget()
        {
            var detected=kdDetection;
            if(closing||serviceSuspended||FirmwareBusy||firmwareBoot!=null||firmwareRecoveryRom!=null||
                detected==null||!CurrentKdDetection(detected)||detected.Checking||detected.Source==null||
                detected.Source.Rom||detected.Connection==0||serviceTransport==null)return null;
            string path=FirmwareKdEndpoint();
            if(path==null||!String.Equals(path,detected.Source.Path,StringComparison.OrdinalIgnoreCase)||
                serviceTransport.Controller.Connection(path)!=detected.Connection||
                !serviceTransport.Controller.Ready(path)||
                serviceTransport.Controller.CleanupRuntimeConfirmed(path,detected.Connection))return null;
            // A known model can route the manual catalog even when its version
            // is unknown. Newer(...) separately requires a valid installed label.
            return detected.Model=="GAM"?"kd-gam":detected.Model=="GMS"?"kd-gms":null;
        }

        private async void ObserveKdDetection(IList<KdUsbLocation> rows,ulong revision)
        {
            if(closing||FirmwareBusy||firmwareBoot!=null||
                (kdDetection!=null&&kdDetection.UsbRevision==revision))return;
            await DetectKdRevision(rows,revision);
        }

        private async Task DetectKdFromUi()
        {
            if(Program.TestMode||closing)return;
            if(FirmwareBusy||firmwareBoot!=null||
                (kdDetection!=null&&CurrentKdDetection(kdDetection)&&kdDetection.Checking)){
                await PublishKdDetection();return;
            }
            await DetectKdRevision(null,firmwareUsbRevision,true);
        }

        // Called before the cleanup workflow reserves the device or enters BOOT.
        // The caller retains this result with the captured USER endpoint/token.
        // A ROM endpoint has no readable model; it requires an explicit choice.
        private async Task<string> DetectCleanupModel(KdUsbLocation source)
        {
            if(Program.TestMode||closing||FirmwareBusy||source==null||serviceTransport==null)
                return "";
            if(source.Rom){
                var binding=firmwareBoot;
                return binding!=null&&binding==kdDetectedBootBinding&&binding.Error==null&&!binding.Source.Rom&&
                    KdBootBinding.SameEndpoint(source,binding.Rom)&&binding.Source.SamePort(source)?kdDetectedBootModel??"":"";
            }
            if(firmwareBoot!=null)return "";
            var transport=serviceTransport;
            uint connection=transport.Controller.Connection(source.Path);
            ulong revision=firmwareUsbRevision;
            if(connection==0)return "";
            var pending=kdDetection;
            if(pending!=null&&CurrentKdDetection(pending)&&pending.Checking){
                // Let the already queued op46 finish before another detection
                // competes for the same connection.
                if(await Task.WhenAny(pending.Completed.Task,Task.Delay(12000))!=pending.Completed.Task)return "";
            }
            if(serviceTransport!=transport||closing||FirmwareBusy||firmwareBoot!=null||firmwareUsbRevision!=revision||
                transport.Controller.Connection(source.Path)!=connection)return "";
            if(kdDetection==null||!CurrentKdDetection(kdDetection)||kdDetection.Connection!=connection||
                !KdBootBinding.SameEndpoint(source,kdDetection.Source)||String.IsNullOrEmpty(kdDetection.Model))
                await DetectKdRevision(null,revision);
            var detected=kdDetection;
            if(serviceTransport!=transport||FirmwareBusy||firmwareBoot!=null||
                detected==null||!CurrentKdDetection(detected)||detected.Checking||
                detected.Connection!=connection||transport.Controller.Connection(source.Path)!=connection||
                !KdBootBinding.SameEndpoint(source,detected.Source))return "";
            return detected.Model;
        }

        private async Task DetectKdRevision(IList<KdUsbLocation> rows,ulong revision,bool requested=false)
        {
            var request=new KdDetection(revision);
            kdDetection=request;
            ObserveFirmwareUpdateVersions();
            try{
                await PublishKdDetection();
                if(rows==null)
                    rows=await Task.Run(delegate{return KdFirmwareDiscovery.Capture(firmwareHandles,true);});
                if(CurrentKdDetection(request))await ReadKdDetection(rows,request,requested);
            }catch(Exception ex){request.Model="";request.Message="Не удалось прочитать данные KD87A. "+ex.Message;}
            request.Checking=false;
            request.Completed.TrySetResult(true);
            if(CurrentKdDetection(request)){
                if((requested||request.Version!=firmwareCurrentVersion)&&request.Source!=null&&!serviceSuspended&&!FirmwareBusy&&firmwareBoot==null&&
                    (serviceTransport==null?0:serviceTransport.Controller.Connection(request.Source.Path))==request.Connection){
                    firmwareCurrentVersion=request.Version;
                    await PublishFirmware();
                }
                await PublishKdDetection();
                ObserveFirmwareUpdateVersions();
            }
        }

        private async Task ReadKdDetection(IList<KdUsbLocation> rows,KdDetection request,bool requested)
        {
            string path=KdBootBinding.SingleUserEndpoint(rows);
            if(path==null){
                request.Message=KdBootBinding.SingleRomEndpoint(rows)!=null?
                    "Для определения ревизии нужен рабочий режим KD87A.":
                    "Подключите одну KD87A в рабочем режиме.";
                return;
            }
            foreach(var row in rows){
                if(String.Equals(path,row.Path,StringComparison.OrdinalIgnoreCase))request.Source=row;
                if(row.Legacy)request.Model=LegacyLcd.ReadOnlyHid.KdModelFromProduct(row.Product);
            }
            request.Connection=serviceTransport==null?0:serviceTransport.Controller.Connection(path);
            request.Version=KdVersionFromSnapshot(rows,path);
            if(ReportKdCleanupIfConfirmed(path,request))return;
            if(request.Model.Length!=0){
                var reply=await ReadKdJedec(path,request);
                if(!CurrentKdDetection(request))return;
                // The HELLO/capability exchange may have finished while waiting for the channel.
                if(ReportKdCleanupIfConfirmed(path,request))return;
                if(reply==null||reply.Error!=null||reply.Pending)request.Memory="JEDEC недоступен";
                else{
                    request.Memory=String.Format(CultureInfo.InvariantCulture,"JEDEC {0:X2} {1:X2} {2:X2}",
                        reply.Manufacturer,reply.MemoryType,reply.Density);
                    if(reply.Manufacturer==0x85&&reply.MemoryType==0x20&&reply.Density==0x18)
                        request.Memory="PUYA PY25Q128HA · "+request.Memory;
                    if(reply.Density>=0x14&&reply.Density<=0x1f)
                        request.Memory+=" · "+((1UL<<reply.Density)>>20).ToString(CultureInfo.InvariantCulture)+" МиБ";
                }
            }
            if(requested||(request.Source.Legacy&&request.Version.StartsWith("USB0x",StringComparison.Ordinal))){
                var resources=await ReadKdVersionResources(path,request);
                if(!CurrentKdDetection(request))return;
                string liveVersion=KdVersionFromResources(resources);
                if(!String.IsNullOrEmpty(liveVersion)){
                    request.Version=liveVersion;
                    firmwareLiveVersionPath=path;
                    firmwareLiveVersionConnection=request.Connection;
                    firmwareLiveVersion=liveVersion;
                }
            }
            request.Message=String.IsNullOrEmpty(request.Model)?
                "Данных для определения ревизии недостаточно. Выберите GAM или GMS вручную.":
                "Определена ревизия KD87A "+request.Model+".";
            if(!String.IsNullOrEmpty(request.Version))request.Message+=" Версия прошивки: "+request.Version+".";
        }

        private bool ReportKdCleanupIfConfirmed(string path,KdDetection request)
        {
            if(serviceTransport==null||!serviceTransport.Controller.CleanupRuntimeConfirmed(path,request.Connection))return false;
            request.Model="";
            request.Version="Служебная очистка";
            request.Message="Запущен служебный образ очистки KD87A. Для выбора модели нужны данные основной прошивки или ручной выбор.";
            return true;
        }

        private static string KdVersionFromResources(DisplayResourcesStatus status)
        {
            if(status==null||status.Error!=null||status.Revision==0||status.Revision>UInt16.MaxValue)return "";
            // op39 returns the compiled MLR1 size and CRC, including its header.
            if(status.Revision==0x0128||status.Revision==0x0155){
                bool revision128=status.Revision==0x0128;
                if(status.Total==2411){
                    if(status.Crc==(revision128?0x78B25DC2u:0xA065F0DBu))return "stable 1.3";
                    bool knownBeta=revision128?status.Crc==0xA7560188u:status.Crc==0xF273A351u||status.Crc==0x3B89E55Au;
                    if(knownBeta)
                        return KdFirmwareImage.StockBetaVersion((ushort)status.Revision);
                }
                return "USB0x"+status.Revision.ToString("X4");
            }
            return KdFirmwareImage.StockBetaVersion((ushort)status.Revision);
        }

        private async Task<DisplayResourcesStatus> ReadKdVersionResources(string path,KdDetection request)
        {
            var transport=serviceTransport;
            uint connection=request.Connection;
            if(transport==null||connection==0||serviceSuspended||FirmwareBusy||firmwareBoot!=null)return null;
            var controller=transport.Controller;
            if(!controller.BeginDisplayResources(path,connection))return null;
            try{
                // op39 action 0 reads compiled revision/CRC/size only.
                var status=await DisplayResourceCall(path,connection,new byte[]{1,0,0,0},5000,retryBusy:false);
                if(!CurrentKdDetection(request)||serviceTransport!=transport||controller.Connection(path)!=connection||
                    serviceSuspended||FirmwareBusy||firmwareBoot!=null)return null;
                return status;
            }catch(IOException){return null;}
            catch(OperationCanceledException){return null;}
            finally{controller.EndDisplayResources(path,connection);}
        }

        private async Task<KdFlashIdentityReply> ReadKdJedec(string path,KdDetection request)
        {
            int waits=0,pending=0;
            var transport=serviceTransport;
            if(transport==null)return null;
            var controller=transport.Controller;
            while(CurrentKdDetection(request)&&serviceTransport==transport&&!serviceSuspended&&
                !FirmwareBusy&&firmwareBoot==null&&waits<12){
                uint connection=controller.Connection(path);
                if(request.Connection!=0&&connection!=request.Connection)return null;
                request.Connection=connection;
                if(controller.CleanupRuntimeConfirmed(path,connection))return null;
                var completion=new TaskCompletionSource<KdFlashIdentityReply>();
                Action<KdFlashIdentityReply> completed=reply=>completion.TrySetResult(reply);
                if(connection==0||!controller.ReadKdFlashIdentity(path,connection,request.Model,completed)){
                    waits++;await Task.Delay(250);continue;
                }
                if(await Task.WhenAny(completion.Task,Task.Delay(6000))!=completion.Task){
                    controller.KdFlashIdentityTimedOut(path,connection,completed);
                    return null;
                }
                if(serviceTransport!=transport||serviceSuspended||FirmwareBusy||firmwareBoot!=null||controller.Connection(path)!=connection)return null;
                var result=await completion.Task;
                if(!result.Pending)return result;
                if(++pending>=4)return new KdFlashIdentityReply{Error="Прошивка ещё не получила идентификатор памяти."};
                await Task.Delay(400);
            }
            return null;
        }

        private async Task PublishKdDetection()
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            var current=kdDetection!=null&&CurrentKdDetection(kdDetection)?kdDetection:null;
            string json=Program.Json.Serialize(new{
                checking=current!=null&&current.Checking,
                model=current==null?"":current.Model,
                catalogTarget=ConnectedKdCatalogTarget()??"",
                memory=current==null?"":current.Memory,
                message=current==null?"":current.Message
            });
            try{await web.ExecuteScriptAsync("window.__nativeKdDetection&&window.__nativeKdDetection("+json+")");}
            catch(InvalidOperationException){}
        }
    }
}
