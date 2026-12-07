// Explicit three-profile save. No HID calls, timers or automatic replay.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace MedvedControl.EventProtocol
{
    internal static class KdRgbLayout
    {
        internal const uint Id=0x4b520001;
        internal const byte Count=85;
        internal const int Bytes=8+24*Count;

        internal static bool WholeEffect(byte[] scene,int slots)
        {
            if(scene==null || scene.Length!=8+24*slots || scene[1]!=slots || (scene[0]!=2 && scene[0]!=3))return false;
            // Both schemas use the same fixed-size record for every key.
            for(int i=32;i<scene.Length;i++)
                if(scene[i]!=scene[i-24])return false;
            return true;
        }

    }
    internal sealed class RgbUiRequest
    {
        internal readonly int Id;
        internal readonly uint Connection;
        internal readonly SettingsPlan Plan;internal readonly RgbProfileControls Controls;internal readonly string Epoch;internal readonly uint Revision;
        private RgbUiRequest(int id,uint connection,SettingsPlan plan,RgbProfileControls controls,string epoch,uint revision){Id=id;Connection=connection;Plan=plan;Controls=controls;Epoch=epoch;Revision=revision;}
        private static uint Number(object v)
        {if(v is int&&(int)v>=0)return (uint)(int)v;if(v is long&&(long)v>=0&&(long)v<=uint.MaxValue)return (uint)(long)v;throw new ArgumentException("invalid_request");}
        internal static RgbUiRequest Parse(Dictionary<string,object> m)
        {
                        if(m==null||m.Count<8||m.Count>11)throw new ArgumentException("invalid_request");
            foreach(string key in m.Keys)if(key!="command"&&key!="requestId"&&key!="target"&&key!="connection"&&key!="mapId"&&key!="selected"&&key!="enabled"&&key!="profiles"&&key!="profileControls"&&key!="profileEpoch"&&key!="profileRevision")throw new ArgumentException("invalid_request");
            object epochRaw;string epoch=m.TryGetValue("profileEpoch",out epochRaw)?epochRaw as string:null;
            if(epochRaw!=null&&epoch==null)throw new ArgumentException("invalid_request");
            object revisionRaw;uint revision=m.TryGetValue("profileRevision",out revisionRaw)?Number(revisionRaw):0;
            foreach(string key in new[]{"command","requestId","target","connection","mapId","selected","enabled","profiles"})if(!m.ContainsKey(key))throw new ArgumentException("invalid_request");
            if(!(m["command"] is string)||(string)m["command"]!="rgbSave"||!(m["target"] is string)||(string)m["target"]!="KD"||
                !(m["requestId"] is int)||(int)m["requestId"]<1||!(m["selected"] is int)||(int)m["selected"]<0||(int)m["selected"]>=ProfilePolicy.Count||!(m["enabled"] is bool))throw new ArgumentException("invalid_request");
            uint connection=Number(m["connection"]);if(connection==0||Number(m["mapId"])!=KdRgbLayout.Id)throw new ArgumentException("invalid_request");
            IList profiles=m["profiles"] as IList;if(profiles==null||profiles.Count!=ProfilePolicy.Count)throw new ArgumentException("invalid_request");
            var bytes=new byte[ProfilePolicy.Count][];
            for(int p=0;p<ProfilePolicy.Count;p++){
                IList list=profiles[p] as IList;if(list==null||list.Count!=KdRgbLayout.Bytes)throw new ArgumentException("invalid_request");
                bytes[p]=new byte[list.Count];for(int i=0;i<list.Count;i++){
                    if(!(list[i] is int)||(int)list[i]<0||(int)list[i]>255)throw new ArgumentException("invalid_request");bytes[p][i]=(byte)(int)list[i];
                }
            }
                        RgbProfileControls controls=null;object rawControls;
            if(m.TryGetValue("profileControls",out rawControls)){
                var fields=rawControls as Dictionary<string,object>;
                if(fields==null||fields.Count!=3||!fields.ContainsKey("brightness")||!fields.ContainsKey("speed")||!fields.ContainsKey("enabled"))throw new ArgumentException("invalid_request");
                IList brightness=fields["brightness"] as IList,speed=fields["speed"] as IList,enabled=fields["enabled"] as IList;
                if(brightness==null||speed==null||enabled==null||brightness.Count!=3||speed.Count!=3||enabled.Count!=3)throw new ArgumentException("invalid_request");
                byte[] b=new byte[3],v=new byte[3];byte mask=0;
                for(int p=0;p<3;p++){
                    if(!(brightness[p] is int)||!(speed[p] is int)||!(enabled[p] is bool)||(int)brightness[p]<0||(int)brightness[p]>5||(int)speed[p]<1||(int)speed[p]>6)throw new ArgumentException("invalid_request");
                    b[p]=(byte)(int)brightness[p];v[p]=(byte)(int)speed[p];if((bool)enabled[p])mask|=(byte)(1<<p);
                }
                controls=new RgbProfileControls(b,v,mask);
            }
            return new RgbUiRequest((int)m["requestId"],connection,new SettingsPlan(1,KdRgbLayout.Id,bytes,(byte)(int)m["selected"],(bool)m["enabled"]),controls,epoch,revision);
        }
        internal bool Same(RgbUiRequest other)
        {
            if(other==null||Id!=other.Id||Connection!=other.Connection||Epoch!=other.Epoch||Revision!=other.Revision||Plan.Selected!=other.Plan.Selected||Plan.Enabled!=other.Plan.Enabled||(Controls==null)!=(other.Controls==null)||Controls!=null&&!Controls.Same(other.Controls))return false;
            for(int p=0;p<ProfilePolicy.Count;p++)for(int i=0;i<Plan.Profiles[p].Length;i++)if(Plan.Profiles[p][i]!=other.Plan.Profiles[p][i])return false;
            return true;
        }
    }
    internal sealed class RgbUiResult
    {
        public int requestId {get;private set;}
        public uint connection {get;private set;}
        public string target {get{return "KD";}}
        public string status {get;private set;}
        public uint[] revisions {get;private set;}
        public string error {get;private set;}
        public string detail {get;internal set;}
        public string numError {get;internal set;}
        public bool profilePersisting {get;private set;}
        public string profileEpoch {get;private set;}
        public uint profileRevision {get;private set;}
        public uint profileEventRevision {get;private set;}
        internal RgbUiResult(int id,uint token,string state,uint[] saved,string reason,bool persisting=false,string epoch=null,uint controlsRevision=0,uint eventRevision=0)
        {requestId=id;connection=token;status=state;revisions=saved==null?null:(uint[])saved.Clone();error=reason;profilePersisting=persisting;profileEpoch=epoch;profileRevision=controlsRevision;profileEventRevision=eventRevision;}
    }
    internal sealed class RgbUiBridge
    {
        private readonly EventController controller;
        private readonly Action<RgbUiResult> publish;
        private readonly Func<string,Func<bool,string>> prepareWindowsPolicy;
        private Func<bool,string> completeWindowsPolicy;
        private RgbUiRequest active;
        private TaskCompletionSource<bool> activeCompletion;
        internal bool Busy {get{return active!=null;}}
        private string path;
        private int lastId;
        private bool stopped,metadataQueued;private byte capturedSelected;
        internal RgbUiBridge(EventController owner,Action<RgbUiResult> notify,Func<string,Func<bool,string>> preparePolicy=null)
        {if(owner==null||notify==null)throw new ArgumentException();controller=owner;publish=notify;prepareWindowsPolicy=preparePolicy;}
        internal static RgbUiResult Rejected(Dictionary<string,object> m,string reason)
        {
            object value;int id=m!=null&&m.TryGetValue("requestId",out value)&&value is int?(int)value:0;
            uint token=0;if(m!=null&&m.TryGetValue("connection",out value)){
                if(value is int&&(int)value>0)token=(uint)(int)value;else if(value is long&&(long)value>0&&(long)value<=uint.MaxValue)token=(uint)(long)value;
            }
            object epochValue;string epoch=m!=null&&m.TryGetValue("profileEpoch",out epochValue)?epochValue as string:null;
            return new RgbUiResult(id,token,"error",null,reason,false,epoch);
        }
        internal Task Submit(Dictionary<string,object> message,IEnumerable<HidPresenceEntry> entries)
        {
            RgbUiRequest request;try{request=RgbUiRequest.Parse(message);}catch(ArgumentException){publish(Rejected(message,"invalid_request"));return null;}
            if(active!=null&&request.Id==active.Id){
                bool same=active.Same(request);
                publish(new RgbUiResult(request.Id,request.Connection,same?"pending":"error",null,same?null:"conflicting_request",false,request.Epoch));
                return null;
            }
            string error=stopped?"unavailable":request.Id<=lastId?"stale_request":active!=null?"busy":null;
            if(request.Id>lastId)lastId=request.Id;
            string selected=null;int count=0;
            if(error==null&&entries!=null)foreach(var entry in entries)if(entry!=null&&entry.Target==1){selected=entry.Path;count++;}
            if(error==null)error=count>1?"ambiguous":count==0||controller.Connection(selected)!=request.Connection?"disconnected":null;
            if(error==null&&request.Plan.ReactivePatternsRequired&&!controller.RgbReactivePatternsSupported(selected))error="reactive_patterns_unsupported";
            if(error==null&&!controller.CanSaveRgb(selected,request.Plan))error="unsupported_or_busy";
            if(error==null&&controller.RgbProfilesSupported(selected)){
                RgbProfileState state=controller.RgbProfiles(selected);
                if(request.Controls==null||request.Revision==0)error="invalid_request";
                else if(request.Epoch!=controller.RgbProfileEpoch(selected)||state==null||request.Revision!=state.Revision)error="conflict";
                else capturedSelected=state.Selected;
            }
            if(error!=null){publish(new RgbUiResult(request.Id,request.Connection,"error",null,error,false,request.Epoch));return null;}
            try{completeWindowsPolicy=prepareWindowsPolicy==null?null:prepareWindowsPolicy(selected);}
            catch(Exception){publish(new RgbUiResult(request.Id,request.Connection,"error",null,"windows_policy_unconfirmed",false,request.Epoch));return null;}
            var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            activeCompletion=completion;
            active=request;metadataQueued=false;path=selected;publish(new RgbUiResult(active.Id,active.Connection,"pending",null,null,false,active.Epoch));
            try{
                if(controller.SaveAllRgb(path,request.Plan))Observe();
                else Finish("error",null,"unconfirmed");
            }catch(Exception){Finish("error",null,"unconfirmed");}
            return completion.Task;
        }
        internal void Observe()
        {
            if(active==null)return;
            if(controller.Connection(path)!=active.Connection){Finish("error",null,"disconnected");return;}
            if(controller.RgbProfilesSupported(path)&&active.Epoch!=controller.RgbProfileEpoch(path)){Finish("error",null,"conflict");return;}
            string saveError=controller.RgbSaveError(path);if(saveError!=null){Finish("error",null,saveError);return;}
            if(controller.Error(path)!=null){Finish("error",null,"unconfirmed");return;}
            uint[] revisions=new uint[ProfilePolicy.Count];bool waiting=false,missing=false;
            for(byte p=0;p<ProfilePolicy.Count;p++){
                revisions[p]=controller.ConfirmedRgbRevision(path,p,active.Plan);
                if(revisions[p]==0){
                    if(controller.RgbHasWork(path,p))waiting=true;
                    else missing=true;
                }
            }
            if(!waiting){
                if(missing){Finish("error",null,"unconfirmed");return;}
                if(!controller.RgbProfilesSupported(path)){Finish("saved",revisions,null);return;}
                if(metadataQueued)return;
                metadataQueued=true;var request=active;
                string rejected=controller.SetProfileControls(path,active.Connection,active.Controls,delegate(string error,RgbProfileState state){
                    if(active!=request)return;
                    if(error==null && state==null)error="unconfirmed";
                    if(error==null)
                        for(int p=0;p<ProfilePolicy.Count;p++)
                            if(state.ObjectRevisions[p]!=revisions[p]){error="conflict";break;}
                    Finish(error==null?"saved":"error",error==null?revisions:null,error,state!=null&&state.Persisting,state);
                },active.Epoch,active.Revision,capturedSelected,active.Plan.Selected);
                if(rejected!=null&&active==request)Finish("error",null,rejected);
            }
        }
        private void Finish(string state,uint[] revisions,string error,bool persisting=false,RgbProfileState profileState=null)
        {
            if(active==null)return;var request=active;
            string detail=state=="error"&&error=="unconfirmed"?controller.Error(path):null;
            active=null;path=null;
            var completion=activeCompletion;activeCompletion=null;
            var complete=completeWindowsPolicy;completeWindowsPolicy=null;
            try{
                if(complete!=null){
                    string policyError=complete(state=="saved");
                    if(policyError!=null){state="error";error="windows_policy_unconfirmed";revisions=null;}
                }
                publish(new RgbUiResult(request.Id,request.Connection,state,revisions,error,state=="saved"&&persisting,request.Epoch,profileState==null?0:profileState.Revision,profileState==null?0:profileState.EventRevision){detail=detail});
            }finally{
                completion.TrySetResult(true);
            }
        }
        internal void Stop(){stopped=true;Finish("error",null,"disconnected");}
        // Deadline of one explicit save, never a periodic device query/replay.
        internal bool Expire(Task operation)
        {
            if(activeCompletion==null||activeCompletion.Task!=operation)return false;
            controller.RgbSaveTimedOut(path,active.Connection);
            if(activeCompletion!=null&&activeCompletion.Task==operation)Observe();
            if(activeCompletion!=null&&activeCompletion.Task==operation)Finish("error",null,"timeout");
            return true;
        }
    }
    internal sealed partial class EventController
    {
        internal void RgbSaveTimedOut(string id,uint connection)
        {
            Link l;if(!links.TryGetValue(id,out l)||l.Connection!=connection||l.Waiting==null)return;
            l.RgbSaveFailure="timeout";
            if(l.Pending!=0 && l.Blob==null && ProfileReadInFlight(l)){
                // This save is still queued. The background read owns the current receipt.
                l.Pending=0;return;
            }
            CommandFailed(id,connection,Wire.U32(l.Waiting,8),"RGB save completion deadline expired");
        }
        internal string RgbSaveError(string id){Link l;return links.TryGetValue(id,out l)?l.RgbSaveFailure:null;}
        internal bool RgbSupported(string id)
        {
            Link l;return links.TryGetValue(id,out l)&&l.Target==1&&Ready(id)&&l.Capabilities.PersistentRgb&&
                l.Capabilities.KnownRgbLayout(KdRgbLayout.Id)&&l.Count==KdRgbLayout.Count&&l.Capabilities.RgbSlots==l.Count&&l.Capabilities.Effects==l.InfoEffects;
        }
        internal uint RgbEffects(string id){Link l;return RgbSupported(id)&&links.TryGetValue(id,out l)?l.Capabilities.Effects:0;}
        internal bool RgbReactivePatternsSupported(string id){Link l;return RgbSupported(id)&&links.TryGetValue(id,out l)&&l.Capabilities.ReactivePatterns;}
        internal bool CanSaveRgb(string id,SettingsPlan plan)
        {
            Link l;if(plan==null||plan.Target!=1||plan.BoardMapId!=KdRgbLayout.Id||!RgbSupported(id)||!links.TryGetValue(id,out l)||
                l.Blob!=null||l.Pending!=0||l.FnActive||l.MacroActive!=null||l.RgbSelectCompletion!=null||l.ProfileControlsCompletion!=null||HasProfiles(l)&&(l.Profiles==null||!l.ProfileStreamReady||l.ProfileStreamError!=null))return false;
            // LEAVE may complete just as Next starts a background profile chunk.
            // Its handler calls Next after consuming the receipt. The pending save goes first there.
            if(l.StockTransport && l.Waiting!=null && (!HasProfiles(l) || !ProfileReadInFlight(l) ||
                l.KeyRemap!=null || l.SavePending || l.Orphan!=0 || l.FnPending || l.MacroPending.Count!=0))return false;
            for(int p=0;p<ProfilePolicy.Count;p++)if(!Fits(plan.Profiles[p],l.Count,l.Capabilities.Effects,l.Capabilities.ReactivePatterns,l.LayersV3))return false;
            return true;
        }
        internal bool SaveAllRgb(string id,SettingsPlan plan)
        {
            if(!CanSaveRgb(id,plan))return false;Link l=links[id];
            l.RgbSaveFailure=null;if(!HasProfiles(l))CancelRgbWork(l);
            l.Desired=new SettingsPlan(plan.Target,plan.BoardMapId,plan.Profiles,plan.Selected,plan.Enabled);
            int writeMask=ProfilePolicy.Mask;
            if(l.StockTransport && HasProfiles(l)){
                for(byte p=0;p<ProfilePolicy.Count;p++){
                    if(p==plan.Selected)continue; // The selected scene also establishes MEDVED ownership.
                    uint revision=ConfirmedRgbRevision(id,p,plan);
                    if(revision!=0 && revision==l.Profiles.ObjectRevisions[p] && revision==l.Revisions[p])
                        writeMask&=~(1<<p);
                }
            }
            l.Pending=writeMask;
            if(l.StockTransport&&!HasProfiles(l)){
                // Fn can update durable revisions while the desktop is idle.
                // Keep only this explicit save through a fresh INFO/CAPS.
                l.RgbSaveRefresh=true;Send(id,l,1,0,new byte[0]);
            }else Next(id,l);
            return true;
        }
        internal int RgbSelectable(string id)
        {
            Link l;
            if(!links.TryGetValue(id,out l)||!l.StockTransport||!RgbSupported(id))return 0;
            int mask=0;
            for(int p=0;p<ProfilePolicy.Count;p++)if(l.Revisions[p]!=0)mask|=1<<p;
            return mask;
        }
        internal bool SelectSavedRgb(string id,byte profile,Action<bool> completion)
        {
            Link l;
            if(completion==null||profile>=ProfilePolicy.Count||(RgbSelectable(id)&(1<<profile))==0||
                !links.TryGetValue(id,out l)||l.Waiting!=null&&!ProfileReadInFlight(l)||l.SavePending||l.Pending!=0||l.Blob!=null||l.RgbRead!=null||
                l.FnActive||l.MacroActive!=null||l.RgbSelectCompletion!=null||l.ProfileControlsCompletion!=null||
                HasProfiles(l)&&(l.Profiles==null||!l.ProfileStreamReady||l.ProfileStreamError!=null))return false;
            l.RgbSelectCompletion=completion;l.RgbSelectQueued=profile;l.RgbSelectEpoch=HasProfiles(l)?ProfileEpoch(l):null;
            if(l.Waiting==null)Next(id,l);
            return true;
        }
        private static void CancelQueuedRgbSelection(Link l)
        {
            if(l.RgbSelectQueued<0)return;
            l.RgbSelectQueued=-1;l.RgbSelectEpoch=null;CompleteRgbSelection(l,false);
        }
        internal bool ExpireRgbSelection(string id,uint connection,Action<bool> completion)
        {
            Link l;
            if(!links.TryGetValue(id,out l)||l.Connection!=connection||
                !Object.ReferenceEquals(l.RgbSelectCompletion,completion))return false;
            if(l.RgbSelectQueued>=0)CancelQueuedRgbSelection(l);
            else if(l.Waiting!=null&&l.Waiting[5]==6)
                CommandFailed(id,connection,Wire.U32(l.Waiting,8),"Истекло ожидание подтверждения выбора профиля KD.");
            else CompleteRgbSelection(l,false);
            return true;
        }
        private bool NextRgbSelection(string id,Link l)
        {
            int profile=l.RgbSelectQueued;
            if(profile<0)return false;
            if((RgbSelectable(id)&(1<<profile))==0||
                HasProfiles(l)&&(l.RgbSelectEpoch!=ProfileEpoch(l)||l.Profiles==null||!l.ProfileStreamReady||l.ProfileStreamError!=null)){
                CancelQueuedRgbSelection(l);return false;
            }
            l.RgbSelectQueued=-1;l.RgbSelectEpoch=null;
            Send(id,l,6,0,new byte[]{(byte)profile});return true;
        }
    }
}
