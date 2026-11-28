using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private const uint CalculatorDot=1u<<20;
        private const int CalculatorRenewMilliseconds=240;
        // Physical NUM positions, independent of the Windows NumLock state.
        private static readonly byte[] CalculatorKeys={
            CalculatorProtocol.MemoryClear,CalculatorProtocol.MemoryRecall,
            CalculatorProtocol.MemoryAdd,CalculatorProtocol.MemorySubtract,
            18,15,14,13,8,9,10,12,5,6,7,2,3,4,16,1,CalculatorProtocol.Decimal
        };

        private sealed class CalculatorLink
        {
            internal string Path,Epoch;
            internal uint Connection,Token,DotSequence,HiddenKeys,CaptureSequence,CapturedThrough;
            internal volatile bool Active,EndingCapture;
            internal bool ExtendedKeys,RenewingActive;
            internal readonly Stopwatch HoldTime=new Stopwatch();
            internal readonly Stopwatch KdActivity=new Stopwatch();
            internal readonly SemaphoreSlim Gate=new SemaphoreSlim(1,1);
            internal readonly NumCalculatorCommands Commands=new NumCalculatorCommands();
        }

        private CalculatorLink numCalculator;
        private System.Windows.Forms.Timer calculatorRenew;
        private uint calculatorToken;
        private uint calculatorProbeConnection;
        private string calculatorProbePath,calculatorProbeEpoch;
        private bool calculatorProbing,calculatorSupported,calculatorExtendedKeys;

        private bool ObserveCalculatorSupport(string path,uint connection,string epoch)
        {
            if(connection==calculatorProbeConnection&&epoch==calculatorProbeEpoch&&
                String.Equals(path,calculatorProbePath,StringComparison.OrdinalIgnoreCase))
                return calculatorSupported;
            if(!calculatorProbing)ProbeCalculatorSupport(path,connection,epoch);
            return false;
        }

        private async void ProbeCalculatorSupport(string path,uint connection,string epoch)
        {
            var controller=serviceTransport.Controller;
            if(!controller.Ready(path)||!controller.BeginKeyRemap(path,connection))return;
            calculatorProbing=true;
            calculatorSupported=false;
            calculatorExtendedKeys=false;
            calculatorProbeConnection=connection;
            calculatorProbePath=path;
            calculatorProbeEpoch=epoch;
            try{
                byte[] response=await KdKeyRemapCall(path,connection,CalculatorProtocol.Operation,
                    CalculatorProtocol.Request(CalculatorProtocol.ExtendedProbe,0,0));
                bool extended=CalculatorProtocol.Read(response,CalculatorProtocol.ExtendedProbe,0)!=null;
                bool supported=extended;
                if(!supported){
                    response=await KdKeyRemapCall(path,connection,CalculatorProtocol.Operation,
                        CalculatorProtocol.Request(CalculatorProtocol.Probe,0,0));
                    supported=CalculatorProtocol.Read(response,CalculatorProtocol.Probe,0)!=null;
                }
                if(controller.Connection(path)!=connection||controller.KeyRemapEpoch(path)!=epoch)return;
                calculatorSupported=supported;
                calculatorExtendedKeys=extended;
                if(calculatorSupported)ReobserveNumMacroAfterPause();
            }catch(Exception error){if(!closing)LogWindowError("Проверка поддержки калькулятора",error);}
            finally{
                calculatorProbing=false;
                controller.EndKeyRemap(path,connection);
            }
        }

        private async Task<CalculatorProtocol.Reply> CalculatorKdCall(CalculatorLink link,byte action,uint token,byte key=0)
        {
            var controller=serviceTransport.Controller;
            var wait=Stopwatch.StartNew();
            while(true){
                if(controller.KeyRemapEpoch(link.Path)!=link.Epoch||!controller.Ready(link.Path))
                    throw new IOException("Подключение КД для калькулятора изменилось.");
                if(controller.BeginKeyRemap(link.Path,link.Connection))break;
                if(wait.ElapsedMilliseconds>=64)throw new IOException("Канал КД для калькулятора занят.");
                await Task.Delay(8);
            }
            try{
                byte[] response=await KdKeyRemapCall(link.Path,link.Connection,CalculatorProtocol.Operation,
                    CalculatorProtocol.Request(action,token,key));
                return CalculatorProtocol.Read(response,action,token);
            }finally{controller.EndKeyRemap(link.Path,link.Connection);}
        }

        private void StartCalculatorRenew()
        {
            if(calculatorRenew==null){
                calculatorRenew=new System.Windows.Forms.Timer{Interval=CalculatorRenewMilliseconds};
                calculatorRenew.Tick+=async delegate{await RenewNumCalculator();};
            }
            calculatorRenew.Interval=CalculatorRenewMilliseconds;
            calculatorRenew.Start();
        }

        private async Task RenewNumCalculator()
        {
            CalculatorLink link=numCalculator;
            if(link==null||link.Token==0)return;
            if(link.Active){await RenewActiveCalculator(link);return;}
            if(!link.Gate.Wait(0))return;
            try{
                bool keep=false;
                try{keep=await RefreshCalculatorMode(link);}catch(Exception){}
                if(!keep)await EndNumCalculator(link);
            }finally{link.Gate.Release();}
        }

        private bool IsActiveCalculator(CalculatorLink link,uint token)
        {
            return numCalculator==link&&link.Active&&link.Token==token;
        }

        private async Task RenewActiveCalculator(CalculatorLink link)
        {
            if(link.RenewingActive)return;
            link.RenewingActive=true;
            uint token=link.Token;
            bool keep=false;
            try{
                if(!closing&&!FirmwareBusy&&!serviceSuspended&&link.Commands.Enabled){
                    // NUM renewal runs on its own collection. Do not hold the
                    // calculator input gate while waiting for that reply.
                    var num=await link.Commands.Send(NumCalculatorCommands.Renew);
                    keep=num.Flags==0;
                    if(keep&&IsActiveCalculator(link,token)&&
                        link.KdActivity.ElapsedMilliseconds>=CalculatorRenewMilliseconds&&link.Gate.Wait(0)){
                        try{
                            var kd=await CalculatorKdCall(link,CalculatorProtocol.Renew,token);
                            keep=kd.Phase==CalculatorProtocol.Active;
                            if(keep)link.KdActivity.Restart();
                        }finally{link.Gate.Release();}
                    }
                }
            }catch(Exception){keep=false;}
            finally{link.RenewingActive=false;}
            if(keep||!IsActiveCalculator(link,token))return;
            await link.Gate.WaitAsync();
            try{if(IsActiveCalculator(link,token))await EndNumCalculator(link);}
            finally{link.Gate.Release();}
        }

        private async Task<bool> RefreshCalculatorMode(CalculatorLink link)
        {
            if(closing||FirmwareBusy||serviceSuspended||!link.Commands.Enabled)return false;
            var num=await link.Commands.Send(NumCalculatorCommands.Renew);
            if(num.Flags!=0)return false;
            var kd=await CalculatorKdCall(link,CalculatorProtocol.Renew,link.Token);
            if(kd.Phase==CalculatorProtocol.Closed)return false;
            if(kd.Phase!=CalculatorProtocol.Ready){
                ScheduleCalculatorHoldCheck(link);
                return true;
            }
            // GAM checks the original decimal edge, three seconds, and the live
            // switch before muting any of its ordinary Windows reports.
            num=await link.Commands.Send(NumCalculatorCommands.Capture,link.DotSequence);
            if(num.Flags==4){ScheduleCalculatorHoldCheck(link);return true;}
            if(num.Flags!=0)return false;
            link.HiddenKeys|=num.Bitmap;
            link.CaptureSequence=num.Sequence;
            kd=await CalculatorKdCall(link,CalculatorProtocol.Activate,link.Token);
            if(kd.Phase!=CalculatorProtocol.Active)return false;
            link.Active=true;
            link.KdActivity.Restart();
            if(calculatorRenew!=null)calculatorRenew.Interval=CalculatorRenewMilliseconds;
            return true;
        }

        private void ScheduleCalculatorHoldCheck(CalculatorLink link)
        {
            if(numCalculator!=link||calculatorRenew==null)return;
            int remaining=3000-(int)link.HoldTime.ElapsedMilliseconds;
            calculatorRenew.Interval=Math.Min(CalculatorRenewMilliseconds,Math.Max(25,remaining));
        }

        private static async Task PassCalculatorDot(CalculatorLink link,uint sequence)
        {
            var result=await link.Commands.Send(NumCalculatorCommands.Pass,sequence);
            if(result.Flags==8)await link.Commands.Send(NumCalculatorCommands.Enable);
        }

        private static async void ObserveLateCalculatorProbe(Task<CalculatorProtocol.Reply> probe)
        {
            try{await probe;}catch(Exception){}
        }

        private async Task<bool> RouteNumCalculator(CalculatorLink link,NumMacroFrame frame,uint previous)
        {
            if(link==null||!link.Commands.Enabled)return false;
            uint pressed=frame.Bitmap&~previous;
            if(link.Token==0&&(pressed&CalculatorDot)==0)return false;
            if(link.Active&&(pressed==0||frame.Sequence<=link.CaptureSequence))return true;
            await link.Gate.WaitAsync();
            try{
                try{return await RouteCalculatorKeys(link,frame,pressed);}catch(Exception){}
                bool consumed=link.Token!=0;
                if(consumed)await EndNumCalculator(link);
                else if(link.Commands.Enabled){
                    try{await PassCalculatorDot(link,frame.Sequence);}catch(Exception){}
                }
                return consumed;
            }finally{link.Gate.Release();}
        }

        private async Task<bool> RouteCalculatorKeys(CalculatorLink link,NumMacroFrame frame,uint pressed)
        {
            if(numCalculator!=link||closing||FirmwareBusy||serviceSuspended)return link.Token!=0;
            if(link.Token!=0){
                if(!link.Active&&(frame.Bitmap&CalculatorDot)==0){
                    await EndNumCalculator(link);return true;
                }
                if(link.Active&&frame.Sequence>link.CaptureSequence)
                    for(int bit=0;bit<CalculatorKeys.Length;bit++){
                        if((pressed&(1u<<bit))!=0&&!await SendCalculatorKey(link,bit))break;
                    }
                return true;
            }
            if((pressed&CalculatorDot)==0)return false;
            var physical=CalculatorKdCall(link,CalculatorProtocol.Probe,0);
            if(await Task.WhenAny(physical,Task.Delay(80))!=physical){
                // The input decision has a deadline. The native request still
                // owns its channel until the stock transport drains its result.
                ObserveLateCalculatorProbe(physical);
                await PassCalculatorDot(link,frame.Sequence);
                return false;
            }
            var probe=await physical;
            if(probe==null||!probe.PhysicalFn||probe.Phase!=CalculatorProtocol.Closed){
                await PassCalculatorDot(link,frame.Sequence);return false;
            }
            var accepted=await link.Commands.Send(NumCalculatorCommands.Accept,frame.Sequence);
            if(accepted.Flags==8)await link.Commands.Send(NumCalculatorCommands.Enable);
            if(accepted.Flags!=0)return false;
            if((accepted.Bitmap&CalculatorDot)==0)return true;
            do{unchecked{calculatorToken++;}}while(calculatorToken==0);
            link.Token=calculatorToken;
            link.DotSequence=frame.Sequence;
            var begin=await CalculatorKdCall(link,CalculatorProtocol.Begin,link.Token);
            if(begin.Phase!=CalculatorProtocol.Holding)await EndNumCalculator(link);
            else{link.HoldTime.Restart();StartCalculatorRenew();}
            return true;
        }

        private async Task<bool> SendCalculatorKey(CalculatorLink link,int bit)
        {
            byte key=CalculatorKeys[bit];
            if(bit<4&&(!link.ExtendedKeys||link.Commands.LegacyMuteExit)){
                if(bit==3){await EndNumCalculator(link);return false;}
                if(bit!=1)return true;
                key=17; // Backspace for the first calculator builds.
            }
            if(key==CalculatorProtocol.Decimal&&!link.ExtendedKeys){
                var status=await CalculatorKdCall(link,CalculatorProtocol.Probe,0);
                if(status==null||status.Phase!=CalculatorProtocol.Active||status.PhysicalFn){
                    await EndNumCalculator(link);return false;
                }
            }
            for(int attempt=0;;attempt++){
                var reply=await CalculatorKdCall(link,CalculatorProtocol.Key,link.Token,key);
                if(!reply.Busy){
                    if(reply.Phase==CalculatorProtocol.Closed){await EndNumCalculator(link,true);return false;}
                    if(reply.Phase!=CalculatorProtocol.Active)throw new IOException("Сеанс калькулятора КД изменился.");
                    link.KdActivity.Restart();
                    return true;
                }
                // The exact BUSY receipt confirms this make was not enqueued.
                if(attempt==5)throw new IOException("Очередь клавиш калькулятора КД занята.");
                await Task.Yield();
            }
        }

        private async Task EndNumCalculator(CalculatorLink link,bool kdClosed=false)
        {
            uint token=link.Token;
            link.EndingCapture=link.Active;
            link.Token=link.DotSequence=link.CaptureSequence=0;
            link.Active=false;
            link.HoldTime.Reset();
            link.KdActivity.Reset();
            if(numCalculator==link&&calculatorRenew!=null)calculatorRenew.Stop();
            if(token==0)return;
            // Either device can still restore its normal mode if its peer is gone.
            try{
                var release=ReleaseCalculatorNum(link);
                if(!kdClosed)await Task.WhenAll(release,ReleaseCalculatorKd(link,token));
                var num=await release;
                if(link.EndingCapture){
                    if(num!=null&&num.Flags==0){
                        link.CapturedThrough=num.Sequence;
                        link.HiddenKeys|=num.Bitmap;
                    }else if(numCalculator==link&&numMacroCancel!=null)numMacroCancel.Cancel();
                }
            }finally{link.EndingCapture=false;}
        }

        private static async Task<NumMacroFrame> ReleaseCalculatorNum(CalculatorLink link)
        {
            if(link.Commands.Enabled)
                try{return await link.Commands.Send(NumCalculatorCommands.Exit);}catch(Exception){}
            return null;
        }

        private async Task ReleaseCalculatorKd(CalculatorLink link,uint token)
        {
            try{await CalculatorKdCall(link,CalculatorProtocol.Exit,token);}catch(Exception){}
        }

        private CalculatorLink DetachNumCalculator()
        {
            CalculatorLink link=numCalculator;
            numCalculator=null;
            if(calculatorRenew!=null){calculatorRenew.Stop();calculatorRenew.Dispose();calculatorRenew=null;}
            if(link!=null)link.Commands.Stop();
            return link;
        }

        private async Task DisposeNumCalculator(CalculatorLink link)
        {
            if(link==null)return;
            await link.Gate.WaitAsync();
            try{await EndNumCalculator(link);}
            finally{link.Gate.Release();link.Commands.Dispose();link.Gate.Dispose();}
        }

        private async Task CancelCalculatorAfterEventLoss()
        {
            CalculatorLink link=numCalculator;
            if(link==null)return;
            await link.Gate.WaitAsync();
            try{await EndNumCalculator(link);}
            finally{link.Gate.Release();}
        }

        private async Task RearmCalculatorAfterEventLoss()
        {
            CalculatorLink link=numCalculator;
            if(link==null||!link.Commands.Enabled)return;
            link.HiddenKeys=0;
            await link.Commands.Send(NumCalculatorCommands.Enable);
        }

        private async void CalculatorNumRemoved(string path)
        {
            if(numCalculator==null||!NumControlPath(path))return;
            try{await PauseNumMacroRelay(false);}
            catch(Exception){}
            finally{if(!NumRomWorker.OrdinaryNumOperationPending)numMacroPaused=false;}
        }
    }
}
