using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private bool gmsPairEnabled, gmsPairStopping;
        private int gmsCustomProfiles;
        private string nonAutonomousKdPath;
        private uint nonAutonomousKdConnection, nonAutonomousNumConnection;

        private bool UseLegacyFnForPair(string path,uint kdConnection,uint numConnection)
        {
            return nonAutonomousKdPath!=null && String.Equals(nonAutonomousKdPath,path,StringComparison.OrdinalIgnoreCase) &&
                nonAutonomousKdConnection==kdConnection && nonAutonomousNumConnection==numConnection;
        }
        private byte gmsPairSide=2;
        private string gmsPairMessage, gmsPairSchema2, gmsLastKdPath, gmsLastNumPath, gmsLastProfileEpoch;
        private uint gmsReadConnection, gmsReadEpoch, gmsLastKdConnection, gmsLastNumEpoch;
        private byte gmsLastProfile;
        private int gmsLastNumSelection=-1, gmsFollowNumSlot=-1;
        private uint gmsLastNumRevision, gmsLastMatchingRevision;
        private uint gmsLastProfileRevision;
        private uint gmsOpenRetryEpoch, gmsPhaseRepairEpoch;
        private int gmsOpenRetryApply;
        private uint gmsAppliedConnection;
        private int gmsAppliedRequest, gmsLastAppliedRequest;
        private GmsPairSession gmsPair;
        private GmsPairSession pairBeforeSleep;
        private Task restoringNumProfile;
        private GmsPairSession pendingKdLeave, removingNumProfile;
        private Task restoringKdProfile;
        private TaskCompletionSource<bool> shutdownKdIdle;
        private CancellationTokenSource numLeaveCancellation;
        private bool numLeaveInterrupted;
        private CancellationTokenSource pairTopologyDelay;
        // Earlier versions stored paired key overrides. Honour an exact old
        // receipt until the user applies a whole effect to that NumPad slot.
        private string PairSlotReceiptPath(Guid container,byte side,int profile)
        {
            return Path.Combine(Program.DataRoot,"pair-"+container.ToString("N")+"-"+side+"-"+profile+".json");
        }
        private sealed class PairSlotReceipt
        {
            public string Before {get;set;}
            public string After {get;set;}
            public uint BeforeRevision {get;set;}
            public uint AfterRevision {get;set;}
            public int BeforeKeys {get;set;}
            public int AfterKeys {get;set;}
            public bool Pending {get;set;}
            internal int KeysFor(uint revision,byte[] scene)
            {
                if(revision==0 || scene==null || scene.Length!=512 || BeforeKeys<0 || BeforeKeys>=1<<21 ||
                    AfterKeys<0 || AfterKeys>=1<<21)return 0;
                string readback=Convert.ToBase64String(scene);
                uint next=BeforeRevision==uint.MaxValue?1:BeforeRevision+1;
                bool applied=Pending ? revision==next || Before==After && revision==BeforeRevision : revision==AfterRevision;
                if(After==readback && applied)return AfterKeys;
                return Pending && revision==BeforeRevision && Before==readback ? BeforeKeys:0;
            }
        }
        private void WritePairSlotReceipt(string path,PairSlotReceipt receipt)
        {
            string text=Program.Json.Serialize(receipt);
            if(!File.Exists(path) || LocalStorage.ReadSettingsText(path,4096)!=text)
                LocalStorage.WriteSettingsText(path,text,true);
        }
        private int ConfirmedPairKeyMask(NumLightingState identity,byte side,int profile,NumRgbState actual)
        {
            if(identity==null || identity.Container==Guid.Empty || actual==null || actual.Profiles==null ||
                (actual.ValidMask&(1<<profile))==0 || actual.Profiles[profile]==null)return 0;
            string path=PairSlotReceiptPath(identity.Container,side,profile);
            try{
                if(!File.Exists(path))return 0;
                var receipt=Program.Json.Deserialize<PairSlotReceipt>(LocalStorage.ReadSettingsText(path,4096));
                return receipt==null?0:receipt.KeysFor(actual.Revisions[profile],actual.Profiles[profile]);
            }catch(Exception error){LogWindowError("Чтение настроек клавиш пары NumPad",error);}
            return 0;
        }
        private void ClearLegacyPairKeys(NumLightingState identity,int mask,NumRgbState actual)
        {
            if(identity==null || actual==null || actual.Profiles==null)return;
            for(int i=0;i<3;i++){
                if((mask&(1<<i))==0 || !KdRgbLayout.WholeEffect(actual.Profiles[i],21))continue;
                for(byte side=1;side<=2;side++){
                    if(ConfirmedPairKeyMask(identity,side,i,actual)==0)continue;
                    WritePairSlotReceipt(PairSlotReceiptPath(identity.Container,side,i),new PairSlotReceipt{
                        After=Convert.ToBase64String(actual.Profiles[i]),AfterRevision=actual.Revisions[i]});
                }
            }
        }

        private sealed class GmsPairSession
        {
            internal string Path, ProfileEpoch;
            internal uint KdConnection, NumEpoch, ProfileRevision, Epoch;
            internal int ApplyRequest;
            internal byte Profile, NumProfile, Side;
            internal bool IndependentScenes;
            internal bool SharedIndependentMotion;
            internal bool SharedBaseMotion {get{return !IndependentScenes || SharedIndependentMotion;}}
            internal uint NumRevision, SavedNumCrc, SavedNumLevels, DesiredLevels;
            internal int NumSelection, CustomMask;
            internal NumPadModel NumModel;
            internal NumLightingState Identity;
            internal GmsPairGeometry Layout;
            internal readonly CancellationTokenSource Cancel=new CancellationTokenSource();
            internal readonly NumRomWorker Worker=new NumRomWorker();
            internal readonly SemaphoreSlim Input=new SemaphoreSlim(0,1);
            internal readonly Stopwatch Clock=Stopwatch.StartNew();
            internal long ReplyAt;
            internal byte LastPhaseDevice, LastPhaseSpeed;
            internal uint LastPhase;
            internal long LastPhaseRequestAt, FirstPhaseWarningAt=-1;
            internal bool PhaseTraceComplete;
            internal bool PhaseCheckPending, PhaseRepairPending, PhaseRepairRequested, PhaseRepairUsed, PhaseAlignedAfterRepair;
            internal readonly PairPhaseObservation PhaseObservation=new PairPhaseObservation();
            internal long PhaseCheckAfter, PhaseQuietUntil;
            internal readonly PairPressStream[] Streams={new PairPressStream(),new PairPressStream()};
            internal bool Relay;
            internal bool Active, OpenRetry, KdJoined, NumJoined, KdGone, NumGone;
            internal bool ReleaseConfirmed,SelectionHandoff;
            internal bool NumAutonomous, LevelsPending, SystemPaused;
            internal uint ObservedLevels, ConfirmedLevels, LevelEventRevision;
            internal uint ForcedPowerRevision, AckedPowerRevision;
            internal bool LevelsDeferred, LevelsUncertain, LevelSourcePending, ReadingLevels, LevelReadFailed;
            internal int LevelRetries;
            internal long LevelRetryAt;
            internal Task Work;
            internal TaskCompletionSource<bool> SnapshotReady;
            internal TaskCompletionSource<bool> WindowsTransferReady,WindowsTransferFinished;
            internal bool WaitingForWindowsFrame, Retiring, EventRepairRequested;
            internal TaskCompletionSource<bool> KdReadyForApply, KdApplyFinished, ApplyHandoff;
            internal GmsPairSession PreviousNum;

            internal void Stop()
            {
                if(KdApplyFinished!=null)KdApplyFinished.TrySetResult(false);
                if(ApplyHandoff!=null)ApplyHandoff.TrySetResult(false);
                StopEvents();
            }
            internal void BeginKdApply()
            {
                KdReadyForApply=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                KdApplyFinished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                StopEvents();
            }
            private void StopEvents()
            {
                Cancel.Cancel();
                if(SnapshotReady!=null)SnapshotReady.TrySetCanceled();
            }
            internal void Wake()
            {
                if(Input.CurrentCount==0)Input.Release();
            }
            internal byte[] Command(byte cmd,uint a=0,uint x=0,uint y=0,bool num=false)
            { return GmsPairGeometry.Command(cmd,Side,num?NumProfile:Profile,Epoch,a,x,y); }
            internal byte[] JoinCommand(uint phase,bool num=false)
            { return Command(1,phase,unchecked((uint)Layout.OffsetX),Layout.SpatialOverlay?GmsPairGeometry.OffsetY:0u,num); }
        }

        private sealed class PairPressStream
        {
            // SourceThrough includes only confirmed deliveries or an unavailable
            // prefix of source history. PeerThrough advances only on a delivery ACK.
            internal uint SourceThrough, PeerThrough, Available;
            internal int Signals, Backoff;
            internal long RetryAt, ReadAt;
            internal bool AwaitNextPress;
            internal long FrontierDeadline,LastWakeAt,PostIdleDeadline;
            internal int FrontierDelay;
            internal bool CheckFrontier;
            internal ulong TailThrough;
            internal byte[] Event;
            internal bool HasWork { get {return !AwaitNextPress && (Signals!=0 || CheckFrontier || Event!=null || Available>SourceThrough);} }
        }
        private bool CapturePairKeys
        { get {return gmsPair!=null && gmsPair.Relay && !gmsPair.Cancel.IsCancellationRequested;} }

        // Raw Input, the macro reader callback and the pair worker run on the window context.
        private void NotifyPairPress(int device,int count=1)
        {
            if(!CapturePairKeys)return;
            var pair=gmsPair;var stream=pair.Streams[device];
            NotePairPressForPhase(pair);
            if(stream.AwaitNextPress){stream.AwaitNextPress=false;stream.Backoff=0;stream.RetryAt=0;}
            stream.Signals=Math.Min(96,stream.Signals+count);
            long now=pair.Clock.ElapsedMilliseconds;
            stream.FrontierDeadline=now+250;
            // Event age on the wire is a 16-bit wall-clock delta. After a long
            // idle, a retained entry and the just-waking key can both report zero.
            if(now-stream.LastWakeAt>=48000)stream.PostIdleDeadline=stream.FrontierDeadline;
            stream.LastWakeAt=now;
            stream.FrontierDelay=0;
            if(stream.CheckFrontier && stream.Backoff==0)stream.RetryAt=0;
            pair.Wake();
        }

        private void ConfigureGmsPair(Dictionary<string,object> message)
        {
            object choice,side;
            if(Program.TestMode || Program.OfflineUi || closing || gmsPairStopping ||
                !message.TryGetValue("enabled",out choice) || !(choice is bool) ||
                !message.TryGetValue("side",out side) || !Equals(side,"right") && !Equals(side,"left"))return;
            byte position=(byte)(Equals(side,"left")?1:2);
            object mask;
            if(message.TryGetValue("customProfiles",out mask) && (!(mask is int) || (int)mask<0 || (int)mask>7))return;
            int custom=mask==null?gmsCustomProfiles:(int)mask;
            bool enabling=!gmsPairEnabled && (bool)choice;
            if(gmsPairEnabled!=(bool)choice || position!=gmsPairSide || custom!=gmsCustomProfiles)ForgetGmsPair();
            gmsCustomProfiles=custom;
            if(gmsPairEnabled && !(bool)choice)CancelNumFnMirror();
            gmsPairEnabled=(bool)choice;
            if(!gmsPairEnabled)linkedWindows.Reset();
            gmsPairSide=position;
            if(enabling){
                if(!numRgbUnsupported && (numRgbActual==null || numRgbActual.Busy))numRgbReadPending=true;
                if(numWindowsActual==null || numWindowsActual.Pending)numWindowsReadPending=true;
                ScheduleNumRgbRead();
                ScheduleNumWindowsRead();
            }
            ResumeLinkedWindowsMode();
            ObserveGmsPair();
            if(enabling)SyncConfirmedFnPowerOnEnable();
        }
        private void InitializeGmsPair(Dictionary<string,object> message)
        {
            object settings,choice,side,custom;
            var general=message.TryGetValue("general",out settings)?settings as Dictionary<string,object>:null;
            if(general!=null && general.TryGetValue("rgbSync",out choice) && general.TryGetValue("numSide",out side))
                ConfigureGmsPair(new Dictionary<string,object>{{"enabled",choice},{"side",side},
                    {"customProfiles",general.TryGetValue("rgbCustomProfiles",out custom)?custom:0}});
        }
        private bool ReadGmsPairSource(out string path,out RgbProfileState state,bool opening)
        {
            path=null;state=null;
            if(!opening && PairWindowsStateUnknown)return false;
            bool systemPaused=windowsLightingSettings!=null && windowsLightingSettings.GlobalEnabled==false;
            if(!gmsPairEnabled || gmsPairStopping || closing || serviceSuspended || Program.TestMode || Program.OfflineUi ||
                serviceTransport==null || serviceDiscovery==null ||
                FirmwareBusy || driverBusy || lightingOperation!=null || numWindowsOperation || numWindowsReadPending || rgbSaveWaitingForNum || savingPairRgb!=null || selectingPairRgb ||
                serviceRgb!=null && serviceRgb.Busy || numRgbReadPending || numRgbActual==null || !numRgbActual.LayersV3 ||
                gmsReadConnection!=numRgbConnection || gmsReadEpoch!=numRgbActual.Epoch || numRgbActual.Busy ||
                numRgbActual.Error!=0 || numRgbActual.WindowsActive ||
                !systemPaused && (numRgbActual.WindowsAllowed || numRgbActual.WindowsPreferred) || numWindowsActual==null ||
                numWindowsConnection!=numRgbConnection || numWindowsActual.Epoch!=numRgbActual.Epoch ||
                numWindowsActual.ControlEndpoint==null || numWindowsActual.ControlEndpoint.Model!=NumRomWorker.SelectedModel ||
                !numWindowsActual.Supported || numWindowsActual.Pending || numWindowsActual.Active ||
                !systemPaused && (numWindowsActual.Allowed || numWindowsActual.Preferred) || windowsLightingSettings==null)return false;
            foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){
                if(path!=null)return false;
                path=entry.Path;
            }
            if(path==null)return false;
            var c=serviceTransport.Controller;
            var lighting=c.LightingActual(path);
            if(!c.Ready(path) || !c.RgbLayersV3Supported(path) || !KdAllowsMedvedPair(path,lighting) || c.LightingPending(path))return false;
            if(windowsLightingSettings.GlobalEnabled==true)
                foreach(var policy in windowsLightingSettings.States)
                    if((policy.target=="KD" || policy.target=="NUM") && policy.known && policy.enabled)return false;
            state=c.RgbProfiles(path);
            return state!=null && (!opening || !state.Persisting) && state.Selected<3 && state.ObjectRevisions[state.Selected]!=0;
        }
        private bool GmsPairMatches(GmsPairSession s)
        {
            string path;RgbProfileState state;
            // Fn updates levels in RAM before saving them. The scene revision
            // still identifies the same pair while the settings are persisted.
            return !s.Cancel.IsCancellationRequested && ReadGmsPairSource(out path,out state,false) &&
                String.Equals(path,s.Path,StringComparison.OrdinalIgnoreCase) && PairSceneMatches(s,state) &&
                gmsPairSide==s.Side && s.NumModel==NumRomWorker.SelectedModel && numRgbActual.Epoch==s.NumEpoch &&
                numWindowsActual.Container==s.Identity.Container && String.Equals(numWindowsActual.ControlPath,s.Identity.ControlPath,StringComparison.OrdinalIgnoreCase) &&
                serviceTransport.Controller.Connection(path)==s.KdConnection;
        }
        private bool PairSceneMatches(GmsPairSession s,RgbProfileState state)
        {
            return state.Selected==s.Profile && state.ObjectRevisions[s.Profile]==s.ProfileRevision &&
                serviceTransport.Controller.RgbProfileEpoch(s.Path)==s.ProfileEpoch;
        }
        private bool PairWindowsStateUnknown
        {
            get{return gmsPair!=null && gmsPair.SystemPaused &&
                (windowsLightingSettings==null || !windowsLightingSettings.GlobalEnabled.HasValue);}
        }
        private bool PairSnapshotPending
        {
            get{return PairWindowsStateUnknown || pairTopologyDelay!=null || numWindowsReadPending || numRgbReadPending ||
                numRgbOperation || kdKeyRemapBusy || macro20Busy || storeThemeBusy || serviceBusy || serviceDirty;}
        }
        private Task CheckGmsPair(GmsPairSession s)
        {
            if(GmsPairMatches(s))return Task.CompletedTask;
            // A repeated arrival can invalidate cached NumPad metadata while both
            // physical endpoints remain attached. Wait for discovery, keeping the epoch.
            if(!s.Cancel.IsCancellationRequested && !s.KdGone && !s.NumGone && PairSnapshotPending){
                if(s.SnapshotReady==null)s.SnapshotReady=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                return s.SnapshotReady.Task;
            }
            throw new OperationCanceledException();
        }
        private void ForgetGmsPair()
        {
            gmsOpenRetryEpoch=0;gmsPhaseRepairEpoch=0;gmsOpenRetryApply=0;
            gmsLastKdPath=null;gmsFollowNumSlot=-1;
            gmsLastNumPath=null;
            gmsPairSchema2=null;
        }
        private void GmsPairRemoved(string path)
        {
            if(pendingKdLeave!=null && String.Equals(path,pendingKdLeave.Path,StringComparison.OrdinalIgnoreCase)){
                pendingKdLeave.KdGone=true;
                pendingKdLeave=null;
                if(shutdownKdIdle!=null)shutdownKdIdle.TrySetResult(true);
            }
            if(removingNumProfile!=null && String.Equals(path,removingNumProfile.Identity.ControlPath,StringComparison.OrdinalIgnoreCase)){
                removingNumProfile.NumGone=true;
                numLeaveInterrupted=true;
                numLeaveCancellation.Cancel();
            }
            var pair=gmsPair;
            // Separate removal notices can arrive while the first one is
            // retiring the session and has already cleared the attempt stamp.
            bool kd=String.Equals(path,pair==null?gmsLastKdPath:pair.Path,StringComparison.OrdinalIgnoreCase);
            bool num=String.Equals(path,pair==null?gmsLastNumPath:pair.Identity.ControlPath,StringComparison.OrdinalIgnoreCase);
            if(!kd&&!num)return;
            ForgetGmsPair();
            if(pair==null)return;
            pair.KdGone|=kd;
            pair.NumGone|=num;
            pair.Stop();
        }
        private void ResumeGmsPair()
        {
            ForgetGmsPair();
            if(gmsPairEnabled)SettlePairTopology();
            numWindowsActual=null;numWindowsConnection=0;numWindowsReadPending=true;
            gmsReadConnection=0;
            InvalidateNumRgbConnection();
            InvalidateNumInputConnection();
        }
        private void SuspendGmsPair()
        {
            if(removingNumProfile!=null){
                pairBeforeSleep=removingNumProfile;
                numLeaveInterrupted=true;
                numLeaveCancellation.Cancel();
            }
            if(gmsPair==null)return;
            if((gmsPair.NumJoined || gmsPair.PreviousNum!=null) && !gmsPair.NumGone)pairBeforeSleep=gmsPair;
            gmsPair.NumGone=true;gmsPair.KdGone=true;gmsPair.Stop();
        }
        private void ObserveGmsApply(RgbUiResult result)
        {
            if(result.status!="saved" || !gmsPairEnabled || closing || serviceSuspended || serviceTransport==null || serviceDiscovery==null)return;
            var controller=serviceTransport.Controller;
            foreach(var entry in serviceDiscovery.Entries){
                if(entry.Target!=1 || controller.Connection(entry.Path)!=result.connection ||
                    !controller.RgbLayersV3Supported(entry.Path) || controller.RgbProfileEpoch(entry.Path)!=result.profileEpoch)continue;
                if(gmsAppliedConnection==result.connection && result.requestId<=gmsAppliedRequest)return;
                gmsAppliedConnection=result.connection;
                gmsAppliedRequest=result.requestId;
                var previous=gmsPair;
                if(previous!=null && !previous.Cancel.IsCancellationRequested &&
                    previous.KdConnection==result.connection && previous.ProfileEpoch==result.profileEpoch &&
                    String.Equals(previous.Path,entry.Path,StringComparison.OrdinalIgnoreCase) &&
                    previous.ApplyRequest!=result.requestId)
                    previous.Stop();
                ObserveGmsPair();
                return;
            }
        }
        private void ObserveGmsPair()
        {
            if(shutdownKdIdle!=null && !FirmwareBusy)shutdownKdIdle.TrySetResult(true);
            if(gmsPair!=null){
                var current=gmsPair;
                if(current.Cancel.IsCancellationRequested && current.KdReadyForApply==null)return;
                var lighting=serviceTransport==null?null:serviceTransport.Controller.LightingActual(current.Path);
                bool windowsResumed=current.SystemPaused && windowsLightingSettings!=null && windowsLightingSettings.GlobalEnabled==true;
                bool windowsOwner=lighting!=null && (PairWindowsStateUnknown ? lighting.Owner==2 : !KdAllowsMedvedPair(current.Path,lighting)) || numWindowsActual!=null &&
                    (numWindowsActual.Active || !current.SystemPaused && (numWindowsActual.Allowed || numWindowsActual.Preferred));
                // The Windows notification queues one owner read. Let it take over
                // this active scene before LEAVE restores the standalone slot.
                if(windowsResumed && current.Active && numWindowsReadPending && !closing && !serviceSuspended){
                    ScheduleNumWindowsRead();
                    if(numWindowsReadScheduled)return;
                }
                if(windowsResumed || windowsOwner){ForgetGmsPair();current.Stop();return;}
                if(!gmsPairEnabled || ((current.CustomMask^gmsCustomProfiles)&((1<<current.Profile)|(1<<current.NumProfile)))!=0 || gmsPairSide!=current.Side || serviceSuspended || closing ||
                    serviceTransport==null || serviceTransport.Controller.Connection(current.Path)!=current.KdConnection ||
                    NumRomWorker.SelectedModel!=current.NumModel ||
                    numRgbActual!=null && (numRgbActual.Epoch!=current.NumEpoch || numRgbActual.Selected!=current.NumSelection ||
                        numRgbActual.Revisions[current.NumProfile]!=current.NumRevision) ||
                    numWindowsActual!=null && numWindowsActual.Container!=current.Identity.Container)
                    current.Stop();
                else if(current.ApplyHandoff!=null && !current.ApplyHandoff.Task.IsCompleted){
                    if(TryStartApplySuccessor(current))current.ApplyHandoff.TrySetResult(true);
                    return;
                }
                else if(!current.Cancel.IsCancellationRequested){
                    var profileState=serviceTransport.Controller.RgbProfiles(current.Path);
                    if(profileState!=null && !PairSceneMatches(current,profileState))
                        current.Stop();
                    else if(current.Active && profileState!=null){
                        ObservePairLevels(current,profileState);
                        if((current.PhaseCheckPending || current.PhaseRepairPending && current.Clock.ElapsedMilliseconds>=current.PhaseQuietUntil)
                            && CanCheckPairPhase(current))current.Wake();
                    }
                }
                if(current.SnapshotReady!=null && !current.Cancel.IsCancellationRequested){
                    var ready=current.SnapshotReady;
                    if(GmsPairMatches(current)){current.SnapshotReady=null;ready.TrySetResult(true);}
                    else if(!PairSnapshotPending)
                        current.Stop();
                }
                return;
            }
            if(restoringKdProfile!=null || serviceSuspended)return;
            if(pendingKdLeave!=null){
                if(!KdLeaveCurrent(pendingKdLeave))pendingKdLeave=null;
                else{
                    if(!FirmwareBusy && !gmsPairStopping)restoringKdProfile=FinishPendingKdLeave(pendingKdLeave);
                    return;
                }
            }
            if(closing || serviceSuspended || gmsPairStopping || restoringNumProfile!=null)return;
            if(RestoreExitLightsBeforePair() || pairTopologyDelay!=null || serviceBusy || serviceDirty)return;
            string path;RgbProfileState state;
            bool sourceReady=ReadGmsPairSource(out path,out state,true);
            GmsPairSession retainedNum=null;
            // Hand the still-visible scene directly to the new JOIN after wake.
            // If only NumPad returns, release the exact old epoch to its own profile.
            if(pairBeforeSleep!=null && numWindowsConnection==numRgbConnection && numWindowsActual!=null &&
                gmsReadConnection==numRgbConnection && numRgbActual!=null && !numRgbReadPending){
                var previous=pairBeforeSleep;
                if(previous.WaitingForWindowsFrame && WaitingForNumWindowsFrame(previous,numWindowsActual))return;
                if(previous.NumEpoch==numRgbActual.Epoch && previous.NumModel==NumRomWorker.SelectedModel &&
                    previous.Identity.Container==numWindowsActual.Container && String.Equals(previous.Identity.ControlPath,
                    numWindowsActual.ControlPath,StringComparison.OrdinalIgnoreCase)){
                    if(sourceReady)retainedNum=previous;
                    else{
                        var attached=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
                        var controller=serviceTransport==null?null:serviceTransport.Controller;
                        if(gmsPairEnabled && !previous.WaitingForWindowsFrame && attached!=null && controller!=null &&
                            !numWindowsActual.Active && !numRgbActual.WindowsActive && controller.Error(attached.Path)==null &&
                            (!controller.Ready(attached.Path) || controller.RgbLayersPending(attached.Path) ||
                            controller.RgbLayersV3Supported(attached.Path) && controller.RgbProfiles(attached.Path)==null &&
                            controller.RgbProfileReadError(attached.Path)==null))return;
                        pairBeforeSleep=null;
                        restoringNumProfile=RestoreNumAfterWake(previous);return;
                    }
                }else pairBeforeSleep=null;
            }
            if(!sourceReady)return;
            var c=serviceTransport.Controller;
            byte profile=state.Selected;
            uint revision=state.ObjectRevisions[profile], connection=c.Connection(path);
            string profileEpoch=c.RgbProfileEpoch(path);
            int apply=connection==gmsAppliedConnection?gmsAppliedRequest:0;
            bool sameDevices=connection==gmsLastKdConnection && numRgbActual.Epoch==gmsLastNumEpoch &&
                String.Equals(path,gmsLastKdPath,StringComparison.OrdinalIgnoreCase) &&
                String.Equals(numWindowsActual.ControlPath,gmsLastNumPath,StringComparison.OrdinalIgnoreCase);
            // Initial attachment uses the NumPad's own selection. A subsequent KD slot
            // change addresses the corresponding saved NumPad scene for this connection.
            if(!sameDevices || numRgbActual.Selected!=gmsLastNumSelection)gmsFollowNumSlot=-1;
            if(sameDevices && profile!=gmsLastProfile)gmsFollowNumSlot=profile;
            byte ownSlot=(byte)(gmsFollowNumSlot>=0?gmsFollowNumSlot:numRgbActual.Selected);
            bool sameAttempt=sameDevices && numRgbActual.Selected==gmsLastNumSelection &&
                numRgbActual.Revisions[ownSlot]==gmsLastNumRevision && numRgbActual.Revisions[profile]==gmsLastMatchingRevision &&
                apply==gmsLastAppliedRequest && profileEpoch==gmsLastProfileEpoch && profile==gmsLastProfile && revision==gmsLastProfileRevision;
            if(sameAttempt && gmsOpenRetryEpoch==0 && retainedNum==null)return;
            string stamp=path+"|"+connection+"|"+profileEpoch+"|"+profile+"|"+revision+"|"+ownSlot+"|"+numRgbActual.Revisions[ownSlot]+"|"+numRgbActual.Revisions[profile];
            if(gmsPairSchema2==stamp && retainedNum==null)return;
            byte[] image=c.ConfirmedLayerProfile(path,connection,profile,revision);
            if(image==null)return;
            if(numRgbActual.Profiles==null)return;
            byte[] ownScene=numRgbActual.Profiles[ownSlot], matchingScene=numRgbActual.Profiles[profile];
            if((numRgbActual.ValidMask&(1<<ownSlot))!=0 && ownScene==null ||
                (numRgbActual.ValidMask&(1<<profile))!=0 && matchingScene==null)return;
            bool separate=(gmsCustomProfiles&((1<<profile)|(1<<ownSlot)))!=0 ||
                !KdRgbLayout.WholeEffect(image,KdRgbLayout.Count) ||
                ownScene!=null && !KdRgbLayout.WholeEffect(ownScene,21) ||
                matchingScene!=null && !KdRgbLayout.WholeEffect(matchingScene,21) ||
                ConfirmedPairKeyMask(numWindowsActual,gmsPairSide,ownSlot,numRgbActual)!=0;
            if(image[0]!=3 || separate && (ownScene==null || ownScene[0]!=3 || (numRgbActual.ValidMask&(1<<ownSlot))==0)){
                gmsPairSchema2=stamp;
                if(retainedNum!=null){
                    pairBeforeSleep=null;
                    restoringNumProfile=RestoreNumAfterWake(retainedNum);
                }
                ShowGmsPair("Для связи пары сохраните активные профили устройств в формате 3.");
                return;
            }
            gmsPairSchema2=null;
            uint epoch=BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(),0);
            if(epoch==0 || epoch==gmsOpenRetryEpoch)epoch=gmsOpenRetryEpoch==1?2u:1u;
            bool afterPhaseRepair=sameAttempt && gmsOpenRetryEpoch!=0 && gmsOpenRetryEpoch==gmsPhaseRepairEpoch;
            int applyRequest=connection!=gmsLastKdConnection || apply!=gmsLastAppliedRequest ? apply :
                sameAttempt && gmsOpenRetryEpoch!=0 ? gmsOpenRetryApply : 0;
            gmsOpenRetryEpoch=0;gmsPhaseRepairEpoch=0;gmsOpenRetryApply=0;
            var geometry=new GmsPairGeometry(image,gmsPairSide,separate?ownScene:null);
            var pair=new GmsPairSession{Path=path,ProfileEpoch=profileEpoch,Profile=profile,ProfileRevision=revision,
                ApplyRequest=applyRequest,PreviousNum=retainedNum,
                IndependentScenes=separate,NumProfile=separate?ownSlot:profile,NumSelection=numRgbActual.Selected,CustomMask=gmsCustomProfiles,
                NumRevision=numRgbActual.Revisions[separate?ownSlot:profile],SavedNumCrc=numRgbActual.Crcs[ownSlot],
                SavedNumLevels=(uint)(numRgbActual.Brightness[ownSlot]|numRgbActual.Speed[ownSlot]<<8|(numRgbActual.Enabled[ownSlot]?1<<16:0)),
                KdConnection=connection,NumModel=NumRomWorker.SelectedModel,NumEpoch=numRgbActual.Epoch,Epoch=epoch,OpenRetry=sameAttempt && retainedNum==null,
                Side=gmsPairSide,Identity=numWindowsActual,Layout=geometry,PhaseRepairUsed=afterPhaseRepair,
                SystemPaused=windowsLightingSettings.GlobalEnabled==false &&
                    (c.LightingActual(path).WindowsEnabled || numWindowsActual.Preferred || numWindowsActual.Allowed ||
                    numRgbActual.WindowsPreferred || numRgbActual.WindowsAllowed)};
            // A receipt can publish another service snapshot before setup finishes.
            gmsLastKdPath=path;gmsLastKdConnection=connection;gmsLastAppliedRequest=apply;
            gmsLastNumPath=pair.Identity.ControlPath;gmsLastNumEpoch=pair.NumEpoch;
            gmsLastNumSelection=numRgbActual.Selected;gmsLastNumRevision=numRgbActual.Revisions[ownSlot];gmsLastMatchingRevision=numRgbActual.Revisions[profile];
            gmsLastProfileEpoch=profileEpoch;gmsLastProfile=profile;gmsLastProfileRevision=revision;
            if(retainedNum!=null)pairBeforeSleep=null;
            gmsPair=pair;
            if(pair.ApplyRequest!=0)ShowGmsPair("Синхронизация с KD87A…");
            pair.Work=RunGmsPair(pair);
        }
        private async Task<byte[]> SendGmsPair(GmsPairSession s,bool num,byte[] body,PairPhaseSample phase=null,bool observeLevels=true)
        {
            await CheckGmsPair(s);
            s.Cancel.Token.ThrowIfCancellationRequested();
            long requestedAt=s.Clock.ElapsedMilliseconds;
            uint powerRevision=s.ForcedPowerRevision;
            var data=num?await s.Worker.ExchangeLayersLink(body,s.NumEpoch,s.Identity,s.Cancel.Token,s.SystemPaused,phase):
                await KdLayerLink(s.Path,s.KdConnection,body,phase);
            s.ReplyAt=s.Clock.ElapsedMilliseconds;
            await CheckGmsPair(s);
            s.Cancel.Token.ThrowIfCancellationRequested();
            if(observeLevels && s.Active && s.NumAutonomous && (body[0]==0 || body[0]==4) &&
                data!=null && data.Length>=22 && data[0]=='G'){
                CheckPairState(data,s,num,true);
                RecordPairPhase(s,num,data,requestedAt,s.ReplyAt);
                uint actual=PairReplyLevels(data);
                if(num && (actual!=s.ConfirmedLevels || s.LevelsUncertain)){
                    // This peer may have changed since JOIN without a KD profile event.
                    NotePairClockChange(s,s.ConfirmedLevels,actual);
                    s.ConfirmedLevels=actual;s.LevelsUncertain=false;
                    if(s.IndependentScenes && !s.LevelsPending && !s.LevelsDeferred)
                        s.DesiredLevels=PairLevelsAtReply(s,powerRevision,actual);
                    if(actual!=s.DesiredLevels){s.LevelSourcePending=true;s.Wake();}
                }else if(!num && !s.ReadingLevels){
                    actual=PairLevelsAtReply(s,powerRevision,actual);
                    if(actual!=s.ObservedLevels || s.LevelReadFailed || s.LevelsUncertain){
                        s.LevelReadFailed=false;
                        SetPairSourceLevels(s,actual);
                    }
                }
            }
            return data;
        }
        // Compare only ordinary replies from this epoch. Each sample could have been
        // taken anywhere inside its USB request, plus the firmware's render interval.
        private void RecordPairPhase(GmsPairSession s,bool num,byte[] data,long requestedAt,long receivedAt)
        {
            if(!s.SharedBaseMotion || !s.Layout.NumAnimated)return;
            if(data.Length<23 || (data[22]&1)==0 || data[19]==0 || data[17]==0){s.LastPhaseDevice=0;return;}
            byte device=(byte)(num?2:1),speed=data[18];
            uint phase=Wire.U32(data,8);
            long window=receivedAt-s.LastPhaseRequestAt;
            if(s.Active && receivedAt>=s.PhaseCheckAfter && PhaseRepairAvailable(s,receivedAt) &&
                s.PhaseObservation.OutsideClockWindow(num,data,requestedAt,receivedAt)){s.PhaseCheckPending=true;s.Wake();}
            if(s.LastPhaseDevice!=0 && s.LastPhaseDevice!=device && speed==s.LastPhaseSpeed && window>=0 && window<=300){
                bool apart=PairPhasesApart(s.LastPhase,phase,window);
                long offset=Math.Abs((long)unchecked((int)(phase-s.LastPhase)));
                if(s.PhaseRepairUsed && !s.PhaseAlignedAfterRepair && window<=32 && offset+(window*6+7)/8<=32){
                    // Bound the offset even if the two samples came from opposite ends of the interval.
                    s.PhaseAlignedAfterRepair=true;s.PhaseCheckAfter=receivedAt+PhaseCheckCooldown;
                }
                if(apart && PhaseRepairAvailable(s,receivedAt) && receivedAt>=s.PhaseCheckAfter){s.PhaseCheckPending=true;s.Wake();}
                if(apart && !s.PhaseTraceComplete && (s.FirstPhaseWarningAt<0 || receivedAt-s.FirstPhaseWarningAt>=PhaseCheckCooldown)){
                    string detail=String.Format("Сеанс {0}, время {1} мс, скорость {2}/6, фаза KD {3}, NumPad {4}, окно измерения {5} мс.",
                        s.Epoch,receivedAt,speed,num?s.LastPhase:phase,num?phase:s.LastPhase,window);
                    LogWindowError("Расхождение фазы подсветки",new InvalidDataException(detail));
                    if(s.FirstPhaseWarningAt<0)s.FirstPhaseWarningAt=receivedAt;else s.PhaseTraceComplete=true;
                }
            }
            s.LastPhaseDevice=device;s.LastPhaseSpeed=speed;s.LastPhase=phase;s.LastPhaseRequestAt=requestedAt;
        }
        private const int PhaseCheckCooldown=20000;
        // On either side of this layout the longest spatial pulse takes 14080 ms
        // at independent layer speed 1. Include time for the final device frame.
        private static void NotePairPressForPhase(GmsPairSession s)
        {
            s.PhaseQuietUntil=s.Clock.ElapsedMilliseconds+15000;
        }
        private static bool PhaseRepairAvailable(GmsPairSession s,long now)
        {
            if(s.PhaseRepairUsed && s.PhaseAlignedAfterRepair && now>=s.PhaseCheckAfter)s.PhaseRepairUsed=false;
            return !s.PhaseRepairUsed;
        }
        private static bool PairPhasesApart(uint earlier,uint later,long duration)
        {
            long delta=unchecked((int)(later-earlier));
            return duration>=0 && duration<=300 && Math.Abs(delta)>96+(duration*6+7)/8;
        }
        private bool CanCheckPairPhase(GmsPairSession s)
        {
            return s.SharedBaseMotion && s.Layout.NumAnimated && !s.PhaseRepairUsed && !PairLevelChannelBusy && !s.LevelSourcePending &&
                !s.LevelsPending && !s.LevelsUncertain && !s.LevelsDeferred && GmsPairMatches(s) &&
                (windowsLightingSettings.GlobalEnabled.HasValue || windowsLightingSettings.Unconfigured && String.IsNullOrEmpty(windowsLightingSettings.Error));
        }
        private async Task<bool> ConfirmPairPhaseDrift(GmsPairSession s)
        {
            if(!CanCheckPairPhase(s))return false;
            s.PhaseCheckPending=false;
            // This deadline throttles future hints; it never schedules a read.
            s.PhaseCheckAfter=s.Clock.ElapsedMilliseconds+PhaseCheckCooldown;
            byte[] query=GmsPairGeometry.Command(0,0,0,0);
            long start=s.Clock.ElapsedMilliseconds,kdEnd,numStart,numEnd;
            byte[] kd,num;
            try{
                kd=await SendGmsPair(s,false,query,observeLevels:false);
                kdEnd=s.ReplyAt;
                CheckPairState(kd,s,false,true);
                numStart=s.Clock.ElapsedMilliseconds;
                num=await SendGmsPair(s,true,query,observeLevels:false);
                numEnd=s.ReplyAt;
                CheckPairState(num,s,true,true);
            }catch(OperationCanceledException){throw;}
            catch(Exception error){if(!TemporaryLightingReadError(error))throw;return false;}
            if(kd.Length<23 || num.Length<23 || (kd[22]&num[22]&1)==0 || kd[19]==0 || kd[17]==0 || num[19]==0 || num[17]==0 ||
                PairReplyLevels(kd)!=s.ObservedLevels || PairReplyLevels(num)!=s.ConfirmedLevels || kd[18]!=num[18])return false;
            if(!CanCheckPairPhase(s)){s.PhaseCheckPending=true;return false;}
            if(numEnd-start>300)return false;
            if(PairPhasesApart(Wire.U32(kd,8),Wire.U32(num,8),numEnd-start)){
                string detail=s.PhaseObservation.Describe(kd,start,kdEnd,num,numStart,numEnd);
                LogWindowError("Подтверждён сдвиг подсветки",new InvalidDataException(
                    String.Format("Сеанс {0}, фаза KD {1}, NumPad {2}, скорость {3}/6. {4}",
                        s.Epoch,Wire.U32(kd,8),Wire.U32(num,8),kd[18],detail)));
                return true;
            }
            s.PhaseObservation.Capture(kd,start,kdEnd,num,numStart,numEnd);
            return false;
        }
        // Only reads use this retry. A delayed USB endpoint can fail its first
        // feature request on arrival. Never replay a JOIN, profile or event.
        private static async Task<T> ReadLightingState<T>(Func<Task<T>> read,Func<bool> current,
            CancellationToken token,Func<T,bool> busy=null)
        {
            for(int attempt=0;;attempt++){
                token.ThrowIfCancellationRequested();
                if(!current())throw new OperationCanceledException();
                try{
                    T state=await read();
                    if(attempt==2 || busy==null || !busy(state))return state;
                }catch(Exception error){
                    if(attempt==2 || !TemporaryLightingReadError(error))throw;
                }
                await Task.Delay(attempt==0?250:750,token);
            }
        }
        private static bool TemporaryLightingReadError(Exception error)
        {
            if(error is KdLayerException || error is NumLayersLinkException)return PairStatus(error,4);
            var win32=error as Win32Exception;
            if(win32!=null){
                int code=win32.NativeErrorCode;
                return code==2 || code==21 || code==31 || code==32 || code==33 || code==121 || code==1167;
            }
            return error is TimeoutException || error is IOException || error is InvalidDataException;
        }
        private static void CheckPairState(byte[] data,GmsPairSession s,bool num,bool joined)
        {
            if(data==null || data.Length<22 || data[0]!='G' || data[1]!='L' || data[2]!=3 || data[3]!=63 ||
                data[21]!=(num?21:85) || data[16]>2 || data[17]>5 || data[18]<1 || data[18]>6 || data[19]>1 ||
                joined && (data[16]!=(num?s.NumProfile:s.Profile) || Wire.U32(data,4)!=s.Epoch || data[20]!=s.Side))
                throw new IOException("Сеанс пары изменился.");
        }
        private sealed class PairPhaseVerificationException : IOException
        {
            internal PairPhaseVerificationException(string message):base(message){}
        }

        private async Task VerifyAppliedPhase(GmsPairSession s)
        {
            // Both devices report the phase of their last rendered frame. Include
            // the USB request windows when comparing their samples at a common time.
            byte[] query=GmsPairGeometry.Command(0,0,0,0);
            for(int attempt=0;attempt<2;attempt++){
                long start=s.Clock.ElapsedMilliseconds;
                var kd=await SendGmsPair(s,false,query);
                long kdEnd=s.ReplyAt;
                CheckPairState(kd,s,false,true);
                long numStart=s.Clock.ElapsedMilliseconds;
                var num=await SendGmsPair(s,true,query);
                long end=s.ReplyAt;
                CheckPairState(num,s,true,true);
                if(kd.Length<23 || num.Length<23 || (kd[22]&num[22]&1)==0 || kd[18]!=num[18] ||
                    !s.IndependentScenes && PairReplyLevels(kd)!=PairReplyLevels(num))
                    throw new PairPhaseVerificationException("Устройства не подтвердили общие параметры подсветки.");
                if(kd[17]==0 || kd[19]==0 || num[17]==0 || num[19]==0)return;
                int speed=kd[18];
                long delta=unchecked((int)(Wire.U32(num,8)-Wire.U32(kd,8)));
                long earliest=(numStart-kdEnd)*speed/8, latest=((end-start)*speed+7)/8;
                const int tolerance=32;
                if(delta>=latest-tolerance && delta<=earliest+tolerance){
                    s.PhaseObservation.Capture(kd,start,kdEnd,num,numStart,end);
                    return;
                }
                if(delta<earliest-tolerance || delta>latest+tolerance)
                    throw new PairPhaseVerificationException("Фазы KD87A и NumPad после применения различаются.");
                // USB timing was too broad to decide. Repeat the read only.
            }
            throw new PairPhaseVerificationException("Не удалось подтвердить совпадение фаз KD87A и NumPad.");
        }
        private async Task OpenGmsPair(GmsPairSession s)
        {
            byte[] probe=GmsPairGeometry.Command(0,0,0,0);
            var kd=await ReadLightingState(()=>SendGmsPair(s,false,probe),()=>gmsPair==s,s.Cancel.Token);
            CheckPairState(kd,s,false,false);
            var num=await ReadLightingState(()=>SendGmsPair(s,true,probe),()=>gmsPair==s,s.Cancel.Token);
            CheckPairState(num,s,true,false);
            var previous=s.PreviousNum;
            if(previous!=null && previous.PreviousNum!=null && Wire.U32(num,4)==previous.PreviousNum.Epoch)
                previous=s.PreviousNum=previous.PreviousNum;
            bool retained=previous!=null && Wire.U32(num,4)==previous.Epoch;
            if(previous!=null && !retained && Wire.U32(num,4)!=0)
                throw new InvalidDataException("Сеанс NumPad изменился во время применения.");
            if(retained)CheckPairState(num,previous,true,true);
            if(s.OpenRetry && (Wire.U32(kd,4)!=0 || Wire.U32(num,4)!=0 && !retained))
                throw new InvalidDataException("Устройство уже участвует в другом сеансе подсветки.");
            s.NumAutonomous=num.Length>22 && (num[22]&1)!=0;
            bool autonomous=s.NumAutonomous && kd.Length>22 && (kd[22]&1)!=0;
            nonAutonomousKdPath=null;
            if(s.IndependentScenes && !autonomous){
                nonAutonomousKdPath=s.Path;nonAutonomousKdConnection=s.KdConnection;nonAutonomousNumConnection=numRgbConnection;
                throw new NotSupportedException("Для непрерывной реакции между устройствами без периодического опроса требуется автономный сеанс RGB на обоих устройствах.");
            }
            if(kd[16]!=s.Profile)throw new IOException("KD87A сменила активный профиль.");
            if(s.SystemPaused && numPausedConnection==numRgbConnection && SameNumWindowsIdentity(numPausedLamp,s.Identity,s.NumEpoch))
                numPauseUsedTransient=true;
            var phase=new PairPhaseSample(s.Profile,s.NumProfile);
            var beforeJoin=serviceTransport.Controller.RgbProfiles(s.Path);
            s.LevelEventRevision=beforeJoin==null?0:beforeJoin.EventRevision;
            s.KdJoined=true; // A missing receipt may still have created this epoch.
            kd=await SendGmsPair(s,false,s.JoinCommand(0),phase);
            CheckPairState(kd,s,false,true);
            s.NumJoined=true;
            uint desired=s.IndependentScenes?s.SavedNumLevels:PairReplyLevels(kd);
            s.SharedIndependentMotion=s.IndependentScenes && s.Layout.SharedCoordinates && kd[18]==((desired>>8)&255);
            bool sameScene=retained && previous.NumProfile==s.NumProfile && previous.IndependentScenes==s.IndependentScenes &&
                System.Linq.Enumerable.SequenceEqual(previous.Layout.Scene,s.Layout.Scene);
            var numJoin=s.JoinCommand(!s.SharedBaseMotion && num[16]==s.NumProfile?Wire.U32(num,8):0,num:true);
            var sharedPhase=s.SharedBaseMotion?phase:null;
            if(sameScene && (!s.IndependentScenes || s.NumRevision==previous.NumRevision && s.SavedNumLevels==previous.SavedNumLevels)){
                num=await SendGmsPair(s,true,numJoin,sharedPhase);
            }else{
                num=await s.Worker.LoadAndJoinTransientRgb(s.NumProfile,s.Layout.Scene,(byte)desired,(byte)(desired>>8),(desired>>16)!=0,
                    s.Cancel.Token,s.NumEpoch,s.Identity,s.SystemPaused,numJoin,sharedPhase,
                    s.IndependentScenes?s.NumRevision:0,s.SavedNumCrc,s.NumSelection);
            }
            CheckPairState(num,s,true,true);
            s.PreviousNum=null;
            await CheckGmsPair(s);
            s.Cancel.Token.ThrowIfCancellationRequested();
            if(s.Layout.SpatialOverlay && autonomous){
                s.Relay=true;
                UpdatePhysicalCapture();
            }
            if(s.SharedBaseMotion){
                long kdSetupAt=0;
                foreach(var body in s.Layout.Setup(false,s.Side,s.Profile,s.Epoch)){
                    kdSetupAt=s.Clock.ElapsedMilliseconds;
                    kd=await SendGmsPair(s,false,body);
                    CheckPairState(kd,s,false,true);
                }
                long kdSetupReply=s.ReplyAt,numSetupAt=s.Clock.ElapsedMilliseconds;
                var replies=await s.Worker.ExchangeLayersBatch(s.Layout.Setup(true,s.Side,s.NumProfile,s.Epoch),s.NumEpoch,s.Identity,s.Cancel.Token,s.SystemPaused);
                long numSetupReply=s.Clock.ElapsedMilliseconds;
                await CheckGmsPair(s);
                s.Cancel.Token.ThrowIfCancellationRequested();
                foreach(var reply in replies){CheckPairState(reply,s,true,true);num=reply;}
                if(autonomous){
                    // The NumPad batch supplies its last normal state within these bounds.
                    // Comparing the existing setup receipts needs no post-JOIN status request.
                    RecordPairPhase(s,false,kd,kdSetupAt,kdSetupReply);
                    RecordPairPhase(s,true,num,numSetupAt,numSetupReply);
                    s.PhaseObservation.Capture(kd,kdSetupAt,kdSetupReply,num,numSetupAt,numSetupReply);
                }
                // Autonomous firmware takes its starting phase only in JOIN. Geometry ACKs
                // already carry both event cursors and the current levels.
                if(!autonomous){
                    kd=await SendGmsPair(s,false,s.Command(2),phase);
                    CheckPairState(kd,s,false,true);
                }
                if(!s.IndependentScenes && (!autonomous || num[17]!=kd[17] || num[18]!=kd[18] || num[19]!=kd[19])){
                    uint priorLevels=PairReplyLevels(num);
                    uint levels=PairReplyLevels(kd)|(1u<<24);
                    num=await SendGmsPair(s,true,s.Command(2,0,levels,num:true),s.NumAutonomous?null:phase);
                    CheckPairState(num,s,true,true);
                    if(num[17]!=kd[17] || num[18]!=kd[18] || num[19]!=kd[19])
                        throw new IOException("NumPad не подтвердил общие уровни подсветки.");
                    if(autonomous)NotePairClockChange(s,priorLevels,PairReplyLevels(num));
                }
            }
            s.Streams[0].Available=Wire.U32(kd,12);
            s.Streams[1].Available=Wire.U32(num,12);
            s.ObservedLevels=PairReplyLevels(kd);
            s.DesiredLevels=s.ConfirmedLevels=PairReplyLevels(num);
            if(s.SharedBaseMotion && s.ApplyRequest!=0 && autonomous && s.Layout.NumAnimated &&
                kd[17]!=0 && kd[19]!=0 && num[17]!=0 && num[19]!=0)
                await VerifyAppliedPhase(s);
            s.Active=true;
            var profile=serviceTransport.Controller.RgbProfiles(s.Path);
            if(profile!=null && PairSceneMatches(s,profile))ObservePairLevels(s,profile);
            ResumeNumBrightnessSync();
            ShowGmsPair("Параметры подсветки переданы.",s);
        }

        private static uint PairReplyLevels(byte[] reply)
        { return (uint)(reply[17]|reply[18]<<8|reply[19]<<16); }

        private bool PairLevelChannelBusy {get{return NumBackgroundBlocked || numWindowsOperation || firmwareNumCaptureBusy;}}
        private const int PairLevelRetryDelay=100;

        private void ObservePairLevels(GmsPairSession s,RgbProfileState profile)
        {
            if(!s.NumAutonomous)return;
            int p=s.Profile;
            uint levels=(uint)(profile.Brightness[p]|profile.Speed[p]<<8|((profile.EnabledMask>>p)&1)<<16);
            if(profile.EventRevision>s.LevelEventRevision){
                s.LevelEventRevision=profile.EventRevision;
                // A profile notification can describe an older speed than the live JOIN reply.
                // Confirm a change with KD before forwarding it to the temporary NumPad profile.
                if(levels!=s.ObservedLevels || s.ReadingLevels || s.LevelReadFailed || s.LevelsUncertain){s.LevelSourcePending=true;s.Wake();}
            }
            if(s.LevelsDeferred && !PairLevelChannelBusy){
                s.LevelsDeferred=false;s.LevelsPending=true;s.Wake();
            }
        }

        private async Task ReadPairSourceLevels(GmsPairSession s)
        {
            s.LevelSourcePending=false;s.ReadingLevels=true;
            uint powerRevision=s.ForcedPowerRevision;
            byte[] reply;
            try{
                reply=await ReadLightingState(()=>SendGmsPair(s,false,GmsPairGeometry.Command(0,0,0,0)),
                    ()=>gmsPair==s,s.Cancel.Token);
            }catch(OperationCanceledException){throw;}
            catch(Exception error){
                if(!TemporaryLightingReadError(error))throw;
                s.LevelReadFailed=true;s.LevelsDeferred=false;
                // E1 already confirmed a power change independently of this live levels read.
                // Only that bit can proceed while the other KD levels are unknown.
                if(HasConfirmedFnPower(s)){
                    s.DesiredLevels=(s.ConfirmedLevels&0xffffu)|(s.DesiredLevels&0x10000u);
                    s.LevelsPending=s.DesiredLevels!=s.ConfirmedLevels||s.LevelsUncertain||s.ForcedPowerRevision!=s.AckedPowerRevision;
                }else s.LevelsPending=false;
                ShowGmsPair("Не удалось прочитать текущие яркость и скорость KD87A. "+error.Message,s);
                return;
            }finally{s.ReadingLevels=false;}
            CheckPairState(reply,s,false,true);
            uint actual=PairLevelsAtReply(s,powerRevision,PairReplyLevels(reply));
            if(actual!=s.ObservedLevels || s.DesiredLevels!=s.ConfirmedLevels || s.LevelsUncertain)
                SetPairSourceLevels(s,actual);
            s.LevelReadFailed=false;
        }

        private static uint PairLevelsAtReply(GmsPairSession s,uint atRequest,uint levels)
        {
            // An E1 received during this exchange supersedes the older power bit.
            // Keep its absolute goal until NumPad confirms the corresponding write.
            if(s.ForcedPowerRevision!=atRequest ||
                s.ForcedPowerRevision!=s.AckedPowerRevision && (s.LevelsPending || s.LevelsDeferred))
                return (levels&~0x10000u)|(s.DesiredLevels&0x10000u);
            return levels;
        }

        private static void SetPairSourceLevels(GmsPairSession s,uint levels)
        {
            NotePairClockChange(s,s.ObservedLevels,levels);
            uint changed=0;
            foreach(uint field in new[]{0xffu,0xff00u,0x10000u})if(((levels^s.ObservedLevels)&field)!=0)changed|=field;
            s.DesiredLevels=s.IndependentScenes?(s.DesiredLevels&~changed)|(levels&changed):levels;
            s.ObservedLevels=levels;
            if(s.ForcedPowerRevision==s.AckedPowerRevision)s.LevelRetries=0;
            s.LevelRetryAt=0;
            s.LevelsDeferred=false;s.LevelsPending=true;s.Wake();
        }
        private static void NotePairClockChange(GmsPairSession s,uint previous,uint current)
        {
            if(!s.SharedBaseMotion || previous==current || !s.Layout.NumAnimated)return;
            bool running=(current&0x10000)!=0 && (current&255)!=0;
            bool wasRunning=(previous&0x10000)!=0 && (previous&255)!=0;
            if(wasRunning==running && ((previous^current)&0xff00)==0)return;
            s.PhaseObservation.Reset();
            s.PhaseRepairPending=false;
            if(!running){s.PhaseCheckPending=false;return;}
            // KD can keep its clock running while a dark NumPad pauses its scene.
            if(!s.Active && s.PhaseRepairUsed)return; // A repair's own setup cannot request another JOIN.
            s.PhaseRepairUsed=false;s.PhaseAlignedAfterRepair=false;s.PhaseCheckPending=true;
        }

        private async Task FlushPairLevels(GmsPairSession s)
        {
            uint levels=s.DesiredLevels;
            uint powerRevision=s.ForcedPowerRevision;
            s.LevelsPending=false;
            if(levels==s.ConfirmedLevels && !s.LevelsUncertain && powerRevision==s.AckedPowerRevision)return;
            if(PairLevelChannelBusy){s.LevelsDeferred=true;return;}
            bool retry=s.LevelRetries!=0;
            uint previousLevels=s.ConfirmedLevels;
            try{
                if(retry){
                    // A lost SET reply can mean the first write already succeeded.
                    var state=await SendGmsPair(s,true,GmsPairGeometry.Command(0,0,0,0),observeLevels:false);
                    CheckPairState(state,s,true,true);
                    s.ConfirmedLevels=PairReplyLevels(state);
                    s.LevelsUncertain=false;
                    if(s.DesiredLevels!=levels || s.ForcedPowerRevision!=powerRevision)return;
                    if(s.ConfirmedLevels==levels){
                        s.AckedPowerRevision=powerRevision;
                        ResumeNumBrightnessSync();
                        NotePairClockChange(s,previousLevels,levels);
                        ShowGmsPair("Параметры подсветки переданы.",s);
                        return;
                    }
                    if(s.LevelSourcePending){s.LevelsPending=true;return;}
                    if(PairLevelChannelBusy){s.LevelsDeferred=true;return;}
                }
                var reply=await SendGmsPair(s,true,s.Command(2,0,levels|(1u<<24),num:true));
                CheckPairState(reply,s,true,true);
                if(PairReplyLevels(reply)!=levels)throw new IOException("NumPad не подтвердил параметры подсветки пары.");
                bool changed=s.ConfirmedLevels!=levels || s.LevelsUncertain;
                s.ConfirmedLevels=levels;s.LevelsUncertain=false;
                s.AckedPowerRevision=powerRevision;
                ResumeNumBrightnessSync();
                NotePairClockChange(s,previousLevels,levels);
                if(changed)ShowGmsPair("Параметры подсветки переданы.",s);
            }catch(Exception error){
                if(error is OperationCanceledException)throw;
                s.LevelsUncertain=true;
                if(s.DesiredLevels!=levels || s.ForcedPowerRevision!=powerRevision)return;
                if(!retry && TemporaryLightingReadError(error)){
                    s.LevelRetries=1;
                    s.LevelRetryAt=s.Clock.ElapsedMilliseconds+PairLevelRetryDelay;
                    s.LevelsPending=true;
                }else{
                    LogWindowError("Параметры подсветки пары KD87A и NumPad",error);
                    ShowGmsPair("NumPad не подтвердил яркость и скорость подсветки KD87A. "+error.Message,s);
                }
            }
        }

        private static bool PairStatus(Exception error,int status)
        {
            var kd=error as KdLayerException;
            var num=error as NumLayersLinkException;
            return kd!=null && kd.Status==status || num!=null && num.Status==status;
        }
        private static void WaitForPairEdge(GmsPairSession s,PairPressStream stream)
        {
            long now=s.Clock.ElapsedMilliseconds;
            stream.CheckFrontier=now<stream.FrontierDeadline;
            if(!stream.CheckFrontier){stream.RetryAt=0;stream.TailThrough=0;return;}
            stream.FrontierDelay=stream.FrontierDelay==0?20:Math.Min(80,stream.FrontierDelay*2);
            stream.RetryAt=Math.Min(stream.FrontierDeadline,now+stream.FrontierDelay);
        }

        private async Task<uint> QueryPairPressFrontier(GmsPairSession s,int device)
        {
            var reply=await SendGmsPair(s,device==1,GmsPairGeometry.Command(0,0,0,0));
            CheckPairState(reply,s,device==1,true);
            return Wire.U32(reply,12);
        }
        private async Task<byte[]> ReadPairEvent(GmsPairSession s,int device,uint seq)
        {
            byte[] e;
            try{e=await SendGmsPair(s,device==1,s.Command(3,seq,num:device==1));}
            catch(Exception error){if(!PairStatus(error,2))throw;return null;}
            if(e==null || e.Length<12 || Wire.U32(e,0)!=seq || e[8]>=(device==1?21:85) ||
                e[9]>5 || (e[10]|e[11]<<8)>=36000)throw new InvalidDataException("Неверное событие подсветки.");
            return e;
        }
        private async Task FindRetainedPairEvent(GmsPairSession s,int device,PairPressStream stream,uint missing)
        {
            uint frontier=await QueryPairPressFrontier(s,device);
            if(frontier<stream.Available){await RequestPairEventRepair(s);return;}
            stream.Available=frontier;
            // Both firmware variants retain at most 96 entries. READ can resolve
            // a contiguous suffix of the local event numbers, including a suffix
            // shorter than 96 when the shared ring also contains remote events.
            uint lo=Math.Max(missing,frontier>=96?frontier-95:1u),hi=frontier;
            byte[] oldest=null;long oldestReadAt=0;
            while(lo<=hi){
                uint mid=lo+(hi-lo)/2;
                var candidate=await ReadPairEvent(s,device,mid);
                if(candidate==null){
                    if(mid==hi)break;
                    lo=mid+1;
                }else{
                    oldest=candidate;oldestReadAt=s.ReplyAt;
                    if(mid==lo)break;
                    hi=mid-1;
                }
            }
            if(oldest!=null){
                if(Wire.U32(oldest,0)>missing)stream.TailThrough=Math.Max(stream.TailThrough,(ulong)frontier+1);
                stream.SourceThrough=Wire.U32(oldest,0)-1;
                stream.Event=oldest;stream.ReadAt=oldestReadAt;
                return;
            }
            // A status-2 READ can also mean that ownership changed. Recheck
            // this epoch before skipping unavailable source numbers.
            uint latest=await QueryPairPressFrontier(s,device);
            if(latest<frontier){await RequestPairEventRepair(s);return;}
            stream.SourceThrough=frontier;stream.Available=latest;
            if(latest==frontier)WaitForPairEdge(s,stream);
        }
        private async Task RelayPairPress(GmsPairSession s,int device)
        {
            var stream=s.Streams[device];
            if(stream.SourceThrough==uint.MaxValue || stream.PeerThrough==uint.MaxValue){await RequestPairEventRepair(s);return;}
            if(stream.Event==null){
                int signals=stream.Signals;
                stream.Signals=0; // A down arriving during either read belongs to the next pass.
                // A single wake can follow an older unreported press. Drain up
                // to the current source counter before waiting for another down.
                if(stream.CheckFrontier || signals>0){
                    uint frontier=await QueryPairPressFrontier(s,device);
                    if(frontier<Math.Max(stream.SourceThrough,stream.Available)){await RequestPairEventRepair(s);return;}
                    stream.Available=frontier;
                    // A HID chord can precede several separate additions to firmware history.
                    // Its size bounds the wait only. Only numbered device events are delivered.
                    if(signals>1)stream.TailThrough=Math.Max(stream.TailThrough,(ulong)stream.SourceThrough+(uint)signals);
                    if(stream.Available==stream.SourceThrough){
                        WaitForPairEdge(s,stream);
                        return;
                    }
                    stream.CheckFrontier=false;
                }
                uint next=stream.SourceThrough+1;
                stream.Event=await ReadPairEvent(s,device,next);
                if(stream.Event!=null)stream.ReadAt=s.ReplyAt;
                else {
                    await FindRetainedPairEvent(s,device,stream,next);
                    if(stream.Event==null)return;
                }
            }
            await CheckGmsPair(s);
            byte[] press=stream.Event;
            long age=Wire.U32(press,4)+s.Clock.ElapsedMilliseconds-stream.ReadAt;
            uint x=Wire.U32(press,8);
            // Both peers require contiguous numbers. Retire a known expired
            // impulse with mode zero (no light), including a lost previous ACK.
            bool expired=age>=48000;
            if(expired){age=0;x&=0xffff00ffu;}
            else if(press[9]!=0)NotePairPressForPhase(s);
            // Mode zero also consumes a sequence number; the peer acknowledges it without drawing.
            byte[] ack=null;
            bool rejected=false;
            uint peerSequence=stream.PeerThrough+1;
            try{ack=await SendGmsPair(s,device==0,s.Command(4,peerSequence,x,(uint)age,num:device==0));}
            catch(Exception error){if(!PairStatus(error,2))throw;rejected=true;}
            if(rejected){
                if(!expired && Wire.U32(press,4)+s.Clock.ElapsedMilliseconds-stream.ReadAt>=48000)return;
                await RequestPairEventRepair(s);return;
            }
            if(ack==null || ack.Length!=24)throw new InvalidDataException("Неполное подтверждение нажатия.");
            if(Array.Exists(ack,b=>b!=0)){
                CheckPairState(ack,s,device==0,true);
                var reverse=s.Streams[1-device];uint frontier=Wire.U32(ack,12);
                if(frontier<Math.Max(reverse.SourceThrough,reverse.Available)){await RequestPairEventRepair(s);return;}
                reverse.Available=frontier;
            }
            stream.PeerThrough=peerSequence;stream.SourceThrough=Wire.U32(press,0);stream.Event=null;
            if(stream.SourceThrough>=stream.TailThrough)stream.TailThrough=0;
            // After a gap or the first down after long idle, the next real edge
            // can still be entering the ring. Ordinary matched downs stop here.
            if(stream.SourceThrough==stream.Available){
                if(stream.TailThrough!=0 || expired)WaitForPairEdge(s,stream);
                else if(stream.Signals==0 && s.Clock.ElapsedMilliseconds<stream.PostIdleDeadline){
                    stream.FrontierDeadline=stream.PostIdleDeadline;
                    WaitForPairEdge(s,stream);
                }
            }
        }
        private async Task RequestPairEventRepair(GmsPairSession s)
        {
            // A rejected peer sequence or a reset/wrapped counter requires a
            // new epoch. Confirm both endpoints before asking for the handoff.
            byte[] query=GmsPairGeometry.Command(0,0,0,0);
            CheckPairState(await SendGmsPair(s,false,query),s,false,true);
            CheckPairState(await SendGmsPair(s,true,query),s,true,true);
            s.EventRepairRequested=true;
        }
        private async Task RunPairEvents(GmsPairSession s)
        {
            var token=s.Cancel.Token;
            while(true){
                token.ThrowIfCancellationRequested();
                if(s.LevelSourcePending)await ReadPairSourceLevels(s);
                if(!s.LevelSourcePending && s.LevelsPending && s.LevelRetryAt<=s.Clock.ElapsedMilliseconds)await FlushPairLevels(s);
                for(int i=0;s.Relay && i<2;i++){
                    var stream=s.Streams[i];
                    if(!stream.HasWork || stream.RetryAt>s.Clock.ElapsedMilliseconds)continue;
                    try{await RelayPairPress(s,i);stream.Backoff=0;if(s.EventRepairRequested)return;}
                    catch(Exception error){
                        if(!PairStatus(error,4) && !(error is TimeoutException || error is KdLayerTransportException ||
                            error is NumLayerTransportException || error is InvalidDataException ||
                            error is Win32Exception && TemporaryLightingReadError(error)))throw;
                        // Retain exactly the same event/sequence. A new down may resume a
                        // stalled direction, but an unavailable channel cannot drive idle traffic.
                        if(stream.Event==null)stream.CheckFrontier=true;
                        if(stream.Backoff>=3){stream.AwaitNextPress=true;continue;}
                        stream.RetryAt=s.Clock.ElapsedMilliseconds+(35L<<stream.Backoff++);
                    }
                }
                if(s.PhaseCheckPending && !s.PhaseRepairPending && await ConfirmPairPhaseDrift(s))
                    s.PhaseRepairPending=true;
                int wait=s.LevelSourcePending?0:s.LevelsPending?(int)Math.Max(0,s.LevelRetryAt-s.Clock.ElapsedMilliseconds):Timeout.Infinite;
                if(s.Relay)foreach(var stream in s.Streams)if(stream.HasWork){
                    int due=(int)Math.Max(0,stream.RetryAt-s.Clock.ElapsedMilliseconds);
                    wait=wait<0?due:Math.Min(wait,due);
                }
                if(s.PhaseRepairPending && CanCheckPairPhase(s)){
                    long remaining=s.PhaseQuietUntil-s.Clock.ElapsedMilliseconds;
                    if(remaining>0){
                        // Only a confirmed drift arms this one-shot wait. A press
                        // wakes the worker immediately and extends the quiet window.
                        wait=wait<0?(int)remaining:Math.Min(wait,(int)remaining);
                    }else if(wait<0){
                        s.PhaseRepairRequested=true;
                        return;
                    }
                }
                if(wait!=0)await s.Input.WaitAsync(wait,token);
            }
        }
        private async Task RunGmsPair(GmsPairSession s)
        {
            // Publish the task before any synchronous device completion can request retirement.
            await Task.Yield();
            bool retry=false,verifyAgain=false;
            try{
                await OpenGmsPair(s);
                await RunPairEvents(s);
            }catch(OperationCanceledException){
                if(s.ApplyRequest!=0 && !s.Active && !s.Cancel.IsCancellationRequested){
                    retry=!s.OpenRetry;
                    if(!retry)ShowGmsPair("Не удалось подтвердить синхронизацию после применения.");
                }
            }
            catch(Exception error){
                retry=!s.Active && !s.OpenRetry && RetryablePairOpenError(error);
                verifyAgain=retry && s.ApplyRequest!=0 && error is PairPhaseVerificationException;
                if(!retry)LogWindowError("Синхронизация подсветки KD87A и NumPad",error);
                s.Active=false;
                ShowGmsPair(retry?"Повторная синхронизация подсветки…":"Синхронизация подсветки прервана. "+error.Message);
            }
            s.Retiring=true;
            if(s.Relay){s.Relay=false;UpdatePhysicalCapture();}
            try{
                if(s.WindowsTransferReady!=null){
                    s.WindowsTransferReady.TrySetResult(true);
                    await s.WindowsTransferFinished.Task;
                }
                if(s.KdReadyForApply!=null)await HoldNumDuringKdApply(s);
                bool eventRepair=s.EventRepairRequested && !s.Cancel.IsCancellationRequested;
                if((verifyAgain || eventRepair) && !s.Cancel.IsCancellationRequested && await ReleaseKdForApply(s)){
                    if(!s.Cancel.IsCancellationRequested && gmsPair==s && KdLeaveCurrent(s)){
                        gmsOpenRetryEpoch=s.Epoch;gmsOpenRetryApply=verifyAgain?s.ApplyRequest:0;
                        if(TryStartApplySuccessor(s)){retry=false;eventRepair=false;}
                        else{gmsOpenRetryEpoch=0;gmsOpenRetryApply=0;}
                    }
                }
                bool repair=(s.PhaseRepairRequested || eventRepair) && !s.Cancel.IsCancellationRequested;
                if(eventRepair && FirmwareBusy && gmsPair==s && s.KdJoined && s.NumJoined &&
                    !s.Cancel.IsCancellationRequested && !s.NumGone && KdLeaveCurrent(s) &&
                    s.NumModel==NumRomWorker.SelectedModel && pairBeforeSleep==null){
                    // Finish the KD release when the current operation completes.
                    // Keep the live NumPad scene for the successor in the meantime.
                    pendingKdLeave=s;pairBeforeSleep=s;
                    gmsOpenRetryEpoch=s.Epoch;gmsOpenRetryApply=0;
                    return;
                }
                if(!serviceSuspended && await LeaveGmsPair(s,retry||repair) && (retry||repair) && !s.Cancel.IsCancellationRequested){
                    // Finish and verify both old endpoints before permitting a fresh epoch.
                    if(retry)await Task.Delay(350,s.Cancel.Token);
                    if(gmsPair==s && !s.Cancel.IsCancellationRequested){
                        gmsOpenRetryEpoch=s.Epoch;
                        if(retry)gmsOpenRetryApply=s.ApplyRequest;
                        if(s.PhaseRepairRequested)gmsPhaseRepairEpoch=s.Epoch;
                    }
                }
            }
            catch(OperationCanceledException){}
            finally{
                if(s.KdReadyForApply!=null)s.KdReadyForApply.TrySetResult(false);
                if(gmsPair==s)gmsPair=null;
                s.Worker.Dispose();s.Input.Dispose();s.Cancel.Dispose();
                if(s.Active && gmsPair==null)ShowGmsPair("Связь пары завершена.");
                // A new connection can become ready before the previous operation returns.
                if(!closing && !gmsPairStopping && !serviceSuspended){ObserveGmsPair();ResumeNumBrightnessSync();}
            }
        }
        private async Task<bool> ReleaseKdForApply(GmsPairSession s)
        {
            try{
                if(KdLeaveCurrent(s) && await ReleaseKdPair(s,true)){
                    s.KdJoined=false;
                    return KdLeaveCurrent(s) && !s.NumGone;
                }
            }catch(Exception error){LogWindowError("Освобождение KD87A перед применением",error);}
            return false;
        }
        private async Task HoldNumDuringKdApply(GmsPairSession s)
        {
            bool ready=await ReleaseKdForApply(s) && !s.KdApplyFinished.Task.IsCompleted;
            s.KdReadyForApply.TrySetResult(ready);
            if(!ready || !await s.KdApplyFinished.Task || gmsPair!=s || !KdLeaveCurrent(s) ||
                s.NumGone || !gmsPairEnabled || gmsPairStopping || s.NumModel!=NumRomWorker.SelectedModel)return;

            if(TryStartApplySuccessor(s))return;
            // A save receipt can precede the final readback. Keep the old scene
            // while ordinary discovery callbacks finish, with no background reads.
            s.ApplyHandoff=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(var limit=new CancellationTokenSource(3000))
            using(limit.Token.Register(()=>s.ApplyHandoff.TrySetResult(false))){
                await s.ApplyHandoff.Task;
            }
        }
        private bool TryStartApplySuccessor(GmsPairSession s)
        {
            // RunGmsPair yields before opening either endpoint.
            gmsPair=null;
            try{
                ObserveGmsPair();
                var next=gmsPair;
                if(next!=null && (next.ApplyRequest!=0 || s.SelectionHandoff || s.EventRepairRequested) && next.NumEpoch==s.NumEpoch && next.NumModel==s.NumModel &&
                    next.KdConnection==s.KdConnection && String.Equals(next.Path,s.Path,StringComparison.OrdinalIgnoreCase) &&
                    next.Identity.Container==s.Identity.Container && String.Equals(next.Identity.ControlPath,s.Identity.ControlPath,StringComparison.OrdinalIgnoreCase)){
                    next.PreviousNum=s;
                    s.NumJoined=false;
                }
                return next!=null;
            }finally{if(gmsPair==null)gmsPair=s;}
        }
        private static bool RetryablePairOpenError(Exception error)
        {
            return error is PairPhaseVerificationException || error is TimeoutException || error is KdLayerTransportException || error is NumLayerTransportException || PairStatus(error,4) ||
                error is Win32Exception && TemporaryLightingReadError(error);
        }
        private async Task<bool> LeaveGmsPair(GmsPairSession s,bool verifyEpoch)
        {
            // A release carries the old epoch and is addressed to the bound USB endpoint.
            bool released=true;
            if(s.NumJoined && !s.NumGone && !s.WaitingForWindowsFrame && NumRomWorker.SelectedModel==s.NumModel)
                try{await ReleaseNumProfile(s.Worker,s,verifyEpoch || s.PreviousNum!=null);}
                catch(Exception error){released=false;LogWindowError("Восстановление подсветки NumPad",error);}
            if(s.PreviousNum!=null && !s.NumGone && NumRomWorker.SelectedModel==s.NumModel)
                try{await ReleaseNumProfile(s.Worker,s.PreviousNum,true);}
                catch(Exception error){released=false;LogWindowError("Восстановление подсветки NumPad",error);}
            if(s.KdJoined && KdLeaveCurrent(s)){
                try{
                    if(!await ReleaseKdPair(s,verifyEpoch)){
                        pendingKdLeave=s;
                        if(released && s.EventRepairRequested && !s.NumGone && !s.Cancel.IsCancellationRequested &&
                            gmsPair==s && NumRomWorker.SelectedModel==s.NumModel){
                            // ObserveGmsPair finishes the pending KD release before opening a
                            // new epoch. Preserve this repair across the busy operation.
                            gmsOpenRetryEpoch=s.Epoch;gmsOpenRetryApply=0;
                        }
                        released=false;
                    }
                }
                catch(Exception error){released=false;LogWindowError("Восстановление подсветки KD87A",error);}
            }
            s.ReleaseConfirmed=released && !s.KdGone && !s.NumGone &&
                (!s.NumJoined || NumRomWorker.SelectedModel==s.NumModel) && (!s.KdJoined || KdLeaveCurrent(s));
            return s.ReleaseConfirmed;
        }
        private bool KdLeaveCurrent(GmsPairSession s)
        {
            return !closing && !serviceSuspended && !s.KdGone && serviceTransport!=null &&
                serviceTransport.Controller.Connection(s.Path)==s.KdConnection;
        }
        private async Task<bool> ReleaseKdPair(GmsPairSession s,bool checkEpoch)
        {
            // A busy application operation will publish its completion. Allow it to finish
            // without keeping the retiring pair worker or blocking a new USB operation.
            for(int attempt=0;KdLeaveCurrent(s);attempt++){
                if(FirmwareBusy)return false;
                try{
                    if(checkEpoch){
                        var current=await KdLayerLink(s.Path,s.KdConnection,GmsPairGeometry.Command(0,0,0,0));
                        CheckPairState(current,s,false,false);
                        if(Wire.U32(current,4)!=s.Epoch || !KdLeaveCurrent(s))return true;
                        CheckPairState(current,s,false,true);
                    }
                    var reply=await KdLayerLink(s.Path,s.KdConnection,s.Command(5));
                    CheckPairState(reply,s,false,false);
                    if(Wire.U32(reply,4)!=0 || reply[20]!=0)throw new IOException("KD87A не подтвердила выход из пары.");
                    return true;
                }catch(Exception error){
                    if(!KdLeaveCurrent(s))return true;
                    if(FirmwareBusy)return false;
                    if(attempt>=2 || !(TemporaryLightingReadError(error) || !checkEpoch && PairStatus(error,2)))throw;
                    checkEpoch=true;
                }
                await Task.Delay(attempt==0?40:140);
            }
            return true;
        }
        private async Task FinishPendingKdLeave(GmsPairSession s)
        {
            await Task.Yield();
            bool done=true;
            try{done=await ReleaseKdPair(s,true);}
            catch(Exception error){LogWindowError("Восстановление подсветки KD87A",error);}
            finally{
                if(done && pendingKdLeave==s)pendingKdLeave=null;
                restoringKdProfile=null;
                if(!closing && !gmsPairStopping && !serviceSuspended){ObserveGmsPair();ResumeNumBrightnessSync();}
            }
        }
        private async Task ReleaseNumProfile(NumRomWorker worker,GmsPairSession s,bool checkEpoch)
        {
            using(var limit=new CancellationTokenSource(1200)){
                removingNumProfile=s;numLeaveCancellation=limit;numLeaveInterrupted=false;
                int retries=0;
                checkEpoch=checkEpoch || s.Cancel.IsCancellationRequested;
                NumLayersLinkException rejectedLeave=null;
                try{
                    while(true){
                        limit.Token.ThrowIfCancellationRequested();
                        try{
                            if(checkEpoch){
                                var current=await worker.ExchangeLayersLink(GmsPairGeometry.Command(0,0,0,0),s.NumEpoch,s.Identity,limit.Token);
                                CheckPairState(current,s,true,false);
                                uint epoch=Wire.U32(current,4);
                                if(current[20]>2 || (epoch==0)!=(current[20]==0))
                                    throw new InvalidDataException("NumPad вернул несогласованные сведения о сеансе подсветки.");
                                if(epoch!=s.Epoch)return;
                                CheckPairState(current,s,true,true);
                                if(rejectedLeave!=null)
                                    throw new InvalidOperationException("После команды выхода NumPad по-прежнему подтверждает прежний сеанс подсветки.",rejectedLeave);
                                limit.Token.ThrowIfCancellationRequested();
                            }
                            byte[] reply;
                            try{reply=await worker.ExchangeLayersLink(s.Command(5,num:true),s.NumEpoch,s.Identity,limit.Token);}
                            catch(NumLayersLinkException rejected){
                                // A missing temporary scene can return ACK=0 with status 0.
                                // A fresh state receipt distinguishes an absent epoch from a failed LEAVE.
                                if(rejected.Status!=0 && rejected.Status!=2)throw;
                                rejectedLeave=rejected;
                                checkEpoch=true;
                                continue;
                            }
                            CheckPairState(reply,s,true,false);
                            if(Wire.U32(reply,4)!=0 || reply[20]!=0)throw new IOException("NumPad не подтвердил выход из пары.");
                            return;
                        }catch(Exception error){
                            var win32=error as Win32Exception;
                            if(win32!=null && (win32.NativeErrorCode==2 || win32.NativeErrorCode==1167)){s.NumGone=true;return;}
                            if(!PairStatus(error,4) && (++retries>2 || !TemporaryLightingReadError(error)))throw;
                            // A missing receipt may mean LEAVE already succeeded. Read first.
                            checkEpoch=true;
                        }
                        await Task.Delay(40,limit.Token);
                    }
                }catch(OperationCanceledException){if(!numLeaveInterrupted)throw;
                }finally{removingNumProfile=null;numLeaveCancellation=null;}
            }
        }
        private async Task RestoreNumAfterWake(GmsPairSession previous)
        {
            await Task.Yield();
            try{
                if(serviceSuspended){pairBeforeSleep=previous;return;}
                if(closing || numWindowsActual==null || numRgbActual==null || numRgbActual.Epoch!=previous.NumEpoch ||
                    previous.NumModel!=NumRomWorker.SelectedModel || previous.Identity.Container!=numWindowsActual.Container ||
                    !String.Equals(previous.Identity.ControlPath,numWindowsActual.ControlPath,StringComparison.OrdinalIgnoreCase))return;
                using(var worker=new NumRomWorker()){
                    await ReleaseNumProfile(worker,previous,true);
                    if(previous.PreviousNum!=null)await ReleaseNumProfile(worker,previous.PreviousNum,true);
                }
            }
            catch(Exception error){LogWindowError("Восстановление подсветки NumPad после сна",error);}
            finally{restoringNumProfile=null;ObserveGmsPair();ResumeNumBrightnessSync();}
        }
        private Task RetireGmsPair()
        {
            var previous=gmsPair;
            if(previous==null)return restoringNumProfile??Task.FromResult(false);
            previous.Stop();
            return previous.Work??Task.FromResult(false);
        }
        private async Task StopGmsPair()
        {
            gmsPairStopping=true;
            if(pairTopologyDelay!=null)pairTopologyDelay.Cancel();
            await RetireGmsPair();
            if(pairBeforeSleep!=null && (pairBeforeSleep.WaitingForWindowsFrame || pairBeforeSleep.EventRepairRequested)){
                var retained=pairBeforeSleep;pairBeforeSleep=null;
                await RestoreNumAfterWake(retained);
            }
            if(restoringKdProfile!=null)await restoringKdProfile;
            if(pendingKdLeave!=null && KdLeaveCurrent(pendingKdLeave) && FirmwareBusy){
                shutdownKdIdle=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                try{await Task.WhenAny(shutdownKdIdle.Task,Task.Delay(1200));}
                finally{shutdownKdIdle=null;}
            }
            if(pendingKdLeave!=null){
                await FinishPendingKdLeave(pendingKdLeave);
                if(pendingKdLeave!=null){
                    LogWindowError("Восстановление подсветки KD87A",new IOException("Канал остался занят при закрытии Центра."));
                    pendingKdLeave=null;
                }
            }
        }
        private async void SettlePairTopology()
        {
            if(!gmsPairEnabled || closing || gmsPairStopping)return;
            var previous=pairTopologyDelay;
            using(var delay=new CancellationTokenSource()){
                pairTopologyDelay=delay;
                if(previous!=null)previous.Cancel();
                try{await Task.Delay(500,delay.Token);}
                catch(OperationCanceledException){return;}
                finally{if(pairTopologyDelay==delay)pairTopologyDelay=null;}
            }
            if(!serviceSuspended && !closing && !gmsPairStopping)ObserveGmsPair();
        }
        private async void ShowGmsPair(string message,GmsPairSession session=null)
        {
            if(session==null && gmsPairMessage==message)return;
            gmsPairMessage=message;
            if(closing || IsDisposed || web==null || web.CoreWebView2==null)return;
            var state=new{
                active=session!=null,message,
                kdConnection=session==null?0:session.KdConnection,numEpoch=session==null?0:session.NumEpoch,
                profile=session==null?-1:(int)session.Profile,numProfile=session==null?-1:(int)session.NumProfile,
                independentScenes=session!=null && session.IndependentScenes,sharedBaseMotion=session!=null && session.SharedBaseMotion,numKeyMask=0,
                brightness=session==null?0:session.ConfirmedLevels&255,
                speed=session==null?0:(session.ConfirmedLevels>>8)&255,
                side=session==null?null:session.Side==1?"left":"right",
                enabled=session!=null && (session.ConfirmedLevels&(1u<<16))!=0,
                scene=session==null?null:Array.ConvertAll(session.Layout.Scene,value=>(int)value)};
            try{await web.ExecuteScriptAsync("window.__nativeGmsPair&&window.__nativeGmsPair("+
                Program.Json.Serialize(state)+")");}catch(Exception){}
        }
    }
}
