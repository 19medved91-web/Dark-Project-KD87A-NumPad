using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl.EventProtocol
{
    internal sealed partial class WindowsHidFeatureEndpoint
    {
        [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle file,uint code,IntPtr input,uint inputBytes,
            IntPtr output,uint outputBytes,IntPtr transferred,IntPtr overlapped);

        private const uint StockReportBytes=65, OverlappedIo=0x40000000;
        private const uint ThemeUploadMagic=0x3146544D;
        private const int ThemeUploadHeaderBytes=16,ThemeUploadDataBytes=HidFeatureWork.ThemeUploadFragmentBytes;
        private const uint SetFeatureControl=0x000b0191, GetFeatureControl=0x000b0192;
        private const int IoPending=997, StockTimeoutMs=5000, GeneralFailure=31;
        private const int ThemeFragmentAttempts=3;
        private SafeFileHandle stockFile;
        private IntPtr stockRequest;
        private bool stockTransport;
        private bool stockHelloConfirmed,stockCapabilitiesConfirmed;
        private bool stockRgb;
        private bool stockNumPresence;
        private bool stockFlashEvents,stockAssetClear;
        private bool stockLighting;
        private bool stockLevels,stockProfiles,stockResources,stockTheme,stockThemeRecovery,stockFastTheme,stockCompressedTheme,stockThemeReplay,stockIndicators;
        internal bool StockTransport { get { lock(nativeGate)return stockTransport; } }

        // Only this endpoint worker owns these resources. A context can span
        // a theme window or game upload, but no native request survives StockIo.
        private sealed class StockExchangeContext : IDisposable
        {
            internal readonly HidMetadataAccess.RuntimeLease Lease;
            internal readonly ManualResetEvent Signal;
            internal readonly IntPtr Request,Buffer;
            internal readonly byte[] Report;
            private readonly uint connection,generation;
            private readonly ulong epoch;
            internal bool Faulted;
            private bool disposed;
            internal SafeFileHandle File { get { return Lease.Handle; } }
            internal StockExchangeContext(HidMetadataAccess.RuntimeLease lease,HidFeatureWork work,byte[] raw)
            {
                Lease=lease;connection=work.Connection;epoch=Wire.U64(raw,12);generation=Wire.U32(raw,20);
                Signal=new ManualResetEvent(false);
                try {
                    Request=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WindowsHidEventReader.Overlapped)));
                    Buffer=Marshal.AllocHGlobal((int)StockReportBytes);
                    Report=new byte[StockReportBytes];
                } catch {
                    if(Buffer!=IntPtr.Zero)Marshal.FreeHGlobal(Buffer);
                    if(Request!=IntPtr.Zero)Marshal.FreeHGlobal(Request);
                    Signal.Dispose();throw;
                }
            }
            internal bool Matches(HidFeatureWork work,byte[] raw)
            {
                return !disposed&&!Faulted&&!File.IsClosed&&!File.IsInvalid&&
                    connection==work.Connection&&epoch==Wire.U64(raw,12)&&generation==Wire.U32(raw,20);
            }
            public void Dispose()
            {
                if(disposed)return;disposed=true;
                try {
                    Marshal.FreeHGlobal(Buffer);Marshal.FreeHGlobal(Request);Signal.Dispose();
                } finally { Lease.Dispose(); }
            }
        }
        private StockExchangeContext retainedExchange;
        private byte retainedOperation;
        private void ReleaseRetainedExchange()
        {
            // Worker-only: StockIo has drained before the context can close.
            StockExchangeContext old=retainedExchange;retainedExchange=null;
            if(old!=null)old.Dispose();
        }
        private StockExchangeContext AcquireStockExchange(HidFeatureWork work,byte[] raw,bool retain)
        {
            if(retainedExchange!=null)return retainedExchange;
            var lease=HidMetadataAccess.OpenRuntime(path,OverlappedIo,250);
            try {
                if(lease.Error!=0)throw new Win32Exception(lease.Error,"Open KD MEDVED collection (Win32 "+lease.Error+")");
                bool stock;
                // The endpoint path is immutable. Confirm its actual collection
                // once per held descriptor lifetime, not once per theme window.
                if(ReadTarget(lease.Handle,path,out stock)!=target||!stock)
                    throw new InvalidOperationException("KD MEDVED collection changed");
                var result=new StockExchangeContext(lease,work,raw);
                if(retain){retainedExchange=result;retainedOperation=raw[5];}
                return result;
            } catch { lease.Dispose();throw; }
        }
        private uint StockIo(StockExchangeContext io,string operation,int timeout,Func<IntPtr,bool> begin)
        {
            SafeFileHandle file=io.File;
            IntPtr request=io.Request;
            bool submitted=false;
            uint transferred;
            try
            {
                io.Signal.Reset();
                var native=new WindowsHidEventReader.Overlapped{Event=io.Signal.SafeWaitHandle.DangerousGetHandle()};
                Marshal.StructureToPtr(native,request,false);
                bool complete;
                lock(nativeGate)
                {
                    if(mailbox.Retired)throw new OperationCanceledException();
                    complete=begin(request);
                    int error=complete?0:Marshal.GetLastWin32Error();
                    if(!complete&&error!=IoPending)throw new Win32Exception(error,operation+" (Win32 "+error+")");
                    stockFile=file;stockRequest=request;submitted=true;
                }
                if(!complete&&!io.Signal.WaitOne(timeout))throw new TimeoutException(operation+" timed out");
                if(!WindowsHidEventReader.GetOverlappedResult(file,request,out transferred,false))throw NativeError(operation);
                submitted=false;
                return transferred;
            }
            catch { io.Faulted=true;throw; }
            finally
            {
                if(submitted){
                    WindowsHidEventReader.CancelIoEx(file,request);
                    // Drain failures/cancellation before reusing or freeing the
                    // event, OVERLAPPED, report buffer and file descriptor.
                    WindowsHidEventReader.GetOverlappedResult(file,request,out transferred,true);
                }
                lock(nativeGate){stockFile=null;stockRequest=IntPtr.Zero;}
            }
        }
        private static HidFeatureResult StockReply(HidFeatureWork work,IntPtr buffer)
        {
            if(Marshal.ReadByte(buffer)!=0)return work.MalformedReceipt("Unexpected stock HID report ID: "+Marshal.ReadByte(buffer)+" (expected 0)");
            byte[] packet=new byte[HidServiceContract.PacketBytes];
            Marshal.Copy(IntPtr.Add(buffer,1),packet,0,packet.Length);
            var result=work.Complete(packet);
            result.EmptyStockReport=result.RetryableFramingFailure && Array.TrueForAll(packet,b=>b==0);
            return result;
        }
        private HidFeatureResult ExchangeStock(HidFeatureWork work)
        {
            byte[] raw=work.Report;
            byte op=raw[5];
            bool rgb=(op>=2&&op<=7)||op==9;
            bool numPresence=op==28;
            bool flashEvent=op==25;
            bool assetClear=op==32;
            bool lighting=op==26||op==27;
            bool levels=op==36;
            bool profiles=op==37||op==38;bool resources=op==39;
            bool fnIntent=op==42;
            bool theme=op==HidServiceContract.StoreThemeOperation;
            bool indicators=op==HidServiceContract.KeyIndicatorsOperation;
            bool macro20=op==43;
            bool calculator=op==CalculatorProtocol.Operation;
            bool game=op==GameUploadProtocol.Operation;
            bool flashIdentity=op==EventController.KdFlashIdentityOperation;
            bool kdLayers=op==EventController.KdLayerOperation;
            bool wideGame=game&&raw[28]==GameUploadProtocol.PreparedSchema&&raw[29]!=GameUploadProtocol.TileSupport;
            bool retain=work.HasThemeWindow||wideGame;
            if(retainedExchange!=null&&(!retain||retainedOperation!=op||!retainedExchange.Matches(work,raw)))ReleaseRetainedExchange();
            if(op==1){stockHelloConfirmed=false;stockCapabilitiesConfirmed=false;stockRgb=false;stockNumPresence=false;stockFlashEvents=false;stockAssetClear=false;stockLighting=false;stockLevels=false;stockProfiles=false;stockResources=false;stockTheme=false;stockThemeRecovery=false;stockFastTheme=false;stockCompressedTheme=false;stockThemeReplay=false;stockIndicators=false;}
            if((op==10&&!stockHelloConfirmed)||(op!=1&&op!=10&&!stockCapabilitiesConfirmed))
            {
                ReleaseRetainedExchange();return work.Failed("KD не подтвердила текущий сеанс MVE2 HELLO/CAPABILITIES");
            }
            if((rgb&&!stockRgb)||(numPresence&&!stockNumPresence)||(flashEvent&&!stockFlashEvents)||(assetClear&&!stockAssetClear)||(lighting&&!stockLighting)||(levels&&!stockLevels)||(profiles&&!stockProfiles)||(fnIntent&&(!stockProfiles||raw[7]!=4||Wire.U32(raw,24)!=0||raw[28]!=1||raw[29]!=1||raw[30]!=0||raw[31]!=0))||(resources&&!stockResources)||(theme&&!stockTheme)||(indicators&&!stockIndicators)||(macro20&&!Macro20Client.ValidPacketRequest(raw))||
                (calculator&&!CalculatorProtocol.ValidPacketRequest(raw))||(game&&!GameUploadProtocol.ValidPacketRequest(raw))||
                (flashIdentity&&(raw[6]!=1||raw[7]!=0||Wire.U32(raw,24)!=0))||
                (kdLayers&&(!stockRgb||raw[6]!=1||Wire.U32(raw,24)!=0||!EventController.ValidKdLayerBody(raw,28,raw[7])))||
                (work.HasThemeWindow&&(!stockFastTheme||(raw[29]==HidFeatureWork.ThemeWindowCompressed&&!stockCompressedTheme)))||
                (!rgb&&!numPresence&&!flashEvent&&!assetClear&&!lighting&&!levels&&!profiles&&!fnIntent&&!resources&&!theme&&!indicators&&!macro20&&!calculator&&!game&&!flashIdentity&&!kdLayers&&op!=1&&op!=10&&op!=11&&(op<16||op>20)))
            {
                ReleaseRetainedExchange();return work.Failed("Unsupported KD operation");
            }
            StockExchangeContext io;
            try { io=AcquireStockExchange(work,raw,retain); }
            catch(Win32Exception ex) {
                int error=ex.NativeErrorCode;
                if((op!=1&&op!=10)||(error!=21&&error!=31&&error!=32&&error!=33&&error!=121&&error!=1167))throw;
                // Acquisition failed before the first SET. Only passive KD identification can restart.
                var failed=work.Failed(ex.Message);failed.KdHandshakeOpenFailed=true;return failed;
            }
            bool keep=false;
            try {
                HidFeatureResult result=ExchangeStockIo(work,raw,op,theme,assetClear,io);
                if(assetClear&&result.Error!=null&&!result.ReceiptUnavailable){
                    // Preserve even an invalid op32 receipt for the local error
                    // record; never interpret it as an authenticated report.
                    var received=new byte[StockReportBytes];Marshal.Copy(io.Buffer,received,0,received.Length);
                    result=new HidFeatureResult(result.Packet,result.Error,result.EarlierReply,
                        result.RetryableFramingFailure,result.ReceiptUnavailable,received);
                }
                byte[] packet=result.Error==null?result.Packet:null;
                keep=!io.Faulted&&!mailbox.Retired&&packet!=null&&(
                    work.HasThemeWindow&&(packet[28]==0||packet[28]==10)||
                    wideGame&&raw[29]!=GameUploadProtocol.Abort&&
                    packet[7]==(raw[29]==GameUploadProtocol.PrepareProgress?8:7)&&packet[28]==0&&packet[29]==GameUploadProtocol.PreparedSchema&&
                    (packet[30]==GameUploadProtocol.Busy||packet[30]==GameUploadProtocol.Receiving));
                return result;
            } finally {
                if(!keep){
                    if(Object.ReferenceEquals(retainedExchange,io))retainedExchange=null;
                    io.Dispose();
                }
            }
        }
        private HidFeatureResult ExchangeStockIo(HidFeatureWork work,byte[] raw,byte op,bool theme,bool assetClear,StockExchangeContext io)
        {
            SafeFileHandle file=io.File;
            IntPtr buffer=io.Buffer;
            byte[] report=io.Report;
            Array.Clear(report,0,report.Length);
            Func<IntPtr,bool> setFeature=request=>DeviceIoControl(file,SetFeatureControl,buffer,StockReportBytes,IntPtr.Zero,0,IntPtr.Zero,request);
            Stopwatch windowTimer=work.HasThemeWindow?Stopwatch.StartNew():null;
            if(work.HasThemeWindow){
                byte[] window=work.ThemeWindow;
                uint offset=Wire.U32(raw,32);
                Wire.Put(report,1,ThemeUploadMagic);
                Wire.Put(report,5,Wire.U32(raw,24));
                for(int sent=0;sent<window.Length;){
                    int fragmentBytes=Math.Min(ThemeUploadDataBytes,window.Length-sent);
                    Wire.Put(report,9,offset+(uint)sent);
                    Wire.Put(report,13,(uint)fragmentBytes);
                    Buffer.BlockCopy(window,sent,report,1+ThemeUploadHeaderBytes,fragmentBytes);
                    if(fragmentBytes<ThemeUploadDataBytes)
                        Array.Clear(report,1+ThemeUploadHeaderBytes+fragmentBytes,ThemeUploadDataBytes-fragmentBytes);
                    Marshal.Copy(report,0,buffer,report.Length);
                    // Flush still asks KD to verify the full window. It
                    // either commits all bytes or discards staging before NOR writes.
                    if(!TryStageThemeFragment(io,windowTimer,setFeature))break;
                    sent+=fragmentBytes;
                }
            }
            Buffer.BlockCopy(raw,0,report,1,raw.Length);
            Marshal.Copy(report,0,buffer,report.Length);
            bool allowReplay=theme&&work.HasThemeWindow&&stockThemeReplay;
            int nativeSetRetries=0;
            bool calculator=op==CalculatorProtocol.Operation;
            if(calculator)StockIo(io,"KD calculator SET_FEATURE",250,setFeature);
            else SetStockThemeCommand(io,windowTimer,setFeature,allowReplay,ref nativeSetRetries);
            // KD latches its phase while handling SET. GET and UI delivery may arrive later.
            long phaseTimestamp=op==EventController.KdLayerOperation&&(raw[28]==1||raw[28]==2)?Stopwatch.GetTimestamp():0;
            uint count;
            var receiptTimer=windowTimer??Stopwatch.StartNew();
            int readRetries=0;
            bool recoverGameReceipt=op==GameUploadProtocol.Operation;
            bool retryRgbGet=(op>=1&&op<=7)||op==10||op==26||op==27||
                (op>=36&&op<=38)||op==HidServiceContract.KeyIndicatorsOperation||op==42||
                (op==EventController.KdLayerOperation&&raw[28]==0);
            bool replayed=false;
            HidFeatureResult result;
            for(;;){
                Array.Clear(report,0,report.Length);
                Marshal.Copy(report,0,buffer,report.Length);
                try {
                    count=StockIo(io,"KD MEDVED GET_FEATURE",calculator?250:ThemeWindowSetTimeout(receiptTimer),
                        request=>DeviceIoControl(file,GetFeatureControl,IntPtr.Zero,0,buffer,StockReportBytes,IntPtr.Zero,request));
                }
                catch(Win32Exception ex) {
                    // A failed GET may never have reached KD. Retry on the same handle;
                    // GET consumes a pending request at most once. RGB/HELLO replies
                    // need not be cached, so a response must still match this work.
                    if(!(retryRgbGet||recoverGameReceipt||theme&&stockThemeRecovery||assetClear&&stockAssetClear)||
                        ex.NativeErrorCode!=GeneralFailure)throw;
                    if(readRetries==2){
                        result=work.UnavailableReceipt(ex.Message);
                        result.KdGetInterrupted=retryRgbGet;
                        return result;
                    }
                    ++readRetries;
                    Thread.Sleep(10);
                    continue;
                }
                catch(TimeoutException ex){
                    if(!recoverGameReceipt&&(!theme||!stockThemeRecovery))throw;
                    return work.UnavailableReceipt(ex.Message);
                }
                result=count!=StockReportBytes&&count!=HidServiceContract.PacketBytes?
                    work.MalformedReceipt("Invalid KD MEDVED feature length: "+count+" (expected 65 or 64)"):StockReply(work,buffer);
                if(result.Error==null){
                    // A successful read on the same game descriptor resolves the
                    // transient GET failure. Do not reopen it for the next chunk.
                    if(recoverGameReceipt)io.Faulted=false;
                    break;
                }
                if(result.EmptyStockReport && (retryRgbGet||op==EventController.KdLayerOperation)){
                    // A zero vendor report is not an acknowledgement. Ask only for
                    // the reply on the existing handle, never replay the submitted command.
                    if(readRetries<2){++readRetries;Thread.Sleep(10);continue;}
                    string detail=result.Error+" (GET="+(readRetries+1)+", transferred="+count+")";
                    return new HidFeatureResult(null,detail,false,true){EmptyStockReport=true,KdGetInterrupted=retryRgbGet};
                }
                if(recoverGameReceipt&&(result.RetryableFramingFailure||result.EarlierReply)){
                    if(readRetries==2)return result;
                    ++readRetries;
                    Thread.Sleep(10);
                    continue;
                }
                if(theme&&stockThemeRecovery&&result.RetryableFramingFailure){
                    // Unreadable data can only request another GET. It
                    // never authenticates a replay of the mutating SET.
                    if(readRetries==2)return result;
                    ++readRetries;
                    Thread.Sleep(10);
                    continue;
                }
                if(!theme||!stockThemeRecovery||!result.EarlierReply){
                    result.KdGetInterrupted=retryRgbGet&&readRetries!=0;return result;
                }
                if(readRetries<2){
                    ++readRetries;
                    Thread.Sleep(10);
                    continue;
                }
                if(!allowReplay||replayed)return result;
                // The negotiated KD cache authenticates this exact MVE2
                // packet and returns its receipt without executing it again.
                Buffer.BlockCopy(raw,0,report,1,raw.Length);
                Marshal.Copy(report,0,buffer,report.Length);
                SetStockThemeCommand(io,receiptTimer,setFeature,true,ref nativeSetRetries);
                replayed=true;
                readRetries=0;
            }
            byte[] reply=result.Packet;
            result.KdPhaseTimestamp=phaseTimestamp;
            if(op==1)stockHelloConfirmed=reply[28]==0&&reply[7]==32&&
                Wire.U64(reply,12)!=0&&Wire.U32(reply,20)!=0;
            if(op==10){
                DeviceCapabilities caps;
                bool known=DeviceCapabilities.TryRead(raw,reply,out caps);
                stockCapabilitiesConfirmed=known;
                stockRgb=known&&caps.PersistentRgb&&
                    caps.KnownRgbLayout(KdRgbLayout.Id)&&caps.RgbSlots==KdRgbLayout.Count;
                stockNumPresence=known&&caps.NumPresence;
                stockFlashEvents=known&&(caps.Features&512u)!=0;
                stockAssetClear=known&&(caps.Features&KdAssetClearStatus.Feature)!=0;
                stockLighting=known&&(caps.Features&1024u)!=0;
                stockLevels=stockRgb&&(caps.Features&0x8000u)!=0;
                stockProfiles=stockRgb&&caps.ProfileControls;stockResources=known&&caps.DisplayResources;
                stockTheme=stockResources&&caps.StoreTheme;
                stockThemeRecovery=stockTheme&&caps.StoreThemeRecovery;
                stockFastTheme=stockTheme&&caps.FastThemeUpload;
                stockCompressedTheme=stockFastTheme&&caps.CompressedThemeUpload;
                stockThemeReplay=stockFastTheme&&caps.ExactThemeCommandReplay;
                stockIndicators=known&&caps.KeyIndicators;
            }
            // Cached identity has its own eight-byte pending receipt; it is not a save.
            if(op==EventController.KdFlashIdentityOperation)return result;
            // op32 STATUS_STALE is an absent clear report, not a pending save.
            if(op==32&&reply[28]==10&&reply[7]==1)return result;
            if(reply[28]!=10)return result;
            if((op!=4&&op!=6&&op!=7&&op!=18&&op!=27&&op!=36&&op!=38&&op!=39&&!theme)||reply[7]!=1)return work.Failed("Invalid KD MEDVED pending receipt");

            if(stockProfiles||stockResources)return result;
            // Only a pending commit starts a blocking interrupt read.
            var wait=Stopwatch.StartNew();
            for(;;)
            {
                int left=StockTimeoutMs-(int)wait.ElapsedMilliseconds;
                if(left<=0)return work.Failed("KD MEDVED save completion timed out");
                count=StockIo(io,"KD MEDVED save completion",left,
                    request=>WindowsHidEventReader.ReadFile(file,buffer,StockReportBytes,IntPtr.Zero,request));
                if(count!=StockReportBytes)continue;
                result=StockReply(work,buffer);
                if(result.Error==null&&result.Packet[28]!=10)return result;
            }
        }
        private void SetStockThemeCommand(StockExchangeContext io,Stopwatch timer,Func<IntPtr,bool> setFeature,bool allowReplay,ref int retries)
        {
            for(;;){
                try{
                    StockIo(io,"KD MEDVED SET_FEATURE",ThemeWindowSetTimeout(timer),setFeature);
                    return;
                }
                catch(Win32Exception ex){
                    if(!allowReplay||ex.NativeErrorCode!=GeneralFailure||retries==2)throw;
                    ++retries;
                    Thread.Sleep(10);
                }
            }
        }
        private bool TryStageThemeFragment(StockExchangeContext io,Stopwatch timer,Func<IntPtr,bool> setFeature)
        {
            // MTF1 only stages RAM. KD accepts a byte-identical duplicate
            // if the first SET reached it before Windows returned an error.
            for(int attempt=1;;++attempt){
                try{
                    StockIo(io,"KD theme data SET_FEATURE",ThemeWindowSetTimeout(timer),setFeature);
                    return true;
                }
                catch(Win32Exception ex){
                    if(ex.NativeErrorCode!=GeneralFailure)throw;
                    if(attempt==ThemeFragmentAttempts)return false;
                    Thread.Sleep(10);
                }
            }
        }
        private static int ThemeWindowSetTimeout(Stopwatch timer)
        {
            if(timer==null)return StockTimeoutMs;
            long left=5000-timer.ElapsedMilliseconds;
            if(left<=0)throw new TimeoutException("Истекло время передачи блока темы KD.");
            return (int)Math.Min(StockTimeoutMs,left);
        }
    }
}
