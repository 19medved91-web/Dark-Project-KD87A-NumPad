using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private static readonly string[] exitLightKeys={"kd-medved","num-medved","kd-windows","num-windows"};
        private readonly Dictionary<string,HashSet<string>> exitLightPending=new Dictionary<string,HashSet<string>>();
        private sealed class ExitLightAttempt
        {
            internal string Stamp;
            internal int Count;
        }
        private readonly Dictionary<string,ExitLightAttempt> exitLightTried=new Dictionary<string,ExitLightAttempt>();
        private bool exitLightScanned;
        private Task exitLightRestoreWork;

        private static string ExitLightPath(string key)
        {
            return Path.Combine(Program.DataRoot,"exit-light-"+key+".json");
        }

        private static T ExitLightRead<T>(string key) where T:class
        {
            string path=ExitLightPath(key);
            if(!File.Exists(path))return null;
            return Program.Json.Deserialize<T>(LocalStorage.ReadSettingsText(path,256*1024));
        }

        private static void ExitLightWrite<T>(string key,T value)
        {
            LocalStorage.WriteSettingsText(ExitLightPath(key),Program.Json.Serialize(value),true);
        }

        private static void ExitLightDelete(string key){File.Delete(ExitLightPath(key));}

        private void LoadExitLightIdentities(string key)
        {
            exitLightPending.Remove(key);
            try{
                var records=ExitLightRead<Dictionary<string,object>>(key);
                if(records!=null && records.Count>0)exitLightPending[key]=new HashSet<string>(records.Keys,StringComparer.OrdinalIgnoreCase);
            }catch(Exception error){LogWindowError("Чтение сохранённого состояния подсветки "+key,error);}
        }

        private static string WindowsExitIdentity(HidPresenceEntry target,WindowsLightingDeviceState policy)
        {
            return target.ContainerId.ToString("D")+"|"+target.Path.ToUpperInvariant()+"|"+policy.Device.Path.ToUpperInvariant();
        }

        private HidPresenceEntry WindowsExitLightTarget(bool kd,bool restore,out WindowsLightingDeviceState policy)
        {
            policy=null;
            if(windowsLightingSettings==null || windowsLightingSettings.GlobalEnabled!=true || lightingOperation!=null)return null;
            HidPresenceEntry target;
            if(kd){
                target=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
                if(target==null || serviceTransport==null)return null;
                var controller=serviceTransport.Controller;
                var actual=controller.LightingActual(target.Path);
                if(!controller.Ready(target.Path) || controller.LightingPending(target.Path) || actual==null ||
                    !actual.WindowsEnabled || actual.Owner!=2 && !(restore && actual.Owner==1))return null;
                policy=KdLampPolicy(target.Path);
            }else{
                var actual=numWindowsActual;
                if(!NumExitLightReady() || actual.Pending || !actual.Active && !(restore && actual.Preferred && actual.Allowed))return null;
                target=new HidPresenceEntry(actual.ControlPath,2,actual.Container);
                policy=NumWindowsPolicy(actual);
            }
            return policy!=null && policy.known && policy.enabled && policy.brightnessKnown && policy.brightness.HasValue ? target:null;
        }

        private bool ApplyWindowsExitLight(bool kd,bool restore)
        {
            WindowsLightingDeviceState policy;
            windowsLightingSettings.Refresh();
            var target=WindowsExitLightTarget(kd,restore,out policy);
            if(target==null)return false;
            string file=kd?"kd-windows":"num-windows";
            string identity=WindowsExitIdentity(target,policy);
            var marks=ExitLightRead<Dictionary<string,int>>(file)??new Dictionary<string,int>();
            int level=policy.brightness.Value;
            uint revision=windowsLightingSettings.Revision;
            if(restore){
                int previous;
                if(!marks.TryGetValue(identity,out previous))return true;
                if(level==0 && previous>0 && previous<=100)
                    windowsLightingSettings.SetDeviceBrightness(target,previous,revision);
                marks.Remove(identity);
                if(marks.Count==0)ExitLightDelete(file);else ExitLightWrite(file,marks);
            }else if(level>0){
                marks[identity]=level;
                ExitLightWrite(file,marks);
                windowsLightingSettings.SetDeviceBrightness(target,0,revision);
            }
            return true;
        }

        private bool ExitLightReady(string key,bool restore)
        {
            if(key=="kd-medved")return KdExitLightReady();
            if(key=="num-medved")return NumMedvedExitLightReady();
            WindowsLightingDeviceState policy;
            return WindowsExitLightTarget(key=="kd-windows",restore,out policy)!=null;
        }

        private async Task<bool> ChangeExitLight(string key,bool restore)
        {
            if(key=="kd-medved")return await ApplyKdExitLight(restore);
            else if(key=="num-medved")await ApplyNumExitLight(restore);
            else return ApplyWindowsExitLight(key=="kd-windows",restore);
            return true;
        }

        private string ConnectedExitIdentity(string key)
        {
            if(key=="kd-medved"){
                var kd=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
                return kd==null?null:kd.ContainerId.ToString("D");
            }
            if(key=="num-medved"){
                var n=numWindowsActual;
                if(n==null || n.ControlEndpoint==null || String.IsNullOrEmpty(n.ControlPath))return null;
                return n.ControlEndpoint.Model+"|"+n.Container.ToString("D")+"|"+n.ControlPath.ToUpperInvariant();
            }
            WindowsLightingDeviceState policy;
            var target=WindowsExitLightTarget(key=="kd-windows",true,out policy);
            return target==null?null:WindowsExitIdentity(target,policy);
        }

        // Called by existing device events. Once the startup records are gone this is
        // just an in-memory check, including while the application is in the tray.
        private bool RestoreExitLightsBeforePair()
        {
            if(exitAccepted || closing || serviceSuspended || gmsPairStopping || FirmwareBusy || driverBusy ||
                Program.TestMode || Program.OfflineUi || Program.DataRoot==null)return false;
            if(exitLightRestoreWork!=null && !exitLightRestoreWork.IsCompleted)return true;
            if(!exitLightScanned){
                foreach(string key in exitLightKeys)LoadExitLightIdentities(key);
                exitLightScanned=true;
            }
            if(exitLightPending.Count==0)return false;
            bool waiting=false;
            foreach(string key in exitLightKeys){
                HashSet<string> records;
                if(!exitLightPending.TryGetValue(key,out records))continue;
                string identity=ConnectedExitIdentity(key);
                if(identity==null || !records.Contains(identity))continue;
                string stamp;
                if(key.StartsWith("kd",StringComparison.Ordinal)){
                    if(serviceTransport==null)continue;
                    var device=serviceDiscovery.SingleTarget(1);
                    var controller=serviceTransport.Controller;
                    var profile=key=="kd-medved"?controller.RgbProfiles(device.Path):null;
                    stamp=identity+"|"+controller.Connection(device.Path)+"|"+(profile==null?0:profile.Revision);
                }else stamp=identity+"|"+numRgbConnection;
                ExitLightAttempt attempt;
                bool native=key=="kd-medved" || key=="num-medved" && numWindowsActual.Allowed==numWindowsActual.Preferred;
                if(!exitLightTried.TryGetValue(key,out attempt) || attempt.Stamp!=stamp){
                    attempt=new ExitLightAttempt{Stamp=stamp};
                    exitLightTried[key]=attempt;
                }
                if(attempt.Count>=2){
                    // This owner still has a pending OFF record. Do not copy its OFF
                    // bit to the other device while waiting for fresh controller state.
                    waiting|=native;
                    continue;
                }
                if(!ExitLightReady(key,true)){
                    // This device has an OFF record. Its normal status/scene read must
                    // finish before JOIN can copy that OFF bit into the temporary scene.
                    waiting|=native;
                    continue;
                }
                exitLightRestoreWork=RestoreExitLight(key,identity,attempt);
                return true;
            }
            return waiting;
        }

        private bool FnPowerRestorePending
        {
            get{
                if(!exitLightScanned || exitLightRestoreWork!=null || exitAccepted)return true;
                foreach(var pending in exitLightPending){
                    if(pending.Key!="kd-medved" && pending.Key!="num-medved")continue;
                    var identity=ConnectedExitIdentity(pending.Key);
                    if(identity!=null && pending.Value.Contains(identity))return true;
                }
                return false;
            }
        }

        private async Task RestoreExitLight(string key,string identity,ExitLightAttempt attempt)
        {
            await Task.Yield();
            try{
                if(exitAccepted || closing || serviceSuspended || !String.Equals(identity,ConnectedExitIdentity(key),StringComparison.OrdinalIgnoreCase) ||
                    !ExitLightReady(key,true))return;
                // Discovery can take the channel between scheduling and Task.Yield.
                // Only an actual attempt consumes the bounded retry.
                attempt.Count++;
                try{await ChangeExitLight(key,true);}
                catch(Exception error){LogWindowError("Восстановление подсветки "+key,error);}
                LoadExitLightIdentities(key);
                HashSet<string> records;
                if(attempt.Count<2 && exitLightPending.TryGetValue(key,out records) && records.Contains(identity))
                    await Task.Delay(200);
            }
            catch(Exception error){LogWindowError("Восстановление подсветки "+key,error);}
            finally{
                exitLightRestoreWork=null;
                if(!exitAccepted && !closing){ObserveGmsPair();ResumeNumBrightnessSync();}
            }
        }

        private async Task TurnOffExitLight(bool kd)
        {
            string device=kd?"KD87A":"NumPad";
            string native=kd?"kd-medved":"num-medved",windows=kd?"kd-windows":"num-windows";
            try{
                var keyboard=kd && serviceDiscovery!=null?serviceDiscovery.SingleTarget(1):null;
                if(kd ? keyboard==null || keyboard.ContainerId==Guid.Empty || serviceTransport==null :
                    firmwareNumStatus==null || firmwareNumStatus.Phase!="user")return;
                bool reopened=false;
                uint initial=kd?serviceTransport.Controller.Connection(keyboard.Path):0;
                var wait=System.Diagnostics.Stopwatch.StartNew();
                int timeout=kd && initial==0?8000:1000;
                while(!closing && !serviceSuspended && !serviceStopped){
                    if(kd){
                        var current=serviceDiscovery.SingleTarget(1);
                        if(current==null || current.ContainerId!=keyboard.ContainerId ||
                            !String.Equals(current.Path,keyboard.Path,StringComparison.OrdinalIgnoreCase))return;
                        var c=serviceTransport.Controller;
                        uint connection=c.Connection(keyboard.Path);
                        if(reopened && connection!=0 && connection!=initial && c.Error(keyboard.Path)!=null)break;
                        // A failed GET invalidates the controller's owner and profile snapshots.
                        // Reopen once and let the normal handshake read both from this same KD.
                        if(!reopened && connection!=0 && c.Error(keyboard.Path)!=null && !driverBusy &&
                            lightingOperation==null && kdWindowsOwner==null && (serviceRgb==null || !serviceRgb.Busy) &&
                            !c.FirmwareMaintenance && !c.SoftwareUpdateWritesPending && CanRecoverKdConnection(keyboard.Path,connection)){
                            reopened=true;
                            if(!serviceTransport.Reconnect(keyboard.Path,1))break;
                            timeout=(int)wait.ElapsedMilliseconds+8000;
                            continue;
                        }
                        if(connection!=initial)timeout=Math.Max(timeout,8000);
                    }
                    if(ExitLightReady(windows,false) && await ChangeExitLight(windows,false))return;
                    if(ExitLightReady(native,false)){
                        if(!await ChangeExitLight(native,false))
                            throw new IOException("Устройство не подтвердило выключение выбранного профиля.");
                        return;
                    }
                    if(wait.ElapsedMilliseconds>=timeout)break;
                    await Task.Delay(50);
                }
                string error=kd?serviceTransport.Controller.Error(keyboard.Path):null;
                LogWindowError("Выключение подсветки "+device,new IOException(error??"Устройство не подтвердило готовность или источник подсветки."));
            }catch(Exception error){LogWindowError("Выключение подсветки "+device,error);}
        }
    }
}
