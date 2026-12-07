// Both device editors share one Windows settings revision and one outstanding write.
class MedvedWindowsAppearance {
  constructor({context,blocked,send,changed,notify}) {
    Object.assign(this,{context,blocked,send,changed,notify});
    this.devices={};this.revision=0;this.requestId=0;this.timer=null;this.inFlight=null;this.lastTarget=null;
    for(const target of ['KD','NUM'])this.reset(target,0,0);
  }
  reset(target,connection,epoch) {
    this.devices[target]={connection,epoch,revision:0,actual:{},pending:{},error:''};
    if(this.inFlight?.request.target===target)this.inFlight=null;
  }
  busyFor(target) {
    return this.inFlight?.request.target===target||Object.keys(this.devices[target].pending).length>0;
  }
  get busy(){return this.busyFor('KD')||this.busyFor('NUM');}
  value(target) {
    const device=this.devices[target],work=this.inFlight;
    return {...device.actual,...(work?.request.target===target?work.pending:{}),...device.pending};
  }
  observe() {
    for(const target of ['KD','NUM']){
      const context=this.context(target);
      if(context.connection!==this.devices[target].connection||context.epoch!==this.devices[target].epoch)
        this.reset(target,context.connection,context.epoch);
      const device=this.devices[target];
      if(!context.active){device.pending={};device.error='';continue;}
      this.revision=Math.max(this.revision,context.revision);
      if(!this.busyFor(target)&&context.available&&context.revision>=device.revision){
        device.revision=context.revision;
        const {effect,color,color2,speed,usesAccent}=context;
        device.actual={effect,color,color2,speed,usesAccent};
      }
    }
  }
  input(targets,field,value,force=false) {
    if(!targets.length||targets.some(target=>!this.context(target).available))return;
    if(field==='effect'?![0,1,2,4,5,6].includes(value):
       field==='speed'?!Number.isInteger(value)||value<1||value>10:
       !['color','color2'].includes(field)||!/^#[0-9a-f]{6}$/i.test(value))return;
    this.observe();
    for(const target of targets){
      const device=this.devices[target],shown=this.value(target);
      if(!force&&!device.error&&shown[field]===value&&(!['color','color2'].includes(field)||!shown.usesAccent))continue;
      device.error='';
      if(field==='effect'){
        if(value===2)delete device.pending.color;
        if(![4,5,6].includes(value))delete device.pending.color2;
        if(![1,2,4,5].includes(value))delete device.pending.speed;
      }
      device.pending[field]=value;
    }
    this.arm(30);this.changed();
  }
  arm(delay) {
    if(this.inFlight||!this.busy||this.timer!==null)return;
    this.timer=setTimeout(()=>{this.timer=null;this.flush();},delay);
  }
  resume(){this.arm(0);}
  flush() {
    if(this.inFlight||this.blocked())return;
    // Alternate devices while the user continues dragging a control.
    const order=this.lastTarget==='KD'?['NUM','KD']:['KD','NUM'];
    const target=order.find(item=>this.busyFor(item));
    if(!target)return;
    const context=this.context(target),device=this.devices[target],pending=device.pending;
    device.pending={};
    if(!context.available||context.connection!==device.connection||context.epoch!==device.epoch){
      device.error='Состояние устройства изменилось. Повторите выбор.';this.changed();return;
    }
    if(this.requestId===0x7fffffff){device.error='Перезапустите ПО для изменения эффектов Windows.';this.changed();return;}
    this.revision=Math.max(this.revision,context.revision);
    const fields=(Object.hasOwn(pending,'effect')?1:0)|(Object.hasOwn(pending,'color')?2:0)|(Object.hasOwn(pending,'color2')?4:0)|(Object.hasOwn(pending,'speed')?8:0);
    const request={requestId:++this.requestId,target,connection:device.connection,epoch:device.epoch,revision:this.revision,fields,
      effect:pending.effect??0,color:pending.color??null,color2:pending.color2??null,speed:pending.speed??null};
    this.lastTarget=target;this.inFlight={request,pending};
    try{this.send(request);}catch(error){this.inFlight=null;device.error=error.message||'Не удалось передать настройки Windows.';this.notify(device.error);this.changed();}
  }
  accept(result) {
    const work=this.inFlight,request=work?.request;
    if(!request||result?.requestId!==request.requestId||result.target!==request.target||result.connection!==request.connection||result.epoch!==request.epoch)return;
    this.inFlight=null;
    const device=this.devices[request.target];
    if(Number.isInteger(result.revision)){device.revision=result.revision;this.revision=Math.max(this.revision,result.revision);}
    const valid=[0,1,2,4,5,6].includes(result.effect)&&/^#[0-9a-f]{6}$/i.test(result.color||'')&&
      /^#[0-9a-f]{6}$/i.test(result.color2||'')&&Number.isInteger(result.speed)&&result.speed>=1&&result.speed<=10;
    if(valid){
      const {effect,color,color2,speed,usesAccent}=result;
      device.actual={effect,color,color2,speed,usesAccent};
    }
    const matches=valid&&Object.entries(work.pending).every(([field,value])=>device.actual[field]===value)&&
      (!(request.fields&6)||!device.actual.usesAccent);
    const label=request.target==='NUM'?'NumPad':'KD';
    if(result.status==='applied'&&matches){
      for(const field of Object.keys(device.pending))if(device.pending[field]===device.actual[field]&&
        (!['color','color2'].includes(field)||!device.actual.usesAccent))delete device.pending[field];
      this.notify(label+' · Windows подтвердила настройку.');
    }else{
      device.pending={};device.error=result.error||'Windows не подтвердила настройку.';
      this.notify(label+' · '+device.error);
    }
    this.changed();this.resume();
  }
}
