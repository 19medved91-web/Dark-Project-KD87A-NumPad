using System;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private EventController numBrightnessController;
        private bool numBrightnessRunning;
        private int? numBrightnessDesired,fnWindowsLevel;
        private uint numBrightnessVersion,numBrightnessConnection,kdBrightnessConnection;
        private string kdBrightnessPath,kdBrightnessEpoch,numBrightnessStatus;
        private bool kdBrightnessWindows,kdBrightnessApplied;

        private void StartNumBrightnessSync()
        {
            StopNumBrightnessSync();
            if(Program.TestMode||serviceTransport==null)return;
            numBrightnessController=serviceTransport.Controller;
            numBrightnessController.RgbProfileEvent+=NumBrightnessProfileEvent;
            numBrightnessController.FnBrightnessIntentEvent+=NumBrightnessIntentEvent;
        }
        private void StopNumBrightnessSync()
        {
            if(numBrightnessController!=null){
                numBrightnessController.RgbProfileEvent-=NumBrightnessProfileEvent;
                numBrightnessController.FnBrightnessIntentEvent-=NumBrightnessIntentEvent;
            }
            numBrightnessController=null;numBrightnessDesired=fnWindowsLevel=null;
            unchecked{numBrightnessVersion++;}
        }
        private bool NumBrightnessContext(string path,uint connection,string epoch,bool windows)
        {
            if(closing||serviceSuspended||Program.TestMode||serviceTransport==null||serviceDiscovery==null)return false;
            var controller=serviceTransport.Controller;
            if(controller!=numBrightnessController||controller.Connection(path)!=connection||controller.RgbProfileEpoch(path)!=epoch||!controller.Ready(path))return false;
            int count=0;
            foreach(var row in serviceDiscovery.Entries)if(row.Target==1){count++;if(!String.Equals(row.Path,path,StringComparison.OrdinalIgnoreCase))return false;}
            LightingStatus lighting=controller.LightingActual(path);
            return count==1&&!controller.LightingPending(path)&&lighting!=null&&lighting.Owner==(windows?2:1);
        }
        private void NumBrightnessProfileEvent(string path,uint connection,RgbProfileState previous,RgbProfileState next)
        {
            if(previous==null||next==null||next.Selected>2||previous.Selected>2)return;
            if(numBrightnessController.FnBrightnessSupported(path)==true)return;
            string epoch=numBrightnessController.RgbProfileEpoch(path);
            // E1 is confirmed MEDVED state, not a Windows key-press intent.
            if(!NumBrightnessContext(path,connection,epoch,false))return;
            int level=next.Brightness[next.Selected];
            if(level==previous.Brightness[previous.Selected])return;
            fnWindowsLevel=null;QueueNumBrightness(path,connection,epoch,false,level);
        }
        private int? KdWindowsBrightnessLevel(string path)
        {
            if(windowsLightingSettings==null||windowsLightingSettings.GlobalEnabled!=true)return null;
            WindowsLightingDeviceState found=null;
            foreach(var row in windowsLightingSettings.States)if(row.target=="KD"){
                if(found!=null)return null;found=row;
            }
            if(found==null||!found.known||!found.enabled||!found.brightnessKnown||!found.brightness.HasValue)return null;
            return Math.Max(0,Math.Min(5,(found.brightness.Value+10)/20));
        }
        private void NumBrightnessIntentEvent(string path,uint connection,string epoch,FnBrightnessIntent intent)
        {
            if(NumBrightnessContext(path,connection,epoch,false)){
                fnWindowsLevel=null;
                if(numBrightnessDesired==intent.MedvedLevel&&!kdBrightnessWindows&&numBrightnessConnection==numRgbConnection&&kdBrightnessPath==path&&kdBrightnessConnection==connection&&kdBrightnessEpoch==epoch)return;
                var actual=numRgbActual;
                if(!NumWindowsSyncBusy&&!NumWindowsPreferredForSync&&actual!=null&&actual.Supported&&!actual.ObjectJob&&actual.Error==0&&!actual.WindowsPreferred&&actual.Selected<3&&
                    (actual.ValidMask&(1<<actual.Selected))!=0&&actual.Brightness[actual.Selected]==intent.MedvedLevel&&!numBrightnessRunning&&!numBrightnessDesired.HasValue)return;
                QueueNumBrightness(path,connection,epoch,false,intent.MedvedLevel);return;
            }
            if(!NumBrightnessContext(path,connection,epoch,true))return;
            int? before=fnWindowsLevel??KdWindowsBrightnessLevel(path);
            if(!before.HasValue){NumBrightnessMessage("KD: яркость Windows не подтверждена; Fn не передан на NUM.");return;}
            // The decoder already checked every sequence and composed only
            // consecutive transforms. Apply once, then coalesce absolute goals.
            int level=intent.Apply(before.Value);fnWindowsLevel=level;
            QueueNumBrightness(path,connection,epoch,true,level);
        }
        private void QueueNumBrightness(string path,uint connection,string epoch,bool windows,int level)
        {
            if(level<0||level>5)return;
            kdBrightnessPath=path;kdBrightnessConnection=connection;kdBrightnessEpoch=epoch;kdBrightnessWindows=windows;
            kdBrightnessApplied=false;
            numBrightnessConnection=numRgbConnection;numBrightnessDesired=level;
            unchecked{numBrightnessVersion++;}
            ResumeNumBrightnessSync();
        }
        private void ResumeNumBrightnessSync()
        {
            if(closing||serviceSuspended||Program.TestMode||numBrightnessController==null)return;
            if(!numBrightnessRunning&&!numBrightnessDesired.HasValue)fnWindowsLevel=null;
            if(serviceDiscovery!=null)foreach(var row in serviceDiscovery.Entries)if(row.Target==1){
                LightingStatus lighting=numBrightnessController.LightingActual(row.Path);
                if(lighting!=null&&lighting.Owner==2&&numBrightnessController.FnBrightnessSupported(row.Path)==false)
                    NumBrightnessMessage(numBrightnessController.FnBrightnessError(row.Path)??"Синхронизация Fn в Windows требует KD 0.0.73.");
            }
            if(numBrightnessRunning||!numBrightnessDesired.HasValue)return;
            FlushNumBrightnessSync();
        }
        private bool SetKdWindowsBrightnessFromSync(int level)
        {
            if(!NumBrightnessContext(kdBrightnessPath,kdBrightnessConnection,kdBrightnessEpoch,true)||windowsLightingSettings==null)return false;
            HidPresenceEntry selected=null;
            foreach(var row in serviceDiscovery.Entries)if(row.Target==1){if(selected!=null)return false;selected=row;}
            if(selected==null)return false;
            windowsLightingSettings.Refresh();
            if(!KdWindowsBrightnessLevel(kdBrightnessPath).HasValue)return false;
            windowsLightingSettings.SetDeviceBrightness(selected,level*20,windowsLightingSettings.Revision);
            return true;
        }
        private async void FlushNumBrightnessSync()
        {
            if(numBrightnessRunning)return;
            numBrightnessRunning=true;uint worked=numBrightnessVersion;
            try{
                while(numBrightnessDesired.HasValue){
                    worked=numBrightnessVersion;
                    if(!NumBrightnessContext(kdBrightnessPath,kdBrightnessConnection,kdBrightnessEpoch,kdBrightnessWindows)){
                        numBrightnessDesired=fnWindowsLevel=null;return;
                    }
                    int level=numBrightnessDesired.Value;
                    // KD and NUM share the Windows registry revision. A
                    // current owner transaction completes before either write.
                    if(NumWindowsSyncBusy)return;
                    // KD is the source of a Windows Fn intent. Its own write
                    // must not depend on a NumPad being connected or ready.
                    if(kdBrightnessWindows&&!kdBrightnessApplied&&!SetKdWindowsBrightnessFromSync(level)){
                        numBrightnessDesired=null;NumBrightnessMessage("KD: состояние яркости Windows изменилось; Fn не применён.");return;
                    }
                    kdBrightnessApplied=true;
                    if(kdBrightnessWindows)fnWindowsLevel=null;
                    if(numBrightnessConnection!=numRgbConnection){numBrightnessDesired=null;return;}
                    if(firmwareNumCaptureBusy)return;
                    var actual=numRgbActual;
                    if(actual==null||!actual.Supported||actual.ObjectJob||actual.Error!=0)return;
                    bool windows=NumWindowsPreferredForSync||actual.WindowsPreferred;
                    if(windows&&!NumWindowsBrightnessAvailable)return;
                    numBrightnessDesired=null;
                    bool applied=windows?await SetNumWindowsBrightnessFromSync(level*20):await SetNumMedvedBrightnessFromSync(level);
                    if(!applied&&worked==numBrightnessVersion){NumBrightnessMessage("NUM: яркость Fn не подтверждена.");return;}
                    if(applied)NumBrightnessMessage("Яркость NUM согласована с KD.");
                }
            }catch(Exception error){numBrightnessDesired=null;NumBrightnessMessage(error.Message);}
            finally{
                numBrightnessRunning=false;
                // A new accepted source event may have arrived during one
                // write. This is completion-driven work, never an idle poll.
                if(numBrightnessDesired.HasValue&&worked!=numBrightnessVersion)ResumeNumBrightnessSync();
            }
        }
        private async Task<bool> SetNumMedvedBrightnessFromSync(int level)
        {
            var actual=numRgbActual;uint connection=numRgbConnection;
            if(level<0||level>5||NumBackgroundBlocked||actual==null||!actual.Supported||actual.Selected<0||actual.Selected>2||actual.ObjectJob||actual.Error!=0||
                actual.WindowsPreferred||NumWindowsPreferredForSync||(actual.ValidMask&(1<<actual.Selected))==0)return false;
            var worker=new NumRomWorker();var cancellation=new CancellationTokenSource();
            firmwareNumWorker=worker;firmwareNumCancellation=cancellation;numRgbOperation=true;
            numBackgroundOperation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            NumRgbState result=null;string error=null;bool applied=false;
            try{
                if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();
                await firmwareNumCaptureTask;cancellation.Token.ThrowIfCancellationRequested();
                result=await worker.SetRgbLevelsImmediate(actual.Selected,1,level,actual.Speed[actual.Selected],actual.Enabled[actual.Selected],cancellation.Token,actual.Epoch);
                if(connection!=numRgbConnection||closing||serviceSuspended)throw new InvalidOperationException("Подключение NUM изменилось во время Fn.");
                numRgbActual=result;NumWindowsRgbObserved(result);applied=true;
            }catch(OperationCanceledException){error="Передача яркости Fn остановлена.";}
            catch(Exception ex){error=ex.Message;}
            finally{
                worker.Dispose();cancellation.Dispose();
                if(firmwareNumWorker==worker){firmwareNumWorker=null;firmwareNumCancellation=null;}
                numRgbOperation=false;
                CompleteNumBackgroundOperation();
            }
            if(!closing){await PublishNumRgb(0,"levels",error==null,error,connection,result);await PublishFirmware();PublishService();}
            return applied;
        }
        private async void NumBrightnessMessage(string message)
        {
            if(message==numBrightnessStatus)return;numBrightnessStatus=message;
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeNumBrightnessSync&&window.__nativeNumBrightnessSync("+Program.Json.Serialize(new{message})+")");}catch(Exception){}
        }
    }
}
