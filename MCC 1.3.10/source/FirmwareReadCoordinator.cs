using System;
using System.IO;
using MedvedControl.Firmware;
namespace MedvedControl.EventProtocol
{
    internal sealed class KdFirmwareInspection {internal uint Board,Layout;internal string Error;}
    internal sealed partial class EventController
    {
        private sealed class FirmwareReadWork {
            internal Action<KdFirmwareInspection> Completed;
            internal readonly KdFirmwareInspection Result=new KdFirmwareInspection();
        }
        private sealed partial class Link {internal FirmwareReadWork FirmwareRead;}
        // Metadata only for preserving-update compatibility. Never read/compare code.
        internal bool InspectFirmware(string id,uint connection,Action<KdFirmwareInspection> completed)
        {
            Link l;if(completed==null||!CanEnterBoot(id)||!links.TryGetValue(id,out l)||l.Connection!=connection||
                (l.Capabilities.Features&65536u)==0)return false;
            l.FirmwareRead=new FirmwareReadWork{Completed=completed};Send(id,l,30,0,new byte[0]);return true;
        }
        internal void FinishFirmwareSession(string id,uint connection)
        {
            Link l;if(!stopped&&links.TryGetValue(id,out l)&&l.Connection==connection&&l.Known&&l.Error==null&&
                l.FirmwareRead==null&&l.AssetClear==null&&l.Waiting==null&&l.BootMode==0)Next(id,l);
        }
        private static void CancelFirmwareWork(Link l,string reason)
        {
            var w=l.FirmwareRead;if(w==null)return;l.FirmwareRead=null;
            w.Result.Error=reason??"Чтение разметки прервано.";w.Completed(w.Result);
        }
        private bool ReplyFirmware(string id,Link l,byte[] request,byte[] p)
        {
            if(request[5]!=30)return false;
            var w=l.FirmwareRead;if(w==null){CommandFailed(id,l.Connection,Wire.U32(request,8),"Unexpected layout reply");return true;}
            if(p[28]!=0||p[7]!=20||p[29]!=1||p[30]!=0||p[31]!=0||
                Wire.U32(p,32)!=KdFirmwareImage.BoardId||Wire.U32(p,36)!=KdFirmwareImage.LayoutId||
                Wire.U32(p,40)!=KdFirmwareImage.CodeBytes||p[44]!=24||p[45]!=0||p[46]!=0||p[47]!=0){
                CommandFailed(id,l.Connection,Wire.U32(request,8),"Несовместимая разметка KD.");return true;
            }
            w.Result.Board=Wire.U32(p,32);w.Result.Layout=Wire.U32(p,36);
            l.Waiting=null;l.FirmwareRead=null;w.Completed(w.Result);Next(id,l);return true;
        }
    }
}
