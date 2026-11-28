using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private RgbUiBridge serviceRgb;
        private async void SaveRgbFromUi(Dictionary<string,object> message)
        {
            if(Program.TestMode||closing||serviceRgb==null||serviceDiscovery==null||serviceTransport==null){PublishRgbResult(RgbUiBridge.Rejected(message,"unavailable"));return;}
            Task background=PendingNumBackgroundOperation();
            if(background!=null){
                try{await background;}
                finally{rgbSaveWaitingForNum=false;}
                if(closing)return;
            }
            string blocked=RgbSaveBlocked();
            if(blocked!=null){PublishRgbResult(RgbUiBridge.Rejected(message,blocked));return;}
            var bridge=serviceRgb;
            Task operation=bridge.Submit(message,serviceDiscovery.Entries);
            PublishService();
            if(operation==null||operation.IsCompleted)return;
            using(var deadline=new CancellationTokenSource()){
                try{
                    Task first=await Task.WhenAny(operation,Task.Delay(30000,deadline.Token));
                    if(first!=operation&&!closing&&bridge==serviceRgb&&bridge.Expire(operation))PublishService();
                }finally{deadline.Cancel();}
            }
        }
        private string RgbSaveBlocked()
        {
            if(FirmwareBusy||driverBusy||serviceSuspended||rgbSaveWaitingForNum||lightingOperation!=null)return "busy";
            HidPresenceEntry kd=null;int count=0;
            foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){kd=entry;count++;}
            if(count!=1)return null; // The bridge validates the unique target and connection.
            EventController controller=serviceTransport.Controller;
            if(controller.LightingPending(kd.Path))return "busy";
            bool? global=windowsLightingSettings==null?null:windowsLightingSettings.GlobalEnabled;
            WindowsLightingDeviceState policy=null;int policies=0;
            if(windowsLightingSettings!=null)foreach(var state in windowsLightingSettings.States)
                if(state.target=="KD"){policy=state;policies++;}
            if(policies!=1)policy=null;
            if(global==false||policy!=null&&policy.known&&!policy.enabled)return null;
            LightingStatus actual=controller.LightingActual(kd.Path);
            return actual!=null&&actual.WindowsEnabled||global==true&&policy!=null&&policy.known&&policy.enabled?"windows_mode":null;
        }
        private object RgbRow(string path)
                {
            EventController c=serviceTransport.Controller;RgbProfileState state=c.RgbProfiles(path);
            return new{supported=c.RgbSupported(path),effects=c.RgbEffects(path),reactivePatterns=c.RgbReactivePatternsSupported(path),mapId=KdRgbLayout.Id,selectable=c.RgbSelectable(path),directLevels=c.RgbLevelsSupported(path),masterBrightness=c.RgbMasterBrightness(path),masterSpeed=c.RgbMasterSpeed(path),masterRevision=c.RgbMasterRevision(path),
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
            var finished=new TaskCompletionSource<bool>();
            Action<bool> completion=ok=>{
                finished.TrySetResult(ok);
                PublishRgbSelection(requestId,connection,profile,ok,epoch);
            };
            if(count!=1||transport==null||transport.Controller.Connection(path)!=connection||
                transport.Controller.RgbProfilesSupported(path)&&epoch!=transport.Controller.RgbProfileEpoch(path)||
                !transport.Controller.SelectSavedRgb(path,profile,completion)){
                PublishRgbSelection(requestId,connection,profile,false,epoch);
                return;
            }
            // A missing EP6 receipt must not keep both selection and Apply disabled.
            if(await Task.WhenAny(finished.Task,Task.Delay(10000))==finished.Task||
                closing||serviceTransport!=transport)return;
            if(transport.Controller.ExpireRgbSelection(path,connection,completion)){
                if(transport.Controller.Error(path)!=null)RecoverKdConnection(path,connection);
                PublishService();
            }
        }
        private async void PublishRgbSelection(int requestId,uint connection,byte profile,bool confirmed,string profileEpoch=null)
        {
            if(closing||IsDisposed||web.CoreWebView2==null)return;
                        RgbProfileState state=null;
            if(serviceDiscovery!=null&&serviceTransport!=null)foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1&&serviceTransport.Controller.Connection(entry.Path)==connection){state=serviceTransport.Controller.RgbProfiles(entry.Path);break;}
            try{await web.ExecuteScriptAsync("window.__nativeRgbSelection&&window.__nativeRgbSelection("+Program.Json.Serialize(new{requestId,connection,profile,profileEpoch,confirmed,selected=state==null?(int?)null:state.Selected,profileRevision=state==null?0:state.Revision})+")");}
            catch(Exception){ /* UI completion is not proof of a device operation. */ }
        }
        private async void PublishRgbResult(RgbUiResult result)
        {
            if(result.status=="error"&&result.error!="windows_mode"&&result.error!="busy"&&serviceDiscovery!=null&&serviceTransport!=null)
                foreach(var entry in serviceDiscovery.Entries)
                    if(entry.Target==1&&serviceTransport.Controller.Connection(entry.Path)==result.connection&&serviceTransport.Controller.Error(entry.Path)!=null)
                        RecoverKdConnection(entry.Path,result.connection);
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
