using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    internal sealed class MacroObject
    {
        internal const int Limit=16;
        internal readonly byte Target=1,Id,Layer,Mode,Repeat;
        internal readonly uint MapId;
        internal readonly int Key;
        internal readonly string Action;
        private readonly byte[] body;
        private MacroObject(byte id,byte[] bytes,string action,int key,byte layer,byte mode,byte repeat)
        {Id=id;body=(byte[])bytes.Clone();Action=action;Key=key;Layer=layer;Mode=mode;Repeat=repeat;MapId=KdKeyMap.Id;}
        internal byte[] Copy(){return (byte[])body.Clone();}
        internal static bool NativeBody(byte[] b)
        {
            if(b==null||b.Length<8||(b.Length-8)%8!=0||(b[0]|b[1]<<8)!=(b.Length-8)/4)return false;
            for(int i=2;i<8;i++)if(b[i]!=0)return false;
            uint duration=0;
            for(int at=8;at<b.Length;at+=8){
                byte kind=(byte)(b[at+3]&0x70),code=b[at+2];uint delay=Wire.U32(b,at+4);
                if(b[at]!=0||b[at+1]!=0||(b[at+3]&15)!=0||delay>5000-duration)return false;
                duration+=delay;
                if(kind==0){if(code!=0||b[at+3]!=0)return false;}
                else if(kind==0x10){if(code==0||(code&~31)!=0)return false;}
                else if(kind==0x20){if(code==0)return false;}
                else if(kind==0x30){if(!((code>=4&&code<=0xa4)||(code>=0xa8&&code<=0xaa)||(code>=0xb0&&code<=0xcf)||(code>=0xe0&&code<=0xe7)))return false;}
                else return false;
            }
            return true;
        }
        internal static MacroObject Create(int id,byte[] bytes,string action,int key,int layer,int mode,int repeat)
        {
            if(id<0||id>=Limit||bytes==null||layer<0||layer>1||mode<0||mode>4||repeat<1||repeat>255||
                key< -1||key>255||(key>=0&&(!KdKeyMap.MacroKey((byte)key)||layer==1&&KdKeyMap.ReservedFn(key)))||
                (action!="save"&&action!="bind"&&action!="unbind"&&action!="delete"&&action!="inspect")||
                (action=="save"?!NativeBody(bytes):bytes.Length!=0)||((action=="bind"||action=="unbind")?key<0:key!=-1))
                throw new ArgumentException("Invalid native macro operation");
            return new MacroObject((byte)id,bytes,action,key,(byte)layer,(byte)mode,(byte)repeat);
        }
    }
    // Stock ID table and four-byte assignments; no per-key copies of a body.
    internal sealed class MacroLibrary
    {
        private readonly byte[][] bodies=new byte[MacroObject.Limit][];
        private readonly byte[,,] bindings;
        internal readonly int Keys;
        private MacroLibrary(int keys){Keys=keys;bindings=new byte[2,keys,4];}
        internal static MacroLibrary Empty(int keys)
        {if(keys<1||keys>102)throw new ArgumentException("Invalid key map");return new MacroLibrary(keys);}
        internal static MacroLibrary Read(byte[] data,int keys)
        {
            var result=Empty(keys);int prefix=64+8*keys;
            if(data==null||data.Length<prefix||data.Length%8!=0)throw new ArgumentException("Invalid macro library");
            for(int id=0;id<MacroObject.Limit;id++){
                uint at=Wire.U32(data,4*id);if(at==uint.MaxValue)continue;
                if(at<(uint)prefix||at>(uint)data.Length-8||at%8!=0)throw new ArgumentException("Invalid macro offset");
                int size=8+4*(data[(int)at]|data[(int)at+1]<<8);
                if(size>data.Length-(int)at)throw new ArgumentException("Invalid macro size");
                byte[] body=new byte[size];Array.Copy(data,(int)at,body,0,size);
                if(!MacroObject.NativeBody(body))throw new ArgumentException("Invalid macro body");result.bodies[id]=body;
            }
            for(int layer=0;layer<2;layer++)for(int key=0;key<keys;key++){
                int at=64+4*(layer*keys+key);byte type=data[at];
                if(type!=0&&type!=255&&type!=6)throw new ArgumentException("Invalid macro assignment");
                if(type==6&&(data[at+1]>=MacroObject.Limit||data[at+2]>4||data[at+3]==0||result.bodies[data[at+1]]==null))
                    throw new ArgumentException("Dangling macro assignment");
                if(type==6)for(int n=0;n<4;n++)result.bindings[layer,key,n]=data[at+n];
            }
            return result;
        }
        internal void Apply(MacroObject value)
        {
            int id=value.Id;
            if(value.Action=="delete"){
                bodies[id]=null;
                for(int layer=0;layer<2;layer++)for(int key=0;key<Keys;key++)
                    if(bindings[layer,key,0]==6&&bindings[layer,key,1]==id)for(int n=0;n<4;n++)bindings[layer,key,n]=0;
                return;
            }
            if(value.Key>=Keys)throw new ArgumentException("Key map changed");
            if(value.Action=="unbind"){
                if(bindings[value.Layer,value.Key,0]==6&&bindings[value.Layer,value.Key,1]!=id)throw new ArgumentException("Assignment changed");
                for(int n=0;n<4;n++)bindings[value.Layer,value.Key,n]=0;return;
            }
            if(value.Action=="inspect")return;
            if(value.Action=="save"){bodies[id]=value.Copy();return;}
            if(value.Action=="bind"){
                if(bodies[id]==null)throw new ArgumentException("Сначала запишите макрос в библиотеку KD.");
                bindings[value.Layer,value.Key,0]=6;bindings[value.Layer,value.Key,1]=(byte)id;
                bindings[value.Layer,value.Key,2]=value.Mode;bindings[value.Layer,value.Key,3]=value.Repeat;
            }
        }
        internal bool HasBody(int id){return bodies[id]!=null;}
        internal bool IsEmpty {get{for(int i=0;i<MacroObject.Limit;i++)if(bodies[i]!=null)return false;return true;}}
        internal MacroBindingInfo[] Assignments(int id)
        {
            var rows=new List<MacroBindingInfo>();
            for(int layer=0;layer<2;layer++)for(int key=0;key<Keys;key++)
                if(bindings[layer,key,0]==6&&bindings[layer,key,1]==id)rows.Add(new MacroBindingInfo(key,layer,bindings[layer,key,2],bindings[layer,key,3]));
            return rows.ToArray();
        }
        internal byte[] Encode(uint maximum)
        {
            var bytes=new List<byte>(64+8*Keys);for(int i=0;i<64;i++)bytes.Add(255);
            for(int layer=0;layer<2;layer++)for(int key=0;key<Keys;key++)for(int n=0;n<4;n++)bytes.Add(bindings[layer,key,0]==6?bindings[layer,key,n]:(byte)255);
            var offsets=new Dictionary<string,uint>();
            for(int id=0;id<MacroObject.Limit;id++){
                byte[] body=bodies[id];if(body==null)continue;
                // Identical immutable bodies can also share one stock pointer.
                string identity=Convert.ToBase64String(body);uint offset;
                if(!offsets.TryGetValue(identity,out offset)){offset=(uint)bytes.Count;offsets.Add(identity,offset);bytes.AddRange(body);}
                for(int n=0;n<4;n++)bytes[4*id+n]=(byte)(offset>>(8*n));
            }
            if((uint)bytes.Count>maximum)throw new ArgumentException("Недостаточно общей памяти библиотеки макросов.");
            return bytes.ToArray();
        }
    }
    internal sealed class MacroBindingInfo
    {
        public int key {get;private set;}
        public int layer {get;private set;}
        public int mode {get;private set;}
        public int repeat {get;private set;}
        internal MacroBindingInfo(int k,int l,int m,int r){key=k;layer=l;mode=m;repeat=r;}
    }
}
