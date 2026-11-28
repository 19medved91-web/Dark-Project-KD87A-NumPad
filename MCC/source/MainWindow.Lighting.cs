using System;
using System.Collections;
using System.Collections.Generic;
using MedvedControl.EventProtocol;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private WindowsLightingSettings windowsLightingSettings;
        private LightingOperation lightingOperation;
        private sealed class LightingGateTarget
        {
            internal string Path;
            internal uint Connection;
            internal bool Before;
        }
        private sealed class LightingOperation
        {
            internal WindowsLightingSettings.WindowsLightingTransaction Policy;
            internal bool Enabled;
            internal List<LightingGateTarget> Gates;
        }
        private object WindowsLightingRow()
        {
            return windowsLightingSettings==null?null:new {
                revision=windowsLightingSettings.Revision,devices=windowsLightingSettings.States,
                globalEnabled=windowsLightingSettings.GlobalEnabled,error=windowsLightingSettings.Error,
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
        private void SetLightingFromUi(Dictionary<string,object> message)
        {
            if(Program.TestMode||closing||FirmwareBusy||serviceTransport==null||serviceDiscovery==null||windowsLightingSettings==null||lightingOperation!=null){LightingError("Связь с устройством занята или недоступна");return;}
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
                    gates.Add(new LightingGateTarget{Path=entry.Path,Connection=c.Connection(entry.Path),Before=actual.WindowsEnabled});
                }
            }
            try{
                // Open and confirm firmware gates before Windows can emit its
                // first (possibly one-shot static) lighting frame.
                bool enabled=(bool)enabledValue;
                var policy=enabled?windowsLightingSettings.Prepare(selected.ToArray(),true,Convert.ToUInt32(revisionValue)):
                    windowsLightingSettings.Begin(selected.ToArray(),false,Convert.ToUInt32(revisionValue));
                lightingOperation=new LightingOperation{Policy=policy,Enabled=(bool)enabledValue,Gates=gates};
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
                if(lightingOperation.Enabled)lightingOperation.Policy.Apply();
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
            if(!success&&serviceTransport!=null)foreach(var gate in operation.Gates)
                if(serviceTransport.Controller.Connection(gate.Path)==gate.Connection)
                    serviceTransport.Controller.LightingRequest(gate.Path,gate.Connection,gate.Before);
            if(error!=null||policyError!=null)LightingError(policyError??error);
        }
        private Func<bool,string> PrepareRgbWindowsPolicy(string path)
        {
            if(windowsLightingSettings==null||serviceDiscovery==null||lightingOperation!=null)throw new InvalidOperationException("Настройка Windows недоступна");
            windowsLightingSettings.Refresh();
            HidPresenceEntry service=null;
            foreach(var entry in serviceDiscovery.Entries)if(String.Equals(entry.Path,path,StringComparison.OrdinalIgnoreCase))service=entry;
            if(service==null)throw new InvalidOperationException("Подключение KD изменилось");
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
            if(windowsLightingSettings!=null){windowsLightingSettings.Refresh();windowsLightingSettings.AcknowledgePolicyRefresh();}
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
        private void RefreshKnownLighting()
        {
            if(Program.TestMode||closing||FirmwareBusy||serviceTransport==null||serviceDiscovery==null)return;
            if(windowsLightingSettings!=null)windowsLightingSettings.AcknowledgePolicyRefresh();
            EventController c=serviceTransport.Controller;
            foreach(HidPresenceEntry entry in serviceDiscovery.Entries)
                if(entry.Target==1&&c.Ready(entry.Path)&&c.LightingSupported(entry.Path))
                    c.LightingRefresh(entry.Path,c.Connection(entry.Path));
            PublishService();
        }
    }
}
