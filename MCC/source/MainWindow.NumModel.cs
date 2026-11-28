using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MedvedControl.Firmware;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private static bool NumControlPath(string path)
        {
            if(path==null||path.IndexOf("vid_0c45",StringComparison.OrdinalIgnoreCase)<0)return false;
            if(path.IndexOf("pid_7040",StringComparison.OrdinalIgnoreCase)>=0)return true;
            if(NumRomWorker.SelectedModel==NumPadModel.GMS)
                return path.IndexOf("pid_8006&mi_02",StringComparison.OrdinalIgnoreCase)>=0;
            return path.IndexOf("pid_8007&mi_02",StringComparison.OrdinalIgnoreCase)>=0||
                path.IndexOf("pid_8007&mi_00",StringComparison.OrdinalIgnoreCase)>=0;
        }
        private void InitializeNumModel(Dictionary<string,object> data)
        {
            object raw;var general=data!=null&&data.TryGetValue("general",out raw)?raw as Dictionary<string,object>:null;
            NumRomWorker.SelectedModel=general!=null&&general.TryGetValue("numModel",out raw)&&String.Equals(raw as string,"GMS",StringComparison.Ordinal)?NumPadModel.GMS:NumPadModel.GAM;
            if(numMacroWorker!=null)numMacroWorker.Dispose();numMacroWorker=new NumRomWorker();
            GmsNativeSession.Released=delegate{if(closing||IsDisposed)return;try{BeginInvoke((Action)(()=>{
                ObserveNumMacroRelay();ConsiderSoftwareUpdateInstall();
                if(firmwareNumCaptureDirty)StartNumFirmwareCapture();
            }));}catch(InvalidOperationException){}};
        }
        private void NormalizeNumModelConfig(object data)
        {
            var root=data as Dictionary<string,object>;object raw;
            var general=root!=null&&root.TryGetValue("general",out raw)?raw as Dictionary<string,object>:null;
            if(general!=null)general["numModel"]=NumRomWorker.SelectedModel.ToString();
        }
        private async Task<bool> ApplyNumModel(NumPadModel next,ulong? detectedRevision=null)
        {
            if(next==NumRomWorker.SelectedModel)return true;
            if(detectedRevision.HasValue&&(closing||serviceSuspended||FirmwareBusy||driverBusy||lightingOperation!=null||
                numBackgroundOperation!=null||firmwareNumPreservation!=null||GmsNativeSession.TransportOwned||
                detectedRevision.Value!=firmwareUsbRevision))return false;
            bool selecting=firmwareNumSelecting;firmwareNumSelecting=true;
            try{
                await PauseNumMacroRelay(false);
                if(detectedRevision.HasValue&&(closing||serviceSuspended||driverBusy||lightingOperation!=null||
                    numBackgroundOperation!=null||firmwareNumPreservation!=null||GmsNativeSession.TransportOwned||
                    detectedRevision.Value!=firmwareUsbRevision))return false;
                ClearNumFirmwarePreservation();
                if(GmsNativeSession.TransportOwned)throw new IOException("Штатный сеанс GMS ещё завершается; модель не изменена.");
                NumRomWorker.SelectedModel=next;
                if(numMacroWorker!=null)numMacroWorker.Dispose();numMacroWorker=new NumRomWorker();
                if(firmwareNum!=null&&firmwareNum.Model!=next)firmwareNum=null;
                firmwareNumStatus=null;firmwareNumProgress=0;
                firmwareNumMessage=(detectedRevision.HasValue?"Определена модель ":"Выбрана модель ")+next+
                    (firmwareNum==null?". Выберите её образ .nmd.":".");
                unchecked{numRgbConnection++;if(numRgbConnection==0)numRgbConnection=1;}
                numRgbActual=null;numRgbUnsupported=false;numRgbReadPending=true;numInputActual=null;numInputReadPending=true;
                numWindowsActual=null;numWindowsConnection=0;numWindowsReadPending=true;numMacroAttempt=null;
                PublishNumRgbBackground(0,"connection",false,"Выбрана другая модель NumPad.",numRgbConnection,null);
                PublishNumInputBackground(0,"connection",false,false,"Выбрана другая модель NumPad.",numRgbConnection,null);
                PublishNumWindowsBackground(0,"connection",false,"Выбрана другая модель NumPad.",numRgbConnection);
                if(config!=null){NormalizeNumModelConfig(config);await SaveConfig(config);}
                PublishService();PublishSoftwareUpdates(false);
                return true;
            }finally{firmwareNumSelecting=selecting;numMacroPaused=false;}
        }
        private async Task SelectNumModelFromUi(Dictionary<string,object> message)
        {
            object raw;string model=message.TryGetValue("model",out raw)?raw as string:null;
            if(closing||Program.TestMode||FirmwareBusy||driverBusy||lightingOperation!=null||model!="GAM"&&model!="GMS")return;
            if(firmwareNumStatus!=null&&firmwareNumStatus.Model.HasValue){await PublishFirmware();return;}
            NumPadModel next=model=="GMS"?NumPadModel.GMS:NumPadModel.GAM;if(next==NumRomWorker.SelectedModel)return;
            firmwareNumSelecting=true;
            try{
                await PublishFirmware();
                if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();await firmwareNumCaptureTask;
                await ApplyNumModel(next);
            }catch(Exception ex){firmwareNumMessage=ex.Message;}
            finally{firmwareNumSelecting=false;numMacroPaused=false;}
            firmwareNumCaptureDirty=true;StartNumFirmwareCapture();await PublishFirmware();PublishService();
            PublishSoftwareUpdates(false);
        }
    }
}
