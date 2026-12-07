using System;
namespace MedvedControl.EventProtocol
{
    internal sealed class LightingStatus
    {
        internal readonly byte Target,Owner,Flags;
        internal readonly ulong Epoch;
        internal readonly uint Revision;
        internal bool WindowsEnabled {get{return (Flags&1)!=0;}}
        internal bool Online {get{return (Flags&2)!=0;}}
        internal bool WindowsRequested {get{return (Flags&4)!=0;}}
        private LightingStatus(byte target,byte flags,byte owner,ulong epoch,uint revision)
        {Target=target;Flags=flags;Owner=owner;Epoch=epoch;Revision=revision;}
        internal static bool TryRead(byte[] bytes,byte target,out LightingStatus status)
        {
            status=null;
            if(target<1||target>2||bytes==null||bytes.Length!=16||bytes[0]!=1||bytes[1]!=target||bytes[2]>7)return false;
            byte flags=bytes[2],owner=bytes[3];ulong epoch=Wire.U64(bytes,4);uint revision=Wire.U32(bytes,12);
            if(epoch==0||revision==0||((flags&2)==0&&(flags&4)!=0)||owner!=(flags==7?2:1))return false;
            status=new LightingStatus(target,flags,owner,epoch,revision);return true;
        }
    }
    // Per-endpoint receipt data. Local preferences never become actual ownership.
    // Commands/readback are bound by LightingCoordinator; unsolicited notifications remain separate.
    internal sealed class LightingState
    {
        private readonly byte target;
        private uint connection,request;
        private bool expectedWindows;
        internal LightingStatus Actual {get;private set;}
        internal bool Pending {get;private set;}
        internal LightingState(byte target)
        {if(target<1||target>2)throw new ArgumentOutOfRangeException("target");this.target=target;}
        internal void Connected(uint token)
        {if(token==0)throw new ArgumentOutOfRangeException("token");if(connection==token)return;connection=token;Actual=null;Pending=false;request=0;}
        internal void Disconnected(){connection=0;Actual=null;Pending=false;request=0;}
        private bool Candidate(uint token,byte[] bytes,out LightingStatus status)
        {
            status=null;if(connection==0||token!=connection||!LightingStatus.TryRead(bytes,target,out status))return false;
            if(Actual!=null)
            {
                if(status.Epoch<Actual.Epoch||(status.Epoch==Actual.Epoch&&status.Revision<Actual.Revision))return false;
                if(status.Epoch==Actual.Epoch&&status.Revision==Actual.Revision&&
                    (status.Flags!=Actual.Flags||status.Owner!=Actual.Owner))return false;
            }
            return true;
        }
        internal bool Observe(uint token,byte[] bytes)
        {LightingStatus value;if(!Candidate(token,bytes,out value))return false;Actual=value;return true;}
        internal bool Begin(uint token,uint command,bool enableWindows)
        {
            if(token!=connection||connection==0||command==0||Pending||Actual==null)return false;
            request=command;expectedWindows=enableWindows;Pending=true;return true;
        }
        internal bool Complete(uint token,uint command,byte[] bytes)
        {
            if(!Pending||command!=request)return false;
            LightingStatus value;if(!Candidate(token,bytes,out value)||value.WindowsEnabled!=expectedWindows)return false;
            Actual=value;Pending=false;return true;
        }
        internal bool Failed(uint token,uint command)
        {if(connection==0||token!=connection||!Pending||command!=request)return false;Actual=null;Pending=false;return true;}
    }
}
