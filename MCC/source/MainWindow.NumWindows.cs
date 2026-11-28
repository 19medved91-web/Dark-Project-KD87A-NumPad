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
        private NumLightingState numWindowsActual;
        private uint numWindowsConnection;
        private bool numWindowsReadPending=true,numWindowsReadScheduled,numWindowsOperation;

        private sealed class NumWindowsRequest
        {
            internal int Id,Value;
            internal uint Connection,Epoch,RegistryRevision;
            internal bool Enabled;
        }

        private void NumWindowsHidChanged(string path)
        {
            if(!NumControlPath(path))return;
            numWindowsActual=null;numWindowsConnection=0;numWindowsReadPending=true;
            PublishNumWindowsBackground(0,"connection",false,"Подключение NumPad изменилось.",numRgbConnection);
        }

        private void ScheduleNumWindowsRead()
        {
            if(!numWindowsReadPending||numWindowsReadScheduled||NumBackgroundBlocked||firmwareNumCaptureBusy||
                closing||Program.TestMode||firmwareNumStatus==null||firmwareNumStatus.Phase!="user"||
                windowsLightingSettings==null||web==null||web.CoreWebView2==null)return;
            numWindowsReadScheduled=true;
            try{BeginInvoke((Action)(async delegate{
                numWindowsReadScheduled=false;
                if(closing||NumBackgroundBlocked)return;
                numWindowsReadPending=false;
                await RunNumWindows("read",new NumWindowsRequest{Connection=numRgbConnection});
            }));}catch(InvalidOperationException){numWindowsReadScheduled=false;}
        }

        private async void NumWindowsSettingsChanged(bool policy)
        {
            if(closing||serviceSuspended)return;
            if(policy)numWindowsReadPending=true;
            await PublishNumWindows(0,"policy",true,null,numRgbConnection);
            ScheduleNumWindowsRead();
            ResumeNumBrightnessSync();
        }

        private void NumWindowsRgbObserved(NumRgbState state)
        {
            if(state==null||!state.Supported)return;
            if(numWindowsConnection!=numRgbConnection||numWindowsActual==null||
                numWindowsActual.Supported&&numWindowsActual.Epoch!=state.Epoch){
                numWindowsActual=null;numWindowsConnection=0;numWindowsReadPending=true;return;
            }
            if(!numWindowsActual.Supported)return;
            if(!state.WindowsSupported){numWindowsActual=null;numWindowsConnection=0;numWindowsReadPending=true;return;}
            numWindowsActual.Preferred=state.WindowsPreferred;numWindowsActual.Allowed=state.WindowsAllowed;
            numWindowsActual.Active=state.WindowsActive;numWindowsActual.Pending=state.Busy;
            PublishNumWindowsBackground(0,"rgb",true,null,numRgbConnection);
        }

        private async Task NumWindowsFromUi(Dictionary<string,object> message,string operation)
        {
            if(Program.TestMode||closing)return;
            NumWindowsRequest request=null;string error=null;
            try{
                request=new NumWindowsRequest{Id=NumRgbInt(message,"requestId",1,int.MaxValue),
                    Connection=NumRgbUint(message,"connection",false)};
                if(operation!="read"){
                    request.Epoch=NumRgbUint(message,"epoch",false);
                    request.RegistryRevision=NumRgbUint(message,"registryRevision",false);
                }
                if(operation=="mode"){
                    object enabled;if(!message.TryGetValue("enabled",out enabled)||!(enabled is bool))
                        throw new ArgumentException("Некорректный режим Windows NumPad.");
                    request.Enabled=(bool)enabled;
                }else if(operation=="brightness")request.Value=NumRgbInt(message,"value",0,100);
                else if(operation!="read")throw new ArgumentException("Неизвестная операция Windows NumPad.");
            }catch(Exception ex){error=ex.Message;}
            if(error!=null){
                object raw;int id=message.TryGetValue("requestId",out raw)&&raw is int?(int)raw:0;
                if(operation=="brightness")await PublishNumWindowsBrightness(id,numRgbConnection,null,error);
                await PublishNumWindows(id,operation,false,error,numRgbConnection);return;
            }
            await RunNumWindows(operation,request);
        }

        private void CheckNumWindowsConnection(uint connection)
        {
            if(closing||serviceSuspended||connection!=numRgbConnection)
                throw new IOException("Подключение NumPad изменилось во время операции Windows.");
        }

        private WindowsLightingDeviceState NumWindowsPolicy(NumLightingState state)
        {
            if(state==null||windowsLightingSettings==null||state.Container==Guid.Empty)return null;
            HidLampEntry lamp=windowsLightingSettings.Find(2,state.Container);
            if(lamp==null||lamp.Target!=2||lamp.Vendor!=0x0c45||lamp.Product!=(NumRomWorker.SelectedModel==NumPadModel.GMS?0x8006:0x8007))return null;
            WindowsLightingDeviceState result=null;
            foreach(var row in windowsLightingSettings.States)if(row.Device.Target==2&&row.Device.Product==lamp.Product){
                if(result!=null)return null;result=row;
            }
            return result!=null&&String.Equals(result.Device.Path,lamp.Path,StringComparison.OrdinalIgnoreCase)&&
                result.Device.ContainerId==state.Container?result:null;
        }

        private bool NumWindowsBrightnessAvailable
        {
            get{
                var state=numWindowsConnection==numRgbConnection?numWindowsActual:null;
                var policy=NumWindowsPolicy(state);
                return state!=null&&state.Supported&&state.Preferred&&state.Allowed&&policy!=null&&
                    policy.known&&policy.enabled&&policy.brightnessKnown&&windowsLightingSettings.GlobalEnabled==true;
            }
        }

        private bool NumWindowsPreferredForSync
        {get{return numWindowsConnection==numRgbConnection&&numWindowsActual!=null&&
            numWindowsActual.Supported&&numWindowsActual.Preferred;}}

        private bool NumWindowsSyncBusy
        {get{return NumBackgroundBlocked||lightingOperation!=null||numWindowsOperation;}}

        private Task<bool> SetNumWindowsBrightnessFromSync(int percent)
        {
            if(percent<0||percent>100||!NumWindowsBrightnessAvailable||NumRgbBlocked||lightingOperation!=null)
                return Task.FromResult(false);
            return RunNumWindows("brightness",new NumWindowsRequest{Connection=numRgbConnection,
                Epoch=numWindowsActual.Epoch,RegistryRevision=windowsLightingSettings.Revision,Value=percent});
        }

        private sealed class NumRgbWindowsPolicyScope
        {
            private readonly MainWindow owner;
            internal readonly NumRomWorker Worker;
            internal readonly uint Connection,Epoch;
            internal readonly NumLightingState Identity;
            internal readonly NumRgbState BeforeRgb;
            internal readonly WindowsLightingSettings.WindowsLightingTransaction Policy;
            internal bool Started,Finished;
            internal NumRgbWindowsPolicyScope(MainWindow owner,NumRomWorker worker,uint connection,
                NumLightingState identity,NumRgbState rgb,WindowsLightingSettings.WindowsLightingTransaction policy)
            {
                this.owner=owner;Worker=worker;Connection=connection;Epoch=rgb.Epoch;
                Identity=identity;BeforeRgb=rgb;Policy=policy;
            }
            internal void FirmwareCommandStarted()
            {
                if(Finished||Started)throw new InvalidOperationException("Передача RGB NumPad уже начата или завершена.");
                owner.CheckNumWindowsConnection(Connection);
                if(!owner.NumWindowsPolicyIsOff(Identity))
                    throw new IOException("Настройка Windows NumPad изменилась до передачи RGB.");
                Started=true;
            }
        }

        private bool NumWindowsPolicyIsOff(NumLightingState identity)
        {
            if(windowsLightingSettings==null)return false;
            windowsLightingSettings.Refresh();
            var policy=NumWindowsPolicy(identity);
            if(policy!=null&&policy.known)return !policy.enabled;
            if(windowsLightingSettings.GlobalEnabled==false)return true;
            if(!windowsLightingSettings.Unconfigured)return false;
            foreach(var row in windowsLightingSettings.States)if(row.known)return false;
            return true; // No Windows lighting policy exists; no key is created.
        }

        private static bool SameNumWindowsIdentity(NumLightingState before,NumLightingState after,uint epoch)
        {
            return before!=null&&after!=null&&before.Container!=Guid.Empty&&before.Container==after.Container&&
                String.Equals(before.ControlPath,after.ControlPath,StringComparison.OrdinalIgnoreCase)&&
                before.Supported==after.Supported&&(!after.Supported||before.Epoch==epoch&&after.Epoch==epoch);
        }

        private static bool SameNumRgbSnapshot(NumRgbState before,NumRgbState after)
        {
            if(before==null||after==null||!before.Supported||!after.Supported||before.Epoch!=after.Epoch||
                before.Selected!=after.Selected||before.ValidMask!=after.ValidMask||before.Busy!=after.Busy||
                before.Error!=after.Error||before.WindowsSupported!=after.WindowsSupported||
                before.WindowsPreferred!=after.WindowsPreferred||before.WindowsAllowed!=after.WindowsAllowed)return false;
            for(int i=0;i<3;i++)if(before.Revisions[i]!=after.Revisions[i]||before.Crcs[i]!=after.Crcs[i]||
                before.Brightness[i]!=after.Brightness[i]||before.Speed[i]!=after.Speed[i]||before.Enabled[i]!=after.Enabled[i])return false;
            return true;
        }

        private async Task<NumRgbWindowsPolicyScope> PrepareNumRgbWindowsPolicy(NumRomWorker worker,
            uint connection,CancellationToken token,bool allowPolicyChange=true)
        {
            CheckNumWindowsConnection(connection);
            if(worker==null||firmwareNumWorker!=worker||windowsLightingSettings==null||lightingOperation!=null)
                throw new InvalidOperationException("Подготовка управления RGB NumPad недоступна.");
            NumLightingState before=await worker.ReadNumLighting(token);CheckNumWindowsConnection(connection);
            NumRgbState rgb=await worker.ReadRgbMetadata(token);CheckNumWindowsConnection(connection);
            if(!rgb.Supported||rgb.Epoch==0||rgb.ObjectJob||rgb.Error!=0)
                throw new IOException("RGB NumPad занят или его состояние не подтверждено.");
            NumLightingState identity=await worker.ReadNumLighting(token);CheckNumWindowsConnection(connection);
            if(!SameNumWindowsIdentity(before,identity,rgb.Epoch))
                throw new IOException("Подключение NumPad изменилось при подготовке RGB.");
            if(!allowPolicyChange&&(rgb.WindowsPreferred||rgb.WindowsAllowed||identity.Supported&&(identity.Preferred||identity.Allowed)))
                throw new IOException("Подсветкой NumPad управляет Windows.");
            token.ThrowIfCancellationRequested();
            windowsLightingSettings.Refresh();
            var policy=NumWindowsPolicy(identity);
            WindowsLightingSettings.WindowsLightingTransaction transaction=null;
            if(policy!=null&&policy.known&&policy.enabled){
                if(!allowPolicyChange)throw new IOException("Подсветкой NumPad управляет Windows.");
                transaction=windowsLightingSettings.Prepare(new byte[]{2},false,windowsLightingSettings.Revision);
                // Apply failure may have written the one exact device key. No
                // firmware command has started, so the existing CAS may undo it.
                try{transaction.Apply();}
                catch{
                    transaction.Complete(false);throw;
                }
            }else if(!NumWindowsPolicyIsOff(identity))
                throw new IOException("Настройка Windows NumPad не подтверждена; передача RGB не начата.");
            return new NumRgbWindowsPolicyScope(this,worker,connection,identity,rgb,transaction);
        }

        private async Task<string> CompleteNumRgbWindowsPolicy(NumRgbWindowsPolicyScope scope,bool success,
            bool knownNoFirmwareCommit,NumRgbState result,CancellationToken token)
        {
            if(scope==null||scope.Finished)return null;
            string error=null;bool rollback=false;
            try{
                CheckNumWindowsConnection(scope.Connection);
                if(firmwareNumWorker!=scope.Worker)throw new IOException("Владелец операции RGB NumPad изменился.");
                if(success){
                    if(!scope.Started||result==null||!result.Supported||result.Epoch!=scope.Epoch)
                        throw new IOException("Сеанс подтверждения RGB NumPad изменился.");
                    NumLightingState current=await scope.Worker.ReadNumLighting(token);
                    CheckNumWindowsConnection(scope.Connection);
                    if(!SameNumWindowsIdentity(scope.Identity,current,scope.Epoch)||
                        current.Supported&&(current.Preferred||current.Allowed))
                        throw new IOException("NumPad не подтвердил передачу управления MEDVED.");
                    if(!NumWindowsPolicyIsOff(current))
                        throw new IOException("RGB записан, но настройка Windows NumPad изменилась во время операции.");
                    numWindowsActual=current;numWindowsConnection=scope.Connection;
                }else if(knownNoFirmwareCommit&&!token.IsCancellationRequested){
                    // Even a caller-known precommit failure must retain the
                    // same device and unchanged RGB before restoring Windows.
                    NumRgbState currentRgb=await scope.Worker.ReadRgbMetadata(token);
                    CheckNumWindowsConnection(scope.Connection);
                    NumLightingState current=await scope.Worker.ReadNumLighting(token);
                    CheckNumWindowsConnection(scope.Connection);
                    rollback=SameNumRgbSnapshot(scope.BeforeRgb,currentRgb)&&
                        SameNumWindowsIdentity(scope.Identity,current,scope.Epoch)&&
                        (!current.Supported||current.Preferred==scope.Identity.Preferred&&current.Allowed==scope.Identity.Allowed);
                    if(!rollback)throw new IOException("Состояние NumPad изменилось; настройка Windows не восстановлена.");
                    numWindowsActual=current;numWindowsConnection=scope.Connection;
                }
            }catch(Exception ex){error=ex.Message;}
            // This transaction object owns metadata only, with no handles or
            // finalizer. Do not call its auto-rollback completion after any
            // committed/unknown firmware outcome. Windows-OFF is already read
            // back above; restore only the proven unchanged precommit case.
            if(scope.Policy!=null&&rollback){
                try{
                    string completion=scope.Policy.Complete(false);
                    if(completion!=null)error=error==null?completion:error+" "+completion;
                }catch(Exception ex){error=error==null?ex.Message:error+" "+ex.Message;}
            }
            scope.Finished=true;
            if(scope.Started&&(error!=null||!success&&!rollback)){
                numWindowsActual=null;numWindowsConnection=0;numWindowsReadPending=true;
            }
            if(!closing)await PublishNumWindows(0,"medved",success&&error==null,error,scope.Connection);
            return error;
        }

        private async Task<bool> RunNumWindows(string operation,NumWindowsRequest request)
        {
            uint connection=numRgbConnection;string error=null;int? value=null;
            if(NumBackgroundBlocked||lightingOperation!=null||windowsLightingSettings==null){
                if(request.Id==0&&operation=="read"){numWindowsReadPending=true;return false;}
                error="Дождитесь завершения операции с устройством.";
            }else if(request.Connection!=connection)error="Подключение NumPad изменилось.";
            if(error!=null){
                if(operation=="brightness")await PublishNumWindowsBrightness(request.Id,connection,null,error);
                await PublishNumWindows(request.Id,operation,false,error,connection);return false;
            }
            var worker=new NumRomWorker();var cancellation=new CancellationTokenSource();
            firmwareNumWorker=worker;firmwareNumCancellation=cancellation;numRgbOperation=true;numWindowsOperation=true;
            if(request.Id==0)numBackgroundOperation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            NumLightingState before=null,result=null;bool modeAttempted=false;
            WindowsLightingSettings.WindowsLightingTransaction policyTransaction=null;
            try{
                try{
                    if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();
                    await firmwareNumCaptureTask;
                    await PublishNumWindows(request.Id,operation,true,null,connection);
                    await PublishFirmware();
                    cancellation.Token.ThrowIfCancellationRequested();CheckNumWindowsConnection(connection);
                    before=await worker.ReadNumLighting(cancellation.Token);CheckNumWindowsConnection(connection);
                    result=before;numWindowsActual=before;numWindowsConnection=connection;
                    windowsLightingSettings.Refresh();
                    if(operation!="read"){
                        if(!before.Supported)throw new InvalidOperationException(before.Message);
                        if(before.Epoch!=request.Epoch)throw new IOException("Сеанс Windows NumPad изменился.");
                        if(windowsLightingSettings.Revision!=request.RegistryRevision)
                            throw new InvalidOperationException("Настройки Windows изменились. Обновите состояние NumPad.");
                        var policy=NumWindowsPolicy(before);
                        if(policy==null||!policy.known)throw new InvalidOperationException("LampArray NumPad для настройки Windows не подтверждён.");
                        if(operation=="mode"){
                            policyTransaction=windowsLightingSettings.Prepare(new byte[]{2},request.Enabled,request.RegistryRevision);
                            if(!request.Enabled)policyTransaction.Apply();
                            CheckNumWindowsConnection(connection);modeAttempted=true;
                            result=await worker.SetNumLighting(request.Enabled,before,cancellation.Token);
                            CheckNumWindowsConnection(connection);
                            if(request.Enabled)policyTransaction.Apply();
                            string completion=policyTransaction.Complete(true);
                            if(completion!=null)throw new IOException(completion);
                        }else{
                            if(!before.Preferred||!before.Allowed)
                                throw new InvalidOperationException("Режим Windows NumPad не подтверждён.");
                            CheckNumWindowsConnection(connection);
                            value=windowsLightingSettings.SetDeviceBrightness(new HidPresenceEntry(before.ControlPath,2,before.Container),
                                request.Value,request.RegistryRevision);
                        }
                    }
                    numWindowsActual=result;numWindowsConnection=connection;
                }catch(OperationCanceledException){error="Операция Windows NumPad остановлена.";}
                catch(Exception ex){error=ex.Message;}
                if(error!=null){
                    if(modeAttempted){numWindowsActual=null;numWindowsConnection=0;}
                    if(policyTransaction!=null){
                        try{
                            string rollback=policyTransaction.Complete(false);
                            if(rollback!=null)error+=" "+rollback;
                        }catch(Exception ex){error+=" Возврат настройки Windows: "+ex.Message;}
                    }
                    // A cancellation or a changed connection never starts another
                    // firmware write. Otherwise undo only our confirmed desired mode.
                    if(modeAttempted&&!cancellation.IsCancellationRequested&&!closing&&!serviceSuspended&&connection==numRgbConnection){
                        try{
                            NumLightingState current=await worker.ReadNumLighting(cancellation.Token);
                            CheckNumWindowsConnection(connection);
                            if(current.Supported&&current.Epoch==before.Epoch&&current.Container==before.Container&&
                                String.Equals(current.ControlPath,before.ControlPath,StringComparison.OrdinalIgnoreCase)){
                                if(current.Preferred==request.Enabled&&current.Allowed==request.Enabled)
                                    current=await worker.SetNumLighting(before.Preferred,current,cancellation.Token);
                                CheckNumWindowsConnection(connection);numWindowsActual=current;numWindowsConnection=connection;
                            }
                        }catch(Exception ex){error+=" Проверка возврата режима NUM: "+ex.Message;}
                    }
                }
            }finally{
                worker.Dispose();cancellation.Dispose();
                if(firmwareNumWorker==worker){firmwareNumWorker=null;firmwareNumCancellation=null;}
                numRgbOperation=false;numWindowsOperation=false;
                if(request.Id==0)CompleteNumBackgroundOperation();
            }
            if(!closing){
                if(error==null)RetryNumInputAfterExternalCompletion();
                if(firmwareNumCaptureDirty)StartNumFirmwareCapture();
                if(operation=="brightness")await PublishNumWindowsBrightness(request.Id,connection,value,error);
                await PublishNumWindows(request.Id,operation,error==null,error,connection);
                await PublishFirmware();PublishService();
                ResumeNumBrightnessSync();
            }
            return error==null;
        }

        private async void PublishNumWindowsBackground(int id,string operation,bool ok,string error,uint connection)
        {await PublishNumWindows(id,operation,ok,error,connection);}

        private async Task PublishNumWindows(int id,string operation,bool ok,string error,uint connection)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            NumLightingState state=connection==numRgbConnection&&numWindowsConnection==connection?numWindowsActual:null;
            var current=NumWindowsPolicy(state);
            object policy=current==null?null:new{known=current.known,enabled=current.enabled,
                brightnessKnown=current.brightnessKnown,brightness=current.brightness,globalEnabled=windowsLightingSettings.GlobalEnabled};
            var envelope=new{requestId=id,operation,ok,pending=numWindowsOperation,error,connection,
                epoch=state==null?0:state.Epoch,registryRevision=windowsLightingSettings==null?0:windowsLightingSettings.Revision,state,policy};
            try{await web.ExecuteScriptAsync("window.__nativeNumWindowsState&&window.__nativeNumWindowsState("+Program.Json.Serialize(envelope)+")");}
            catch(Exception){}
        }

        private async Task PublishNumWindowsBrightness(int id,uint connection,int? value,string error)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            var state=connection==numRgbConnection&&numWindowsConnection==connection?numWindowsActual:null;
            uint revision=windowsLightingSettings==null?0:windowsLightingSettings.Revision;
            var result=new{requestId=id,connection,epoch=state==null?0:state.Epoch,registryRevision=revision,revision,
                value,status=error==null?"applied":"error",error};
            try{await web.ExecuteScriptAsync("window.__nativeNumWindowsBrightnessResult&&window.__nativeNumWindowsBrightnessResult("+Program.Json.Serialize(result)+")");}
            catch(Exception){}
        }
    }
}
