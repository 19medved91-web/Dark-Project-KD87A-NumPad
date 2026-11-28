using System;

namespace MedvedControl.Firmware
{
    internal enum KdFirmwareOperation { Clean,Program,Update,CleanBootstrap }
    // Immutable plan only. It cannot select a USB endpoint or authorize I/O.
    // Update needs independently confirmed installed board/layout metadata;
    // a selected file or VID/PID does not supply that confirmation.
    internal sealed class KdFirmwarePlan
    {
        internal const ushort CleanupRevision=0x99;
        internal const ushort GmsCleanupRevision=0x0122;
        internal const string GamCleanupSha256="7bfcf090be30dcc70178a2ff72280710163c0d0d197aa4e6e0ebcd0d812ccb32";
        internal const string GmsCleanupSha256="a1d9a16a0fd09490b335402c445cccae5d4aea65cdae5674d00da1f673bfce98";
        internal readonly KdFirmwareOperation Operation;
        internal readonly KdFirmwareImage Image;
        internal readonly int ErasePageCount;
        private readonly int[] codeRunStarts,codeRunCounts;
        internal bool SparseCleanup {get{return Operation==KdFirmwareOperation.CleanBootstrap;}}
        internal int CodeRunCount {get{return codeRunStarts.Length;}}
        internal bool PreservesProfiles {get{return Image!=null&&ErasePageCount==KdRomProtocol.CodePages;}}
        internal int CodeBlocks {get{return Image==null?0:KdFirmwareImage.CodeBytes/64;}}

        private KdFirmwarePlan(KdFirmwareOperation operation,KdFirmwareImage image,int pages)
        {
            Operation=operation;Image=image;ErasePageCount=pages;
            if(image==null){codeRunStarts=codeRunCounts=new int[0];return;}
            if(operation!=KdFirmwareOperation.CleanBootstrap){
                codeRunStarts=new[]{0};codeRunCounts=new[]{CodeBlocks};return;
            }
            // Only the cleanup service follows a complete USER erase. FF
            // blocks in its image are already present; ordinary Program and
            // Update retain their original single continuous transfer.
            if(pages!=KdRomProtocol.UserPages)throw new InvalidOperationException("Sparse cleanup requires a complete USER erase.");
            var starts=new System.Collections.Generic.List<int>();var counts=new System.Collections.Generic.List<int>();
            int first=-1,last=-1;
            for(int i=0;i<CodeBlocks;i++){
                byte[] bytes=image.CodeChunk(i*64,64);bool blank=true;
                for(int j=0;j<bytes.Length;j++)if(bytes[j]!=0xff){blank=false;break;}
                if(blank)continue;
                // Every extra run requires two command/receipt pairs. Send
                // short FF gaps instead; keep long erased ranges untouched.
                if(first>=0&&i-last>5){starts.Add(first);counts.Add(last-first+1);first=-1;}
                if(first<0)first=i;
                last=i;
            }
            if(first>=0){starts.Add(first);counts.Add(last-first+1);}
            if(starts.Count==0)throw new InvalidOperationException("Cleanup service contains no code.");
            codeRunStarts=starts.ToArray();codeRunCounts=counts.ToArray();
        }
        internal int CodeRunStart(int index){return codeRunStarts[index];}
        internal int CodeRunBlocks(int index){return codeRunCounts[index];}
        internal static KdFirmwarePlan Clean()
        {return new KdFirmwarePlan(KdFirmwareOperation.Clean,null,KdRomProtocol.UserPages);}
        private static bool IsCleanupImage(KdFirmwareImage image)
        {
            // The main GMS image shares 0.0.122 with its cleaner. Only these
            // exact service bytes, without external resources, can bootstrap.
            return image!=null&&!image.HasDisplayResources&&!image.HasGraphics&&
                ((image.StockBetaRevision==CleanupRevision&&image.Sha256==GamCleanupSha256)||
                 (image.StockBetaRevision==GmsCleanupRevision&&image.Sha256==GmsCleanupSha256));
        }
        internal static KdFirmwarePlan Program(KdFirmwareImage image)
        {
            if(image==null)throw new ArgumentNullException("image");
            if(IsCleanupImage(image)||(image.StockBetaRevision==CleanupRevision&&!image.HasDisplayResources))
                throw new InvalidOperationException("Служебный образ используется кнопкой «Полностью очистить».");
            // A new installation replaces all internal USER pages, including
            // legacy bytes at the new boot/profile addresses. Only Update may
            // retain compatible internal settings. External SPI is separate.
            return new KdFirmwarePlan(KdFirmwareOperation.Program,image,KdRomProtocol.UserPages);
        }
        internal static KdFirmwarePlan CleanBootstrap(KdFirmwareImage image)
        {
            if(!IsCleanupImage(image))
                throw new ArgumentException("Неверный служебный образ очистки KD.");
            return new KdFirmwarePlan(KdFirmwareOperation.CleanBootstrap,image,KdRomProtocol.UserPages);
        }
        internal static KdFirmwarePlan Update(KdFirmwareImage image,uint installedBoard,uint installedLayout)
        {
            if(image==null)throw new ArgumentNullException("image");
            if(image.IsStockBeta)throw new InvalidOperationException("Для стоковой ветки KD доступна только операция «Прошить».");
            if(installedBoard!=KdFirmwareImage.BoardId||installedLayout!=KdFirmwareImage.LayoutId)
                throw new InvalidOperationException("Для обновления требуется подтверждённая совместимая разметка KD.");
            return new KdFirmwarePlan(KdFirmwareOperation.Update,image,KdRomProtocol.CodePages);
        }
        internal byte[] EraseReport(){return KdRomProtocol.EraseUserRange(0,ErasePageCount);}
        internal bool ErasesPage(int page){return KdRomProtocol.EraseTouchesPage(0,ErasePageCount,page);}
        internal byte[] BeginCode()
        {RequireImage();return KdRomProtocol.BeginCode();}
        internal byte[] BeginCodeRun(int index)
        {RequireImage();return KdRomProtocol.BeginCodeRange(CodeRunStart(index),CodeRunBlocks(index));}
        internal byte[] CodeBlock(int index)
        {RequireImage();return KdRomProtocol.CodeBlock(Image,index);}
        internal byte[] BeginMarker()
        {RequireImage();return KdRomProtocol.BeginMarker();}
        internal byte[] MarkerBlock()
        {RequireImage();return KdRomProtocol.MarkerBlock();}
        private void RequireImage()
        {if(Image==null)throw new InvalidOperationException("Полная очистка не записывает образ и не возвращает USER.");}
    }
}
