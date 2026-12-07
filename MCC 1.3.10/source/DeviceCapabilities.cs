using System;
namespace MedvedControl.EventProtocol
{
    // Wire metadata is per endpoint. No MCU, SRAM, LED map or macro capacity is inferred from KD.
    internal sealed class DeviceCapabilities
    {
        internal byte Target,ProfileSchema,FnSchema,MacroSchema,KeyAddressSchema,RgbAddressSchema,Profiles;
        internal ushort RgbSlots,KeySlots,MaxProfileBytes,MaxFnBytes;
        internal uint Effects,MaxMacroBytes,Features,BoardMapId;
        private static ushort U16(byte[] b,int at){return (ushort)(b[at]|b[at+1]<<8);}
        internal static bool TryRead(byte[] request,byte[] response,out DeviceCapabilities value)
        {
            value=null;
            if(!Wire.Valid(request)||request[5]!=10||request[7]!=0||request[6]<1||request[6]>2||Wire.U32(request,24)!=0)return false;
            if(Wire.U32(request,8)==0||Wire.U64(request,12)==0||Wire.U32(request,20)==0)return false;
            if(!Wire.Valid(response)||response[5]!=138||response[7]!=32||response[28]!=0||response[29]!=1)return false;
            if(response[6]!=request[6]||Wire.U32(response,8)!=Wire.U32(request,8)||Wire.U64(response,12)!=Wire.U64(request,12)||Wire.U32(response,20)!=Wire.U32(request,20)||Wire.U32(response,24)!=0)return false;
            value=new DeviceCapabilities{Target=response[6],ProfileSchema=response[30],FnSchema=response[31],MacroSchema=response[32],KeyAddressSchema=response[33],RgbAddressSchema=response[34],Profiles=response[35],RgbSlots=U16(response,36),KeySlots=U16(response,38),Effects=Wire.U32(response,40),MaxProfileBytes=U16(response,44),MaxFnBytes=U16(response,46),MaxMacroBytes=Wire.U32(response,48),Features=Wire.U32(response,52),BoardMapId=Wire.U32(response,56)};
            return true;
        }
        internal bool KnownRgbLayout(uint registeredMapId)
        {
            return registeredMapId!=0&&registeredMapId==BoardMapId&&ProfileSchema==2&&RgbAddressSchema==1&&Profiles>=ProfilePolicy.Count&&RgbSlots>0&&RgbSlots<=102&&MaxProfileBytes>=8+RgbSlots*24&&(Features&3)==3;
        }
        internal bool DirectMacroKeys { get { return MacroSchema==3&&KeyAddressSchema==1&&KeySlots>0&&KeySlots<=102&&Profiles==ProfilePolicy.Count&&(Features&8)!=0; } }
        internal bool DeferredSave { get { return (Features&14336u)==14336u; } }
        internal bool PersistentRgb { get { return (Features&4096u)!=0; } }
        internal bool ProfileControls { get { return Target==1&&(Features&0x10000u)!=0&&Profiles==3&&ProfileSchema==2; } }
        internal bool DisplayResources {get{return Target==1&&(Features&0x40000u)!=0;}}
        internal bool StoreTheme {get{return Target==1&&(Features&0x100000u)!=0;}}
        internal bool StoreThemeRecovery {get{return StoreTheme&&(Features&0x200000u)!=0;}}
        internal bool FastThemeUpload {get{return StoreTheme&&(Features&0x18000000u)==0x18000000u;}}
        internal bool CompressedThemeUpload {get{return FastThemeUpload&&(Features&0x02000000u)!=0;}}
        internal bool ExactThemeCommandReplay {get{return FastThemeUpload&&(Features&0x01000000u)!=0;}}
        internal bool AnimatedStoreTheme {get{return StoreTheme&&(Features&0x40000000u)!=0;}}
        internal bool ExpandedStoreTheme {get{return AnimatedStoreTheme&&(Features&0x80000000u)!=0;}}
        internal bool ProfileDmaTheme {get{return ExpandedStoreTheme&&(Features&0x04000000u)!=0;}}
        internal bool NativeProfileDmaTheme {get{return ExpandedStoreTheme&&(Features&0x00080000u)!=0;}}
        internal bool WholeEventDmaTheme {get{return NativeProfileDmaTheme&&(Features&0x00800000u)!=0;}}
        internal bool DictionaryFrameTheme {get{return WholeEventDmaTheme&&(Features&0x00020000u)!=0;}}
        internal bool KeyIndicators {get{return Target==1&&(Features&0x400000u)!=0;}}
        internal bool ReactivePatterns {get{return Target==1&&(Features&0x20u)!=0;}}
        internal bool NumPresence { get { return (Features&16384u)!=0; } }
    }
    internal static class RgbCommitReceipt
    {
        internal static bool Valid(byte[] packet,byte profile,uint revision,uint crc,bool durable)
        {
            return packet!=null&&Wire.Valid(packet)&&packet[5]==132&&packet[28]==0&&packet[7]==12&&packet[29]==profile&&revision!=uint.MaxValue&&
                Wire.U32(packet,30)==revision+1&&Wire.U32(packet,34)==crc&&packet[38]==1&&packet[39]==(durable?1:0);
        }
    }

}
