// Windows owns these per-device settings. No RGB frame or local profile is uploaded.
class MedvedWindowsAppearance {
  constructor({context,blocked,send,changed,notify}) {
    this.context=context;this.blocked=blocked;this.send=send;this.changed=changed;this.notify=notify;
    this.connection=0;this.revision=0;this.requestId=0;this.timer=null;this.inFlight=null;
    this.pending={};this.actual=null;this.lastInput={};
  }
  reset(connection) {
    clearTimeout(this.timer);this.timer=null;this.connection=connection;this.revision=0;
    this.inFlight=null;this.pending={};this.actual=null;this.lastInput={};
  }
  get busy(){return this.inFlight!==null||Object.keys(this.pending).length!==0;}
  get value(){return {...(this.actual||{}),...(this.inFlight?.pending||{}),...this.pending};}
  input(field,value,force=false) {
    const context=this.context();
    if(!context.available||!['effect','color','color2','speed'].includes(field))return;
    if(field==='effect'?![0,1,2,4,5,6].includes(value):field==='speed'?!Number.isInteger(value)||value<1||value>10:!/^#[0-9a-f]{6}$/i.test(value))return;
    if(context.connection!==this.connection)this.reset(context.connection);
    if(field==='speed'&&![1,2,4,5].includes(this.value.effect??context.effect))return;
    if(!force&&this.lastInput[field]===value)return;
    this.lastInput[field]=value;this.revision=Math.max(this.revision,context.revision);
    if(field==='effect'){
      if(value===2)delete this.pending.color;
      if(![4,5,6].includes(value))delete this.pending.color2;
      if(![1,2,4,5].includes(value)){delete this.pending.speed;delete this.lastInput.speed;}
    }
    this.pending[field]=value;this.arm(30);this.changed();
  }
  arm(delay) {
    if(this.inFlight||!Object.keys(this.pending).length){clearTimeout(this.timer);this.timer=null;return;}
    if(this.timer!==null)return;
    this.timer=setTimeout(()=>{this.timer=null;this.flush();},delay);
  }
  resume(){if(this.timer===null)this.arm(0);}
  flush() {
    if(this.inFlight||!Object.keys(this.pending).length||this.blocked())return;
    const context=this.context();
    if(!context.available||context.connection!==this.connection){this.pending={};this.changed();return;}
    const effect=this.pending.effect??(context.revision>=this.revision?context.effect:this.actual?.effect??context.effect);
    if(![1,2,4,5].includes(effect)){delete this.pending.speed;delete this.lastInput.speed;}
    if(!Object.keys(this.pending).length){this.changed();return;}
    if(this.requestId===0x7fffffff){this.pending={};this.notify('Перезапустите ПО для изменения эффектов Windows.');this.changed();return;}
    this.revision=Math.max(this.revision,context.revision);
    const pending=this.pending;this.pending={};
    const fields=(Object.hasOwn(pending,'effect')?1:0)|(Object.hasOwn(pending,'color')?2:0)|(Object.hasOwn(pending,'color2')?4:0)|(Object.hasOwn(pending,'speed')?8:0);
    const request={requestId:++this.requestId,connection:this.connection,revision:this.revision,fields,
      effect:pending.effect??0,color:pending.color??null,color2:pending.color2??null,speed:pending.speed??null};
    this.inFlight={request,pending};
    try{this.send(request);}catch(error){this.inFlight=null;this.lastInput={};this.notify(error.message||'Не удалось передать настройки Windows.');this.changed();}
  }
  observe(context) {
    if(context.connection!==this.connection)this.reset(context.connection);
    if(!context.active){this.pending={};clearTimeout(this.timer);this.timer=null;return;}
    if(Number.isInteger(context.revision)&&context.revision>=this.revision){
      this.revision=context.revision;
      if(!this.busy&&context.available){
        const next={effect:context.effect,color:context.color,color2:context.color2,speed:context.speed,usesAccent:context.usesAccent};
        for(const field of ['effect','color','color2','speed'])if(this.actual?.[field]!==next[field])delete this.lastInput[field];
        this.actual=next;
      }
    }
  }
  accept(result) {
    const work=this.inFlight;
    if(!work||result?.requestId!==work.request.requestId||result.connection!==work.request.connection)return;
    this.inFlight=null;
    if(Number.isInteger(result.revision))this.revision=Math.max(this.revision,result.revision);
    const speedKnown=Number.isInteger(result.speed)&&result.speed>=1&&result.speed<=10;
    const valid=[0,1,2,4,5,6].includes(result.effect)&&/^#[0-9a-f]{6}$/i.test(result.color||'')&&(!(work.request.fields&8)||speedKnown);
    if(valid)this.actual={effect:result.effect,color:result.color,color2:result.color2,speed:speedKnown?result.speed:null,usesAccent:!!result.usesAccent};
    if(result.status==='applied'&&valid){
      for(const field of Object.keys(this.pending))if(this.pending[field]===this.actual[field])delete this.pending[field];
      this.notify('KD: настройки эффекта Windows применены.');this.changed();this.resume();return;
    }
    this.pending={};this.lastInput={};
    this.notify(result.error||'Windows не подтвердила настройки эффекта KD.');this.changed();
  }
}
