using System;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private readonly UsbFlashArrivals usbFlashArrivals=new UsbFlashArrivals();
        private bool UsbFlashMessage(int reason,IntPtr data)
        {
            uint mask;if((reason!=0x8000&&reason!=0x8004)||!WindowsUsbFlash.VolumeMask(data,out mask))return false;
            for(int i=0;i<26;i++)if((mask&(1u<<i))!=0)
            {
                if(reason==0x8004){
                    if(usbFlashArrivals.Remove(i)&&!closing&&!serviceSuspended&&serviceTransport!=null)
                        foreach(var endpoint in serviceTransport.Controller.FlashRecipients(true))
                            serviceTransport.Controller.FlashArrived(endpoint.Key,endpoint.Value,true);
                }
                else if(!closing&&!serviceSuspended)CaptureUsbFlash(i);
            }
            return true;
        }
        private void SeedUsbFlashVolumes()
        {
            uint mask=WindowsUsbFlash.GetLogicalDrives();
            for(int letter=0;letter<26;letter++)
                if((mask&(1u<<letter))!=0)CaptureUsbFlash(letter,false);
        }
        private async void CaptureUsbFlash(int letter,bool notify=true)
        {
            ulong ticket=usbFlashArrivals.Begin(letter);if(ticket==0)return;
            var recipients=notify?serviceTransport.Controller.FlashRecipients():null;
            uint? disk=null;
            try {disk=await Task.Run(delegate{return WindowsUsbFlash.Inspect(letter);});}
            catch(Exception) {return;} // No periodic retry, disk content access or guessed identity.
            if(closing||serviceSuspended||IsDisposed||!usbFlashArrivals.Complete(letter,ticket,disk))return;
            if(recipients!=null)
                foreach(var endpoint in recipients)serviceTransport.Controller.FlashArrived(endpoint.Key,endpoint.Value);
        }
    }
}
