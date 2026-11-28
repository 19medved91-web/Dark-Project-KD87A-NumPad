namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        private sealed partial class Link
        {
            internal bool IndicatorStreamReady,IndicatorSubscribed;
            internal uint IndicatorRevision;
            internal byte IndicatorFlags;
        }

        internal byte? KeyIndicatorFlags(string id)
        {
            Link l;
            return links.TryGetValue(id,out l)&&l.Known&&l.Error==null&&l.IndicatorRevision!=0
                ? (byte?)l.IndicatorFlags : null;
        }

        internal bool KeyIndicatorsSupported(string id)
        {
            Link l;
            return links.TryGetValue(id,out l)&&l.Capabilities!=null&&l.Capabilities.KeyIndicators;
        }

        internal void IndicatorStreamStarted(string id,uint connection)
        {
            Link l;
            if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||!l.Known||
                l.Capabilities==null||!l.Capabilities.KeyIndicators||l.IndicatorStreamReady)return;
            l.IndicatorStreamReady=true;
            Next(id,l);
        }

        internal void IndicatorStreamLost(string id,uint connection)
        {
            Link l;
            if(!links.TryGetValue(id,out l)||l.Connection!=connection)return;
            l.IndicatorStreamReady=l.IndicatorSubscribed=false;
            l.IndicatorRevision=0;
        }

        private bool NextIndicators(string id,Link l)
        {
            if(!l.IndicatorStreamReady||l.IndicatorSubscribed)return false;
            l.IndicatorSubscribed=true;
            Send(id,l,HidServiceContract.KeyIndicatorsOperation,0,new byte[0]);
            return true;
        }

        private static bool AcceptIndicators(Link l,byte[] packet)
        {
            if(packet[7]!=8||packet[28]!=0||packet[29]!=1||(packet[30]&~0x17)!=0||packet[31]!=0)return false;
            uint revision=Wire.U32(packet,32);
            if(revision==0||(l.IndicatorRevision!=0&&unchecked((int)(revision-l.IndicatorRevision))<=0))return false;
            l.IndicatorRevision=revision;
            l.IndicatorFlags=packet[30];
            return true;
        }

        private bool ReplyIndicators(string id,Link l,byte[] request,byte[] packet)
        {
            if(request[5]!=HidServiceContract.KeyIndicatorsOperation)return false;
            l.Waiting=null;
            if(l.IndicatorStreamReady)AcceptIndicators(l,packet);
            Next(id,l);
            return true;
        }

        internal bool IndicatorNotification(string id,uint connection,byte[] packet)
        {
            Link l;
            return !stopped&&links.TryGetValue(id,out l)&&l.Known&&l.Connection==connection&&
                l.IndicatorStreamReady&&l.IndicatorSubscribed&&Wire.Valid(packet)&&packet[5]==HidServiceContract.KeyIndicatorsEvent&&
                packet[6]==l.Target&&Wire.U32(packet,8)==0&&Wire.U32(packet,24)==0&&
                Wire.U64(packet,12)==l.Boot&&Wire.U32(packet,20)==l.Generation&&AcceptIndicators(l,packet);
        }
    }
}
