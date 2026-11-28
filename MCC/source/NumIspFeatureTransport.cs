using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl.Firmware
{
    internal sealed partial class NumRomWorker
    {
        // ALPHA0.19 uses synchronous HidD Feature calls on a flags=0 handle.
        // One native thread owns that handle through open, I/O and close. A
        // timed-out caller never frees memory or closes a still-running call.
        private sealed class IspFeatureTransport : IDisposable
        {
            private sealed class Request
            {
                internal byte[] Report;
                internal bool Receive;
                internal bool Probe;
                internal Exception Error;
                internal readonly TaskCompletionSource<bool> Done=new TaskCompletionSource<bool>();
            }
            private static readonly object OwnersGate=new object();
            private static readonly Dictionary<string,IspFeatureTransport> Owners=
                new Dictionary<string,IspFeatureTransport>(StringComparer.OrdinalIgnoreCase);
            private readonly object stateGate=new object();
            private readonly Endpoint endpoint;
            private readonly AutoResetEvent wake=new AutoResetEvent(false);
            private readonly TaskCompletionSource<bool> ready=new TaskCompletionSource<bool>();
            private readonly TaskCompletionSource<bool> closed=new TaskCompletionSource<bool>();
            private SafeFileHandle nativeThread;
            private Request current;
            private Exception openError;
            private bool stopping,finished,nativeActive=true;

            [DllImport("hid.dll",EntryPoint="HidD_SetFeature",ExactSpelling=true,SetLastError=true)]
            [return:MarshalAs(UnmanagedType.U1)]
            private static extern bool SetFeature(SafeFileHandle file,[In] byte[] report,int bytes);
            [DllImport("hid.dll",EntryPoint="HidD_GetFeature",ExactSpelling=true,SetLastError=true)]
            [return:MarshalAs(UnmanagedType.U1)]
            private static extern bool GetFeature(SafeFileHandle file,[In,Out] byte[] report,int bytes);
            [DllImport("kernel32.dll",ExactSpelling=true)] private static extern uint GetCurrentThreadId();
            [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
            private static extern SafeFileHandle OpenThread(uint access,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint id);
            [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
            [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CancelSynchronousIo(SafeFileHandle thread);

            internal static bool IsRetiring(string path)
            {
                lock(OwnersGate){
                    IspFeatureTransport owner;
                    if(!Owners.TryGetValue(path,out owner))return false;
                    lock(owner.stateGate)return owner.stopping&&!owner.finished;
                }
            }
            internal IspFeatureTransport(Endpoint bound,CancellationToken cancellation)
            {
                endpoint=bound;
                cancellation.ThrowIfCancellationRequested();
                lock(OwnersGate){
                    if(Owners.ContainsKey(bound.Path))throw new IOException("Предыдущий сеанс загрузчика NUM ещё завершается.");
                    Owners.Add(bound.Path,this);
                }
                try{new Thread(Run){IsBackground=true,Name="MEDVED NUM ISP Feature"}.Start();}
                catch{lock(OwnersGate)Owners.Remove(bound.Path);wake.Dispose();throw;}
                try{
                    if(!ready.Task.Wait(IoTimeoutMs,cancellation))throw new TimeoutException("Открытие загрузчика NUM не завершилось вовремя.");
                    if(openError!=null)throw openError;
                }catch{Dispose();throw;}
            }
            private void CheckStopping()
            {lock(stateGate)if(stopping)throw new OperationCanceledException("Сеанс загрузчика NUM остановлен.");}
            private SafeFileHandle Open()
            {
                uint[] accesses=endpoint.Product==0x7040?new uint[]{0xc0000000u,0u}:
                    new uint[]{0xc0000000u,0x40000000u,0x80000000u};
                int last=0;
                foreach(uint access in accesses){
                    CheckStopping();
                    var file=CreateFileW(endpoint.Path,access,endpoint.Product==0x7040?3u:0u,IntPtr.Zero,3,0,IntPtr.Zero);
                    if(!file.IsInvalid)return file;
                    last=Marshal.GetLastWin32Error();file.Dispose();
                }
                throw new Win32Exception(last,"Открытие загрузчика NUM (Win32 "+last+").");
            }
            private void Run()
            {
                SafeFileHandle file=null,thread=null;
                Exception failure=null;
                try{
                    thread=OpenThread(1u,false,GetCurrentThreadId());
                    if(thread.IsInvalid)throw NativeError("Подготовка отмены NUM ISP");
                    lock(stateGate)nativeThread=thread;
                    file=Open();CheckStopping();
                    var actual=new Endpoint{Path=endpoint.Path};ReadMetadata(file,actual);
                    if(!actual.IspCandidate||actual.Product!=endpoint.Product||actual.UsagePage!=endpoint.UsagePage||
                        actual.Usage!=endpoint.Usage||actual.FeatureBytes!=endpoint.FeatureBytes)
                        throw new InvalidDataException("Коллекция загрузчика NUM изменилась перед обменом.");
                    lock(stateGate)nativeActive=false;
                    ready.TrySetResult(true);
                    for(;;){
                        wake.WaitOne();
                        Request operation;
                        lock(stateGate){if(stopping)break;operation=current;if(operation==null)continue;nativeActive=true;}
                        try{
                            CheckStopping();
                            if(operation.Probe){
                                // Exact GAM openAndProbe/recvAck(2) sequence:
                                // SET and first GET on this same native thread,
                                // with no GMS settling delay or caller roundtrip.
                                if(!SetFeature(file,operation.Report,ReportBytes))throw NativeError("NUM CMD01 HidD_SetFeature");
                                for(int attempt=0;attempt<2;attempt++){
                                    CheckStopping();
                                    var reply=new byte[ReportBytes];
                                    bool received=GetFeature(file,reply,ReportBytes);
                                    Exception error=received?null:NativeError("NUM CMD01 HidD_GetFeature");
                                    operation.Report=reply;
                                    if(received&&Ack(reply,1))break;
                                    Thread.Sleep(100);
                                    if(attempt==1&&error!=null)throw error;
                                }
                            }else{
                                bool ok=operation.Receive?GetFeature(file,operation.Report,ReportBytes):SetFeature(file,operation.Report,ReportBytes);
                                if(!ok)throw NativeError(operation.Receive?"NUM HidD_GetFeature":"NUM HidD_SetFeature");
                            }
                            if(operation.Receive&&operation.Report[0]!=0)throw new InvalidDataException("Неверный Report ID ответа NUM.");
                        }catch(Exception error){operation.Error=error;}
                        finally{
                            lock(stateGate){nativeActive=false;current=null;}
                            operation.Done.TrySetResult(true);
                        }
                    }
                }catch(Exception error){failure=error;}
                finally{
                    // Native calls have returned. Only their owning thread may
                    // now close the device and release the path reservation.
                    if(file!=null)file.Dispose();
                    Request abandoned;
                    lock(stateGate){
                        nativeThread=null;nativeActive=false;stopping=true;
                        openError=failure;abandoned=current;current=null;
                    }
                    if(thread!=null)thread.Dispose();
                    if(abandoned!=null){abandoned.Error=failure??new OperationCanceledException("Сеанс NUM ISP закрыт.");abandoned.Done.TrySetResult(true);}
                    ready.TrySetResult(true);
                    lock(OwnersGate){lock(stateGate)finished=true;Owners.Remove(endpoint.Path);}
                    wake.Dispose();closed.TrySetResult(true);
                }
            }
            internal byte[] Exchange(byte[] report,bool receive,CancellationToken cancellation,int timeout,bool probe=false)
            {
                cancellation.ThrowIfCancellationRequested();
                if(report==null||report.Length!=ReportBytes||report[0]!=0)throw new ArgumentException("NUM report65/ID0 required");
                var request=new Request{Report=(byte[])report.Clone(),Receive=receive,Probe=probe};
                lock(stateGate){
                    if(stopping||finished)throw new ObjectDisposedException("NUM ISP");
                    if(current!=null)throw new InvalidOperationException("Обмен с загрузчиком NUM уже выполняется.");
                    current=request;wake.Set();
                }
                try{
                    if(!request.Done.Task.Wait(timeout,cancellation))throw new TimeoutException("NUM не завершил передачу HID вовремя.");
                }catch{Dispose();throw;}
                if(request.Error!=null)throw request.Error;
                return receive?request.Report:null;
            }
            public void Dispose()
            {
                SafeFileHandle thread;bool mayBePending;
                lock(stateGate){
                    if(finished)return;
                    stopping=true;mayBePending=nativeActive;thread=nativeThread;wake.Set();
                }
                if(mayBePending&&thread!=null)try{CancelSynchronousIo(thread);}catch(Exception){}
                // An idle native owner can close before its caller hands the
                // proven endpoint to the next session. Never wait on pending I/O.
                if(!mayBePending)closed.Task.Wait(1000);
            }
        }
    }
}
