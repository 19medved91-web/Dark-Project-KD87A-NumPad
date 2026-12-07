using System;
namespace MedvedControl.EventProtocol
{
    // One immutable committed profile; no I/O, retries, timers or active-profile claim.
    internal sealed class RgbReadback
    {
        private readonly byte[] bytes;
        private readonly byte target,profile;
        private readonly ulong boot;
        private readonly uint generation,revision;
        private uint lastSequence;
        private int offset;
        internal bool Complete {get{return offset==bytes.Length;}}
        internal uint ConfirmedRevision {get{return Complete?revision:0;}}
        private RgbReadback(byte p,byte[] blob,uint rev,byte[] commit)
        {profile=p;bytes=(byte[])blob.Clone();revision=rev;target=commit[6];boot=Wire.U64(commit,12);generation=Wire.U32(commit,20);lastSequence=Wire.U32(commit,8);}
        private static bool Match(byte[] q,byte[] r,byte op)
        {
            return Wire.Valid(q)&&Wire.Valid(r)&&q[5]==op&&r[5]==(op|128)&&q[6]>=1&&q[6]<=2&&r[6]==q[6]&&
                Wire.U32(q,8)!=0&&Wire.U64(q,12)!=0&&Wire.U32(q,20)!=0&&r[7]>0&&r[28]==0&&
                Wire.U32(q,8)==Wire.U32(r,8)&&Wire.U64(q,12)==Wire.U64(r,12)&&
                Wire.U32(q,20)==Wire.U32(r,20)&&Wire.U32(q,24)==Wire.U32(r,24);
        }
        internal static bool TryCreate(byte p,byte[] blob,uint previous,byte[] q,byte[] r,out RgbReadback result,bool layersV3=false)
        {
            result=null;
            if(p>=ProfilePolicy.Count||blob==null||blob.Length<32||blob.Length>2456||(blob[0]!=2&&!(blob[0]==3&&layersV3&&q!=null&&q.Length==64&&q[6]==1&&blob[1]==KdRgbLayout.Count))||blob[1]<1||blob[1]>102||
                blob.Length!=8+24*blob[1]||!Match(q,r,4)||q[7]!=0||Wire.U32(q,24)==0||
                !RgbCommitReceipt.Valid(r,p,previous,Wire.Crc(blob,blob.Length),true))return false;
            result=new RgbReadback(p,blob,previous+1,q);return true;
        }
        internal byte[] Payload()
        {
            if(Complete)throw new InvalidOperationException("RGB readback complete");
            return new byte[]{profile,(byte)offset,(byte)(offset>>8)};
        }
        internal bool Accept(byte[] q,byte[] r)
        {
            if(Complete||!Match(q,r,5)||q[6]!=target||Wire.U64(q,12)!=boot||Wire.U32(q,20)!=generation||
                Wire.U32(q,8)<=lastSequence||Wire.U32(q,24)!=0||q[7]!=3||q[28]!=profile||
                (q[29]|q[30]<<8)!=offset)return false;
            int amount=Math.Min(24,bytes.Length-offset);
            if(r[7]!=8+amount||r[29]!=profile||(r[30]|r[31]<<8)!=offset||Wire.U32(r,32)!=revision)return false;
            for(int i=0;i<amount;i++)if(r[36+i]!=bytes[offset+i])return false;
            offset+=amount;lastSequence=Wire.U32(q,8);return true;
        }
    }
    internal sealed partial class EventController
    {
        private sealed partial class Link
        {
            internal RgbReadback RgbRead;
            internal uint RgbMap,RgbCommitBase;internal string RgbSaveFailure;
            internal bool RgbSaveRefresh;
            internal Action<bool> RgbSelectCompletion;
            internal readonly byte[][] RgbConfirmed=new byte[ProfilePolicy.Count][];
            internal readonly uint[] RgbConfirmedRevision=new uint[ProfilePolicy.Count],RgbConfirmedMap=new uint[ProfilePolicy.Count];
        }
        private static void CancelRgbWork(Link l)
        {
            CancelProfileWork(l,"disconnected");
            CompleteRgbLevels(l,"disconnected",0);
            l.Blob=null;l.RgbRead=null;l.RgbSaveRefresh=false;CompleteRgbSelection(l,false);
            for(int i=0;i<ProfilePolicy.Count;i++){l.RgbConfirmed[i]=null;l.RgbConfirmedRevision[i]=l.RgbConfirmedMap[i]=0;}
        }
        internal bool ConfirmedWholeKdEffect(string path,byte profile)
        {
            Link l;
            if(profile>=ProfilePolicy.Count || !links.TryGetValue(path,out l) || l.Profiles==null)return false;
            uint revision=l.Profiles.ObjectRevisions[profile];
            return revision!=0 && l.RgbConfirmedRevision[profile]==revision &&
                KdRgbLayout.WholeEffect(l.RgbConfirmed[profile],KdRgbLayout.Count);
        }
        private static void CompleteRgbSelection(Link l,bool confirmed)
        {
            var complete=l.RgbSelectCompletion;l.RgbSelectCompletion=null;
            if(complete!=null)complete(confirmed);
        }
        internal bool RgbHasWork(string id,byte profile)
        {
            Link l;return profile<ProfilePolicy.Count&&links.TryGetValue(id,out l)&&
                ((l.Pending&(1<<profile))!=0||(l.Blob!=null&&l.Profile==profile));
        }
        // Confirms the exact RGB data. Fn assignments have an independent owner.
        internal uint ConfirmedRgbRevision(string id,byte profile,SettingsPlan expected)
        {
            Link l;
            if(profile>=ProfilePolicy.Count||expected==null||!links.TryGetValue(id,out l)||!l.Known||l.Error!=null||
                l.Target!=expected.Target||RgbHasWork(id,profile)||l.RgbConfirmedMap[profile]!=expected.BoardMapId||
                l.RgbConfirmedRevision[profile]<l.Revisions[profile])return 0;
            byte[] saved=l.RgbConfirmed[profile],wanted=expected.Profiles[profile];
            if(saved==null||wanted==null||saved.Length!=wanted.Length)return 0;
            for(int i=0;i<saved.Length;i++)if(saved[i]!=wanted[i])return 0;
            return l.RgbConfirmedRevision[profile];
        }
        private void ReadRgb(string id,Link l){Send(id,l,5,0,l.RgbRead.Payload());}
        private bool ReplyRgbRead(string id,Link l,byte[] request,byte[] response)
        {
            if(request[5]!=5)return false;
            if(l.RgbRead==null||!l.RgbRead.Accept(request,response))
            {CommandFailed(id,l.Connection,Wire.U32(request,8),"RGB full readback mismatch");return true;}
            l.Waiting=null;
            if(!l.RgbRead.Complete){ReadRgb(id,l);return true;}
            l.RgbConfirmed[l.Profile]=(byte[])l.Blob.Clone();
            l.RgbConfirmedRevision[l.Profile]=l.RgbRead.ConfirmedRevision;l.RgbConfirmedMap[l.Profile]=l.RgbMap;
            l.RgbRead=null;l.Blob=null;
            // One event-triggered query after a MEDVED commit; never a heartbeat.
            l.LightingRead=HasLighting(l);Next(id,l);return true;
        }
    }
}
