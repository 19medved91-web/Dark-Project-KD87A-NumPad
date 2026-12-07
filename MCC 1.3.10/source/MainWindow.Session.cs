using System;
using System.Collections.Generic;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        // A software reconnect keeps the physical discovery entry. Only removal
        // (including suspend/reset) allows this path another startup recovery.
        private readonly HashSet<string> initialKdReconnects=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool initialKdReconnectPosted;

        private bool CanResumeInitialKdRead(HidPresenceEntry kd,uint connection)
        {
            if(kd==null||serviceTransport==null||!serviceTransport.Controller.InitialKdReadLost(kd.Path)||
                initialKdReconnects.Contains(kd.Path)||serviceStopped||serviceSuspended||exitAccepted||sessionEnding||
                serviceRgb==null||KdRgbRecoveryBusy()||kdWindowsOwner!=null||gmsPair!=null||
                numRgbOperation||numWindowsOperation||restoringKdProfile!=null||restoringNumProfile!=null||
                serviceTransport.Controller.FirmwareMaintenance||serviceTransport.Controller.SoftwareUpdateWritesPending||
                !serviceTransport.Controller.CanReserveLegacyBoot(kd.Path))return false;
            return CanRecoverKdConnection(kd.Path,connection);
        }
        private async void ResumeInitialKdRead()
        {
            if(initialKdReconnectPosted||serviceDiscovery==null||serviceTransport==null)return;
            var target=serviceDiscovery.SingleTarget(1);
            if(target==null)return;
            var transport=serviceTransport;
            uint connection=transport.Controller.Connection(target.Path);
            if(!CanResumeInitialKdRead(target,connection))return;
            initialKdReconnectPosted=true;
            try{
                // A just-attached KD can still be releasing an exclusive Windows handle.
                if(transport.Controller.InitialKdOpenFailed(target.Path)){
                    await System.Threading.Tasks.Task.Delay(350);
                    if(serviceStopped||closing||IsDisposed){initialKdReconnectPosted=false;return;}
                }
                BeginInvoke(new Action(delegate{
                    initialKdReconnectPosted=false;
                    var current=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
                    if(current==null||transport!=serviceTransport||!String.Equals(target.Path,current.Path,StringComparison.OrdinalIgnoreCase)||
                        target.ContainerId!=current.ContainerId||transport.Controller.Connection(current.Path)!=connection){
                        ResumeInitialKdRead();return;
                    }
                    if(!CanResumeInitialKdRead(current,connection))return;
                    initialKdReconnects.Add(current.Path);
                    // Reconnect removes the old Link and starts a fresh HELLO with no settings plan.
                    transport.Reconnect(current.Path,1);
                }));
            }catch(InvalidOperationException){initialKdReconnectPosted=false;}
        }

        private bool CanRecoverKdConnection(string path,uint connection)
        {
            return !closing&&!IsDisposed&&IsHandleCreated&&!FirmwareBusy&&serviceTransport!=null&&connection!=0&&
                serviceTransport.Controller.Connection(path)==connection&&!KdFirmwareRecovery.Pending(Program.DataRoot)&&
                serviceTransport.Controller.BootMode(path)==0;
        }
        private void RecoverKdConnection(string path,uint connection)
        {
            if(!CanRecoverKdConnection(path,connection))return;
            // Run after the receipt/error callback has unwound. Replacing a
            // Link inside its own Reply could send queued work on the old one.
            try{
                BeginInvoke(new Action(delegate{
                    if(!CanRecoverKdConnection(path,connection))return;
                    serviceTransport.Reconnect(path,1);
                }));
            }catch(InvalidOperationException ex){
                if(!closing&&!IsDisposed){serviceErrors[path]=ex.Message;PublishService();}
            }
        }
    }
}
