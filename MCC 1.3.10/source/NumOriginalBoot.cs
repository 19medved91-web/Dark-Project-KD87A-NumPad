using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl.Firmware
{
    internal sealed partial class NumRomWorker
    {
        [DllImport("hid.dll",EntryPoint="HidD_SetFeature",ExactSpelling=true,SetLastError=true)]
        [return:MarshalAs(UnmanagedType.U1)]
        private static extern bool SetBootFix04Feature(SafeFileHandle file,[In]byte[] report,int bytes);

        private static Endpoint BootFix04(CancellationToken cancellation,Action<int,string> progress,
            Action<Endpoint,FeatureSession> retainSession=null)
        {
            cancellation.ThrowIfCancellationRequested();
            Endpoint source=null;
            foreach(var candidate in CaptureModel(cancellation)){
                if(!candidate.UserControl||candidate.Product!=0x8007)continue;
                if(candidate.Path.IndexOf("&mi_02#",StringComparison.OrdinalIgnoreCase)>=0){
                    source=candidate;break;
                }
                // Earlier MEDVED images placed this same FF13 collection
                // at MI_00. Accept their descriptor for the one HFD request
                // needed to install the image restoring the stock MI_02.
                if(source==null&&candidate.Path.IndexOf("&mi_00#",StringComparison.OrdinalIgnoreCase)>=0)
                    source=candidate;
            }
            if(source==null)throw new IOException("Не найден управляющий интерфейс GAM 0C45:8007 MI_02 для штатного входа FIX04.");

            Progress(progress,5,"Переход GAM в BOOT штатной командой FIX04.");
            var report=new byte[ReportBytes];
            byte[] magic={0xaa,0x42,0x89,0x5a,0xff,0x71,0x62,0xcc};
            Buffer.BlockCopy(magic,0,report,1,magic.Length);
            // FIX04 opens MI_02 synchronously with shared read/write access,
            // sends ID0 + 64 payload bytes once, then closes the handle.
            using(var file=CreateFileW(source.Path,0xc0000000u,3u,IntPtr.Zero,3,0,IntPtr.Zero)){
                if(file.IsInvalid)throw NativeError("Открытие GAM для BOOT FIX04");
                cancellation.ThrowIfCancellationRequested();
                if(!SetBootFix04Feature(file,report,report.Length))throw NativeError("Отправка BOOT FIX04 в GAM");
            }

            Progress(progress,6,"Ожидание подтверждения загрузчика GAM.");
            var elapsed=Stopwatch.StartNew();
            Exception last=null;
            do{
                cancellation.ThrowIfCancellationRequested();
                try{
                    foreach(var candidate in CaptureModel(cancellation)){
                        if(!candidate.IspCandidate)continue;
                        FeatureSession session=null;
                        try{
                            session=new FeatureSession(candidate,true,cancellation);
                            ConfirmRom(session,cancellation);
                            candidate.InPlaceIsp=candidate.Product==0x8007;
                            if(retainSession!=null){retainSession(candidate,session);session=null;}
                            return candidate;
                        }catch(Win32Exception error){last=error;}
                        catch(InvalidDataException error){last=error;}
                        catch(IOException error){last=error;}
                        catch(TimeoutException error){last=error;}
                        finally{if(session!=null)session.Dispose();}
                    }
                }catch(Win32Exception error){last=error;}
                catch(InvalidDataException error){last=error;}
                catch(IOException error){last=error;}
                Pause(100,cancellation);
            }while(elapsed.ElapsedMilliseconds<15000);
            throw new IOException("GAM не подтвердил BOOT после штатной команды FIX04."+
                (last==null?"":" Последняя проверка: "+last.Message),last);
        }
    }
}
