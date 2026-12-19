const medvedKdKeyRemapping=(()=>{
  'use strict';
  const defaults=medvedKdKeyMap.lookup.slice(),fixed=new Set([6,10,65,69]);
  const target=(code,extended=actual?.ExtendedTargets===true)=>window.__medvedNumInput.validTarget('KD',code,extended);
  const valid=(map,extended=actual?.ExtendedTargets===true)=>Array.isArray(map)&&map.length===88&&map.every((code,slot)=>fixed.has(slot)?code===defaults[slot]:target(code,extended));
  const same=(a,b)=>Array.isArray(a)&&Array.isArray(b)&&a.length===b.length&&a.every((code,i)=>code===b[i]);
  let readOnEntry=false,connected=!!state.kd,busy=false,connection=0,actual=null,draft=null,work=null,nextId=0,message='';
  const supported=()=>connected&&actual?.Supported===true;
  const ready=()=>supported()&&!busy&&!work;
  const writable=map=>{
    if(state.kdTopKey!=='wheel'||!map||!actual?.Map)return map;
    const copy=map.slice();
    copy[kdTopSlot]=actual.Map[kdTopSlot];
    return copy;
  };
  const dirty=()=>supported()&&draft&&!same(writable(draft),actual.Map);
  const codeName=code=>window.__medvedNumInput.codeName(code);
  function status(){
    if(message)return message;
    if(!connected)return 'KD87A не подключена.';
    if(work)return work.operation==='write'?'Сохранение и проверка назначений KD87A…':'Чтение назначений KD87A…';
    if(!actual)return 'Откройте раздел для чтения назначений KD87A.';
    if(!actual.Supported)return actual.Message||'Прошивка KD87A не поддерживает переназначение клавиш.';
    return '';
  }
  function refresh(){
    if(state.view!=='remap'||!document.getElementById('remapKeyboard'))return;
    const note=document.getElementById('kdRemapStatus');if(note){note.textContent=status();note.hidden=!note.textContent;}
    const apply=document.getElementById('kdRemapApply'),reset=document.getElementById('kdRemapReset');
    if(apply)apply.disabled=!ready()||!dirty();if(reset)reset.disabled=!ready();
    for(const node of document.querySelectorAll('#remapKeyboard .key')){
      const slot=Number(node.dataset.sourceSlot),immutable=fixed.has(slot),code=draft?.[slot];
      node.disabled=immutable||!supported()||!!work;node.classList.toggle('remap-fixed',immutable);
      node.classList.toggle('remap-changed',!immutable&&target(code)&&code!==defaults[slot]);
      const badge=node.querySelector('.remap-assigned');if(badge)badge.textContent=immutable?'Fn':target(code)?codeName(code):'—';
      node.title=node.dataset.sourceLabel+(immutable?' · физическая Fn сохраняется':target(code)?' → '+codeName(code):' · назначение не прочитано');
      if(slot===kdTopSlot){
        node.disabled=!connected||busy||!!work;
        paintKdTop(node);
        if(state.kdTopKey!=='print')node.classList.remove('remap-changed');
      }
    }
  }
  function read(){
    if(!readOnEntry||!connected||busy||work||state.view!=='remap'||!document.getElementById('remapKeyboard'))return;
    readOnEntry=false;
    send('read');
  }
  function send(operation,map){
    if(operation==='write')map=writable(map);
    if(operation==='write'&&(!ready()||!valid(map)))return;
    if(operation==='read'&&(!connected||busy||work))return;
    if(nextId===0x7fffffff){message='Перезапустите ПО для новой операции KD87A.';refresh();return;}
    const request={command:operation==='write'?'kdKeyRemapWrite':'kdKeyRemapRead',requestId:++nextId,connection};
    if(operation==='write'){request.epoch=actual.Epoch;request.revision=actual.Revision;request.map=map.slice();}
    work={...request,operation};message='';refresh();
    try{window.chrome.webview.postMessage(request);}catch(error){work=null;message=error.message;refresh();}
  }
  function accept(envelope){
    if(!envelope||!Number.isInteger(envelope.requestId)||!Number.isInteger(envelope.connection)||envelope.connection<0||
      envelope.connection>0&&envelope.connection<connection)return;
    const job=work&&envelope.requestId===work.requestId?work:null;
    if(!job)return;
    if(envelope.connection>0&&connection!==envelope.connection){connection=envelope.connection;actual=null;draft=null;window.__medvedNumInput.closeFor('KD');}
    const next=envelope.state;
    if(next){
      if(typeof next.Supported!=='boolean'||next.Supported&&(!/^[0-9a-f]{16}:[0-9a-f]{8}$/.test(next.Epoch||'')||
        !Number.isInteger(next.Revision)||next.Revision<1||next.Revision>0xffffffff||!valid(next.Map,next.ExtendedTargets===true)||!same(next.DefaultMap,defaults))){
        if(!envelope.pending)work=null;actual=null;message='KD87A вернула неподтверждённые назначения.';refresh();return;
      }
      if(!envelope.pending){
        if(actual?.Supported&&next.Supported&&actual.Epoch===next.Epoch&&next.Revision<actual.Revision){work=null;message='Назначения KD87A изменились во время проверки.';refresh();return;}
        const capabilitiesChanged=(actual?.ExtendedTargets===true)!==(next.ExtendedTargets===true);
        const changed=!actual?.Supported||capabilitiesChanged||actual.Epoch!==next.Epoch||!same(actual.Map,next.Map);
        if(changed)window.__medvedNumInput.closeFor('KD');
        actual=next.Supported?{...next,Map:next.Map.slice(),DefaultMap:next.DefaultMap.slice()}:{...next};
        if(next.Supported&&(!draft||changed||job.operation==='write'&&envelope.ok))draft=next.Map.slice();
        if(!next.Supported)draft=null;
      }
    }
    if(!envelope.pending){
      work=null;
      if(!envelope.ok){actual=null;message=envelope.error||'KD87A не подтвердила назначения.';}
      else if(job.operation==='write')message=actual?.Supported&&same(actual.Map,job.map)?'':'Сохранение назначений KD87A не подтверждено.';
      else message='';
    }
    refresh();
  }
  function open(slot,node){
    if(!ready()||fixed.has(slot)||!valid(draft))return;
    window.__medvedNumInput.choose('KD','Назначение для KD87A: '+node.dataset.sourceLabel,draft[slot],code=>{
      if(!ready()||!target(code))return;draft[slot]=code;message='';refresh();node.focus();
    },actual.ExtendedTargets,'Выберите клавишу на схеме. Для сохранения в KD87A нажмите «Применить». Физическая Fn и системные сочетания сохраняются.');
  }
  function render(host){
    const source=document.getElementById('keyboard').cloneNode(true);source.id='remapKeyboard';source.className='keyboard kd-remap-source';source.removeAttribute('style');
    source.querySelectorAll('canvas,.gpu-preview-surface').forEach(node=>node.remove());
    const lcd=source.querySelector('.lcd');if(lcd){lcd.disabled=true;lcd.tabIndex=-1;}
    source.querySelectorAll('.key').forEach(node=>{
      const key=medvedFnKey(node.dataset.uid),slot=key?.slot;
      if(!Number.isInteger(slot)){node.remove();return;}
      const label=slot===kdTopSlot?'PrtSc':keyLabelFromEl(node);
      node.className=[...node.classList].filter(name=>/^(key|u\d+|space|volume-wheel|backspace|backslash|enter-wide|shift-right|navkey)$/.test(name)).join(' ');
      node.removeAttribute('style');
      for(const attr of [...node.attributes])if(attr.name.startsWith('data-'))node.removeAttribute(attr.name);
      node.dataset.sourceSlot=slot;node.dataset.sourceLabel=label;node.tabIndex=0;
      const badge=document.createElement('span');badge.className='remap-assigned';node.appendChild(badge);
      const activate=()=>slot===kdTopSlot?chooseKdTop(node,()=>open(slot,node)):open(slot,node);
      node.onclick=activate;node.onkeydown=event=>{if(event.key==='Enter'||event.key===' '){event.preventDefault();activate();}};
    });
    source.querySelectorAll('[id]').forEach(node=>node.removeAttribute('id'));
    host.appendChild(source);
    document.getElementById('kdRemapApply').onclick=()=>send('write',draft);
    document.getElementById('kdRemapReset').onclick=()=>send('write',defaults);
    readOnEntry=true;refresh();read();
  }
  document.addEventListener('kd-top-changed',refresh);
  function presence(value,maintenance){
    connected=!!value;busy=!!maintenance;
    if(!connected){actual=null;draft=work=null;readOnEntry=false;window.__medvedNumInput.closeFor('KD');}
    refresh();read();
  }
  const api={render,accept,presence,get pending(){return !!work;}};
  window.__medvedKdRemap=api;window.__nativeKdKeyRemapState=accept;return api;
})();
