using System;
using System.Collections.Generic;
using System.IO;

namespace MedvedControl.EventProtocol
{
    internal sealed class Macro20Binding
    {
        public int[] keys;
        public bool fn;
        public byte mode;
        public byte repeat;
        internal Macro20Binding Copy()
        {return new Macro20Binding{keys=keys==null?null:(int[])keys.Clone(),fn=fn,mode=mode,repeat=repeat};}
    }

    internal sealed class Macro20Library
    {
        internal const int Slots=20,HeaderBytes=64,PrefixBytes=464,DurationLimitMs=10000;
        private const uint Magic=0x30324d4d;
        private readonly int keyCount;
        private readonly uint mapId;
        private readonly byte[][] bodies=new byte[Slots][];
        private readonly Macro20Binding[] bindings=new Macro20Binding[Slots];
        private Macro20Library(int count,uint map){keyCount=count;mapId=map;}
        internal static Macro20Library Empty(int keyCount,uint mapId)
        {
            if(keyCount!=88||mapId!=KdKeyMap.Id)throw new ArgumentException("Неизвестная карта клавиш макросов.");
            return new Macro20Library(keyCount,mapId);
        }
        private static void Id(int id)
        {if(id<0||id>=Slots)throw new ArgumentException("Допустимы макросы M1–M20.");}
        private bool PhysicalKey(int key)
        {return key>=0&&key<keyCount&&(keyCount!=88||KdKeyMap.MacroKey(key));}
        private Macro20Binding CheckedBinding(Macro20Binding value)
        {
            if(value==null||value.keys==null||value.keys.Length<1||value.keys.Length>keyCount||
                value.mode>4||value.repeat==0||value.fn&&keyCount!=88)
                throw new ArgumentException("Неверное сочетание или режим макроса.");
            var result=value.Copy();Array.Sort(result.keys);
            for(int i=0;i<result.keys.Length;i++){
                int key=result.keys[i];
                if(!PhysicalKey(key)||i>0&&result.keys[i-1]==key||result.fn&&KdKeyMap.ReservedFn(key))
                    throw new ArgumentException("Сочетание содержит недоступную клавишу, повтор или системную команду Fn.");
            }
            return result;
        }
        private static bool Subset(int[] first,int[] second)
        {
            foreach(int key in first)if(Array.BinarySearch(second,key)<0)return false;
            return true;
        }
        private void CheckConflicts(int id,Macro20Binding value)
        {
            if(value==null)return;
            for(int other=0;other<Slots;other++){
                Macro20Binding row=bindings[other];
                if(other==id||row==null||row.fn!=value.fn)continue;
                if(Subset(value.keys,row.keys)||Subset(row.keys,value.keys))
                    throw new ArgumentException("Сочетание пересекается с макросом M"+(other+1)+": одно сочетание входит в другое.");
            }
        }
        private static bool KeyCode(byte code)
        {return code>=4&&code<=0x77||code>=0xa8&&code<=0xaa||code>=0xb0&&code<=0xcf||code>=0xe0&&code<=0xe7;}
        internal static void ValidateBody(byte[] body)
        {
            if(body==null||body.Length<8)throw new ArgumentException("Неполное тело макроса.");
            int words=body[0]|body[1]<<8;
            if((words&1)!=0||body.Length!=8+4*words)throw new ArgumentException("Неверная длина тела макроса.");
            for(int i=2;i<8;i++)if(body[i]!=0)throw new ArgumentException("Неизвестный заголовок макроса.");
            var held=new bool[256];int mouse=0;uint duration=0;
            for(int at=8;at<body.Length;at+=8){
                byte code=body[at+2],flags=body[at+3];int kind=flags&0x70;bool down=(flags&0x80)!=0;
                uint delay=Wire.U32(body,at+4);
                if(body[at]!=0||body[at+1]!=0||(flags&15)!=0||delay>DurationLimitMs-duration)
                    throw new ArgumentException("Неверное действие или длительность макроса более 10 секунд.");
                duration+=delay;
                if(kind==0){if(code!=0||flags!=0)throw new ArgumentException("Неверная пауза макроса.");}
                else if(kind==0x10){
                    if(code==0||(code&~31)!=0||!down&&(mouse&code)!=code)throw new ArgumentException("Не согласованы кнопки мыши в макросе.");
                    mouse=down?mouse|code:mouse&~code;
                }else if(kind==0x20){
                    if(code==0||flags!=0x20)throw new ArgumentException("Неверное действие колеса мыши.");
                }else if(kind==0x30){
                    if(!KeyCode(code)||!down&&!held[code])throw new ArgumentException("Не согласованы нажатия и отпускания макроса.");
                    held[code]=down;
                }else throw new ArgumentException("Неизвестное действие макроса.");
            }
            if(mouse!=0)throw new ArgumentException("В макросе остались нажатые кнопки мыши.");
            foreach(bool down in held)if(down)throw new ArgumentException("В макросе остались нажатые клавиши.");
        }
        internal static Macro20Library Read(byte[] data,int keyCount,uint mapId)
        {
            var result=Empty(keyCount,mapId);
            if(data==null||data.Length<PrefixBytes||data.Length%8!=0||Wire.U32(data,0)!=Magic||
                data[4]!=1||data[5]!=Slots||data[6]!=keyCount||data[7]!=16||Wire.U32(data,8)!=mapId||
                Wire.U32(data,12)!=(uint)data.Length||Wire.U32(data,16)!=HeaderBytes||Wire.U32(data,20)!=DurationLimitMs||
                Wire.U32(data,24)!=80||Wire.U32(data,28)!=320)
                throw new InvalidDataException("Неизвестный формат библиотеки MM20.");
            for(int i=32;i<HeaderBytes;i++)if(data[i]!=0)throw new InvalidDataException("Неизвестное расширение MM20.");
            var ranges=new SortedDictionary<int,int>();var shared=new Dictionary<int,byte[]>();
            for(int id=0;id<Slots;id++){
                uint raw=Wire.U32(data,HeaderBytes+4*id);if(raw==uint.MaxValue)continue;
                if(raw<PrefixBytes||raw>(uint)data.Length-8||raw%8!=0)throw new InvalidDataException("Неверный адрес тела MM20.");
                int offset=(int)raw;byte[] reused;if(shared.TryGetValue(offset,out reused)){result.bodies[id]=reused;continue;}
                int words=data[offset]|data[offset+1]<<8;
                if((words&1)!=0)throw new InvalidDataException("Неверный размер действия MM20.");
                int length=8+4*words;
                if(length>data.Length-offset)throw new InvalidDataException("Тело MM20 выходит за границы библиотеки.");
                var body=new byte[length];Array.Copy(data,offset,body,0,length);ValidateBody(body);result.bodies[id]=body;shared.Add(offset,body);
                ranges.Add(offset,length);
            }
            int end=PrefixBytes;
            foreach(var range in ranges){if(range.Key!=end)throw new InvalidDataException("В MM20 есть разрыв или перекрытие тел.");end+=range.Value;}
            if(end!=data.Length)throw new InvalidDataException("В MM20 есть неиспользуемые данные.");
            for(int id=0;id<Slots;id++){
                int at=144+16*id;byte flags=data[at];
                if(flags==0){for(int n=1;n<16;n++)if(data[at+n]!=0)throw new InvalidDataException("Неверное пустое назначение MM20.");continue;}
                if((flags&~3)!=0||(flags&1)==0||data[at+3]!=0||result.bodies[id]==null)
                    throw new InvalidDataException("Неверное или потерянное назначение MM20.");
                var keys=new List<int>();for(int bit=0;bit<96;bit++)if((data[at+4+bit/8]&(1<<(bit%8)))!=0)keys.Add(bit);
                var binding=result.CheckedBinding(new Macro20Binding{keys=keys.ToArray(),fn=(flags&2)!=0,mode=data[at+1],repeat=data[at+2]});
                result.CheckConflicts(id,binding);result.bindings[id]=binding;
            }
            return result;
        }
        internal void Apply(int id,string action,byte[] body,Macro20Binding binding)
        {
            Id(id);
            if(action=="inspect")return;
            if(action=="delete"){bodies[id]=null;bindings[id]=null;return;}
            if(action=="unbind"){bindings[id]=null;return;}
            if(action=="save"){ValidateBody(body);bodies[id]=(byte[])body.Clone();return;}
            if(action=="bind"){
                if(bodies[id]==null)throw new ArgumentException("Сначала запишите тело макроса в устройство.");
                var next=CheckedBinding(binding);CheckConflicts(id,next);bindings[id]=next;return;
            }
            throw new ArgumentException("Неизвестная операция MM20.");
        }
        internal bool HasBody(int id){Id(id);return bodies[id]!=null;}
        internal Macro20Binding Binding(int id){Id(id);return bindings[id]==null?null:bindings[id].Copy();}
        internal byte[] Encode(uint maximum)
        {
            if(maximum<PrefixBytes)throw new ArgumentException("Недостаточно памяти библиотеки MM20.");
            var bytes=new List<byte>(PrefixBytes);for(int i=0;i<PrefixBytes;i++)bytes.Add(0);
            for(int i=64;i<144;i++)bytes[i]=255;
            var offsets=new Dictionary<string,uint>();
            for(int id=0;id<Slots;id++){
                byte[] body=bodies[id];if(body==null)continue;
                ValidateBody(body);string identity=Convert.ToBase64String(body);uint offset;
                if(!offsets.TryGetValue(identity,out offset)){
                    offset=(uint)bytes.Count;if((ulong)offset+(uint)body.Length>maximum)throw new ArgumentException("Недостаточно общей памяти библиотеки MM20.");
                    offsets.Add(identity,offset);bytes.AddRange(body);
                }
                for(int n=0;n<4;n++)bytes[64+4*id+n]=(byte)(offset>>(8*n));
                var binding=bindings[id];if(binding==null)continue;
                binding=CheckedBinding(binding);CheckConflicts(id,binding);int at=144+16*id;
                bytes[at]=(byte)(1|(binding.fn?2:0));bytes[at+1]=binding.mode;bytes[at+2]=binding.repeat;
                foreach(int key in binding.keys)bytes[at+4+key/8]|=(byte)(1<<(key%8));
            }
            byte[] data=bytes.ToArray();Wire.Put(data,0,Magic);data[4]=1;data[5]=Slots;data[6]=(byte)keyCount;data[7]=16;
            Wire.Put(data,8,mapId);Wire.Put(data,12,(uint)data.Length);Wire.Put(data,16,HeaderBytes);Wire.Put(data,20,DurationLimitMs);
            Wire.Put(data,24,80);Wire.Put(data,28,320);return data;
        }
    }
}
