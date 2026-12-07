using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MedvedControl
{
    internal sealed class PhysicalKeyEvent
    {
        public string target, code;
        public bool down;
    }
    // Passive Raw Input only. No hooks, text conversion, input injection or HID handles.
    internal sealed class PhysicalKeyboard : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] private struct Registration
        {public ushort page, usage;public uint flags;public IntPtr window;}
        [StructLayout(LayoutKind.Sequential)] private struct RawDevice
        {public IntPtr handle;public uint type;}
        [StructLayout(LayoutKind.Sequential)] private struct QueuedMessage
        {public IntPtr window;public uint message;public IntPtr wParam,lParam;public uint time;public int x,y;public uint reserved;}
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern bool PeekMessageW(out QueuedMessage message,IntPtr window,uint first,uint last,uint flags);
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern IntPtr DefWindowProcW(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern IntPtr DispatchMessageW(ref QueuedMessage message);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern void PostQuitMessage(int exitCode);
        [DllImport("user32.dll", SetLastError=true)]
        private static extern bool RegisterRawInputDevices(Registration[] devices,uint count,uint size);
        [DllImport("user32.dll", SetLastError=true)]
        private static extern uint GetRawInputData(IntPtr input,uint command,[Out] byte[] buffer,ref uint size,uint headerSize);
        [DllImport("user32.dll", CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern uint GetRawInputDeviceInfo(IntPtr device,uint command,IntPtr buffer,ref uint size);
        [DllImport("user32.dll",SetLastError=true)] private static extern uint GetRawInputDeviceList(IntPtr devices,ref uint count,uint itemSize);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data,IntPtr caps);
        [DllImport("hid.dll")] private static extern uint HidP_MaxUsageListLength(int type,ushort page,IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_InitializeReportForID(int type,byte id,IntPtr data,[Out] byte[] report,uint length);
        [DllImport("hid.dll")] private static extern int HidP_GetUsages(int type,ushort page,ushort collection,[Out] ushort[] usages,ref uint count,IntPtr data,byte[] report,uint length);
        [DllImport("wtsapi32.dll",SetLastError=true)] private static extern bool WTSRegisterSessionNotification(IntPtr window,uint flags);
        [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
        private const int HidSuccess=0x00110000;
        private readonly Dictionary<IntPtr,Device> devices=new Dictionary<IntPtr,Device>();
        private readonly Dictionary<string,int> kdCounts=new Dictionary<string,int>();
        private readonly Dictionary<string,int> numCounts=new Dictionary<string,int>();
        private readonly Action<PhysicalKeyEvent> changed;
        private readonly Action<int> pairPress;
        private readonly Action<int,bool> systemCommand;
        // WM_INPUT is dispatched serially by the window. Keep the common
        // keyboard and consumer packets in one buffer, growing only as needed.
        private byte[] rawInputBuffer=new byte[256];
        private static readonly string[] NumberRow="Digit1 Digit2 Digit3 Digit4 Digit5 Digit6 Digit7 Digit8 Digit9".Split(' ');
        private static readonly string[] FunctionRow="F1 F2 F3 F4 F5 F6 F7 F8 F9 F10".Split(' ');
        private static readonly string[] TopRow="KeyQ KeyW KeyE KeyR KeyT KeyY KeyU KeyI KeyO KeyP".Split(' ');
        private static readonly string[] MiddleRow="KeyA KeyS KeyD KeyF KeyG KeyH KeyJ KeyK KeyL".Split(' ');
        private static readonly string[] BottomRow="KeyZ KeyX KeyC KeyV KeyB KeyN KeyM".Split(' ');
        private IntPtr rawWindow,sessionWindow;
        internal bool Registered {get;private set;}
        internal bool PreviewEnabled {get;set;}
        internal string Error {get;private set;}
        private sealed class Device
        {
            internal string target;
            internal IntPtr parsed;
            internal ushort reportLength;
            internal uint usageCapacity;
            internal bool? unnumbered;
            internal Dictionary<byte,uint> commandReports;
            internal uint heldCommands;
            internal readonly HashSet<string> held=new HashSet<string>();
            internal readonly Dictionary<byte,HashSet<string>> reports=new Dictionary<byte,HashSet<string>>();
        }
        internal PhysicalKeyboard(Action<PhysicalKeyEvent> changed,Action<int> pairPress=null,Action<int,bool> systemCommand=null)
        {this.changed=changed;this.pairPress=pairPress;this.systemCommand=systemCommand;PreviewEnabled=true;Error="";}
        internal bool Start(IntPtr window)
        {
            if(Registered)return true;
            // If the prior removal failed, finish it before accepting input again.
            if(rawWindow!=IntPtr.Zero&&!Stop())return false;
            var registrations=new[] {new Registration{page=1,usage=6,flags=0x2100,window=window},new Registration{page=12,usage=1,flags=0x2100,window=window}};
            Registered=RegisterRawInputDevices(registrations,(uint)registrations.Length,(uint)Marshal.SizeOf(typeof(Registration)));
            if(!Registered){Error=new Win32Exception(Marshal.GetLastWin32Error()).Message;return false;}
            rawWindow=window;Error="";
            if(sessionWindow==IntPtr.Zero&&WTSRegisterSessionNotification(window,0))sessionWindow=window;
            return true;
        }
        internal bool Stop()
        {
            Registered=false;
            Reset();
            if(sessionWindow!=IntPtr.Zero){WTSUnRegisterSessionNotification(sessionWindow);sessionWindow=IntPtr.Zero;}
            if(rawWindow==IntPtr.Zero)return true;
            var remove=new[]{new Registration{page=1,usage=6,flags=1},new Registration{page=12,usage=1,flags=1}};
            if(!RegisterRawInputDevices(remove,(uint)remove.Length,(uint)Marshal.SizeOf(typeof(Registration)))){
                Error=new Win32Exception(Marshal.GetLastWin32Error()).Message;return false;
            }
            IntPtr previous=rawWindow;rawWindow=IntPtr.Zero;
            // Flush already queued WM_INPUT and WM_INPUT_DEVICE_CHANGE from this registration.
            // Foreground WM_INPUT still needs Windows' default cleanup. Preserve WM_QUIT.
            QueuedMessage pending;
            const uint removePostedOrRaw=(0x0408u<<16)|1; // QS_RAWINPUT | QS_POSTMESSAGE, PM_REMOVE
            while(!Registered&&PeekMessageW(out pending,previous,0xfe,0xff,removePostedOrRaw)){
                if(pending.message==0x12){PostQuitMessage(unchecked((int)pending.wParam.ToInt64()));break;}
                if(pending.window!=previous){DispatchMessageW(ref pending);continue;}
                if(pending.message==0xff&&pending.wParam==IntPtr.Zero)
                    DefWindowProcW(pending.window,pending.message,pending.wParam,pending.lParam);
            }
            return true;
        }
        internal static string Classify(string path)
        {
            Match match=Regex.Match(path??"",@"^\\\\\?\\HID#VID_0C45&PID_(8009|8007|8006)(?:&|#)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            return !match.Success?null:match.Groups[1].Value=="8009"?"KD":"NUM";
        }
        internal static string Code(ushort scan,ushort flags,ushort vkey)
        {
            if(scan==0xFF || vkey>=0xFF || (flags&4)!=0)return null;
            switch(vkey){case 0x2C:return "PrintScreen";case 0xB3:return "MediaPlayPause";case 0xB1:return "MediaTrackPrevious";case 0xB0:return "MediaTrackNext";case 0xAD:return "AudioVolumeMute";}
            if((flags&2)!=0)
            {
                switch(scan){case 0x1C:return "NumpadEnter";case 0x1D:return "ControlRight";case 0x38:return "AltRight";case 0x35:return "NumpadDivide";
                    case 0x47:return "Home";case 0x48:return "ArrowUp";case 0x49:return "PageUp";case 0x4B:return "ArrowLeft";case 0x4D:return "ArrowRight";case 0x4F:return "End";case 0x50:return "ArrowDown";case 0x51:return "PageDown";case 0x52:return "Insert";case 0x53:return "Delete";
                    case 0x5B:return "MetaLeft";case 0x5C:return "MetaRight";case 0x5D:return "ContextMenu";case 0x10:return "MediaTrackPrevious";case 0x19:return "MediaTrackNext";case 0x20:return "AudioVolumeMute";case 0x22:return "MediaPlayPause";default:return null;}
            }
            if(scan>=0x02&&scan<=0x0A)return NumberRow[scan-0x02];
            if(scan==0x0B)return "Digit0";
            if(scan>=0x3B&&scan<=0x44)return FunctionRow[scan-0x3B];
            if(scan==0x57)return "F11";if(scan==0x58)return "F12";
            if(scan>=0x10&&scan<=0x19)return TopRow[scan-0x10];
            if(scan>=0x1E&&scan<=0x26)return MiddleRow[scan-0x1E];
            if(scan>=0x2C&&scan<=0x32)return BottomRow[scan-0x2C];
            switch(scan){case 1:return "Escape";case 0x0C:return "Minus";case 0x0D:return "Equal";case 0x0E:return "Backspace";case 0x0F:return "Tab";
                case 0x1A:return "BracketLeft";case 0x1B:return "BracketRight";case 0x1C:return "Enter";case 0x1D:return "ControlLeft";
                case 0x27:return "Semicolon";case 0x28:return "Quote";case 0x29:return "Backquote";case 0x2A:return "ShiftLeft";case 0x2B:return "Backslash";
                case 0x33:return "Comma";case 0x34:return "Period";case 0x35:return "Slash";case 0x36:return "ShiftRight";case 0x37:return "NumpadMultiply";case 0x38:return "AltLeft";case 0x39:return "Space";case 0x3A:return "CapsLock";
                case 0x45:return "NumLock";case 0x47:return "Numpad7";case 0x48:return "Numpad8";case 0x49:return "Numpad9";case 0x4A:return "NumpadSubtract";
                case 0x4B:return "Numpad4";case 0x4C:return "Numpad5";case 0x4D:return "Numpad6";case 0x4E:return "NumpadAdd";case 0x4F:return "Numpad1";
                case 0x50:return "Numpad2";case 0x51:return "Numpad3";case 0x52:return "Numpad0";case 0x53:return "NumpadDecimal";default:return null;}
        }
        private static string ConsumerCode(ushort usage)
        {
            switch(usage){case 0xB0:case 0xB1:case 0xCD:return "MediaPlayPause";case 0xB6:return "MediaTrackPrevious";case 0xB5:return "MediaTrackNext";case 0xE2:return "AudioVolumeMute";default:return null;}
        }
        private static int ConsumerCommand(ushort usage)
        {
            switch(usage){
                case 0x224:return 1;   // Browser Back
                case 0x225:return 2;   // Forward
                case 0x227:return 3;   // Refresh
                case 0x226:return 4;   // Stop loading
                case 0x221:return 5;   // Search
                case 0x22a:return 6;   // Favorites
                case 0x223:return 7;   // Home
                case 0xe2:return 8;    // Mute
                case 0xea:return 9;    // Volume down
                case 0xe9:return 10;   // Volume up
                case 0xb5:return 11;   // Next track
                case 0xb6:return 12;   // Previous track
                case 0xb7:return 13;   // Stop playback
                case 0xcd:return 14;   // Play/pause
                case 0x18a:return 15;  // Mail
                case 0x183:return 16;  // Media player
                case 0x194:return 17;  // Computer
                case 0x192:return 18;  // Calculator
                default:return 0;
            }
        }
        private void UpdateCommandEdges(Device device,uint combined)
        {
            uint released=device.heldCommands&~combined,pressed=combined&~device.heldCommands;
            device.heldCommands=combined;
            for(int command=1;command<=18;command++)
                if((released&(1u<<command))!=0)systemCommand(command,false);
            for(int command=1;command<=18;command++)
                if((pressed&(1u<<command))!=0)systemCommand(command,true);
        }
        private void SetReportCommands(Device device,byte reportId,uint commands)
        {
            if(device.commandReports==null){
                if(commands==0)return;
                device.commandReports=new Dictionary<byte,uint>();
            }
            uint previous;device.commandReports.TryGetValue(reportId,out previous);
            if(previous==commands)return;
            if(commands==0)device.commandReports.Remove(reportId);
            else device.commandReports[reportId]=commands;
            uint combined=0;
            foreach(uint report in device.commandReports.Values)combined|=report;
            UpdateCommandEdges(device,combined);
        }
        private void SetKey(Device device,string code,bool down)
        {
            if(device.target==null||code==null)return;
            if(down){if(!device.held.Add(code))return;}
            else if(!device.held.Remove(code))return;
            bool num=device.target=="NUM";
            var counts=num?numCounts:kdCounts;
            int count;counts.TryGetValue(code,out count);
            if(down){counts[code]=count+1;if(count!=0)return;}
            else{if(count>1){counts[code]=count-1;return;}counts.Remove(code);}
            if(PreviewEnabled)changed(new PhysicalKeyEvent{target=device.target,code=code,down=down});
            else if(down && pairPress!=null)pairPress(num?1:0);
        }
        private Device FindDevice(IntPtr handle)
        {
            Device result;if(devices.TryGetValue(handle,out result))return result;
            result=new Device();uint size=0;
            if(GetRawInputDeviceInfo(handle,0x20000007,IntPtr.Zero,ref size)==uint.MaxValue || size==0 || size>32768)return result;
            uint capacity=size;
            IntPtr buffer=Marshal.AllocHGlobal(checked((int)(capacity+1)*2));
            try
            {
                uint read=GetRawInputDeviceInfo(handle,0x20000007,buffer,ref size);
                if(read==uint.MaxValue||read==0||size==0||size>capacity)return result;
                string path=Marshal.PtrToStringUni(buffer,(int)size).TrimEnd('\0');
                if(path.Length==0)return result;
                // Cache a confirmed foreign device, but retry a transient lookup on the next input.
                result.target=Classify(path);
                devices[handle]=result;
            }
            finally{Marshal.FreeHGlobal(buffer);}
            return result;
        }
        private bool PrepareConsumer(Device device,IntPtr handle)
        {
            if(device.parsed!=IntPtr.Zero)return true;
            uint size=0;if(GetRawInputDeviceInfo(handle,0x20000005,IntPtr.Zero,ref size)==uint.MaxValue||size==0||size>65536)return false;
            IntPtr parsed=Marshal.AllocHGlobal((int)size),caps=Marshal.AllocHGlobal(64);
            try
            {
                if(GetRawInputDeviceInfo(handle,0x20000005,parsed,ref size)==uint.MaxValue||HidP_GetCaps(parsed,caps)!=HidSuccess)return false;
                if((ushort)Marshal.ReadInt16(caps,2)!=12)return false;
                device.reportLength=(ushort)Marshal.ReadInt16(caps,4);device.usageCapacity=HidP_MaxUsageListLength(0,12,parsed);
                if(device.reportLength==0||device.reportLength>4096||device.usageCapacity==0||device.usageCapacity>256)return false;
                device.parsed=parsed;parsed=IntPtr.Zero;return true;
            }
            finally{if(parsed!=IntPtr.Zero)Marshal.FreeHGlobal(parsed);Marshal.FreeHGlobal(caps);}
        }
        private void Consumer(Device device,IntPtr handle,byte[] packet,int header,int bytes)
        {
            if(bytes<header+8)return;
            uint size=BitConverter.ToUInt32(packet,header),count=BitConverter.ToUInt32(packet,header+4);
            if(size==0||size>4096||count>1024||(ulong)size*count>(ulong)(bytes-header-8)||!PrepareConsumer(device,handle))return;
            for(uint index=0;index<count;index++)
            {
                int prefix=device.reportLength==size+1?1:0;
                if(device.reportLength!=size+prefix)return;
                byte[] report=new byte[device.reportLength];
                // Only an unnumbered report can be missing the leading zero required by HidP.
                if(systemCommand!=null&&prefix!=0){
                    if(!device.unnumbered.HasValue)
                        device.unnumbered=HidP_InitializeReportForID(0,0,device.parsed,report,(uint)report.Length)==HidSuccess;
                    if(!device.unnumbered.Value)return;
                }
                Buffer.BlockCopy(packet,header+8+(int)(index*size),report,prefix,(int)size);
                ushort[] usages=new ushort[device.usageCapacity];uint length=(uint)usages.Length;
                if(HidP_GetUsages(0,12,0,usages,ref length,device.parsed,report,(uint)report.Length)!=HidSuccess)continue;
                var active=new HashSet<string>();
                uint commands=0;
                for(int k=0;k<length;k++){
                    string code=ConsumerCode(usages[k]);if(code!=null)active.Add(code);
                    if(systemCommand!=null){
                        int command=ConsumerCommand(usages[k]);
                        if(command!=0)commands|=1u<<command;
                    }
                }
                if(systemCommand!=null)SetReportCommands(device,report[0],commands);
                device.reports[report[0]]=active;
                var combined=new HashSet<string>();foreach(HashSet<string> codes in device.reports.Values)combined.UnionWith(codes);
                foreach(string old in new List<string>(device.held))if(!combined.Contains(old))SetKey(device,old,false);
                foreach(string code in combined)SetKey(device,code,true);
            }
        }
        private void Packet(byte[] packet,int bytes)
        {
            int header=IntPtr.Size==8?24:16;
            if(bytes<header||bytes>packet.Length||BitConverter.ToUInt32(packet,4)!=(uint)bytes)return;
            uint type=BitConverter.ToUInt32(packet,0);if(type!=1&&type!=2)return;
            IntPtr handle=IntPtr.Size==8?new IntPtr(BitConverter.ToInt64(packet,8)):new IntPtr(BitConverter.ToInt32(packet,8));
            if(handle==IntPtr.Zero)return;
            Device device=FindDevice(handle);if(device.target==null)return;
            if(type==1)
            {
                if(bytes<header+16)return;
                ushort scan=BitConverter.ToUInt16(packet,header),flags=BitConverter.ToUInt16(packet,header+2),vkey=BitConverter.ToUInt16(packet,header+6);
                SetKey(device,Code(scan,flags,vkey),(flags&1)==0);
            }
            else Consumer(device,handle,packet,header,bytes);
        }
        internal void Read(IntPtr input)
        {
            if(!Registered)return;
            uint capacity=(uint)rawInputBuffer.Length,header=IntPtr.Size==8?24u:16u;
            uint read=GetRawInputData(input,0x10000003,rawInputBuffer,ref capacity,header);
            if(read==uint.MaxValue){
                uint required=0;
                if(GetRawInputData(input,0x10000003,null,ref required,header)==uint.MaxValue||
                    required<=rawInputBuffer.Length||required>1024*1024)return;
                rawInputBuffer=new byte[required];
                capacity=required;
                read=GetRawInputData(input,0x10000003,rawInputBuffer,ref capacity,header);
            }
            if(read<=rawInputBuffer.Length)Packet(rawInputBuffer,(int)read);
        }
        internal void Remove(IntPtr handle)
        {
            Device device;if(!devices.TryGetValue(handle,out device))return;
            foreach(string code in new List<string>(device.held))SetKey(device,code,false);
            if(device.parsed!=IntPtr.Zero)Marshal.FreeHGlobal(device.parsed);devices.Remove(handle);
            if(device.heldCommands!=0)UpdateCommandEdges(device,0);
        }
        internal void Reset()
        {
            foreach(IntPtr handle in new List<IntPtr>(devices.Keys))Remove(handle);
            kdCounts.Clear();numCounts.Clear();
        }
        internal PhysicalKeyEvent[] Held()
        {
            var result=new List<PhysicalKeyEvent>(kdCounts.Count+numCounts.Count);
            foreach(string code in kdCounts.Keys)result.Add(new PhysicalKeyEvent{target="KD",code=code,down=true});
            foreach(string code in numCounts.Keys)result.Add(new PhysicalKeyEvent{target="NUM",code=code,down=true});
            return result.ToArray();
        }
        internal object Describe()
        {
            var found=new List<object>();uint count=0,itemSize=(uint)Marshal.SizeOf(typeof(RawDevice));
            if(GetRawInputDeviceList(IntPtr.Zero,ref count,itemSize)==uint.MaxValue)throw new Win32Exception(Marshal.GetLastWin32Error());
            if(count>4096)throw new InvalidOperationException("Too many input devices");
            if(count==0)return found.ToArray();
            IntPtr list=Marshal.AllocHGlobal(checked((int)(count*itemSize)));
            try
            {
                uint length=GetRawInputDeviceList(list,ref count,itemSize);
                if(length==uint.MaxValue)throw new Win32Exception(Marshal.GetLastWin32Error());
                for(uint i=0;i<length;i++)
                {
                    var item=(RawDevice)Marshal.PtrToStructure(IntPtr.Add(list,(int)(i*itemSize)),typeof(RawDevice));
                    if(item.type!=1&&item.type!=2)continue;
                    Device device=FindDevice(item.handle);if(device.target==null)continue;
                    bool consumer=item.type==2&&PrepareConsumer(device,item.handle);
                    found.Add(new {target=device.target,type=item.type==1?"keyboard":"hid",consumerParserReady=consumer,inputReportLength=device.reportLength});
                }
            }
            finally{Marshal.FreeHGlobal(list);}
            return found.ToArray();
        }
        public void Dispose()
        {
            Stop();
        }
        internal static object[] Fixtures()
        {
            return new object[] {
                new {target="KD",code=Code(0x1E,0,0x41),uid="KD:48"},
                new {target="KD",code=Code(0x2A,0,0x10),uid="KD:60"},
                new {target="KD",code=Code(0x36,0,0x10),uid="KD:71"},
                new {target="KD",code=Code(0x1D,0,0x11),uid="KD:73"},
                new {target="KD",code=Code(0x1D,2,0x11),uid="KD:80"},
                new {target="KD",code=Code(0x38,2,0x12),uid="KD:77"},
                new {target="KD",code=Code(0x5B,2,0x5B),uid="KD:74"},
                new {target="KD",code=Code(0x1C,0,0x0D),uid="KD:59"},
                new {target="KD",code=Code(0x47,2,0x24),uid="KD:28"},
                new {target="KD",code=Code(0x4B,2,0x25),uid="KD:81"},
                new {target="KD",code=Code(0x58,0,0x7B),uid="KD:12"},
                new {target="NUM",code=Code(0x1C,2,0x0D),uid="NUM:18"},
                new {target="NUM",code=Code(0x47,0,0x24),uid="NUM:8"},
                new {target="NUM",code=Code(0x53,0,0x2E),uid="NUM:20"},
                new {target="NUM",code=Code(0x35,2,0x6F),uid="NUM:5"},
                new {target="NUM",code=Code(0x4E,0,0x6B),uid="NUM:11"},
                new {target="NUM",code=Code(0,0,0xB3),uid="NUM:0"},
                new {target="NUM",code=Code(0,0,0xB1),uid="NUM:1"},
                new {target="NUM",code=Code(0,0,0xB0),uid="NUM:2"},
                new {target="NUM",code=Code(0,0,0xAD),uid="NUM:3"}
            };
        }
        internal static object Check()
        {
            var checks=new Dictionary<string,bool>();
            checks["KD raw interface recognized"]=Classify(@"\\?\HID#VID_0C45&PID_8009&MI_00#ONE#{GUID}")=="KD";
            checks["NUM consumer interface recognized"]=Classify(@"\\?\hid#vid_0c45&pid_8007&mi_02&col01#ONE#{GUID}")=="NUM";
            checks["Other keyboard ignored"]=Classify(@"\\?\HID#VID_1234&PID_8009#ONE")==null;
            checks["PID prefix cannot impersonate device"]=Classify(@"\\?\HID#VID_0C45&PID_80090#ONE")==null;
            checks["Letters use physical scan code"]=Code(0x1E,0,0x41)=="KeyA"&&Code(0x1E,0,0x46)=="KeyA";
            checks["Left/right Shift distinct"]=Code(0x2A,0,0x10)=="ShiftLeft"&&Code(0x36,0,0x10)=="ShiftRight";
            checks["Left/right Ctrl distinct"]=Code(0x1D,0,0x11)=="ControlLeft"&&Code(0x1D,2,0x11)=="ControlRight";
            checks["Main and numpad Enter distinct"]=Code(0x1C,0,0x0D)=="Enter"&&Code(0x1C,2,0x0D)=="NumpadEnter";
            checks["NumLock off navigation stays on numpad"]=Code(0x47,0,0x24)=="Numpad7"&&Code(0x47,2,0x24)=="Home";
            checks["NumLock off decimal stays on numpad"]=Code(0x53,0,0x2E)=="NumpadDecimal"&&Code(0x53,2,0x2E)=="Delete";
            checks["Release retains scan identity"]=Code(0x1E,1,0x41)=="KeyA";
            checks["Overrun and fake E1 ignored"]=Code(0xFF,0,0x41)==null&&Code(0x1D,4,0x13)==null;
            checks["Consumer buttons mapped"]=ConsumerCode(0xCD)=="MediaPlayPause"&&ConsumerCode(0xB6)=="MediaTrackPrevious"&&ConsumerCode(0xB5)=="MediaTrackNext"&&ConsumerCode(0xE2)=="AudioVolumeMute";
            var events=new List<PhysicalKeyEvent>();using(var source=new PhysicalKeyboard(events.Add))
            {
                var first=new Device{target="KD"};var second=new Device{target="KD"};
                source.SetKey(first,"KeyA",true);source.SetKey(first,"KeyA",true);
                checks["Autorepeat does not retrigger press"]=events.Count==1&&events[0].down;
                source.SetKey(second,"KeyA",true);source.SetKey(first,"KeyA",false);
                checks["Second device can hold the same key"]=events.Count==1;
                source.SetKey(second,"KeyA",false);checks["Last device releases key"]=events.Count==2&&!events[1].down;
                source.devices[new IntPtr(1)]=first;source.SetKey(first,"KeyA",true);source.Remove(new IntPtr(1));
                checks["Unplug releases held keys"]=events.Count==4&&!events[3].down&&source.Held().Length==0;
                source.SetKey(second,"KeyA",false);checks["Unmatched release ignored"]=events.Count==4;
                source.devices[new IntPtr(2)]=second;source.SetKey(second,"ShiftLeft",true);source.Reset();
                checks["Session reset clears held keys"]=source.Held().Length==0&&events.Count==6&&!events[5].down;
                source.devices[new IntPtr(3)]=new Device{target="NUM"};
                int header=IntPtr.Size==8?24:16;byte[] packet=new byte[header+16];
                Buffer.BlockCopy(BitConverter.GetBytes(1u),0,packet,0,4);Buffer.BlockCopy(BitConverter.GetBytes((uint)packet.Length),0,packet,4,4);
                Buffer.BlockCopy(BitConverter.GetBytes(3L),0,packet,8,IntPtr.Size);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)0x1C),0,packet,header,2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)2),0,packet,header+2,2);
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)0x0D),0,packet,header+6,2);
                source.Packet(packet,packet.Length);checks["RAWKEYBOARD binary packet decoded"]=events.Count==7&&events[6].target=="NUM"&&events[6].code=="NumpadEnter"&&events[6].down;
                source.Packet(packet,packet.Length);checks["Binary autorepeat ignored"]=events.Count==7;
                Buffer.BlockCopy(BitConverter.GetBytes((ushort)3),0,packet,header+2,2);
                Buffer.BlockCopy(packet,0,source.rawInputBuffer,0,packet.Length);
                source.Packet(source.rawInputBuffer,header);
                checks["Truncated cached packet cannot release a held key"]=events.Count==7&&source.Held().Length==1;
                source.Packet(source.rawInputBuffer,packet.Length);
                checks["Binary break releases correct numpad key"]=events.Count==8&&!events[7].down&&events[7].code=="NumpadEnter";
                packet[4]=0;source.Packet(packet,packet.Length);checks["Invalid raw packet length ignored"]=events.Count==8;
            }
            bool passed=true;foreach(bool value in checks.Values)passed &= value;
            return new {passed,checks,provenance="NATIVE_INPUT_MAPPING_FIXTURES_NOT_PHYSICAL_KEYSTROKES"};
        }
    }
}
