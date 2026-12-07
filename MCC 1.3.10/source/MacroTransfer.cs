using System;
namespace MedvedControl.EventProtocol
{
    internal sealed class MacroMetadata
    {
        internal byte Target,Schema,Storage,Keys;
        internal uint Revision,Bytes,Crc,Maximum,MapId,Sequence,Generation;
        internal ulong Boot;
        internal static bool Match(byte[] q,byte[] r,byte op)
        {
            return Wire.Valid(q)&&Wire.Valid(r)&&q[5]==op&&r[5]==(op|128)&&q[6]==1&&r[6]==1&&
                Wire.U32(q,8)!=0&&Wire.U64(q,12)!=0&&Wire.U32(q,20)!=0&&r[7]>0&&r[28]==0&&
                Wire.U32(q,8)==Wire.U32(r,8)&&Wire.U64(q,12)==Wire.U64(r,12)&&
                Wire.U32(q,20)==Wire.U32(r,20)&&Wire.U32(q,24)==Wire.U32(r,24);
        }
        internal static bool TryRead(byte[] q,byte[] r,byte target,uint map,out MacroMetadata value)
        {
            value=null;
            if(target!=1||!Match(q,r,12)||q[7]!=2||q[28]!=0||q[29]!=0||Wire.U32(q,24)!=0||
                r[7]!=32||r[29]!=3||r[30]!=0||r[31]!=0||r[52]!=16||r[53]!=0||r[55]<1||r[55]>102)return false;
            for(int i=56;i<60;i++)if(r[i]!=0)return false;
            var m=new MacroMetadata{Target=1,Schema=3,Storage=r[54],Keys=r[55],Revision=Wire.U32(r,32),Bytes=Wire.U32(r,36),
                Crc=Wire.U32(r,40),Maximum=Wire.U32(r,44),MapId=Wire.U32(r,48),Sequence=Wire.U32(q,8),Boot=Wire.U64(q,12),Generation=Wire.U32(q,20)};
            if(map==0||m.MapId!=map||m.Maximum!=6096)return false;
            if(m.Storage==0){if(m.Revision!=0||m.Bytes!=0||m.Crc!=0)return false;}
            else if(m.Storage!=2||m.Revision==0||m.Bytes<64u+8u*m.Keys||m.Bytes>m.Maximum||m.Bytes%8!=0)return false;
            value=m;return true;
        }
    }
    internal sealed class MacroTransfer
    {
        private readonly MacroObject edit;
        private readonly MacroMetadata metadata;
        private readonly byte[] original;
        private byte[] bytes;
        private uint crc,transaction,lastSequence;
        private int uploaded,read;
        private bool prepared,started,committed,noWrite;
        internal string Error {get;private set;}
        internal MacroBindingInfo[] Bindings {get;private set;}
        internal bool BodyStored {get;private set;}
        internal bool Completed {get{return noWrite||(committed&&read==bytes.Length);}}
        internal bool ReadyToBegin {get{return prepared&&!started&&!noWrite;}}
        internal bool ReadyToCommit {get{return started&&!committed&&uploaded==bytes.Length;}}
        internal uint ConfirmedRevision {get{return noWrite?metadata.Revision:committed&&read==bytes.Length?metadata.Revision+1:0;}}
        private MacroTransfer(MacroObject value,MacroMetadata m){edit=value;metadata=m;original=new byte[m.Bytes];lastSequence=m.Sequence;}
        internal static bool TryCreate(MacroObject obj,MacroMetadata m,DeviceCapabilities caps,out MacroTransfer result)
        {
            result=null;
            if(obj==null||m==null||caps==null||caps.Target!=1||obj.Target!=1||!caps.DirectMacroKeys||caps.MacroSchema!=3||
                caps.MaxMacroBytes!=m.Maximum||caps.KeySlots!=m.Keys||obj.MapId!=m.MapId||m.Revision==uint.MaxValue)return false;
            var transfer=new MacroTransfer(obj,m);
            result=transfer;if(m.Bytes==0&&!transfer.Prepare())return false;
            return true;
        }
        private bool Prepare()
        {
            try{
                MacroLibrary library=metadata.Bytes==0?MacroLibrary.Empty(metadata.Keys):MacroLibrary.Read(original,metadata.Keys);
                library.Apply(edit);Bindings=library.Assignments(edit.Id);BodyStored=library.HasBody(edit.Id);
                if(edit.Action=="inspect"){noWrite=true;return true;}
                bytes=library.Encode(metadata.Maximum);crc=Wire.Crc(bytes,bytes.Length);prepared=true;
                if(metadata.Bytes==0&&library.IsEmpty)noWrite=true;
                else{
                    noWrite=original.Length==bytes.Length;
                    if(noWrite)for(int i=0;i<bytes.Length;i++)if(bytes[i]!=original[i]){noWrite=false;break;}
                }
                return true;
            }catch(ArgumentException ex){Error=ex.Message;return false;}
        }
        private bool Receipt(byte[] q,byte[] r,byte op)
        {
            return MacroMetadata.Match(q,r,op)&&Wire.U64(q,12)==metadata.Boot&&Wire.U32(q,20)==metadata.Generation&&Wire.U32(q,8)>lastSequence;
        }
        internal byte[] BeginPayload()
        {
            if(!ReadyToBegin)throw new InvalidOperationException("Macro library has not been read");
            byte[] b=new byte[20];b[0]=3;b[1]=3;Wire.Put(b,4,metadata.MapId);Wire.Put(b,8,(uint)bytes.Length);Wire.Put(b,12,crc);Wire.Put(b,16,metadata.Revision);return b;
        }
        internal bool AcceptBegin(byte[] q,byte[] r)
        {
            if(!ReadyToBegin||!Receipt(q,r,16)||q[7]!=20||Wire.U32(q,24)==0||r[7]!=1)return false;
            byte[] expected=BeginPayload();for(int i=0;i<expected.Length;i++)if(q[28+i]!=expected[i])return false;
            transaction=Wire.U32(q,24);started=true;lastSequence=Wire.U32(q,8);return true;
        }
        internal byte[] ChunkPayload()
        {
            if(!started||committed||uploaded>=bytes.Length)throw new InvalidOperationException("Macro upload phase");
            int amount=Math.Min(28,bytes.Length-uploaded);byte[] b=new byte[4+amount];Wire.Put(b,0,(uint)uploaded);Array.Copy(bytes,uploaded,b,4,amount);return b;
        }
        internal bool AcceptChunk(byte[] q,byte[] r)
        {
            if(!started||committed||!Receipt(q,r,17)||Wire.U32(q,24)!=transaction||r[7]!=1)return false;
            byte[] expected=ChunkPayload();if(q[7]!=expected.Length)return false;for(int i=0;i<expected.Length;i++)if(q[28+i]!=expected[i])return false;
            uploaded+=expected.Length-4;lastSequence=Wire.U32(q,8);return true;
        }
        internal bool AcceptCommit(byte[] q,byte[] r)
        {
            if(!ReadyToCommit||!Receipt(q,r,18)||q[7]!=0||Wire.U32(q,24)!=transaction||r[7]!=16||
                r[29]!=3||r[30]!=0||r[31]!=0||Wire.U32(r,32)!=metadata.Revision+1||Wire.U32(r,36)!=crc||r[40]!=2)return false;
            for(int i=41;i<44;i++)if(r[i]!=0)return false;
            committed=true;read=0;lastSequence=Wire.U32(q,8);return true;
        }
        internal byte[] ReadPayload()
        {
            int length=committed?bytes.Length:original.Length;if(read>=length)throw new InvalidOperationException("Macro read phase");
            byte[] b=new byte[8];b[0]=3;b[1]=3;Wire.Put(b,4,(uint)read);return b;
        }
        internal bool AcceptRead(byte[] q,byte[] r)
        {
            if((started&&!committed)||!Receipt(q,r,19)||q[7]!=8||Wire.U32(q,24)!=0)return false;
            byte[] expected=ReadPayload();for(int i=0;i<8;i++)if(q[28+i]!=expected[i])return false;
            int length=committed?bytes.Length:original.Length,amount=Math.Min(20,length-read);
            uint revision=committed?metadata.Revision+1:metadata.Revision;
            if(r[7]!=12+amount||r[29]!=3||r[30]!=0||r[31]!=0||Wire.U32(r,32)!=revision||Wire.U32(r,36)!=(uint)read)return false;
            for(int i=0;i<amount;i++){if(committed){if(r[40+i]!=bytes[read+i])return false;}else original[read+i]=r[40+i];}
            read+=amount;lastSequence=Wire.U32(q,8);
            if(!committed&&read==original.Length){
                if(Wire.Crc(original,original.Length)!=metadata.Crc){Error="Чтение библиотеки макросов не подтверждено.";return false;}
                return Prepare();
            }
            return true;
        }
    }
}
