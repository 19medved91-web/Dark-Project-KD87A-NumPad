using System;
using System.IO;

namespace MedvedControl.Firmware
{
    // Codec for the captured SONiX ROM, not the old USER-firmware ISP dialect.
    // Pure byte operations: endpoint selection and write authorization are external.
    internal static class KdRomProtocol
    {
        internal const int ReportBytes=65, BlockBytes=64, PageBytes=1024, UserPages=256;
        internal const int CodePages=KdFirmwareImage.CodeBytes/PageBytes, MarkerPage=255, MarkerAddress=0x3fffc;
        internal const byte VersionCommand=1, EraseCommand=4, ProgramCommand=5,
            ChecksumCommand=6, ReturnCommand=7;

        private static void Put32(byte[] b,int p,uint value)
        {for(int i=0;i<4;i++)b[p+i]=(byte)(value>>(i*8));}
        private static uint Get32(byte[] b,int p)
        {return (uint)b[p]|((uint)b[p+1]<<8)|((uint)b[p+2]<<16)|((uint)b[p+3]<<24);}
        private static byte[] Command(byte command)
        {
            var b=new byte[ReportBytes];b[1]=command;b[2]=0xaa;b[3]=0x55;return b;
        }
        internal static byte[] Version(){return Command(VersionCommand);}
        internal static byte[] LegacyHandoff()
        {
            var b=new byte[ReportBytes];
            Buffer.BlockCopy(new byte[]{0xaa,0x42,0x89,0x5a,0xff,0x71,0x62,0xcc},0,b,1,8);return b;
        }
        internal static bool FreshRomReply(byte[] b)
        {
            if(b==null||b.Length!=ReportBytes)return false;
            // Captured ROM startup clears its reply cells before accepting data.
            // Only sixteen payload bytes are defined by GET_FEATURE.
            for(int i=0;i<=16;i++)if(b[i]!=0)return false;
            return true;
        }
        internal static bool MatchesLegacyCollection(string path,ushort vid,ushort pid,ushort page,ushort usage,ushort feature)
        {
            return path!=null&&path.IndexOf("&mi_03",StringComparison.OrdinalIgnoreCase)>=0&&
                vid==0x0c45&&pid==0x8009&&page==0xff13&&usage==1&&feature==ReportBytes;
        }
        internal static byte[] Checksum(){return Command(ChecksumCommand);}
        // No ACK is expected for RETURN: the ROM disconnects and resets.
        internal static byte[] ReturnUser(){return Command(ReturnCommand);}

        internal static byte[] EraseUserRange(int firstPage,int pageCount)
        {
            if(firstPage<0||pageCount<1||firstPage>=UserPages||pageCount>UserPages-firstPage)
                throw new ArgumentOutOfRangeException();
            var b=Command(EraseCommand);
            Put32(b,5,(uint)(firstPage*PageBytes));Put32(b,9,(uint)pageCount);
            return b;
        }
        // ROM 0x1FFF098E..0994 always erases page255 before the requested range.
        // The planner must account for this even when the code range ends at222.
        internal static bool EraseTouchesPage(int firstPage,int pageCount,int page)
        {
            EraseUserRange(firstPage,pageCount);
            if(page<0||page>=UserPages)throw new ArgumentOutOfRangeException("page");
            return page==MarkerPage||(page>=firstPage&&page<firstPage+pageCount);
        }
        private static byte[] BeginProgram(int address,int blocks)
        {
            var b=Command(ProgramCommand);Put32(b,5,(uint)address);Put32(b,9,(uint)blocks);return b;
        }
        internal static byte[] BeginCode(){return BeginProgram(0,KdFirmwareImage.CodeBytes/BlockBytes);}
        internal static byte[] BeginCodeRange(int firstBlock,int blocks)
        {
            int total=KdFirmwareImage.CodeBytes/BlockBytes;
            if(firstBlock<0||blocks<1||firstBlock>=total||blocks>total-firstBlock)
                throw new ArgumentOutOfRangeException();
            // Captured ROM command5 at1FFF09B8 stores the supplied address
            // and block count;1FFF08B8 advances exactly64 bytes per report.
            return BeginProgram(firstBlock*BlockBytes,blocks);
        }
        internal static byte[] BeginMarker(){return BeginProgram(MarkerAddress-60,1);}
        internal static byte[] CodeBlock(KdFirmwareImage image,int index)
        {
            if(image==null)throw new ArgumentNullException("image");
            if(index<0||index>=KdFirmwareImage.CodeBytes/BlockBytes)throw new ArgumentOutOfRangeException("index");
            var b=new byte[ReportBytes];Buffer.BlockCopy(image.CodeChunk(index*BlockBytes,BlockBytes),0,b,1,BlockBytes);return b;
        }
        internal static byte[] MarkerBlock()
        {
            var b=new byte[ReportBytes];for(int i=1;i<ReportBytes;i++)b[i]=0xff;
            Put32(b,61,0xaaaa5555);return b;
        }
        internal static bool MatchesBootCollection(ushort vid,ushort pid,ushort usagePage,ushort usage,
            ushort inputBytes,ushort outputBytes,ushort featureBytes)
        {
            // 7120 is the other Code Option branch, not this 256KiB KD profile.
            return vid==0x0c45&&pid==0x7140&&usagePage==0xff13&&usage==1&&
                inputBytes==ReportBytes&&outputBytes==ReportBytes&&featureBytes==ReportBytes;
        }
        internal static void CheckAck(byte[] report,byte command)
        {
            if(command!=VersionCommand&&command!=EraseCommand&&command!=ProgramCommand&&command!=ChecksumCommand)
                throw new ArgumentOutOfRangeException("command");
            if(report==null||report.Length!=ReportBytes||report[0]!=0||
                Get32(report,1)!=(0x0055aa00u|command)||Get32(report,5)!=0xfafafafa)
                throw new InvalidDataException("Загрузчик не подтвердил команду.");
        }
        internal static uint VersionInfo(byte[] report)
        {
            CheckAck(report,VersionCommand);
            if(Get32(report,9)!=0x520)throw new InvalidDataException("Неподдерживаемая ветвь ROM KD.");
            // Opaque bytes from ROM address0x1FFF2000. Do not reinterpret these
            // as Code Option0x1FFF2C00 or authorize changing security/options.
            return Get32(report,13);
        }
        internal static ushort ReadChecksum(byte[] report,byte command)
        {
            if(command!=EraseCommand&&command!=ProgramCommand&&command!=ChecksumCommand)
                throw new ArgumentOutOfRangeException("command");
            CheckAck(report,command);
            uint value=Get32(report,9);
            if(value>ushort.MaxValue)throw new InvalidDataException("Неверная контрольная сумма ROM.");
            // A 16-bit sum is not readback/SHA-256 and never proves success alone.
            return (ushort)value;
        }
    }
}
