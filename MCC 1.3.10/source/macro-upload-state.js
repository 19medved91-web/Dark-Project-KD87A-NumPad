// MM20 device state is independent of RGB and never falls back to the old16-slot layout.
const medvedMacroKeys=Object.freeze(medvedKdKeyMap.codes.map((code,i)=>({code,slot:medvedKdKeyMap.slots[i]})).filter(k=>k.code!=='Fn').map(Object.freeze));
const medvedMacroKey=slot=>medvedMacroKeys.find(k=>k.slot===slot)||null;
const medvedMacroPhysicalKey=(target,key)=>Number.isInteger(key)&&(target==='NUM'?key>=0&&key<21:key>=0&&key<88&&![6,10,65,69].includes(key));
const medvedMacroBinding=(target,value,empty=false)=>{
 if(!value)return empty?{keys:[],fn:false,mode:0,repeat:1}:null;
 if(!Array.isArray(value.keys)||typeof value.fn!=='boolean'||!Number.isInteger(value.mode)||value.mode<0||value.mode>4||!Number.isInteger(value.repeat)||value.repeat<1||value.repeat>255||target==='NUM'&&value.fn)return null;
 const keys=value.keys.slice().sort((a,b)=>a-b);
 if(!keys.length&&!empty||keys.some((key,i)=>!medvedMacroPhysicalKey(target,key)||i>0&&keys[i-1]===key||value.fn&&medvedFixedFnUsages.includes(medvedKdKeyMap.lookup[key])))return null;
 return {keys,fn:value.fn,mode:value.mode,repeat:value.repeat};
};
class MedvedMacroUploadState {
 constructor(){this.next=1;this.active=null;this.results=new Map();this.devices={KD:this.emptyDevice()};}
 emptyDevice(){return {connected:false,marker:0,connection:0,epoch:'',info:null};}
 device(target){return this.devices.KD;}
 fingerprint(m){const p=medvedMacroAnalyze(m);return p.ok?JSON.stringify({events:p.events,durationMs:p.durationMs}):null;}
 observe(target,connected,marker=0){
  if(target!=='KD')return;const d=this.devices.KD;
  if(marker>0&&d.marker>0&&marker<d.marker)return;
  const firstMarker=!d.marker&&(d.connection===marker||!d.connection&&this.active?.action==='inspect');
  const changed=d.connected&&!connected||marker>0&&marker!==d.marker&&!firstMarker;
  if(changed){
   d.connection=0;d.epoch='';d.info=null;
   this.results.clear();this.active=null;
  }
  d.connected=!!connected;if(!connected)d.marker=0;else if(marker>0)d.marker=marker;
  return changed;
 }
 ready(target){const d=this.devices.KD;return !!d?.connected&&d.info?.supported===true&&d.connection>0&&!!d.epoch;}
 start(m,action,target,binding){
  if(this.active)throw Error('Дождитесь завершения операции с макросами.');
  const d=this.devices.KD;if(!d.connected)throw Error('Подключите KD87A для хранения макросов.');
  if(!m||!Number.isInteger(m.id)||m.id<1||m.id>20)throw Error('Допустимы макросы M1–M20.');
  if(!['inspect','save','bind','unbind','delete','stop'].includes(action))throw Error('Неизвестная операция с макросом.');
  if(action!=='inspect'&&!this.ready(target))throw Error('Прочитайте библиотеку выбранного устройства.');
  if(this.next>0x7fffffff)throw Error('Перезапустите ПО для новой операции с макросами.');
  const request={command:'macro20',target,action,macroId:m.id,requestId:this.next++,connection:d.connection,epoch:d.epoch};
  if(action==='save'){
   const encoded=medvedEncodeMacro(m,d.info.maxBytes-464);if(!encoded.ok)throw Error(encoded.message);request.body=encoded.bytes;
  }
  if(action==='bind'){
   request.binding=medvedMacroBinding(target,binding);if(!request.binding)throw Error('Выберите доступное сочетание и режим запуска.');
  }
  this.active={...request,startMarker:d.marker,signature:this.fingerprint(m)};return request;
 }
 accept(result){
  const a=this.active;
  if(!a||!result||result.target!==a.target||result.requestId!==a.requestId||result.connection!==a.connection||result.macroId!==a.macroId||!['pending','ok','error'].includes(result.status))return null;
  if(result.status==='pending')return {...a,pending:true,message:result.message||''};
  const d=this.devices.KD,info=result.info;let error=result.status==='error'?(result.error||result.message||'Операция не подтверждена.') :null;
  let confirmedInfo=null;
  if(info){
   const unsupported=info.supported===false;
   const valid=info.supported===true&&info.slotCount===20&&info.durationLimitMs===10000&&info.keyCount===88&&Number.isInteger(info.maxBytes)&&info.maxBytes>=464&&info.maxBytes<=262080&&Number.isInteger(info.storedBytes)&&info.storedBytes>=0&&info.storedBytes<=info.maxBytes&&Number.isInteger(info.revision)&&info.revision>=0&&info.revision<=0xffffffff&&Number.isInteger(info.mapId)&&info.mapId===0x4b440002&&Number.isInteger(result.actualConnection)&&result.actualConnection>0&&result.actualConnection<=0xffffffff&&typeof result.epoch==='string'&&result.epoch.length>0&&info.epoch===result.epoch;
   if(d.marker>0&&result.actualConnection>0&&result.actualConnection!==d.marker)error='Получен ответ от прежнего подключения устройства.';
   else if(!unsupported&&!valid)error='Устройство вернуло неподтверждённый формат макросов.';
   else if(unsupported){d.info={...info};d.connection=0;d.epoch='';error=error||result.message||'Библиотека макросов недоступна на выбранном устройстве.';}
   else if(a.action!=='inspect'&&(result.actualConnection!==a.connection||result.epoch!==a.epoch))error='Сеанс устройства изменился во время операции.';
   else confirmedInfo={...info};
  }else if(!error)error='Устройство не подтвердило состояние библиотеки макросов.';
  const binding=result.binding==null?null:medvedMacroBinding(a.target,result.binding);
  if(result.binding!=null&&!binding)error='Устройство вернуло неподтверждённое сочетание макроса.';
  if(!error&&(typeof result.bodyStored!=='boolean'||a.target==='KD'&&binding&&result.bodyStored!==true||['save','bind'].includes(a.action)&&result.bodyStored!==true||a.action==='delete'&&(result.bodyStored||binding)||a.action==='unbind'&&binding))error='Устройство не подтвердило тело или назначение макроса.';
  if(!error&&a.action==='bind'&&(!binding||binding.fn!==a.binding.fn||binding.mode!==a.binding.mode||binding.repeat!==a.binding.repeat||binding.keys.length!==a.binding.keys.length||binding.keys.some((key,i)=>key!==a.binding.keys[i])))error='Устройство подтвердило другое сочетание макроса.';
  // Promote a new write context only after the complete receipt is validated.
  if(!error&&confirmedInfo){d.info=confirmedInfo;d.connection=result.actualConnection;d.epoch=result.epoch;}
  const receipt={...a,ok:!error,pending:false,error,message:result.message||'',bodyStored:result.bodyStored===true,binding,removeLocal:!error&&result.removeLocal===true};
  this.active=null;this.results.set(a.target+':'+a.macroId,receipt);return receipt;
 }
 failSend(error){
  const a=this.active;if(!a)return null;this.active=null;
  const receipt={...a,ok:false,error:error||'Не удалось отправить настройку макроса.',pending:false};this.results.set(a.target+':'+a.macroId,receipt);return receipt;
 }
 status(m,target){return m?this.results.get(target+':'+m.id)||null:null;}
}
