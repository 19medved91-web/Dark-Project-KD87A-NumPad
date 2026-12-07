using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using MedvedControl.EventProtocol;

namespace MedvedControl.Firmware
{
    internal enum KdLegacyBoot { Handoff, ResumeOrHandoff, ResumeOnly }

    // One dedicated thread owns one ROM handle and one irreversible transaction.
    // This source is compiled by offline checks, never executed against hardware.
    internal sealed class KdRomWorker
    {
        [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetAttributes(SafeFileHandle file,ref WindowsHidFeatureEndpoint.Attributes attributes);
        [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle file,out IntPtr data);
        [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data,out WindowsHidFeatureEndpoint.Caps caps);
        [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_SetFeature(SafeFileHandle file,[In] byte[] report,uint length);
        [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetFeature(SafeFileHandle file,[In,Out] byte[] report,uint length);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool DuplicateHandle(IntPtr process,IntPtr source,IntPtr target,out SafeWaitHandle duplicate,uint access,bool inherit,uint options);
        [DllImport("kernel32.dll",SetLastError=true)] private static extern bool CancelSynchronousIo(SafeWaitHandle thread);
        private readonly object gate=new object();
        private KdUsbLocation rom;
        private readonly KdUsbLocation handoffSource;
        internal KdUsbLocation ConfirmedRom {get;private set;}
        internal bool Handoff {get{return handoffOnly;}}
        private readonly HidHandleOwner handles;
        private readonly KdRomTransaction transaction;
        private readonly SynchronizationContext context;
        private readonly Action<KdRomStep,int> progress;
        private readonly Action<KdRomWorker> complete;
        private readonly bool handoffOnly;
        private readonly bool probeOnly;
        private readonly KdLegacyBoot legacyBoot;
        private readonly SafeFileHandle inheritedHandle;
        internal SafeFileHandle RetainedHandle {get;private set;}
        private SafeWaitHandle threadHandle;
        private Timer deadline;
        private bool started,cancelled;
        internal string Error {get;private set;}
        internal string LogPath {get;private set;}
        internal bool RomCompleted {get;private set;}
        internal bool NeedsUserStart {get;private set;}
        internal bool MayHaveChangedFlash {get;private set;}
        internal bool RomMayBeActive {get;private set;}
        internal bool NeedsLegacyHandoff {get;private set;}
        internal volatile bool Returning;
        internal KdRomWorker(HidHandleOwner access,KdUsbLocation endpoint,KdFirmwarePlan plan,SynchronizationContext owner,
            Action<KdRomStep,int> onProgress,Action<KdRomWorker> onComplete,SafeFileHandle retained=null,KdUsbLocation source=null)
        {
            if(access==null||endpoint==null||!endpoint.Located||!endpoint.Rom||!endpoint.Path.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase)||
                owner==null||onProgress==null||onComplete==null)throw new ArgumentException("Confirmed ROM endpoint required");
            if(source!=null&&(!source.Legacy||!source.SamePort(endpoint)))throw new ArgumentException("Handoff source port mismatch");
            handles=access;rom=endpoint;handoffSource=source;transaction=new KdRomTransaction(plan);context=owner;progress=onProgress;complete=onComplete;inheritedHandle=retained;
        }
        private KdRomWorker(HidHandleOwner access,KdUsbLocation endpoint,SynchronizationContext owner,Action<KdRomWorker> onComplete,bool handoff,KdLegacyBoot mode=KdLegacyBoot.Handoff)
        {
            if(access==null||endpoint==null||!endpoint.Located||(handoff?!endpoint.Legacy:!endpoint.Rom||endpoint.Legacy)||owner==null||onComplete==null)
                throw new ArgumentException("Confirmed legacy KD endpoint required");
            handles=access;rom=endpoint;handoffSource=handoff?endpoint:null;context=owner;complete=onComplete;handoffOnly=handoff;probeOnly=!handoff;legacyBoot=mode;
        }
        internal static KdRomWorker LegacyHandoff(HidHandleOwner access,KdUsbLocation endpoint,SynchronizationContext owner,
            Action<KdRomWorker> onComplete,KdLegacyBoot mode=KdLegacyBoot.Handoff)
        {return new KdRomWorker(access,endpoint,owner,onComplete,true,mode);}
        internal static KdRomWorker Recover(HidHandleOwner access,KdUsbLocation endpoint,SynchronizationContext owner,Action<KdRomWorker> onComplete)
        {return new KdRomWorker(access,endpoint,owner,onComplete,false);}
        internal void Start()
        {
            lock(gate){
                if(started||cancelled)throw new InvalidOperationException("ROM transaction cannot restart");
                started=true;
                // Overall operation bound, not a service poll/heartbeat.
                try{
                    deadline=new Timer(delegate{Cancel();},null,120000,Timeout.Infinite);
                    new Thread(Run){IsBackground=true,Name="MEDVED KD ROM operation"}.Start();
                }catch{
                    cancelled=true;
                    if(deadline!=null){deadline.Dispose();deadline=null;}
                    if(inheritedHandle!=null)handles.Close(inheritedHandle);
                    throw;
                }
            }
        }
        internal void Cancel()
        {
            lock(gate){
                cancelled=true;
                // Best effort: the worker retains native handles until the call
                // really returns. The UI cannot start a replacement operation.
                if(threadHandle!=null&&!threadHandle.IsInvalid)CancelSynchronousIo(threadHandle);
            }
        }
        private void CheckCancelled()
        {lock(gate){if(cancelled)throw new OperationCanceledException("Операция прервана. Не повторяйте команды без нового подключения boot.");}}
        private static Exception NativeError(string operation)
        {int code=Marshal.GetLastWin32Error();return new Win32Exception(code,operation+" (Win32 "+code+")");}
        private void CheckHandle(SafeFileHandle file)
        {
            var attributes=new WindowsHidFeatureEndpoint.Attributes{Size=(uint)Marshal.SizeOf(typeof(WindowsHidFeatureEndpoint.Attributes))};
            if(!HidD_GetAttributes(file,ref attributes))throw NativeError("ROM attributes");
            IntPtr data;if(!HidD_GetPreparsedData(file,out data))throw NativeError("ROM collection");
            try{
                WindowsHidFeatureEndpoint.Caps caps;
                if(HidP_GetCaps(data,out caps)!=0x00110000||
                    !(rom.Legacy?
                        KdRomProtocol.MatchesLegacyCollection(rom.Path,attributes.Vendor,attributes.Product,caps.UsagePage,caps.Usage,caps.FeatureBytes):
                        KdRomProtocol.MatchesBootCollection(attributes.Vendor,attributes.Product,caps.UsagePage,caps.Usage,caps.InputBytes,caps.OutputBytes,caps.FeatureBytes)))
                    throw new InvalidDataException("Подключение не соответствует подтверждённому ROM KD.");
            }finally{HidD_FreePreparsedData(data);}
        }
        private void ConfirmLocation()
        {
            var rows=KdFirmwareDiscovery.Capture(handles);
            bool present=probeOnly?KdBootBinding.SameEndpoint(KdBootBinding.SingleRomEndpoint(rows),rom):
                handoffSource!=null&&!rom.Legacy?
                KdBootBinding.SameEndpoint(KdBootBinding.HandoffEndpoint(rows,handoffSource),rom):
                KdBootBinding.EndpointPresent(rows,rom);
            if(!present)throw new InvalidDataException("Подключение KD изменилось перед операцией.");
        }
        private uint? ReadIdleVersion(SafeFileHandle file)
        {
            var reply=new byte[KdRomProtocol.ReportBytes];
            if(!HidD_GetFeature(file,reply,(uint)reply.Length))return null;
            byte command=reply[1];
            if(command!=KdRomProtocol.VersionCommand&&command!=KdRomProtocol.EraseCommand&&
                command!=KdRomProtocol.ProgramCommand&&command!=KdRomProtocol.ChecksumCommand)return null;
            try{KdRomProtocol.CheckAck(reply,command);}
            catch(InvalidDataException){return null;}
            RomMayBeActive=true;
            if(command==KdRomProtocol.VersionCommand)return KdRomProtocol.VersionInfo(reply);
            throw new InvalidDataException("ROM содержит незавершённый сеанс. Полностью отключите USB клавиатуры перед восстановлением.");
        }
        private void Run()
        {
            StreamWriter log=null;
            SafeFileHandle file=inheritedHandle;
            try{
                lock(gate){
                    CheckCancelled();
                    SafeWaitHandle duplicate;
                    if(!DuplicateHandle(GetCurrentProcess(),GetCurrentThread(),GetCurrentProcess(),out duplicate,0,false,2)){
                        if(duplicate!=null)duplicate.Dispose();throw NativeError("ROM worker handle");
                    }
                    threadHandle=duplicate;
                }
                string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Data","Firmware");
                foreach(string directory in new[]{Path.GetDirectoryName(root),root})
                    if(Directory.Exists(directory)&&(File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)
                        throw new IOException("Папка журнала прошивки не должна перенаправлять данные за пределы Data.");
                Directory.CreateDirectory(root);
                LogPath=Path.Combine(root,DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N")+".log");
                log=new StreamWriter(new FileStream(LogPath,FileMode.CreateNew,FileAccess.Write,FileShare.Read));
                // Flush the phase/operation intent before native I/O;
                // data reports are buffered instead of flushing the disk for
                // every64 bytes. Failed SET reports are still never retried.
                log.AutoFlush=false;
                log.WriteLine(probeOnly?"Operation=RECOVERY_FRESH_ROM_CHECK":handoffOnly?"Operation=LEGACY_HANDOFF_NO_ERASE":
                    "Operation="+transaction.Plan.Operation+"; image="+(transaction.Plan.Image==null?"none":transaction.Plan.Image.Sha256));
                log.WriteLine("Hub="+rom.Hub+"; port="+rom.Port+"; path="+rom.Path);
                ConfirmLocation();CheckCancelled();
                if(file==null)file=handles.Open(rom.Path);
                handles.Require(rom.Path,file);CheckHandle(file);CheckCancelled();
                // Recheck the physical port with the same exclusive handle.
                ConfirmLocation();
                log.WriteLine("EXCLUSIVE_HANDLE_AND_LOCATION_CONFIRMED");
                log.Flush();
                if(handoffOnly||probeOnly){
                    uint? cachedVersion=null;
                    if(handoffOnly){
                        if(legacyBoot!=KdLegacyBoot.Handoff)cachedVersion=ReadIdleVersion(file);
                        if(cachedVersion.HasValue){
                            log.WriteLine("CACHED_ROM_VERSION_RECEIVED");
                        }else{
                            if(legacyBoot==KdLegacyBoot.ResumeOnly){NeedsLegacyHandoff=true;return;}
                            var command=KdRomProtocol.LegacyHandoff();
                            log.WriteLine("LEGACY_BOOT_REQUEST_BEGIN");
                            log.Flush();
                            RomMayBeActive=true;
                            if(!HidD_SetFeature(file,command,(uint)command.Length))throw NativeError("Legacy BOOT request");
                            log.WriteLine("LEGACY_BOOT_REQUEST_SENT");
                            Thread.Sleep(350);
                        }
                    }
                    // Keep the exclusive handle through confirmation and the
                    // following user-selected operation.

                    CheckCancelled();
                    if(handoffOnly){
                        // ROM0300 initializes its own USB descriptors. Accept the
                        // captured7140 profile on the SAME hub/port as well as
                        // the stock cached FF13 path; verify it live before writes.
                        KdUsbLocation endpoint=null;
                        var arrival=System.Diagnostics.Stopwatch.StartNew();
                        while(endpoint==null){
                            CheckCancelled();
                            endpoint=KdBootBinding.HandoffEndpoint(KdFirmwareDiscovery.Capture(handles),handoffSource);
                            if(endpoint!=null)break;
                            if(arrival.ElapsedMilliseconds>=KdBootBinding.TimeoutMilliseconds)
                                throw new InvalidDataException("ROM на исходном USB-порту не найден.");
                            Thread.Sleep(25); // Only this explicitly requested BOOT transition.
                        }
                        if(!KdBootBinding.SameEndpoint(endpoint,rom)){
                            handles.Close(file);file=null;rom=endpoint;
                            file=handles.Open(rom.Path);handles.Require(rom.Path,file);CheckHandle(file);
                        }else rom=endpoint;
                    }
                    ConfirmLocation();
                    {
                        var initial=new byte[65];
                        if(!HidD_GetFeature(file,initial,(uint)initial.Length))throw NativeError("Fresh ROM receipt");
                        uint? priorMetadata=cachedVersion;
                        if(!KdRomProtocol.FreshRomReply(initial)){
                            if(!probeOnly&&!cachedVersion.HasValue)
                                throw new InvalidDataException("Начальное состояние ROM не подтверждено. Полностью отключите USB клавиатуры перед восстановлением.");
                            // ROM command5 stamps its own reply before entering
                            // raw-data state. Only the idle VERSION ACK may resume.
                            uint initialMetadata=KdRomProtocol.VersionInfo(initial);
                            if(priorMetadata.HasValue&&priorMetadata.Value!=initialMetadata)
                                throw new InvalidDataException("Метаданные ROM изменились.");
                            priorMetadata=initialMetadata;
                        }
                        var command=KdRomProtocol.Version();
                        if(!HidD_SetFeature(file,command,(uint)command.Length))throw NativeError("ROM version request");
                        var reply=new byte[65];
                        if(!HidD_GetFeature(file,reply,(uint)reply.Length))throw NativeError("ROM version receipt");
                        CheckCancelled();uint metadata=KdRomProtocol.VersionInfo(reply);
                        if(priorMetadata.HasValue&&priorMetadata.Value!=metadata)
                            throw new InvalidDataException("Метаданные ROM изменились.");
                        log.WriteLine("ROM_VERSION_CONFIRMED "+BitConverter.ToString(reply,1,16));
                    }
                    RomCompleted=true;ConfirmedRom=rom;RetainedHandle=file;file=null;return;
                }
                // No shared writer; all reports remain owned by this thread.
                if(inheritedHandle==null){
                    var initial=new byte[65];
                    if(!HidD_GetFeature(file,initial,(uint)initial.Length))throw NativeError("Initial ROM state");
                    if(!KdRomProtocol.FreshRomReply(initial))throw new InvalidDataException("ROM уже использовался другим обменом. Новая операция не начата.");
                }
                {
                    while(!transaction.Finished){
                        CheckCancelled();uint ticket=transaction.Ticket;KdRomStep step=transaction.Step;int block=transaction.Block;
                        if(transaction.Read){
                            var report=new byte[KdRomProtocol.ReportBytes];
                            if(!HidD_GetFeature(file,report,(uint)report.Length))throw NativeError("ROM GET_FEATURE");
                            CheckCancelled();transaction.Received(ticket,report);
                            log.WriteLine(ticket+" "+step+" "+BitConverter.ToString(report,1,16));
                            log.Flush();
                        }else{
                            byte[] report=transaction.Report();transaction.BeforeWrite(ticket);
                            // Record intent first: an error may occur after ROM
                            // accepted data. Never retry this report automatically.
                            if(step==KdRomStep.CodeBegin)
                                log.WriteLine("CODE_RANGE first="+block+" blocks="+transaction.CurrentCodeRunBlocks);
                            log.WriteLine(ticket+" "+step+" block="+block+" BEGIN");
                            if(step!=KdRomStep.CodeData||(block&63)==0)log.Flush();
                            CheckCancelled();
                            if(step==KdRomStep.Return)Returning=true;
                            if(!HidD_SetFeature(file,report,(uint)report.Length))throw NativeError("ROM SET_FEATURE");
                            CheckCancelled();transaction.Written(ticket);
                        }
                        if(step!=KdRomStep.CodeData||(block&63)==0)
                            context.Post(delegate{progress(step,block);},null);
                    }
                }
                RomCompleted=transaction.Step==KdRomStep.Complete;
                NeedsUserStart=transaction.RequiresUserStart;
                log.WriteLine(NeedsUserStart?"ROM_COMPLETE_WAIT_USER_START":"CLEAN_ROM_ACK_AND_SUM16_ONLY");
                if(RomCompleted&&!NeedsUserStart){RetainedHandle=file;file=null;}
            }catch(Exception ex){
                Error=ex.Message;if(transaction!=null)transaction.Fail(Error);
                if(log!=null)try{log.WriteLine("FAILED "+Error);}catch(IOException){}
            }finally{
                if(file!=null)handles.Close(file);
                MayHaveChangedFlash=transaction!=null&&transaction.MayHaveChangedFlash;
                if(log!=null)try{log.Dispose();}catch(IOException){}
                lock(gate){
                    if(deadline!=null){deadline.Dispose();deadline=null;}
                    if(threadHandle!=null){threadHandle.Dispose();threadHandle=null;}
                }
                try{context.Post(delegate{complete(this);},null);}catch(InvalidOperationException){}
            }
        }
    }
}
