using System;
using MedvedControl.Firmware;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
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
