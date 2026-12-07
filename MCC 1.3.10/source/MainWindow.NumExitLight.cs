using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private sealed class NumExitProfile
        {
            public int Profile { get; set; }
            public uint Revision { get; set; }
            public uint Crc { get; set; }
            public uint Epoch { get; set; }
            public bool Durable { get; set; }
            public int Brightness { get; set; }
            public int Speed { get; set; }

            internal bool Matches(NumRgbState state)
            {
                int p=state.Selected;
                return (Durable || Epoch==state.Epoch) && p==Profile && (state.ValidMask&(1<<p))!=0 && Revision==state.Revisions[p] &&
                    Crc==state.Crcs[p] && Brightness==state.Brightness[p] && Speed==state.Speed[p];
            }
        }

        private bool NumExitLightReady()
        {
            var identity=numWindowsActual;
            return !Program.TestMode && !Program.OfflineUi && !serviceSuspended && !NumBackgroundBlocked &&
                !numWindowsOperation && !numRgbOperation && !firmwareNumCaptureBusy && firmwareNumStatus!=null &&
                firmwareNumStatus.Phase=="user" && numWindowsConnection==numRgbConnection && identity!=null &&
                identity.Supported && identity.Epoch!=0 && identity.Container!=Guid.Empty &&
                !String.IsNullOrEmpty(identity.ControlPath) && identity.ControlEndpoint!=null &&
                identity.ControlEndpoint.UserControl && !identity.ControlEndpoint.Rom &&
                identity.ControlEndpoint.Model==NumRomWorker.SelectedModel;
        }

        private bool NumMedvedExitLightReady()
        {
            if(!NumExitLightReady())return false;
            var identity=numWindowsActual;
            return !identity.Pending && !identity.Active && identity.Allowed==identity.Preferred &&
                (!identity.Allowed || windowsLightingSettings!=null && windowsLightingSettings.GlobalEnabled==false);
        }

        private async Task ApplyNumExitLight(bool restore)
        {
            if(!NumMedvedExitLightReady())return;
            const string file="num-medved";
            var identity=numWindowsActual;
            bool systemPaused=windowsLightingSettings!=null && windowsLightingSettings.GlobalEnabled==false;
            string key=identity.ControlEndpoint.Model+"|"+identity.Container.ToString("D")+"|"+
                identity.ControlPath.ToUpperInvariant();
            var markers=ExitLightRead<Dictionary<string,NumExitProfile>>(file) ??
                new Dictionary<string,NumExitProfile>();
            NumExitProfile saved;
            markers.TryGetValue(key,out saved);
            if(restore && saved==null)return;
            uint connection=numRgbConnection;
            bool inspected=false;
            NumRgbState written=null;
            using(var limit=new CancellationTokenSource(3500))
            using(var timer=new CancellationTokenSource())
            using(var worker=new NumRomWorker()){
                var change=worker.ChangeExitPower(identity,restore,systemPaused,delegate(NumRgbState state){
                    inspected=true;
                    int p=state.Selected;
                    if(restore)return saved.Matches(state);
                    if((state.ValidMask&(1<<p))==0 || !state.Enabled[p])return false;
                    markers[key]=new NumExitProfile{Profile=p,Epoch=state.Epoch,Revision=state.Revisions[p],Crc=state.Crcs[p],
                        Brightness=state.Brightness[p],Speed=state.Speed[p]};
                    ExitLightWrite(file,markers);
                    return true;
                },limit.Token);
                try{
                    if(await Task.WhenAny(change,Task.Delay(4200,timer.Token))!=change){
                        ObserveNumExitFailure(change);
                        throw new TimeoutException("NumPad не завершил операцию с питанием подсветки.");
                    }
                    written=await change;
                }finally{timer.Cancel();}
            }
            if(!restore && written!=null && !written.Busy){
                markers[key].Durable=true;
                ExitLightWrite(file,markers);
            }
            if(!restore || !inspected)return;
            if(written!=null && !closing && connection==numRgbConnection){
                numRgbReadPending=true;
                ScheduleNumRgbRead();
            }
            if(written!=null && written.Busy)return;
            markers.Remove(key);
            if(markers.Count==0)ExitLightDelete(file);else ExitLightWrite(file,markers);
        }

        private static void ObserveNumExitFailure(Task change)
        {
            change.ContinueWith(task=>LogWindowError("Питание подсветки NumPad",task.Exception),
                CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
        }
    }
}
