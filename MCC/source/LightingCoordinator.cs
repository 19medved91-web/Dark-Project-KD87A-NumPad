using System;
namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        private sealed partial class Link
        {
            internal LightingState Lighting;
            internal LightingStatus LightingConfirmed;
            internal LightingEvent LightingLatest;
            internal bool LightingLive;
            internal string LightingEventError;
            internal bool LightingRead;
            internal bool? LightingQueued,LightingDesired,LightingVerify;
        }
        private static bool HasLighting(Link l){return l.Capabilities!=null&&(l.Capabilities.Features&1024u)!=0;}
        private static void CancelLightingWork(Link l)
        {
            if(l.Lighting!=null)l.Lighting.Disconnected();
            l.LightingLatest=null;l.LightingConfirmed=null;l.LightingRead=false;l.LightingQueued=l.LightingDesired=l.LightingVerify=null;
        }
        private static void DiscoveredLighting(Link l)
        {
            CancelLightingWork(l);l.Lighting=new LightingState(l.Target);l.Lighting.Connected(l.Connection);
            l.LightingRead=HasLighting(l);if(!HasLightingEvents(l))l.LightingLive=false;
        }
        internal bool LightingSupported(string id){Link l;return links.TryGetValue(id,out l)&&HasLighting(l);}
        internal LightingStatus LightingActual(string id)
        {Link l;return links.TryGetValue(id,out l)&&l.Known&&l.Error==null&&l.Lighting!=null?NewestLighting(id,l):null;}
        private static bool HasLightingEvents(Link l){return !l.StockTransport&&l.Capabilities!=null&&(l.Capabilities.Features&3072u)==3072u;}
        internal bool LightingEventsSupported(string id){Link l;return links.TryGetValue(id,out l)&&l.Known&&HasLightingEvents(l);}
        internal bool LightingLive(string id){Link l;return links.TryGetValue(id,out l)&&l.Known&&l.LightingLive&&HasLightingEvents(l);}
        internal string LightingEventError(string id){Link l;return links.TryGetValue(id,out l)?l.LightingEventError:null;}
        private LightingStatus NewestLighting(string id,Link l)
        {
            if(LightingPending(id)||l.LightingLatest==null)return l.LightingConfirmed;
            return l.LightingConfirmed==null||LightingEvent.Compare(l.LightingLatest.State,l.LightingConfirmed)>0?l.LightingLatest.State:l.LightingConfirmed;
        }
        internal void LightingStreamStarted(string id,uint connection)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||!l.Known||!HasLightingEvents(l))return;
            l.LightingLive=true;l.LightingEventError=null;
            // Subscribe before this one-shot query, closing the initial observation gap.
            l.LightingRead=true;if(l.Waiting==null)Next(id,l);
        }
        internal void LightingStreamLost(string id,uint connection,string error)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection)return;
            l.LightingLive=false;l.LightingEventError=error;l.LightingLatest=null;l.LightingConfirmed=null;
            if(l.SavePending&&l.Waiting!=null)CommandFailed(id,connection,Wire.U32(l.Waiting,8),"Save completion stream lost: "+error);
        }
        internal bool LightingNotification(string id,uint connection,LightingEvent value)
        {
            Link l;if(stopped||value==null||!links.TryGetValue(id,out l)||l.Connection!=connection||!l.Known||!l.LightingLive||
                !HasLightingEvents(l)||value.State.Target!=l.Target||value.Boot!=l.Boot||value.Generation!=l.Generation)return false;
            LightingStatus current=l.LightingLatest==null?l.LightingConfirmed:l.LightingLatest.State;
            if(l.LightingConfirmed!=null&&(current==null||LightingEvent.Compare(l.LightingConfirmed,current)>0))current=l.LightingConfirmed;
            if(current!=null){int order=LightingEvent.Compare(value.State,current);if(order<0)return false;
                if(order==0){if(value.State.Flags!=current.Flags||value.State.Owner!=current.Owner)LightingStreamLost(id,connection,"Conflicting lighting event revision");return false;}}
            l.LightingLatest=value;return true;
        }
        internal bool LightingPending(string id)
        {Link l;return links.TryGetValue(id,out l)&&(l.LightingRead||l.LightingQueued.HasValue||l.LightingDesired.HasValue||l.LightingVerify.HasValue||(l.Waiting!=null&&(l.Waiting[5]==26||l.Waiting[5]==27)));}
        internal bool LightingRequest(string id,uint connection,bool enabled)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||connection!=l.Connection||!l.Known||l.Error!=null||!HasLighting(l)||l.Lighting==null||l.Lighting.Actual==null)return false;
            // A new explicit user choice supersedes queued work, never the command in flight.
            l.LightingQueued=enabled;if(l.Waiting==null)Next(id,l);return true;
        }
        internal void LightingRefresh(string id,uint connection)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l)||connection!=l.Connection)return;
            if(!l.Known){if(l.Waiting==null){l.Error=null;Send(id,l,1,0,new byte[0]);}return;}
            if(!HasLighting(l))return;l.LightingRead=true;if(l.Waiting==null)Next(id,l);
        }
        private bool NextLighting(string id,Link l)
        {
            if(!l.Known||l.Waiting!=null||l.Orphan!=0||l.FnActive||l.MacroActive!=null||l.Blob!=null||!HasLighting(l))return false;
            if(!l.LightingDesired.HasValue&&!l.LightingVerify.HasValue&&l.LightingQueued.HasValue)
            {l.LightingDesired=l.LightingQueued;l.LightingQueued=null;l.LightingRead=true;}
            if(l.LightingRead){l.LightingRead=false;Send(id,l,26,0,new byte[0]);return true;}
            if(!l.LightingDesired.HasValue)return false;
            LightingStatus state=l.Lighting.Actual;
            if(state==null||l.Sequence==uint.MaxValue||!l.Lighting.Begin(l.Connection,l.Sequence+1,l.LightingDesired.Value))
            {CancelLightingWork(l);l.Error="Lighting command cannot be correlated";return true;}
            byte[] body=new byte[16];body[0]=1;body[1]=(byte)(l.LightingDesired.Value?1:0);
            Wire.Put(body,4,(uint)state.Epoch);Wire.Put(body,8,(uint)(state.Epoch>>32));Wire.Put(body,12,state.Revision);
            Send(id,l,27,0,body);return true;
        }
        private bool ReplyLighting(string id,Link l,byte[] request,byte[] reply)
        {
            if(request[5]!=26&&request[5]!=27)return false;
            byte[] state=new byte[16];if(reply[7]==17)Array.Copy(reply,29,state,0,16);
            bool valid=reply[7]==17&&l.Lighting!=null;
            if(valid&&request[5]==27)valid=l.Lighting.Complete(l.Connection,Wire.U32(request,8),state);
            else if(valid)valid=l.Lighting.Observe(l.Connection,state);
            if(valid&&request[5]==26&&l.LightingVerify.HasValue)
                valid=l.Lighting.Actual.WindowsEnabled==l.LightingVerify.Value;
            if(!valid){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid lighting state/readback");return true;}
            if(request[5]==27){l.LightingVerify=l.LightingDesired;l.LightingDesired=null;l.LightingRead=true;}
            else {l.LightingVerify=null;l.LightingConfirmed=l.Lighting.Actual;}
            l.Waiting=null;Next(id,l);return true;
        }
    }
}
