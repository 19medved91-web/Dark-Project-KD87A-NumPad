using System;
using System.IO;
namespace MedvedControl.EventProtocol
{
    // Only wire receipts are interpreted here. SPI and image decoding have separate owners.
    internal sealed class KdMediaStatus
    {
        internal const uint Feature=524288u;
        internal byte Phase,DeviceError,Durations,Frames,Bank,Flags;
        internal uint Generation,Position,Total,Candidate;
        internal string Error;
        internal static KdMediaStatus Failed(string error){return new KdMediaStatus{Error=error};}
        internal static KdMediaStatus Parse(byte[] q,byte[] p)
        {
            if(!Wire.Valid(q)||!Wire.Valid(p)||q[5]!=34||p[5]!=162||q[6]!=1||p[6]!=1||
                Wire.U32(q,8)!=Wire.U32(p,8)||Wire.U64(q,12)!=Wire.U64(p,12)||
                Wire.U32(q,20)!=Wire.U32(p,20)||Wire.U32(q,24)!=0||Wire.U32(p,24)!=0)
                throw new InvalidDataException("Неверное подтверждение LCD.");
            if(p[28]!=0)return Failed("Команда LCD отклонена: "+p[28]);
            if(p[7]!=24||p[29]!=1||p[30]>9||p[44]>69||p[45]>69||p[46]>2||(p[47]&~3)!=0)
                throw new InvalidDataException("Неверное состояние LCD.");
            var s=new KdMediaStatus{Phase=p[30],DeviceError=p[31],Generation=Wire.U32(p,32),
                Position=Wire.U32(p,36),Total=Wire.U32(p,40),Durations=p[44],Frames=p[45],Bank=p[46],Flags=p[47],Candidate=Wire.U32(p,48)};
            if((s.Generation==0)!=(s.Frames==0)||(s.Generation==0)!=(s.Bank==0)||
               (s.Phase==7)!=(s.DeviceError!=0))throw new InvalidDataException("Несогласованное состояние LCD.");
            if(s.Phase==7)s.Error="Ошибка памяти LCD: "+s.DeviceError;
            return s;
        }
    }
    internal sealed partial class EventController
    {
        private sealed class MediaTransfer {internal Action<KdMediaStatus> Reply;}
        private sealed partial class Link {internal MediaTransfer Media;}
        private static bool HasMedia(Link l)
        {return l.Target==1&&l.Capabilities!=null&&(l.Capabilities.Features&KdMediaStatus.Feature)!=0&&l.Capabilities.DeferredSave;}
        internal bool MediaSupported(string id)
        {Link l;return links.TryGetValue(id,out l)&&HasMedia(l)&&l.LightingLive&&l.LightingEventError==null;}
        internal bool BeginMedia(string id,uint connection,bool firmware=false)
        {
            Link l;if((kdFirmwareMaintenance&&!firmware)||!CanEnterBoot(id)||!links.TryGetValue(id,out l)||
                l.Connection!=connection||!MediaSupported(id))return false;
            l.Media=new MediaTransfer();return true;
        }
        internal bool MediaRequest(string id,uint connection,byte[] body,Action<KdMediaStatus> reply)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.Media==null||
                l.Media.Reply!=null||l.Waiting!=null||body==null||body.Length<1||body.Length>32||reply==null)return false;
            l.Media.Reply=reply;Send(id,l,34,0,body);return true;
        }
        internal bool EndMedia(string id,uint connection)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection)return false;
            if(l.Media==null)return true;
            if(l.Waiting!=null||l.Media.Reply!=null)return false;
            l.Media=null;if(l.Known&&l.Error==null)Next(id,l);return true;
        }
        internal void MediaTimedOut(string id,uint connection)
        {
            Link l;if(links.TryGetValue(id,out l)&&l.Connection==connection&&l.Media!=null&&l.Waiting!=null)
                CommandFailed(id,connection,Wire.U32(l.Waiting,8),"Время ожидания LCD истекло.");
        }
        private static void CancelMediaWork(Link l,string reason)
        {
            var work=l.Media;l.Media=null;if(work==null)return;
            var callback=work.Reply;work.Reply=null;if(callback!=null)callback(KdMediaStatus.Failed(reason));
        }
        private bool ReplyMedia(string id,Link l,byte[] request,byte[] packet)
        {
            if(request[5]!=34)return false;
            if(l.Media==null||l.Media.Reply==null){CommandFailed(id,l.Connection,Wire.U32(request,8),"LCD operation lost");return true;}
            KdMediaStatus status;
            try{status=KdMediaStatus.Parse(request,packet);}
            catch(Exception ex){CommandFailed(id,l.Connection,Wire.U32(request,8),ex.Message);return true;}
            l.Waiting=null;l.SavePending=false;l.SaveCompletion=null;
            var callback=l.Media.Reply;l.Media.Reply=null;callback(status);return true;
        }
    }
}
