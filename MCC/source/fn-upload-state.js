// Pending request data only; no device, UI, timers or storage access.
class MedvedFnUploadState {
  constructor(){this.nextId=0;this.active=null;}
  start(assignments){
    if(this.active)throw new Error('Дождитесь завершения записи Fn.');
    if(this.nextId>=2147483647)throw new Error('Перезапустите приложение для новой записи Fn.');
    const bytes=Array.from(medvedEncodeFn(1,medvedKdKeyMap.id,assignments));
    const snapshot=Object.fromEntries(Object.entries(assignments).filter(([uid])=>uid.startsWith('KD:')));
    const requestId=++this.nextId;this.active={requestId,snapshot};
    return {command:'fnSave',requestId,target:'KD',bytes};
  }
  accept(result){
    const job=this.active;
    if(!job||!result||result.target!=='KD'||result.requestId!==job.requestId)return null;
    if(result.status==='pending')return null;
    if(result.status!=='saved'&&result.status!=='error')return null;
    if(result.status==='saved'&&(!Number.isInteger(result.revision)||result.revision<1||result.revision>4294967295||result.error!=null))return null;
    this.active=null;
    return {saved:result.status==='saved',snapshot:job.snapshot,revision:result.revision,error:result.error};
  }
  failSend(){const job=this.active;this.active=null;return job;}
}
function medvedMergeFnSaved(previous,snapshot){
  return Object.assign(Object.fromEntries(Object.entries(previous||{}).filter(([uid])=>!uid.startsWith('KD:'))),snapshot);
}
function medvedFnKdDirty(draft,saved){
  const kd=value=>Object.entries(value||{}).filter(([uid])=>uid.startsWith('KD:')).sort(([a],[b])=>a.localeCompare(b));
  return JSON.stringify(kd(draft))!==JSON.stringify(kd(saved));
}
