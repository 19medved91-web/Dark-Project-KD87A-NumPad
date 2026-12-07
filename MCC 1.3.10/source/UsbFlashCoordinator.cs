using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        private sealed partial class Link { internal byte FlashPending; }
        private static void CancelFlashWork(Link l){l.FlashPending=0;}
        // Capture endpoints at the actual Windows arrival, BEFORE asynchronous metadata I/O.
        internal KeyValuePair<string,uint>[] FlashRecipients(bool removal=false)
        {
            var result=new List<KeyValuePair<string,uint>>();if(stopped)return result.ToArray();
            foreach(var p in links)if(p.Value.Target==1&&p.Value.Known&&p.Value.Capabilities!=null&&(p.Value.Capabilities.Features&512u)!=0&&
                (!removal||p.Value.Capabilities.AnimatedStoreTheme)&&p.Value.Error==null)
                result.Add(new KeyValuePair<string,uint>(p.Key,p.Value.Connection));
            return result.ToArray();
        }
        internal void FlashArrived(string id,uint connection,bool removal=false)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.Target!=1||!l.Known||l.Error!=null||l.Capabilities==null||(l.Capabilities.Features&512u)==0)return;
            if(removal&&!l.Capabilities.AnimatedStoreTheme)return;
            l.FlashPending=(byte)(removal?2:1);if(l.Waiting==null)Next(id,l);
        }
        private bool NextFlash(string id,Link l)
        {
            if(l.FlashPending==0||l.Waiting!=null||!l.Known||l.Orphan!=0||l.FnActive||l.MacroActive!=null)return false;
            byte action=l.FlashPending;l.FlashPending=0;
            if(l.Target!=1||l.Capabilities==null||(l.Capabilities.Features&512u)==0)return false;
            Send(id,l,25,0,new byte[]{1,action,0,0});return true;
        }
        private bool ReplyFlash(string id,Link l,byte[] request,byte[] reply)
        {
            if(request[5]!=25)return false;
            bool valid=reply[7]==8&&reply[29]==1&&reply[30]==1&&reply[31]==0;
            for(int i=0;i<4&&valid;i++)valid=request[28+i]==reply[32+i];
            if(!valid){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid USB flash event receipt");return true;}
            l.Waiting=null;Next(id,l);return true;
        }
    }
}
