using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private WindowsLightingSettings windowsLightingSettings;
        private bool kdPolicyReadPending;
        private KdPolicyObservation kdPolicy;
        private sealed class KdPolicyObservation
        {
            internal string Path;
            internal Guid Container;
            internal uint Connection, NumConnection;
            internal bool Enabled;
            internal bool? Wanted, Sent;
        }
        private bool KdPolicyGatePending
        { get{return kdPolicy!=null && (kdPolicy.Wanted.HasValue || kdPolicy.Sent.HasValue);} }
        private LightingOperation lightingOperation;
        private sealed class LightingGateTarget
        {
            internal string Path;
            internal uint Connection;
            internal bool Before;
            internal byte Target;
        }
        private sealed class LightingOperation
        {
            internal WindowsLightingSettings.WindowsLightingTransaction Policy;
            internal bool Enabled;
            internal bool DeferNotify;
            internal ulong KdEpoch;
            internal List<LightingGateTarget> Gates;
            internal uint NumConnection,NumEpoch;
        }
        private sealed class KdWindowsOwnerRequest
        {
            internal LightingGateTarget Gate;
            internal HidLampEntry Lamp;
            internal ulong Epoch;
            internal bool MedvedObserved;
            internal uint NumConnection,NumEpoch;
            internal readonly CancellationTokenSource Cancel=new CancellationTokenSource();
            internal TaskCompletionSource<bool> Readback;
        }
        private KdWindowsOwnerRequest kdWindowsOwner;
        private object WindowsLightingRow()
        {
            return windowsLightingSettings==null?null:new {
                revision=windowsLightingSettings.Revision,devices=windowsLightingSettings.States,
                supported=windowsLightingSettings.SupportsSystemLighting,globalEnabled=windowsLightingSettings.GlobalEnabled,error=windowsLightingSettings.Error,
                pending=lightingOperation!=null
            };
        }
        private object LightingRow(string path)
        {
            EventController c=serviceTransport.Controller;LightingStatus s=c.LightingActual(path);
            return new {supported=c.LightingSupported(path),pending=c.LightingPending(path),known=s!=null,
                enabled=s!=null&&s.WindowsEnabled,owner=s==null?"unknown":s.Owner==2?"windows":"medved",
                revision=s==null?0:s.Revision,live=c.LightingLive(path),error=c.LightingEventError(path)??c.Error(path)};
        }
        private async void LightingError(string message)
        {
            if(closing||IsDisposed||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeLightingError&&window.__nativeLightingError("+Program.Json.Serialize(message)+")");}catch(Exception){}
        }
        private WindowsLightingDeviceState KdLampPolicy(string path)
        {
            var kd=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
            if(kd==null || !String.Equals(kd.Path,path,StringComparison.OrdinalIgnoreCase) || windowsLightingSettings==null)return null;
            return windowsLightingSettings.SingleDeviceState(1,kd.ContainerId);
        }

        private bool KdAllowsMedvedPair(string path,LightingStatus lighting)
        {
            if(lighting==null || lighting.Owner!=1)return false;
            if(!lighting.WindowsEnabled || windowsLightingSettings!=null && windowsLightingSettings.GlobalEnabled==false)return true;
            var policy=KdLampPolicy(path);
            return policy!=null && !policy.enabled;
        }

        private async void SetLightingFromUi(Dictionary<string,object> message)
        {
            object mirror;
            bool pair=message.TryGetValue("mirrorNum",out mirror) && Equals(mirror,true);
            if(pair && !Program.TestMode && !closing){
                var background=PendingNumBackgroundOperation();
                if(background!=null){
                    try{await background;}finally{rgbSaveWaitingForNum=false;}
                }
            }
            if(Program.TestMode||closing||serviceSuspended||FirmwareBusy||serviceTransport==null||serviceDiscovery==null||windowsLightingSettings==null||lightingOperation!=null||
                kdPolicy!=null&&kdPolicy.Sent.HasValue){LightingError("Связь с устройством занята или недоступна");return;}
            object enabledValue,targetsValue,revisionValue;
            if(!message.TryGetValue("enabled",out enabledValue)||!(enabledValue is bool)||!message.TryGetValue("targets",out targetsValue)||!(targetsValue is IList)||
                !message.TryGetValue("revision",out revisionValue)||!(revisionValue is int||revisionValue is long)||Convert.ToInt64(revisionValue)<1||Convert.ToInt64(revisionValue)>uint.MaxValue)
            {LightingError("Некорректный запрос подсветки");return;}
            IList targets=(IList)targetsValue;var gates=new List<LightingGateTarget>();var selected=new List<byte>();
            if(targets.Count<1||targets.Count>2){LightingError("Устройство не выбрано");return;}
            foreach(object item in targets)
            {
                var value=item as Dictionary<string,object>;object name;
                if(value==null||!value.TryGetValue("target",out name)||!(name is string))
                {LightingError("Устаревший запрос устройства");return;}
                byte target=(byte)((string)name=="KD"?1:(string)name=="NUM"?2:0);
                if(target==0||selected.Contains(target)){LightingError("Некорректное устройство");return;}
                selected.Add(target);
                foreach(HidPresenceEntry entry in serviceDiscovery.Entries)if(entry.Target==target){
                    EventController c=serviceTransport.Controller;
                    if(!c.LightingSupported(entry.Path))continue;
                    LightingStatus actual=c.LightingActual(entry.Path);
                    if(actual==null||windowsLightingSettings.Find(target,entry.ContainerId)==null){LightingError("Режим устройства не подтверждён");return;}
                    gates.Add(new LightingGateTarget{Path=entry.Path,Connection=c.Connection(entry.Path),Before=actual.WindowsEnabled,Target=target});
                }
            }
            try{
                // Open and confirm firmware gates before Windows can emit its
                // first (possibly one-shot static) lighting frame.
                bool enabled=(bool)enabledValue;
                uint numConnection=0,numEpoch=0;
                if(pair){
                    numConnection=NumRgbUint(message,"numConnection",false);
                    numEpoch=NumRgbUint(message,"numEpoch",false);
                    uint kdConnection=NumRgbUint(message,"kdConnection",false);
                    if(!gmsPairEnabled || selected.Count!=1 || selected[0]!=1 || gates.Count!=1 ||
                        gates[0].Connection!=kdConnection || KdLampPolicy(gates[0].Path)==null ||
                        numConnection!=numRgbConnection || numConnection!=numWindowsConnection ||
                        numWindowsActual==null || !numWindowsActual.Supported || numWindowsActual.Epoch!=numEpoch)
                        throw new InvalidOperationException("Состав пары KD87A и NumPad изменился. Обновите состояние.");
                }
                var policy=enabled?windowsLightingSettings.Prepare(selected.ToArray(),true,Convert.ToUInt32(revisionValue)):
                    windowsLightingSettings.Begin(selected.ToArray(),false,Convert.ToUInt32(revisionValue));
                if(selected.Contains(1))CancelKdWindowsOwner();
                lightingOperation=new LightingOperation{Policy=policy,Enabled=(bool)enabledValue,Gates=gates,NumConnection=numConnection,NumEpoch=numEpoch};
                foreach(var gate in gates)if(!serviceTransport.Controller.LightingRequest(gate.Path,gate.Connection,(bool)enabledValue)){
                    FinishLightingOperation(false,"Устройство не приняло переключение");PublishService();return;
                }
                ObserveLightingOperation();
            }catch(Exception ex){if(lightingOperation!=null)FinishLightingOperation(false,ex.Message);else LightingError(ex.Message);}
            PublishService();
        }
        private void ObserveLightingOperation()
        {
            if(lightingOperation==null||serviceTransport==null)return;
            EventController c=serviceTransport.Controller;
            foreach(var gate in lightingOperation.Gates){
                if(c.Connection(gate.Path)!=gate.Connection||c.Error(gate.Path)!=null){FinishLightingOperation(false,"Подключение изменилось во время переключения");return;}
                if(c.LightingPending(gate.Path))return;
                LightingStatus state=c.LightingActual(gate.Path);
                if(state==null||state.WindowsEnabled!=lightingOperation.Enabled){FinishLightingOperation(false,"Устройство не подтвердило режим подсветки");return;}
            }
            try{
                if(lightingOperation.Enabled){
                    var gates=lightingOperation.Gates;
                    if(gates.Count==1 && gates[0].Target==1){
                        var kd=c.LightingActual(gates[0].Path);
                        lightingOperation.DeferNotify=kd.Owner==1;
                        lightingOperation.KdEpoch=kd.Epoch;
                    }
                    lightingOperation.Policy.Apply(!lightingOperation.DeferNotify);
                }
                FinishLightingOperation(true,null);
            }catch(Exception ex){FinishLightingOperation(false,ex.Message);}
        }
        private void FinishLightingOperation(bool success,string error)
        {
            if(lightingOperation==null)return;
            LightingOperation operation=lightingOperation;lightingOperation=null;
            string policyError;
            try{policyError=operation.Policy.Complete(success);}catch(Exception ex){policyError=ex.Message;}
            success=success&&policyError==null;
            if(success && kdPolicy!=null)
                foreach(var gate in operation.Gates)
                    if(gate.Connection==kdPolicy.Connection && String.Equals(gate.Path,kdPolicy.Path,StringComparison.OrdinalIgnoreCase)){
                        // This transition was already confirmed by this operation. Its
                        // registry notification must not issue another device request.
                        kdPolicy.Enabled=operation.Enabled;
                        kdPolicy.Wanted=null;kdPolicy.NumConnection=0;
                    }
            if(!success&&serviceTransport!=null)foreach(var gate in operation.Gates)
                if(serviceTransport.Controller.Connection(gate.Path)==gate.Connection)
                    serviceTransport.Controller.LightingRequest(gate.Path,gate.Connection,gate.Before);
            RefreshPendingKdLighting();
            ScheduleNumWindowsRead();
            if(success && operation.DeferNotify)ClaimKdWindowsOwner(operation);
            if(success && operation.NumConnection!=0){
                var kd=operation.Gates[0];
                QueueLinkedWindowsChoice(kd.Path,kd.Connection,operation.NumConnection,operation.NumEpoch,operation.Enabled,operation.Enabled);
            }
            if(error!=null||policyError!=null)LightingError(policyError??error);
        }

        private void CancelKdWindowsOwner()
        {
            var claim=kdWindowsOwner;kdWindowsOwner=null;
            if(claim!=null)claim.Cancel.Cancel();
        }

        private bool CurrentKdWindowsOwner(KdWindowsOwnerRequest claim)
        {
            if(kdWindowsOwner!=claim||closing||serviceSuspended||serviceTransport==null||
                windowsLightingSettings==null||windowsLightingSettings.GlobalEnabled!=true||claim.Lamp==null)return false;
            if(claim.NumConnection!=0 && (!gmsPairEnabled || numRgbConnection!=claim.NumConnection ||
                numWindowsActual!=null && numWindowsActual.Epoch!=claim.NumEpoch))return false;
            var gate=claim.Gate;
            var policy=KdLampPolicy(gate.Path);
            var controller=serviceTransport.Controller;
            var actual=controller.LightingActual(gate.Path);
            return policy!=null && policy.known && policy.enabled && policy.Device!=null &&
                policy.Device.ContainerId==claim.Lamp.ContainerId &&
                String.Equals(policy.Device.Path,claim.Lamp.Path,StringComparison.OrdinalIgnoreCase) &&
                controller.Connection(gate.Path)==gate.Connection && (controller.Error(gate.Path)!=null ||
                actual!=null && actual.WindowsEnabled && actual.Epoch==claim.Epoch);
        }

        private void ObserveKdWindowsOwner()
        {
            var claim=kdWindowsOwner;
            if(claim==null)return;
            if(!CurrentKdWindowsOwner(claim)){CancelKdWindowsOwner();return;}
            if(claim.Readback==null)return;
            string path=claim.Gate.Path;
            var controller=serviceTransport.Controller;
            if(controller.Error(path)!=null){claim.Readback.TrySetResult(false);return;}
            if(controller.LightingPending(path))return;
            var actual=controller.LightingActual(path);
            if(actual!=null && actual.Owner==2)claim.Readback.TrySetResult(true);
            else if(actual!=null && actual.Owner==1)claim.MedvedObserved=true;
        }

        private async void ClaimKdWindowsOwner(LightingOperation operation)
        {
            var gate=operation.Gates[0];
            var policy=KdLampPolicy(gate.Path);
            var claim=new KdWindowsOwnerRequest{Gate=gate,Lamp=policy==null?null:policy.Device,Epoch=operation.KdEpoch,
                NumConnection=operation.NumConnection,NumEpoch=operation.NumEpoch};
            CancelKdWindowsOwner();
            kdWindowsOwner=claim;
            string transferError=null;
            try{
                try{
                    if(!CurrentKdWindowsOwner(claim))return;
                    await Firmware.NumRomWorker.SetKdLampAutonomous(claim.Lamp,false,claim.Cancel.Token);
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){
                    // A device can accept SET before a failing GET. Read its
                    // actual owner even when the class driver returns an error.
                    transferError=ex.Message;
                }finally{
                    // Send the normal settings notification after opening LampArray.
                    // A static Windows effect may supply just one frame.
                    if(!closing && windowsLightingSettings!=null)windowsLightingSettings.NotifyWindowsAsync();
                }
                if(!CurrentKdWindowsOwner(claim))return;
                var controller=serviceTransport.Controller;
                claim.Readback=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(claim.Cancel.Token))
                using(deadline.Token.Register(delegate{claim.Readback.TrySetCanceled();})){
                    deadline.CancelAfter(5000);
                    // A lighting event can finish the handoff immediately; older
                    // devices only report the first Windows frame through op26.
                    for(int attempt=0;attempt<3;attempt++){
                        if(!CurrentKdWindowsOwner(claim))return;
                        if(attempt==0 || !controller.LightingPending(gate.Path))
                            controller.LightingRefresh(gate.Path,gate.Connection);
                        ObserveKdWindowsOwner();
                        if(attempt<2 && !claim.Readback.Task.IsCompleted)
                            await Task.WhenAny(claim.Readback.Task,Task.Delay(attempt==0?250:750,deadline.Token));
                        if(claim.Readback.Task.IsCompleted)break;
                    }
                    if(!await claim.Readback.Task && CurrentKdWindowsOwner(claim))
                        LightingError("KD87A не подтвердила управление подсветкой со стороны Windows."+
                            (transferError==null?"":" "+transferError));
                    deadline.Cancel();
                }
            }catch(OperationCanceledException){
                if(CurrentKdWindowsOwner(claim))LightingError((claim.MedvedObserved?
                    "KD87A по-прежнему сообщает источник подсветки MEDVED.":
                    "KD87A не ответила на проверку источника подсветки.")+(transferError==null?"":" "+transferError));
            }catch(Exception ex){
                if(CurrentKdWindowsOwner(claim))LightingError("Передача подсветки KD87A в Windows: "+ex.Message);
            }finally{
                if(kdWindowsOwner==claim)kdWindowsOwner=null;
                claim.Cancel.Dispose();
            }
        }
        private Func<bool,string> PrepareRgbWindowsPolicy(string path)
        {
            if(windowsLightingSettings==null||serviceDiscovery==null||lightingOperation!=null)throw new InvalidOperationException("Настройка Windows недоступна");
            windowsLightingSettings.Refresh();
            HidPresenceEntry service=null;
            foreach(var entry in serviceDiscovery.Entries)if(String.Equals(entry.Path,path,StringComparison.OrdinalIgnoreCase))service=entry;
            if(service==null)throw new InvalidOperationException("Подключение KD изменилось");
            if(!windowsLightingSettings.SupportsSystemLighting){
                var controller=serviceTransport.Controller;
                if(controller.LightingSupported(path) && !KdAllowsMedvedPair(path,controller.LightingActual(path)))
                    throw new InvalidOperationException("Управление подсветкой KD87A со стороны МЕДВЕДЬ не подтверждено.");
                return null;
            }
            HidLampEntry lamp=windowsLightingSettings.Find(service.Target,service.ContainerId);
            bool configured=false;
            WindowsLightingDeviceState policy=null;
            foreach(var state in windowsLightingSettings.States){
                configured|=state.known;
                if(lamp!=null&&state.Device==lamp)policy=state;
            }
            if(policy!=null&&policy.known){
                if(!policy.enabled)return null;
            }else{
                LightingStatus actual=serviceTransport.Controller.LightingActual(path);
                if(windowsLightingSettings.GlobalEnabled==false||actual!=null&&!actual.WindowsEnabled)return null;
            }
            if(windowsLightingSettings.Unconfigured&&!configured)return null;
            if(lamp==null&&!serviceTransport.Controller.LightingSupported(path))return null;
            var transaction=windowsLightingSettings.BeginRgb(service);
            return transaction.Complete;
        }
        private void RefreshLightingFromUi()
        {
            if(Program.TestMode||closing||FirmwareBusy||serviceTransport==null||serviceDiscovery==null)return;
            if(windowsLightingSettings!=null){windowsLightingSettings.Refresh();numWindowsReadPending|=windowsLightingSettings.AcknowledgePolicyRefresh();}
            foreach(HidPresenceEntry entry in serviceDiscovery.Entries){
                if(entry.Target!=1)continue;
                if(entry.Target==1&&!serviceTransport.Controller.Ready(entry.Path)&&
                    !Firmware.KdFirmwareRecovery.Pending(Program.DataRoot)){
                    serviceTransport.Reconnect(entry.Path,entry.Target);continue;
                }
                serviceTransport.Controller.LightingRefresh(entry.Path,serviceTransport.Controller.Connection(entry.Path));
            }
            PublishService();
        }
        private void WindowsLightingPolicyChanged()
        {
            kdPolicyReadPending=true;
            ObserveKdPolicyIdentity();
            numWindowsReadPending=true;
            ScheduleNumWindowsRead();
        }

        private KdPolicyObservation ObserveKdPolicyIdentity()
        {
            var entry=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
            uint connection=entry==null||serviceTransport==null?0:serviceTransport.Controller.Connection(entry.Path);
            if(entry==null || entry.ContainerId==Guid.Empty || connection==0){
                kdPolicy=null;return null;
            }
            if(kdPolicy!=null && (kdPolicy.Connection!=connection || kdPolicy.Container!=entry.ContainerId ||
                !String.Equals(kdPolicy.Path,entry.Path,StringComparison.OrdinalIgnoreCase)))kdPolicy=null;
            var policy=KdLampPolicy(entry.Path);
            if(policy==null || !policy.known)return null;
            if(kdPolicy==null){
                // First observation of this endpoint is a baseline, including after
                // USB replacement. Only a later individual setting change is a command.
                kdPolicy=new KdPolicyObservation{Path=entry.Path,Container=entry.ContainerId,Connection=connection,Enabled=policy.enabled};
            }else if(kdPolicy.Enabled!=policy.enabled){
                kdPolicy.Enabled=policy.enabled;
                kdPolicy.Wanted=policy.enabled;
                kdPolicy.NumConnection=gmsPairEnabled?numRgbConnection:0;
            }
            return kdPolicy;
        }

        private void RefreshPendingKdLighting()
        {
            if(!kdPolicyReadPending && !KdPolicyGatePending && (kdPolicy==null || kdPolicy.NumConnection==0))return;
            if(closing||serviceSuspended||Program.TestMode||serviceTransport==null||serviceDiscovery==null)return;
            var choice=ObserveKdPolicyIdentity();
            if(FirmwareBusy||driverBusy||lightingOperation!=null||serviceRgb!=null&&serviceRgb.Busy)return;
            var c=serviceTransport.Controller;
            if(kdPolicyReadPending){
                kdPolicyReadPending=false;
                var unique=serviceDiscovery.SingleTarget(1);
                foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){
                    if(!c.Ready(entry.Path)){
                        if(unique!=null && c.Error(entry.Path)==null)kdPolicyReadPending=true;
                        continue;
                    }
                    if(c.LightingSupported(entry.Path))c.LightingRefresh(entry.Path,c.Connection(entry.Path));
                }
            }
            if(choice!=null)DrainKdPolicyGate(c,choice);
        }

        private void DrainKdPolicyGate(EventController c,KdPolicyObservation choice)
        {
            if(choice.Sent.HasValue && c.Error(choice.Path)!=null){
                choice.Sent=null;choice.NumConnection=0;
                LightingError("KD87A не подтвердила изменение режима подсветки Windows.");
                return;
            }
            if(c.LightingPending(choice.Path) || !c.Ready(choice.Path) || !c.LightingSupported(choice.Path))return;
            var actual=c.LightingActual(choice.Path);
            if(actual==null)return;
            if(choice.Sent.HasValue){
                bool sent=choice.Sent.Value;
                choice.Sent=null;
                if(actual.WindowsEnabled!=sent && !choice.Wanted.HasValue){
                    choice.NumConnection=0;
                    LightingError("KD87A не подтвердила изменение режима подсветки Windows.");
                    return;
                }
            }
            if(choice.Wanted.HasValue){
                bool desired=choice.Wanted.Value;
                if(windowsLightingSettings.GlobalEnabled==null || desired && windowsLightingSettings.GlobalEnabled!=true)return;
                choice.Wanted=null;
                if(actual.WindowsEnabled!=desired){
                    choice.Sent=desired;
                    if(!c.LightingRequest(choice.Path,choice.Connection,desired)){
                        choice.Sent=null;choice.NumConnection=0;
                        LightingError("KD87A не приняла изменение режима подсветки Windows.");
                    }
                    return;
                }
            }
            if(choice.NumConnection==0)return;
            if(!gmsPairEnabled || choice.NumConnection!=numRgbConnection){choice.NumConnection=0;return;}
            if(!windowsLightingSettings.GlobalEnabled.HasValue || choice.Enabled && windowsLightingSettings.GlobalEnabled!=true ||
                numWindowsConnection!=choice.NumConnection || numWindowsActual==null || !numWindowsActual.Supported ||
                numWindowsActual.Epoch==0 || numWindowsActual.Pending)return;
            uint num=choice.NumConnection;
            choice.NumConnection=0;
            QueueLinkedWindowsChoice(choice.Path,choice.Connection,num,numWindowsActual.Epoch,choice.Enabled);
        }
    }
}
