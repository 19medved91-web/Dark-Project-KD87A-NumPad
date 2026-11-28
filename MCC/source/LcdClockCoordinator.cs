using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        private readonly Func<DateTimeOffset> clockSample;
        private sealed partial class Link
        {
            internal bool ClockPending,ClockConfirmed;
            internal string ClockError;
        }
        internal EventController(Action<string,uint,byte[]> sendPacket,Func<DateTimeOffset> sample)
            :this(sendPacket){clockSample=sample;}
        internal bool ClockSynchronized(string id)
        {Link l;return links.TryGetValue(id,out l)&&l.Known&&l.ClockConfirmed&&!l.ClockPending;}
        internal string ClockError(string id){Link l;return links.TryGetValue(id,out l)?l.ClockError:null;}
        private static void CancelClockWork(Link l){l.ClockPending=false;l.ClockConfirmed=false;}
        private void DiscoveredClock(Link l)
        {l.ClockConfirmed=false;l.ClockError=null;l.ClockPending=clockSample!=null&&l.Target==1;}
        // Only actual time/zone events call this. Latest event wins while an object
        // transfer is in flight; sample at SEND time, not when the event was queued.
        internal void ClockChanged()
        {
            if(stopped||clockSample==null)return;
            foreach(var pair in new List<KeyValuePair<string,Link>>(links))
            {
                Link l=pair.Value;if(l.Target!=1||l.StockTransport)continue;
                l.ClockPending=true;l.ClockConfirmed=false;l.ClockError=null;l.Error=null;
                if(l.Waiting!=null)continue;
                if(!l.Known)Send(pair.Key,l,1,0,new byte[0]);else Next(pair.Key,l);
            }
        }
        private bool NextClock(string id,Link l)
        {
            if(!l.ClockPending||l.Waiting!=null||!l.Known||l.Orphan!=0||l.FnActive||l.MacroActive!=null)return false;
            l.ClockPending=false;
            if(l.Target!=1||clockSample==null||l.Capabilities==null||(l.Capabilities.Features&128u)==0)return false;
            byte[] payload;
            try {payload=LcdClockData.Encode(clockSample());}
            catch(Exception ex){l.ClockError="Local clock: "+ex.Message;return false;}
            Send(id,l,24,0,payload);return true;
        }
        private bool ReplyClock(string id,Link l,byte[] request,byte[] reply)
        {
            if(request[5]!=24)return false;
            bool valid=reply[7]==20&&reply[29]==1&&reply[30]==1&&reply[31]==0;
            for(int i=0;i<16&&valid;i++)valid=request[28+i]==reply[32+i];
            if(!valid){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid clock apply receipt");return true;}
            l.Waiting=null;l.ClockConfirmed=!l.ClockPending;l.ClockError=null;Next(id,l);return true;
        }
    }
    // Message classification only; it never opens a handle or creates a timer.
    internal sealed class LcdClockEvents
    {
        private int? offset;
        internal LcdClockEvents(int? initialOffset){offset=initialOffset;}
        internal bool Observe(int message,int currentOffset)
        {
            if(message!=0x1e&&message!=0x1a)return false;
            bool sync=message==0x1e||currentOffset!=offset;offset=currentOffset;return sync;
        }
    }
}
