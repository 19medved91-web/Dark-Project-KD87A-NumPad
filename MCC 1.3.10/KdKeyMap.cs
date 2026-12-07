using System;
namespace MedvedControl.EventProtocol
{
    // Immutable registered key addresses; no LED indices or NUM assumptions.
    internal static partial class KdKeyMap
    {
        internal const uint Id=0x4b440002;
        // Confirmed physical keys, including replaceable PrintScreen; exclude Fn/mute/absent ISO positions.
        internal static bool MacroKey(int slot)
        {
            return slot>=0&&slot<Lookup.Length&&Lookup[slot]!=0x64&&Lookup[slot]!=0x32&&Lookup[slot]!=0&&Lookup[slot]!=0xaf&&Lookup[slot]!=0x98;
        }
        internal static bool ReservedFn(int key){return Lookup[key]==0x29||Lookup[key]==0x3a||Lookup[key]==0x4c||Lookup[key]==0xe3;}
        internal static FnBindingsPlan Decode(byte[] b)
        {
            bool[] assignable=new bool[Lookup.Length];ushort[] commands=new ushort[Lookup.Length];
            for(int i=0;i<Lookup.Length;i++){
                byte raw=Lookup[i];assignable[i]=raw!=0&&raw!=0xaf&&!ReservedFn(i);
            }
            if(b==null||b.Length!=8+2*Lookup.Length||b[0]!=1||b[1]!=0||b[2]!=Lookup.Length||b[3]!=0||Wire.U32(b,4)!=Id)throw new ArgumentException("Unregistered KD key object");
            for(int i=0;i<Lookup.Length;i++)commands[i]=(ushort)(b[8+2*i]|b[9+2*i]<<8);
            return new FnBindingsPlan(1,Id,assignable,commands);
        }
    }
}
