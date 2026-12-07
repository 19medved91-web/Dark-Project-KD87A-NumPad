using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl.Firmware
{
    internal sealed class NumLightingState
    {
        public bool Supported {get;internal set;}
        public bool Preferred {get;internal set;}
        public bool Allowed {get;internal set;}
        public bool Active {get;internal set;}
        public bool Pending {get;internal set;}
        public uint Epoch {get;internal set;}
        public string Message {get;internal set;}
        internal string ControlPath;
        internal Guid Container;
        internal NumRomWorker.Endpoint ControlEndpoint;
    }

    internal sealed partial class NumRomWorker
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LightingPropertyKey {internal Guid Format;internal uint Id;}
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set,ref DeviceData device,
            ref LightingPropertyKey key,out uint type,byte[] data,uint size,out uint needed,uint flags);

        [DllImport("hid.dll",ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetFeature(SafeFileHandle file,[In,Out] byte[] report,int length);
        [DllImport("hid.dll",ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_SetFeature(SafeFileHandle file,[In] byte[] report,int length);
        [DllImport("kernel32.dll",ExactSpelling=true)] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
        private static extern SafeFileHandle OpenThread(uint access,[MarshalAs(UnmanagedType.Bool)] bool inherit,uint id);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CancelSynchronousIo(SafeFileHandle thread);

        private const byte LampControlReportId=6;

        private static bool ReadLampAutonomous(SafeFileHandle file,int reportBytes,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var report=new byte[reportBytes];
            report[0]=LampControlReportId;
            report[1]=0xff;
            if(!HidD_GetFeature(file,report,report.Length))throw NativeError("Чтение автономного режима LampArray");
            token.ThrowIfCancellationRequested();
            if(report[0]!=LampControlReportId||report[1]>1)
                throw new InvalidDataException("Устройство не подтвердило режим LampArray.");
            return report[1]==1;
        }

        internal static Task<bool> SetNumLampAutonomous(HidLampEntry lamp,bool autonomous,CancellationToken token)
        {
            if(lamp==null||lamp.Target!=2||(lamp.Product!=0x8006&&lamp.Product!=0x8007))
                throw new ArgumentException("Коллекция LampArray NumPad не подтверждена.");
            return SetLampAutonomous(lamp,autonomous,token);
        }

        internal static Task<bool> SetKdLampAutonomous(HidLampEntry lamp,bool autonomous,CancellationToken token)
        {
            if(lamp==null||lamp.Target!=1||lamp.Product!=0x8009)
                throw new ArgumentException("Коллекция LampArray KD87A не подтверждена.");
            return SetLampAutonomous(lamp,autonomous,token);
        }

        private static Task<bool> SetLampAutonomous(HidLampEntry lamp,bool autonomous,CancellationToken token)
        {
            if(lamp.Vendor!=0x0c45||
                lamp.ContainerId==Guid.Empty||String.IsNullOrEmpty(lamp.Path)||!lamp.Path.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Коллекция LampArray не подтверждена.");
            return Task.Run(delegate {
                using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
                using(var thread=OpenThread(1,false,GetCurrentThreadId())){
                    if(thread.IsInvalid)throw NativeError("Подготовка отмены операции LampArray");
                    deadline.CancelAfter(IoTimeoutMs);
                    var ct=deadline.Token;
                    using(ct.Register(delegate {CancelSynchronousIo(thread);}))
                    try{
                        ct.ThrowIfCancellationRequested();
                        // Feature IOCTLs use FILE_ANY_ACCESS. Share the collection with Windows.
                        using(var file=CreateFileW(lamp.Path,0,3,IntPtr.Zero,3,0,IntPtr.Zero)){
                            if(file.IsInvalid)throw NativeError("Открытие LampArray");
                            int featureBytes=WindowsHidFeatureEndpoint.LampFeatureBytes(file,lamp);
                            if(LightingContainer(new Endpoint{Path=lamp.Path},ct)!=lamp.ContainerId)
                                throw new IOException("Подключение LampArray изменилось.");
                            if(ReadLampAutonomous(file,featureBytes,ct)==autonomous)return false;
                            // Unlike the unnumbered vendor collection, this report starts with ID 6.
                            var report=new byte[featureBytes];
                            report[0]=LampControlReportId;
                            report[1]=(byte)(autonomous?1:0);
                            ct.ThrowIfCancellationRequested();
                            if(!HidD_SetFeature(file,report,report.Length))throw NativeError("Переключение автономного режима LampArray");
                            if(ReadLampAutonomous(file,report.Length,ct)!=autonomous)
                                throw new IOException("Устройство не подтвердило переключение автономного режима.");
                            return true;
                        }
                    }catch(Exception){
                        if(!ct.IsCancellationRequested)throw;
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException("Устройство не ответило на запрос LampArray.");
                    }
                }
            },token);
        }

        private static Guid LightingContainer(Endpoint source,CancellationToken token)
        {
            Guid guid;HidD_GetHidGuid(out guid);
            IntPtr set=SetupDiGetClassDevsW(ref guid,IntPtr.Zero,IntPtr.Zero,0x12);
            if(set==new IntPtr(-1))throw NativeError("Проверка контейнера HID");
            try{
                for(uint index=0;;index++){
                    token.ThrowIfCancellationRequested();
                    var info=new InterfaceData{Size=(uint)Marshal.SizeOf(typeof(InterfaceData))};
                    if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,index,ref info)){
                        if(Marshal.GetLastWin32Error()==259)break;
                        throw NativeError("Проверка коллекции HID");
                    }
                    uint size;var device=new DeviceData{Size=(uint)Marshal.SizeOf(typeof(DeviceData))};
                    SetupDiGetDeviceInterfaceDetailW(set,ref info,IntPtr.Zero,0,out size,ref device);
                    if(size<8||size>65536)throw new InvalidDataException("Неверный размер пути HID.");
                    IntPtr detail=Marshal.AllocHGlobal((int)size);
                    try{
                        Marshal.WriteInt32(detail,IntPtr.Size==8?8:6);
                        if(!SetupDiGetDeviceInterfaceDetailW(set,ref info,detail,size,out size,ref device))
                            throw NativeError("Проверка пути HID");
                        string path=Marshal.PtrToStringUni(IntPtr.Add(detail,4));
                        if(!String.Equals(path,source.Path,StringComparison.OrdinalIgnoreCase))continue;
                        var key=new LightingPropertyKey{Format=new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"),Id=2};
                        uint type,needed;var bytes=new byte[16];
                        if(!SetupDiGetDevicePropertyW(set,ref device,ref key,out type,bytes,16,out needed,0)||type!=13||needed!=16)
                            throw new InvalidDataException("Контейнер HID не подтверждён.");
                        Guid container=new Guid(bytes);
                        if(container==Guid.Empty)throw new InvalidDataException("Контейнер HID отсутствует.");
                        return container;
                    }finally{Marshal.FreeHGlobal(detail);}
                }
                throw new IOException("Подключение HID изменилось при проверке контейнера.");
            }finally{SetupDiDestroyDeviceInfoList(set);}
        }

        private static NumLightingState LightingExchange(FeatureSession session,byte action,CancellationToken token)
        {
            byte[] request=RgbCommand(0x20);request[9]=action;
            session.Set(request,token); // One SET only; reads never replay the mode change.
            for(int attempt=0;attempt<4;attempt++){
                byte[] reply=session.Get(token);bool header=reply.Length==ReportBytes;
                for(int i=0;header&&i<=8;i++)header=reply[i]==request[i];
                if(header&&reply[9]==0&&reply[10]<=1&&reply[11]<=1&&reply[12]==0x51&&reply[13]==1&&reply[14]==21&&action==0){
                    bool legacy=true;for(int i=15;i<ReportBytes;i++)if(reply[i]!=0)legacy=false;
                    if(legacy)return new NumLightingState{Supported=false,Message="Прошивка NUM не поддерживает сохраняемый режим Windows. Установите совместимую прошивку."};
                }
                bool matches=header;
                for(int i=0;matches&&i<4;i++)matches=reply[21+i]==request[13+i];
                if(matches){
                    if(reply[9]!=0||reply[10]>1||reply[11]>1||reply[12]!=0x51||reply[13]!=2||reply[14]!=21||
                        reply[15]>1||reply[16]>1||reply[11]>reply[10]||NumFirmwareImage.U32(reply,17)==0)
                        throw new InvalidDataException("NUM не подтвердил режим Windows.");
                    for(int i=25;i<ReportBytes;i++)if(reply[i]!=0)
                        throw new InvalidDataException("Неизвестный формат ответа Windows NUM.");
                    return new NumLightingState{Supported=true,Allowed=reply[10]!=0,Active=reply[11]!=0,
                        Preferred=reply[15]!=0,Pending=reply[16]!=0,Epoch=NumFirmwareImage.U32(reply,17),Message=""};
                }
                if(attempt<3)Pause(5,token);
            }
            throw new InvalidDataException("NUM вернул устаревший ответ режима Windows.");
        }

        private async Task<NumLightingState> WithNumLighting(CancellationToken cancellation,
            Func<FeatureSession,CancellationToken,NumLightingState> operation,NumLightingState expected)
        {
            NumLightingState result=null;
            await Start(cancellation,delegate(CancellationToken token){
                Target target=Select(Capture(token),null);
                if(target==null||target.User==null||target.Rom!=null)
                    throw new InvalidDataException("Режим Windows NUM доступен только в рабочем режиме NumPad.");
                Endpoint source=target.User;Guid container=LightingContainer(source,token);
                Target current=Select(Capture(token),source);
                if(current==null||current.User==null||current.Rom!=null||!SameControlEndpoint(source,current.User)||
                    expected!=null&&(!String.Equals(expected.ControlPath,source.Path,StringComparison.OrdinalIgnoreCase)||expected.Container!=container))
                    throw new IOException("Подключение NUM изменилось перед переключением подсветки.");
                using(var session=new FeatureSession(source)){
                    ConfirmUser(session,token);result=operation(session,token);
                    result.ControlPath=source.Path;result.Container=container;result.ControlEndpoint=source;
                }
            }).ConfigureAwait(false);
            return result;
        }

        internal Task<NumLightingState> ReadNumLighting(CancellationToken cancellation)
        {return WithNumLighting(cancellation,(session,token)=>LightingExchange(session,0,token),null);}

        internal Task<NumLightingState> SetNumLighting(bool enabled,NumLightingState expected,CancellationToken cancellation)
        {
            if(expected==null||!expected.Supported||expected.Epoch==0)throw new ArgumentException("Режим NUM не прочитан.");
            return WithNumLighting(cancellation,delegate(FeatureSession session,CancellationToken token){
                NumLightingState state=LightingExchange(session,0,token);
                if(!state.Supported||state.Epoch!=expected.Epoch)throw new IOException("Сеанс подсветки NUM изменился.");
                state=LightingExchange(session,enabled?(byte)1:(byte)2,token);
                var elapsed=Stopwatch.StartNew();
                while(state.Pending){
                    if(elapsed.ElapsedMilliseconds>=10000)throw new TimeoutException("NUM применил режим, но сохранение ещё не подтверждено.");
                    Pause(25,token);state=LightingExchange(session,0,token);
                    if(!state.Supported||state.Epoch!=expected.Epoch)throw new IOException("NUM перезапущен при сохранении режима Windows.");
                }
                if(state.Epoch!=expected.Epoch||state.Preferred!=enabled||state.Allowed!=enabled)
                    throw new IOException("NUM не подтвердил сохранение режима Windows.");
                return state;
            },expected);
        }
    }
}
