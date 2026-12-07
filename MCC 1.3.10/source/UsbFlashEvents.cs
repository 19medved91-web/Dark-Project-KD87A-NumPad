using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    // Pure message/descriptor data. No OS calls, file access or device model.
    internal static class UsbFlashData
    {
        internal static bool VolumeMask(byte[] data,out uint mask)
        {
            mask=0;if(data==null||data.Length<18||data.Length>64)return false;
            uint size=Wire.U32(data,0);uint bits=Wire.U32(data,12);int flags=data[16]|data[17]<<8;
            if(size<18||size>data.Length||Wire.U32(data,4)!=2||Wire.U32(data,8)!=0||bits==0||(bits&0xfc000000u)!=0||(flags&~1)!=0)return false;
            mask=bits;return true;
        }
        internal static bool UsbRemovableDisk(uint driveType,byte[] descriptor,byte[] number,out uint device)
        {
            device=0;if(driveType!=2||descriptor==null||descriptor.Length<36||number==null||number.Length!=12)return false;
            uint size=Wire.U32(descriptor,4);
            if(Wire.U32(descriptor,0)<36||size<36||size>descriptor.Length||Wire.U32(descriptor,32)>size-36)return false;
            if(descriptor[8]!=0||descriptor[10]!=1||Wire.U32(descriptor,28)!=7||Wire.U32(number,0)!=7)return false;
            device=Wire.U32(number,4);return device!=uint.MaxValue;
        }
    }
    internal sealed class UsbFlashArrivals
    {
        private sealed class Volume { internal ulong Token;internal bool Known,Completed;internal uint Device; }
        private readonly Volume[] volumes=new Volume[26];private ulong next;
        private readonly Dictionary<uint,ulong> retired=new Dictionary<uint,ulong>();
        internal ulong Begin(int letter)
        {
            if(letter<0||letter>=26||volumes[letter]!=null||next==ulong.MaxValue)return 0;
            var v=new Volume{Token=++next};volumes[letter]=v;return v.Token;
        }
        internal bool Complete(int letter,ulong token,uint? device)
        {
            if(letter<0||letter>=26||token==0)return false;Volume v=volumes[letter];
            if(v==null||v.Token!=token||v.Completed)return false;
            v.Completed=true;if(!device.HasValue)return false;
            bool seen=false;foreach(Volume other in volumes)if(other!=null&&other.Known&&other.Device==device.Value)seen=true;
            ulong through;if(retired.TryGetValue(device.Value,out through)&&token<=through)seen=true;
            v.Known=true;v.Device=device.Value;return !seen;
        }
        internal bool Remove(int letter){
            if(letter<0||letter>=26)return false;Volume v=volumes[letter];volumes[letter]=null;
            if(v==null||!v.Known)return false;
            foreach(Volume other in volumes)if(other!=null&&other.Known&&other.Device==v.Device)return false;
            ulong through;if(retired.TryGetValue(v.Device,out through)&&v.Token<=through)return false;
            retired[v.Device]=next; // Older pending partitions cannot replay an already announced arrival.
            return true;
        }
        internal void Reset(){for(int i=0;i<26;i++)volumes[i]=null;retired.Clear();}
    }
}
