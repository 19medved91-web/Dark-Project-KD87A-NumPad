using System;
using System.IO;
namespace MedvedControl.EventProtocol
{
    internal static partial class KdKeyMap
    {
        internal static byte[] NormalDefaults(){return (byte[])Lookup.Clone();}
    }
    internal static class RemapConsumerTargets
    {
        internal static bool Contains(byte code)
        {
            return (code>=0xa0&&code<=0xad)||(code>=0xf0&&code<=0xf3);
        }
    }
    internal sealed class KdKeyRemapState
    {
        public bool Supported {get;internal set;}
        public bool ExtendedTargets {get;internal set;}
        public string Epoch {get;internal set;}
        public uint Revision {get;internal set;}
        public byte[] Map {get;internal set;}
        public byte[] DefaultMap {get{return KdKeyMap.NormalDefaults();}}
        public string Message {get;internal set;}
        internal static bool Editable(int slot){return slot>=0&&slot<88&&slot!=6&&slot!=10&&slot!=65&&slot!=69;}
        internal static bool Target(byte code,bool extended)
        {
            return (code>=4&&code<=0x65)||(code>=0xe0&&code<=0xe7)||(extended&&RemapConsumerTargets.Contains(code));
        }
        internal static void Validate(byte[] map,bool extended)
        {
            byte[] defaults=KdKeyMap.NormalDefaults();
            if(map==null||map.Length!=defaults.Length)throw new InvalidDataException("Нужны назначения всех адресов KD87A.");
            for(int i=0;i<map.Length;i++)if(Editable(i)?!Target(map[i],extended):map[i]!=defaults[i])
                throw new InvalidDataException("Недопустимое назначение или изменение физической Fn KD87A.");
        }
        internal static byte[] Object(byte[] map,bool extended)
        {
            Validate(map,extended);
            var data=new byte[96];data[0]=(byte)(extended?2:1);data[2]=88;Wire.Put(data,4,KdKeyMap.Id);
            Array.Copy(map,0,data,8,88);return data;
        }
        internal static byte[] Decode(byte[] data,out bool extended)
        {
            if(data==null||data.Length!=96||(data[0]!=1&&data[0]!=2)||data[1]!=0||data[2]!=88||data[3]!=0||Wire.U32(data,4)!=KdKeyMap.Id)
                throw new InvalidDataException("KD87A вернула неизвестный формат назначений.");
            extended=data[0]==2;
            var map=new byte[88];Array.Copy(data,8,map,0,88);Validate(map,extended);return map;
        }
        internal static bool Same(byte[] first,byte[] second)
        {if(first==null||second==null||first.Length!=second.Length)return false;for(int i=0;i<first.Length;i++)if(first[i]!=second[i])return false;return true;}
    }
    internal sealed class KdRemapReply
    {
        internal byte[] Packet;
        internal string Error;
        internal bool GameReceiptLost;
    }
    internal sealed partial class EventController
    {
        private sealed class KeyRemapWork
        {internal uint Transaction;internal Action<KdRemapReply> Reply;}
        private sealed partial class Link {internal KeyRemapWork KeyRemap;}
        internal string KeyRemapEpoch(string id)
        {Link l;return links.TryGetValue(id,out l)&&l.Known?l.Boot.ToString("x16")+":"+l.Generation.ToString("x8"):null;}
        internal bool CanConfirmKeyRemapSave(string id,uint connection)
        {
            Link l;return links.TryGetValue(id,out l)&&l.Connection==connection&&l.Known&&l.StockTransport&&
                l.Target==1&&l.ProfileStreamReady&&l.ProfileStreamError==null;
        }
        internal bool BeginKeyRemap(string id,uint connection)
        {
            Link l;
            if(stopped||kdFirmwareMaintenance||!links.TryGetValue(id,out l)||l.Connection!=connection||!l.Known||
                !l.StockTransport||l.Target!=1||l.Capabilities==null||l.Error!=null||l.KeyRemap!=null||
                l.Waiting!=null||l.BootMode!=0||l.Orphan!=0||l.Blob!=null||l.FnActive||l.MacroActive!=null||
                l.FirmwareRead!=null||l.AssetClear!=null||l.Media!=null||l.DisplayResources!=null||l.Transaction==uint.MaxValue)return false;
            l.KeyRemap=new KeyRemapWork{Transaction=++l.Transaction};return true;
        }
        internal bool KeyRemapRequest(string id,uint connection,byte operation,byte[] body,Action<KdRemapReply> reply)
        {
            Link l;
            if(stopped||!links.TryGetValue(id,out l)||l.Connection!=connection||l.KeyRemap==null||l.KeyRemap.Reply!=null||
                l.Waiting!=null||body==null||reply==null)return false;
            // Scalar system controls share the existing exclusive control lease;
            // operation41 never begins, writes or commits a remapping object.
            bool valid=operation==CalculatorProtocol.Operation?body.Length==8&&CalculatorProtocol.ValidRequest(body,0):
                operation==GameUploadProtocol.Operation?GameUploadProtocol.ValidRequest(body,0,body.Length):
                operation==43?Macro20Client.ValidRequest(body):operation==41?body.Length==4&&body[0]==1&&body[1]<=2&&
                (body[1]==1?body[2]<=1:body[2]==0)&&(body[1]==2?body[3]<=1:body[3]==0):
                operation==11?body.Length==4&&Wire.U32(body,0)==0x103:
                operation==16?body.Length==20&&Wire.U32(body,0)==0x103&&Wire.U32(body,4)==KdKeyMap.Id&&Wire.U32(body,8)==96:
                operation==17?body.Length>=5&&body.Length<=32&&Wire.U32(body,0)<96&&body.Length-4<=96-Wire.U32(body,0):
                operation==19?body.Length==8&&Wire.U32(body,0)==0x103&&Wire.U32(body,4)<96:
                (operation==18||operation==20)&&body.Length==0;
            if(!valid)return false;
            l.KeyRemap.Reply=reply;
            Send(id,l,operation,operation==11||operation==19||operation==41||operation==43||
                operation==CalculatorProtocol.Operation||operation==GameUploadProtocol.Operation?0:l.KeyRemap.Transaction,body);return true;
        }
        internal void EndKeyRemap(string id,uint connection)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection||l.KeyRemap==null||l.Waiting!=null||l.KeyRemap.Reply!=null)return;
            l.KeyRemap=null;if(l.Known&&l.Error==null)Next(id,l);
        }
        private static void CancelKeyRemap(Link l,string reason)
        {
            var work=l.KeyRemap;l.KeyRemap=null;
            if(work!=null&&work.Reply!=null)work.Reply(new KdRemapReply{Error=reason});
        }
        private static bool FailKeyRemap(Link l,string reason,bool gameReceiptLost=false)
        {
            if(l.KeyRemap==null||l.KeyRemap.Reply==null)return false;
            l.Waiting=null;l.SavePending=false;l.SaveCompletion=null;l.SaveFeatureCompletion=null;
            var reply=l.KeyRemap.Reply;l.KeyRemap.Reply=null;
            reply(new KdRemapReply{Error=reason,GameReceiptLost=gameReceiptLost});return true;
        }
        internal void KeyRemapTimedOut(string id,uint connection)
        {Link l;if(links.TryGetValue(id,out l)&&l.Connection==connection)FailKeyRemap(l,"KD87A не подтвердила настройку клавиш вовремя.");}
        internal bool IsCurrentQuietControlReply(string id,uint connection,uint sequence,HidFeatureResult result)
        {
            Link l;
            if(stopped||result==null||result.Error!=null||!links.TryGetValue(id,out l)||l.Connection!=connection||
                !l.Known||l.Error!=null||l.KeyRemap==null||l.KeyRemap.Reply==null||l.Waiting==null||
                l.SavePending||l.SaveCompletion!=null||l.SaveFeatureCompletion!=null||
                Wire.U32(l.Waiting,8)!=sequence)return false;
            if(!Macro20Client.ValidPacketRequest(l.Waiting)&&!CalculatorProtocol.ValidPacketRequest(l.Waiting)&&!GameUploadProtocol.ValidPacketRequest(l.Waiting))
                return false;
            byte[] packet=result.Packet;
            return packet!=null&&packet.Length==64&&Wire.Valid(packet)&&packet[5]==(l.Waiting[5]|128)&&packet[6]==1&&
                packet[7]>=1&&packet[7]<=32&&packet[28]!=10&&Wire.U32(packet,8)==sequence&&Wire.U32(packet,24)==0&&
                Wire.U64(packet,12)==Wire.U64(l.Waiting,12)&&Wire.U32(packet,20)==Wire.U32(l.Waiting,20)&&
                Wire.U64(packet,12)==l.Boot&&Wire.U32(packet,20)==l.Generation;
        }
        private static bool ReplyKeyRemap(Link l,byte[] request,byte[] packet)
        {
            bool system=request[5]==41&&request[7]==4&&request[28]==1||
                request[5]==43&&Macro20Client.ValidPacketRequest(request)||CalculatorProtocol.ValidPacketRequest(request)||GameUploadProtocol.ValidPacketRequest(request);
            if(l.KeyRemap==null||l.KeyRemap.Reply==null||!system&&request[5]!=11&&(request[5]<16||request[5]>20))return false;
            l.Waiting=null;var reply=l.KeyRemap.Reply;l.KeyRemap.Reply=null;
            reply(new KdRemapReply{Packet=(byte[])packet.Clone()});return true;
        }
    }
}
