using System;
namespace MedvedControl.EventProtocol
{
    internal sealed class LightingEvent
    {
        internal readonly ulong Boot;
        internal readonly uint Generation;
        internal readonly LightingStatus State;
        private LightingEvent(ulong boot,uint generation,LightingStatus state){Boot=boot;Generation=generation;State=state;}
        internal static bool TryRead(byte target,byte[] report,out LightingEvent value)
        {
            value=null;byte[] packet;
            if(!HidServiceContract.TryDecodeReply(target,report,out packet)||packet[5]!=0xe0||packet[7]!=17||packet[28]!=0||
                Wire.U32(packet,8)!=0||Wire.U32(packet,24)!=0||Wire.U64(packet,12)==0||Wire.U32(packet,20)==0)return false;
            byte[] body=new byte[16];Array.Copy(packet,29,body,0,16);LightingStatus state;
            if(!LightingStatus.TryRead(body,target,out state))return false;
            value=new LightingEvent(Wire.U64(packet,12),Wire.U32(packet,20),state);return true;
        }
        internal static int Compare(LightingStatus a,LightingStatus b)
        {return a.Epoch==b.Epoch?a.Revision.CompareTo(b.Revision):a.Epoch.CompareTo(b.Epoch);}
    }
    // One owned latest event per endpoint; at most one queued UI delivery.
    internal sealed class LightingInbox
    {
        private readonly object gate=new object();
        private LightingEvent pending;
        private bool scheduled,retired;
        internal bool Put(LightingEvent value)
        {
            if(value==null)throw new ArgumentNullException("value");
            lock(gate){
                if(retired)return false;
                if(pending!=null&&pending.Boot==value.Boot&&pending.Generation==value.Generation){
                    int order=LightingEvent.Compare(value.State,pending.State);if(order<0)return false;
                    if(order==0&&(value.State.Flags!=pending.State.Flags||value.State.Owner!=pending.State.Owner))throw new InvalidOperationException("Conflicting event revision");
                }
                pending=value;if(scheduled)return false;scheduled=true;return true;
            }
        }
        internal LightingEvent Take(){lock(gate){LightingEvent value=pending;pending=null;scheduled=false;return retired?null:value;}}
        internal void Retire(){lock(gate){retired=true;pending=null;}}
    }
}
