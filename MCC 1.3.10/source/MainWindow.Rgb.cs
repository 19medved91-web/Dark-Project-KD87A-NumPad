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
        private RgbUiBridge serviceRgb;
        private sealed class PairRgbApply
        {
            internal uint NumConnection,Epoch,KdConnection;
            internal int RequestId,Mask,Selected;
            internal byte Side;
            internal NumLightingState Identity;
            internal NumPadModel Model;
            internal string DeviceKey;
            internal uint[] Revisions;
            internal byte[][] Scenes;
            internal RgbUiResult Receipt;
        }
        private PairRgbApply pendingPairApply,savingPairRgb;
        private bool selectingPairRgb;
        private PairRgbApply CapturePairRgb(Dictionary<string,object> message)
        {
            object value;
            if(!message.TryGetValue("pairSave",out value))return null;
            message.Remove("pairSave");
            var data=value as Dictionary<string,object>;
            if(data==null)throw new IOException("Некорректный запрос сохранения профиля пары.");
            var apply=new PairRgbApply{NumConnection=NumRgbUint(data,"connection",false),Epoch=NumRgbUint(data,"epoch",false),
                RequestId=NumRgbInt(message,"requestId",1,int.MaxValue),KdConnection=NumRgbUint(message,"connection",false),
                Selected=NumRgbInt(message,"selected",0,2),
                Mask=NumRgbInt(data,"writeMask",1,7),
                Identity=numWindowsActual,Model=NumRomWorker.SelectedModel,Revisions=new uint[3],Scenes=new byte[3][]};
            object side;
            if(data.TryGetValue("side",out side))apply.Side=(byte)(Equals(side,"left")?1:Equals(side,"right")?2:0);
            object deviceKey;
            if(data.TryGetValue("deviceKey",out deviceKey))apply.DeviceKey=deviceKey as string;
            var scenes=NumRgbList(data,"profiles",3);
            var masks=NumRgbList(data,"keyMasks",3);
            var revisions=NumRgbList(data,"expectedRevisions",3);
            if((apply.Mask&(1<<apply.Selected))==0)throw new IOException("В запросе отсутствует активный профиль.");
            for(int i=0;i<3;i++){
                apply.Revisions[i]=NumRgbUintValue(revisions[i],"expectedRevisions",true);
                if((apply.Mask&(1<<i))==0)continue;
                uint keys=NumRgbUintValue(masks[i],"keyMasks",true);
                if(keys!=0)throw new IOException("Назначения отдельных клавиш NumPad применяются отдельно.");
                apply.Scenes[i]=NumRgbByteList(new Dictionary<string,object>{{"scene",scenes[i]}},"scene",512,0,255);
                if(!NumRomWorker.ValidNumRgbProfile(apply.Scenes[i]))throw new IOException("Недопустимая сцена NumPad в профиле "+(i+1)+".");
                if(!KdRgbLayout.WholeEffect(apply.Scenes[i],21))
                    throw new IOException("Поклавишную подсветку NumPad нужно применять отдельно.");
            }
            CheckPairRgbTarget(apply);
            return apply;
        }
        private void CheckPairRgbTarget(PairRgbApply a)
        {
            if(!gmsPairEnabled || (gmsCustomProfiles&(a.Mask|1<<a.Selected))!=0 || gmsPairSide!=a.Side || closing || serviceSuspended ||
                a.Model!=NumRomWorker.SelectedModel || a.NumConnection!=numRgbConnection || numRgbActual==null ||
                a.DeviceKey!=null && a.DeviceKey!=PairRgbDeviceKey() ||
                numRgbActual.Epoch!=a.Epoch || !numRgbActual.HasRevisions(a.Revisions) ||
                numRgbActual.ObjectJob || numRgbActual.Error!=0 && !numRgbActual.CanRetryWrite ||
                numWindowsConnection!=a.NumConnection || a.Identity==null || a.Identity.ControlEndpoint==null ||
                a.Identity.ControlEndpoint.Model!=a.Model || !SameNumWindowsIdentity(a.Identity,numWindowsActual,a.Epoch))
                throw new IOException("Подключение или постоянные профили NumPad изменились. Повторите применение.");
            var policy=NumWindowsPolicy(numWindowsActual);
            bool? global=windowsLightingSettings==null?null:windowsLightingSettings.GlobalEnabled;
            if(!global.HasValue || !numWindowsActual.Supported || !numRgbActual.WindowsSupported ||
                numWindowsOperation || lightingOperation!=null || numWindowsActual.Active || numWindowsActual.Pending ||
                numRgbActual.WindowsActive || global.Value&&(numWindowsActual.Allowed || numWindowsActual.Preferred ||
                    numRgbActual.WindowsAllowed || numRgbActual.WindowsPreferred || policy!=null&&policy.known&&policy.enabled))
                throw new IOException("Управление подсветкой NumPad со стороны МЕДВЕДЬ не подтверждено.");
        }
        private string PairRgbDeviceKey()
        {
            var kd=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
            var num=numWindowsActual;
            if(kd==null || kd.ContainerId==Guid.Empty || num==null || num.Container==Guid.Empty ||
                numWindowsConnection!=numRgbConnection || numRgbActual==null || num.Epoch!=numRgbActual.Epoch)return null;
            return kd.ContainerId.ToString("N")+"."+num.Container.ToString("N");
        }
        private void CheckPairBeforeKd(PairRgbApply a)
        {
            var kd=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
            if(kd==null || serviceTransport==null || serviceTransport.Controller.Connection(kd.Path)!=a.KdConnection)
                throw new IOException("Подключение KD87A изменилось.");
            if(FirmwareBusy || driverBusy)throw new IOException("Дождитесь завершения операции с устройством.");
            if(windowsLightingSettings!=null)windowsLightingSettings.Refresh();
            CheckPairRgbTarget(a);
            var c=serviceTransport.Controller;
            var actual=c.LightingActual(kd.Path);
            var policy=KdLampPolicy(kd.Path);
            if(c.LightingPending(kd.Path) || policy!=null && policy.known && policy.enabled ||
                c.LightingSupported(kd.Path) && (actual==null || actual.Owner!=1 ||
                    windowsLightingSettings.SupportsSystemLighting && actual.WindowsEnabled && (policy==null || !policy.known)))
                throw new IOException("Для выбора профиля пары переключите управление подсветкой KD87A на МЕДВЕДЬ.");
        }
        private async Task SavePairRgb(PairRgbApply a)
        {
            CheckPairRgbTarget(a);
            if(FirmwareBusy || driverBusy || serviceTransport==null || serviceDiscovery==null)
                throw new IOException("Канал NumPad занят.");
            string path=null;
            foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){
                if(path!=null || serviceTransport.Controller.Connection(entry.Path)!=a.KdConnection)
                    throw new IOException("Подключение KD87A изменилось.");
                path=entry.Path;
            }
            var controller=serviceTransport.Controller;
            var state=path==null?null:controller.RgbProfiles(path);
            if(state==null || controller.RgbProfileEpoch(path)!=a.Receipt.profileEpoch ||
                state.Revision!=a.Receipt.profileRevision || state.Selected!=a.Selected)
                throw new IOException("KD87A не подтвердила параметры выбранного профиля.");
            var previous=gmsPair;
            uint previousEpoch=previous!=null && previous.NumJoined && !previous.NumGone && previous.NumEpoch==a.Epoch ?
                previous.Epoch:0;
            for(int i=0;i<3;i++)if((a.Mask&(1<<i))!=0){
                if(state.ObjectRevisions[i]!=a.Receipt.revisions[i])throw new IOException("Сцена KD87A изменилась во время применения.");
                if(!controller.ConfirmedWholeKdEffect(path,(byte)i))
                    throw new IOException("Для отдельных клавиш профиль KD87A применяется отдельно от NumPad.");
            }
            using(var cancel=new CancellationTokenSource(135000))
            using(var worker=new NumRomWorker()){
                firmwareNumCancellation=cancel;firmwareNumWorker=worker;numRgbOperation=true;
                try{
                    if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();
                    await firmwareNumCaptureTask;
                    CheckPairRgbTarget(a);
                    var result=await worker.PreparePairRgbProfiles(a.Scenes,state.Selected,
                        Array.ConvertAll(state.Brightness,Convert.ToByte),Array.ConvertAll(state.Speed,Convert.ToByte),state.Power,
                        cancel.Token,a.Epoch,a.Identity,windowsLightingSettings.GlobalEnabled==false,a.Mask,previousEpoch,
                        numRgbActual.LayersV3,a.Revisions,allowMedvedClaim:!windowsLightingSettings.SupportsSystemLighting);
                    if(a.NumConnection!=numRgbConnection || a.Model!=NumRomWorker.SelectedModel || serviceTransport==null ||
                        controller!=serviceTransport.Controller || controller.Connection(path)!=a.KdConnection ||
                        controller.RgbProfileEpoch(path)!=a.Receipt.profileEpoch)
                        throw new IOException("Подключение пары изменилось во время записи.");
                    var after=controller.RgbProfiles(path);
                    if(after==null || after.Revision!=state.Revision || after.Selected!=state.Selected)
                        throw new IOException("Параметры KD87A изменились во время записи NumPad.");
                    numRgbActual=result;
                    ClearLegacyPairKeys(a.Identity,a.Mask,result);
                    await PublishNumRgb(0,"pairedSave",true,null,a.NumConnection,result);
                }finally{
                    if(firmwareNumWorker==worker){firmwareNumWorker=null;firmwareNumCancellation=null;}
                    numRgbOperation=false;
                }
            }
        }
        private async Task<byte[]> KdLayerLink(string path,uint connection,byte[] body,PairPhaseSample phase=null)
        {
            var transport=serviceTransport;
            bool delivery=body!=null&&body.Length==20&&body[0]==4;
            var elapsed=delivery?System.Diagnostics.Stopwatch.StartNew():null;
            uint age=delivery?Wire.U32(body,16):0;
            if(delivery)body=(byte[])body.Clone();
            for(int attempt=0;attempt<50;attempt++){
                if(closing||serviceSuspended||FirmwareBusy||transport==null||serviceTransport!=transport||
                    transport.Controller.Connection(path)!=connection)throw new System.IO.IOException("Подключение KD изменилось.");
                if(delivery){
                    long current=age+elapsed.ElapsedMilliseconds;
                    if(current>=48000)throw new KdLayerException(2);
                    Wire.Put(body,16,(uint)current);
                }
                Task<byte[]> response=transport.Controller.TryKdLayerLink(path,connection,body,phase);
                if(response!=null)return await response;
                await Task.Delay(20);
            }
            throw new KdLayerException(4);
        }
        private async Task<bool> ReleasePairForKdRgb()
        {
            var previous=gmsPair;
            if(previous==null)return true;
            if(rgbSaveWaitingForNum || previous.KdReadyForApply!=null)return false;
            rgbSaveWaitingForNum=true;
            try{await RetireGmsPair();return !closing && previous.ReleaseConfirmed;}
            finally{rgbSaveWaitingForNum=false;}
        }
        private void ResumeReleasedRgbPair(GmsPairSession previous)
        {
            if(previous==null || !previous.ReleaseConfirmed || gmsPair!=null || closing || !gmsPairEnabled || serviceSuspended ||
                previous.KdConnection!=gmsLastKdConnection || previous.NumEpoch!=gmsLastNumEpoch ||
                !String.Equals(previous.Path,gmsLastKdPath,StringComparison.OrdinalIgnoreCase))return;
            ForgetGmsPair();
            ObserveGmsPair();
        }
        private async void SaveRgbFromUi(Dictionary<string,object> message)
        {
            if(Program.TestMode||closing||serviceRgb==null||serviceDiscovery==null||serviceTransport==null){PublishRgbResult(RgbUiBridge.Rejected(message,"unavailable"));return;}
            if(pendingPairApply!=null){
                var rejected=RgbUiBridge.Rejected(message,"busy");
                if(rejected.requestId!=pendingPairApply.RequestId || rejected.connection!=pendingPairApply.KdConnection)
                    PublishRgbResult(rejected);
                return;
            }
            PairRgbApply apply;
            try{apply=CapturePairRgb(message);}
            catch(Exception error){PublishRgbResult(RgbUiBridge.Rejected(message,error.Message));return;}
            pendingPairApply=apply;
            var previous=gmsPair;
            try{
                Task background=PendingNumBackgroundOperation();
                if(background!=null){
                    try{await background;}
                    finally{rgbSaveWaitingForNum=false;}
                    if(closing)return;
                }
                previous=gmsPair;
                await SaveKdRgb(message,apply);
            }finally{
                if(apply!=null && pendingPairApply==apply)pendingPairApply=null;
                ResumeReleasedRgbPair(previous);
                if(apply!=null){
                    // A snapshot sent while NumPad held the worker marked the UI busy.
                    // Publish the released state even if the devices send no more events.
                    PublishService();
                    if(apply.Receipt!=null)DeliverRgbResult(apply.Receipt);
                }
            }
        }
        private async Task SaveKdRgb(Dictionary<string,object> message,PairRgbApply apply)
        {
            string blocked=RgbSaveBlocked();
            var pair=gmsPair;
            if(blocked==null && pair!=null && pair.Active && !pair.Retiring && pair.KdJoined && pair.NumJoined &&
                pair.KdReadyForApply==null && !pair.Cancel.IsCancellationRequested && GmsPairMatches(pair)){
                rgbSaveWaitingForNum=true;
                pair.BeginKdApply();
                try{
                    bool ready;
                    try{ready=await pair.KdReadyForApply.Task;}
                    finally{rgbSaveWaitingForNum=false;}
                    if(!ready || closing || pair.KdApplyFinished.Task.IsCompleted)blocked="busy";
                    else blocked=RgbSaveBlocked();
                    await SubmitKdRgb(message,blocked,apply);
                }catch(Exception error){
                    LogWindowError("Применение подсветки KD87A",error);
                    PublishRgbResult(RgbUiBridge.Rejected(message,"unconfirmed"));
                }finally{
                    object id;
                    bool saved=message.TryGetValue("requestId",out id) && id is int &&
                        gmsAppliedConnection==pair.KdConnection && gmsAppliedRequest==(int)id;
                    pair.KdApplyFinished.TrySetResult(saved);
                }
                await pair.Work;
                return;
            }
            if(blocked==null&&gmsPair!=null){
                if(!await ReleasePairForKdRgb())blocked="busy";
                else blocked=RgbSaveBlocked();
            }
            await SubmitKdRgb(message,blocked,apply);
        }
        private async Task SubmitKdRgb(Dictionary<string,object> message,string blocked,PairRgbApply apply)
        {
            if(savingPairRgb!=null)blocked="busy";
            if(blocked==null && apply!=null){
                try{CheckPairBeforeKd(apply);}
                catch(Exception error){blocked=error.Message;}
            }
            if(blocked!=null){PublishRgbResult(RgbUiBridge.Rejected(message,blocked));return;}
            var bridge=serviceRgb;
            savingPairRgb=apply;
            try{
                Task operation=bridge.Submit(message,serviceDiscovery.Entries);
                PublishService();
                if(operation!=null && !operation.IsCompleted){
                    using(var deadline=new CancellationTokenSource()){
                        try{
                            Task first=await Task.WhenAny(operation,Task.Delay(30000,deadline.Token));
                            if(first!=operation&&!closing&&bridge==serviceRgb&&bridge.Expire(operation))PublishService();
                        }finally{deadline.Cancel();}
                    }
                }
                if(apply!=null && apply.Receipt!=null){
                    try{await SavePairRgb(apply);}
                    catch(Exception error){
                        apply.Receipt.numError=error.Message;
                        if(apply.NumConnection==numRgbConnection)numRgbReadPending=true;
                        LogWindowError("Сохранение постоянной подсветки NumPad",error);
                    }
                    savingPairRgb=null;
                    if(apply.Receipt.numError==null)ObserveGmsApply(apply.Receipt);
                }
            }finally{if(savingPairRgb==apply)savingPairRgb=null;}
        }
        private string RgbSaveBlocked()
        {
            if(FirmwareBusy||driverBusy||serviceSuspended||rgbSaveWaitingForNum||savingPairRgb!=null||selectingPairRgb||lightingOperation!=null)return "busy";
            HidPresenceEntry kd=null;int count=0;
            foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){kd=entry;count++;}
            if(count!=1)return null; // The bridge validates the unique target and connection.
            EventController controller=serviceTransport.Controller;
            if(controller.LightingPending(kd.Path))return "busy";
            LightingStatus actual=controller.LightingActual(kd.Path);
            if(controller.LightingSupported(kd.Path)&&actual==null)return "owner_unconfirmed";
            if(windowsLightingSettings!=null && !windowsLightingSettings.SupportsSystemLighting && actual!=null && actual.Owner!=1)
                return "windows_mode";
            bool? global=windowsLightingSettings==null?null:windowsLightingSettings.GlobalEnabled;
            WindowsLightingDeviceState policy=null;int policies=0;
            if(windowsLightingSettings!=null)foreach(var state in windowsLightingSettings.States)
                if(state.target=="KD"){policy=state;policies++;}
            if(policies!=1)policy=null;
            if(global==false||policy!=null&&policy.known&&!policy.enabled)return null;
            return actual!=null&&actual.WindowsEnabled||global==true&&policy!=null&&policy.known&&policy.enabled?"windows_mode":null;
        }
        private object RgbRow(string path)
                {
            EventController c=serviceTransport.Controller;RgbProfileState state=c.RgbProfiles(path);
            return new{supported=c.RgbSupported(path),effects=c.RgbEffects(path),reactivePatterns=c.RgbReactivePatternsSupported(path),gms=c.RgbKdGms(path),layersPending=c.RgbLayersPending(path),layersV3=c.RgbLayersV3Supported(path),mapId=KdRgbLayout.Id,selectable=c.RgbSelectable(path),directLevels=c.RgbLevelsSupported(path),masterBrightness=c.RgbMasterBrightness(path),masterSpeed=c.RgbMasterSpeed(path),masterRevision=c.RgbMasterRevision(path),
                pairDeviceKey=PairRgbDeviceKey(),pairNumConnection=numRgbConnection,pairNumEpoch=numRgbActual==null?0:numRgbActual.Epoch,
                profilesSupported=c.RgbProfilesSupported(path),profileEpoch=c.RgbProfileEpoch(path),profileStateKnown=state!=null,selected=state==null?(int?)null:state.Selected,
                profileBrightness=state==null?null:state.Brightness,profileSpeed=state==null?null:state.Speed,profilePower=state==null?null:state.Power,
                profileRevision=state==null?0:state.Revision,profileEventRevision=state==null?0:state.EventRevision,profilePersisting=state!=null&&state.Persisting,profileObjectRevisions=state==null?null:state.ObjectRevisions,
                profileReadError=c.RgbProfileReadError(path)};
        }
        private async Task PublishRgbProfileData(string path)
        {
            if(closing||IsDisposed||web.CoreWebView2==null||serviceTransport==null)return;
            foreach(RgbProfileData row in serviceTransport.Controller.PendingProfileData(path)){
                string result=await web.ExecuteScriptAsync("(function(){if(typeof window.__nativeRgbProfileData!=='function')return false;window.__nativeRgbProfileData("+Program.Json.Serialize(row)+");return true;})()");
                if(result=="true")serviceTransport.Controller.ProfileDataDelivered(path,row);
            }
        }
        private async void SelectRgbFromUi(Dictionary<string,object> message)
        {
            object idValue,connectionValue,profileValue;
            if(!message.TryGetValue("requestId",out idValue)||!(idValue is int)||(int)idValue<1||
                !message.TryGetValue("profile",out profileValue)||!(profileValue is int)||(int)profileValue<0||(int)profileValue>=ProfilePolicy.Count||
                !message.TryGetValue("connection",out connectionValue)||!(connectionValue is int||connectionValue is long))return;
            long token=Convert.ToInt64(connectionValue);
            if(token<=0||token>uint.MaxValue)return;
            int requestId=(int)idValue;uint connection=(uint)token;byte profile=(byte)(int)profileValue;object epochValue;string epoch=message.TryGetValue("profileEpoch",out epochValue)?epochValue as string:null;
            string path=null;int count=0;
            if(!Program.TestMode&&!closing&&serviceDiscovery!=null&&serviceTransport!=null)
                foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){path=entry.Path;count++;}
            var transport=serviceTransport;
            var previous=gmsPair;
            bool linked=message.ContainsKey("numConnection"),held=false,selected=false,kdSelected=false,ownsSelection=false;
            string error=null;
            try{
                if(count!=1||transport==null||transport.Controller.Connection(path)!=connection||
                    transport.Controller.RgbProfilesSupported(path)&&epoch!=transport.Controller.RgbProfileEpoch(path)||
                    pendingPairApply!=null||savingPairRgb!=null||selectingPairRgb)return;
                PairRgbApply target=null;
                uint revision=0;
                if(linked){
                    object side;
                    if(!transport.Controller.ConfirmedWholeKdEffect(path,profile))
                        throw new IOException("Для отдельных клавиш профиль KD87A выбирается отдельно от NumPad.");
                    target=new PairRgbApply{Selected=profile,NumConnection=NumRgbUint(message,"numConnection",false),
                        Epoch=NumRgbUint(message,"numEpoch",false),KdConnection=connection,Identity=numWindowsActual,Model=NumRomWorker.SelectedModel,
                        Side=(byte)(message.TryGetValue("side",out side)&&Equals(side,"left")?1:2),
                        Revisions=numRgbActual==null?new uint[3]:(uint[])numRgbActual.Revisions.Clone()};
                    revision=NumRgbUint(message,"numRevision",false);
                    CheckPairBeforeKd(target);
                    if(numRgbActual.Revisions[profile]!=revision || (numRgbActual.ValidMask&(1<<profile))==0 ||
                        numRgbActual.Profiles==null || !KdRgbLayout.WholeEffect(numRgbActual.Profiles[profile],21) ||
                        numRgbActual.Error!=0 || numRgbActual.ObjectJob ||
                        windowsLightingSettings.SupportsSystemLighting && (numRgbActual.WindowsAllowed || numRgbActual.WindowsPreferred) ||
                        FirmwareBusy || driverBusy)
                        throw new IOException("Выбор сохранённого профиля NumPad сейчас недоступен.");
                    if(previous!=null && previous.Active && !previous.Retiring && !previous.Cancel.IsCancellationRequested &&
                        previous.KdReadyForApply==null && GmsPairMatches(previous)){
                        previous.SelectionHandoff=true;previous.BeginKdApply();held=true;
                    }
                    selectingPairRgb=true;ownsSelection=true;
                }
                bool ready=held?await previous.KdReadyForApply.Task:await ReleasePairForKdRgb();
                if(!ready)return;
                if(transport!=serviceTransport||transport.Controller.Connection(path)!=connection)return;
                if(linked)CheckPairBeforeKd(target);
                var finished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Action<bool> completion=ok=>finished.TrySetResult(ok);
                if(!transport.Controller.SelectSavedRgb(path,profile,completion))return;
                if(await Task.WhenAny(finished.Task,Task.Delay(10000))!=finished.Task){
                    if(closing||serviceTransport!=transport)return;
                    transport.Controller.ExpireRgbSelection(path,connection,completion);
                    if(transport.Controller.Error(path)!=null)RecoverKdConnection(path,connection);
                    PublishService();return;
                }
                kdSelected=await finished.Task;
                if(!kdSelected)return;
                if(linked){
                    CheckPairRgbTarget(target);
                    if(FirmwareBusy || driverBusy)throw new IOException("Канал NumPad занят.");
                    using(var worker=new NumRomWorker())
                    using(var cancel=new CancellationTokenSource(35000)){
                        firmwareNumWorker=worker;firmwareNumCancellation=cancel;
                        try{
                            if(firmwareNumCaptureCancellation!=null)firmwareNumCaptureCancellation.Cancel();
                            await firmwareNumCaptureTask;
                            CheckPairRgbTarget(target);
                            var result=await worker.SelectRgb(profile,revision,cancel.Token,target.Epoch,target.Identity,true,
                                allowMedvedClaim:!windowsLightingSettings.SupportsSystemLighting);
                            if(target.NumConnection!=numRgbConnection || target.Model!=NumRomWorker.SelectedModel ||
                                transport!=serviceTransport || transport.Controller.Connection(path)!=connection ||
                                transport.Controller.RgbProfiles(path)==null || transport.Controller.RgbProfiles(path).Selected!=profile)
                                throw new IOException("Подключение или выбранный профиль пары изменились.");
                            RememberNumRgbState(result);
                            await PublishNumRgb(0,"pairedSelect",true,null,target.NumConnection,result);
                        }finally{if(firmwareNumWorker==worker){firmwareNumWorker=null;firmwareNumCancellation=null;}}
                    }
                }
                selected=true;
            }catch(Exception ex){
                error=(kdSelected?"KD выбрала профиль. NumPad: ":"")+ex.Message;
                if(linked)numRgbReadPending=true;
            }finally{
                if(ownsSelection)selectingPairRgb=false;
                if(held)previous.KdApplyFinished.TrySetResult(selected);
                ResumeReleasedRgbPair(previous);
                if(linked){ScheduleNumRgbRead();ObserveGmsPair();}
                PublishRgbSelection(requestId,connection,profile,selected,epoch,error);
            }
        }
        private async void PublishRgbSelection(int requestId,uint connection,byte profile,bool confirmed,string profileEpoch=null,string error=null)
        {
            if(closing||IsDisposed||web.CoreWebView2==null)return;
                        RgbProfileState state=null;
            if(serviceDiscovery!=null&&serviceTransport!=null)foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1&&serviceTransport.Controller.Connection(entry.Path)==connection){state=serviceTransport.Controller.RgbProfiles(entry.Path);break;}
            try{await web.ExecuteScriptAsync("window.__nativeRgbSelection&&window.__nativeRgbSelection("+Program.Json.Serialize(new{requestId,connection,profile,profileEpoch,confirmed,error,selected=state==null?(int?)null:state.Selected,profileRevision=state==null?0:state.Revision})+")");}
            catch(Exception){ /* UI completion is not proof of a device operation. */ }
        }
        private RgbUiResult failedKdRgb;
        private bool kdRgbRecoveryPosted;
        private bool KdRgbRecoveryBusy()
        {
            return FirmwareBusy || driverBusy || lightingOperation!=null || selectingPairRgb || savingPairRgb!=null ||
                pendingPairApply!=null || serviceRgb.Busy;
        }
        private void ResumeKdRgbRecovery()
        {
            var failure=failedKdRgb;
            if(failure==null || kdRgbRecoveryPosted || closing || serviceSuspended || serviceDiscovery==null ||
                serviceTransport==null || KdRgbRecoveryBusy() || !IsHandleCreated || IsDisposed)return;
            var transport=serviceTransport;
            kdRgbRecoveryPosted=true;
            try{
                BeginInvoke(new Action(delegate{
                    kdRgbRecoveryPosted=false;
                    if(failedKdRgb!=failure){ResumeKdRgbRecovery();return;}
                    // A NumPad operation may have started since the receipt. Its completion
                    // publishes service state and resumes this request for the same KD.
                    if(!closing && !serviceSuspended && KdRgbRecoveryBusy())return;
                    failedKdRgb=null;
                    var kd=serviceDiscovery==null?null:serviceDiscovery.SingleTarget(1);
                    if(kd==null || serviceSuspended || transport!=serviceTransport || transport.Controller.FirmwareMaintenance ||
                        transport.Controller.RgbProfileEpoch(kd.Path)!=failure.profileEpoch || transport.Controller.Error(kd.Path)==null ||
                        !CanRecoverKdConnection(kd.Path,failure.connection))return;
                    transport.Reconnect(kd.Path,1);
                }));
            }catch(InvalidOperationException){kdRgbRecoveryPosted=false;failedKdRgb=null;}
        }
        private void PublishRgbResult(RgbUiResult result)
        {
            if(savingPairRgb!=null && result.status=="saved" && result.requestId==savingPairRgb.RequestId &&
                result.connection==savingPairRgb.KdConnection){savingPairRgb.Receipt=result;return;}
            if(result.numError==null)ObserveGmsApply(result);
            if(result.status=="error"&&(result.error=="unconfirmed"||result.error=="timeout"||result.error=="disconnected")){
                failedKdRgb=result;
                ResumeKdRgbRecovery();
            }
            DeliverRgbResult(result);
        }
        private async void DeliverRgbResult(RgbUiResult result)
        {
            if(result.status=="error" && result.requestId>0)
                LogWindowError("Применение подсветки KD87A, запрос "+result.requestId,
                    new IOException(String.IsNullOrEmpty(result.detail)?result.error:result.error+" · "+result.detail));
            if(closing||IsDisposed||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeRgbResult&&window.__nativeRgbResult("+Program.Json.Serialize(result)+")");}
            catch(Exception){
                if(!closing&&!IsDisposed&&web.CoreWebView2!=null)
                    try{web.CoreWebView2.PostWebMessageAsJson(Program.Json.Serialize(new{command="rgbSaveResult",result}));}
                    catch(Exception){ /* The document no longer accepts either delivery path. */ }
            }
            if(result.status!="pending"){
                ScheduleNumRgbRead();
                ScheduleNumInputRead();
            }
        }
    }
}
