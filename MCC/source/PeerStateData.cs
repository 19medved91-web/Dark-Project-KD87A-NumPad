using System;
namespace MedvedControl.EventProtocol
{
    // Data contract only. No discovery, timers, device reads or LCD policy.
    // A snapshot is a past observation; receiving it does not prove relay liveness.
    internal sealed class PeerObservation
    {
        internal readonly ulong Relay,Connection,Boot;
        internal readonly uint Revision;
        internal readonly byte Flags,Profile;
        internal PeerObservation(ulong relay,ulong connection,ulong boot,uint revision,byte flags,byte profile)
        {Relay=relay;Connection=connection;Boot=boot;Revision=revision;Flags=flags;Profile=profile;}
    }
    internal static class PeerStateData
    {
        private static void Put64(byte[] b,int at,ulong v){Wire.Put(b,at,(uint)v);Wire.Put(b,at+4,(uint)(v>>32));}
        private static bool Valid(PeerObservation v)
        {
            if(v==null||v.Relay==0||v.Connection==0||v.Boot==0||v.Revision==0)return false;
            int f=v.Flags;
            return f<=31&&((f&2)==0||(f&1)!=0)&&((f&8)==0||(f&4)!=0)&&
                ((f&20)==0||(f&3)==3)&&v.Profile<3&&((f&16)!=0||v.Profile==0);
        }
        internal static byte[] Encode(PeerObservation v)
        {
            if(!Valid(v))throw new ArgumentException("Invalid NUM observation");
            byte[] b=new byte[32];b[0]=1;b[1]=2;b[2]=v.Flags;b[3]=v.Profile;
            Put64(b,4,v.Relay);Put64(b,12,v.Connection);Put64(b,20,v.Boot);
            Wire.Put(b,28,v.Revision);return b;
        }
        internal static bool TryDecode(byte[] b,out PeerObservation value)
        {
            value=null;if(b==null||b.Length!=32||b[0]!=1||b[1]!=2)return false;
            var v=new PeerObservation(Wire.U64(b,4),Wire.U64(b,12),Wire.U64(b,20),Wire.U32(b,28),b[2],b[3]);
            if(!Valid(v))return false;value=v;return true;
        }
    }
}
