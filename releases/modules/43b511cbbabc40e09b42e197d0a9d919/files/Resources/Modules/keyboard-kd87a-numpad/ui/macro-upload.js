(() => {
 'use strict';
 const upload=new MedvedMacroUploadState(),drafts=new Map(),dirtyDrafts=new Set();
 const modes=['Один раз','Заданное число циклов','Повтор до следующего нажатия макроса','Повтор до отпускания, завершить цикл','Одно действие при нажатии / отпускании'];
 const numNames=['Воспроизведение / пауза','Предыдущий трек','Следующий трек','Без звука','Num Lock','/','*','−','7','8','9','+','4','5','6','1','2','3','Enter','0','.'];
 let target='KD',transportBusy=false,message='',lastAuto='',lastView='',sourceTarget='',deferredAuto=false;
 const label=()=>target==='KD'?'KD87A':'NumPad';
 const localKey=m=>target+':'+m.id;
 const clone=b=>({keys:b.keys.slice(),fn:b.fn,mode:b.mode,repeat:b.repeat});
 function draft(m){
  if(!m)return {keys:[],fn:false,mode:0,repeat:1};
  const key=localKey(m);if(!drafts.has(key))drafts.set(key,medvedMacroBinding(target,m.macro20Bindings?.[target],true)||{keys:[],fn:false,mode:0,repeat:1});
  return drafts.get(key);
 }
 function keyName(key){return target==='KD'?(key===kdTopSlot?'PrtSc':medvedMacroKey(key)?.code||String(key)):numNames[key]||String(key);}
 function bindingText(binding){return binding?(binding.fn?'Fn + ':'')+binding.keys.map(keyName).join(' + '):'Не назначен';}
 function editBinding(change){
  if(upload.active||state.macroRecording||transportBusy)return;
  const m=activeMacro();if(!m)return;change(draft(m));dirtyDrafts.add(localKey(m));message='';update();
 }
 function operation(action,m=activeMacro(),quiet=false,device=target){
  if(state.macroRecording||transportBusy)return;
  const selected=m||{id:1};let started=false;
  try{
   const request=upload.start(selected,action,device,action==='bind'?draft(selected):undefined);started=true;message='';update();
   if(!window.chrome?.webview?.postMessage)throw Error('Связь с приложением недоступна.');
   window.chrome.webview.postMessage(request);
  }catch(error){if(started)upload.failSend(error.message);message=error.message;update();if(!quiet)toast(error.message);}
 }
 function makeKeyboard(){
  const host=document.getElementById('macroTriggerHost');if(!host)return;
  const original=document.getElementById(target==='KD'?'keyboard':'numpad');host.replaceChildren();sourceTarget=target;
  if(!original)return;
  const source=original.cloneNode(true);source.id=target==='KD'?'macroTriggerKeyboard':'macroTriggerNumpad';
  source.className=target==='KD'?'keyboard kd-remap-source':'num-pad num-remap-source';source.removeAttribute('style');
  source.querySelectorAll('canvas,.gpu-preview-surface').forEach(node=>node.remove());
  const lcd=source.querySelector('.lcd');if(lcd){lcd.style.pointerEvents='none';lcd.tabIndex=-1;}
  source.querySelectorAll('.key').forEach((node,index)=>{
   const slot=target==='KD'?medvedFnKey(node.dataset.uid)?.slot:Number((node.dataset.uid||'').split(':')[1]??index);
   if(!Number.isInteger(slot)){node.remove();return;}
   const top=target==='KD'&&slot===kdTopSlot;
   const name=target==='KD'?(top?'PrtSc':keyLabelFromEl(node)):numNames[slot];
   node.className=[...node.classList].filter(value=>(target==='KD'?/^(key|u\d+|space|volume-wheel|backspace|backslash|enter-wide|shift-right|navkey)$/:/^(key|u\d+|media|plus|enter|zero)$/).test(value)).join(' ');node.removeAttribute('style');
   for(const attr of [...node.attributes])if(attr.name.startsWith('data-'))node.removeAttribute(attr.name);
   node.dataset.macroPhysicalSlot=slot;node.dataset.sourceLabel=name||String(slot);node.setAttribute('role','button');
   const toggle=()=>editBinding(value=>{
    const at=value.keys.indexOf(slot);
    if(!medvedMacroPhysicalKey(target,slot)||at<0&&value.fn&&medvedFixedFnUsages.includes(medvedKdKeyMap.lookup[slot]))return;
    if(at<0)value.keys.push(slot);else value.keys.splice(at,1);value.keys.sort((a,b)=>a-b);
   });
   const activate=()=>{
    if(node.getAttribute('aria-disabled')==='true')return;
    if(top)chooseKdTop(node,toggle);else toggle();
   };
   node.onclick=activate;node.onkeydown=event=>{if(event.key==='Enter'||event.key===' '){event.preventDefault();activate();}};
  });
  source.querySelectorAll('[id]').forEach(node=>node.removeAttribute('id'));host.appendChild(source);
 }
 function update(){
  if(state.view!=='macros')return;
  const m=activeMacro(),d=upload.device(target),work=upload.active,busy=!!work||state.macroRecording||transportBusy,ready=upload.ready(target),value=draft(m),receipt=upload.status(m,target);
  const status=document.getElementById('macroUploadStatus');if(!status)return;
  for(const button of document.querySelectorAll('[data-macro-target]')){button.classList.toggle('active',button.dataset.macroTarget===target);button.disabled=busy;}
  const wheel=target==='KD'&&state.kdTopKey!=='print'&&value.keys.includes(kdTopSlot);
  for(const action of ['save','bind','unbind','inspect','stop']){
   const button=document.getElementById('macro-'+action);if(!button)continue;
   const needsMacro=action!=='inspect'&&action!=='stop';
   button.disabled=busy||needsMacro&&!m||(action==='inspect'?!d.connected:!ready)||(action==='save'&&!medvedMacroAnalyze(m).ok)||(action==='bind'&&(wheel||!medvedMacroBinding(target,value)));
   if(action==='save')button.textContent='Записать макрос в KD87A';
  }
  document.querySelectorAll('[data-delmacro]').forEach(button=>button.disabled=busy||!offline()&&!deleteTarget());
  const fn=document.getElementById('macroTriggerFn');fn.hidden=target!=='KD';fn.disabled=busy||!m;fn.classList.toggle('active',value.fn);fn.setAttribute('aria-pressed',String(value.fn));
  document.getElementById('macroTriggerCapture').disabled=busy||!m;
  const mode=document.getElementById('macroPlayMode'),repeat=document.getElementById('macroPlayRepeat');mode.disabled=repeat.disabled=busy||!m;mode.value=String(value.mode);repeat.value=String(value.repeat);
  if(sourceTarget!==target||!document.querySelector('#macroTriggerHost .key'))makeKeyboard();
  for(const node of document.querySelectorAll('#macroTriggerHost .key')){
   const slot=Number(node.dataset.macroPhysicalSlot),selected=value.keys.includes(slot),fixed=!medvedMacroPhysicalKey(target,slot),reserved=value.fn&&target==='KD'&&medvedFixedFnUsages.includes(medvedKdKeyMap.lookup[slot]);
   const disabled=busy||!m||fixed||reserved&&!selected;node.classList.toggle('remap-changed',selected);node.classList.toggle('remap-fixed',fixed||reserved);node.setAttribute('aria-pressed',String(selected));node.setAttribute('aria-disabled',String(disabled));node.tabIndex=disabled?-1:0;
   node.title=node.dataset.sourceLabel+(fixed?' · физическая Fn сохраняется':reserved?' · системное сочетание Fn сохраняется':'');
   if(target==='KD'&&slot===kdTopSlot){
    paintKdTop(node);
    if(state.kdTopKey!=='print')node.classList.remove('remap-changed');
   }
  }
  document.getElementById('macroTriggerSummary').textContent='Сочетание: '+bindingText(value.keys.length?value:null);
  status.textContent=work?(work.target===target?'Операция с библиотекой '+label()+'…':'Операция с другим устройством…'):
    message||receipt?.error||'';
  status.hidden=!status.textContent;
 }
 const previousRender=renderView;
 renderView=function(view){
  previousRender(view);const entered=view==='macros'&&lastView!=='macros';lastView=view;if(view!=='macros')return;
  const card=document.createElement('div');card.className='card span12';card.id='macroDeviceCard';
  card.innerHTML='<h3>Запуск макроса</h3><div class="choice"><button class="btn" type="button" data-macro-target="KD">KD87A</button><button class="btn" type="button" data-macro-target="NUM">NumPad</button></div><p class="small" id="macroTriggerSummary"></p><div id="macroTriggerHost" class="kd-remap-stage"></div><div class="choice" style="flex-wrap:wrap;margin-top:12px"><button id="macroTriggerFn" class="btn" type="button">Fn</button><select id="macroPlayMode" class="field" aria-label="Режим запуска"></select><input id="macroPlayRepeat" class="field" type="number" min="1" max="255" aria-label="Число циклов"></div><div class="choice" style="flex-wrap:wrap;margin-top:12px"><button id="macro-save" class="btn active" type="button">Записать макрос</button><button id="macro-bind" class="btn" type="button">Назначить</button><button id="macro-unbind" class="btn" type="button">Снять назначение</button><button id="macro-inspect" class="btn" type="button">Прочитать назначение</button><button id="macro-stop" class="btn" type="button">Остановить</button></div><p id="macroUploadStatus" class="small" role="status" aria-live="polite" style="overflow-wrap:anywhere"></p>';
  document.querySelector('#viewBody .view-grid').appendChild(card);
  const capture=document.createElement('button');
  capture.id='macroTriggerCapture';capture.type='button';capture.className='btn mkp-source';
  capture.textContent='Ввод с клавиатуры';
  card.querySelector('#macroTriggerSummary').before(capture);
  const reader=window.medvedKeyPicker.capture(capture,(codes,released)=>{
    if(!released)return;
    const slots=codes.map(code=>target==='KD'?medvedKdKeyMap.slots[medvedKdKeyMap.codes.indexOf(code)]:
      window.medvedKeyPicker.numCodes.indexOf(code));
    const macro=activeMacro(),device=target,value=draft(macro);
    const binding=medvedMacroBinding(target,{...value,keys:slots});
    if(!binding){toast('Это сочетание недоступно для '+label()+'.');return;}
    reader.stop();
    const apply=()=>{if(target===device&&activeMacro()===macro)editBinding(current=>{current.keys=binding.keys;});};
    if(device==='KD'&&slots.includes(kdTopSlot))
      chooseKdTop(card.querySelector('[data-macro-physical-slot="'+kdTopSlot+'"]')||capture,apply);
    else apply();
  });
  for(const button of card.querySelectorAll('[data-macro-target]'))button.onclick=()=>{if(upload.active||state.macroRecording)return;target=button.dataset.macroTarget;message='';lastAuto='';makeKeyboard();update();autoInspect();};
  modes.forEach((name,index)=>{const option=document.createElement('option');option.value=String(index);option.textContent=name;card.querySelector('#macroPlayMode').appendChild(option);});
  card.querySelector('#macroPlayMode').onchange=event=>editBinding(value=>{value.mode=Number(event.target.value);});
  card.querySelector('#macroPlayRepeat').onchange=event=>editBinding(value=>{value.repeat=Math.max(1,Math.min(255,Math.trunc(Number(event.target.value)||1)));});
  card.querySelector('#macroTriggerFn').onclick=()=>editBinding(value=>{value.fn=!value.fn;});
  for(const action of ['save','bind','unbind','inspect','stop'])card.querySelector('#macro-'+action).onclick=()=>operation(action);
  sourceTarget='';if(entered)lastAuto='';update();autoInspect();
 };
 function autoInspect(){
  if(state.view!=='macros'||window.medvedKeyboardLua?.editing||state.macroRecording||transportBusy||upload.active)return;
  const m=activeMacro(),d=upload.device(target),key=target+':'+(m?.id||1);
  if(!d.connected||lastAuto===key)return;lastAuto=key;operation('inspect',m||{id:1},true);
 }
 function offline(){const p=window.__desktop?.presence;return p?.ok===true&&!p.kd;}
 function deleteTarget(){return upload.ready(target)?target:['KD','NUM'].find(name=>upload.ready(name))||null;}
 function removeLocalMacro(id){
  state.macros=state.macros.filter(row=>row.id!==id);
  if(state.activeMacroId===id)state.activeMacroId=state.macros[0]?.id??null;
  for(const device of ['KD','NUM']){const key=device+':'+id;drafts.delete(key);dirtyDrafts.delete(key);upload.results.delete(key);}
  window.__desktop.persist();lastAuto='';if(state.view==='macros')renderView('macros');
 }
 window.__deleteMacro=id=>{
  if(upload.active||state.macroRecording||transportBusy)return;
  const m=state.macros.find(row=>row.id===id);if(!m)return;
  if(offline()){removeLocalMacro(id);toast('Удалено из ПО; память отключённой KD не изменялась.');return;}
  const device=deleteTarget();if(!device){toast('Сначала прочитайте библиотеку подключённого устройства.');return;}
  operation('delete',m,false,device);
 };
 document.addEventListener('kd-top-changed',update);
 const previousPresence=window.__nativePresence;
 window.__nativePresence=function(snapshot){
  previousPresence?.(snapshot);
  if(snapshot?.ok){const was=upload.device('KD').connected;upload.observe('KD',!!snapshot.kd);if(was&&!snapshot.kd)lastAuto='';}
  update();autoInspect();
 };
 const previousService=window.__nativeService;
 window.__nativeService=function(snapshot){
  previousService?.(snapshot);const wasBusy=transportBusy;transportBusy=!!snapshot?.maintenance;
  if(wasBusy&&!transportBusy&&deferredAuto&&!upload.active&&!upload.ready(target)&&upload.device(target).info?.supported!==false){deferredAuto=false;lastAuto='';}
  const rows=Array.isArray(snapshot?.devices)?snapshot.devices.filter(row=>row.target==='KD'&&row.connected):[];
  if(rows.length===1&&upload.observe('KD',true,rows[0].connection))lastAuto='';
  update();autoInspect();
 };
 window.__nativeMacro20Result=result=>{
  const receipt=upload.accept(result);if(!receipt)return;
  if(receipt.pending){if(receipt.target===target&&receipt.message)message=receipt.message;update();return;}
  const marker=upload.device(receipt.target).marker;
  if(receipt.action==='inspect'&&receipt.startMarker===0&&marker>0&&result.actualConnection!==marker){
   lastAuto='';autoInspect();return;
  }
  if(receipt.action==='inspect'&&receipt.error==='Дождитесь завершения операции с устройством.')deferredAuto=true;
  message=receipt.target===target||receipt.action==='delete'?(receipt.error||(!receipt.ok&&receipt.message)||''):message;
  const m=state.macros.find(row=>row.id===receipt.macroId),key=receipt.target+':'+receipt.macroId;
  if(receipt.ok&&m&&['inspect','save','bind','unbind','delete'].includes(receipt.action)){
   m.macro20Bindings??={};m.macro20Bindings[receipt.target]=receipt.binding?clone(receipt.binding):null;
   if(!dirtyDrafts.has(key)||['bind','unbind','delete'].includes(receipt.action)){
    drafts.set(key,receipt.binding?clone(receipt.binding):{keys:[],fn:false,mode:0,repeat:1});dirtyDrafts.delete(key);
   }
   if(receipt.action==='delete'&&receipt.removeLocal){removeLocalMacro(receipt.macroId);if(receipt.message)toast(receipt.message);return;}
   window.__desktop.persist();
  }
  update();
 };
 window.__nativeMacroRelayStatus=value=>{message=String(value||'');update();};
 const presence=window.__desktop?.presence;if(presence?.ok){upload.observe('KD',!!presence.kd);}
})();
