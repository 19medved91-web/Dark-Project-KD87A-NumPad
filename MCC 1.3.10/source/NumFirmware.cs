using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using MedvedControl.EventProtocol;

namespace MedvedControl.Firmware
{
    internal sealed class NumFirmwareImage
    {
        internal const int ImageBytes=65536, BlockBytes=64;
        private readonly byte[] image;
        internal string FileName {get;private set;}
        // The image and a connected device use the same USB version encoding.
        internal string Version {get;private set;}
        internal NumPadModel Model {get;private set;}
        internal string Sha256 {get;private set;}
        internal int Bytes {get{return ImageBytes;}}
        internal ushort Sum16 {get;private set;}
        internal uint LastWord {get{return U32(image,ImageBytes-4);}}
        internal static uint U32(byte[] bytes,int offset)
        {return (uint)bytes[offset]|((uint)bytes[offset+1]<<8)|((uint)bytes[offset+2]<<16)|((uint)bytes[offset+3]<<24);}
        private NumFirmwareImage(byte[] owned,string name)
        {
            image=owned;FileName=Path.GetFileName(name);Model=GmsImageProof.IdentityString(owned)?NumPadModel.GMS:NumPadModel.GAM;
            Version=Model==NumPadModel.GMS?GmsImageProof.Version(owned):GamImageVersion(owned);
            uint sum=0;for(int i=0;i<owned.Length;i+=2)sum+=(uint)(owned[i]|(owned[i+1]<<8));
            Sum16=(ushort)sum;
            using(var hash=SHA256.Create())Sha256=BitConverter.ToString(hash.ComputeHash(owned)).Replace("-","").ToLowerInvariant();
        }
        private static string GamImageVersion(byte[] bytes)
        {
            if(bytes==null||bytes.Length!=ImageBytes)return "";
            uint sp=U32(bytes,0),reset=U32(bytes,4);
            if(sp<=0x20000000u||sp>0x20002000u||(sp&7u)!=0u||reset<193u||reset>=ImageBytes||(reset&1u)==0u)return "";
            try{NumPreservedRgb.CheckMarker(bytes,NumPreservedRgb.MarkerAddress);}catch(InvalidDataException){return "";}
            if(U32(bytes,NumPreservedRgb.MarkerAddress+12)!=3u||U32(bytes,NumPreservedRgb.MarkerAddress+52)!=3u)return "";
            int found=0;ushort revision=0;
            for(int at=0;at<=bytes.Length-18;at++){
                if(bytes[at]!=18||bytes[at+1]!=1||bytes[at+8]!=0x45||bytes[at+9]!=0x0c||bytes[at+10]!=7||bytes[at+11]!=0x80)continue;
                int ep0=bytes[at+7];
                if((ep0!=8&&ep0!=16&&ep0!=32&&ep0!=64)||bytes[at+17]==0)return "";
                found++;revision=(ushort)(bytes[at+12]|bytes[at+13]<<8);
            }
            return found==1?UserVersion(NumPadModel.GAM,revision,null):"";
        }
        internal static string UserVersion(NumPadModel model,ushort revision,string identity)
        {
            string version;
            if(model==NumPadModel.GMS)return GmsImageProof.TryIdentity(identity,revision,out version)?version:"";
            // GAM has no USB channel string. Nonzero 1.4.x revisions use
            // the established beta convention; 0x1400 is the stable 1.4.
            if((revision>>8)==0x14 && (revision&255)!=0)return FirmwareBcd.Number(revision);
            return FirmwareBcd.StableLabel(revision);
        }
        internal static NumFirmwareImage Parse(byte[] owned,string name,NumPadModel model)
        {
            if(String.IsNullOrEmpty(name)||!String.Equals(Path.GetExtension(name),".nmd",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите образ NUM в формате .nmd.");
            if(owned==null||owned.Length!=ImageBytes)
                throw new InvalidDataException("Образ NUM должен содержать ровно 65536 байт.");
            // Exact SN32F24xB vector bounds from NUM FLASHER 0.15.
            uint sp=U32(owned,0),reset=U32(owned,4);
            if(sp<=0x20000000u||sp>0x20002000u||(sp&7u)!=0u||reset<193u||reset>=ImageBytes||(reset&1u)==0u)
                throw new InvalidDataException("Неверные векторы запуска NUM SN32F248B.");
            if(model==NumPadModel.GMS)GmsImageProof.Validate(owned,true);
            else{NumImageModel.ValidateGam(owned);if(GmsImageProof.IdentityString(owned))throw new InvalidDataException("Образ GMS нельзя устанавливать на GAM.");NumPreservedRgb.CheckTarget(owned);}
            return new NumFirmwareImage((byte[])owned.Clone(),name);
        }
        internal byte[] CopyBytes(){return (byte[])image.Clone();}
        internal NumFirmwareImage WithRgb(byte[] raw)
        {
            NumPreservedRgb.CheckRestore(image,raw,Model==NumPadModel.GMS?(byte)0:(byte)255);
            byte[] merged=CopyBytes();
            Buffer.BlockCopy(raw,0,merged,NumPreservedRgb.ObjectStart,NumPreservedRgb.ObjectBytes);
            Buffer.BlockCopy(raw,NumPreservedRgb.ObjectBytes,merged,NumPreservedRgb.PolicyStart,NumPreservedRgb.PolicyBytes);
            return new NumFirmwareImage(merged,FileName);
        }
        internal NumFirmwareImage WithLegacyJournal(byte[] journal)
        {
            NumPreservedRgb.CheckTarget(image);
            var legacy=new NumLegacyRgb(journal);
            byte[] merged=CopyBytes();
            Buffer.BlockCopy(legacy.Raw,0,merged,NumPreservedRgb.PolicyStart,legacy.Raw.Length);
            return new NumFirmwareImage(merged,FileName);
        }
        internal static NumFirmwareImage Erased()
        {
            var blank=new byte[ImageBytes];for(int i=0;i<blank.Length;i++)blank[i]=0xff;
            return new NumFirmwareImage(blank,"NUM_FULL_CLEAR");
        }
        internal byte[] Block(int index)
        {
            if(index<0||index>=ImageBytes/BlockBytes)throw new ArgumentOutOfRangeException("index");
            var report=new byte[65];Buffer.BlockCopy(image,index*BlockBytes,report,1,BlockBytes);return report;
        }
    }

    internal sealed class NumDeviceStatus
    {
        internal string Phase {get;private set;}
        internal bool CanBoot {get;private set;}
        internal bool CanProgram {get;private set;}
        internal string InstalledVersion {get;private set;}
        internal string Message {get;set;}
        internal NumPadModel? Model {get;private set;}
        internal NumDeviceStatus() : this(false,false,"","") {}
        internal NumDeviceStatus(bool boot,bool program,string version,string message,string phase="error",NumPadModel? model=null)
        {CanBoot=boot;CanProgram=program;InstalledVersion=version??"";Message=message;Phase=phase;Model=model;}
    }

    internal sealed class NumRgbDiagnostic
    {
        private readonly byte[] snapshot;
        public bool Supported {get;private set;}
        public string Message {get;private set;}
        public int Status {get{return Supported?1:0;}}
        public int DiagnosticRevision {get{return Supported?(Gpio3DataKnown?2:1):0;}}
        public int SnapshotBytes {get{return snapshot.Length;}}
        public int Keys {get{return Supported?21:0;}}
        public byte[] Snapshot {get{return (byte[])snapshot.Clone();}}
        public bool Initialized {get{return Flag(0);}}
        public bool Paused {get{return Flag(1);}}
        public int FrontBank {get{return Value(2);}}
        public bool PendingValid {get{return Flag(3);}}
        public bool HostNumLockValid {get{return Flag(4);}}
        public bool HostNumLockOn {get{return Flag(5);}}
        public int Fallback {get{return Value(6);}}
        public bool NumLock {get{return Flag(7);}}
        public int[] FrontPulseCounts {get{return Counts(8);}}
        public int[] PendingPulseCounts {get{return Counts(11);}}
        public int ScanSlot {get{return Value(14);}}
        public int PwmPhase {get{return Value(15);}}
        public uint PwmIoEnable {get{return Register(16);}}
        public uint Gpio0Data {get{return Register(20);}}
        public uint Gpio1Data {get{return Register(24);}}
        public uint Gpio2Data {get{return Register(28);}}
        public bool Gpio3DataKnown {get;private set;}
        public uint Gpio3Data {get;private set;}
        public uint Gpio0Mode {get{return Register(32);}}
        public uint Gpio1Mode {get{return Register(36);}}
        public uint Gpio2Mode {get{return Register(40);}}
        public uint Gpio3Mode {get{return Register(44);}}
        private bool Flag(int offset){return Supported&&snapshot[offset]!=0;}
        private int Value(int offset){return Supported?snapshot[offset]:-1;}
        private uint Register(int offset){return Supported?NumFirmwareImage.U32(snapshot,offset):0u;}
        private int[] Counts(int offset)
        {return Supported?new int[]{snapshot[offset],snapshot[offset+1],snapshot[offset+2]}:new int[0];}
        internal NumRgbDiagnostic(bool supported,string message,byte[] raw)
        {
            if(supported&&(raw==null||raw.Length!=48))throw new ArgumentException("NUM RGB snapshot48 required");
            Supported=supported;Message=message;snapshot=supported?(byte[])raw.Clone():new byte[0];
        }
        internal NumRgbDiagnostic(bool supported,string message,byte[] raw,uint gpio3Data)
            :this(supported,message,raw)
        {Gpio3DataKnown=supported;Gpio3Data=supported?gpio3Data:0u;}
    }

    // Separate NUM transport and topology owner. KD codecs and GMS routes are
    // never used by the NUM programming or preservation transactions.
    internal sealed partial class NumRomWorker : IDisposable
    {
        private const int ReportBytes=65, IoTimeoutMs=5000;
        private static readonly SemaphoreSlim OperationGate=new SemaphoreSlim(1,1);
        internal static Func<Task> BeforeOrdinaryNumOperation;
        internal static Action AfterOrdinaryNumOperation;
        private static int ordinaryOperations;
        internal static bool OrdinaryNumOperationPending {get{return Volatile.Read(ref ordinaryOperations)!=0;}}
        private static void BeforeOrdinaryOperation()
        {
            Interlocked.Increment(ref ordinaryOperations);
            try{var hook=BeforeOrdinaryNumOperation;if(hook!=null){Task work=hook();if(work!=null)work.GetAwaiter().GetResult();}}
            catch(Exception){/* Optional event streaming cannot replace an ordinary operation's result. */}
        }
        private static void AfterOrdinaryOperation()
        {
            Interlocked.Decrement(ref ordinaryOperations);
            try{var hook=AfterOrdinaryNumOperation;if(hook!=null)hook();}catch(Exception){}
        }
        private readonly object gate=new object();
        private readonly CancellationTokenSource stop=new CancellationTokenSource();
        private bool active,disposed,programmingCommitted;
        internal bool MayHaveChangedFlash {get{lock(gate)return programmingCommitted;}}
        internal bool StoppedInRom {get;private set;}

        [StructLayout(LayoutKind.Sequential)]
        private struct InterfaceData {internal uint Size;internal Guid Class;internal uint Flags;internal IntPtr Reserved;}
        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceData {internal uint Size;internal Guid Class;internal uint DevInst;internal IntPtr Reserved;}
        internal sealed class Endpoint
        {
            internal string Path,Hub,Device;
            internal uint Port;
            internal ushort Product,Revision,UsagePage,Usage,FeatureBytes,InputBytes;
            internal bool InPlaceIsp;
            internal NumPadModel Model;internal string IdentityString;
            // A control collection is identified by its live HID metadata. USB
            // hub/address fields are diagnostic details, never permission to use NUM.
            internal bool Located {get{return !String.IsNullOrEmpty(Path)&&(UserControl||RomControl);}}
            internal bool Rom {get{return Product==0x7040||InPlaceIsp;}}
            internal bool UserControl {get{return (Product==0x8007||Product==0x8006)&&UsagePage==0xff13&&Usage==1&&FeatureBytes==ReportBytes;}}
            // Same candidate domain as the working ALPHA0.19 flasher. A
            // candidate is not an ISP proof: exact CMD01 is still mandatory.
            internal bool IspCandidate {get{return FeatureBytes>=ReportBytes&&
                (Product==0x7040||(Product==0x8007||Product==0x8006)&&UsagePage>=0xff00);}}
            internal bool RomControl {get{return IspCandidate&&(Product==0x7040||InPlaceIsp);}}
        }
        private sealed class Target
        {
            internal Endpoint Location,User,Rom;
        }

        [DllImport("hid.dll",ExactSpelling=true)] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid guid,IntPtr enumerator,IntPtr parent,uint flags);
        [DllImport("setupapi.dll",ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set,IntPtr device,ref Guid guid,uint index,ref InterfaceData data);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set,ref InterfaceData data,IntPtr detail,uint size,out uint needed,ref DeviceData device);
        [DllImport("setupapi.dll",ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("cfgmgr32.dll",ExactSpelling=true)] private static extern uint CM_Get_Parent(out uint parent,uint device,uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint CM_Get_Device_IDW(uint device,StringBuilder text,int size,uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint CM_Get_DevNode_Registry_PropertyW(uint device,uint property,out uint type,byte[] data,ref uint size,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("hid.dll",ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetAttributes(SafeFileHandle file,ref WindowsHidFeatureEndpoint.Attributes attributes);
        [DllImport("hid.dll",ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle file,out IntPtr data);
        [DllImport("hid.dll",ExactSpelling=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll",ExactSpelling=true)] private static extern int HidP_GetCaps(IntPtr data,out WindowsHidFeatureEndpoint.Caps caps);
        [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle file,uint code,IntPtr input,uint inputBytes,IntPtr output,uint outputBytes,IntPtr transferred,IntPtr overlapped);

        private static Exception NativeError(string operation)
        {int error=Marshal.GetLastWin32Error();return new Win32Exception(error,operation+" (Win32 "+error+")");}
        [DllImport("hid.dll",ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetIndexedString(SafeFileHandle file,uint index,byte[] buffer,int bytes);
        private static void ReadMetadata(SafeFileHandle file,Endpoint endpoint)
        {
            var attributes=new WindowsHidFeatureEndpoint.Attributes{Size=(uint)Marshal.SizeOf(typeof(WindowsHidFeatureEndpoint.Attributes))};
            if(!HidD_GetAttributes(file,ref attributes))throw NativeError("Метаданные NUM HID");
            if(attributes.Vendor!=0x0c45||(attributes.Product!=0x8007&&attributes.Product!=0x8006&&attributes.Product!=0x7040))
                throw new InvalidDataException("Подключение не является разрешённым NUM 8007/7040.");
            endpoint.Product=attributes.Product;endpoint.Revision=attributes.Version;
            endpoint.Model=attributes.Product==0x8006?NumPadModel.GMS:NumPadModel.GAM;
            if(attributes.Product==0x8006){var identity=new byte[256];if(HidD_GetIndexedString(file,4,identity,identity.Length))endpoint.IdentityString=Encoding.Unicode.GetString(identity).TrimEnd('\0');}
            IntPtr data;if(!HidD_GetPreparsedData(file,out data))throw NativeError("Коллекция NUM HID");
            try{
                WindowsHidFeatureEndpoint.Caps caps;
                if(HidP_GetCaps(data,out caps)!=0x00110000)throw new InvalidDataException("Не удалось прочитать коллекцию NUM HID.");
                endpoint.UsagePage=caps.UsagePage;endpoint.Usage=caps.Usage;endpoint.FeatureBytes=caps.FeatureBytes;endpoint.InputBytes=caps.InputBytes;
            }finally{HidD_FreePreparsedData(data);}
        }
        private static void Locate(Endpoint endpoint,uint node)
        {
            for(int depth=0;depth<16;depth++){
                var text=new StringBuilder(1024);if(CM_Get_Device_IDW(node,text,text.Capacity,0)!=0)return;
                string id=text.ToString();
                if((id.StartsWith(@"USB\VID_0C45&PID_8007",StringComparison.OrdinalIgnoreCase)||id.StartsWith(@"USB\VID_0C45&PID_8006",StringComparison.OrdinalIgnoreCase)||
                    id.StartsWith(@"USB\VID_0C45&PID_7040",StringComparison.OrdinalIgnoreCase))&&id.IndexOf("&MI_",StringComparison.OrdinalIgnoreCase)<0){
                    endpoint.Device=id;uint type,size=4;var bytes=new byte[4];
                    if(CM_Get_DevNode_Registry_PropertyW(node,0x1d,out type,bytes,ref size,0)==0&&type==4&&size==4)
                        endpoint.Port=NumFirmwareImage.U32(bytes,0);
                    uint parent;if(CM_Get_Parent(out parent,node,0)!=0)return;
                    var hub=new StringBuilder(1024);if(CM_Get_Device_IDW(parent,hub,hub.Capacity,0)==0)endpoint.Hub=hub.ToString();
                    return;
                }
                uint next;if(CM_Get_Parent(out next,node,0)!=0)return;node=next;
            }
        }
        private static bool SameControlEndpoint(Endpoint first,Endpoint second)
        {
            // Keep an in-flight operation on its exact live HID interface,
            // independently of a hub's changing USB address or topology.
            return first!=null&&second!=null&&first.Located&&second.Located&&
                String.Equals(first.Path,second.Path,StringComparison.OrdinalIgnoreCase)&&
                first.Product==second.Product&&first.UsagePage==second.UsagePage&&
                first.Usage==second.Usage&&first.FeatureBytes==second.FeatureBytes;
        }
        private static List<Endpoint> CaptureModel(CancellationToken cancellation,bool romOnly=false,Endpoint ownedEndpoint=null,Action retiringObserved=null,NumPadModel model=NumPadModel.GAM,bool allModels=false)
        {
            var rows=new List<Endpoint>();Exception metadataFailure=null;Guid guid;HidD_GetHidGuid(out guid);
            IntPtr set=SetupDiGetClassDevsW(ref guid,IntPtr.Zero,IntPtr.Zero,0x12);
            if(set==new IntPtr(-1))throw NativeError("Поиск NUM HID");
            try{
                for(uint index=0;;index++){
                    cancellation.ThrowIfCancellationRequested();
                    var info=new InterfaceData{Size=(uint)Marshal.SizeOf(typeof(InterfaceData))};
                    if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,index,ref info)){
                        if(Marshal.GetLastWin32Error()==259)break;throw NativeError("Перечень NUM HID");
                    }
                    uint size;var node=new DeviceData{Size=(uint)Marshal.SizeOf(typeof(DeviceData))};
                    SetupDiGetDeviceInterfaceDetailW(set,ref info,IntPtr.Zero,0,out size,ref node);
                    if(size<8||size>65536)throw new InvalidDataException("Неверный размер пути HID.");
                    IntPtr detail=Marshal.AllocHGlobal((int)size);string path;
                    try{
                        Marshal.WriteInt32(detail,IntPtr.Size==8?8:6);
                        if(!SetupDiGetDeviceInterfaceDetailW(set,ref info,detail,size,out size,ref node))throw NativeError("Путь NUM HID");
                        path=Marshal.PtrToStringUni(IntPtr.Add(detail,4));
                    }finally{Marshal.FreeHGlobal(detail);}
                    if(String.IsNullOrEmpty(path)||
                        (path.IndexOf(model==NumPadModel.GMS?"vid_0c45&pid_8006":"vid_0c45&pid_8007",StringComparison.OrdinalIgnoreCase)<0&&
                         (!allModels||path.IndexOf(model==NumPadModel.GMS?"vid_0c45&pid_8007":"vid_0c45&pid_8006",StringComparison.OrdinalIgnoreCase)<0)&&
                         path.IndexOf("vid_0c45&pid_7040",StringComparison.OrdinalIgnoreCase)<0))continue;
                    // During BOOT the previous exclusive USER request may
                    // still be completing. Observe only the new ROM paths;
                    // reopening that disappearing USER path can block or fail.
                    if(romOnly&&path.IndexOf("vid_0c45&pid_7040",StringComparison.OrdinalIgnoreCase)<0)continue;
                    if(IsRetiring(path)){if(retiringObserved!=null)retiringObserved();continue;}
                    var row=new Endpoint{Path=path};
                    bool owned=ownedEndpoint!=null&&ownedEndpoint.InPlaceIsp&&ownedEndpoint.IspCandidate&&
                        String.Equals(path,ownedEndpoint.Path,StringComparison.OrdinalIgnoreCase);
                    if(owned){
                        // The live proof already holds this USER collection
                        // exclusively. Reuse only its caps, then locate the
                        // current CM node below; never infer ISP from a PID.
                        row.Product=ownedEndpoint.Product;row.Revision=ownedEndpoint.Revision;row.Model=ownedEndpoint.Model;row.IdentityString=ownedEndpoint.IdentityString;
                        row.UsagePage=ownedEndpoint.UsagePage;row.Usage=ownedEndpoint.Usage;row.FeatureBytes=ownedEndpoint.FeatureBytes;row.InputBytes=ownedEndpoint.InputBytes;
                    }else{
                        // A stale/disappearing USER node must not abort the
                        // scan before the newly published ROM interface.
                        try{
                            using(var metadata=HidMetadataAccess.Inspect(path,cancellation)){
                                if(metadata.Error!=0)throw new Win32Exception(metadata.Error,"Коллекция NUM занята или недоступна (Win32 "+metadata.Error+").");
                                ReadMetadata(metadata.Handle,row);
                            }
                        }catch(Win32Exception error){metadataFailure=error;continue;}
                        catch(InvalidDataException error){metadataFailure=error;continue;}
                    }
                    if(row.Product==0x7040)row.Model=model;
                    Locate(row,node.DevInst);
                    if(owned){
                        row.InPlaceIsp=true;
                        if(!SameControlEndpoint(row,ownedEndpoint))throw new InvalidDataException("Подключение NUM изменилось после подтверждения BOOT.");
                    }
                    rows.Add(row);
                }
            }finally{SetupDiDestroyDeviceInfoList(set);}
            if(rows.Count==0&&metadataFailure!=null)throw metadataFailure;
            return rows;
        }
        private static Target SelectModel(List<Endpoint> rows,Endpoint expected,NumPadModel model=NumPadModel.GAM)
        {
            var result=new Target();
            foreach(var row in rows){
                // Ignore keyboard/LampArray collections, not an otherwise valid
                // NUM connected to a different USB hub or physical port.
                if(!row.Located||row.Model!=model)continue;
                if(row.RomControl){
                    if(result.Rom!=null)throw new InvalidDataException("Найдено несколько загрузчиков NUM. Оставьте подключённым один NumPad.");
                    result.Rom=row;
                }else if(row.UserControl){
                    if(result.User!=null)throw new InvalidDataException("Найдено несколько NumPad. Оставьте подключённым одно устройство.");
                    result.User=row;
                }
            }
            if(result.User==null&&result.Rom==null)return null;
            if(result.User!=null&&result.Rom!=null){
                // During the transition Windows may retain the old USER node
                // while publishing ROM on a new interface/address. It is only
                // the already selected USER node that may coexist with ROM.
                if(expected==null||expected.Rom||!SameControlEndpoint(result.User,expected))
                    throw new InvalidDataException("Одновременно найдены рабочий NUM и отдельный загрузчик. Оставьте подключённым один NumPad.");
            }
            result.Location=result.Rom??result.User;
            return result;
        }

        internal sealed class FeatureSession : IDisposable
        {
            private static readonly object RetiredGate=new object();
            private static readonly Dictionary<string,FeatureSession> RetiredPaths=new Dictionary<string,FeatureSession>(StringComparer.OrdinalIgnoreCase);
            // The intrusive root also survives a failed registration/allocation.
            // No pending request depends on a finalizable handle for its lifetime.
            private static FeatureSession retiredHead;
            private FeatureSession retiredNext;
            private readonly object ioGate=new object();
            private readonly IspFeatureTransport synchronous;
            private readonly string path;
            private readonly SafeFileHandle file;
            private readonly ushort inputBytes;
            private readonly ManualResetEvent signal;
            private readonly IntPtr request,buffer;
            private RegisteredWaitHandle retirementWait;
            private bool operationActive,pending,poisoned,disposed,freed,observing;
            internal Endpoint BoundEndpoint {get;private set;}
            internal ushort UserRevision {get;private set;}
            internal string UserIdentity {get;private set;}
            internal NumPadModel UserModel {get;private set;}
            internal Guid LayersContainer;
            internal static bool IsRetiring(string devicePath)
            {
                if(IspFeatureTransport.IsRetiring(devicePath))return true;
                lock(RetiredGate){
                    if(RetiredPaths.ContainsKey(devicePath))return true;
                    for(var current=retiredHead;current!=null;current=current.retiredNext)
                        if(String.Equals(current.path,devicePath,StringComparison.OrdinalIgnoreCase))return true;
                    return false;
                }
            }
            internal FeatureSession(Endpoint endpoint,bool ispProbe=false,CancellationToken cancellation=default(CancellationToken))
            {
                path=endpoint.Path;
                if(NumRomWorker.IsRetiring(path))throw new InvalidOperationException("Предыдущая передача NUM ещё завершается в Windows. Новая операция на этом подключении запрещена до её завершения.");
                if(ispProbe||endpoint.Rom){
                    synchronous=new IspFeatureTransport(endpoint,cancellation);BoundEndpoint=endpoint;return;
                }
                // Preserve the existing exclusive USER transport for settings
                // capture. All ISP traffic has the synchronous owner above.
                file=CreateFileW(endpoint.Path,0xc0000000u,0,IntPtr.Zero,3,0x40000000u,IntPtr.Zero);
                if(file.IsInvalid){
                    int error=Marshal.GetLastWin32Error();file.Dispose();
                    throw new Win32Exception(error,error==32||error==33?"Закройте другие программы, работающие с NUM, перед операцией.":"Не удалось открыть NUM для операции (Win32 "+error+").");
                }
                try{
                    var actual=new Endpoint{Path=endpoint.Path};ReadMetadata(file,actual);
                    if(actual.Product!=endpoint.Product||actual.UsagePage!=endpoint.UsagePage||actual.Usage!=endpoint.Usage||actual.FeatureBytes!=ReportBytes||
                        !actual.UserControl)throw new InvalidDataException("Коллекция NUM изменилась перед операцией.");
                    BoundEndpoint=endpoint;UserRevision=actual.Revision;UserIdentity=actual.IdentityString;UserModel=actual.Model;
                    inputBytes=actual.InputBytes;
                    signal=new ManualResetEvent(false);
                    request=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WindowsHidEventReader.Overlapped)));
                    buffer=Marshal.AllocHGlobal(ReportBytes);
                }catch{
                    if(buffer!=IntPtr.Zero)Marshal.FreeHGlobal(buffer);
                    if(request!=IntPtr.Zero)Marshal.FreeHGlobal(request);
                    if(signal!=null)signal.Dispose();file.Dispose();throw;
                }
            }
            private void ValidateSubmissionLocked(byte[] report,CancellationToken cancellation)
            {
                if(disposed||freed)throw new ObjectDisposedException("NUM FeatureSession");
                if(operationActive||poisoned)throw new InvalidOperationException("NUM FeatureSession уже завершён или занят; повторное использование запрещено.");
                cancellation.ThrowIfCancellationRequested();
                if(report==null||report.Length!=ReportBytes||report[0]!=0)throw new ArgumentException("NUM report65/ID0 required");
            }
            private bool SubmitLocked(byte[] report,bool receive)
            {
                operationActive=true;
                Marshal.Copy(report,0,buffer,ReportBytes);signal.Reset();
                Marshal.StructureToPtr(new WindowsHidEventReader.Overlapped{Event=signal.SafeWaitHandle.DangerousGetHandle()},request,false);
                bool complete=receive?
                    DeviceIoControl(file,0x000b0192,IntPtr.Zero,0,buffer,ReportBytes,IntPtr.Zero,request):
                    DeviceIoControl(file,0x000b0191,buffer,ReportBytes,IntPtr.Zero,0,IntPtr.Zero,request);
                int error=complete?0:Marshal.GetLastWin32Error();
                pending=!complete&&error==997;
                if(!complete&&!pending)throw new Win32Exception(error,"NUM Feature HID (Win32 "+error+")");
                return complete;
            }
            private void PinLocked()
            {
                lock(RetiredGate){
                    retiredNext=retiredHead;retiredHead=this;
                    try{if(!RetiredPaths.ContainsKey(path))RetiredPaths.Add(path,this);}catch(Exception){}
                }
            }
            private void UnpinLocked()
            {
                lock(RetiredGate){
                    FeatureSession prior=null,current=retiredHead;
                    while(current!=null&&!Object.ReferenceEquals(current,this)){prior=current;current=current.retiredNext;}
                    if(current!=null){if(prior==null)retiredHead=retiredNext;else prior.retiredNext=retiredNext;retiredNext=null;}
                    FeatureSession indexed;
                    if(RetiredPaths.TryGetValue(path,out indexed)&&Object.ReferenceEquals(indexed,this)){
                        FeatureSession replacement=null;
                        for(current=retiredHead;current!=null;current=current.retiredNext)
                            if(String.Equals(current.path,path,StringComparison.OrdinalIgnoreCase)){replacement=current;break;}
                        if(replacement==null)RetiredPaths.Remove(path);else RetiredPaths[path]=replacement;
                    }
                }
            }
            private void FreeLocked()
            {
                if(freed)return;
                if(pending||operationActive)throw new InvalidOperationException("Нельзя освободить незавершённый запрос NUM.");
                freed=true;
                Marshal.FreeHGlobal(buffer);Marshal.FreeHGlobal(request);signal.Dispose();file.Dispose();
            }
            private void CancelLocked()
            {
                // A failed cancellation, including ERROR_NOT_FOUND, says
                // nothing about completion. The owner remains pinned below.
                try{WindowsHidEventReader.CancelIoEx(file,request);}catch(Exception){}
            }
            private void ObservePendingLocked()
            {
                if(observing)return;
                observing=true;PinLocked();
                try{
                    retirementWait=ThreadPool.RegisterWaitForSingleObject(signal,RetiredReady,this,Timeout.Infinite,true);
                }catch(Exception){
                    // Registration failure deliberately keeps the static root
                    // and path guard. No polling or blocking drain is started.
                }
            }
            private static void RetiredReady(object state,bool timedOut)
            {
                var owner=(FeatureSession)state;
                try{
                    lock(owner.ioGate){
                        uint transferred;
                        bool completed=WindowsHidEventReader.GetOverlappedResult(owner.file,owner.request,out transferred,false);
                        int error=completed?0:Marshal.GetLastWin32Error();
                        // A signalled event with IO_INCOMPLETE is anomalous.
                        // Keep every resource and the path guard indefinitely.
                        if(!completed&&error==996)return;
                        owner.pending=false;
                        if(owner.retirementWait!=null){owner.retirementWait.Unregister(null);owner.retirementWait=null;}
                        if(owner.disposed)owner.FreeLocked();
                        owner.UnpinLocked();
                    }
                }catch(Exception){/* Keep the static owner on uncertain completion. */}
            }
            private void EndOperationLocked()
            {
                operationActive=false;
                if(pending){
                    poisoned=true;disposed=true;CancelLocked();ObservePendingLocked();
                }else if(disposed)FreeLocked();
            }
            private byte[] Exchange(byte[] report,bool receive,CancellationToken cancellation,int timeout)
            {
                bool started=false;
                try{
                    bool complete;
                    lock(ioGate){
                        // Set before submission: even a native exception must
                        // release the managed operation reservation in finally.
                        ValidateSubmissionLocked(report,cancellation);
                        started=true;complete=SubmitLocked(report,receive);
                    }
                    if(!complete){
                        int wake=WaitHandle.WaitAny(new WaitHandle[]{signal,cancellation.WaitHandle},timeout);
                        if(wake==1)throw new OperationCanceledException(cancellation);
                        if(wake==WaitHandle.WaitTimeout)throw new TimeoutException("NUM не завершил передачу HID вовремя.");
                    }
                    lock(ioGate){
                        uint transferred;
                        bool completed=WindowsHidEventReader.GetOverlappedResult(file,request,out transferred,false);
                        int error=completed?0:Marshal.GetLastWin32Error();
                        if(completed||error!=996)pending=false;
                        if(!completed&&error==996)throw new IOException("Windows ещё не завершила передачу NUM. Новая операция на этом подключении пока недоступна.");
                        if(!completed)throw new Win32Exception(error,"Завершение NUM Feature HID (Win32 "+error+")");
                        if(receive){
                            if(transferred!=ReportBytes&&transferred!=ReportBytes-1)throw new InvalidDataException("Неверная длина ответа NUM HID.");
                            var result=new byte[ReportBytes];Marshal.Copy(buffer,result,0,ReportBytes);
                            if(result[0]!=0)throw new InvalidDataException("Неверный Report ID ответа NUM.");return result;
                        }
                        return null;
                    }
                }finally{
                    if(started)lock(ioGate)EndOperationLocked();
                }
            }
            internal byte[] Get(CancellationToken cancellation,int timeout=IoTimeoutMs)
            {return synchronous!=null?synchronous.Exchange(new byte[ReportBytes],true,cancellation,timeout):Exchange(new byte[ReportBytes],true,cancellation,timeout);}
            internal void Set(byte[] report,CancellationToken cancellation,int timeout=IoTimeoutMs)
            {if(synchronous!=null)synchronous.Exchange(report,false,cancellation,timeout);else Exchange(report,false,cancellation,timeout);}
            internal bool CanContinue {get{lock(ioGate)return !disposed&&!freed&&!poisoned&&!pending&&!operationActive;}}
            internal byte[] ReadInput(CancellationToken cancellation,WaitHandle commandReady=null,WaitHandle layersReady=null)
            {
                if(synchronous!=null||inputBytes!=ReportBytes)
                    throw new InvalidOperationException("NUM event input requires its confirmed USER report65 collection.");
                bool started=false,cancelled=false,commandWaiting=false;
                try{
                    bool complete;
                    lock(ioGate){
                        ValidateSubmissionLocked(new byte[ReportBytes],cancellation);started=true;operationActive=true;
                        signal.Reset();
                        Marshal.StructureToPtr(new WindowsHidEventReader.Overlapped{Event=signal.SafeWaitHandle.DangerousGetHandle()},request,false);
                        complete=WindowsHidEventReader.ReadFile(file,buffer,ReportBytes,IntPtr.Zero,request);
                        int error=complete?0:Marshal.GetLastWin32Error();pending=!complete&&error==997;
                        if(!complete&&!pending)throw new Win32Exception(error,"NUM input HID (Win32 "+error+")");
                    }
                    if(!complete){
                        WaitHandle first=commandReady??layersReady;
                        var handles=first==null?new WaitHandle[]{signal,cancellation.WaitHandle}:
                            commandReady!=null&&layersReady!=null?new WaitHandle[]{signal,cancellation.WaitHandle,commandReady,layersReady}:
                            new WaitHandle[]{signal,cancellation.WaitHandle,first};
                        int wake=WaitHandle.WaitAny(handles);
                        if(wake!=0){
                            cancelled=wake==1;
                            commandWaiting=wake>=2;
                            lock(ioGate)CancelLocked();
                            // A cancellation request does not own completion. Drain the
                            // exact OVERLAPPED before normal Feature traffic can resume.
                            // Uncertain completion is retained by the existing path guard.
                            signal.WaitOne(1000);
                        }
                    }
                    lock(ioGate){
                        uint transferred;
                        bool done=WindowsHidEventReader.GetOverlappedResult(file,request,out transferred,false);
                        int error=done?0:Marshal.GetLastWin32Error();
                        if(done||error!=996)pending=false;
                        if(cancelled||cancellation.IsCancellationRequested)throw new OperationCanceledException(cancellation);
                        // A report which won the cancellation race is still delivered.
                        if(commandWaiting&&!done&&error==995)return null;
                        if(!done)throw new Win32Exception(error,"Завершение входного события NUM HID (Win32 "+error+")");
                        if(transferred!=ReportBytes)throw new InvalidDataException("Неверная длина входного события NUM HID.");
                        byte[] result=new byte[ReportBytes];Marshal.Copy(buffer,result,0,ReportBytes);
                        if(result[0]!=0)throw new InvalidDataException("Неверный Report ID входного события NUM.");
                        return result;
                    }
                }finally{if(started)lock(ioGate)EndOperationLocked();}
            }
            internal byte[] ProbeRom(CancellationToken cancellation)
            {
                if(synchronous==null)throw new InvalidOperationException("CMD01 requires its native ISP owner.");
                return synchronous.Exchange(Command(1),true,cancellation,IoTimeoutMs,true);
            }
            public void Dispose()
            {
                if(synchronous!=null){synchronous.Dispose();return;}
                lock(ioGate){
                    if(disposed)return;
                    disposed=true;poisoned=true;
                    if(pending){CancelLocked();if(!operationActive)ObservePendingLocked();}
                    else if(!operationActive)FreeLocked();
                }
            }
        }
        internal static bool IsRetiring(string path){return FeatureSession.IsRetiring(path);}

        private static byte[] Command(byte operation)
        {var report=new byte[ReportBytes];report[1]=operation;report[2]=0xaa;report[3]=0x55;return report;}
        private static void Put32(byte[] report,int offset,uint value)
        {for(int i=0;i<4;i++)report[offset+i]=(byte)(value>>(8*i));}
        private static bool Ack(byte[] report,byte operation)
        {
            if(report==null||report.Length!=ReportBytes||report[0]!=0||report[1]!=operation||report[2]!=0xaa||report[3]!=0x55||report[4]!=0)return false;
            if(operation==1){
                if(report[9]!=0x20||report[11]!=0||report[12]!=0)return false;
                if(report[10]==2)return true;
                if(report[10]!=3)return false;
                for(int i=5;i<=8;i++)if(report[i]!=0xfa)return false;
                return report[13]==0&&report[14]==0&&
                    (report[15]==0&&report[16]==0||report[15]==0x5a&&report[16]==0x5a);
            }
            for(int i=5;i<=8;i++)if(report[i]!=0xfa)return false;return true;
        }
        private static bool RomIdentity(Endpoint endpoint,byte[] report)
        {
            if(endpoint==null||!Ack(report,1))return false;
            if(!endpoint.IspCandidate)return false;
            if(report[10]==2)return true;
            // The stock GAM archive confirms 20 03 / 00 00 5A 5A on
            // 8007 MI_02. MEDVED uses the same ROM with options 00 00 00 00.
            return endpoint.FeatureBytes==ReportBytes&&endpoint.Usage==1&&
                (endpoint.Product==0x7040&&endpoint.UsagePage==0x000c||
                 endpoint.Product==0x8007&&endpoint.UsagePage==0xff13);
        }
        private static void Pause(int milliseconds,CancellationToken cancellation)
        {if(cancellation.WaitHandle.WaitOne(milliseconds))throw new OperationCanceledException(cancellation);}
        private static bool Reenumerating(Win32Exception error)
        {
            int code=error.NativeErrorCode;
            return code==2||code==3||code==6||code==21||code==31||code==995||code==1167;
        }
        private static byte[] ReceiveAck(FeatureSession session,byte operation,int tries,CancellationToken cancellation)
        {
            Exception last=null;byte[] lastReply=null;
            for(int i=0;i<tries;i++){
                try{
                    byte[] reply=session.Get(cancellation);
                    if(Ack(reply,operation)&&(operation!=1||RomIdentity(session.BoundEndpoint,reply)))return reply;
                    lastReply=reply;
                    last=null;
                }catch(Win32Exception error){last=error;}
                if(i+1<tries)Pause(100,cancellation);
            }
            throw new InvalidDataException("NUM ROM не подтвердил команду "+operation.ToString("X2")+"."+
                (lastReply==null?"":" Последний ответ: "+BitConverter.ToString(lastReply,1,Math.Min(16,lastReply.Length-1))+"."),last);
        }
        private static byte[] SendCommand(FeatureSession session,byte[] command,byte operation,CancellationToken cancellation)
        {session.Set(command,cancellation);return ReceiveAck(session,operation,10,cancellation);}
        private static void ConfirmUser(FeatureSession session,CancellationToken cancellation)
        {
            string gmsVersion;
            if(session.UserModel==NumPadModel.GMS)GmsNativeSession.RequireCertain(session.BoundEndpoint.Path);
            if(session.UserModel==NumPadModel.GMS&&!GmsImageProof.TryIdentity(session.UserIdentity,session.UserRevision,out gmsVersion))
                throw new NotSupportedException("Настройки доступны после установки прошивки GMS МЕДВЕДЬ. Штатный переход в BOOT доступен отдельно.");
            byte[] previous=session.Get(cancellation);
            if(session.BoundEndpoint.Model==NumPadModel.GMS&&previous[1]>=1&&previous[1]<=7&&previous[2]==0xaa&&previous[3]==0x55)
                throw new InvalidDataException("GMS уже отвечает как загрузчик. Настройки USER не запрашивались; используйте живой штатный сеанс BOOT.");
            // Stock raw payloads take precedence over command decoding. The
            // last acknowledged PROFILE/OWNER begin can still be awaiting raw
            // bytes even after another application has closed its handle.
            if(previous[1]==4&&(previous[2]==0x13||previous[2]==0x23))
                throw new InvalidDataException("NUM ожидает завершения передачи RGB другой программы. Завершите её или переподключите NUM перед BOOT.");
            // Selected NUM1.4.1 read_user(op=info), not the obsolete MVDN6KOK
            // signature. This request changes only its SRAM reply, never RGB.
            var query=new byte[ReportBytes];query[1]=4;query[2]=0x7d;query[4]=1;
            Buffer.BlockCopy(Encoding.ASCII.GetBytes("MVR2"),0,query,5,4);
            session.Set(query,cancellation);
            var expected=(byte[])query.Clone();Buffer.BlockCopy(Encoding.ASCII.GetBytes("MVD2"),0,expected,5,4);
            expected[11]=1;expected[13]=48;expected[17]=expected[21]=expected[31]=1;
            byte[] reply=session.Get(cancellation);
            for(int i=0;i<ReportBytes;i++)if(reply[i]!=expected[i])
                throw new InvalidDataException("NUM не подтвердил точную управляющую прошивку MVR2. BOOT не отправлен.");
        }
        private static bool HasRomHeader(byte[] report)
        {return report.Length==ReportBytes&&report[0]==0&&report[1]>=1&&report[1]<=7&&report[2]==0xaa&&report[3]==0x55&&report[4]==0;}

        private static bool IdleRomVersion(Endpoint endpoint,byte[] report)
        {
            if(endpoint.Model==NumPadModel.GAM)
                return RomIdentity(endpoint,report)||Ack(report,6)&&NumFirmwareImage.U32(report,9)<=UInt16.MaxValue;
            return HasRomHeader(report)&&report[1]==1&&NumFirmwareImage.U32(report,5)==0xfafafafau&&NumFirmwareImage.U32(report,9)==0x320u;
        }

        private static InvalidDataException UnfinishedNumRom()
        {return new InvalidDataException("Загрузчик NUM не подтвердил свободное состояние. Переподключите NumPad в BOOT перед записью.");}

        private static Endpoint FindProgramRom(Target target,CancellationToken token)
        {
            if(target==null)return null;
            if(target.Rom!=null)return target.Rom;
            var endpoint=target.User;
            if(endpoint==null)return null;
            // Windows can keep the old USER descriptor after an in-place BOOT.
            // GET alone cannot be consumed as program data.
            using(var session=new FeatureSession(endpoint,false,token)){
                byte[] reply=session.Get(token);
                if(!HasRomHeader(reply))return null;
                if(!IdleRomVersion(endpoint,reply))throw UnfinishedNumRom();
            }
            endpoint.InPlaceIsp=true;
            return endpoint;
        }

        private static void CheckDirectGamRom(FeatureSession session,CancellationToken token)
        {
            byte[] reply=session.Get(token);
            if(IdleRomVersion(session.BoundEndpoint,reply))return;
            if(session.BoundEndpoint.Product==0x7040){
                int i=0;
                while(i<17&&reply[i]==0)i++;
                if(i==17)return;
            }
            throw UnfinishedNumRom();
        }

        private static byte[] ConfirmRom(FeatureSession session,CancellationToken cancellation)
        {
            // Exact GAM/NUM route in NUM FLASHER ALPHA0.19: request CMD01,
            // then validate its reply. A preceding cached GET alone is not an idle
            // state contract and cannot identify an unfinished transaction.
            byte[] reply=session.ProbeRom(cancellation);
            if(Ack(reply,1)&&RomIdentity(session.BoundEndpoint,reply))return reply;
            throw new InvalidDataException("NUM ROM не подтвердил команду 01. Последний ответ: "+
                BitConverter.ToString(reply,1,16)+".");
        }
        private static void Progress(Action<int,string> callback,int value,string text)
        {
            // A closed UI cannot interrupt a committed raw programming stream.
            if(callback!=null)try{callback(value,text);}catch(Exception){}
        }
        internal static Task<NumDeviceStatus> DiscoverReadOnly(CancellationToken cancellation,Endpoint ownedEndpoint=null)
        {
            NumPadModel model=ownedEndpoint==null?SelectedModel:ownedEndpoint.Model;
            return Task.Run(delegate{
                bool held=false;BeforeOrdinaryOperation();
                try{
                    OperationGate.Wait(cancellation);held=true;
                    bool retiring=false;
                    var rows=CaptureModel(cancellation,false,ownedEndpoint,delegate{retiring=true;},model,ownedEndpoint==null);
                    if(retiring)return new NumDeviceStatus(false,false,"","Предыдущая передача NUM ещё завершается в Windows. Дождитесь её окончания.","busy");
                    NumPadModel? detected=null;int users=0;bool hasRom=false;
                    foreach(var row in rows){
                        if(row.RomControl)hasRom=true;
                        else if(row.UserControl){users++;detected=row.Model;}
                    }
                    if(users!=1||hasRom||ownedEndpoint!=null)detected=null;
                    if(detected.HasValue)model=detected.Value;
                    Target target=SelectModel(rows,ownedEndpoint,model);
                    if(target==null)return new NumDeviceStatus(false,false,"","NUM не подключён.","absent");
                    if(model==NumPadModel.GMS)GmsNativeSession.RequireCertain(target.Location.Path);
                    if(target.Rom!=null){
                        return new NumDeviceStatus(false,true,"",target.Rom.InPlaceIsp?
                            "Найден BOOT NumPad на исходном интерфейсе. Сеанс будет проверен перед записью.":
                            "Найдена коллекция NUM ROM 7040. Загрузчик будет проверен перед записью.","rom");
                    }
                    if(ownedEndpoint!=null)return new NumDeviceStatus(false,false,"","Подтверждённое подключение BOOT NUM изменилось.");
                    if(target.User==null)return new NumDeviceStatus(false,false,"","Управляющая коллекция NumPad не подтверждена.");
                    // Background USB notifications are metadata-only: even an
                    // otherwise read-only MVR2 SET could be a foreign OwnerDraw
                    // raw block. Probe only during an explicit exclusive action.
                    string version=NumFirmwareImage.UserVersion(model,target.User.Revision,target.User.IdentityString);
                    return new NumDeviceStatus(true,true,version,"Найдена управляющая коллекция NumPad "+model+".","user",detected);
                }catch(OperationCanceledException){throw;}
                catch(Exception error){return new NumDeviceStatus(false,false,"",error.Message);}
                finally{if(held)OperationGate.Release();AfterOrdinaryOperation();}
            });
        }
        private Task Start(CancellationToken cancellation,Action<CancellationToken> operation,bool macroStream=false,bool tryLayers=false)
        {
            CancellationTokenSource linked;
            lock(gate){
                if(disposed)throw new ObjectDisposedException("NumRomWorker");
                if(active)throw new InvalidOperationException("Операция NUM уже выполняется.");
                linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,stop.Token);active=true;
            }
            try{return Task.Run(delegate{
                bool held=false;
                if(!macroStream&&!tryLayers)BeforeOrdinaryOperation();
                try{
                    if(macroStream&&OrdinaryNumOperationPending)throw new OperationCanceledException(linked.Token);
                    if(tryLayers){
                        if(OrdinaryNumOperationPending||!OperationGate.Wait(0,linked.Token))throw new NumLayersLinkException(4);
                    }else OperationGate.Wait(linked.Token);
                    held=true;
                    if(tryLayers&&OrdinaryNumOperationPending)throw new NumLayersLinkException(4);
                    if(macroStream&&OrdinaryNumOperationPending)throw new OperationCanceledException(linked.Token);
                    operation(linked.Token);
                }
                finally{
                    if(held)OperationGate.Release();linked.Dispose();
                    lock(gate){active=false;if(disposed)stop.Dispose();}
                    if(!macroStream&&!tryLayers)AfterOrdinaryOperation();
                }
            });}catch{linked.Dispose();lock(gate){active=false;if(disposed)stop.Dispose();}throw;}
        }
        internal async Task<NumRgbDiagnostic> ReadRgbDiagnostic(CancellationToken cancellation)
        {
            NumRgbDiagnostic result=null;
            await Start(cancellation,delegate(CancellationToken token){
                // Explicit USER-only observation. There is deliberately no
                // EnterBoot, ROM query, settings write or retry of the SET.
                Target target=Select(Capture(token),null);
                if(target==null||target.User==null||target.Rom!=null)
                    throw new InvalidDataException("Диагностика RGB доступна только через управляющий USER-интерфейс NUM 8007.");
                Endpoint source=target.User;
                Target current=Select(Capture(token),source);
                if(current==null||current.User==null||current.Rom!=null||!String.Equals(current.User.Path,source.Path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Подключение NUM изменилось перед диагностикой RGB.");
                using(var session=new FeatureSession(source)){
                    ConfirmUser(session,token);token.ThrowIfCancellationRequested();
                    var request=new byte[ReportBytes];request[1]=4;request[2]=0x7c;request[3]=9;request[4]=1;
                    Buffer.BlockCopy(Encoding.ASCII.GetBytes("MRG3"),0,request,5,4);
                    session.Set(request,token);
                    byte[] reply=session.Get(token);
                    for(int i=0;i<=8;i++)if(reply[i]!=request[i])
                        throw new InvalidDataException("NUM вернул ответ другой команды вместо диагностики RGB.");
                    if(reply[9]==0){
                        result=new NumRgbDiagnostic(false,"Эта прошивка NUM не поддерживает диагностику RGB. Нужна прошивка с диагностическим ответом MRG3 op9.",null);
                        return;
                    }
                    if(reply[9]!=1||reply[10]!=1||reply[11]!=48||reply[12]!=21)
                        throw new InvalidDataException("Неизвестная версия или длина диагностического ответа NUM RGB.");
                    for(int i=13;i<=16;i++)if(reply[i]!=0)
                        throw new InvalidDataException("Неверные резервные поля диагностического ответа NUM RGB.");
                    var snapshot=new byte[48];Buffer.BlockCopy(reply,17,snapshot,0,snapshot.Length);
                    // Keep raw values, including unexpected states, for the
                    // diagnostic record; do not infer a visible LED colour.
                    result=new NumRgbDiagnostic(true,"Диагностика RGB NUM прочитана. Счётчики R/G/B относятся к плану PWM, а не к измеренному цвету светодиода.",snapshot);
                }
            }).ConfigureAwait(false);
            return result;
        }
        internal async Task<NumRgbDiagnostic> ReadBoardGpioSnapshot(CancellationToken cancellation)
        {
            NumRgbDiagnostic result=null;
            await Start(cancellation,delegate(CancellationToken token){
                // Manual USER-only schema2 query. The legacy schema1 method
                // above keeps its exact request and reserved-field contract.
                Target target=Select(Capture(token),null);
                if(target==null||target.User==null||target.Rom!=null)
                    throw new InvalidDataException("Снимок GPIO доступен только через управляющий USER-интерфейс NUM 8007.");
                Endpoint source=target.User;
                Target current=Select(Capture(token),source);
                if(current==null||current.User==null||current.Rom!=null||!String.Equals(current.User.Path,source.Path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Подключение NUM изменилось перед чтением GPIO.");
                using(var session=new FeatureSession(source)){
                    ConfirmUser(session,token);token.ThrowIfCancellationRequested();
                    var request=new byte[ReportBytes];request[1]=4;request[2]=0x7c;request[3]=9;request[4]=1;request[9]=1;
                    Buffer.BlockCopy(Encoding.ASCII.GetBytes("MRG3"),0,request,5,4);
                    session.Set(request,token);
                    byte[] reply=session.Get(token);
                    if(reply.Length!=ReportBytes)throw new InvalidDataException("Неверная длина ответа GPIO NUM.");
                    for(int i=0;i<=8;i++)if(reply[i]!=request[i])
                        throw new InvalidDataException("NUM вернул ответ другой команды вместо снимка GPIO.");
                    if(reply[9]==0){
                        result=new NumRgbDiagnostic(false,"Эта прошивка NUM не поддерживает расширенный снимок GPIO MRG3 op9 schema2.",null);
                        return;
                    }
                    if(reply[9]!=1||reply[10]!=2||reply[11]!=48||reply[12]!=21)
                        throw new InvalidDataException("Неизвестная версия или длина снимка GPIO NUM.");
                    uint gpio3Data=NumFirmwareImage.U32(reply,13);
                    var snapshot=new byte[48];Buffer.BlockCopy(reply,17,snapshot,0,snapshot.Length);
                    result=new NumRgbDiagnostic(true,"Снимок GPIO0–3 NUM прочитан. Значения регистров не определяют назначение контактов или измеренный цвет светодиодов.",snapshot,gpio3Data);
                }
            }).ConfigureAwait(false);
            return result;
        }
        private static Endpoint EnterBoot(CancellationToken cancellation,Action<int,string> progress,Action<FeatureSession,Endpoint> beforeBoot=null)
        {
            // Settings preservation belongs to Program. BOOT uses the
            // original FIX04 Feature request on the GAM MI_02 interface.
            if(beforeBoot!=null){
                Target target=SelectModel(CaptureModel(cancellation),null);
                if(target==null||target.User==null||target.Rom!=null)
                    throw new IOException("Для сохранения текущих настроек перед записью нужен рабочий NUM.");
                using(var session=new FeatureSession(target.User)){
                    ConfirmUser(session,cancellation);beforeBoot(session,target.User);
                }
            }
            return BootFix04(cancellation,progress);
        }
        internal Task Boot(CancellationToken cancellation,Action<int,string> progress,PreservationContext previous,string recoveryRoot)
        {
            if(Model==NumPadModel.GMS)return GmsBoot(cancellation,progress,previous,recoveryRoot);
            return Start(cancellation,delegate(CancellationToken token){
                if(previous!=null)previous.Dispose();
                BootFix04(token,progress,delegate(Endpoint endpoint,FeatureSession session){
                    preservation=new PreservationContext(endpoint,session,null,false);
                });
                StoppedInRom=true;
                Progress(progress,100,"NUM переведён в BOOT штатной командой FIX04. Загрузчик подтвердил CMD01.");
            });
        }
        private void ProgramRom(FeatureSession session,NumFirmwareImage image,CancellationToken token,Action<int,string> progress)
        {
            byte[] version=ConfirmRom(session,token);
            var password=Command(2);password[5]=0x12;password[6]=0x34;password[7]=0x56;password[8]=0x78;
            Progress(progress,8,"Подтверждение NUM ROM.");SendCommand(session,password,2,token);
            // CS0 may change Code Options. Commit before that first change,
            // so STOP/shutdown drains CS0, BEGIN, raw data and ACK/SUM16.
            Progress(progress,10,"Запись NUM. Не отключайте устройство.");
            lock(gate){token.ThrowIfCancellationRequested();programmingCommitted=true;}
            if(version[15]!=0||version[16]!=0)SendCommand(session,Command(3),3,CancellationToken.None);
            var begin=Command(5);Put32(begin,5,0);Put32(begin,9,NumFirmwareImage.ImageBytes/NumFirmwareImage.BlockBytes);
            SendCommand(session,begin,5,CancellationToken.None);
            const int blocks=NumFirmwareImage.ImageBytes/NumFirmwareImage.BlockBytes;
            for(int index=0;index<blocks;index++){
                session.Set(image.Block(index),CancellationToken.None);
                if((index&15)==15)Progress(progress,10+(index+1)*75/blocks,token.IsCancellationRequested?
                    "Завершаем начатую запись; NUM останется в ROM.":"Запись NUM. Не отключайте устройство.");
            }
            byte[] done=ReceiveAck(session,5,25,CancellationToken.None);
            if(NumFirmwareImage.U32(done,61)!=image.LastWord||((uint)done[9]|((uint)done[10]<<8))!=image.Sum16)
                throw new InvalidDataException("Итоговые SUM16 или последнее слово NUM не совпали с образом. NUM оставлен в ROM.");
            byte[] checksum=SendCommand(session,Command(6),6,CancellationToken.None);
            if(((uint)checksum[9]|((uint)checksum[10]<<8))!=image.Sum16)
                throw new InvalidDataException("SUM16 NUM после записи не совпала с образом. NUM оставлен в ROM.");
            Progress(progress,92,"Запись NUM подтверждена ACK и SUM16.");
        }
        internal Task Clean(CancellationToken cancellation,Action<int,string> progress,PreservationContext previous=null)
        {
            if(Model==NumPadModel.GMS)return GmsClean(cancellation,progress,previous);
            return Start(cancellation,delegate(CancellationToken token){
                var old=TakePreservation();if(old!=null)old.Dispose();
                lock(gate)programmingCommitted=false;StoppedInRom=false;
                Endpoint endpoint;
                FeatureSession session;
                if(previous!=null){
                    // An explicit clear may reuse only its live ISP session,
                    // never its old RGB data or preservation permission.
                    var confirmed=ConfirmPreservation(previous,token);
                    endpoint=confirmed.endpoint;session=confirmed.session;confirmed.session=null;
                }else{
                    endpoint=EnterBoot(token,progress);session=new FeatureSession(endpoint);
                }
                try{
                    ProgramRom(session,NumFirmwareImage.Erased(),token,progress);
                    var raw=new byte[NumPreservedRgb.Bytes];for(int i=0;i<raw.Length;i++)raw[i]=0xff;
                    preservation=new PreservationContext(endpoint,session,new NumPreservedRgb(raw),true);session=null;
                    // Full clear intentionally has no RETURN. The live proof
                    // authorizes only blank settings on the next installation.
                    StoppedInRom=true;
                    Progress(progress,100,"NUM полностью очищен, ACK и SUM16 совпали. Устройство оставлено в BOOT.");
                }finally{if(session!=null)session.Dispose();}
            });
        }
        internal Task Program(NumFirmwareImage image,CancellationToken cancellation,Action<int,string> progress,
            PreservationContext previous,string recoveryRoot,Func<NumPadModel,bool> confirmDefaults)
        {
            if(image==null)throw new ArgumentNullException("image");
            if(image.Model!=Model)throw new InvalidDataException("Выбран образ другой модели NumPad.");
            if(Model==NumPadModel.GMS)return GmsProgram(image,cancellation,progress,previous,recoveryRoot,confirmDefaults);
            // Validate the target before BOOT, including the two FF-only NVM
            // slots. A filename or vector range cannot establish a layout.
            bool inputConfigTarget;
            {
                byte[] targetBytes=image.CopyBytes();NumPreservedRgb.CheckTarget(targetBytes);
                inputConfigTarget=NumFirmwareImage.U32(targetBytes,NumPreservedRgb.MarkerAddress+12)>=3u;
            }
            return Start(cancellation,delegate(CancellationToken token){
                lock(gate)programmingCommitted=false;StoppedInRom=false;
                Endpoint direct=previous==null?FindProgramRom(Select(Capture(token),null),token):null;
                PreservationContext context=direct==null?PreparePreservation(previous,image,recoveryRoot,token,progress):
                    new PreservationContext(direct,new FeatureSession(direct,true,token),null,false);
                bool defaults=!context.CanInstall;
                NumPreservedRgb snapshot=context.rgb;NumLegacyRgb legacy=context.legacy;Endpoint endpoint=context.endpoint;
                byte[] expected;
                try{
                    if(defaults){
                        CheckDirectGamRom(context.session,token);
                        ConfirmRom(context.session,token);
                        ConfirmNumDefaults(confirmDefaults,token);
                        snapshot=NumPreservedRgb.FromImage(image);
                    }
                    expected=legacy==null?snapshot.Raw:legacy.ExpectedNvm();
                    NumFirmwareImage merged=defaults?image:legacy==null?image.WithRgb(snapshot.Raw):image.WithLegacyJournal(legacy.Raw);
                    if(!defaults&&context.RecoveryImageSha!=merged.Sha256){
                        if(legacy==null)snapshot.SaveRecovery(recoveryRoot,image,merged,endpoint.Hub,endpoint.Port,endpoint.Device,token);
                        else legacy.SaveRecovery(recoveryRoot,image,merged,endpoint.Hub,endpoint.Port,endpoint.Device,token);
                    }
                    if(legacy!=null)Progress(progress,7,"Установка NUM без отдельной очистки. Прежний RGB сохранён в резерве; подсветку нового формата потребуется настроить.");
                    ProgramRom(context.session,merged,token,progress);
                    if(token.IsCancellationRequested){StoppedInRom=true;throw new OperationCanceledException("Запись и SUM16 завершены. По запросу остановки NUM оставлен в ROM без возврата в USER.",token);}
                    try{context.session.Set(Command(7),CancellationToken.None);}
                    catch(Win32Exception){}
                    catch(TimeoutException){}
                }finally{context.Dispose();}
                // RETURN has no ACK; success requires USER on the same port.
                var returned=Stopwatch.StartNew();
                while(returned.ElapsedMilliseconds<12000){
                    try{
                        Target user=Select(Capture(CancellationToken.None),endpoint);
                        if(user!=null&&user.User!=null&&user.Rom==null){
                            using(var session=new FeatureSession(user.User)){
                                ConfirmUser(session,CancellationToken.None);
                                byte[] actual=ReadNvm(session,CancellationToken.None);
                                if(!NumPreservedRgb.Equal(expected,actual))
                                    throw new IOException(defaults?"GAM вернулся в рабочий режим, но настройки отличаются от образа.":
                                        "NUM запустился, но RGB-память отличается от подготовленного образа. Резерв находится в Data/NumRecovery.");
                                NumRgbState actualState=RgbInfo(session,CancellationToken.None);
                                if(legacy==null)snapshot.Match(actualState);
                                else{
                                    if(actualState.ValidMask!=0||actualState.Busy||actualState.ObjectJob||actualState.Error!=0)
                                        throw new IOException("NUM не подтвердил начальное состояние нового RGB-формата.");
                                    for(int p=0;p<3;p++)if(actualState.Enabled[p])throw new IOException("NUM не подтвердил выключенное начальное состояние нового RGB-формата.");
                                }
                                NumInputState actualInput=InputRead(session,CancellationToken.None);
                                if(legacy==null)snapshot.MatchConfig(actualInput,inputConfigTarget);
                                else NumPreservedRgb.MatchDefaultConfig(actualInput,inputConfigTarget);
                            }
                            Progress(progress,100,defaults?"GAM прошит из BOOT. SUM16, запуск и начальные настройки проверены.":
                                legacy==null?"NUM записан, SUM16 совпала, сохранённая RGB-память проверена чтением.":
                                "NUM записан, SUM16 и журнал RGB проверены чтением. Прежние данные сохранены в Data/NumRecovery; подсветку нового формата нужно настроить.");return;
                        }
                    }catch(Win32Exception error){if(!Reenumerating(error))throw;}
                    Pause(120,CancellationToken.None);
                }
                throw new TimeoutException("SUM16 NUM совпала, но возврат NUM в рабочий режим не подтверждён за 12 секунд.");
            });
        }
        // WM_QUERYENDSESSION and the CS0/BEGIN commit share this gate. Either
        // stop wins before the first change, or shutdown observes the transaction;
        // checking a bool and cancelling later would leave a check/use race.
        private void ConfirmNumDefaults(Func<NumPadModel,bool> confirm,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(confirm==null||!confirm(Model))throw new OperationCanceledException(token);
            token.ThrowIfCancellationRequested();
        }

        internal bool TryStopBeforeProgramming()
        {lock(gate){if(programmingCommitted)return false;if(!disposed)stop.Cancel();return true;}}
        public void Dispose()
        {lock(gate){if(disposed)return;disposed=true;stop.Cancel();if(!active)stop.Dispose();}}
    }
}
