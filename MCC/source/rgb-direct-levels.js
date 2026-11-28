// One profile-bound request in flight and latest values bound to its revision.
class MedvedDirectRgbLevels {
  constructor({device,profile=()=>0,blocked,paused=()=>false,send,notify,actual}) {
    Object.assign(this,{device,editorProfile:profile,blocked,paused,send,notify,actual});
    this.connection=0;this.profile=-1;this.epoch=null;this.revision=0;this.requestId=0;this.timer=null;this.inFlight=null;
    this.pending={brightness:null,speed:null};this.lastInput={brightness:null,speed:null};this.confirmed={brightness:null,speed:null};
  }
  context(device=this.device()){
    const rgb=device?.rgb,scoped=rgb?.profilesSupported===true;
    return {device,scoped,epoch:scoped?rgb.profileEpoch:null,profile:scoped?rgb.selected:this.editorProfile(),revision:scoped?rgb.profileRevision:0,
      available:!!device?.ready&&!!rgb?.directLevels&&(!scoped||rgb.profileStateKnown&&typeof rgb.profileEpoch==='string'&&/^[0-9a-f]{16}:[0-9a-f]{8}$/i.test(rgb.profileEpoch)&&Number.isInteger(rgb.selected)&&rgb.selected>=0&&rgb.selected<3&&Number.isInteger(rgb.profileRevision)&&rgb.profileRevision>0)};
  }
  get busy(){return this.inFlight!==null||(!this.paused()&&(this.pending.brightness!==null||this.pending.speed!==null));}
  reset(connection,profile=-1,revision=0,epoch=null){
    clearTimeout(this.timer);this.timer=null;this.connection=connection;this.profile=profile;this.revision=revision;this.epoch=epoch;
    this.pending={brightness:null,speed:null};this.inFlight=null;this.lastInput={brightness:null,speed:null};this.confirmed={brightness:null,speed:null};
  }
  beginGesture(field){this.lastInput[field]=null;}
  input(field,value){
    if(this.paused()||!['brightness','speed'].includes(field))return;
    const context=this.context(),device=context.device;
    if(!context.available||context.profile!==this.editorProfile())return;
    if(device.connection!==this.connection||context.profile!==this.profile||context.epoch!==this.epoch)this.reset(device.connection,context.profile,context.revision,context.epoch);
    this.revision=Math.max(this.revision,context.revision);
    if(this.lastInput[field]===value)return;this.lastInput[field]=value;
    const previous=this.inFlight?.pending[field]?.value??this.confirmed[field];
    this.pending[field]=previous===value?null:{value,retries:0,revision:context.revision};this.arm(30);
  }
  arm(delay){if(this.inFlight||this.paused()||!this.busy){clearTimeout(this.timer);this.timer=null;return;}if(this.timer!==null)return;this.timer=setTimeout(()=>{this.timer=null;this.flush();},delay);}
  resume(){if(this.timer===null)this.arm(0);}
  flush(){
    if(this.inFlight||!this.busy||this.blocked())return;
    const c=this.context();
    if(!c.available||c.device.connection!==this.connection||c.profile!==this.profile||c.epoch!==this.epoch||c.profile!==this.editorProfile()){
      this.pending={brightness:null,speed:null};this.lastInput={brightness:null,speed:null};return;
    }
    if(c.scoped)for(const field of ['brightness','speed'])if(this.pending[field]&&this.pending[field].revision!==c.revision){this.pending[field]=null;this.lastInput[field]=null;}
    if(!this.pending.brightness&&!this.pending.speed)return;
    if(this.requestId===0x7fffffff){this.pending={brightness:null,speed:null};this.notify('Перезапустите ПО для продолжения регулировки.');return;}
    const pending=this.pending;this.pending={brightness:null,speed:null};
    const request={requestId:++this.requestId,connection:this.connection,fields:(pending.brightness?1:0)|(pending.speed?2:0),brightness:pending.brightness?.value??0,speed:pending.speed?.value??0};
    if(c.scoped){request.profile=c.profile;request.revision=c.revision;request.profileEpoch=c.epoch;}
    this.inFlight={request,pending,profile:c.profile,scoped:c.scoped,epoch:c.epoch};
    try{this.send(request);}catch(error){this.inFlight=null;this.pending={brightness:null,speed:null};this.lastInput={brightness:null,speed:null};this.notify(error.message||'Команда регулировки не отправлена.');}
  }
  accept(result){
    const work=this.inFlight;
    if(!work||result?.requestId!==work.request.requestId||result.connection!==work.request.connection)return;
    this.inFlight=null;
    const c=this.context(),revision=result.revision??result.masterRevision;
    if(c.device?.connection!==work.request.connection||c.profile!==work.profile||this.editorProfile()!==work.profile||work.scoped&&(c.epoch!==work.epoch||result.profileEpoch!==work.epoch||result.profile!==work.profile||result.status==='applied'&&(!Number.isInteger(revision)||revision<c.revision||revision<work.request.revision))){
      this.pending={brightness:null,speed:null};this.lastInput={brightness:null,speed:null};return;
    }
    if(result.status==='applied'&&Number.isInteger(result.masterBrightness)&&result.masterBrightness>=0&&result.masterBrightness<=5&&Number.isInteger(result.masterSpeed)&&result.masterSpeed>=1&&result.masterSpeed<=6){
      this.revision=Math.max(this.revision,revision||0);this.confirmed={brightness:result.masterBrightness,speed:result.masterSpeed};
      for(const field of ['brightness','speed']){
        if(this.pending[field]?.value===this.confirmed[field])this.pending[field]=null;
        else if(work.scoped&&this.pending[field]?.revision===work.request.revision)this.pending[field].revision=revision;
      }
      this.actual(result.masterBrightness,result.masterSpeed,this.pending,{profile:work.profile,revision,connection:work.request.connection,profileEpoch:work.epoch});
      this.notify('KD: параметры профиля '+(work.profile+1)+' применены. Сохранение выполняется в фоне.');this.resume();return;
    }
    if(result.error==='windows_mode'){
      for(const field of ['brightness','speed'])if(!this.pending[field]&&work.pending[field])this.pending[field]=work.pending[field];
      this.notify('Регулировка MEDVED приостановлена в режиме Windows.');return;
    }
    if(result.error==='busy'&&(!work.scoped||c.revision===work.request.revision)){
      for(const field of ['brightness','speed']){const previous=work.pending[field];if(!this.pending[field]&&previous&&previous.retries<2)this.pending[field]={...previous,retries:previous.retries+1};}
      if(this.pending.brightness||this.pending.speed){this.arm(45);return;}
    }
    this.pending={brightness:null,speed:null};this.lastInput={brightness:null,speed:null};
    this.notify(result.error==='conflict'?'KD: профиль изменился. Повторите регулировку.':'KD не подтвердила регулировку профиля.');
  }
  observe(device){
    const c=this.context(device);if(!c.available)return;
    if(device.connection!==this.connection||c.profile!==this.profile||c.epoch!==this.epoch)this.reset(device.connection,c.profile,c.revision,c.epoch);
    this.revision=Math.max(this.revision,c.revision);
    if(this.busy||c.profile!==this.editorProfile())return;
    const rgb=device.rgb;
    if(Number.isInteger(rgb.masterBrightness)&&Number.isInteger(rgb.masterSpeed)){
      if(this.confirmed.brightness!==rgb.masterBrightness)this.lastInput.brightness=null;
      if(this.confirmed.speed!==rgb.masterSpeed)this.lastInput.speed=null;
      this.confirmed={brightness:rgb.masterBrightness,speed:rgb.masterSpeed};
      this.actual(rgb.masterBrightness,rgb.masterSpeed,this.pending,{profile:c.profile,revision:c.revision,connection:device.connection,profileEpoch:c.epoch,observed:true});
    }
  }
}

// Windows owns this value. Keep one native write in flight and one latest input.
class MedvedWindowsBrightness {
  constructor({context,blocked,send,changed,notify}) {
    this.context=context;this.blocked=blocked;this.send=send;this.changed=changed;this.notify=notify;
    this.connection=0;this.requestId=0;this.revision=0;this.pending=null;this.inFlight=null;this.timer=null;this.actual=null;this.lastInput=null;
  }
  reset(connection){clearTimeout(this.timer);this.timer=null;this.connection=connection;this.revision=0;this.pending=this.inFlight=this.actual=this.lastInput=null;}
  get busy(){return this.inFlight!==null||this.pending!==null;}
  get value(){return this.pending??this.inFlight?.value??this.actual;}
  input(value){
    if(this.lastInput===value)return;this.lastInput=value;
    const context=this.context();
    if(!context.available)return;
    if(context.connection!==this.connection)this.reset(context.connection);
    this.lastInput=value;this.revision=Math.max(this.revision,context.revision);
    this.pending=value===(this.inFlight?.value??this.actual)?null:value;
    this.arm(30);this.changed();
  }
  arm(delay){if(this.inFlight||this.pending===null){clearTimeout(this.timer);this.timer=null;return;}if(this.timer!==null)return;this.timer=setTimeout(()=>{this.timer=null;this.flush();},delay);}
  resume(){if(this.timer===null)this.arm(0);}
  flush(){
    if(this.inFlight||this.pending===null||this.blocked())return;
    const context=this.context();
    if(!context.available||context.connection!==this.connection){this.pending=null;this.changed();return;}
    if(this.requestId===0x7fffffff){this.pending=null;this.notify('Перезапустите ПО для продолжения регулировки Windows.');this.changed();return;}
    this.revision=Math.max(this.revision,context.revision);
    const request={requestId:++this.requestId,connection:this.connection,value:this.pending,revision:this.revision};
    this.pending=null;this.inFlight=request;
    try{this.send(request);}catch(error){this.inFlight=null;this.lastInput=null;this.notify(error.message||'Не удалось передать яркость Windows.');this.changed();}
  }
  observe(context){
    if(context.connection!==this.connection)this.reset(context.connection);
    if(!context.active){this.pending=null;clearTimeout(this.timer);this.timer=null;return;}
    if(Number.isInteger(context.revision)&&context.revision>=this.revision){
      this.revision=context.revision;
      if(!this.busy&&context.available){if(this.actual!==context.value)this.lastInput=null;this.actual=context.value;}
    }
  }
  accept(result){
    const work=this.inFlight;
    if(!work||result?.requestId!==work.requestId||result.connection!==work.connection)return;
    this.inFlight=null;
    if(Number.isInteger(result.revision))this.revision=Math.max(this.revision,result.revision);
    if(result.status==='applied'&&Number.isInteger(result.value)&&result.value>=0&&result.value<=100){
      this.actual=result.value;if(this.pending===this.actual)this.pending=null;
      this.notify('KD: системная яркость Windows применена.');this.changed();this.resume();return;
    }
    this.pending=null;this.lastInput=null;
    this.notify(result.error||'Windows не подтвердила яркость KD.');this.changed();
  }
}
