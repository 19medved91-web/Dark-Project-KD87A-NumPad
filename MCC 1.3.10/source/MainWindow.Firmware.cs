using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MedvedControl.Firmware;
using MedvedControl.EventProtocol;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private KdFirmwareImage firmwareKd;
        private CancellationTokenSource firmwareAssetCancellation;
        private string firmwareUserPath;
        private uint firmwareUserConnection;
        private readonly KdFirmwareWorkflow firmwareWorkflow=new KdFirmwareWorkflow();
        private TaskCompletionSource<bool> firmwareBootReady;
        private readonly HidHandleOwner firmwareHandles=new HidHandleOwner();
        private bool firmwareSelecting;
        private string firmwareMessage="Выберите образ MEDVED для KD.";
        private string firmwareMetadataError,firmwareOperationFailure;
        private KdBootBinding firmwareBoot;
        private bool firmwareAfterFullClean;
        private readonly Stopwatch firmwareClock=Stopwatch.StartNew();
        private CancellationTokenSource firmwareDeadline;
        private bool firmwareCaptureBusy,firmwareCaptureDirty;
        private bool firmwareConnectionCheckRequested;
        private ulong firmwareUsbRevision;
        private KdFirmwareInspection firmwareInstalled;
        private KdRomWorker firmwareWorker;
        private KdFirmwareImage firmwareReturnImage;
        private bool firmwareCleanupReturn;
        private string firmwareReturnPath,firmwareSingleUser;
        private TaskCompletionSource<string> firmwareReturnReady;
        private List<KdUsbLocation> firmwareReturnRows;
        private Exception firmwareReturnScanError;
        private readonly HashSet<string> firmwareReturnArrivals=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool firmwareReturnRebindAllowed;
        private string firmwareReturnRebindPath;
        private uint firmwareReturnPriorConnection,firmwareReturnConfirmedConnection;
        private uint firmwareReturnIdentityConnection;
        private bool firmwareReturnIdentityBusy;
        private string firmwareLiveVersionPath,firmwareLiveVersion;
        private uint firmwareLiveVersionConnection;
        private int firmwareReturnRebindCount;
        private long firmwareReturnRebindAt;
        private bool firmwareVerifying;
        private SafeFileHandle firmwareRomHandle;
        private KdUsbLocation firmwareLegacy;
        private string firmwareCurrentVersion="";
        private string firmwarePublished;
        private uint firmwarePublishSequence;
        private bool firmwarePublishWatching;
        private KdUsbLocation firmwareRecoverySource,firmwareRecoveryRom;
        private bool FirmwareBusy {get{return gameInstalling||macro20Busy||kdKeyRemapBusy||NumFirmwareBusy||animationImporting||storeThemeBusy||mediaCancel!=null||firmwareWorkflow.Busy||firmwareSelecting||firmwareWorker!=null||firmwareVerifying||
            (firmwareBoot!=null&&firmwareBoot.Waiting);}}

        private string FirmwareKdEndpoint()
        {
            if(Program.TestMode||serviceDiscovery==null||serviceTransport==null)return null;
            string found=null;
            foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){
                if(found!=null)return null;found=entry.Path;
            }
            return String.Equals(found,firmwareSingleUser,StringComparison.OrdinalIgnoreCase)?found:null;
        }
        private void ObserveFirmwareBoot()
        {
            if(firmwareBoot==null||!firmwareBoot.Waiting||serviceTransport==null)return;
            var controller=serviceTransport.Controller;
            string path=firmwareBoot.Source.Path;
            if(controller.Connection(path)!=firmwareBoot.Connection)return;
            string error=controller.BootError(path);
            // A rejected command leaves USER ready. An uncertain I/O failure may
            // instead mean ROM has already disconnected the USER endpoint.
            if(error!=null&&controller.Ready(path)){firmwareBoot.Fail(error);firmwareMessage=error;CancelFirmwareDeadline();CompleteFirmwareBootWait();}
        }
        private void CancelFirmwareDeadline()
        {if(firmwareDeadline!=null){firmwareDeadline.Cancel();firmwareDeadline.Dispose();firmwareDeadline=null;}}
        private async void WatchFirmwareDeadline(KdBootBinding binding)
        {
            CancelFirmwareDeadline();firmwareDeadline=new CancellationTokenSource();
            var token=firmwareDeadline.Token;
            try{await Task.Delay((int)KdBootBinding.TimeoutMilliseconds,token);}
            catch(OperationCanceledException){return;}
            if(closing||firmwareBoot!=binding)return;
            binding.Expire(firmwareClock.ElapsedMilliseconds);
            if(binding.Error!=null)firmwareMessage=binding.Error;
            CancelFirmwareDeadline();CompleteFirmwareBootWait();await PublishFirmware();
        }
        private void FirmwareUsbChanged()
        {
            firmwareUsbRevision++;firmwareSingleUser=null;
            if(firmwareReturnImage!=null&&firmwareReturnImage.IsStockBeta)firmwareReturnPath=null;
            if(Program.TestMode||closing)return;
            NumFirmwareUsbChanged();
            if(firmwareBoot!=null&&firmwareBoot.Error!=null&&!FirmwareBusy){
                firmwareBoot=null;firmwareInstalled=null;
                if(firmwareRomHandle!=null){firmwareHandles.Close(firmwareRomHandle);firmwareRomHandle=null;}
            }
            firmwareCaptureDirty=true;CaptureFirmware();
        }

        private string KdVersionFromSnapshot(IList<KdUsbLocation> rows,string path)
        {
            if(path!=null&&serviceTransport!=null&&firmwareLiveVersionConnection!=0&&
                String.Equals(path,firmwareLiveVersionPath,StringComparison.OrdinalIgnoreCase)&&
                serviceTransport.Controller.Connection(path)==firmwareLiveVersionConnection)
                return firmwareLiveVersion;
            return KdBootBinding.UserVersion(rows);
        }
        private bool StockFirmwareReturning
        {
            get{return firmwareReturnImage!=null&&firmwareReturnImage.IsStockBeta&&firmwareWorker!=null&&firmwareWorker.Returning;}
        }
        private bool StockReturnNeedsLiveLink
        {
            get{return StockFirmwareReturning&&(firmwareCleanupReturn||firmwareReturnImage.HasDisplayResources);}
        }
        private bool StockReturnLinkReady(string path)
        {
            if(!firmwareReturnRebindAllowed||serviceTransport==null||
                !String.Equals(path,firmwareReturnRebindPath,StringComparison.OrdinalIgnoreCase))return false;
            var controller=serviceTransport.Controller;
            uint connection=controller.Connection(path);
            if(connection==0||connection==firmwareReturnPriorConnection||!controller.CanEnterBoot(path))return false;
            if(firmwareCleanupReturn&&!controller.AssetClearSupported(path))return false;
            return !firmwareReturnImage.HasDisplayResources||controller.DisplayResourcesReady(path);
        }
        private void RefreshReturnedStockConnection(string path)
        {
            if(!firmwareReturnRebindAllowed||serviceTransport==null||serviceDiscovery==null)return;
            if(firmwareReturnIdentityBusy)return;
            if(firmwareReturnRebindPath!=null){
                if(!String.Equals(path,firmwareReturnRebindPath,StringComparison.OrdinalIgnoreCase)||
                    StockReturnLinkReady(path)||firmwareReturnRebindCount>=3)return;
                uint current=serviceTransport.Controller.Connection(path);
                bool failed=current!=0&&serviceTransport.Controller.Error(path)!=null;
                if(!failed&&firmwareClock.ElapsedMilliseconds-firmwareReturnRebindAt<5000)return;
            }
            firmwareReturnRebindPath=path;
            firmwareReturnPriorConnection=serviceTransport.Controller.Connection(path);
            firmwareReturnConfirmedConnection=0;
            firmwareReturnIdentityConnection=0;
            firmwareReturnRebindCount++;
            firmwareReturnRebindAt=firmwareClock.ElapsedMilliseconds;
            // A cached FF13 path can still belong to the cleaner's BootMode3
            // connection. Retire it instead of waiting for a missing PnP edge.
            // Existing transport lifetime rules drain both native workers before
            // the rediscovered path can open a new HELLO/capability session.
            serviceDiscovery.Remove(path);
            serviceTransport.Remove(path);
            RequestServiceSnapshot();
        }
        private async void VerifyReturnedStockIdentity(string path,uint connection)
        {
            if(firmwareReturnIdentityBusy||firmwareReturnReady==null||firmwareReturnImage==null)return;
            var image=firmwareReturnImage;var pending=firmwareReturnReady;var worker=firmwareWorker;
            firmwareReturnIdentityBusy=true;bool acquired=false,legacyPaused=false;Exception failure=null;
            try{
                byte[] expected=image.DisplayResourcesSnapshot();
                legacyPaused=true;await PauseLegacyLcdForDisplay();
                if(!serviceTransport.Controller.BeginDisplayResources(path,connection))
                    throw new IOException("Свежий канал проверки запущенной KD занят.");
                acquired=true;
                // bcdDevice can be cached across native ROM RETURN. This live
                // MVE2 reply belongs to the fresh connection/epoch and names
                // the resource revision, CRC and size compiled into the image.
                var actual=await DisplayResourceCall(path,connection,new byte[]{1,0,0,0},5000);
                uint crc=Wire.Crc(expected,expected.Length);
                if(actual.Revision!=image.StockBetaRevision||actual.Crc!=crc||actual.Total!=(uint)expected.Length)
                    throw new IOException(String.Format("Запущенная KD не совпала с выбранным образом: версия ресурсов 0x{0:X4}, ожидалась 0x{1:X4}; CRC {2:X8}/{3:X8}, размер {4}/{5}.",
                        actual.Revision,image.StockBetaRevision,actual.Crc,crc,actual.Total,expected.Length));
                if(closing||firmwareReturnReady!=pending||firmwareWorker!=worker||firmwareReturnImage!=image||
                    serviceTransport.Controller.Connection(path)!=connection)
                    throw new IOException("Сеанс KD изменился во время проверки запуска.");
                firmwareReturnIdentityConnection=connection;
                firmwareLiveVersionPath=path;firmwareLiveVersionConnection=connection;firmwareLiveVersion=FirmwareUpdateVersions.KdPublishedVersion(image);
            }catch(Exception ex){failure=ex;}
            finally{
                if(acquired)serviceTransport.Controller.EndDisplayResources(path,connection);
                if(legacyPaused)ResumeLegacyLcdAfterDisplay();
                if(firmwareReturnReady==pending&&firmwareWorker==worker)firmwareReturnIdentityBusy=false;
            }
            if(closing||firmwareReturnReady!=pending||firmwareWorker!=worker)return;
            if(failure!=null){pending.TrySetException(failure);return;}
            SignalFirmwareReturn();
        }
        private async Task<string> WaitForFirmwareUserReturn()
        {
            var ready=firmwareReturnReady;
            var elapsed=Stopwatch.StartNew();
            int[] refreshDelays={100,200,400,800,1600,3200,5000,5000,5000,5000};
            foreach(int delay in refreshDelays){
                int left=30000-(int)elapsed.ElapsedMilliseconds;
                if(left<=0)break;
                if(await Task.WhenAny(ready.Task,Task.Delay(Math.Min(delay,left)))==ready.Task)return await ready.Task;
                if(closing)throw new OperationCanceledException("ПО закрыто.");
                if(firmwareBoot==null||firmwareBoot.Error!=null)
                    throw new IOException(firmwareBoot==null?"Подключение KD после записи изменилось.":firmwareBoot.Error);
                // Bounded read-only rescan during this requested RETURN only.
                // No ROM command, image transfer or erase is repeated.
                FirmwareUsbChanged();
            }
            int remaining=30000-(int)elapsed.ElapsedMilliseconds;
            if(remaining>0&&await Task.WhenAny(ready.Task,Task.Delay(remaining))==ready.Task)return await ready.Task;
            throw new IOException("ROM подтвердил запись. Рабочее подключение KD после перезапуска не подтверждено за 30 секунд.");
        }
        private static object FirmwareScanErrorDetails(Exception error)
        {
            if(error==null)return null;
            var busy=error as KdMetadataBusyException;
            return new{error=error.ToString(),hidPath=busy==null?null:busy.HidPath,
                win32=busy==null?(int?)null:busy.Win32Error};
        }
        private static List<object> FirmwareDiagnosticRows(List<KdUsbLocation> source)
        {
            if(source==null)return null;
            var rows=new List<object>();
            foreach(var row in source)
                rows.Add(new{row.Path,row.Hub,row.Port,row.Device,row.Revision,row.Legacy,row.Service,row.Rom});
            return rows;
        }
        private void SaveFirmwareDiagnostic(string name,object record)
        {
            try{
                string file=name+"-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")+".json";
                File.WriteAllText(Path.Combine(Program.DataRoot,file),Program.Json.Serialize(record),new UTF8Encoding(false));
            }catch(Exception error){LogWindowError("Диагностика подключения KD",error);}
        }
        private void SaveFirmwareConnectionCheck(List<KdUsbLocation> rows,string userEndpoint,Exception error)
        {
            if(!firmwareConnectionCheckRequested)return;
            firmwareConnectionCheckRequested=false;
            SaveFirmwareDiagnostic("kd-connection-check",new{utc=DateTime.UtcNow.ToString("o"),application=Program.WindowTitle,
                usbSnapshot=FirmwareDiagnosticRows(rows),userEndpoint,scanFailure=FirmwareScanErrorDetails(error)});
        }
        private void SaveFirmwareReturnDiagnostic(KdFirmwarePlan plan,KdRomWorker worker,Exception error)
        {
            if(firmwareReturnReady==null||!worker.RomCompleted||!worker.NeedsUserStart)return;
            try{
                string path=firmwareReturnPath??firmwareReturnRebindPath;
                var controller=serviceTransport==null?null:serviceTransport.Controller;
                uint connection=path==null||controller==null?0:controller.Connection(path);
                var source=firmwareBoot==null?null:firmwareBoot.Source;
                var record=new{utc=DateTime.UtcNow.ToString("o"),application=Program.WindowTitle,
                    operation=plan.Operation.ToString(),imageSha256=plan.Image==null?null:plan.Image.Sha256,
                    romLog=Path.GetFileName(worker.LogPath),source=source==null?null:new{source.Path,source.Hub,source.Port},
                    lastUsbSnapshot=FirmwareDiagnosticRows(firmwareReturnRows),
                    lastScanFailure=FirmwareScanErrorDetails(firmwareReturnScanError),
                    candidatePath=firmwareReturnPath,rebindPath=firmwareReturnRebindPath,
                    rebindAttempts=firmwareReturnRebindCount,priorConnection=firmwareReturnPriorConnection,
                    connection,linkError=connection==0?null:controller.Error(path),
                    bootAvailable=connection!=0&&controller.CanEnterBoot(path),
                    cleanupSupported=connection!=0&&controller.AssetClearSupported(path),
                    cleanupConfirmed=connection!=0&&controller.CleanupRuntimeConfirmed(path,connection),
                    displayResourcesReady=connection!=0&&controller.DisplayResourcesReady(path),
                    error=error.ToString()};
                SaveFirmwareDiagnostic("kd-user-return-error",record);
            }catch(Exception saveError){LogWindowError("Диагностика рабочего подключения KD",saveError);}
        }
        private void NotifyNumHidChanged(string path)
        {
            NumRgbHidChanged(path);
            NumInputHidChanged(path);
            NumWindowsHidChanged(path);
            ResumeNumBrightnessSync();
        }
        private void FirmwareHidChanged(string path,bool arrived)
        {
            if(!arrived)GmsNativeSession.Removed(path);
            NotifyNumHidChanged(path);
            if(!StockFirmwareReturning)return;
            if(arrived)firmwareReturnArrivals.Add(path);
            else{
                firmwareReturnArrivals.Remove(path);
                if(String.Equals(firmwareReturnPath,path,StringComparison.OrdinalIgnoreCase))firmwareReturnPath=null;
            }
        }
        private async void CaptureFirmware()
        {
            if(firmwareCaptureBusy||closing||(firmwareWorker!=null&&firmwareWorker.Handoff))return;
            firmwareCaptureBusy=true;
            try{
                while(firmwareCaptureDirty&&!closing){
                    firmwareCaptureDirty=false;
                    var binding=firmwareBoot;ulong revision=firmwareUsbRevision;
                    if(binding!=null&&binding.Error!=null)return;
                    List<KdUsbLocation> rows;
                    try{rows=await Task.Run(delegate{return KdFirmwareDiscovery.Capture(firmwareHandles,binding==null);});}
                    catch(Exception ex){
                        if(closing||binding!=firmwareBoot)return;
                        if(revision!=firmwareUsbRevision)continue;
                        // During RETURN the previous HID handle may disappear
                        // mid-snapshot. Wait for the next HID event or timeout.
                        if(firmwareReturnReady!=null)firmwareReturnScanError=ex;
                        if(StockFirmwareReturning&&(ex is InvalidDataException||ex is KdMetadataBusyException))continue;
                        throw;
                    }
                    if(closing||binding!=firmwareBoot)return;
                    if(revision!=firmwareUsbRevision)continue;
                    if(firmwareReturnReady!=null)firmwareReturnRows=rows;
                    string userEndpoint=KdBootBinding.SingleUserEndpoint(rows);
                    SaveFirmwareConnectionCheck(rows,userEndpoint,null);
                    firmwareCurrentVersion=KdVersionFromSnapshot(rows,userEndpoint);
                    firmwareMetadataError=null;
                    if(binding==null){
                        firmwareSingleUser=userEndpoint;
                        firmwareLegacy=null;firmwareRecoveryRom=null;
                        var directRom=KdBootBinding.SingleRomEndpoint(rows);
                        firmwareRecoverySource=directRom??KdFirmwareRecovery.ReadSource(Program.DataRoot);
                        firmwareRecoveryRom=directRom;
                        int legacyCount=0;
                        foreach(var row in rows){
                            if(firmwareRecoverySource!=null&&!firmwareRecoverySource.SamePort(row))continue;
                            if(row.Legacy){firmwareLegacy=row;legacyCount++;}
                        }
                        if(legacyCount!=1||(firmwareRecoverySource==null&&firmwareSingleUser==null))firmwareLegacy=null;
                        ObserveKdDetection(rows,revision);
                        await PublishFirmware();continue;
                    }
                    if(firmwareReturnReady!=null||(firmwareWorker!=null&&firmwareWorker.Returning)){
                        if(StockFirmwareReturning){
                            // The ROM may have used the cached USER path.
                            // A matching descriptor alone is not a fresh return.
                            if(StockReturnNeedsLiveLink&&firmwareReturnRebindAllowed){
                                firmwareReturnPath=KdBootBinding.ReturnedStockBetaCandidate(rows,binding.Source,
                                    firmwareReturnImage.StockBetaRevision,firmwareReturnImage.HasDisplayResources||firmwareCleanupReturn);
                                if(firmwareReturnPath!=null)RefreshReturnedStockConnection(firmwareReturnPath);
                            }else firmwareReturnPath=KdBootBinding.ReturnedStockBeta(rows,binding.Source,
                                    firmwareReturnImage.StockBetaRevision,firmwareReturnArrivals);
                        }else{
                            firmwareReturnPath=null;int count=0;
                            foreach(var row in rows)if(binding.Source.SamePort(row)&&row.Service){firmwareReturnPath=row.Path;count++;}
                            if(count!=1)firmwareReturnPath=null;
                        }
                        SignalFirmwareReturn();
                        continue;
                    }
                    if(firmwareWorker!=null&&firmwareWorker.Handoff)continue;
                    binding.Observe(rows,firmwareClock.ElapsedMilliseconds);
                    if(binding.Error!=null){
                        firmwareMessage=binding.Error;CancelFirmwareDeadline();
                        if(firmwareAfterFullClean&&!FirmwareBusy){
                            firmwareAfterFullClean=false;
                            FirmwareUsbChanged();
                            continue;
                        }
                    }
                    else if(binding.Rom!=null){
                        if(!firmwareWorkflow.Busy&&!firmwareAfterFullClean)
                            firmwareMessage="KD найден в BOOT на прежнем USB-порту.";
                        CancelFirmwareDeadline();
                    }
                    if(binding.Error!=null&&firmwareWorker!=null)firmwareWorker.Cancel();
                    CompleteFirmwareBootWait();await PublishFirmware();
                }
            }catch(Exception ex){
                SaveFirmwareConnectionCheck(null,null,ex);
                firmwareSingleUser=null;firmwareLegacy=null;firmwareRecoveryRom=null;
                firmwareCurrentVersion="";
                if(firmwareBoot!=null)firmwareBoot.Fail("Проверка подключения boot: "+ex.Message);
                if(firmwareWorker!=null)firmwareWorker.Cancel();
                firmwareMetadataError=ex is KdMetadataBusyException?ex.Message:"Не удалось подтвердить подключение KD: "+ex.Message;
                if(firmwareBootReady!=null)firmwareBootReady.TrySetResult(false);
                CancelFirmwareDeadline();
            }finally{firmwareCaptureBusy=false;}
            await PublishFirmware();
        }
        private void StopFirmware()
        {
            StopNumFirmware();
            firmwareCaptureDirty=false;firmwareUsbRevision++;CancelFirmwareDeadline();
            if(firmwareWorker!=null)firmwareWorker.Cancel();
            else if(firmwareRomHandle!=null){firmwareHandles.Close(firmwareRomHandle);firmwareRomHandle=null;}
            if(firmwareReturnReady!=null)firmwareReturnReady.TrySetCanceled();
            if(firmwareAssetCancellation!=null)firmwareAssetCancellation.Cancel();
            if(serviceTransport!=null&&firmwareUserPath!=null)
                serviceTransport.Controller.CancelAssetClear(firmwareUserPath,firmwareUserConnection,"ПО закрыто; очистка не подтверждена.");
            if(firmwareBootReady!=null)firmwareBootReady.TrySetResult(false);
            if(firmwareBoot!=null)firmwareBoot.Fail("Операция boot завершена без записи.");
        }
        private void SignalFirmwareReturn()
        {
            if(firmwareReturnReady==null||firmwareReturnPath==null)return;
            if(StockFirmwareReturning){
                if(StockReturnNeedsLiveLink){
                    if(!StockReturnLinkReady(firmwareReturnPath))return;
                    uint connection=serviceTransport.Controller.Connection(firmwareReturnPath);
                    if(firmwareCleanupReturn&&!serviceTransport.Controller.CleanupRuntimeConfirmed(firmwareReturnPath,connection)){
                        firmwareReturnReady.TrySetException(new IOException("Свежая KD не подтвердила точный протокол служебного образа очистки."));return;
                    }
                    if(firmwareCleanupReturn){
                        firmwareLiveVersionPath=firmwareReturnPath;firmwareLiveVersionConnection=connection;firmwareLiveVersion="Служебная очистка";
                    }
                    if(firmwareReturnImage.HasDisplayResources&&firmwareReturnIdentityConnection!=connection){
                        VerifyReturnedStockIdentity(firmwareReturnPath,connection);return;
                    }
                    firmwareReturnConfirmedConnection=serviceTransport.Controller.Connection(firmwareReturnPath);
                }
                if(firmwareCleanupReturn&&(serviceTransport==null||
                    !serviceTransport.Controller.CanEnterBoot(firmwareReturnPath)||
                    !serviceTransport.Controller.AssetClearSupported(firmwareReturnPath)))return;
                if(firmwareReturnImage.HasDisplayResources&&(serviceTransport==null||!serviceTransport.Controller.DisplayResourcesReady(firmwareReturnPath)))return;
                firmwareReturnReady.TrySetResult(firmwareReturnPath);
                return;
            }
            if(serviceTransport!=null&&
                serviceTransport.Controller.CanEnterBoot(firmwareReturnPath)&&
                (firmwareReturnImage==null||!firmwareReturnImage.HasGraphics||serviceTransport.Controller.MediaSupported(firmwareReturnPath)))
                firmwareReturnReady.TrySetResult(firmwareReturnPath);
        }
        private async Task<KdFirmwareInspection> InspectFirmware(string path,uint connection)
        {
            var promise=new TaskCompletionSource<KdFirmwareInspection>();
            if(!serviceTransport.Controller.InspectFirmware(path,connection,
                delegate(KdFirmwareInspection result){promise.TrySetResult(result);}))
                throw new InvalidOperationException("Чтение разметки KD сейчас недоступно.");
            // One bounded requested transfer, no idle polling or heartbeat.
            if(await Task.WhenAny(promise.Task,Task.Delay(5000))!=promise.Task){
                serviceDiscovery.Remove(path);RequestServiceSnapshot();
                throw new IOException("Истекло ожидание разметки KD.");
            }
            var inspection=await promise.Task;
            if(inspection.Error!=null)throw new IOException(inspection.Error);
            return inspection;
        }
        private void CompleteFirmwareBootWait()
        {
            if(firmwareBootReady==null||firmwareBoot==null)return;
            if(firmwareBoot.Error!=null)firmwareBootReady.TrySetResult(false);
            else if(firmwareBoot.Rom!=null)firmwareBootReady.TrySetResult(true);
        }
        private async Task<bool> PrepareFirmwareRom(string operation)
        {
            if(firmwareBoot!=null&&firmwareBoot.Error!=null){
                firmwareMessage=firmwareBoot.Error;return false;
            }
            if(firmwareBoot==null||firmwareBoot.Rom==null){
                var ready=new TaskCompletionSource<bool>();firmwareBootReady=ready;
                try{
                    await BeginFirmwareBoot(operation=="update",operation=="program");CompleteFirmwareBootWait();
                    if(firmwareBoot==null||firmwareBoot.Error!=null)return false;
                    if(firmwareBoot.Rom==null){
                        if(await Task.WhenAny(ready.Task,Task.Delay((int)KdBootBinding.TimeoutMilliseconds+1000))!=ready.Task){
                            firmwareBoot.Expire(firmwareClock.ElapsedMilliseconds);
                            firmwareMessage=firmwareBoot.Error??"Истекло ожидание KD в boot. Запись не начиналась.";
                            return false;
                        }
                        if(!await ready.Task||closing)return false;
                    }
                }finally{if(firmwareBootReady==ready)firmwareBootReady=null;}
            }
            if(operation=="update"&&firmwareInstalled==null){
                firmwareMessage="Для обновления нужна совместимая разметка работающей KD. Можно выбрать обычную прошивку; полная очистка запускается отдельно.";
                return false;
            }
            return !closing&&firmwareBoot!=null&&firmwareBoot.Error==null&&firmwareBoot.Rom!=null;
        }
        private async Task RunFirmwareOperation(string operation)
        {
            if(FirmwareBusy||closing||(operation!="clean"&&operation!="program"&&operation!="update"))return;
            if(operation=="clean"){await RunFullCleanFromUi();return;}
            if(firmwareKd==null)return;
            firmwareAfterFullClean=false;
            if(operation=="update"&&firmwareKd.IsStockBeta){
                firmwareMessage="Для стоковой ветки KD доступна только операция «Прошить».";
                await PublishFirmware();return;
            }
            bool installed=false;
            try{
                KdFirmwarePlan programPlan=operation=="program"?KdFirmwarePlan.Program(firmwareKd):null;
                firmwareUserPath=null;firmwareUserConnection=0;
                if(serviceTransport!=null)serviceTransport.Controller.SetFirmwareMaintenance(true);
                await firmwareWorkflow.Run(operation,PrepareFirmwareRom,
                    async delegate(string requested){
                        await ExecuteFirmwareOperation(requested,programPlan);
                        installed=true;
                    });
            }
            catch(Exception ex){firmwareOperationFailure="Операция не подтверждена: "+ex.Message;}
            finally{
                if(serviceTransport!=null)serviceTransport.Controller.SetFirmwareMaintenance(false);
                if(firmwareBoot!=null&&firmwareBoot.Error!=null){firmwareBoot=null;FirmwareUsbChanged();}
            }
            if(installed&&!closing&&!FirmwareBusy&&ConnectedKdCatalogTarget()==null)
                await DetectKdRevision(null,firmwareUsbRevision);
            await PublishFirmware();
        }
        private async Task ExecuteFirmwareOperation(string operation,KdFirmwarePlan plan)
        {
            if(operation=="update"){
                if(firmwareInstalled==null)throw new IOException("Совместимая разметка KD не подтверждена.");
                plan=KdFirmwarePlan.Update(firmwareKd,firmwareInstalled.Board,firmwareInstalled.Layout);
            }
            if(plan==null)throw new ArgumentException("Образ прошивки KD не подтверждён.");
            await ExecuteRomOperation(plan);
            if(plan.Image.HasDisplayResources)await InstallStockBetaResources(plan.Image);
            else if(!plan.Image.IsStockBeta)await InstallFirmwareGraphics(plan.Image);
            KdFirmwareRecovery.Complete(Program.DataRoot);StartLegacyLcd();
            firmwareMessage=plan.Image.IsStockBeta?(plan.Image.HasDisplayResources?"Код и ресурсы дисплея KD установлены и проверены. Подтверждена версия ":"KD вернулась в рабочий режим. Подтверждена версия ")+FirmwareUpdateVersions.KdPublishedVersion(plan.Image)+".":
                operation=="update"?"Код и системная графика установлены. Внутренние настройки сохранены.":
                "Код и системная графика установлены. Внутренние настройки сброшены. Полная очистка — отдельная операция.";
        }
        private async Task<KdAssetClearStatus> RequestAssetClear(string path,uint connection,bool start,CancellationToken cancellation)
        {
            if(cleanupAttempt==null)throw new InvalidOperationException("Служебный образ очистки не выбран.");
            cleanupAttempt.Stage=start?"SPI Flash: запуск очистки (op32)":"SPI Flash: чтение отчёта (op32)";
            cleanupAttempt.ServicePath=path;cleanupAttempt.ServiceConnection=connection;
            var completion=new TaskCompletionSource<KdAssetClearStatus>();
            bool accepted=start?serviceTransport.Controller.StartAssetClear(path,connection,cleanupAttempt.ExpectedJedec,delegate(KdAssetClearStatus s){completion.TrySetResult(s);}):
                serviceTransport.Controller.PollAssetClear(path,connection,delegate(KdAssetClearStatus s){completion.TrySetResult(s);});
            if(!accepted)throw new IOException("Команда очистки внешней памяти KD сейчас недоступна.");
            if(await Task.WhenAny(completion.Task,Task.Delay(5000,cancellation))!=completion.Task){
                cancellation.ThrowIfCancellationRequested();throw new IOException("Истекло ожидание ответа KD при очистке внешней памяти.");
            }
            cancellation.ThrowIfCancellationRequested();var result=await completion.Task;
            if(result.RawResponse!=null)cleanupAttempt.Response=result.RawResponse;
            cleanupAttempt.ErrorDetails=result.ErrorDetails;
            if(result.Error!=null)throw new IOException(result.Error);
            return result;
        }
        private async Task ClearFirmwareExternalMemory()
        {
            const int maximumMs=45*60*1000;
            string path=firmwareUserPath;uint connection=firmwareUserConnection;
            if(closing)throw new OperationCanceledException("ПО закрыто.");
            if(path==null||serviceTransport==null||serviceTransport.Controller.Connection(path)!=connection||
                !serviceTransport.Controller.AssetClearSupported(path)||
                !serviceTransport.Controller.CleanupRuntimeConfirmed(path,connection))
                throw new IOException("Служебный режим очистки внешней памяти KD не подтверждён.");
            var cancellation=new CancellationTokenSource();cancellation.CancelAfter(maximumMs);
            firmwareAssetCancellation=cancellation;bool done=false,legacyPaused=false;
            var elapsed=Stopwatch.StartNew();
            try{
                legacyPaused=true;await PauseLegacyLcdForDisplay();
                var state=await RequestAssetClear(path,connection,true,cancellation.Token);
                for(int attempt=0;state.Busy&&attempt<20;attempt++){
                    await Task.Delay(250,cancellation.Token);
                    state=await RequestAssetClear(path,connection,true,cancellation.Token);
                }
                if(state.Busy)throw new IOException("KD занята. Дождитесь завершения предыдущей операции.");
                while(!state.Done){
                    if(state.Error!=null)throw new IOException(state.Error);
                    firmwareMessage=state.ReportUnavailable?"Ожидание отчёта KD об очистке SPI Flash. Проверено "+state.Verified+" из "+KdAssetClearStatus.TotalSectors+" секторов.":
                        "Очистка SPI Flash и буфера дисплея KD. Проверено "+state.Verified+" из "+KdAssetClearStatus.TotalSectors+" секторов.";
                    await PublishFirmware();await Task.Delay(500,cancellation.Token);
                    if(closing||serviceTransport.Controller.Connection(path)!=connection)throw new IOException("Подключение KD изменилось. Завершение очистки не подтверждено; автоматического повторения нет.");
                    state=await RequestAssetClear(path,connection,false,cancellation.Token);
                }
                if(!state.Done)throw new IOException("Проверка всех секторов внешней памяти KD не завершена.");
                done=true;
            }catch(OperationCanceledException ex){
                if(elapsed.ElapsedMilliseconds>=maximumMs-1000){
                    var timeout=new IOException("Истекло время полной очистки внешней памяти KD.",ex);
                    PreserveCleanupFailure(timeout);throw timeout;
                }
                PreserveCleanupFailure(ex);
                throw;
            }catch(Exception ex){
                PreserveCleanupFailure(ex);throw;
            }finally{
                if(!done&&serviceTransport!=null)serviceTransport.Controller.CancelAssetClear(path,connection,"Очистка внешней памяти не подтверждена; повторение только явным действием.");
                if(firmwareAssetCancellation==cancellation)firmwareAssetCancellation=null;
                cancellation.Dispose();
                if(legacyPaused)ResumeLegacyLcdAfterDisplay();
            }
        }
        // Program, bootstrap and final Clean all use the same captured ROM codec.
        private async Task ExecuteRomOperation(KdFirmwarePlan plan)
        {
            if(closing||firmwareBoot==null||firmwareBoot.Error!=null||firmwareBoot.Rom==null)
                throw new IOException("Подключение KD в boot не подтверждено.");
            bool bootstrap=plan.Operation==KdFirmwareOperation.CleanBootstrap;
            firmwareMessage=bootstrap?"Подготовка служебной очистки KD.":plan.PreservesProfiles?"Обновление кода KD с сохранением профилей.":"Очистка внутренней памяти KD.";
            var completion=new TaskCompletionSource<KdRomWorker>();
            var worker=new KdRomWorker(firmwareHandles,firmwareBoot.Rom,plan,SynchronizationContext.Current,
                delegate(KdRomStep step,int block){
                    if(closing)return;
                    firmwareMessage=step==KdRomStep.CodeData?(bootstrap?"Передача служебного образа KD: ":"Передача образа KD: ")+((block+1)*100/plan.CodeBlocks)+"%":
                        step==KdRomStep.Return?"Перезапуск KD.":
                        step==KdRomStep.Erase||step==KdRomStep.EraseAck?
                            (plan.PreservesProfiles?"Очистка области кода KD.":"Полная очистка памяти KD."):
                        "Проверка операции KD.";
                    PublishFirmwareBackground();
                },delegate(KdRomWorker finished){completion.TrySetResult(finished);},firmwareRomHandle,firmwareBoot.Source.Legacy?firmwareBoot.Source:null);
            firmwareRomHandle=null;
            firmwareWorker=worker;
            firmwareReturnImage=plan.Image;
            firmwareCleanupReturn=bootstrap;
            firmwareReturnRebindAllowed=false;firmwareReturnRebindPath=null;
            firmwareReturnPriorConnection=firmwareReturnConfirmedConnection=0;
            firmwareReturnIdentityConnection=0;firmwareReturnIdentityBusy=false;
            firmwareReturnRebindCount=0;firmwareReturnRebindAt=0;
            firmwareReturnRows=null;firmwareReturnScanError=null;
            firmwareReturnArrivals.Clear();
            try{
                worker.Start();await PublishFirmware();await completion.Task;
                firmwareRomHandle=worker.RetainedHandle;
                if(closing)throw new OperationCanceledException("ПО закрыто.");
                if(worker.Error!=null)throw new IOException(worker.Error);
                if(!worker.RomCompleted)throw new IOException("ROM не завершил операцию.");
                if(!worker.NeedsUserStart){
                    firmwareInstalled=null;
                    firmwareMessage="ROM подтвердил стирание внутренней памяти по контрольной сумме. KD в BOOT.";
                }else{
                    firmwareVerifying=true;
                    // The worker's completion callback is posted only after its
                    // native handle has closed. New USER traffic starts later.
                    firmwareReturnRebindAllowed=StockReturnNeedsLiveLink;
                    firmwareReturnReady=new TaskCompletionSource<string>();FirmwareUsbChanged();SignalFirmwareReturn();
                    firmwareMessage="Ожидание запуска KD.";await PublishFirmware();
                    string path;
                    if(StockReturnNeedsLiveLink)path=await WaitForFirmwareUserReturn();
                    else{
                        if(await Task.WhenAny(firmwareReturnReady.Task,Task.Delay(30000))!=firmwareReturnReady.Task)
                            throw new IOException("KD не запустился в пределах ожидания. Успех прошивки не подтверждён.");
                        path=await firmwareReturnReady.Task;
                    }
                    if(plan.Image.IsStockBeta){
                        if(!String.Equals(firmwareReturnPath,path,StringComparison.OrdinalIgnoreCase))
                            throw new IOException("Подключение KD изменилось до подтверждения запуска.");
                        if(StockReturnNeedsLiveLink&&(firmwareReturnConfirmedConnection==0||
                            serviceTransport.Controller.Connection(path)!=firmwareReturnConfirmedConnection))
                            throw new IOException("Сеанс KD изменился до подтверждения запуска.");
                        if(bootstrap||plan.Image.HasDisplayResources){
                            firmwareUserPath=path;firmwareUserConnection=serviceTransport.Controller.Connection(path);
                        }
                    }else{
                        firmwareUserPath=path;firmwareUserConnection=serviceTransport.Controller.Connection(path);
                    }
                    firmwareSingleUser=path;firmwareBoot=null;firmwareInstalled=null;
                    firmwareMessage="KD запущена после подтверждённой ROM записи.";
                }
                // Clean deliberately stays in ROM. Preserve its port guard
                // across application exit until a normal USER return is verified.
                if(!bootstrap&&worker.NeedsUserStart)KdFirmwareRecovery.Complete(Program.DataRoot);
            }catch(Exception ex){
                SaveFirmwareReturnDiagnostic(plan,worker,ex);
                firmwareMessage="Операция не подтверждена: "+ex.Message;
                if(firmwareBoot!=null)firmwareBoot.Fail(firmwareMessage);
                throw;
            }finally{
                firmwareWorker=null;firmwareVerifying=false;firmwareReturnImage=null;firmwareCleanupReturn=false;
                firmwareReturnReady=null;firmwareReturnPath=null;
                firmwareReturnRebindAllowed=false;firmwareReturnRebindPath=null;
                firmwareReturnPriorConnection=firmwareReturnConfirmedConnection=0;
                firmwareReturnIdentityConnection=0;firmwareReturnIdentityBusy=false;
                firmwareReturnRebindCount=0;
                firmwareReturnRows=null;firmwareReturnScanError=null;
                firmwareReturnArrivals.Clear();
                if(closing&&firmwareRomHandle!=null){firmwareHandles.Close(firmwareRomHandle);firmwareRomHandle=null;}
            }
            FirmwareUsbChanged();
            await PublishFirmware();
        }
        private async void PublishFirmwareBackground(){await PublishFirmware();}
        private bool ConfirmLegacyReconnect()
        {
            return MessageBox.Show(this,
                "После незавершённой операции полностью отключите USB клавиатуры, затем подключите её снова. Это уже выполнено?",
                "Восстановление KD",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        }
        private async Task BootLegacyFirmware(KdFirmwareInspection installed=null,string inspectedPath=null,uint inspectedConnection=0,
            KdUsbLocation selected=null,uint selectedConnection=0,bool resumeCachedRom=false)
        {
            var source=selected??firmwareLegacy;if(source==null)return;
            bool verifiedSession=firmwareWorkflow.Busy&&firmwareUserPath!=null&&serviceTransport!=null&&
                serviceTransport.Controller.Connection(firmwareUserPath)==firmwareUserConnection&&serviceTransport.Controller.CanEnterBoot(firmwareUserPath);
            bool recoveryPending=KdFirmwareRecovery.Pending(Program.DataRoot);
            bool confirmReconnect=recoveryPending&&!verifiedSession;
            if(confirmReconnect&&!resumeCachedRom&&!ConfirmLegacyReconnect())return;
            var controller=serviceTransport==null?null:serviceTransport.Controller;
            bool ownMaintenance=controller!=null&&!controller.FirmwareMaintenance;
            firmwareSelecting=true;
            string reservedPath=null;uint reservedConnection=0,sourceConnection=0;
            KdRomWorker handoff=null;KdBootBinding binding=null;
            Task relayClosed=null;bool pauseRequested=false,createdRecovery=false;
            try{
                if(ownMaintenance)controller.SetFirmwareMaintenance(true);
                await PublishFirmware();
                var oldRelay=legacyLcd;StopLegacyLcd();
                relayClosed=oldRelay==null?null:oldRelay.ClosedTask;
                if(relayClosed!=null&&await Task.WhenAny(relayClosed,Task.Delay(5000))!=relayClosed)
                    throw new IOException("Дождитесь завершения предыдущего обмена LCD.");
                // No MVE2 SET_FEATURE may race the FF13 control status/ROM entry.
                string modern=FirmwareKdEndpoint();
                if(installed!=null&&(modern==null||!String.Equals(modern,inspectedPath,StringComparison.OrdinalIgnoreCase)||
                    controller.Connection(modern)!=inspectedConnection))
                    throw new IOException("Подключение KD после чтения разметки изменилось.");
                sourceConnection=controller==null?0:controller.Connection(source.Path);
                if(selectedConnection!=0&&sourceConnection!=selectedConnection)
                    throw new IOException("Подключение служебной KD изменилось.");
                if(sourceConnection!=0){
                    if(modern!=null&&!String.Equals(modern,source.Path,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Подключение KD неоднозначно.");
                    modern=source.Path;
                }
                if(modern!=null){
                    uint connection=controller.Connection(modern);
                    var idle=Stopwatch.StartNew();
                    while(!controller.CanReserveLegacyBoot(modern)){
                        if(closing||controller.Connection(modern)!=connection||idle.ElapsedMilliseconds>=5000)
                            throw new IOException("Незавершённый обмен KD: переход в BOOT не отправлен.");
                        await Task.Delay(20);
                    }
                    if(!controller.ReserveLegacyBoot(modern,connection))
                        throw new IOException("Не удалось освободить общий канал KD для BOOT.");
                    reservedPath=modern;reservedConnection=connection;
                }
                if(serviceTransport!=null){
                    pauseRequested=true;
                    Task<bool> drained=serviceTransport.PauseLegacyBootEvents(source.Path,sourceConnection);
                    if(await Task.WhenAny(drained,Task.Delay(5000))!=drained||!await drained)
                        throw new IOException("Не удалось закрыть событийный канал KD. Переход в BOOT не отправлен.");
                }
                if(closing)return;
                ulong revision=firmwareUsbRevision;
                var rows=await Task.Run(delegate{return KdFirmwareDiscovery.Capture(firmwareHandles);});
                if(closing)return;
                if(revision!=firmwareUsbRevision||(controller!=null&&controller.Connection(source.Path)!=sourceConnection)||
                    (reservedPath!=null&&(controller.Connection(reservedPath)!=reservedConnection||controller.BootMode(reservedPath)!=3))||
                    ((selected!=null||firmwareRecoverySource==null)&&
                    !KdBootBinding.IsSingleUserDevice(rows,source)))
                    throw new IOException("Подключение KD изменилось или неоднозначно.");
                binding=KdBootBinding.Begin(rows,source.Path,1,firmwareClock.ElapsedMilliseconds);firmwareBoot=binding;
                RememberKdModelForBoot(binding,source,sourceConnection);
                firmwareInstalled=installed;firmwareLegacy=null;
                KdFirmwareRecovery.Begin(Program.DataRoot,source);
                createdRecovery=!recoveryPending;
                Func<KdLegacyBoot,Task<KdRomWorker>> startHandoff=delegate(KdLegacyBoot mode){
                    var completion=new TaskCompletionSource<KdRomWorker>();
                    handoff=KdRomWorker.LegacyHandoff(firmwareHandles,source,SynchronizationContext.Current,
                        delegate(KdRomWorker finished){completion.TrySetResult(finished);},mode);
                    firmwareWorker=handoff;handoff.Start();return completion.Task;
                };
                var modeForRequest=resumeCachedRom?
                    (confirmReconnect?KdLegacyBoot.ResumeOnly:KdLegacyBoot.ResumeOrHandoff):KdLegacyBoot.Handoff;
                var worker=await startHandoff(modeForRequest);
                if(worker.NeedsLegacyHandoff){
                    if(closing||!ConfirmLegacyReconnect())return;
                    worker=await startHandoff(KdLegacyBoot.Handoff);
                }
                firmwareRomHandle=worker.RetainedHandle;
                if(closing)return;
                if(worker.Error!=null||!worker.RomCompleted)throw new IOException(worker.Error??"Переход в ROM не подтверждён.");
                firmwareBoot.ConfirmHandoff(worker.ConfirmedRom);
                firmwareMessage="KD перешла в ROM на прежнем USB-порту. Доступна прошивка с полной очисткой.";
            }catch(Exception ex){
                firmwareMessage="Переход KD в boot не подтверждён: "+ex.Message;
                if(binding!=null)binding.Fail(firmwareMessage);
            }finally{
                firmwareWorker=null;
                bool unsent=handoff==null||!handoff.RomMayBeActive;
                if(unsent&&reservedPath!=null)controller.CancelUnsentLegacyBoot(reservedPath,reservedConnection);
                if(pauseRequested)serviceTransport.EndLegacyBootEvents(source.Path,sourceConnection,unsent);
                if(ownMaintenance)controller.SetFirmwareMaintenance(false);
                if(unsent){
                    if(binding!=null&&firmwareBoot==binding){firmwareBoot=null;firmwareInstalled=null;}
                    if(createdRecovery){
                        try{KdFirmwareRecovery.Complete(Program.DataRoot);}
                        catch(IOException ex){firmwareMessage+=" Журнал восстановления: "+ex.Message;}
                        catch(UnauthorizedAccessException ex){firmwareMessage+=" Журнал восстановления: "+ex.Message;}
                    }
                    if(relayClosed!=null&&relayClosed.IsCompleted)StartLegacyLcd();
                }
                firmwareSelecting=false;
                if(closing&&firmwareRomHandle!=null){firmwareHandles.Close(firmwareRomHandle);firmwareRomHandle=null;}
            }
            FirmwareUsbChanged();
            await PublishFirmware();
        }
        private async Task RecoverFirmwareBoot()
        {
            var source=firmwareRecoverySource;var endpoint=firmwareRecoveryRom;
            if(source==null||endpoint==null)return;
            firmwareSelecting=true;await PublishFirmware();
            try{
                var completion=new TaskCompletionSource<KdRomWorker>();
                var worker=KdRomWorker.Recover(firmwareHandles,endpoint,SynchronizationContext.Current,
                    delegate(KdRomWorker finished){completion.TrySetResult(finished);});
                firmwareWorker=worker;worker.Start();await completion.Task;
                firmwareRomHandle=worker.RetainedHandle;
                if(closing)return;
                if(worker.Error!=null||!worker.RomCompleted)throw new IOException(worker.Error??"ROM не подтверждён.");
                firmwareBoot=KdBootBinding.Recover(source,endpoint,firmwareClock.ElapsedMilliseconds);
                KdFirmwareRecovery.Begin(Program.DataRoot,source);
                firmwareInstalled=null;firmwareRecoveryRom=null;firmwareLegacy=null;
                firmwareMessage="KD найдена в BOOT. Доступна прошивка.";
            }catch(Exception ex){firmwareMessage="Восстановление KD: "+ex.Message;}
            finally{
                firmwareSelecting=false;firmwareWorker=null;
                if(closing&&firmwareRomHandle!=null){firmwareHandles.Close(firmwareRomHandle);firmwareRomHandle=null;}
            }
            await PublishFirmware();
        }
        private async Task FirmwareActionFromUi(Dictionary<string,object> message)
        {
            object target,operation;
            if(message.TryGetValue("target",out target)&&target is string&&(string)target=="num"){
                await NumFirmwareActionFromUi(message);return;
            }
            if(Program.TestMode||closing||FirmwareBusy||!message.TryGetValue("target",out target)||
                !(target is string)||(string)target!="kd"||!message.TryGetValue("operation",out operation)||
                !(operation is string))return;
            string action=(string)operation;
            if(action!="clean"&&action!="program"&&action!="update"&&action!="boot")return;
            firmwareOperationFailure=null;
            if(action=="clean"){
                object model;
                await RunFullCleanFromUi(message.TryGetValue("model",out model)&&model is string?(string)model:"Auto");return;
            }
            if(action!="boot"){await RunFirmwareOperation(action);return;}
            if(firmwareLegacy!=null)await DetectCleanupModel(firmwareLegacy);
            if(closing||FirmwareBusy)return;
            await BeginFirmwareBoot(false);
        }
        private async Task BeginFirmwareBoot(bool requireInstalledLayout,bool resumeCachedRom=false)
        {
            if(firmwareBoot!=null&&firmwareBoot.Error==null&&firmwareBoot.Rom!=null)return;
            // Every current KD uses the captured FF13/MI03 handoff, including
            // Update after its MVE2 layout read. ROM preserves the USB connection;
            // the retained FF13 handle, not PnP arrival, confirms its live reply.
            if(!requireInstalledLayout&&firmwareRecoveryRom!=null){await RecoverFirmwareBoot();CompleteFirmwareBootWait();return;}
            if(!requireInstalledLayout&&firmwareLegacy!=null){await BootLegacyFirmware(resumeCachedRom:resumeCachedRom);CompleteFirmwareBootWait();return;}
            string path=FirmwareKdEndpoint();
            if(path==null||!serviceTransport.Controller.CanEnterBoot(path)){
                firmwareMessage="Переход недоступен: требуется одно подтверждённое подключение KD без незавершённых операций.";
            }else{
                firmwareSelecting=true;await PublishFirmware();
                try{
                    uint connection=serviceTransport.Controller.Connection(path);ulong revision=firmwareUsbRevision;
                    var rows=await Task.Run(delegate{return KdFirmwareDiscovery.Capture(firmwareHandles);});
                    if(closing)return;
                    var installed=await InspectFirmware(path,connection);
                    if(requireInstalledLayout)KdFirmwarePlan.Update(firmwareKd,installed.Board,installed.Layout);
                    if(revision!=firmwareUsbRevision||connection!=serviceTransport.Controller.Connection(path)||
                        !serviceTransport.Controller.CanEnterBoot(path))throw new InvalidOperationException("Подключение KD изменилось. Повторите действие.");
                    if(firmwareLegacy!=null){
                        await BootLegacyFirmware(installed,path,connection);CompleteFirmwareBootWait();return;
                    }
                    if(!String.Equals(KdBootBinding.SingleUserEndpoint(rows),path,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Подключите только одну KD для выбора прошивки.");
                    firmwareBoot=KdBootBinding.Begin(rows,path,connection,firmwareClock.ElapsedMilliseconds);
                    firmwareInstalled=installed;
                    KdFirmwareRecovery.Begin(Program.DataRoot,firmwareBoot.Source);
                    firmwareMessage="Ожидание KD в boot на прежнем USB-порту. Стирание не запрашивалось.";
                    if(!serviceTransport.Controller.EnterBoot(path,connection)){
                        firmwareBoot.Fail("Запрос перехода в boot не отправлен.");firmwareMessage=firmwareBoot.Error;
                    }else{WatchFirmwareDeadline(firmwareBoot);FirmwareUsbChanged();}
                }catch(Exception ex){firmwareMessage=ex.Message;}
                finally{firmwareSelecting=false;}
            }
            ObserveFirmwareBoot();CompleteFirmwareBootWait();await PublishFirmware();
        }

        private async Task RefreshFirmwareStatus(Dictionary<string,object> message)
        {
            object target;
            if(message.TryGetValue("target",out target)&&Object.Equals(target,"kd")&&
                !closing&&!FirmwareBusy&&!firmwareCaptureBusy&&firmwareMetadataError!=null){
                firmwareConnectionCheckRequested=true;
                RequestServiceSnapshot();
            }
            await RefreshNumFirmwareStatus();
            await PublishFirmware();
        }
        private static string FirmwareStatusMessage(string message,string operationFailure,string metadataError)
        {
            if(operationFailure==null)return metadataError??message;
            return metadataError==null?operationFailure:operationFailure+" "+metadataError;
        }

        private Task firmwareStatusAfterPair;
        private async void RefreshAfterKdPairExchange(Task exchange)
        {
            if(exchange==null || exchange==firmwareStatusAfterPair)return;
            firmwareStatusAfterPair=exchange;
            try{await exchange;}catch(Exception){ /* The pair operation reports its own failure. */ }
            if(firmwareStatusAfterPair!=exchange)return;
            firmwareStatusAfterPair=null;
            if(closing || serviceSuspended || IsDisposed)return;
            try{await PublishFirmware();}catch(Exception error){LogWindowError("Обновление состояния прошивки KD87A",error);}
        }
        private async Task PublishFirmware()
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            FinishPendingServiceWake();
            ObserveFirmwareUpdateVersions();
            if(firmwareNumCaptureDirty&&!FirmwareBusy)StartNumFirmwareCapture();
            await PublishNumFirmware();
            if(closing||IsDisposed||web.CoreWebView2==null)return;
            if(!firmwarePublishWatching){
                web.CoreWebView2.NavigationStarting+=delegate{
                    firmwarePublished=null;unchecked{firmwarePublishSequence++;}
                };
                firmwarePublishWatching=true;
            }
            string path=FirmwareKdEndpoint();
            ObserveFirmwareBoot();
            SignalFirmwareReturn();
            bool busy=FirmwareBusy;
            bool rom=!busy&&(firmwareRecoveryRom!=null||
                firmwareBoot!=null&&firmwareBoot.Error==null&&firmwareBoot.Rom!=null);
            bool userReady=path!=null&&serviceTransport.Controller.CanEnterBoot(path);
            // Pair replies normally skip UI publication. If this snapshot
            // caught that short reservation, recompute readiness when it ends.
            if(path!=null&&!userReady&&!busy&&!rom)
                RefreshAfterKdPairExchange(serviceTransport.Controller.PendingKdPairExchange(path));
            bool available=!busy&&(rom||userReady||firmwareLegacy!=null||firmwareRecoveryRom!=null);
            bool canClean=!busy&&serviceTransport!=null&&FullCleanEndpoint()!=null;
            string installedVersion=firmwareCurrentVersion;
            if(path!=null){
                var controller=serviceTransport.Controller;
                if(controller.CleanupRuntimeConfirmed(path,controller.Connection(path)))
                    installedVersion="Служебная очистка";
                else if(installedVersion==KdBootBinding.SharedRevisionLabel&&controller.DisplayResourcesReady(path))
                    installedVersion=KdFirmwareImage.StockBetaVersion(KdFirmwarePlan.CleanupRevision);
            }
            var snapshot=new {
                target="kd",busy=busy,
                file=firmwareKd==null?"":firmwareKd.FileName,
                chosenDescription=firmwareKd==null||firmwareKdPublication==null?"":firmwareKdPublication.Description,
                version=firmwareKd==null?"":FirmwareUpdateVersions.KdPublishedVersion(firmwareKd),
                installedVersion=rom?"BOOT":installedVersion,
                sha256=firmwareKd==null?"":firmwareKd.Sha256,
                message=FirmwareStatusMessage(firmwareMessage,firmwareOperationFailure,firmwareMetadataError),
                canRetryMetadata=!busy&&!firmwareCaptureBusy&&firmwareMetadataError!=null,
                canBoot=!busy&&!rom&&(userReady||firmwareLegacy!=null||firmwareRecoveryRom!=null),
                canClean=canClean,canProgram=available&&firmwareKd!=null,
                canUpdate=!busy&&firmwareKd!=null&&!firmwareKd.IsStockBeta&&((rom&&firmwareInstalled!=null)||userReady)
            };
            string json=Program.Json.Serialize(snapshot);
            if(json==firmwarePublished)return;
            uint sequence=unchecked(++firmwarePublishSequence);
            firmwarePublished=json;
            if(!await SendFirmwareStatus(json)&&sequence==firmwarePublishSequence)firmwarePublished=null;
        }

        private async Task<bool> SendFirmwareStatus(string json)
        {
            try{
                return await web.ExecuteScriptAsync("(()=>{if(!window.__nativeFirmwareStatus)return false;window.__nativeFirmwareStatus("+json+");return true;})()")=="true";
            }catch(InvalidOperationException){return false;}
            catch(System.Runtime.InteropServices.COMException){return false;}
        }

    }
}
