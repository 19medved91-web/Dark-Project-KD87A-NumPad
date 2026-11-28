using System;
using System.IO;
using System.Text;
using System.Threading;
namespace MedvedControl.Firmware
{
    internal enum NumPadModel { GAM=0,GMS=1 }
    internal static class NumImageModel
    {
        internal static void ValidateGam(byte[] bytes)
        {
            int gam=0;
            for(int at=0;at<=bytes.Length-18;at++)if(bytes[at]==18&&bytes[at+1]==1&&bytes[at+8]==0x45&&bytes[at+9]==12&&bytes[at+11]==0x80){
                if(bytes[at+10]==6)throw new InvalidDataException("Образ GMS нельзя устанавливать на GAM.");
                if(bytes[at+10]==7)gam++;
            }
            if(gam!=1)throw new InvalidDataException("USB-модель GAM не подтверждена в выбранном образе.");
        }
    }
    internal static class GmsImageProof
    {
        private static readonly System.Text.RegularExpressions.Regex IdentityPattern=new System.Text.RegularExpressions.Regex(
            @"^GMS (stable|beta) (0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:\.(0|[1-9][0-9]*))?\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        internal static bool TryIdentity(string text,ushort revision,out string version)
        {
            version=null;if(text==null)return false;var match=IdentityPattern.Match(text);int major,minor,patch=0;
            if(!match.Success||!Int32.TryParse(match.Groups[2].Value,out major)||major>9||!Int32.TryParse(match.Groups[3].Value,out minor)||minor>9||
                match.Groups[1].Value=="beta"&&!match.Groups[4].Success||
                match.Groups[4].Success&&(!Int32.TryParse(match.Groups[4].Value,out patch)||patch>99))return false;
            int bcd=(major<<12)|(minor<<8)|((patch/10)<<4)|(patch%10);if(bcd!=revision)return false;version=text;return true;
        }
        private static string DescriptorIdentity(byte[] bytes,out int count)
        {
            count=0;string found=null;
            for(int at=0;at<=bytes.Length-4;at++){
                int size=bytes[at];if(bytes[at+1]!=3||size<4||(size&1)!=0||at>bytes.Length-size)continue;
                string text=Encoding.Unicode.GetString(bytes,at+2,size-2);
                if(text.StartsWith("GMS stable ",StringComparison.Ordinal)||
                    text.StartsWith("GMS beta ",StringComparison.Ordinal)){count++;found=text;}
            }
            return found;
        }
        internal static bool IdentityString(byte[] bytes){int count;DescriptorIdentity(bytes,out count);return count!=0;}
        internal static string Version(byte[] bytes)
        {
            int strings;string identity=DescriptorIdentity(bytes,out strings);int found=0;ushort revision=0;
            for(int at=0;at<=bytes.Length-18;at++)if(bytes[at]==18&&bytes[at+1]==1&&bytes[at+8]==0x45&&bytes[at+9]==12&&bytes[at+10]==6&&bytes[at+11]==0x80){found++;revision=(ushort)(bytes[at+12]|bytes[at+13]<<8);}
            string version;return strings==1&&found==1&&TryIdentity(identity,revision,out version)?version:null;
        }
        internal static void Validate(byte[] bytes,bool empty)
        {
            if(bytes==null||bytes.Length!=65536)throw new InvalidDataException("Образ GMS должен содержать 65536 байт.");
            uint sp=NumFirmwareImage.U32(bytes,0),reset=NumFirmwareImage.U32(bytes,4);
            if(sp<=0x20000000u||sp>0x20002000u||(sp&7)!=0||reset<193u||reset>=65536u||(reset&1)==0)
                throw new InvalidDataException("Неверные векторы образа GMS.");
            if(Version(bytes)==null||NumFirmwareImage.U32(bytes,65532)!=0xaaaa5555u)
                throw new InvalidDataException("Не подтверждены модель GMS и версия её образа.");
            for(int at=0;at<=bytes.Length-18;at++)if(bytes[at]==18&&bytes[at+1]==1&&bytes[at+8]==0x45&&bytes[at+9]==12&&bytes[at+10]==6&&bytes[at+11]==0x80&&bytes[at+7]!=64)
                throw new InvalidDataException("Неверный размер EP0 в образе GMS.");
            if(empty)NumPreservedRgb.CheckTarget(bytes,0);else NumPreservedRgb.CheckMarker(bytes,NumPreservedRgb.MarkerAddress);
            if(NumFirmwareImage.U32(bytes,NumPreservedRgb.MarkerAddress+12)!=3u||NumFirmwareImage.U32(bytes,NumPreservedRgb.MarkerAddress+52)!=3u)
                throw new InvalidDataException("Неверная разметка настроек GMS.");
        }
    }
    internal sealed partial class NumRomWorker
    {
        private static int selectedModel;
        internal static NumPadModel SelectedModel {get{return (NumPadModel)Volatile.Read(ref selectedModel);}set{if(value!=NumPadModel.GAM&&value!=NumPadModel.GMS)throw new ArgumentException();Volatile.Write(ref selectedModel,(int)value);}}
        internal NumPadModel Model {get;private set;}
        internal NumRomWorker():this(SelectedModel){}
        internal NumRomWorker(NumPadModel model){Model=model;}
        private System.Collections.Generic.List<Endpoint> Capture(CancellationToken token,bool romOnly=false,Endpoint owned=null,Action retired=null)
        {return CaptureModel(token,romOnly,owned,retired,Model);}
        private Target Select(System.Collections.Generic.List<Endpoint> rows,Endpoint expected)
        {return SelectModel(rows,expected,Model);}
    }
}
