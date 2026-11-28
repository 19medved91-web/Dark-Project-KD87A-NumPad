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
        private bool serviceStopped;
        private string serviceDiscoveryError,servicePublished;
        private readonly Dictionary<string,string> serviceErrors=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        private void StartService()
        {
            if(Program.TestMode||closing||serviceTransport!=null)return;
            int? initialOffset=null;
            try {initialOffset=(int)SampleServiceClock().Offset.TotalMinutes;} catch(Exception) {}
            serviceClockEvents=new LcdClockEvents(initialOffset);
            windowsLightingSettings=new WindowsLightingSettings(SynchronizationContext.Current,delegate(bool policy){if(policy)RefreshKnownLighting();else PublishService();NumWindowsSettingsChanged(policy);});
            serviceTransport=new WindowsHidTransport(SynchronizationContext.Current,
                delegate(string path,string error){serviceErrors[path]=error;PublishService();},SampleServiceClock);
            StartNumBrightnessSync();
            serviceFn=new FnUiBridge(serviceTransport.Controller,PublishFnResult);
            serviceRgb=new RgbUiBridge(serviceTransport.Controller,PublishRgbResult,PrepareRgbWindowsPolicy);
            serviceDiscovery=new HidDiscoveryState(
                delegate(HidPresenceEntry entry)
                {
                    serviceErrors.Remove(entry.Path);
                    try { serviceTransport.Connect(entry.Path,entry.Target,null); }
                    catch(Exception ex) { serviceErrors[entry.Path]=ex.Message; }
                },
                delegate(string path){serviceTransport.Remove(path);serviceErrors.Remove(path);});
            serviceNotification=WindowsHidDiscovery.Subscribe(Handle,out serviceClass);
            if(serviceNotification==IntPtr.Zero)serviceDiscoveryError="HID notifications unavailable; automatic refresh is unavailable";
            RequestServiceSnapshot();
            SeedUsbFlashVolumes();
            StartLegacyLcd();
        }
        private void RequestServiceSnapshot()
        {
            FirmwareUsbChanged();
            if(serviceDiscovery==null||closing||serviceSuspended)return;
            serviceDiscovery.Invalidate();serviceDirty=true;CaptureService();
        }
        private async void CaptureService()
        {
            if(serviceBusy||closing||serviceSuspended)return;serviceBusy=true;
            try
            {
                // A new iteration requires an actual event received during the preceding capture.
                while(serviceDirty&&!closing&&!serviceSuspended)
                {
                    serviceDirty=false;ulong revision=serviceDiscovery.Revision;
                    HidDiscoverySnapshot snapshot=await Task.Run(delegate{return WindowsHidDiscovery.Capture();});
                    if(closing||serviceSuspended)return;
                    if(revision!=serviceDiscovery.Revision)continue;
                    bool applied=serviceDiscovery.Apply(revision,snapshot);
                    windowsLightingSettings.ApplyDiscovery(applied?snapshot:null);
                    serviceDiscoveryError=!snapshot.Ok?snapshot.Error:!applied?"Inconsistent HID collection metadata":serviceNotification==IntPtr.Zero?"HID notifications unavailable; automatic refresh is unavailable":null;
                    if(applied&&snapshot.Ok)RefreshKnownLighting();else PublishService();
                }
            }
            catch(Exception ex) { serviceDiscoveryError=ex.Message;PublishService(); }
            finally { serviceBusy=false; }
        }
        private async void PublishService()
        {
            ObserveNumMacroRelay();
            ResumeNumBrightnessSync();
            // The installer publishes explicit percentage changes itself. Do not
            // serialize/inject a complete UI snapshot for every27-byte receipt.
            if(firmwareGraphicsBusy)return;
            ObserveLightingOperation();
            if(serviceFn!=null)serviceFn.Observe();
            if(serviceRgb!=null)serviceRgb.Observe();
            ConsiderSoftwareUpdateInstall();
            if(closing||IsDisposed||serviceDiscovery==null||web.CoreWebView2==null)return;
            servicePublishDirty=true;if(servicePublishing)return;servicePublishing=true;
            try
            {
                while(servicePublishDirty&&!closing&&!IsDisposed)
                {
                    servicePublishDirty=false;
                    await PublishFirmware();
                    var rows=new List<object>();var profilePaths=new List<string>();
                    foreach(HidPresenceEntry entry in serviceDiscovery.Entries)
                    {
                        string error;serviceErrors.TryGetValue(entry.Path,out error);if(entry.Target==1)profilePaths.Add(entry.Path);
                        rows.Add(new{target=entry.Target==1?"KD":"NUM",connection=serviceTransport.Controller.Connection(entry.Path),connected=serviceTransport.Controller.Connection(entry.Path)!=0,ready=serviceTransport.Controller.Ready(entry.Path),clock=serviceTransport.Controller.ClockSynchronized(entry.Path),clockError=serviceTransport.Controller.ClockError(entry.Path),macroMaximum=serviceTransport.Controller.MacroCapacity(entry.Path),macroDirectKeys=serviceTransport.Controller.MacroDirectKeys(entry.Path),lighting=LightingRow(entry.Path),rgb=RgbRow(entry.Path),media=serviceTransport.Controller.MediaSupported(entry.Path),keyIndicators=serviceTransport.Controller.KeyIndicatorFlags(entry.Path),themeFormat=serviceTransport.Controller.StoreThemeFormat(entry.Path),error=error});
                    }
                    string json=Program.Json.Serialize(new{devices=rows.ToArray(),windowsLighting=WindowsLightingRow(),error=serviceDiscoveryError,lcd=legacyLcdStatus,maintenance=FirmwareBusy});
                    if(json!=servicePublished){
                    await web.ExecuteScriptAsync("window.__nativeService&&window.__nativeService("+json+")");
                    servicePublished=json;}
                    foreach(string path in profilePaths)await PublishRgbProfileData(path);
                }
            }
            catch(Exception) { servicePublished=null; }
            finally { servicePublishing=false; }
        }
        private void ServiceWindowMessage(ref Message message)
        {
            LegacyLcdMessage(ref message);
            if(serviceTransport==null)return;
            if(message.Msg==0x16)
            {
                bool ending=message.WParam!=IntPtr.Zero;uint flags=unchecked((uint)message.LParam.ToInt64());
                serviceTransport.EndSession(ending,flags);
                if(ending){StopFirmware();usbFlashArrivals.Reset();serviceSuspended=true;serviceDirty=false;serviceDiscovery.Stop();}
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
                if(reason==7){RequestServiceSnapshot();return;}
                if(reason==0x8000||reason==0x8004)
                {
                    string path=WindowsHidDiscovery.NotificationPath(message.LParam,serviceClass);
                    if(path==null)return;
                    FirmwareHidChanged(path,reason==0x8000);
                    if(reason==0x8004){CalculatorNumRemoved(path);serviceDiscovery.Remove(path);PublishService();}
                    RequestServiceSnapshot();
                }
            }
            else if(message.Msg==0x218)
            {
                int reason=message.WParam.ToInt32();
                if(reason==4){StopFirmware();usbFlashArrivals.Reset();serviceSuspended=true;serviceDirty=false;serviceDiscovery.Reset();PublishService();}
                else if(reason==7||reason==18){
                    bool resumed=serviceSuspended;
                    serviceSuspended=false;serviceTransport.Controller.ClockChanged();RequestServiceSnapshot();StartLegacyLcd();
                    if(resumed)SeedUsbFlashVolumes();
                }
            }
        }
        private void StopService()
        {
            if(serviceStopped)return;
            serviceStopped=true;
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
