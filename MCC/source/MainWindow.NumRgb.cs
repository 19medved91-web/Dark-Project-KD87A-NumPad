using System;
using System.Collections;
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
        private uint numRgbConnection=1;
        private bool numRgbReadPending=true,numRgbReadScheduled,numRgbOperation,numRgbUnsupported;
        private TaskCompletionSource<bool> numBackgroundOperation;
        private bool rgbSaveWaitingForNum;
        private NumRgbState numRgbActual;

        private void NumRgbHidChanged(string path)
        {
            if(!NumControlPath(path))return;
            unchecked{numRgbConnection++;if(numRgbConnection==0)numRgbConnection=1;}
            numRgbActual=null;numRgbUnsupported=false;numRgbReadPending=true;
            PublishNumRgbBackground(0,"connection",false,"Подключение NumPad изменилось.",numRgbConnection,null);
        }
        private bool NumRgbBlocked
        {get{return FirmwareBusy||driverBusy||serviceSuspended||(serviceRgb!=null&&serviceRgb.Busy);}}
        private bool NumBackgroundBlocked {get{return NumRgbBlocked||rgbSaveWaitingForNum;}}

        private Task PendingNumBackgroundOperation()
        {
            if(numBackgroundOperation==null||rgbSaveWaitingForNum)return null;
            rgbSaveWaitingForNum=true;
            return numBackgroundOperation.Task;
        }

        private void CompleteNumBackgroundOperation()
        {
            var operation=numBackgroundOperation;
            numBackgroundOperation=null;
            operation.TrySetResult(true);
        }

        private void ScheduleNumRgbRead()
        {
            if(!numRgbReadPending||numRgbReadScheduled||NumBackgroundBlocked||firmwareNumCaptureBusy||
                closing||Program.TestMode||firmwareNumStatus==null||firmwareNumStatus.Phase!="user"||
                web==null||web.CoreWebView2==null)return;
            numRgbReadScheduled=true;
            try{BeginInvoke((Action)(async delegate{
                numRgbReadScheduled=false;
                if(closing||NumBackgroundBlocked)return;
                numRgbReadPending=false;
                await RunNumRgb(0,"read",null);
            }));}catch(InvalidOperationException){numRgbReadScheduled=false;}
        }
        private static int NumRgbInt(Dictionary<string,object> message,string name,int min,int max)
        {
            object raw;if(!message.TryGetValue(name,out raw)||!(raw is int)||(int)raw<min||(int)raw>max)
                throw new ArgumentException("Некорректное поле RGB NumPad: "+name);
            return (int)raw;
        }
        private static uint NumRgbUint(Dictionary<string,object> message,string name,bool zero)
        {
            object raw;if(!message.TryGetValue(name,out raw)||(raw is bool)||!(raw is int||raw is long||raw is decimal))
                throw new ArgumentException("Некорректное поле RGB NumPad: "+name);
            decimal number=Convert.ToDecimal(raw,System.Globalization.CultureInfo.InvariantCulture);
            if(number!=Decimal.Truncate(number)||number<(zero?0:1)||number>uint.MaxValue)
                throw new ArgumentException("Некорректное поле RGB NumPad: "+name);
            return (uint)number;
        }
        private static IList NumRgbList(Dictionary<string,object> message,string name,int count)
        {
            object raw;IList value=message.TryGetValue(name,out raw)?raw as IList:null;
            if(value==null||value.Count!=count)throw new ArgumentException("Неполные данные RGB NumPad: "+name);
            return value;
        }
        private static byte[] NumRgbByteList(Dictionary<string,object> message,string name,int count,int min,int max)
        {
            IList list=NumRgbList(message,name,count);var bytes=new byte[count];
            for(int i=0;i<count;i++){
                if(!(list[i] is int)||(int)list[i]<min||(int)list[i]>max)throw new ArgumentException("Некорректные данные RGB NumPad: "+name);
                bytes[i]=(byte)(int)list[i];
            }
            return bytes;
        }
        private sealed class NumRgbRequest
        {
            internal int Id,Profile,Fields,Brightness,Speed;
            internal uint Connection,Revision,Epoch,KdConnection,KdRevision,KdObjectRevision;
            internal string KdEpoch;
            internal bool Enabled;
            internal byte[][] Profiles;
            internal byte[] Brightnesses,Speeds,Scene;
            internal bool[] Power;
        }
        private static NumRgbRequest ParseNumRgb(Dictionary<string,object> message,string operation)
        {
            var request=new NumRgbRequest{Id=NumRgbInt(message,"requestId",1,int.MaxValue),Connection=NumRgbUint(message,"connection",operation=="read")};
            if(operation=="read")return request;
            if(operation=="save"){
                request.Epoch=NumRgbUint(message,"epoch",false);
                request.Profile=NumRgbInt(message,"selected",0,2);
                IList profiles=NumRgbList(message,"profiles",3);request.Profiles=new byte[3][];
                for(int p=0;p<3;p++){
                    IList list=profiles[p] as IList;if(list==null||list.Count!=512)throw new ArgumentException("Нужны три полные схемы RGB NumPad.");
                    request.Profiles[p]=new byte[512];for(int i=0;i<512;i++){
                        if(!(list[i] is int)||(int)list[i]<0||(int)list[i]>255)throw new ArgumentException("Неверная схема RGB NumPad.");
                        request.Profiles[p][i]=(byte)(int)list[i];
                    }
                }
                request.Brightnesses=NumRgbByteList(message,"brightness",3,0,5);request.Speeds=NumRgbByteList(message,"speed",3,1,6);
                IList enabled=NumRgbList(message,"enabled",3);request.Power=new bool[3];
                for(int i=0;i<3;i++){if(!(enabled[i] is bool))throw new ArgumentException("Неверное питание RGB NumPad.");request.Power[i]=(bool)enabled[i];}
                return request;
            }
            request.Profile=NumRgbInt(message,"profile",0,2);request.Epoch=NumRgbUint(message,"epoch",false);
            if(operation=="select"){request.Revision=NumRgbUint(message,"revision",false);return request;}
            if(operation=="mirror"){
                request.Scene=NumRgbByteList(message,"scene",512,0,255);
                request.KdConnection=NumRgbUint(message,"kdConnection",false);
                request.KdRevision=NumRgbUint(message,"kdRevision",false);
                request.KdObjectRevision=NumRgbUint(message,"kdObjectRevision",false);
                object kdEpoch;
                request.KdEpoch=message.TryGetValue("kdEpoch",out kdEpoch)?kdEpoch as string:null;
                if(String.IsNullOrEmpty(request.KdEpoch))throw new ArgumentException("Не указан сеанс RGB-профиля KD87A.");
            }else request.Fields=NumRgbInt(message,"fields",1,7);
            request.Brightness=NumRgbInt(message,"brightness",0,5);request.Speed=NumRgbInt(message,"speed",1,6);
            object power;if(!message.TryGetValue("enabled",out power)||!(power is bool))throw new ArgumentException("Неверное питание RGB NumPad.");
            request.Enabled=(bool)power;return request;
        }
        private void CheckNumRgbMirrorSource(NumRgbRequest request)
        {
            string path=null;
            if(serviceDiscovery!=null)foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){
                if(path!=null)throw new IOException("Для синхронизации RGB оставьте подключённой одну KD87A.");
                path=entry.Path;
            }
            var controller=serviceTransport==null?null:serviceTransport.Controller;
            if(path==null||controller==null||!controller.Ready(path)||
                controller.Connection(path)!=request.KdConnection||controller.RgbProfileEpoch(path)!=request.KdEpoch)
                throw new IOException("Подключение KD87A изменилось перед синхронизацией RGB.");
            RgbProfileState source=controller.RgbProfiles(path);
            if(source==null||source.Revision!=request.KdRevision||source.Selected!=request.Profile||
                source.ObjectRevisions[request.Profile]!=request.KdObjectRevision||source.Brightness[request.Profile]!=request.Brightness||
                source.Speed[request.Profile]!=request.Speed||((source.EnabledMask&(1<<request.Profile))!=0)!=request.Enabled)
                throw new IOException("Активный RGB-профиль KD87A изменился перед синхронизацией.");
            if(controller.LightingPending(path))
                throw new IOException("Дождитесь подтверждения режима подсветки KD87A.");
            LightingStatus lighting=controller.LightingActual(path);
            if(lighting!=null&&lighting.WindowsEnabled)
                throw new IOException("Подсветкой KD87A управляет Windows.");
            if(windowsLightingSettings==null||windowsLightingSettings.GlobalEnabled!=true)return;
            foreach(var policy in windowsLightingSettings.States)
                if(policy.target=="KD"&&policy.known&&policy.enabled)
                    throw new IOException("Подсветкой KD87A управляет Windows.");
        }
        private async Task NumRgbFromUi(Dictionary<string,object> message,string operation)
        {
            if(Program.TestMode||closing)return;
            NumRgbRequest request=null;string parseError=null;
            try{request=ParseNumRgb(message,operation);}
            catch(Exception ex){parseError=ex.Message;}
            if(parseError!=null){
                object raw;int id=message.TryGetValue("requestId",out raw)&&raw is int?(int)raw:0;
                await PublishNumRgb(id,operation,false,parseError,numRgbConnection,null);return;
            }
            await RunNumRgb(request.Id,operation,request);
        }
        private async Task RunNumRgb(int id,string operation,NumRgbRequest request)
        {
            bool mirror=operation=="mirror",save=operation=="save";
            Task background=save||mirror?PendingNumBackgroundOperation():null;
            if(background!=null){
                try{await background;}
                finally{rgbSaveWaitingForNum=false;}
                if(closing)return;
            }
            uint connection=numRgbConnection;
            if(NumBackgroundBlocked||(save||mirror)&&lightingOperation!=null){
                if(id==0){numRgbReadPending=true;return;}
                await PublishNumRgb(id,operation,false,"Дождитесь завершения операции с устройством.",connection,null);return;
            }
            if(request!=null&&request.Connection!=0&&request.Connection!=connection){
                await PublishNumRgb(id,operation,false,"Подключение NumPad изменилось.",connection,null);return;
            }
            if(request!=null&&(save||mirror||operation=="select"||operation=="levels")&&
                (numRgbActual==null||numRgbActual.Epoch!=request.Epoch)){
                await PublishNumRgb(id,operation,false,"Состояние RGB NumPad изменилось. Прочитайте его заново.",connection,null);return;
            }
            var worker=new NumRomWorker();var cancellation=new CancellationTokenSource();
            firmwareNumWorker=worker;firmwareNumCancellation=cancellation;numRgbOperation=true;
            if(id==0)numBackgroundOperation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            NumRgbState result=null;string error=null;NumRgbWindowsPolicyScope policyScope=null;
            try{
                try{
                if(mirror)CheckNumRgbMirrorSource(request);
                if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();
                await firmwareNumCaptureTask;
                await PublishFirmware();
                cancellation.Token.ThrowIfCancellationRequested();
                if(save||mirror||operation=="select"){
                    policyScope=await PrepareNumRgbWindowsPolicy(worker,connection,cancellation.Token,!mirror);
                    if(policyScope.Epoch!=request.Epoch)throw new IOException("Сеанс RGB NumPad изменился до передачи схемы.");
                    if(mirror)CheckNumRgbMirrorSource(request);
                    policyScope.FirmwareCommandStarted();
                }
                if(operation=="read")result=await worker.ReadRgbState(cancellation.Token);
                else if(save)result=await worker.SaveRgb(request.Profiles,request.Profile,request.Brightnesses,request.Speeds,request.Power,cancellation.Token,policyScope.Epoch,policyScope.Identity);
                else if(mirror)result=await worker.MirrorRgbProfile(request.Profile,request.Scene,request.Brightness,request.Speed,request.Enabled,cancellation.Token,policyScope.Epoch,policyScope.Identity);
                else if(operation=="select")result=await worker.SelectRgb(request.Profile,request.Revision,cancellation.Token,policyScope.Epoch,policyScope.Identity);
                else result=await worker.SetRgbLevelsImmediate(request.Profile,request.Fields,request.Brightness,request.Speed,request.Enabled,cancellation.Token,request.Epoch);
                if(connection!=numRgbConnection)throw new IOException("Подключение NumPad изменилось во время операции RGB.");
                if(operation=="read"&&result!=null)numRgbUnsupported=!result.Supported;
                // Legacy capability is a successful read, not a usable
                // schema4 profile/epoch for later write requests.
                numRgbActual=result!=null&&result.Supported?result:null;
                NumWindowsRgbObserved(result);
            }catch(OperationCanceledException){error="Операция RGB NumPad остановлена.";}
            catch(Exception ex){error=ex.Message;}
                if(policyScope!=null){
                    string completion=await CompleteNumRgbWindowsPolicy(policyScope,error==null,!policyScope.Started,result,cancellation.Token);
                    if(completion!=null)error=error==null?completion:error+" "+completion;
                }
            }finally{
                worker.Dispose();cancellation.Dispose();
                if(firmwareNumWorker==worker){firmwareNumWorker=null;firmwareNumCancellation=null;}
                numRgbOperation=false;
                if(id==0)CompleteNumBackgroundOperation();
                ResumeNumBrightnessSync();
            }
            if(error!=null&&numRgbActual!=null)numRgbActual.FirmwareVersion=null;
            if(!closing){
                if(operation=="save"&&error==null&&connection==numRgbConnection)numRgbReadPending=false;
                if(error==null)RetryNumInputAfterExternalCompletion();
                await PublishNumRgb(id,operation,error==null,error,connection,result);
                await PublishFirmware();PublishService();
            }
        }
        private async void PublishNumRgbBackground(int id,string operation,bool ok,string error,uint connection,NumRgbState state)
        {await PublishNumRgb(id,operation,ok,error,connection,state);}
        private async Task PublishNumRgb(int id,string operation,bool ok,string error,uint connection,NumRgbState state)
        {
            // A browser publication must not hold up an already requested
            // metadata refresh after the RGB worker has released ownership.
            if(!closing&&!serviceSuspended&&firmwareNumCaptureDirty)StartNumFirmwareCapture();
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            var envelope=new{requestId=id,operation=operation,ok=ok,error=error,connection=connection,state=state};
            try{await web.ExecuteScriptAsync("window.__nativeNumRgbState&&window.__nativeNumRgbState("+Program.Json.Serialize(envelope)+")");}
            catch(Exception){}
        }
    }
}
