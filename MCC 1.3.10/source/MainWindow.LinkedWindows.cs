using System;
using System.IO;

namespace MedvedControl
{
    internal sealed class LinkedWindowsChoice
    {
        internal readonly string KdPath;
        internal readonly uint KdConnection,NumConnection,NumEpoch;
        internal readonly bool Enabled,Explicit,ClaimWindows;

        internal LinkedWindowsChoice(string path,uint kdConnection,uint numConnection,uint numEpoch,bool enabled,bool explicitChoice,bool claimWindows=false)
        {
            KdPath=path;KdConnection=kdConnection;NumConnection=numConnection;NumEpoch=numEpoch;
            Enabled=enabled;Explicit=explicitChoice;ClaimWindows=claimWindows&&enabled;
        }

        internal bool SamePair(LinkedWindowsChoice other)
        {
            return other!=null && KdConnection==other.KdConnection && NumConnection==other.NumConnection &&
                NumEpoch==other.NumEpoch && String.Equals(KdPath,other.KdPath,StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class LinkedWindowsState
    {
        internal LinkedWindowsChoice Kd;
        internal bool Global,KdGate,KdOwnedByWindows,NumPolicy,NumPreferred,NumAllowed,NumActive;
        internal uint Revision;
        internal bool Matches(bool enabled)
        {
            // A Windows frame can arrive later. OFF requires confirmed release.
            return NumPolicy==enabled && NumPreferred==enabled && NumAllowed==enabled && (enabled||!NumActive);
        }
    }

    internal sealed class LinkedWindowsMode
    {
        private LinkedWindowsState previous;
        private LinkedWindowsChoice pending,attempted;
        private bool pausedHere,disablingEnabledNum;

        internal void Reset(){previous=null;pending=null;attempted=null;pausedHere=false;}
        internal void Queue(LinkedWindowsChoice choice){pending=choice;attempted=null;}

        internal bool IsCurrent(LinkedWindowsChoice choice,LinkedWindowsState state)
        {
            return ReferenceEquals(attempted,choice) && state!=null && choice.SamePair(state.Kd) &&
                choice.Enabled==state.Kd.Enabled && (state.Global||choice.Explicit&&!choice.Enabled) &&
                (choice.Enabled?state.KdGate:!state.KdOwnedByWindows);
        }

        internal LinkedWindowsChoice Observe(LinkedWindowsState state,bool busy)
        {
            if(state==null)return null;
            bool samePair=state.Kd.SamePair(previous==null?null:previous.Kd);
            bool changed=samePair&&state.Kd.Enabled!=previous.Kd.Enabled;
            bool enableEdge=changed&&state.Global&&previous.Global&&state.Kd.Enabled;
            if(!samePair||changed||previous.Global!=state.Global){
                attempted=null;
                if(!samePair)pausedHere=false;
                if(pending!=null&&(!pending.Explicit||!pending.SamePair(state.Kd)||pending.Enabled!=state.Kd.Enabled))
                    pending=null;
            }
            previous=state;
            bool needsClaim=pending!=null && pending.ClaimWindows && !state.NumActive;
            if(state.Matches(state.Kd.Enabled) && !needsClaim){
                pending=null;
                if(!busy)attempted=null;
                if(state.Kd.Enabled)pausedHere=false;
                return null;
            }
            if(pending==null && state.Global && (!state.Kd.Enabled||enableEdge||pausedHere))
                pending=state.Kd;
            if(busy||pending==null||attempted!=null)return null;
            if(!pending.SamePair(state.Kd)||pending.Enabled!=state.Kd.Enabled||
                !state.Global&&(!pending.Explicit||pending.Enabled))return null;
            if(pending.Enabled?!state.KdGate:state.KdOwnedByWindows)return null;
            disablingEnabledNum=!pending.Enabled && state.NumPolicy;
            attempted=pending;pending=null;
            return attempted;
        }

        internal void Complete(LinkedWindowsChoice choice,bool success)
        {
            if(success && ReferenceEquals(attempted,choice))pausedHere=disablingEnabledNum;
        }

        internal void Defer(LinkedWindowsChoice choice)
        {
            if(ReferenceEquals(attempted,choice)){attempted=null;pending=choice;}
        }
    }

    internal sealed partial class MainWindow
    {
        private readonly LinkedWindowsMode linkedWindows=new LinkedWindowsMode();
        private bool linkedWindowsRunning;

        private LinkedWindowsState ReadLinkedWindowsState(bool checkingWrite=false)
        {
            if(!gmsPairEnabled||KdPolicyGatePending||closing||serviceSuspended||Program.TestMode||serviceDiscovery==null||
                serviceTransport==null||windowsLightingSettings==null||!windowsLightingSettings.GlobalEnabled.HasValue||
                numWindowsActual==null||!numWindowsActual.Supported||numWindowsActual.Pending||
                numWindowsConnection!=numRgbConnection||numWindowsActual.Epoch==0||
                firmwareNumStatus==null||firmwareNumStatus.Phase!="user")return null;
            var entry=serviceDiscovery.SingleTarget(1);
            if(entry==null)return null;
            string path=entry.Path;
            var controller=serviceTransport.Controller;
            var kd=controller.LightingActual(path);
            if(kd==null||!controller.Ready(path)||!checkingWrite&&controller.LightingPending(path)||controller.Error(path)!=null||
                (kd.Owner!=1&&kd.Owner!=2))return null;
            var kdPolicy=KdLampPolicy(path);
            var numPolicy=NumWindowsPolicy(numWindowsActual);
            if(kdPolicy==null||!kdPolicy.known||numPolicy==null||!numPolicy.known)return null;
            return new LinkedWindowsState{
                Kd=new LinkedWindowsChoice(path,controller.Connection(path),numRgbConnection,numWindowsActual.Epoch,kdPolicy.enabled,false),
                Global=windowsLightingSettings.GlobalEnabled.Value,KdGate=kd.WindowsEnabled,KdOwnedByWindows=kd.Owner==2,
                NumPolicy=numPolicy.enabled,NumPreferred=numWindowsActual.Preferred,NumAllowed=numWindowsActual.Allowed,
                NumActive=numWindowsActual.Active,Revision=windowsLightingSettings.Revision};
        }

        private void QueueLinkedWindowsChoice(string kdPath,uint kdConnection,uint numConnection,uint numEpoch,bool enabled,bool claimWindows=false)
        {
            if(!gmsPairEnabled||numConnection!=numRgbConnection)return;
            linkedWindows.Queue(new LinkedWindowsChoice(kdPath,kdConnection,numConnection,numEpoch,enabled,true,claimWindows));
            ResumeLinkedWindowsMode();
        }

        private void CheckLinkedWindowsChoice(NumWindowsRequest request)
        {
            if(request.Linked!=null && (lightingOperation!=null||!linkedWindows.IsCurrent(request.Linked,ReadLinkedWindowsState(true))))
                throw new IOException("Состояние пары изменилось при переключении освещения Windows.");
        }

        private async void ResumeLinkedWindowsMode()
        {
            if(exitAccepted||!gmsPairEnabled||linkedWindowsRunning||lightingOperation!=null)return;
            var state=ReadLinkedWindowsState();
            bool busy=NumBackgroundBlocked||numWindowsOperation||firmwareNumCaptureBusy||numWindowsReadPending;
            var choice=linkedWindows.Observe(state,busy);
            if(choice==null)return;
            linkedWindowsRunning=true;
            try{
                var request=new NumWindowsRequest{Connection=choice.NumConnection,Epoch=choice.NumEpoch,
                    RegistryRevision=state.Revision,Enabled=choice.Enabled,Linked=choice};
                linkedWindows.Complete(choice,await RunNumWindows("mode",request));
            }catch(Exception error){LightingError(error.Message);}
            finally{linkedWindowsRunning=false;}
            // Another choice may have arrived while the device acknowledged the first.
            ResumeLinkedWindowsMode();
        }
    }
}
