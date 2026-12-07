using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MedvedControl.Firmware
{
    internal static class FirmwareBcd
    {
        internal static string StableLabel(ushort revision)
        {
            string number=Number(revision);
            return number.Length==0?"":"stable "+number;
        }
        internal static string Number(ushort revision)
        {
            int major=revision>>12,minor=(revision>>8)&15,tens=(revision>>4)&15,ones=revision&15;
            if(major<1||major>9||minor>9||tens>9||ones>9)return "";
            int patch=tens*10+ones;
            return major+"."+minor+(patch==0?"":"."+patch);
        }
    }

    // Pure file boundary. This type cannot open a device, select a BOOT endpoint
    // or authorize erasing anything. NUM has no inferred KD memory layout.
    internal sealed class KdFirmwareImage
    {
        internal const int HeaderBytes=96;
        internal const int CodeBytes=0x37c00;
        internal const uint BoardId=0x4b440001;
        internal const uint LayoutId=4;
        internal const uint StockBetaLayoutId=5;
        internal const int GraphicsBytes=0xa2000;
        private const int StockDeviceDescriptor=HeaderBytes+0x7fec;
        private readonly byte[] code,graphics,displayResources;
        internal bool HasDisplayResources {get{return displayResources!=null;}}
        internal byte[] DisplayResourcesSnapshot(){return displayResources==null?null:(byte[])displayResources.Clone();}
        internal bool HasGraphics {get{return graphics!=null;}}
        internal bool IsStockBeta {get{return StockBetaRevision!=0;}}
        internal byte[] GraphicsSnapshot(){return graphics==null?null:(byte[])graphics.Clone();}
        internal readonly string Version;
        internal readonly string Sha256;
        internal readonly string CodeSha256;
        internal readonly string FileName;
        internal readonly ushort StockBetaRevision;

        internal string UsbProductName()
        {
            if(!IsStockBeta)return "";
            // In the supported stock-derived layout, both language entries for
            // iProduct reference the same USB string in MCU address space.
            const int productEntry=0x13258;
            uint size=U32(code,productEntry+4),address=U32(code,productEntry+8);
            if(U32(code,productEntry)!=0x00020003u || U32(code,productEntry+12)!=0x00020903u ||
                U32(code,productEntry+16)!=size || U32(code,productEntry+20)!=address ||
                size<4 || size>254 || (size&1)!=0 || address>(uint)code.Length-size)return "";
            int offset=(int)address;
            if(code[offset]!=size || code[offset+1]!=3)return "";
            return Encoding.Unicode.GetString(code,offset+2,(int)size-2);
        }

        private KdFirmwareImage(byte[] payload,byte[] artwork,string version,string hash,string codeHash,string name,ushort stockBetaRevision,byte[] resources)
        {code=payload;graphics=artwork;Version=version;Sha256=hash;CodeSha256=codeHash;FileName=name;StockBetaRevision=stockBetaRevision;displayResources=resources;}

        private static uint U32(byte[] b,int p)
        {return (uint)b[p]|((uint)b[p+1]<<8)|((uint)b[p+2]<<16)|((uint)b[p+3]<<24);}
        private static ushort U16(byte[] b,int p){return (ushort)(b[p]|b[p+1]<<8);}
        private static byte[] Hash(byte[] b,int offset,int count)
        {using(var hash=SHA256.Create())return hash.ComputeHash(b,offset,count);}
        private static bool Equal(byte[] hash,byte[] b,int offset)
        {int difference=0;for(int i=0;i<hash.Length;i++)difference|=hash[i]^b[offset+i];return difference==0;}
        private static string Hex(byte[] b){return BitConverter.ToString(b).Replace("-","").ToLowerInvariant();}

        internal static string StockBetaVersion(ushort revision)
        {
            string stable=FirmwareBcd.StableLabel(revision);
            if(stable.Length!=0)return stable;
            int tens=(revision>>4)&15,ones=revision&15;
            int patch=(revision>>8)*100+tens*10+ones;
            if(tens>9||ones>9||patch<1||patch>Byte.MaxValue)return "";
            return "beta_0.0."+patch;
        }

        private static ushort ValidateStockBeta(byte[] owned,uint reset)
        {
            if(U32(owned,HeaderBytes)!=0x20002e28||reset!=0x7f89)
                throw new InvalidDataException("Неверные векторы запуска стоковой KD.");
            int major=owned[24],minor=owned[25],patch=owned[26];
            bool stable=major>=1&&major<=9&&minor<=9&&patch<=99;
            if(!stable&&(major!=0||minor!=0||patch<1))
                throw new InvalidDataException("Неверная версия стоковой ветки KD.");
            int prefix=stable?(major<<12)|(minor<<8):(patch/100)<<8;
            ushort revision=(ushort)(prefix|((patch/10%10)<<4)|(patch%10));
            if(U32(owned,StockDeviceDescriptor)!=0x02000112||U32(owned,StockDeviceDescriptor+4)!=0x40000000||
                U32(owned,StockDeviceDescriptor+8)!=0x80090c45||U16(owned,StockDeviceDescriptor+12)!=revision||
                U32(owned,StockDeviceDescriptor+14)!=0x01000201)
                throw new InvalidDataException("Дескриптор USB не соответствует версии стоковой KD.");
            return revision;
        }

        internal static KdFirmwareImage Parse(byte[] bytes,string name)
        {
            if(bytes==null||bytes.Length<HeaderBytes+CodeBytes||bytes.Length>HeaderBytes+CodeBytes+GraphicsBytes)
                throw new InvalidDataException("Неверный размер образа KD.");
            // Clone first: no caller mutation can race validation or later use.
            byte[] owned=(byte[])bytes.Clone();
            ushort schema=U16(owned,8);
            if(Encoding.ASCII.GetString(owned,0,8)!="MDVKD001"||(schema!=1&&schema!=2&&schema!=3)||U16(owned,10)!=HeaderBytes)
                throw new InvalidDataException("Неизвестный формат образа MEDVED KD.");
            uint layout=U32(owned,20);
            bool stockBeta=layout==StockBetaLayoutId&&(schema==1||schema==3);
            if(U32(owned,12)!=BoardId||U32(owned,16)!=CodeBytes||(layout!=LayoutId&&!stockBeta))
                throw new InvalidDataException("Образ предназначен для другого устройства или другой карты памяти.");
            int graphicsBytes=schema==2?GraphicsBytes:0;
            uint resourceBytes=schema==3?U32(owned,28):0;
            if(schema==3&&(!stockBeta||resourceBytes<33||resourceBytes>4056))throw new InvalidDataException("Неверный размер ресурсов дисплея KD.");
            int externalBytes=schema==3?(int)resourceBytes:graphicsBytes;
            if(owned[27]!=(schema==3?2:schema==2?1:0)||U32(owned,28)!=(uint)externalBytes||owned.Length!=HeaderBytes+CodeBytes+externalBytes)
                throw new InvalidDataException("Неверные разделы образа KD.");
            if(!Equal(Hash(owned,0,64),owned,64)||!Equal(Hash(owned,HeaderBytes,CodeBytes+externalBytes),owned,32))
                throw new InvalidDataException("Контрольная сумма образа не совпадает.");
            byte[] artwork=null,resources=null;
            if(graphicsBytes!=0){
                int at=HeaderBytes+CodeBytes;
                if(Encoding.ASCII.GetString(owned,at,4)!="MGD1"||U16(owned,at+4)!=1||U16(owned,at+6)!=16||
                    U32(owned,at+8)!=0x1000000u||U32(owned,at+12)!=0x760000u||U32(owned,at+16)!=0x802000u||
                    U32(owned,at+20)!=32u||U32(owned,at+24)!=48u||U32(owned,at+28)!=1u)
                    throw new InvalidDataException("Внешняя графика не соответствует карте KD.");
                artwork=new byte[graphicsBytes];Buffer.BlockCopy(owned,at,artwork,0,graphicsBytes);
            }
            uint reset=U32(owned,HeaderBytes+4);
            ushort stockBetaRevision=stockBeta?ValidateStockBeta(owned,reset):(ushort)0;
            if(schema==3){
                int at=HeaderBytes+CodeBytes;
                if(U32(owned,at)!=0x31524c4du||U16(owned,at+4)!=1||U16(owned,at+6)!=32||U32(owned,at+8)!=BoardId||
                    U32(owned,at+12)!=stockBetaRevision||U32(owned,at+16)!=resourceBytes-32||U32(owned,at+24)!=0||U32(owned,at+28)!=0)
                    throw new InvalidDataException("Неверный заголовок ресурсов дисплея KD.");
                resources=new byte[(int)resourceBytes];Buffer.BlockCopy(owned,at,resources,0,resources.Length);
                byte[] data=new byte[resources.Length-32];Buffer.BlockCopy(resources,32,data,0,data.Length);
                if(MedvedControl.EventProtocol.Wire.Crc(data,data.Length)!=U32(resources,20))throw new InvalidDataException("Контрольная сумма ресурсов дисплея не совпадает.");
            }
            if(!stockBeta&&(U32(owned,HeaderBytes)!=0x20008000||reset<193||reset>=CodeBytes||(reset&1)==0))
                throw new InvalidDataException("Неверный вектор запуска KD.");
            byte[] payload=new byte[CodeBytes];Buffer.BlockCopy(owned,HeaderBytes,payload,0,CodeBytes);
            string version=stockBeta?StockBetaVersion(stockBetaRevision):owned[24]+"."+owned[25]+"."+owned[26];
            return new KdFirmwareImage(payload,artwork,version,
                Hex(Hash(owned,0,owned.Length)),Hex(Hash(payload,0,payload.Length)),Path.GetFileName(name??""),stockBetaRevision,resources);
        }

        internal static KdFirmwareImage Load(string path)
        {
            // A selection reads one bounded immutable snapshot; no AppData,
            // temporary extraction, external process or hardware access.
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(stream.Length<HeaderBytes+CodeBytes||stream.Length>HeaderBytes+CodeBytes+GraphicsBytes)throw new InvalidDataException("Неверный размер образа KD.");
                byte[] bytes=new byte[(int)stream.Length];int used=0;
                while(used<bytes.Length){int n=stream.Read(bytes,used,bytes.Length-used);if(n==0)throw new EndOfStreamException();used+=n;}
                if(stream.ReadByte()!=-1)throw new InvalidDataException("Размер образа изменился при чтении.");
                return ParseFull(bytes,path);
            }
        }

        internal static KdFirmwareImage ParseFull(byte[] bytes,string name)
        {
            var image=Parse(bytes,name);
            if(!image.HasGraphics&&!image.IsStockBeta)
                throw new InvalidDataException("Выбран образ без внешнего комплекта графики. Нужен полный образ KD.");
            return image;
        }

        internal byte[] CodeChunk(int offset,int count)
        {
            if(offset<0||count<1||count>64||offset>CodeBytes-count)throw new ArgumentOutOfRangeException();
            byte[] result=new byte[count];Buffer.BlockCopy(code,offset,result,0,count);return result;
        }
    }
}
