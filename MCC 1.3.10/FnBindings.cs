using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    // One shared assignment table; selecting RGB never replaces its Fn bindings.
    internal sealed class FnBindingsPlan
    {
        internal readonly byte Target;
        internal readonly uint MapId;
        internal readonly ushort Count;
        private readonly byte[] bytes;
        private readonly ulong commandBits;
        internal bool NeedsExtendedMask { get { return (commandBits >> 32) != 0; } }
        internal FnBindingsPlan(byte target,uint mapId,bool[] assignable,ushort[] commands)
        {
            if(target<1||target>2||mapId==0||assignable==null||assignable.Length<1||assignable.Length>102||commands==null||commands.Length!=assignable.Length)throw new ArgumentException("Explicit Fn target/map and assignment table required");
            Target=target;MapId=mapId;Count=(ushort)assignable.Length;
            bytes=new byte[8+2*Count];bytes[0]=1;bytes[2]=(byte)Count;bytes[3]=(byte)(Count>>8);Wire.Put(bytes,4,mapId);
            for(int i=0;i<Count;i++){
                int cmd=commands[i];
                if(cmd==5||cmd==14||(cmd>=18&&cmd<=20)||cmd>35)
                    throw new ArgumentException("Unsupported Fn command");
                ulong bit=1UL<<cmd;
                if(cmd!=0&&(!assignable[i]||(commandBits&bit)!=0))
                    throw new ArgumentException("Fixed or duplicate Fn command");
                commandBits|=bit;
                bytes[8+i*2]=(byte)cmd;bytes[9+i*2]=(byte)(cmd>>8);
            }
        }
        internal byte[] Object(){return (byte[])bytes.Clone();}
        internal bool Fits(DeviceCapabilities caps,ulong mask)
        {
            if(caps==null||caps.Target!=Target||caps.FnSchema!=1||caps.KeyAddressSchema!=1||caps.KeySlots!=Count||caps.MaxFnBytes<8+Count*2||(caps.Features&68)!=68)return false;
            return (commandBits&mask)==commandBits;
        }
        internal string UnsupportedCommands(ulong mask)
        {
            var commands=new List<byte>();
            for(int i=8;i<bytes.Length;i+=2){
                byte command=bytes[i];
                if(command!=0&&(mask&(1UL<<command))==0)commands.Add(command);
            }
            return commands.Count==0?null:"fn_unsupported:"+string.Join(",",commands);
        }
    }
    internal sealed partial class EventController
    {
        private sealed partial class Link
        {
            internal FnBindingsPlan FnDesired;
            internal int FnReadOffset;
            internal uint FnRevision,FnConfirmed;
            internal ulong FnMask;
            internal byte[] FnConfirmedObject;
            internal bool FnKnown,FnExtendedKnown,FnActive,FnPending;
        }
        private static void InvalidateFn(Link l){l.FnKnown=false;l.FnExtendedKnown=false;l.FnActive=false;l.FnConfirmed=0;l.FnConfirmedObject=null;}
        private static void CancelFnWork(Link l){InvalidateFn(l);l.FnPending=false;}
        internal uint ConfirmedFnRevision(string id)
        {
            Link l;if(!links.TryGetValue(id,out l)||!l.Known||l.FnPending||l.FnActive)return 0;
            return l.FnConfirmed;
        }
        internal bool FnHasWork(string id)
        {
            Link l;return links.TryGetValue(id,out l)&&(l.FnPending||l.FnActive);
        }
        internal uint ConfirmedFnRevision(string id,FnBindingsPlan expected)
        {
            uint revision=ConfirmedFnRevision(id);Link l;
            if(revision==0||expected==null||!links.TryGetValue(id,out l)||expected.Target!=l.Target)return 0;
            byte[] actual=l.FnConfirmedObject,wanted=expected.Object();
            if(actual==null||actual.Length!=wanted.Length)return 0;
            for(int i=0;i<actual.Length;i++)if(actual[i]!=wanted[i])return 0;
            return revision;
        }
        internal void FnSettingsChanged(string id,FnBindingsPlan desired)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l))return;
            if(desired==null||desired.Target!=l.Target)throw new ArgumentException("Fn target differs");
            if(l.StockTransport&&(kdFirmwareMaintenance||l.BootMode!=0))return;
            if(l.FnDesired!=null&&(l.FnDesired.MapId!=desired.MapId||l.FnDesired.Count!=desired.Count))throw new ArgumentException("Key layout cannot change on a connected endpoint");
            l.FnDesired=desired;l.FnPending=true;l.FnConfirmed=0;l.FnConfirmedObject=null;l.Error=null;
            if(l.Waiting!=null)return;
            if(!l.Known)Send(id,l,1,0,new byte[0]);else Next(id,l);
        }
        private void QueryFn(string id,Link l)
        {
            if(!l.FnDesired.Fits(l.Capabilities,ulong.MaxValue)){CancelFnWork(l);l.Error="Fn schema, durable storage or registered key map not supported";NextMacro(id,l);return;}
            Send(id,l,11,0,new byte[0]);
        }
        private void NextFn(string id,Link l)
        {
            if(!l.FnPending||l.FnDesired==null){NextMacro(id,l);return;}
            if(!l.FnKnown){QueryFn(id,l);return;}
            // An empty op11 stays byte-compatible. Only IDs 32+ request the optional mask.
            if(l.FnDesired.NeedsExtendedMask&&!l.FnExtendedKnown){Send(id,l,11,0,new byte[]{1});return;}
            if(l.Transaction==uint.MaxValue){CancelFnWork(l);l.Error="Transaction id exhausted";return;}
            FnBindingsPlan plan=l.FnDesired;
            if(!plan.Fits(l.Capabilities,l.FnMask)){l.FnPending=false;l.Error=plan.UnsupportedCommands(l.FnMask)??"Fn command set or key map not supported";NextMacro(id,l);return;}
            if(l.FnRevision==uint.MaxValue){CancelFnWork(l);l.Error="Fn revision exhausted";NextMacro(id,l);return;}
            l.FnPending=false;l.Blob=plan.Object();l.Offset=0;l.FnReadOffset=0;l.FnActive=true;l.Transaction++;
            // Former selector bytes remain reserved zero in the existing wire layout.
            byte[] b=new byte[20];b[0]=2;b[1]=1;Wire.Put(b,4,plan.MapId);Wire.Put(b,8,(uint)l.Blob.Length);Wire.Put(b,12,Wire.Crc(l.Blob,l.Blob.Length));Wire.Put(b,16,l.FnRevision);Send(id,l,16,l.Transaction,b);
        }
        private void FnChunk(string id,Link l)
        {
            if(l.Offset==l.Blob.Length){Send(id,l,18,l.Transaction,new byte[0]);return;}
            int n=Math.Min(28,l.Blob.Length-l.Offset);byte[] b=new byte[4+n];Wire.Put(b,0,(uint)l.Offset);Array.Copy(l.Blob,l.Offset,b,4,n);Send(id,l,17,l.Transaction,b);
        }
        private void FnRead(string id,Link l){byte[] b=new byte[8];b[0]=2;b[1]=1;Wire.Put(b,4,(uint)l.FnReadOffset);Send(id,l,19,0,b);}
        private bool ReplyFn(string id,Link l,byte[] request,byte[] packet)
        {
            byte op=request[5];if(op!=11&&(op<16||op>20))return false;
            string error=null;
            if(op==11)
            {
                if(packet[7]!=32||packet[29]!=2||l.FnDesired==null||(packet[30]|packet[31]<<8)!=l.FnDesired.Count||Wire.U32(packet,32)!=l.FnDesired.MapId||packet[52]>1||packet[53]!=0||packet[54]!=2)error="Invalid durable Fn metadata";
                bool extended=request[7]==1&&request[28]==1;
                uint upper=Wire.U32(packet,56);
                if(packet[55]>1||(packet[55]==1&&!extended)||(packet[55]==0&&upper!=0))error="Invalid Fn mask extension";
                if(error==null){
                    l.FnMask=Wire.U32(packet,36)|((ulong)upper<<32);
                    l.FnExtendedKnown=extended;l.FnRevision=Wire.U32(packet,40);l.FnKnown=true;
                    l.Waiting=null;Discovered(id,l);return true;
                }
            }
            else if(op==16||op==17||op==20)
            {
                if(packet[7]!=5)error="Invalid object ACK";
                else {l.Waiting=null;if(op==17)l.Offset+=request[7]-4;if(op==20){if(l.StockTransport)l.Orphan=0;l.FnActive=false;Next(id,l);}else FnChunk(id,l);return true;}
            }
            else if(op==18)
            {
                uint revision=Wire.U32(packet,32),previous=l.FnRevision;
                if(packet[7]!=16||packet[29]!=2||packet[30]!=0||packet[31]!=0||revision==0||(revision!=previous&&(previous==uint.MaxValue||revision!=previous+1))||Wire.U32(packet,36)!=Wire.Crc(l.Blob,l.Blob.Length)||packet[40]!=2||packet[41]!=0||packet[42]!=0||packet[43]!=0)error="Invalid durable Fn receipt";
                else {l.FnRevision=revision;l.Waiting=null;FnRead(id,l);return true;}
            }
            else if(op==19)
            {
                int amount=Math.Min(20,l.Blob.Length-l.FnReadOffset);
                if(packet[7]!=12+amount||packet[29]!=2||packet[30]!=0||packet[31]!=0||Wire.U32(packet,32)!=l.FnRevision||Wire.U32(packet,36)!=(uint)l.FnReadOffset)error="Invalid Fn readback revision or offset";
                else for(int i=0;i<amount;i++)if(packet[40+i]!=l.Blob[l.FnReadOffset+i])error="Fn readback differs from applied plan";
                if(error==null){l.FnReadOffset+=amount;l.Waiting=null;if(l.FnReadOffset==l.Blob.Length){l.FnConfirmed=l.FnRevision;l.FnConfirmedObject=l.Blob;l.FnActive=false;l.Blob=null;Next(id,l);}else FnRead(id,l);return true;}
            }
            CommandFailed(id,l.Connection,Wire.U32(request,8),error??"Unsupported object reply");return true;
        }
    }
}
