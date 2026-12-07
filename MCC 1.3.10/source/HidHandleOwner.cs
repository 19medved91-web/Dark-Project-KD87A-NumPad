using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl
{
    // Temporary exclusive runtime exchanges lend their own handle for metadata.
    // The gate protects only open, metadata, and close, never Feature I/O.
    internal static class HidMetadataAccess
    {
        internal const int SharingViolation = 32;
        internal const int LockViolation = 33;
                private static readonly object Gate = new object();
        private static readonly Dictionary<string,int> EventReaders=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        internal static void EventReaderOpening(string path)
        {lock(Gate){int count;EventReaders.TryGetValue(path,out count);EventReaders[path]=count+1;}}
        internal static void EventReaderClosed(string path)
        {lock(Gate){int count;if(EventReaders.TryGetValue(path,out count)){if(count<=1)EventReaders.Remove(path);else EventReaders[path]=count-1;}}}
        private static readonly Dictionary<string, SafeFileHandle> RuntimeHandles =
            new Dictionary<string, SafeFileHandle>(StringComparer.OrdinalIgnoreCase);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        internal sealed class MetadataLease : IDisposable
        {
            internal readonly SafeFileHandle Handle;
            internal readonly int Error;
            private readonly bool borrowed;

            internal MetadataLease(SafeFileHandle handle, int error, bool borrowed)
            { Handle = handle; Error = error; this.borrowed = borrowed; }

            public void Dispose()
            {
                try { if (!borrowed) Handle.Dispose(); }
                finally { Monitor.Exit(Gate); }
            }
        }

        internal sealed class RuntimeLease : IDisposable
        {
            internal readonly SafeFileHandle Handle;
            internal readonly int Error;
            private readonly string path;

            internal RuntimeLease(string path, SafeFileHandle handle, int error)
            { this.path = path; Handle = handle; Error = error; }

            public void Dispose()
            {
                if (Handle == null) return;
                lock (Gate)
                {
                    SafeFileHandle current;
                    bool owned = Error == 0 && RuntimeHandles.TryGetValue(path, out current) &&
                        Object.ReferenceEquals(current, Handle);
                    try { Handle.Dispose(); }
                    finally {
                        if (owned) {
                            RuntimeHandles.Remove(path);
                            Monitor.PulseAll(Gate);
                        }
                    }
                }
            }
        }

        internal static MetadataLease Inspect(string path)
        {
            Monitor.Enter(Gate);
            try { return InspectLocked(path); }
            catch
            {
                Monitor.Exit(Gate);
                throw;
            }
        }

        // NUM discovery must be cancellable while another subsystem reads
        // metadata. Keep the same handle lease and ownership protection.
        internal static MetadataLease Inspect(string path, CancellationToken cancellation)
        {
            int start=Environment.TickCount;
            for(;;){
                cancellation.ThrowIfCancellationRequested();
                if(Monitor.TryEnter(Gate,25))break;
                if(unchecked(Environment.TickCount-start)>=250)
                    throw new Win32Exception(SharingViolation,"Метаданные HID временно заняты другой операцией.");
            }
            try{cancellation.ThrowIfCancellationRequested();return InspectLocked(path);}
            catch{Monitor.Exit(Gate);throw;}
        }
        private static MetadataLease InspectLocked(string path)
        {
            SafeFileHandle file;
            if(RuntimeHandles.TryGetValue(path,out file))return new MetadataLease(file,0,true);
            file=CreateFileW(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
            return new MetadataLease(file,file.IsInvalid?Marshal.GetLastWin32Error():0,false);
        }

        internal static RuntimeLease OpenRuntime(string path, uint flags, int localWaitMs = 0)
        {
            lock (Gate)
            {
                int start = Environment.TickCount, remaining = localWaitMs;
                while (RuntimeHandles.ContainsKey(path)) {
                    if (remaining <= 0) return new RuntimeLease(path, null, SharingViolation);
                    Monitor.Wait(Gate, remaining);
                    remaining = localWaitMs - unchecked(Environment.TickCount - start);
                }
                var file = CreateFileW(path, 0xc0000000u, EventReaders.ContainsKey(path)?3u:0u, IntPtr.Zero, 3, flags, IntPtr.Zero);
                int error = file.IsInvalid ? Marshal.GetLastWin32Error() : 0;
                if (error == 0) RuntimeHandles.Add(path, file);
                return new RuntimeLease(path, file, error);
            }
        }
    }
}

namespace MedvedControl.Firmware
{
    // One owner per update window. Metadata scans borrow this exact handle;
    // they never reopen or dispose it. The lock covers scans/open/close only,
    // not Feature transfers, waiting for ROM, or callbacks to the UI.
    internal sealed class HidHandleOwner
    {
        private readonly object gate=new object();
        private string path;
        private SafeFileHandle handle;
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);

        internal T Inspect<T>(Func<string,SafeFileHandle,T> inspect)
        {
            if(inspect==null)throw new ArgumentNullException("inspect");
            lock(gate){
                if(handle!=null&&(handle.IsInvalid||handle.IsClosed))
                    throw new InvalidOperationException("Дескриптор операции KD уже закрыт.");
                return inspect(path,handle);
            }
        }
        internal SafeFileHandle Open(string name)
        {
            if(String.IsNullOrEmpty(name))throw new ArgumentException("path");
            lock(gate){
                if(handle!=null)throw new InvalidOperationException("Операция KD уже владеет подключением.");
                var opened=CreateFileW(name,0xc0000000u,0,IntPtr.Zero,3,0,IntPtr.Zero);
                if(opened.IsInvalid){
                    int code=Marshal.GetLastWin32Error();opened.Dispose();
                    throw new Win32Exception(code,"Открытие KD для операции (Win32 "+code+")");
                }
                path=name;handle=opened;return opened;
            }
        }
        internal void Require(string name,SafeFileHandle expected)
        {
            lock(gate){
                if(expected==null||!Object.ReferenceEquals(handle,expected)||handle.IsClosed||handle.IsInvalid||
                    !String.Equals(path,name,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Владелец подключения KD изменился.");
            }
        }
        internal void Close(SafeFileHandle expected)
        {
            if(expected==null)return;
            lock(gate){
                if(Object.ReferenceEquals(handle,expected)){handle=null;path=null;}
                expected.Dispose();
            }
        }
    }
}
