using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private NumRomWorker numMacroWorker;
        private readonly object numMacroInboxLock=new object();
        private readonly Queue<NumMacroFrame> numMacroInbox=new Queue<NumMacroFrame>();
        private CancellationTokenSource numMacroCancel;
        private Task numMacroReader,numMacroPump,numMacroPause;
        private bool numMacroReobservePosted;
        private bool numMacroPosted,numMacroOverflow,numMacroLossPending,numMacroPaused,numMacroFinal,numMacroStarting;
        private int numMacroGeneration;
        private string numMacroAttempt,numMacroIdentity,numMacroKdPath,numMacroKdEpoch,numMacroBindingKey;
        private uint numMacroKdConnection,numMacroKdRevision,numMacroBitmap;
        private bool numMacroSeeded,numMacroLost;
        private readonly bool[] numMacroArmed=new bool[20];
        private readonly Dictionary<int,Macro20Binding> numMacroActiveBindings=new Dictionary<int,Macro20Binding>();

        private Task Macro20OnUi(Func<Task> action)
        {
            if(IsDisposed)return Task.FromResult(false);
            if(!InvokeRequired)return action();
            var completed=new TaskCompletionSource<bool>();
            try{BeginInvoke((Action)(async delegate{try{await action();completed.TrySetResult(true);}catch(Exception ex){completed.TrySetException(ex);}}));}
            catch(InvalidOperationException){completed.TrySetResult(false);}
            return completed.Task;
        }
        private void InitializeMacro20(object data)
        {
            NormalizeMacro20Config(data);
            NumRomWorker.BeforeOrdinaryNumOperation=()=>Macro20OnUi(()=>PauseNumMacroRelay(false));
            NumRomWorker.AfterOrdinaryNumOperation=()=>{
                if(IsDisposed)return;try{BeginInvoke((Action)(()=>{numMacroPaused=false;numMacroAttempt=null;ObserveNumMacroRelay();}));}catch(InvalidOperationException){}
            };
        }
        private string NumMacroBindingSignature()
        {
            var parts=new List<string>();
            for(int id=1;id<=20;id++){Macro20Binding b;if(numMacroBindings.TryGetValue(id,out b))
                parts.Add(id+":"+String.Join(",",b.keys)+":"+b.mode+":"+b.repeat);}
            return String.Join(";",parts);
        }
        private async Task<bool> CancelNumRemote(string path,uint connection,string epoch)
        {
            if(serviceTransport==null||String.IsNullOrEmpty(path)||serviceTransport.Controller.Connection(path)!=connection||
                serviceTransport.Controller.KeyRemapEpoch(path)!=epoch)return false;
            bool lease=false;
            try{using(var cleanup=new CancellationTokenSource(4000)){
                var client=await OpenMacro20(path,connection,cleanup.Token);lease=true;await client.CancelRemote();return true;
            }}catch(Exception){return false;}
            finally{if(lease)CloseMacro20(path,connection);}
        }
        private Task PauseNumMacroRelay(bool final)
        {
            if(final)numMacroFinal=true;numMacroPaused=true;
            if(numMacroPause!=null&&!numMacroPause.IsCompleted)return numMacroPause;
            numMacroPause=PauseNumMacroRelayCore();return numMacroPause;
        }
        private async Task PauseNumMacroRelayCore()
        {
            numMacroGeneration++;
            CalculatorLink calculator=DetachNumCalculator();
            var cancel=numMacroCancel;if(cancel!=null)cancel.Cancel();
            Task reader=numMacroReader,pump=numMacroPump;
            lock(numMacroInboxLock){numMacroInbox.Clear();numMacroPosted=false;numMacroOverflow=false;numMacroLossPending=false;}
            if(reader!=null){try{await reader;}catch(Exception){}}
            if(pump!=null){try{await pump;}catch(Exception){}}
            await DisposeNumCalculator(calculator);
            await CancelNumRemote(numMacroKdPath,numMacroKdConnection,numMacroKdEpoch);
            if(cancel!=null)cancel.Dispose();numMacroCancel=null;numMacroReader=null;numMacroPump=null;
            numMacroIdentity=null;numMacroSeeded=false;numMacroLost=false;numMacroBitmap=0;Array.Clear(numMacroArmed,0,20);numMacroActiveBindings.Clear();
        }
        // Reconcile once after asynchronous retirement. The transition that
        // made the stream wanted/idle may already have arrived while paused.
        // Posting is coalesced; no timer, heartbeat or retry loop is used.
        private void ReobserveNumMacroAfterPause()
        {
            if(numMacroFinal||closing||IsDisposed||numMacroReobservePosted)return;
            numMacroReobservePosted=true;
            try{BeginInvoke((Action)(()=>{numMacroReobservePosted=false;if(!numMacroFinal&&!closing)ObserveNumMacroRelay();}));}
            catch(InvalidOperationException){numMacroReobservePosted=false;}
        }
        private async void ObserveNumMacroRelay()
        {
            if(numMacroWorker==null||numMacroFinal||closing||Program.TestMode||Program.OfflineUi||numMacroStarting)return;
            string path=null,epoch=null,signature=null;uint connection=0;
            bool macros=numMacroBindings.Count!=0,calculator=false;
            bool wanted=lastPresence!=null&&lastPresence.ok&&lastPresence.num&&!serviceSuspended&&
                !(NumRomWorker.SelectedModel==NumPadModel.GMS&&GmsNativeSession.Owned);
            if(wanted){try{Macro20Endpoint(out path,out connection);epoch=serviceTransport.Controller.KeyRemapEpoch(path);wanted=!String.IsNullOrEmpty(epoch);}catch(Exception){wanted=false;}}
            if(wanted&&!FirmwareBusy&&!driverBusy&&lightingOperation==null&&!NumRomWorker.OrdinaryNumOperationPending)
                calculator=ObserveCalculatorSupport(path,connection,epoch);
            wanted=wanted&&(macros||calculator||numCalculator!=null);
            if(wanted)signature=path+"|"+connection+"|"+epoch+"|"+numRgbConnection+"|"+calculator+"|"+(numMacroBindingKey??String.Empty);
            if(!wanted){
                if(numMacroCancel!=null){await PauseNumMacroRelay(false);numMacroPaused=false;ReobserveNumMacroAfterPause();}
                numMacroAttempt=null;return;
            }
            if(FirmwareBusy||driverBusy||lightingOperation!=null){
                if(numMacroCancel!=null||numMacroIdentity!=null){await PauseNumMacroRelay(false);numMacroPaused=false;numMacroAttempt=null;ReobserveNumMacroAfterPause();}
                return;
            }
            if(numMacroPaused||NumRomWorker.OrdinaryNumOperationPending)return;
            if(numMacroIdentity==signature||numMacroAttempt==signature)return;
            numMacroAttempt=signature;numMacroStarting=true;
            try{
                await PauseNumMacroRelay(false);numMacroPaused=false;
                if(closing||numMacroFinal||FirmwareBusy||driverBusy||lightingOperation!=null||NumRomWorker.OrdinaryNumOperationPending){numMacroAttempt=null;return;}
                Macro20Info info=null;bool[] stored=null;
                if(macros){
                    bool lease=false;
                    try{
                        var client=await OpenMacro20(path,connection,CancellationToken.None);lease=true;
                        info=await client.Probe();stored=await client.StoredSlots();
                        // Retire the prior remote owner before the new stream resets its event serial.
                        await client.CancelRemote();
                    }finally{if(lease)CloseMacro20(path,connection);}
                }
                if(closing||numMacroFinal||numMacroPaused||FirmwareBusy||driverBusy||lightingOperation!=null||NumRomWorker.OrdinaryNumOperationPending||
                    serviceTransport.Controller.Connection(path)!=connection||serviceTransport.Controller.KeyRemapEpoch(path)!=epoch){numMacroAttempt=null;return;}
                if(stored!=null)foreach(var pair in numMacroBindings)if(stored[pair.Key-1])numMacroActiveBindings[pair.Key]=pair.Value.Copy();
                if(!calculator&&numMacroActiveBindings.Count==0)return;
                if(info!=null&&numMacroActiveBindings.Count!=0){
                    numMacroKdPath=path;numMacroKdConnection=connection;numMacroKdEpoch=epoch;numMacroKdRevision=info.revision;
                }else{numMacroKdPath=null;numMacroKdConnection=0;numMacroKdEpoch=null;numMacroKdRevision=0;}
                numMacroIdentity=signature;numMacroSeeded=false;numMacroLost=false;numMacroBitmap=0;
                var cancel=new CancellationTokenSource();numMacroCancel=cancel;int generation=++numMacroGeneration;
                var masks=new uint[20];foreach(var pair in numMacroActiveBindings)foreach(int key in pair.Value.keys)masks[pair.Key-1]|=1u<<key;
                if(calculator)numCalculator=new CalculatorLink{Path=path,Epoch=epoch,Connection=connection,ExtendedKeys=calculatorExtendedKeys};
                numMacroReader=numMacroWorker.WatchMacroKeys(cancel.Token,masks,
                    frame=>QueueNumMacroFrame(generation,frame),numCalculator==null?null:numCalculator.Commands);
                WatchNumMacroReader(generation,numMacroReader);
            }catch(Exception ex){PublishNumMacroRelayError(ex.Message);}
            finally{numMacroStarting=false;ReobserveNumMacroAfterPause();}
        }
        private async void WatchNumMacroReader(int generation,Task task)
        {
            string error=null;try{await task;}catch(OperationCanceledException){}catch(Exception ex){error=ex.Message;}
            if(generation!=numMacroGeneration)return;
            await PauseNumMacroRelay(false);numMacroPaused=false;
            if(error!=null)PublishNumMacroRelayError(error);
            ReobserveNumMacroAfterPause();
            // No idle retry or query timer. A user action or a real connection
            // event can request a new subscription with a fresh baseline.
        }
        private void QueueNumMacroFrame(int generation,NumMacroFrame frame)
        {
            bool post=false,overrun=false;CancellationTokenSource cancel=null;
            lock(numMacroInboxLock){
                if(generation!=numMacroGeneration)return;
                if(frame.Flags==4){numMacroInbox.Clear();numMacroLossPending=true;}
                var calculator=Volatile.Read(ref numCalculator);
                int capacity=calculator!=null&&(calculator.Active||calculator.EndingCapture)?32:8;
                if(numMacroInbox.Count>=capacity){numMacroInbox.Clear();numMacroOverflow=true;overrun=true;cancel=numMacroCancel;}
                if(!numMacroOverflow)numMacroInbox.Enqueue(frame);
                if(!numMacroPosted){numMacroPosted=true;post=true;}
            }
            if(overrun){try{if(cancel!=null)cancel.Cancel();}catch(ObjectDisposedException){}
                try{BeginInvoke((Action)(()=>PublishNumMacroRelayError("Очередь событий NumPad переполнена; повторно прочитайте макросы для запуска.")));}catch(InvalidOperationException){}}
            if(post)try{BeginInvoke((Action)(()=>{if(generation==numMacroGeneration)numMacroPump=PumpNumMacroFrames(generation);}));}catch(InvalidOperationException){}
        }
        private static bool NumMacroChord(Macro20Binding binding,uint bitmap)
        {foreach(int key in binding.keys)if((bitmap&(1u<<key))==0)return false;return true;}
        private async Task PumpNumMacroFrames(int generation)
        {
            Exception failure=null;CancellationToken token=numMacroCancel==null?new CancellationToken(true):numMacroCancel.Token;
            try{
                for(;;){
                    NumMacroFrame frame=null;bool overflow;
                    lock(numMacroInboxLock){overflow=numMacroOverflow;numMacroOverflow=false;
                        if(!overflow&&numMacroInbox.Count!=0)frame=numMacroInbox.Dequeue();
                        if(frame==null&&!overflow){numMacroPosted=false;return;}}
                    if(generation!=numMacroGeneration)return;
                    if(overflow){numMacroLost=true;numMacroSeeded=false;numMacroBitmap=0;Array.Clear(numMacroArmed,0,20);
                        await CancelNumRemote(numMacroKdPath,numMacroKdConnection,numMacroKdEpoch);
                        if(numMacroCancel!=null)numMacroCancel.Cancel();
                        PublishNumMacroRelayError("Очередь событий NumPad переполнена; повторно прочитайте макросы для запуска.");return;}
                    if(frame.Flags==4){numMacroLost=true;numMacroSeeded=false;numMacroBitmap=0;Array.Clear(numMacroArmed,0,20);
                        await CancelCalculatorAfterEventLoss();
                        if(numMacroActiveBindings.Count!=0&&!await CancelNumRemote(numMacroKdPath,numMacroKdConnection,numMacroKdEpoch))
                            throw new IOException("KD не подтвердила остановку удалённых макросов после потери событий NUM.");
                        lock(numMacroInboxLock){numMacroLossPending=false;}continue;}
                    if(frame.Flags==1){
                        numMacroBitmap=frame.Bitmap;numMacroSeeded=true;Array.Clear(numMacroArmed,0,20);
                        if(numMacroLost){
                            if(frame.Bitmap!=0)throw new IOException("NumPad не подтвердил отпускание всех клавиш после потери событий.");
                            await RearmCalculatorAfterEventLoss();
                        }
                        numMacroLost=false;
                        continue;
                    }
                    if(!numMacroSeeded||numMacroLost)continue;
                    uint previous=numMacroBitmap;numMacroBitmap=frame.Bitmap;
                    uint presses=frame.Bitmap&~previous;
                    if(presses!=0 && CapturePairKeys){
                        int count=0;
                        for(uint bits=presses;bits!=0;bits&=bits-1)count++;
                        NotifyPairPress(1,count);
                    }
                    CalculatorLink calculator=numCalculator;
                    if(calculator!=null&&calculator.EndingCapture){
                        await calculator.Gate.WaitAsync(token);
                        calculator.Gate.Release();
                        if(generation!=numMacroGeneration)return;
                    }
                    bool retiredCapture=calculator!=null&&frame.Sequence<=calculator.CapturedThrough;
                    bool captured=retiredCapture||calculator!=null&&calculator.Active;
                    bool consumed=retiredCapture||await RouteNumCalculator(calculator,frame,previous);
                    if(generation!=numMacroGeneration)return;
                    uint bitmap=frame.Bitmap;
                    if(calculator!=null){
                        captured|=calculator.Active;
                        if(captured)calculator.HiddenKeys|=bitmap|previous;
                        else if(consumed)calculator.HiddenKeys|=(bitmap|previous)&CalculatorDot;
                        // GAM masks captured keys until their physical release.
                        // Keep normal, unrelated macros working during the prompt.
                        previous&=~calculator.HiddenKeys;
                        bitmap&=~calculator.HiddenKeys;
                        calculator.HiddenKeys&=frame.Bitmap;
                    }
                    // Release owners armed by this subscription before any new
                    // completion. A seeded held chord never invents a release.
                    for(int id=1;id<=20;id++){
                        Macro20Binding binding;
                        if(!numMacroArmed[id-1]||!numMacroActiveBindings.TryGetValue(id,out binding)||NumMacroChord(binding,bitmap))continue;
                        numMacroArmed[id-1]=false;
                        await SendNumMacroEdge(generation,token,id,binding,false,frame.Sequence);
                    }
                    if(captured)continue;
                    uint working=previous&bitmap;
                    for(int bit=0;bit<21;bit++){
                        uint flag=1u<<bit;if((bitmap&flag)==0||(previous&flag)!=0)continue;
                        uint beforeBit=working;working|=flag;int best=0;Macro20Binding chosen=null;
                        foreach(var pair in numMacroActiveBindings){
                            var binding=pair.Value;
                            if(NumMacroChord(binding,beforeBit)||!NumMacroChord(binding,working))continue;
                            if(chosen==null||binding.keys.Length>chosen.keys.Length||binding.keys.Length==chosen.keys.Length&&pair.Key<best){best=pair.Key;chosen=binding;}
                        }
                        if(chosen==null)continue;
                        if(await SendNumMacroEdge(generation,token,best,chosen,true,frame.Sequence))numMacroArmed[best-1]=true;
                    }
                }
            }catch(Exception ex){failure=ex;}
            if(failure!=null&&generation==numMacroGeneration){
                numMacroLost=true;if(numMacroCancel!=null)numMacroCancel.Cancel();
                await CancelNumRemote(numMacroKdPath,numMacroKdConnection,numMacroKdEpoch);PublishNumMacroRelayError(failure.Message);
            }
        }
        private async Task<bool> SendNumMacroEdge(int generation,CancellationToken token,int id,Macro20Binding binding,bool down,uint serial)
        {
            if(generation!=numMacroGeneration||FirmwareBusy||driverBusy||lightingOperation!=null)throw new OperationCanceledException();token.ThrowIfCancellationRequested();
            lock(numMacroInboxLock){if(numMacroLossPending)return false;}
            bool lease=false;
            try{
                var client=await OpenMacro20(numMacroKdPath,numMacroKdConnection,token);lease=true;
                var info=await client.Probe();
                if(info.revision!=numMacroKdRevision||info.epoch!=numMacroKdEpoch)throw new IOException("Библиотека KD изменилась; повторно прочитайте макросы.");
                if(generation!=numMacroGeneration||FirmwareBusy||driverBusy||lightingOperation!=null)throw new OperationCanceledException();token.ThrowIfCancellationRequested();
                lock(numMacroInboxLock){if(numMacroLossPending)return false;}
                await client.Remote(id-1,binding.mode,binding.repeat,down,0x80000000u|(uint)id,serial,numMacroKdRevision);return true;
            }finally{if(lease)CloseMacro20(numMacroKdPath,numMacroKdConnection);}
        }
        private async void PublishNumMacroRelayError(string message)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeMacroRelayStatus&&window.__nativeMacroRelayStatus("+Program.Json.Serialize(message)+")");}catch(Exception){}
        }
    }
}
