using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
namespace MedvedControl.EventProtocol
{
    // An outstanding interrupt-input read waits for an actual device event.
    // No GET_INPUT_REPORT, polling timer, feature traffic or heartbeat.
    internal sealed class WindowsHidEventReader
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Overlapped {internal IntPtr Internal,InternalHigh;internal uint Offset,OffsetHigh;internal IntPtr Event;}
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ReadFile(SafeFileHandle file,IntPtr buffer,uint size,IntPtr amount,IntPtr overlapped);
        [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetOverlappedResult(SafeFileHandle file,IntPtr overlapped,out uint amount,bool wait);
        [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CancelIoEx(SafeFileHandle file,IntPtr overlapped);
        private readonly string path;
        private readonly byte target;
        private readonly SynchronizationContext context;
        private readonly Action ready,closed;
        private readonly Action<LightingEvent> received;
        private readonly Action<byte[]> saved,profiles;
        private sealed class PendingProfile
        {
            internal byte[] Packet;
            internal RgbProfileState State;
        }
        private PendingProfile pendingProfile;
        private readonly Action<string> failed;
        private readonly LightingInbox inbox=new LightingInbox();
        private readonly object gate=new object();
        private SafeFileHandle activeFile;
        private IntPtr activeOverlapped;
        private bool started,stopping,inFlight;
        internal WindowsHidEventReader(string path,byte target,SynchronizationContext context,Action ready,
            Action<LightingEvent> received,Action<string> failed,Action closed,Action<byte[]> saved=null,Action<byte[]> profiles=null)
        {
            if(string.IsNullOrEmpty(path)||!path.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase)||target<1||target>2||context==null||ready==null||received==null||failed==null||closed==null)
                throw new ArgumentException("Verified collection and serialized event callbacks required");
            this.path=path;this.target=target;this.context=context;this.ready=ready;this.received=received;this.failed=failed;this.closed=closed;this.saved=saved;this.profiles=profiles;
        }
        internal void Start(){lock(gate){if(started||stopping)throw new InvalidOperationException("Reader cannot restart");started=true;new Thread(Run){IsBackground=true,Name="MEDVED HID events "+target}.Start();}}
        internal void Stop()
        {
            inbox.Retire();lock(gate){stopping=true;pendingProfile=null;
                // Cancel is a request. Only Run frees handles/buffers after completion.
                if(inFlight&&activeFile!=null)CancelIoEx(activeFile,activeOverlapped);
            }
        }
        private bool Stopping {get{lock(gate)return stopping;}}
        private bool Post(Action action){try{context.Post(delegate(object ignored){action();},null);return true;}catch(Exception){Stop();return false;}}
        private bool PostProfile(byte[] packet)
        {
            RgbProfileState next;
            if(!RgbProfileState.TryRead(packet,out next))throw new InvalidOperationException("Invalid profile event");
            if(packet[6]!=target||Wire.U32(packet,8)!=0||Wire.U32(packet,24)!=0)return true;
            PendingProfile group;
            lock(gate){
                if(stopping)return false;
                group=pendingProfile;
                if(group!=null && Wire.U64(group.Packet,12)==Wire.U64(packet,12) &&
                    Wire.U32(group.Packet,20)==Wire.U32(packet,20) && group.State.Selected==next.Selected &&
                    group.State.EnabledMask==next.EnabledMask && group.State.LoadedMask==next.LoadedMask &&
                    (next.Same(group.State) || next.EventRevision>group.State.EventRevision && next.Revision>=group.State.Revision)){
                    group.Packet=packet;group.State=next;return true;
                }
                // A power/slot edge owns its place in the UI queue even when a
                // second edge arrives before the first callback can run.
                group=new PendingProfile{Packet=packet,State=next};pendingProfile=group;
            }
            return Post(delegate{
                byte[] value;
                lock(gate){
                    if(stopping)return;
                    if(group==pendingProfile)pendingProfile=null;
                    value=group.Packet;
                }
                if(!Stopping)profiles(value);
            });
        }
        private static Exception Error(string op){int code=Marshal.GetLastWin32Error();return new Win32Exception(code,op+" (Win32 "+code+")");}
        private void Run()
        {
            IntPtr buffer=IntPtr.Zero,overlapped=IntPtr.Zero;
            HidMetadataAccess.EventReaderOpening(path);
            try{
                using(SafeFileHandle file=CreateFile(path,0x80000000u,3,IntPtr.Zero,3,0x40000000u,IntPtr.Zero))
                using(var signal=new ManualResetEvent(false)){
                    if(file.IsInvalid)throw Error("Open HID event collection");
                    bool stock;if(WindowsHidFeatureEndpoint.ReadTarget(file,path,out stock)!=target)throw new InvalidOperationException("HID event collection target mismatch");
                    uint reportBytes=stock?65u:(uint)HidServiceContract.FeatureBufferBytes;
                    buffer=Marshal.AllocHGlobal((int)reportBytes);overlapped=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Overlapped)));
                    lock(gate){if(stopping)return;activeFile=file;activeOverlapped=overlapped;}
                    bool announced=false;
                    while(true){
                        signal.Reset();Marshal.StructureToPtr(new Overlapped{Event=signal.SafeWaitHandle.DangerousGetHandle()},overlapped,false);
                        lock(gate){
                            if(stopping)break;
                            bool complete=ReadFile(file,buffer,reportBytes,IntPtr.Zero,overlapped);
                            if(!complete&&Marshal.GetLastWin32Error()!=997)throw Error("Read HID event");
                            inFlight=true;
                        }
                        if(!announced){announced=true;Post(delegate{if(!Stopping)ready();});}
                        uint count;bool ok=GetOverlappedResult(file,overlapped,out count,true);
                        int error=ok?0:Marshal.GetLastWin32Error();
                        lock(gate){inFlight=false;}
                        if(Stopping)break;
                        if(!ok)throw new Win32Exception(error,"Complete HID event read");
                        if(count!=reportBytes)throw new InvalidOperationException("Unexpected HID event length");
                        byte[] raw=new byte[(int)reportBytes];Marshal.Copy(buffer,raw,0,raw.Length);
                        if(stock&&raw[0]!=0)throw new InvalidOperationException("Unexpected stock event report ID");
                        byte[] bytes=new byte[HidServiceContract.FeatureBufferBytes];Array.Copy(raw,stock?1:0,bytes,0,bytes.Length);LightingEvent value;
                        if(profiles!=null&&bytes[5]==0xe1&&Wire.Valid(bytes)){
                            if(!PostProfile(bytes))break;
                            continue;
                        }
                        // Keep other interrupt events and save receipts in wire order.
                        lock(gate)pendingProfile=null;
                        if(profiles!=null&&Wire.Valid(bytes)&&bytes[5]==0xe3){
                            FnBrightnessIntent intent;if(!FnBrightnessIntent.TryRead(bytes,out intent))throw new InvalidOperationException("Invalid Fn brightness event");
                            // Each transform starts after the preceding event's
                            // sequence. Decode in order before coalescing desired values.
                            if(!Post(delegate{if(!Stopping)profiles(bytes);}))break;
                            continue;
                        }
                        if(profiles!=null&&Wire.Valid(bytes)&&bytes[5]==HidServiceContract.KeyIndicatorsEvent){
                            if(!Post(delegate{if(!Stopping)profiles(bytes);}))break;
                            continue;
                        }
                        byte[] completion;
                        if(saved!=null&&HidServiceContract.TryDecodeReply(target,bytes,out completion)&&
                           (completion[5]==132||completion[5]==134||completion[5]==135||completion[5]==146||completion[5]==155||completion[5]==162||completion[5]==140||completion[5]==144||completion[5]==145||completion[5]==147||completion[5]==164||completion[5]==166||completion[5]==167||
                            completion[5]==(HidServiceContract.StoreThemeOperation|0x80))){
                            if(!Post(delegate{if(!Stopping)saved(completion);}))break;
                            continue;
                        }
                        if(!LightingEvent.TryRead(target,bytes,out value))throw new InvalidOperationException("Invalid HID event");
                        if(inbox.Put(value)&&!Post(delegate{LightingEvent item=inbox.Take();if(item!=null&&!Stopping)received(item);}))break;
                    }
                    lock(gate){activeFile=null;activeOverlapped=IntPtr.Zero;}
                }
            }
            catch(Exception ex){string message=ex.Message;if(!Stopping)Post(delegate{if(!Stopping)failed(message);});}
            finally{
                HidMetadataAccess.EventReaderClosed(path);
                // Every submitted operation passed GetOverlappedResult before reaching here.
                lock(gate){activeFile=null;activeOverlapped=IntPtr.Zero;inFlight=false;}
                if(overlapped!=IntPtr.Zero)Marshal.FreeHGlobal(overlapped);if(buffer!=IntPtr.Zero)Marshal.FreeHGlobal(buffer);
                Post(closed);
            }
        }
    }
}
