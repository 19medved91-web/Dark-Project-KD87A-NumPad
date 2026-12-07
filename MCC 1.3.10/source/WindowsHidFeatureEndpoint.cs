// New Windows HID backend. Compiled but never invoked by software-only checks.
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
namespace MedvedControl.EventProtocol
{
    internal sealed partial class WindowsHidFeatureEndpoint
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Attributes { internal uint Size;internal ushort Vendor,Product,Version; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Caps
        {
            internal ushort Usage,UsagePage,InputBytes,OutputBytes,FeatureBytes;
            [MarshalAs(UnmanagedType.ByValArray,SizeConst=17)] internal ushort[] Reserved;
            internal ushort Links,InputButtons,InputValues,InputIndices,OutputButtons,OutputValues,OutputIndices,FeatureButtons,FeatureValues,FeatureIndices;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetAttributes(SafeFileHandle file,ref Attributes attributes);
        [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle file,out IntPtr data);
        [DllImport("hid.dll")] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data,out Caps caps);
        [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_SetFeature(SafeFileHandle file,[In] byte[] report,uint length);
        [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetFeature(SafeFileHandle file,[In,Out] byte[] report,uint length);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool DuplicateHandle(IntPtr process,IntPtr source,IntPtr target,out SafeWaitHandle duplicate,uint access,bool inherit,uint options);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool CancelSynchronousIo(SafeWaitHandle thread);

        private readonly string path;
        private readonly byte target;
        private readonly SynchronizationContext context;
        private readonly Action<string> ready;
        private readonly Action<HidFeatureWork,HidFeatureResult> completed;
        private readonly Action closed;
        private readonly HidFeatureMailbox mailbox=new HidFeatureMailbox();
        private readonly object nativeGate=new object();
        private SafeWaitHandle workerHandle;
        private bool started,verified;
        internal WindowsHidFeatureEndpoint(string devicePath,byte deviceTarget,SynchronizationContext owner,
            Action<string> onReady,Action<HidFeatureWork,HidFeatureResult> onCompleted,Action onClosed)
        {
            if(string.IsNullOrEmpty(devicePath)||!devicePath.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase)||
                (deviceTarget!=1&&deviceTarget!=2)||owner==null||onReady==null||onCompleted==null||onClosed==null)
                throw new ArgumentException("Explicit HID collection, target and serialized callbacks required");
            path=devicePath;target=deviceTarget;context=owner;ready=onReady;completed=onCompleted;closed=onClosed;
        }
        internal void Start()
        {
            lock(nativeGate)
            {
                if(started||mailbox.Retired)throw new InvalidOperationException("Endpoint cannot be restarted");
                started=true;
                var worker=new Thread(Run){IsBackground=true,Name="MEDVED HID "+target};
                worker.Start();
            }
        }
        internal bool TrySend(uint connection,byte[] packet)
        {
            lock(nativeGate)
            {
                if(!started||!verified||mailbox.Retired)return false;
                return mailbox.TrySubmit(new HidFeatureWork(target,connection,packet));
            }
        }
        internal bool CloseWith(uint connection,byte[] packet)
        {lock(nativeGate){return started&&verified&&!mailbox.Retired&&mailbox.CloseWith(new HidFeatureWork(target,connection,packet));}}
        internal bool Accept(HidFeatureWork work) { return mailbox.Accept(work); }
        internal bool CancelPendingKdFlashIdentityIo(uint connection,uint sequence)
        {
            lock(nativeGate){
                if(!mailbox.HasCommand(EventController.KdFlashIdentityOperation,connection,sequence))return false;
                if(stockFile!=null)WindowsHidEventReader.CancelIoEx(stockFile,stockRequest);
                return true;
            }
        }
        internal void DrainAndRetire() { mailbox.Drain(); }
        internal void Retire()
        {
            if(!mailbox.Retire())return;
            lock(nativeGate)
            {
                // Best effort only; the worker retains all handles until native I/O returns.
                if(stockFile!=null)WindowsHidEventReader.CancelIoEx(stockFile,stockRequest);
                else if(workerHandle!=null&&!workerHandle.IsInvalid)CancelSynchronousIo(workerHandle);
            }
        }
        private bool Post(Action action)
        {
            try { context.Post(delegate(object ignored){action();},null);return true; }
            catch(Exception) { Retire();return false; }
        }
        private static Exception NativeError(string operation)
        { int code=Marshal.GetLastWin32Error();return new Win32Exception(code,operation+" (Win32 "+code+")"); }
        internal static byte Inspect(string devicePath)
        {
            bool stock,gms;
            return Inspect(devicePath, out stock,out gms,false);
        }
        internal bool KdGms {get;private set;}
        private static byte Inspect(string devicePath,out bool stock,out bool gms,bool readModel)
        {
            using(var metadata=HidMetadataAccess.Inspect(devicePath))
            {
                if(metadata.Error!=0)throw new Win32Exception(metadata.Error,"Read HID metadata (Win32 "+metadata.Error+")");
                byte target=ReadTarget(metadata.Handle,devicePath,out stock);
                gms=readModel&&target==1&&stock&&LegacyLcd.ReadOnlyHid.KdModelFromProduct(
                    LegacyLcd.ReadOnlyHid.GetString(metadata.Handle,true))=="GMS";
                return target;
            }
        }
        internal static bool IsNumUserControl(ushort vendor,ushort product,ushort page,ushort usage,ushort featureBytes)
        { return vendor==0x0c45 && (product==0x8007 || product==0x8006) && page==0xff13 && usage==1 && featureBytes==65; }
        internal static byte InspectCollection(string devicePath,out byte lampTarget,out ushort vendor,out ushort product,out bool numControl)
        {
            lampTarget=0;vendor=product=0;numControl=false;
            using(var metadata=HidMetadataAccess.Inspect(devicePath))
            {
                if(metadata.Error!=0)throw new Win32Exception(metadata.Error,"Read HID collection metadata");
                var attributes=new Attributes{Size=(uint)Marshal.SizeOf(typeof(Attributes))};
                if(!HidD_GetAttributes(metadata.Handle,ref attributes))throw NativeError("HID attributes");
                vendor=attributes.Vendor;product=attributes.Product;
                byte identity=DeviceIdentity(attributes);
                if(identity==0)return 0;
                Caps caps=ReadCapabilities(metadata.Handle);
                if(caps.UsagePage==0x59&&caps.Usage==1)lampTarget=identity;
                numControl=IsNumUserControl(vendor,product,caps.UsagePage,caps.Usage,caps.FeatureBytes);
                bool stock;return ClassifyTarget(devicePath,identity,attributes,caps,out stock);
            }
        }
        internal static byte ReadTarget(SafeFileHandle file)
        { bool stock;return ReadTarget(file,null,out stock); }
        internal static byte ReadTarget(SafeFileHandle file,string path,out bool stock)
        {
            stock=false;
            var attributes=new Attributes{Size=(uint)Marshal.SizeOf(typeof(Attributes))};
            if(!HidD_GetAttributes(file,ref attributes))throw NativeError("HID attributes");
            byte identity=DeviceIdentity(attributes);
            if(identity==0)return 0;
            return ClassifyTarget(path,identity,attributes,ReadCapabilities(file),out stock);
        }
        private static byte DeviceIdentity(Attributes attributes)
        {
            return (byte)(attributes.Vendor==0x0c45?(attributes.Product==0x8009?1:(attributes.Product==0x8007||attributes.Product==0x8006)?2:0):0);
        }
        internal static int LampFeatureBytes(SafeFileHandle file,HidLampEntry lamp)
        {
            var attributes=new Attributes{Size=(uint)Marshal.SizeOf(typeof(Attributes))};
            if(!HidD_GetAttributes(file,ref attributes))throw NativeError("Метаданные LampArray");
            if(attributes.Vendor!=lamp.Vendor||attributes.Product!=lamp.Product||DeviceIdentity(attributes)!=lamp.Target)
                throw new InvalidOperationException("Подключённое устройство LampArray изменилось.");
            Caps caps=ReadCapabilities(file);
            if(caps.UsagePage!=0x59||caps.Usage!=1||caps.FeatureBytes<2)
                throw new InvalidOperationException("Коллекция LampArray не подтверждена.");
            return caps.FeatureBytes;
        }
        private static Caps ReadCapabilities(SafeFileHandle file)
        {
            IntPtr preparsed;
            if(!HidD_GetPreparsedData(file,out preparsed))throw NativeError("HID preparsed data");
            try
            {
                Caps caps;
                if(HidP_GetCaps(preparsed,out caps)!=0x00110000)throw new InvalidOperationException("HID capability parsing failed");
                return caps;
            }
            finally { HidD_FreePreparsedData(preparsed); }
        }
        private static byte ClassifyTarget(string path,byte identity,Attributes attributes,Caps caps,out bool stock)
        {
            stock=false;
            if(HidServiceContract.MatchesCollection(identity,attributes.Vendor,attributes.Product,caps.UsagePage,caps.Usage,caps.FeatureBytes,caps.InputBytes,caps.OutputBytes))
                return identity;
            // ROM RETURN can retain the old bcdDevice. This shape only grants a read-only probe.
            stock=path!=null&&identity==1&&path.IndexOf("&mi_03",StringComparison.OrdinalIgnoreCase)>=0&&
                caps.UsagePage==0xff13&&caps.Usage==1&&caps.FeatureBytes==StockReportBytes&&
                caps.InputBytes==StockReportBytes&&caps.OutputBytes==StockReportBytes;
            return stock?(byte)1:(byte)0;
        }
        internal static bool IsStockClockTarget(SafeFileHandle file,string path)
        { bool stock;return ReadTarget(file,path,out stock)==1&&stock; }
        private HidFeatureResult ExchangeService(SafeFileHandle file,HidFeatureWork work)
        {
            if(work.HasThemeWindow)return work.Failed("KD theme upload requires the confirmed stock HID collection");
            byte[] outgoing=work.Report;
            if(!HidD_SetFeature(file,outgoing,(uint)outgoing.Length))throw NativeError("HID SET_FEATURE");
            if(mailbox.Retired)throw new OperationCanceledException();
            byte[] incoming=new byte[HidServiceContract.FeatureBufferBytes];
            incoming[0]=HidServiceContract.ReportId;
            if(!HidD_GetFeature(file,incoming,(uint)incoming.Length))throw NativeError("HID GET_FEATURE");
            return work.Complete(incoming);
        }
        private void Run()
        {
            bool announced=false;
            SafeFileHandle file=null;
            try
            {
                lock(nativeGate)
                {
                    if(mailbox.Retired)return;
                    SafeWaitHandle duplicate;
                    if(!DuplicateHandle(GetCurrentProcess(),GetCurrentThread(),GetCurrentProcess(),out duplicate,0,false,2))
                    { Exception error=NativeError("HID worker handle");if(duplicate!=null)duplicate.Dispose();throw error; }
                    workerHandle=duplicate;
                }
                if(mailbox.Retired)return;
                bool stock,gms;
                if(Inspect(path,out stock,out gms,true)!=target)throw new InvalidOperationException("Collection is not the requested MEDVED service");
                KdGms=gms;
                if(!stock)
                {
                    file=CreateFile(path,0xc0000000u,3,IntPtr.Zero,3,0,IntPtr.Zero);
                    if(file.IsInvalid)throw NativeError("Open HID collection");
                    if(ReadTarget(file)!=target)throw new InvalidOperationException("Collection is not the requested MEDVED service");
                }
                lock(nativeGate){if(mailbox.Retired)return;stockTransport=stock;verified=true;}
                announced=true;if(!Post(delegate{if(!mailbox.Retired)ready(null);}))return;
                HidFeatureWork work;
                while((work=mailbox.Take())!=null)
                {
                    if(mailbox.Retired)break;
                    HidFeatureResult result;
                    try { result=stock?ExchangeStock(work):ExchangeService(file,work); }
                    catch(Exception ex) { result=work.Failed(ex.Message); }
                    if(!mailbox.Finish(work)){if(mailbox.Retired)break;continue;}
                    HidFeatureWork deliveryWork=work;HidFeatureResult deliveryResult=result;
                    if(!Post(delegate{completed(deliveryWork,deliveryResult);}))break;
                }
            }
            catch(Exception ex)
            {
                string error=ex.Message;
                if(!announced)Post(delegate{if(!mailbox.Retired)ready(error);});
            }
            finally
            {
                // The worker owns disposal after all canceled native I/O has drained.
                ReleaseRetainedExchange();
                if(file!=null)file.Dispose();
                lock(nativeGate)
                {
                    verified=false;
                    if(workerHandle!=null){workerHandle.Dispose();workerHandle=null;}
                }
                Post(closed);
            }
        }
    }
}
