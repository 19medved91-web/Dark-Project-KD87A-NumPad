using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MedvedControl.EventProtocol;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private WindowsHidTransport serviceTransport;
        private HidDiscoveryState serviceDiscovery;
        private Guid serviceClass;
        private LcdClockEvents serviceClockEvents;
        private IntPtr serviceNotification;
        private bool serviceBusy,serviceDirty,serviceSuspended,servicePublishing,servicePublishDirty;
        private bool serviceStopped,serviceWakePending;
        private CancellationTokenSource serviceGenericSnapshot,serviceSnapshotRetry;
        private bool serviceRetryUsed;
        private string serviceDiscoveryError,servicePublished;
        private readonly Dictionary<string,string> serviceErrors=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        private void StartService()
        {
            if(Program.TestMode||closing||serviceTransport!=null)return;
            int? initialOffset=null;
            try {initialOffset=(int)SampleServiceClock().Offset.TotalMinutes;} catch(Exception) {}
            serviceClockEvents=new LcdClockEvents(initialOffset);
            windowsLightingSettings=new WindowsLightingSettings(SynchronizationContext.Current,delegate(bool policy){
                if(policy)WindowsLightingPolicyChanged();
                PublishService();
                NumWindowsSettingsChanged();
            });
            serviceTransport=new WindowsHidTransport(SynchronizationContext.Current,ServiceEndpointChanged,SampleServiceClock);
            StartNumBrightnessSync();
            serviceFn=new FnUiBridge(serviceTransport.Controller,PublishFnResult);
            serviceRgb=new RgbUiBridge(serviceTransport.Controller,PublishRgbResult,PrepareRgbWindowsPolicy);
            serviceDiscovery=new HidDiscoveryState(
                delegate(HidPresenceEntry entry)
                {
                    serviceErrors.Remove(entry.Path);
                    try { serviceTransport.Connect(entry.Path,entry.Target,null); }
                    catch(Exception ex) { serviceErrors[entry.Path]=ex.Message;QueueServiceRetry(); }
                },
                delegate(string path){serviceTransport.Remove(path);serviceErrors.Remove(path);initialKdReconnects.Remove(path);});
            serviceNotification=WindowsHidDiscovery.Subscribe(Handle,out serviceClass);
            if(serviceNotification==IntPtr.Zero)serviceDiscoveryError="HID notifications unavailable; automatic refresh is unavailable";
            RequestServiceSnapshot();
            SeedUsbFlashVolumes();
            StartLegacyLcd();
        }
        private void ServiceEndpointChanged(string path,string error)
        {
            // The final close notification often arrives after PnP has removed
            // the path, or while the replacement is still opening.
            if(serviceDiscovery!=null&&serviceDiscovery.Contains(path)){
                if(error==null)serviceErrors.Remove(path);
                else if(error!="Disconnected"||!serviceErrors.ContainsKey(path))serviceErrors[path]=error;
                if(serviceTransport.MissingEndpoint(path))QueueServiceRetry();
            }
            PublishService();
        }
        private void RequestServiceSnapshot()
        {
            CancelGenericServiceSnapshot();
            ResetServiceRetry();
            FirmwareUsbChanged();
            if(serviceDiscovery==null||closing||serviceSuspended||serviceStopped)return;
            serviceDiscovery.Invalidate();serviceDirty=true;CaptureService();
        }
        private void ResetServiceRetry()
        {
            var pending=serviceSnapshotRetry;serviceSnapshotRetry=null;serviceRetryUsed=false;
            if(pending!=null)pending.Cancel();
        }
        private async void QueueServiceRetry()
        {
            if(serviceRetryUsed||serviceDiscovery==null||closing||serviceSuspended||serviceStopped)return;
            serviceRetryUsed=true;
            var pending=new CancellationTokenSource();serviceSnapshotRetry=pending;
            try{
                // One settling read after an incomplete enumeration or failed open.
                // Only a new PnP/wake/request may start another recovery.
                await Task.Delay(500,pending.Token);
                if(serviceSnapshotRetry!=pending||closing||serviceSuspended||serviceStopped)return;
                serviceDiscovery.Invalidate();serviceDirty=true;CaptureService();
            }catch(OperationCanceledException){}
            finally{if(serviceSnapshotRetry==pending)serviceSnapshotRetry=null;pending.Dispose();}
        }
        private async void QueueGenericServiceSnapshot()
        {
            if(serviceGenericSnapshot!=null||closing||serviceSuspended||serviceStopped)return;
            var pending=new CancellationTokenSource();
            serviceGenericSnapshot=pending;
            try
            {
                await Task.Delay(120,pending.Token);
                if(serviceGenericSnapshot!=pending)return;
            }
            catch(OperationCanceledException) { return; }
            finally
            {
                if(serviceGenericSnapshot==pending)serviceGenericSnapshot=null;
                pending.Dispose();
            }
            if(!closing&&!serviceSuspended&&!serviceStopped)RequestServiceSnapshot();
        }
        private void CancelGenericServiceSnapshot()
        {
            var pending=serviceGenericSnapshot;
            serviceGenericSnapshot=null;
            if(pending!=null)pending.Cancel();
        }
        private async void CaptureService()
        {
            if(serviceBusy||closing||serviceSuspended)return;serviceBusy=true;
            try
            {
                // Consume each invalidation once, including notifications queued during a capture.
                while(serviceDirty&&!closing&&!serviceSuspended)
                {
                    serviceDirty=false;ulong revision=serviceDiscovery.Revision;
                    HidDiscoverySnapshot snapshot=await Task.Run(delegate{return WindowsHidDiscovery.Capture();});
                    if(closing||serviceSuspended)return;
                    if(revision!=serviceDiscovery.Revision)continue;
                    bool applied=serviceDiscovery.Apply(revision,snapshot,serviceTransport.MissingEndpoint);
                    if(!applied||Array.Exists(snapshot.UncertainPaths,path=>PhysicalKeyboard.Classify(path)!=null))
                        QueueServiceRetry();
                    windowsLightingSettings.ApplyDiscovery(applied?snapshot:null);
                    serviceDiscoveryError=!snapshot.Ok?snapshot.Error:!applied?"Inconsistent HID collection metadata":serviceNotification==IntPtr.Zero?"HID notifications unavailable; automatic refresh is unavailable":null;
                    if(applied&&snapshot.Ok){
                        ObserveNumControlPaths(snapshot);
                        if(windowsLightingSettings.AcknowledgePolicyRefresh())WindowsLightingPolicyChanged();
                        else ObserveKdPolicyIdentity();
                    }
                    PublishService();
                }
            }
            catch(Exception ex) {
                if(!serviceDirty&&!closing&&!serviceSuspended&&!serviceStopped){
                    serviceDiscoveryError=ex.Message;QueueServiceRetry();PublishService();
                }
            }
            finally {
                serviceBusy=false;
                if(!closing&&!serviceSuspended&&!serviceStopped){
                    if(serviceDirty)CaptureService();
                    else ObserveGmsPair();
                }
            }
        }
        private async void PublishService()
        {
            ObserveKdWindowsOwner();
            RefreshPendingKdLighting();
            ObserveGmsPair();
            ObserveNumMacroRelay();
            ResumeNumBrightnessSync();
            // The installer publishes explicit percentage changes itself. Do not
            // serialize/inject a complete UI snapshot for every27-byte receipt.
            if(firmwareGraphicsBusy)return;
            ObserveInstalledTheme();
            ObserveLightingOperation();
            ResumeLinkedWindowsMode();
            if(serviceFn!=null)serviceFn.Observe();
            if(serviceRgb!=null)serviceRgb.Observe();
            ResumeKdRgbRecovery();
            ResumeInitialKdRead();
            if(numToggleIdle!=null && !NumInputSettingsBusy)numToggleIdle.TrySetResult(true);
            ConsiderSoftwareUpdateInstall();
            if(closing||IsDisposed||serviceDiscovery==null||web.CoreWebView2==null)return;
            servicePublishDirty=true;if(servicePublishing)return;servicePublishing=true;
            try
            {
                while(servicePublishDirty&&!closing&&!IsDisposed)
                {
                    servicePublishDirty=false;
                    try{await PublishServiceSnapshot();}
                    catch(Exception){servicePublished=null;}
                }
            }
            finally { servicePublishing=false; }
        }
        private async Task PublishServiceSnapshot()
        {
            await PublishFirmware();
            var rows=new List<object>();var profilePaths=new List<string>();
            foreach(HidPresenceEntry entry in serviceDiscovery.Entries)
            {
                string error;serviceErrors.TryGetValue(entry.Path,out error);if(entry.Target==1)profilePaths.Add(entry.Path);
                rows.Add(new{target=entry.Target==1?"KD":"NUM",connection=serviceTransport.Controller.Connection(entry.Path),connected=serviceTransport.Controller.Connection(entry.Path)!=0,ready=serviceTransport.Controller.Ready(entry.Path),clock=serviceTransport.Controller.ClockSynchronized(entry.Path),clockError=serviceTransport.Controller.ClockError(entry.Path),macroMaximum=serviceTransport.Controller.MacroCapacity(entry.Path),macroDirectKeys=serviceTransport.Controller.MacroDirectKeys(entry.Path),lighting=LightingRow(entry.Path),rgb=RgbRow(entry.Path),media=serviceTransport.Controller.MediaSupported(entry.Path),keyIndicators=serviceTransport.Controller.KeyIndicatorFlags(entry.Path),themeFormat=serviceTransport.Controller.StoreThemeFormat(entry.Path),error=error});
            }
            string json=Program.Json.Serialize(new{devices=rows.ToArray(),windowsLighting=WindowsLightingRow(),error=serviceDiscoveryError,lcd=legacyLcdStatus,maintenance=FirmwareBusy,numBackgroundBusy=NumInputSettingsBusy&&!rgbSaveWaitingForNum});
            if(json!=servicePublished){
                await web.ExecuteScriptAsync("window.__nativeService&&window.__nativeService("+json+")");
                servicePublished=json;
            }
            foreach(string path in profilePaths)await PublishRgbProfileData(path);
        }
        private void FinishServiceWake(bool missedSuspend)
        {
            serviceWakePending=false;
            if(missedSuspend){
                // USB paths and firmware epochs can survive sleep. A new host connection
                // makes both profile snapshots authoritative again, even with identical revisions.
                serviceSuspended=true;
                SuspendGmsPair();
                serviceDiscovery.Reset();
            }
            ResumeGmsPair();
            serviceSuspended=false;
            serviceTransport.Controller.ClockChanged();
            RequestServiceSnapshot();StartLegacyLcd();SeedUsbFlashVolumes();
        }
        private void FinishPendingServiceWake()
        {
            if(!serviceWakePending||closing||serviceStopped||serviceSuspended||FirmwareBusy||driverBusy||
                lightingOperation!=null||kdWindowsOwner!=null||numBrightnessRunning||numWindowsOperation||
                serviceRgb!=null&&serviceRgb.Busy||serviceTransport.Controller.FirmwareMaintenance||
                serviceTransport.Controller.SoftwareUpdateWritesPending||firmwareNumPreservation!=null)return;
            FinishServiceWake(true);
        }
        private void ServiceWindowMessage(ref Message message)
        {
            LegacyLcdMessage(ref message);
            if(serviceTransport==null)return;
            if(message.Msg==0x16)
            {
                bool ending=message.WParam!=IntPtr.Zero;uint flags=unchecked((uint)message.LParam.ToInt64());
                serviceTransport.EndSession(ending,flags);
                if(ending){CancelKdWindowsOwner();CancelGenericServiceSnapshot();ResetServiceRetry();StopFirmware();usbFlashArrivals.Reset();serviceSuspended=true;serviceDirty=false;serviceDiscovery.Stop();}
                return;
            }
            if(closing)return;
            // Theme notifications refresh preview metadata only, never HID state.
            if((message.Msg==0x320||message.Msg==0x31a||message.Msg==0x1a)&&!serviceSuspended&&windowsLightingSettings!=null)
                if(windowsLightingSettings.ThemeChanged())PublishService();
            if((message.Msg==0x1e||message.Msg==0x1a)&&!serviceSuspended)
            {
                int offset;
                try {offset=(int)SampleServiceClock().Offset.TotalMinutes;}
                catch(Exception) {return;} // A later real event may recover; HID remains usable.
                if(serviceClockEvents.Observe(message.Msg,offset)){serviceTransport.Controller.ClockChanged();PublishService();}
                return;
            }
            if(message.Msg==0x219)
            {
                int reason=message.WParam.ToInt32();
                if(UsbFlashMessage(reason,message.LParam))return;
                if(reason==7){
                    if(pairTopologyDelay!=null)SettlePairTopology();
                    if(FirmwareBusy||firmwareBoot!=null||firmwareNumPreservation!=null||
                        cleanupPreparing||firmwareRecoveryRom!=null||StockFirmwareReturning)
                        RequestServiceSnapshot();
                    else
                        QueueGenericServiceSnapshot();
                    return;
                }
                if(reason==0x8000||reason==0x8004)
                {
                    string path=WindowsHidDiscovery.NotificationPath(message.LParam,serviceClass);
                    if(path==null){
                        string parent=WindowsHidDiscovery.NotificationPath(message.LParam,UsbPresence.DeviceInterfaceClass);
                        if(UsbPresence.Classify(LegacyLcd.UsbNotifications.NodeFromLink(parent))=="NUM")
                            QueueGenericServiceSnapshot();
                        return;
                    }
                    if(!serviceSuspended && (PhysicalKeyboard.Classify(path)=="KD" || NumControlPath(path)))SettlePairTopology();
                    if(reason==0x8004)GmsPairRemoved(path);
                    FirmwareHidChanged(path,reason==0x8000);
                    if(reason==0x8004){CalculatorNumRemoved(path);numControlPaths.Remove(path);serviceDiscovery.Remove(path);PublishService();}
                    RequestServiceSnapshot();
                }
            }
            else if(message.Msg==0x218)
            {
                int reason=message.WParam.ToInt32();
                if(reason==4){
                    serviceWakePending=false;serviceSuspended=true;
                    CancelGenericServiceSnapshot();ResetServiceRetry();
                    SuspendGmsPair();
                    StopFirmware();usbFlashArrivals.Reset();serviceDirty=false;serviceDiscovery.Reset();PublishService();
                }
                else if(reason==18||reason==7&&serviceSuspended){
                    // Windows sends 18 for every wake, then optionally 7 for user interaction.
                    if(serviceSuspended)FinishServiceWake(false);
                    else{serviceWakePending=true;FinishPendingServiceWake();}
                }
            }
        }
        private void StopService()
        {
            if(serviceStopped)return;
            serviceStopped=true;
            CancelKdWindowsOwner();
            CancelGenericServiceSnapshot();ResetServiceRetry();
            if(numMacroCancel!=null)numMacroCancel.Cancel();
            StopNumBrightnessSync();
            if(mediaCancel!=null)mediaCancel.Cancel();
            StopFirmware();
            StopLegacyLcd();
            usbFlashArrivals.Reset();
            serviceDirty=false;
            if(serviceFn!=null)serviceFn.Stop();
            if(serviceRgb!=null)serviceRgb.Stop();
            FinishLightingOperation(false,"Операция прервана при закрытии ПО");
            if(windowsLightingSettings!=null)windowsLightingSettings.Dispose();
            if(serviceTransport!=null)serviceTransport.Close();
            if(serviceDiscovery!=null)serviceDiscovery.Stop();
        }
        private void RequestClockFromUi()
        {
            if(Program.TestMode||closing||FirmwareBusy||serviceTransport==null)return;
            serviceTransport.Controller.ClockChanged();
            if(legacyLcd!=null)legacyLcd.ClockChanged();
            PublishService();
        }
        private static DateTimeOffset SampleServiceClock()
        {
            // Refresh this process's time-zone cache on a real event or immediately
            // before a queued synchronization. Never modify the system clock.
            TimeZoneInfo.ClearCachedData();return DateTimeOffset.Now;
        }
        private void DisposeService()
        {
            StopService();
            if(serviceNotification!=IntPtr.Zero){WindowsHidDiscovery.UnregisterDeviceNotification(serviceNotification);serviceNotification=IntPtr.Zero;}
        }
    }
}
