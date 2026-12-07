using System;
using System.IO;

namespace MedvedControl.EventProtocol
{
    internal static class CalculatorProtocol
    {
        internal const byte Operation=44;
        internal const byte Probe=0, Begin=1, Renew=2, Key=3, Exit=4, Activate=5, ExtendedProbe=6;
        internal const byte Closed=0, Holding=1, Ready=2, Active=3;
        internal const byte Decimal=11, MemoryClear=19, MemoryRecall=20, MemoryAdd=21, MemorySubtract=22;

        internal sealed class Reply
        {
            internal byte Phase;
            internal bool PhysicalFn;
            internal bool Busy;
        }

        internal static byte[] Request(byte action,uint token,byte key)
        {
            var body=new byte[8];
            body[0]=1;
            body[1]=action;
            body[2]=key;
            Wire.Put(body,4,token);
            return body;
        }

        internal static bool ValidRequest(byte[] body,int start)
        {
            if(body==null||body.Length<start+8||body[start]!=1||body[start+1]>ExtendedProbe||body[start+3]!=0)
                return false;
            byte action=body[start+1],key=body[start+2];
            uint token=Wire.U32(body,start+4);
            return (IsProbe(action)?token==0:token!=0)&&(action==Key?key>=1&&key<=MemorySubtract:key==0);
        }

        private static bool IsProbe(byte action){return action==Probe||action==ExtendedProbe;}

        internal static bool ValidPacketRequest(byte[] packet)
        {
            return packet!=null&&packet.Length==64&&packet[5]==Operation&&packet[7]==8&&
                Wire.U32(packet,24)==0&&ValidRequest(packet,28);
        }

        // Unsupported is distinct from a transient rejection or transport error.
        internal static Reply Read(byte[] packet,byte action,uint token)
        {
            if(packet==null||packet.Length!=64||packet[7]<1)
                throw new InvalidDataException("КД вернула неполный ответ калькулятора.");
            if(packet[7]==1&&IsProbe(action)&&(packet[28]==5||action==ExtendedProbe&&packet[28]==1))return null;
            if(packet[7]==1&&packet[28]==4&&action==Key)return new Reply{Busy=true};
            if(packet[28]!=0)
                throw new IOException("КД отклонила команду калькулятора ("+packet[28]+").");
            if(packet[7]!=8||packet[29]!=1||packet[30]>Active||packet[31]>1)
                throw new InvalidDataException("КД вернула неизвестный формат калькулятора.");
            byte phase=packet[30];
            uint actual=Wire.U32(packet,32);
            if((phase==Closed&&actual!=0)||(phase!=Closed&&(actual==0||!IsProbe(action)&&actual!=token)))
                throw new IOException("Сеанс калькулятора КД изменился.");
            return new Reply{Phase=phase,PhysicalFn=packet[31]!=0};
        }
    }
}
