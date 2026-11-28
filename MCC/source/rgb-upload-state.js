// Request-owned data only. Confirmation belongs to the captured KD connection.
class MedvedRgbUploadState {
  constructor(){this.nextId=0;this.active=null;}
  start(connection,scene,snapshots){
    if(this.active)throw new Error('Дождитесь завершения записи RGB.');
    if(!Number.isInteger(connection)||connection<1||connection>4294967295||scene.target!==1||scene.mapId!==0x4b520001)
      throw new Error('Карта RGB или подключение KD не подтверждены.');
    if(this.nextId>=2147483647)throw new Error('Перезапустите приложение для новой записи RGB.');
    const profiles=scene.profiles.map(bytes=>Array.from(bytes));
    if(profiles.length!==3||profiles.some(bytes=>bytes.length!==2048))throw new Error('Неполные RGB-профили KD.');
    const requestId=++this.nextId;
    const snapshot={};
    for(const i of [1,2,3]){
      const {draft,rgbSeeds,controls}=snapshots[i];
      snapshot[i]={draft:{...draft},rgbSeeds:{...rgbSeeds},controls:{...controls}};
    }
    this.active={requestId,connection,snapshots:snapshot};
    return {command:'rgbSave',requestId,target:'KD',connection,mapId:scene.mapId,selected:scene.selected,enabled:scene.enabled,profiles};
  }
  accept(result){
    const job=this.active;
    if(!job||!result||result.requestId!==job.requestId||result.connection!==job.connection||result.target!=='KD')return null;
    if(result.status!=='saved'&&result.status!=='error')return null;
    if(result.status==='saved'&&(result.error!=null||!Array.isArray(result.revisions)||result.revisions.length!==3||
      result.revisions.some(v=>!Number.isInteger(v)||v<1||v>4294967295)))return null;
    this.active=null;return {saved:result.status==='saved',snapshots:job.snapshots,error:result.error};
  }
  disconnected(connection){if(this.active&&this.active.connection!==connection){this.active=null;return true;}return false;}
  failSend(){this.active=null;}
}
