// Serialized data boundary for an explicit UI action. No native I/O, timer or persistence.
using System;
using System.Collections;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    internal sealed class FnUiRequest
    {
        internal readonly int Id;
        internal readonly FnBindingsPlan Plan;
        private FnUiRequest(int id,FnBindingsPlan plan){Id=id;Plan=plan;}
        internal static FnUiRequest Parse(Dictionary<string,object> message)
        {
            object id,target,bytes,command;
            if(message==null||message.Count!=4||!message.TryGetValue("command",out command)||!(command is string)||(string)command!="fnSave"||
               !message.TryGetValue("requestId",out id)||!(id is int)||(int)id<1||
               !message.TryGetValue("target",out target)||!(target is string)||(string)target!="KD"||
               !message.TryGetValue("bytes",out bytes))throw new ArgumentException("invalid_request");
            IList list=bytes as IList;if(list==null||list.Count!=184)throw new ArgumentException("invalid_request");
            byte[] blob=new byte[184];for(int i=0;i<blob.Length;i++){
                if(!(list[i] is int)||(int)list[i]<0||(int)list[i]>255)throw new ArgumentException("invalid_request");
                blob[i]=(byte)(int)list[i];
            }
            return new FnUiRequest((int)id,KdKeyMap.Decode(blob));
        }
    }
    internal sealed class FnUiResult
    {
        public int requestId {get;private set;}
        public string target {get{return "KD";}}
        public string status {get;private set;}
        public uint revision {get;private set;}
        public string error {get;private set;}
        internal FnUiResult(int id,string state,uint rev,string reason){requestId=id;status=state;revision=rev;error=reason;}
    }
    internal sealed class FnUiBridge
    {
        private readonly EventController controller;
        private readonly Action<FnUiResult> publish;
        private FnUiRequest active;
        private string path;
        private uint connection;
        private int lastId;
        private bool stopped;
        internal FnUiBridge(EventController owner,Action<FnUiResult> notify)
        {if(owner==null||notify==null)throw new ArgumentException();controller=owner;publish=notify;}
        internal void Submit(Dictionary<string,object> message,IEnumerable<HidPresenceEntry> entries)
        {
            FnUiRequest request;
            try{request=FnUiRequest.Parse(message);}
            catch(ArgumentException){
                object id;int rid=message!=null&&message.TryGetValue("requestId",out id)&&id is int?(int)id:0;
                publish(new FnUiResult(rid,"error",0,"invalid_request"));return;
            }
            if(active!=null&&request.Id==active.Id){publish(new FnUiResult(active.Id,"pending",0,null));return;}
            string error=stopped?"unavailable":request.Id<=lastId?"stale_request":active!=null?"busy":null;
            if(request.Id>lastId)lastId=request.Id;
            string selected=null;int count=0;
            if(error==null&&entries!=null)foreach(HidPresenceEntry entry in entries){
                if(entry!=null&&entry.Target==1){selected=entry.Path;count++;}
            }
            if(error==null)error=count>1?"ambiguous":count==0||controller.Connection(selected)==0?"disconnected":null;
            if(error!=null){publish(new FnUiResult(request.Id,"error",0,error));return;}
            active=request;path=selected;connection=controller.Connection(path);
            publish(new FnUiResult(active.Id,"pending",0,null));
            try{controller.FnSettingsChanged(path,request.Plan);Observe();}
            catch(ArgumentException){Finish("error",0,"invalid_request");}
        }
        internal void Observe()
        {
            if(active==null)return;
            if(controller.Connection(path)!=connection){Finish("error",0,"disconnected");return;}
            uint revision=controller.ConfirmedFnRevision(path,active.Plan);
            if(revision!=0){Finish("saved",revision,null);return;}
            // An unrelated RGB failure must not cancel a live Fn transfer.
            if(!controller.FnHasWork(path))Finish("error",0,controller.Error(path)??"unconfirmed");
        }
        private void Finish(string state,uint revision,string error)
        {
            if(active==null)return;FnUiRequest request=active;active=null;path=null;connection=0;
            publish(new FnUiResult(request.Id,state,revision,error));
        }
        internal void Stop(){stopped=true;Finish("error",0,"disconnected");}
    }
}
