// NUM scenes use the same schema as KD, with an explicit 21-key RGB map.
const medvedNumRgbMap=Object.freeze({target:2,mapId:0x4e520001,effects:511,slots:Object.freeze(Array.from({length:21},(_,i)=>'NUM:'+i))});
// A joined preview represents one common effect; key-specific drafts render independently.
function medvedNumDraftPreview(draft){
  const sources=medvedNumRgbMap.slots.map(()=>medvedKdRgbMap.slots[0]);
  function project(entries,backgrounds=false){
    if(!entries)return undefined;
    const mapped={};
    sources.forEach((uid,i)=>{
      const local=entries[uid],base=entries[uid.startsWith('NUM:')?'NUM':'KD'];
      const value=backgrounds&&local&&base?{...base,...local}:local??base;
      if(value!==undefined)mapped['NUM:'+i]=value;
    });
    return mapped;
  }
  const keyLighting={};
  sources.forEach((uid,i)=>{keyLighting['NUM:'+i]=draft.keyLighting[uid]||draft;});
  const prefs=draft.previewReactions;
  return {keyLighting,keyColors:project(draft.keyColors)||{},reactiveLayer:draft.reactiveLayer,
    previewBackgrounds:project(draft.previewBackgrounds,true),
    previewReactions:prefs&&{modes:{NUM:prefs.modes?.KD},base:project(prefs.base),layer:project(prefs.layer)}};
}
const medvedNumRgbClone=value=>JSON.parse(JSON.stringify(value));
const medvedNumRgbEncoded=new WeakMap();
function medvedNumRgbBytes(snapshot,seed,defaults,schema=2){
  const speed=defaults?.speed??snapshot.speed,brightness=defaults?.brightness??snapshot.brightness;
  const previous=medvedNumRgbEncoded.get(snapshot);
  if(previous?.seed===seed&&previous.speed===speed&&previous.brightness===brightness&&previous.schema===schema)return previous.bytes;
  const bytes=Array.from(medvedEncodeRgbProfile({...medvedNumRgbMap,schema},{...snapshot,speed,brightness},seed));
  medvedNumRgbEncoded.set(snapshot,{seed,speed,brightness,schema,bytes});
  return bytes;
}
function medvedNumRgbScene(profiles,selected,schema=2,writeMask=7){
  const entries=[1,2,3].map(i=>medvedNumRgbProfile(profiles[i]));
  return {selected,profiles:entries.map((p,i)=>(writeMask&(1<<i))?medvedNumRgbBytes(p.draft,p.rgbSeeds.num,p.numDefaults,schema):null),
    brightness:entries.map(p=>p.numControls.brightness),speed:entries.map(p=>p.numControls.speed),enabled:entries.map(p=>p.numControls.enabled)};
}
const medvedUniformRgbScenes=new WeakMap();
const medvedMotionSignatures=new WeakMap();
function medvedBaseMotion(scene){
  if(!scene)return null;
  if(medvedMotionSignatures.has(scene))return medvedMotionSignatures.get(scene);
  let signature=null;
  for(let at=8;at<scene.length;at+=24){
    if(!(scene[at+4]&1))continue;
    const effect=scene[at],speed=scene[at+2],direction=scene[at+3]&3;
    const value=(effect<<8)|(speed<<2)|direction;
    if(![1,2,4,5,6,8].includes(effect)||signature!==null&&signature!==value){signature=null;break;}
    signature=value;
  }
  medvedMotionSignatures.set(scene,signature);
  return signature;
}
function medvedMatchingBaseMotion(kd,num){
  const signature=medvedBaseMotion(kd);
  return signature!==null&&signature===medvedBaseMotion(num);
}
function medvedWholeRgbScene(object){
  if(!object)return false;
  if(medvedUniformRgbScenes.has(object))return medvedUniformRgbScenes.get(object);
  const whole=object.length===8+24*object[1]&&object[1]>0&&
    object.every((value,i)=>i<32||value===object[8+(i-8)%24]);
  medvedUniformRgbScenes.set(object,whole);
  return whole;
}
function medvedNumRgbFromKd(object){
  const header=8,slotBytes=24,kdSlots=85,numSlots=medvedNumRgbMap.slots.length;
  if(!Array.isArray(object)||object.length!==header+kdSlots*slotBytes||![2,3].includes(object[0])||object[1]!==kdSlots)
    throw Error('KD87A: формат активного RGB-профиля не подходит для NumPad.');
  if(!medvedWholeRgbScene(object))throw Error('Индивидуальная раскраска KD87A применяется отдельно.');
  const scene=object.slice(0,header);scene[1]=numSlots;
  const common=object.slice(header,header+slotBytes);
  for(let i=0;i<numSlots;i++)scene.push(...common);
  return scene;
}
function medvedDecodeNumRgbProfile(object,template){
  if(object?.[0]===3)return medvedReadLayers3(medvedNumRgbMap,object,template,medvedDecodeNumRgbProfile);
  const fail=()=>{throw Error('NumPad: сохранённая схема RGB имеет неподдерживаемый формат.');};
  if(!Array.isArray(object)||object.length!==512||object.some(v=>!Number.isInteger(v)||v<0||v>255))fail();
  const bytes=Uint8Array.from(object),view=new DataView(bytes.buffer),directions=['right','down','left','up'];
  if(bytes[0]!==2||bytes[1]!==21||bytes[2]<1||bytes[2]>6||bytes[3]>5)fail();
  const color=at=>medvedRgbHex(bytes,at);
  const snapshot=medvedNumRgbClone(template);snapshot.keyLighting={...snapshot.keyLighting};snapshot.keyColors={...snapshot.keyColors};
  let layerKey=null;
  for(let i=0;i<21;i++){
    const at=8+24*i,effect=bytes[at],options=bytes[at+4];
    if(effect>=medvedRgbEffects.length||bytes[at+1]>5||bytes[at+2]<1||bytes[at+2]>6||bytes[at+3]>3||effect===2&&(bytes[at+3]&1)||options>127||(options&96)===96||!(options&1)||bytes[at+5]>5||bytes[at+21]||bytes[at+22]||bytes[at+23])fail();
    const palette=[color(at+6),color(at+9),color(at+12)],reaction=color(at+15);
    if((effect===0?palette.some(c=>c!==palette[0]):reaction!==palette[1])||effect===4&&(options&2)||effect!==3&&(options&4))fail();
    if(effect===0)palette[1]=reaction;
    const name=medvedRgbEffects[effect],allColors={},mode=['tap','cross','ripple'][(options>>5)&3];
    if(options&2)allColors[effect===3?'Интерактивный:base':name]=true;
    if(options&4)allColors['Интерактивный']=true;
    const reactiveLayer={enabled:!!(options&8),allColors:!!(options&16),brightness:bytes[at+5],color:color(at+18),mode};
    const key=JSON.stringify(reactiveLayer);if(layerKey!==null&&key!==layerKey)fail();layerKey=key;
    snapshot.keyLighting['NUM:'+i]={effect:name,brightness:bytes[at+1],speed:bytes[at+2],direction:directions[bytes[at+3]],color:palette[0],effectColors:palette,allColors,starAllColors:effect===6&&!!(options&2),reactiveLayer};
    delete snapshot.keyColors['NUM:'+i];
  }
  return {snapshot,seed:view.getUint32(4,true),defaults:{speed:bytes[2],brightness:bytes[3]}};
}
function medvedNumRgbProfile(profile){
  const controls=(value,fallback)=>{
    const v=value??fallback;
    if(!v||!Number.isInteger(v.brightness)||v.brightness<0||v.brightness>5||!Number.isInteger(v.speed)||v.speed<1||v.speed>6||typeof v.enabled!=='boolean')throw Error('Повреждены параметры RGB NumPad.');
    return {brightness:v.brightness,speed:v.speed,enabled:v.enabled};
  };
  profile.numControls=controls(profile.numControls,{...profile.controls,enabled:!!profile.draft.light});
  profile.savedNumControls=controls(profile.savedNumControls,{...profile.savedControls,enabled:!!profile.saved.light});
  if(profile.numDefaults===undefined)profile.numDefaults={speed:profile.draft.speed,brightness:profile.draft.brightness};
  if(!profile.numDefaults||!Number.isInteger(profile.numDefaults.speed)||profile.numDefaults.speed<1||profile.numDefaults.speed>6||!Number.isInteger(profile.numDefaults.brightness)||profile.numDefaults.brightness<0||profile.numDefaults.brightness>5)throw Error('Повреждены базовые параметры RGB NumPad.');
  if(profile.numSavedScene===undefined)profile.numSavedScene=medvedNumRgbBytes(profile.saved,profile.savedRgbSeeds.num);
  if(!Array.isArray(profile.numSavedScene)||profile.numSavedScene.length!==512)throw Error('Повреждена сохранённая схема NumPad.');
  return profile;
}
function medvedNumControlsEqual(first,second){
  return first.brightness===second.brightness&&first.speed===second.speed&&first.enabled===second.enabled;
}
function medvedNumRgbDirty(profile){
  return profile.numSavedScene[0]===2&&medvedNeedsLayers3(profile.draft,'NUM')||
    !medvedRgbBytesEqual(medvedNumRgbBytes(profile.draft,profile.rgbSeeds.num,profile.numDefaults,profile.numSavedScene[0]),profile.numSavedScene)||
    !medvedNumControlsEqual(profile.numControls,profile.savedNumControls);
}
class MedvedNumRgb {
  constructor({send,blocked,changed,stateChanged,notify,windowsBlocksRgb}){
    this.send=send;this.blocked=blocked;this.changed=changed;this.stateChanged=stateChanged;this.notify=notify;
    this.windowsBlocksRgb=windowsBlocksRgb;
    this.connection=0;this.state=null;this.active=null;this.nextId=0;this.error='';this.pendingLevels=null;this.timer=null;
  }
  get ready(){return !!this.state?.Supported&&!this.state.ObjectJob&&!this.state.Error&&!(this.windowsBlocksRgb?.()??this.state.WindowsPreferred);}
  get busy(){return this.active!==null;}
  get editingLevels(){return this.active?.operation==='levels';}
  get hasPending(){return this.pendingLevels!==null;}
  reset(connection){
    clearTimeout(this.timer);this.timer=null;this.pendingLevels=null;
    if(this.active){clearTimeout(this.active.deadline);this.active.reject(Error('Подключение NumPad изменилось.'));this.active=null;}
    this.connection=connection;this.state=null;
  }
  accept(message){
    if(!message||!Number.isInteger(message.connection)||message.connection<1)return;
    if(this.connection&&message.connection<this.connection)return;
    if(message.connection!==this.connection)this.reset(message.connection);
    const job=this.active&&message.requestId===this.active.id?this.active:null;
    if(message.requestId>0&&(!job||message.operation!==job.operation))return;
    if(message.pending){this.changed();return;}
    let responseError='';
    if(job&&message.ok&&!message.state)responseError='NumPad не подтвердил состояние подсветки.';
    if(message.state){
      const next=message.state;
      if(typeof next.Supported!=='boolean'||next.Supported&&(!Number.isInteger(next.Epoch)||next.Epoch<1||!Number.isInteger(next.Selected)||next.Selected<0||next.Selected>2||!Number.isInteger(next.ValidMask)||next.ValidMask<0||next.ValidMask>7||
        ![next.Revisions,next.Crcs,next.Brightness,next.Speed,next.Enabled].every(v=>Array.isArray(v)&&v.length===3)||next.Brightness.some(v=>!Number.isInteger(v)||v<0||v>5)||next.Speed.some(v=>!Number.isInteger(v)||v<1||v>6)||next.Enabled.some(v=>typeof v!=='boolean'))){
        if(!job)return;
        responseError='NumPad вернул некорректное состояние подсветки.';
      }else if(!next.Supported){
        this.state={...next,Profiles:[null,null,null]};
        clearTimeout(this.timer);this.timer=null;this.pendingLevels=null;
      }else{
        const old=this.state,objects=next.Profiles;
        this.state={...next,Profiles:Array.from({length:3},(_,i)=>Array.isArray(objects?.[i])?objects[i].slice():old?.Supported&&old.Epoch===next.Epoch&&old.Crcs[i]===next.Crcs[i]?old.Profiles?.[i]??null:null)};
      }
    }
    if(job){clearTimeout(job.deadline);this.active=null;}
    this.error=responseError||message.error||(this.state?.Supported===false?this.state.Message||'':'');
    let accepted=message.ok&&!responseError;
    if(accepted&&this.state?.Supported)try{this.stateChanged(this.state,message.operation);}catch(error){accepted=false;this.error=error.message;}
    if(job){if(accepted)job.resolve(this.state);else job.reject(Error(this.error||'NumPad не подтвердил операцию RGB.'));}
    this.changed();this.resume();
  }
  request(operation,payload={}){
    if(this.active)return Promise.reject(Error('Дождитесь завершения операции RGB NumPad.'));
    if(this.nextId===0x7fffffff)return Promise.reject(Error('Перезапустите ПО для новой операции NumPad.'));
    const id=++this.nextId;
    return new Promise((resolve,reject)=>{
      const values=operation==='levels'?{
        brightness:payload.fields&1?payload.brightness:undefined,
        speed:payload.fields&2?payload.speed:undefined,
        enabled:payload.fields&4?payload.enabled:undefined
      }:null;
      this.active={id,operation,values,resolve,reject};this.error='';this.changed();
      // Same allowance as applying a full KD/NumPad scene. Never replay a write.
      this.active.deadline=setTimeout(()=>{
        if(this.active?.id!==id)return;
        this.active=null;this.error='Не получено подтверждение операции RGB от NumPad.';
        reject(Error(this.error));this.changed();this.resume();
      },180000);
      try{this.send({command:'numRgb'+({read:'Read',save:'Save',select:'Select',levels:'Levels',mirror:'Mirror'}[operation]),requestId:id,connection:this.connection,...payload});}
      catch(error){if(this.active?.id===id){clearTimeout(this.active.deadline);this.active=null;}this.changed();reject(error);}
    });
  }
  save(payload){return this.request('save',{...payload,epoch:this.state?.Epoch??0});}
  mirror(payload){return this.request('mirror',{...payload,epoch:this.state?.Epoch??0});}
  select(profile){
    if(!this.ready||!(this.state.ValidMask&(1<<profile)))return Promise.reject(Error('Сначала примените схему профиля NumPad.'));
    return this.request('select',{profile,revision:this.state.Revisions[profile],epoch:this.state.Epoch});
  }
  input(profile,field,value){
    if(!this.ready||this.state.Selected!==profile||!(this.state.ValidMask&(1<<profile)))return;
    if(!['brightness','speed','enabled'].includes(field))return;
    if(this.pendingLevels?.profile!==profile)this.pendingLevels={profile,values:{}};
    const current=this.active?.operation==='levels'?this.active.values?.[field]:undefined;
    const confirmed=field==='brightness'?this.state.Brightness[profile]:field==='speed'?this.state.Speed[profile]:this.state.Enabled[profile];
    if(value===(current??confirmed))delete this.pendingLevels.values[field];
    else this.pendingLevels.values[field]=value;
    if(!Object.keys(this.pendingLevels.values).length){this.pendingLevels=null;clearTimeout(this.timer);this.timer=null;}
    this.arm(30);
  }
  arm(delay){if(this.timer!==null||this.active||!this.pendingLevels)return;this.timer=setTimeout(()=>{this.timer=null;this.flush();},delay);}
  resume(){if(!this.active&&this.pendingLevels)this.arm(0);}
  async flush(){
    if(this.active||!this.pendingLevels||this.blocked())return;
    const pending=this.pendingLevels;
    if(!this.ready||this.state.Selected!==pending.profile){this.pendingLevels=null;return;}
    this.pendingLevels=null;
    const v=pending.values,fields=(v.brightness!==undefined?1:0)|(v.speed!==undefined?2:0)|(v.enabled!==undefined?4:0);
    try{await this.request('levels',{profile:pending.profile,epoch:this.state.Epoch,fields,brightness:v.brightness??0,speed:v.speed??1,enabled:v.enabled??true});}
    catch(error){this.pendingLevels=null;this.notify(error.message);}
    this.resume();
  }
}
