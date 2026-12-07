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
        private int? fnWindowsLevel;
        private string numBrightnessStatus;
        private CancellationTokenSource numFnCancellation;
        private NumFnChange pendingNumFn;

        private sealed class NumFnChange
        {
            internal string Path,Epoch;
            internal uint KdConnection,NumConnection,NumEpoch,SentPairEpoch,EventRevision;
            internal bool ExplicitPower { get { return EventRevision!=0; } }
            internal int Profile=-1,Fields,Brightness,Speed=1;
            internal bool Select,Enabled,Windows,KdApplied,Mirror,ReadPower,AwaitNum;

            internal static NumFnChange FromProfile(RgbProfileState before,RgbProfileState after,bool includeBrightness)
            {
                int slot=after.Selected;
                var change=new NumFnChange{Profile=slot,Select=before.Selected!=slot,Brightness=after.Brightness[slot],
                    Speed=after.Speed[slot],Enabled=(after.EnabledMask&(1<<slot))!=0};
                if(includeBrightness && before.Brightness[slot]!=change.Brightness)change.Fields|=1;
                if(before.Speed[slot]!=change.Speed)change.Fields|=2;
                if(((before.EnabledMask^after.EnabledMask)&(1<<slot))!=0)change.Fields|=4;
                return change.Select || change.Fields!=0?change:null;
            }
            internal void MergePending(NumFnChange previous)
            {
                if(previous==null || Path!=previous.Path || KdConnection!=previous.KdConnection || Epoch!=previous.Epoch ||
                    NumConnection!=previous.NumConnection || NumEpoch!=previous.NumEpoch || Windows!=previous.Windows ||
                    Mirror!=previous.Mirror || Profile!=previous.Profile)return;
                Select|=previous.Select;
                if((Fields&1)==0)Brightness=previous.Brightness;
                if((Fields&2)==0)Speed=previous.Speed;
                if((Fields&4)==0)Enabled=previous.Enabled;
                if(!ExplicitPower && Enabled==previous.Enabled){
                    EventRevision=previous.EventRevision;SentPairEpoch=previous.SentPairEpoch;
                }
                Fields|=previous.Fields;
            }
            internal int DifferentFields(NumRgbState actual,int slot)
            {
                return Fields&((actual.Brightness[slot]!=Brightness?1:0)|(actual.Speed[slot]!=Speed?2:0)|(actual.Enabled[slot]!=Enabled?4:0));
            }
        }

        private void CancelNumFnMirror()
        {
            if(pendingNumFn!=null){
                if(pendingNumFn.Windows)pendingNumFn.Mirror=false;
                else pendingNumFn=null;
            }
            if(numFnCancellation!=null)numFnCancellation.Cancel();
        }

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
            CancelNumFnMirror();numBrightnessController=null;pendingNumFn=null;fnWindowsLevel=null;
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
        private void SyncConfirmedFnPowerOnEnable()
        {
            if(numBrightnessController==null||serviceDiscovery==null)return;
            HidPresenceEntry kd=null;
            foreach(var row in serviceDiscovery.Entries)if(row.Target==1){if(kd!=null)return;kd=row;}
            if(kd==null)return;
            var state=numBrightnessController.RgbProfiles(kd.Path);
            if(state!=null)NumBrightnessProfileEvent(kd.Path,numBrightnessController.Connection(kd.Path),null,state);
        }
        private void NumBrightnessProfileEvent(string path,uint connection,RgbProfileState previous,RgbProfileState next)
        {
            if(next==null||next.Selected>2||previous!=null&&previous.Selected>2||!gmsPairEnabled)return;
            string epoch=numBrightnessController.RgbProfileEpoch(path);
            int bit=1<<next.Selected;
            bool powerOnly=previous==null||selectingPairRgb||serviceRgb!=null&&serviceRgb.Busy;
            NumFnChange change;
            if(powerOnly){
                if((next.LoadedMask&bit)==0 || previous!=null&&((previous.EnabledMask^next.EnabledMask)&bit)==0)return;
                change=new NumFnChange{Profile=next.Selected,Fields=4,Enabled=(next.EnabledMask&bit)!=0};
            }else change=NumFnChange.FromProfile(previous,next,numBrightnessController.FnBrightnessSupported(path)!=true);
            if(change==null)return;
            // An E1 power edge needs an actual NumPad command. A startup snapshot
            // only reconciles state and may use a matching cached confirmation.
            if(previous!=null && previous.Selected==next.Selected && ((previous.EnabledMask^next.EnabledMask)&bit)!=0)
                change.EventRevision=next.EventRevision;
            if(!NumBrightnessContext(path,connection,epoch,false)){
                if((change.Fields&4)==0 || !WaitingForKdFnPowerOwner(path,connection,epoch))return;
                change.Select=false;change.Fields=4;
            }
            fnWindowsLevel=null;QueueNumBrightness(path,connection,epoch,change);
        }
        private bool WaitingForKdFnPowerOwner(string path,uint connection,string epoch)
        {
            var c=numBrightnessController;
            if(closing || serviceSuspended || !gmsPairEnabled || c==null || serviceTransport==null ||
                serviceTransport.Controller!=c || c.Connection(path)!=connection || c.RgbProfileEpoch(path)!=epoch)return false;
            var lighting=c.LightingActual(path);
            return (lighting==null || lighting.Owner==1) && (!c.Ready(path) || c.LightingPending(path) || lighting==null);
        }
        private bool HasConfirmedFnPower(GmsPairSession pair)
        {
            return pendingNumFn!=null && pendingNumFn.SentPairEpoch==pair.Epoch && pendingNumFn.KdConnection==pair.KdConnection &&
                pendingNumFn.NumConnection==numRgbConnection && (pendingNumFn.Fields&4)!=0;
        }
        private int? KdWindowsBrightnessPercent()
        {
            if(windowsLightingSettings==null||windowsLightingSettings.GlobalEnabled!=true)return null;
            WindowsLightingDeviceState found=null;
            foreach(var row in windowsLightingSettings.States)if(row.target=="KD"){
                if(found!=null)return null;found=row;
            }
            if(found==null||!found.known||!found.enabled||!found.brightnessKnown||!found.brightness.HasValue)return null;
            return found.brightness;
        }
        private void NumBrightnessIntentEvent(string path,uint connection,string epoch,FnBrightnessIntent intent)
        {
            if(NumBrightnessContext(path,connection,epoch,false)){
                fnWindowsLevel=null;
                if(!gmsPairEnabled)return;
                var state=numBrightnessController.RgbProfiles(path);
                QueueNumBrightness(path,connection,epoch,new NumFnChange{Profile=state==null?-1:state.Selected,Fields=1,Brightness=intent.MedvedLevel});
                return;
            }
            if(!NumBrightnessContext(path,connection,epoch,true))return;
            int? percent=KdWindowsBrightnessPercent();
            int? before=fnWindowsLevel??(percent.HasValue?(int?)Math.Max(0,Math.Min(5,(percent.Value+10)/20)):null);
            if(!before.HasValue){NumBrightnessMessage("KD: яркость Windows не подтверждена; Fn не передан на NUM.");return;}
            // The decoder already checked every sequence and composed only
            // consecutive transforms. Apply once, then coalesce absolute goals.
            int level=intent.Apply(before.Value);fnWindowsLevel=level;
            QueueNumBrightness(path,connection,epoch,new NumFnChange{Windows=true,Fields=1,Brightness=level});
        }
        private void QueueNumBrightness(string path,uint connection,string epoch,NumFnChange change)
        {
            change.Path=path;change.KdConnection=connection;change.Epoch=epoch;
            change.NumConnection=numRgbConnection;change.NumEpoch=numRgbActual==null?0:numRgbActual.Epoch;
            change.AwaitNum=!change.Windows && (change.Fields&4)!=0 && numRgbActual==null;
            change.Mirror=gmsPairEnabled && (numRgbConnection!=0 || change.AwaitNum);
            change.MergePending(pendingNumFn);
            pendingNumFn=change;ResumeNumBrightnessSync();
        }
        private void ResumeNumBrightnessSync()
        {
            if(closing||serviceSuspended||Program.TestMode||numBrightnessController==null)return;
            if(!numBrightnessRunning&&pendingNumFn==null)fnWindowsLevel=null;
            if(serviceDiscovery!=null)foreach(var row in serviceDiscovery.Entries)if(row.Target==1){
                LightingStatus lighting=numBrightnessController.LightingActual(row.Path);
                if(lighting!=null&&lighting.Owner==2&&numBrightnessController.FnBrightnessSupported(row.Path)==false)
                    NumBrightnessMessage(numBrightnessController.FnBrightnessError(row.Path)??"Синхронизация Fn в Windows требует KD 0.0.73.");
            }
            if(numBrightnessRunning||pendingNumFn==null)return;
            FlushNumBrightnessSync();
        }
        private bool SetKdWindowsBrightnessFromSync(NumFnChange change)
        {
            if(!NumBrightnessContext(change.Path,change.KdConnection,change.Epoch,true)||windowsLightingSettings==null)return false;
            HidPresenceEntry selected=null;
            foreach(var row in serviceDiscovery.Entries)if(row.Target==1){if(selected!=null)return false;selected=row;}
            if(selected==null)return false;
            windowsLightingSettings.Refresh();
            int? current=KdWindowsBrightnessPercent();
            if(!current.HasValue)return false;
            if(current.Value==change.Brightness*20)return true;
            windowsLightingSettings.SetDeviceBrightness(selected,change.Brightness*20,windowsLightingSettings.Revision);
            return true;
        }
        private async void FlushNumBrightnessSync()
        {
            if(numBrightnessRunning)return;
            numBrightnessRunning=true;
            NumFnChange change=null;
            try{
                while((change=pendingNumFn)!=null){
                    if(!NumBrightnessContext(change.Path,change.KdConnection,change.Epoch,change.Windows)){
                        if(!change.Windows && (change.Fields&4)!=0 && WaitingForKdFnPowerOwner(change.Path,change.KdConnection,change.Epoch))return;
                        pendingNumFn=null;fnWindowsLevel=null;return;
                    }
                    if(NumWindowsSyncBusy)return;
                    if(change.Windows&&!change.KdApplied){
                        if(!SetKdWindowsBrightnessFromSync(change)){pendingNumFn=null;NumBrightnessMessage("KD: яркость Windows не подтверждена.");return;}
                        change.KdApplied=true;fnWindowsLevel=null;
                    }
                    if(!gmsPairEnabled||!change.Mirror){pendingNumFn=null;return;}
                    if(change.AwaitNum){
                        if(numRgbConnection==0||numRgbActual==null)return;
                        change.NumConnection=numRgbConnection;change.NumEpoch=numRgbActual.Epoch;change.AwaitNum=false;
                    }
                    if(change.NumConnection!=numRgbConnection){pendingNumFn=null;return;}
                    if(firmwareNumCaptureBusy)return;
                    var actual=numRgbActual;
                    if(actual==null||!actual.Supported)return;
                    if(change.NumEpoch!=0 && actual.Epoch!=change.NumEpoch){pendingNumFn=null;return;}
                    if(actual.ObjectJob||actual.Error!=0)return;
                    bool windows=NumWindowsPreferredForSync||actual.WindowsPreferred||actual.WindowsAllowed||actual.WindowsActive;
                    bool pairControls=!change.Windows && actual.LayersV3 && numBrightnessController.RgbLayersV3Supported(change.Path) &&
                        !UseLegacyFnForPair(change.Path,change.KdConnection,change.NumConnection);
                    NumLightingState pausedPolicy=null;
                    if(!change.Windows && (change.Fields&4)!=0 && actual.WindowsSupported){
                        var policy=numWindowsActual;
                        if(numWindowsConnection!=numRgbConnection || policy==null || !policy.Supported ||
                            policy.Epoch!=actual.Epoch || policy.Active!=actual.WindowsActive)return;
                        bool paused=windowsLightingSettings!=null && windowsLightingSettings.GlobalEnabled==false;
                        if(pairControls && paused && !policy.Active && gmsPair!=null && gmsPair.SystemPaused){
                            // JOIN can close the LampArray gate while preserving Windows preference.
                            // The GL3 branch below verifies the current pair, slot and epoch before sending.
                            windows=false;
                        }else{
                            if(policy.Allowed!=actual.WindowsAllowed || policy.Preferred!=actual.WindowsPreferred ||
                                policy.Preferred!=policy.Allowed)return;
                            if(windows && !policy.Active && paused){
                                pausedPolicy=policy;windows=false;change.Fields=4;change.Select=false;
                            }
                        }
                    }
                    if(!windows && !change.Windows && (change.Fields&4)!=0){
                        if(FnPowerRestorePending)return;
                        var current=numBrightnessController.RgbProfiles(change.Path);
                        if(current==null)return;
                        if(current.Selected!=change.Profile || ((current.EnabledMask>>change.Profile&1)!=0)!=change.Enabled){
                            pendingNumFn=null;return;
                        }
                    }
                    if(!windows&&pairControls){
                        if((change.Fields&4)==0){pendingNumFn=null;return;}
                        // E1 confirms an absolute power change on KD. A GL3 capability alone
                        // does not mean an active JOIN has consumed that change.
                        var pair=gmsPair;
                        if(pair!=null){
                            if(!pair.Active || pair.Retiring || pair.Cancel.IsCancellationRequested || !GmsPairMatches(pair))return;
                            if(pair.KdConnection!=change.KdConnection || pair.ProfileEpoch!=change.Epoch ||
                                pair.Profile!=change.Profile || pair.NumEpoch!=actual.Epoch)return;
                            uint goal=(pair.DesiredLevels&0xffffu)|(change.Enabled?0x10000u:0);
                            if(pair.DesiredLevels==goal && pair.ConfirmedLevels==goal && !pair.LevelsUncertain &&
                                (!change.ExplicitPower || pair.AckedPowerRevision==change.EventRevision)){
                                pendingNumFn=null;return;
                            }
                            if(change.SentPairEpoch!=pair.Epoch){
                                change.SentPairEpoch=pair.Epoch;
                                if(change.ExplicitPower)pair.ForcedPowerRevision=change.EventRevision;
                                pair.DesiredLevels=goal;pair.LevelRetries=0;pair.LevelRetryAt=0;
                                pair.LevelsDeferred=false;pair.LevelsPending=true;pair.Wake();
                            }
                            return;
                        }
                        if(pairBeforeSleep!=null || removingNumProfile!=null || restoringNumProfile!=null || pendingKdLeave!=null ||
                            numRgbOperation || numRgbReadPending)return;
                        // With no session the normal NumPad controls address its current
                        // standalone slot. Preserve independent selection, speed and brightness.
                        change.Select=false;change.Fields=4;change.ReadPower=true;
                    }
                    if(windows&&(change.Fields&1)==0){pendingNumFn=null;return;}
                    if(windows&&!NumWindowsBrightnessAvailable)return;
                    pendingNumFn=null;
                    if(windows && NumWindowsPolicy(numWindowsActual).brightness==change.Brightness*20)continue;
                    bool applied=windows?await SetNumWindowsBrightnessFromSync(change.Brightness*20):await SetNumMedvedFnFromSync(change,actual,pausedPolicy);
                    if(!applied && pendingNumFn==null){NumBrightnessMessage("NUM: параметры Fn не подтверждены.");return;}
                    if(applied)NumBrightnessMessage("Параметры Fn NumPad согласованы с KD.");
                }
            }catch(Exception error){if(pendingNumFn==change)pendingNumFn=null;NumBrightnessMessage(error.Message);}
            finally{
                numBrightnessRunning=false;
                if(pendingNumFn!=null && pendingNumFn!=change)ResumeNumBrightnessSync();
            }
        }
        private async Task<bool> SetNumMedvedFnFromSync(NumFnChange change,NumRgbState actual,NumLightingState pausedPolicy)
        {
            var sourceProfile=numBrightnessController.RgbProfiles(change.Path);
            if(!change.Windows&&change.Profile>=0&&sourceProfile!=null&&sourceProfile.Selected!=change.Profile)return false;
            int slot=change.Select?change.Profile:actual.Selected;
            if(slot<0||slot>2||(actual.ValidMask&(1<<slot))==0)return false;
            int fields=change.DifferentFields(actual,slot);
            if(change.ExplicitPower)fields|=4;
            if(actual.Selected==slot && fields==0 && !change.ReadPower)return true;
            uint connection=change.NumConnection;
            var worker=new NumRomWorker();var cancellation=new CancellationTokenSource();
            firmwareNumWorker=worker;numFnCancellation=firmwareNumCancellation=cancellation;numRgbOperation=true;
            numBackgroundOperation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            NumRgbState result=null;string error=null;bool applied=false;
            try{
                if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();
                await firmwareNumCaptureTask;cancellation.Token.ThrowIfCancellationRequested();
                if(!gmsPairEnabled || connection!=numRgbConnection || !NumBrightnessContext(change.Path,change.KdConnection,change.Epoch,change.Windows))
                    throw new OperationCanceledException();
                if(pausedPolicy!=null && (windowsLightingSettings==null || windowsLightingSettings.GlobalEnabled!=false ||
                    numWindowsActual!=pausedPolicy || pausedPolicy.Active || !pausedPolicy.Preferred || !pausedPolicy.Allowed))
                    throw new OperationCanceledException();
                var selected=actual;
                if(actual.Selected!=slot){
                    selected=await worker.SelectRgb(slot,actual.Revisions[slot],cancellation.Token,actual.Epoch,null,true);
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                fields=change.ReadPower?4:change.DifferentFields(selected,slot);
                if(change.ExplicitPower)fields|=4;
                if(fields!=0)
                    result=await worker.SetRgbLevelsImmediate(slot,fields,change.Brightness,change.Speed,change.Enabled,cancellation.Token,actual.Epoch,true,pausedPolicy,change.ExplicitPower);
                else result=selected;
                if(connection!=numRgbConnection||closing||serviceSuspended)throw new InvalidOperationException("Подключение NUM изменилось во время Fn.");
                RememberNumRgbState(result);NumWindowsRgbObserved(result);applied=true;
            }catch(OperationCanceledException){error="Передача параметров Fn остановлена.";}
            catch(Exception ex){error=ex.Message;}
            finally{
                numFnCancellation=null;worker.Dispose();cancellation.Dispose();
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
