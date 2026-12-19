(() => {
  'use strict';
  if(window.medvedModules?.keyboard===false)return;
  const base=Object.freeze({brightness:100,red:100,green:100,blue:100});
  const slotNames=['I','II','III'];
  const fields=[['brightness','Яркость'],['red','Красный'],['green','Зелёный'],['blue','Синий']];
  const sampleLabels=['Красный','Оранжевый','Салатовый','Бирюзовый','Синий','Фиолетовый','Розовый'];
  // Use the editor's original HEX, before either device's calibration gain.
  function calibrationSamples(slot){
    const colors=new Map(medvedLightingPalette.map((hex,i)=>[hex,sampleLabels[i]||hex]));
    const targets=window.__rgbEditTargets?.()||[];
    const selected=activeScopeUids()[0]?.split(':')[0]||targets[0];
    const current={};
    for(const device of ['KD','NUM']){
      if(!deviceModel(device))continue;
      const snapshot=window.__desktop?.calibrationDraft?.(device,slot);
      if(!snapshot)continue;
      const cfg=snapshot.keyLighting?.[device]||(device==='NUM'&&snapshot.keyLighting?.['NUM:0'])||snapshot;
      const hex=(device===selected&&slot===state.profile-1?getActiveColor():
        cfg.effect==='Статичный'?cfg.color:cfg.effectColors?.[0])?.toLowerCase();
      if(!/^#[0-9a-f]{6}$/.test(hex))continue;
      current[device]=Number.parseInt(hex.slice(1),16);
      if(medvedLightingPalette.includes(hex))continue;
      const name=colors.has(hex)?'KD87A и NumPad':device==='KD'?'KD87A':'NumPad';
      colors.set(hex,'Пользовательский цвет '+name+' · '+hex);
    }
    return {samples:Array.from(colors,([hex,label])=>[label,Number.parseInt(hex.slice(1),16)]),current};
  }
  const profiles=window.__initialNumCalibrations||{};
  const kdProfiles=window.__initialKdCalibrations||{};
  const offered=new Set(),pending=new Map();
  let model=null,kdModel=null,busy=false,dialog=null,timer=0,sequence=0;
  const deviceModel=device=>device==='KD'?kdModel:model;
  const links={KD:'',NUM:''};
  let checkingKd=false,checkingNum=false;
  const linkOf=info=>typeof info?.generation==='string'?info.generation:'';
  const unavailable=()=>checkingKd||checkingNum||!!(model&&!links.NUM||kdModel&&!links.KD);
  const bank=device=>device==='KD'?kdProfiles:profiles;
  const lastSlots={KD:null,NUM:null};
  function activeSlot(device){
    const slot=window.__desktop?.calibrationSlot?.(device);
    return Number.isInteger(slot)&&slot>=0&&slot<slotNames.length?slot:0;
  }
  // Only the card follows a temporary pair. Keep the saved slot for Windows gains.
  let displayedNumSlot=null;
  function numCardSlot(){
    const slot=window.__desktop?.pairedCalibrationSlot;
    return Number.isInteger(slot)&&slot>=0&&slot<slotNames.length?slot:activeSlot('NUM');
  }
  function refreshPairSlot(){
    if(model&&displayedNumSlot!==numCardSlot())updateSetting();
  }
  function levels(device,slot=activeSlot(device)){
    const saved=bank(device)[deviceModel(device)];
    return saved&&!saved.invalid?saved.profiles?.[slot]||base:base;
  }

  // Pending is keyed by device and hardware revision. A missing peripheral
  // must not hold up calibration of a connected one.
  const initial=window.__initialLightingPending||{};
  const released={KD:null,NUM:null};
  let resetting=null,waiting=null;
  const validTarget=(device,key)=>(device==='KD'||device==='NUM')&&(key==='GAM'||key==='GMS');
  const sameTarget=(item,device,key)=>item?.device===device&&item.key===key;
  function wantsInitial(device){
    const key=deviceModel(device);
    if(key)return !!initial[device]?.[key]&&released[device]!==key;
    const present=device==='KD'?state.kd:state.num;
    return present&&!released[device]&&!!(initial[device]?.GAM||initial[device]?.GMS);
  }
  const preparing=()=>!!resetting||wantsInitial('KD')||wantsInitial('NUM');
  function initialPresence(kd,num){
    if(!kd)released.KD=null;
    if(!num)released.NUM=null;
    if(waiting&&!(waiting.device==='KD'?kd:num))notifyInitialReady();
    updateSetting();offer();
  }
  const initialReadyNow=()=>!dialog&&!resetting&&!pending.size&&
    !document.querySelector('dialog[open]')&&!!window.__desktop?.initialLightingReady;
  function notifyInitialReady(){
    waiting=null;
    window.chrome?.webview?.postMessage({command:'initialLightingReady'});
  }
  function initialReady(){
    if(waiting&&initialReadyNow())notifyInitialReady();
  }
  window.__initialLightingBegin=(device,key)=>{
    if(!validTarget(device,key)||!window.__desktop?.canSaveData)return null;
    if(sameTarget(resetting,device,key))return true;
    (initial[device]||={})[key]=true;
    released[device]=null;
    clearTimeout(timer);timer=0;
    if(!initialReadyNow()){waiting={device,key};dialog?.devicesChanged();updateSetting();return false;}
    if(sameTarget(waiting,device,key))waiting=null;
    resetting={device,key};updateSetting();window.__desktop.initialLightingStateChanged();
    return true;
  };
  function completeInitial(device,key,confirmed){
    if(!validTarget(device,key))return false;
    if(confirmed){
      if((!deviceModel(device)||deviceModel(device)===key)&&!window.__desktop.keepInitialLighting(device,key))
        window.__desktop.restoreInitialLighting(device);
      // A neutral reset is not the user's decision to calibrate or skip.
      delete bank(device)[key];
      if(initial[device])delete initial[device][key];
      if(device==='NUM')offered.delete(key);
    }else released[device]=key;
    if(sameTarget(resetting,device,key))resetting=null;
    if(sameTarget(waiting,device,key))waiting=null;
    updateSetting();window.__desktop.initialLightingStateChanged();dialog?.devicesChanged();initialReady();offer();
    return true;
  }
  window.__initialLightingDone=(device,key)=>completeInitial(device,key,true);
  window.__initialLightingKeep=(device,key)=>{
    if(!validTarget(device,key))return false;
    if(initial[device])delete initial[device][key];
    return completeInitial(device,key,false);
  };
  window.__initialLightingRelease=(device,key)=>completeInitial(device,key,false);
  const scale=(value,gain,max)=>Math.min(max,Math.max(0,Math.round(value*gain/100)));
  const confirmed=info=>info?.modelDetected && info.connectionPhase==='user' &&
    !info.connectionChecking && (info.model==='GAM'||info.model==='GMS')?info.model:null;
  function changed(device,previous,initial=false){
    document.dispatchEvent(new CustomEvent(device==='KD'?'kd-calibration-changed':'num-calibration-changed',
      {detail:{model:deviceModel(device),previous,current:levels(device),initial}}));
  }
  function syncSlots(){
    const updates=[];
    for(const device of ['KD','NUM']){
      if(!deviceModel(device))continue;
      const previous=lastSlots[device],slot=activeSlot(device);
      if(previous===slot)continue;
      lastSlots[device]=slot;
      if(previous!==null)updates.push([device,levels(device,previous)]);
    }
    if(!updates.length){refreshPairSlot();return;}
    // Both slots must be current before a listener can refresh the settings again.
    updateSetting();
    for(const [device,previous] of updates)changed(device,previous);
  }
  function updateSetting(){
    displayedNumSlot=model?numCardSlot():null;
    const row=document.getElementById('numCalibrationSetting');
    if(!row)return;
    const connected=!!(model||kdModel);
    for(const device of ['KD','NUM']){
      const key=deviceModel(device),line=row.querySelector('[data-levels="'+device+'"]');
      line.hidden=!key;
      if(!key)continue;
      const slot=device==='NUM'?displayedNumSlot:activeSlot(device),values=levels(device,slot);
      line.querySelector('strong').textContent=(device==='KD'?'KD87A':'NumPad')+' · '+key+' · Профиль '+slotNames[slot];
      for(const [name] of fields)line.querySelector('[data-level="'+name+'"]').textContent=values[name]+' %';
    }
    row.querySelector('p').textContent=!connected?'Подключите KD87A или NumPad для настройки.':
      kdProfiles[kdModel]?.invalid||profiles[model]?.invalid?'Проверьте сохранённую калибровку.':'Яркость и цвет подсветки';
    row.querySelector('button').disabled=busy||!connected||preparing()||unavailable()||!!pending.size;
  }
  function mount(grid){
    if(!grid||document.getElementById('numCalibrationSetting'))return;
    const row=document.createElement('section');
    row.id='numCalibrationSetting';row.className='card';
    row.innerHTML=`
      <header>
        <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" aria-hidden="true">
          <rect x="3.5" y="2" width="17" height="20" rx="3"/>
          <path d="M7.5 7h1m3 0h1m3 0h1m-9 5h1m3 0h1m3 0h1m-9 5h5m3 0h1"/>
        </svg>
        <h3>Калибровка подсветки</h3>
      </header>
      <p class="hint"></p>
      ${['KD','NUM'].map(device=>`<div class="num-cal-levels" data-levels="${device}"><strong></strong>${fields.map(([name,label])=>`<span title="${label}"><i aria-hidden="true"></i><span class="num-cal-caption">${label}</span><b data-level="${name}"></b></span>`).join('')}</div>`).join('')}
      <button type="button" class="btn" aria-haspopup="dialog">Настроить калибровку</button>`;
    row.querySelector('button').onclick=()=>openEditor(false);
    grid.appendChild(row);
    updateSetting();
  }
  function offer(){
    if(!model || busy || dialog || pending.size || unavailable() || preparing() || profiles[model] || offered.has(model) || document.hidden ||
       !window.chrome?.webview || timer)return;
    timer=setTimeout(()=>{
      timer=0;
      if(model && !busy && !dialog && !preparing() && !profiles[model] && !offered.has(model) &&
         !document.hidden && !document.querySelector('dialog[open]'))openEditor(true);
    },750);
  }
  function observe(info,kdBusy){
    const previous=model;
    checkingNum=!!info?.connectionChecking;
    model=confirmed(info);
    links.NUM=model?linkOf(info):'';
    busy=!!(kdBusy||info?.busy);
    // Opening and releasing LampArray can briefly mark both devices busy.
    dialog?.devicesChanged();
    if(model!==previous){
      clearTimeout(timer);timer=0;
      lastSlots.NUM=model?activeSlot('NUM'):null;
      if(model)changed('NUM',base,true);
    }
    updateSetting();initialReady();offer();
  }
  function observeKd(info){
    checkingKd=!!info?.checking;
    if(checkingKd){dialog?.devicesChanged();updateSetting();return;}
    const current=info?.calibrationModel;
    const next=current==='GAM'||current==='GMS'?current:null;
    links.KD=next?linkOf(info):'';
    if(next===kdModel){dialog?.devicesChanged();updateSetting();initialReady();offer();return;}
    kdModel=next;
    lastSlots.KD=next?activeSlot('KD'):null;
    dialog?.devicesChanged();
    if(next)changed('KD',base,true);
    updateSetting();initialReady();offer();
  }
  function send(device,key,action,params={}){
    const id=++sequence;
    return new Promise(resolve=>{
      const other=device==='KD'?'NUM':'KD',referenceModel=deviceModel(other);
      const generation=links[device],referenceGeneration=referenceModel?links[other]:'';
      pending.set(id,{resolve,device,key});
      try{window.chrome.webview.postMessage({command:'numCalibration',device,action,model:key,id,...params,generation,referenceModel,referenceGeneration});}
      catch(e){pending.delete(id);resolve({error:'Нет связи с Центром управления.'});}
    });
  }
  window.chrome?.webview?.addEventListener('message',event=>{
    const data=event.data;
    if(data?.kind==='numCalibrationStop'){dialog?.externalStop(data.error);return;}
    if(data?.kind!=='numCalibration' || !pending.has(data.id))return;
    const {resolve,device:expected,key}=pending.get(data.id);pending.delete(data.id);
    if(data.device!==expected||data.model!==key){
      resolve({error:'Ответ относится к другой ревизии устройства.'});updateSetting();initialReady();offer();return;
    }
    if(data.saved){
      const device=data.device==='KD'?'KD':'NUM',store=bank(device);
      const previous=levels(device);
      store[data.model]=data.saved;
      updateSetting();
      const current=levels(device);
      if(deviceModel(device)===data.model && fields.some(([key])=>previous[key]!==current[key]))changed(device,previous);
    }
    resolve(data);if(!dialog){updateSetting();initialReady();offer();}
  });
  function openEditor(automatic){
    if(!(model||kdModel)||dialog||busy||pending.size||unavailable()||preparing()||document.hidden)return;
    let device=automatic||!kdModel?'NUM':'KD',key=deviceModel(device);
    // The dialog compares both devices in one slot without changing either active profile.
    let slot=activeSlot(device);
    const drafts=new Map(),node=document.createElement('dialog');
    const pinned={KD:kdModel,NUM:model};
    function editDevice(target){
      const revision=pinned[target];
      if(drafts.get(target)?.revision!==revision)
        drafts.set(target,{revision,values:slotNames.map((_,i)=>({...levels(target,i)})),modified:new Set()});
      return drafts.get(target).values[slot];
    }
    const referenceValues=target=>drafts.get(target)?.values[slot]||levels(target,slot);
    let draft=editDevice(device);
    const firstOffer=device==='NUM'&&!profiles[key]&&!offered.has(key);
    const find=selector=>node.querySelector(selector);
    let referenceColor=null;
    const chosenColors=[];
    let color,active=false,sending=false,dirty=false,repaint=0,saving=false,generation=0;
    node.id='numCalibrationDialog';node.setAttribute('aria-labelledby','numCalibrationTitle');
    node.innerHTML=`
      <header><h2 id="numCalibrationTitle">Калибровка подсветки</h2><b data-revision></b></header>
      <div class="num-cal-picker">
        <div class="num-cal-devices" role="group" aria-label="Устройство">
          <button type="button" class="btn" data-device="KD">KD87A</button>
          <button type="button" class="btn" data-device="NUM">NumPad</button>
        </div>
        <div class="num-cal-profiles" role="group" aria-label="Профиль для калибровки">
          <span>Профиль</span>
          ${slotNames.map((label,i)=>`<button type="button" class="btn" data-cal-slot="${i}">${label}</button>`).join('')}
        </div>
      </div>
      ${firstOffer?`<p class="num-cal-wait" role="note">
        <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" aria-hidden="true">
          <circle cx="12" cy="12" r="9"/><path d="M12 6.5V12l3.5 2"/>
        </svg>
        <span><strong>Подождите до 30 секунд, пока загрузится клавиатура.</strong>
        В это время цвета могут применяться с задержкой.</span>
      </p>`:''}
      <p data-instruction></p>
      <div class="num-cal-comparison">
        <div><i data-reference></i><span data-left></span></div>
        <div><i data-output></i><span data-right></span></div>
      </div>
      <p style="font-variant-numeric:tabular-nums"><span data-rgb-source></span><br><span data-rgb-output></span></p>
      <div class="num-cal-samples" role="group" aria-label="Цвет для сравнения"></div>
      <div class="num-cal-gains">
        ${fields.map(([name,label])=>`<label class="num-cal-${name}"><span>${label}</span>
          <input type="range" min="0" max="200" step="1" value="${draft[name]}" data-value="${name}" aria-label="${label}">
          <output></output></label>`).join('')}
      </div>
      <p role="status" aria-live="polite">Выберите цвет или передвиньте ползунок для сравнения на устройствах.</p>
      <p class="num-cal-limit">Для цветов, которые выбирает само устройство или Windows, доступна только поправка яркости.</p>
      <footer>
        <button type="button" class="btn" data-reset>Сбросить</button>
        <button type="button" class="btn" data-cancel>${automatic?'Пропустить':'Отмена'}</button>
        <button type="button" class="btn" data-save>Сохранить</button>
      </footer>`;
    const status=find('[role=status]');
    // The delay is advisory. Only an acknowledged preview can indicate readiness.
    const notice=firstOffer?find('.num-cal-wait'):null;
    let noticeTimer=0;
    function hideNotice(){
      if(notice)notice.hidden=true;
      clearTimeout(noticeTimer);noticeTimer=0;
    }
    if(notice)noticeTimer=setTimeout(hideNotice,30000);
    const inputs=[...node.querySelectorAll('input')],slots=[...node.querySelectorAll('[data-cal-slot]')];
    const palette=find('.num-cal-samples');
    function loadSamples(){
      const {samples,current:editorColors}=calibrationSamples(slot);
      color=samples.some(([,value])=>value===chosenColors[slot])?chosenColors[slot]:editorColors[device]??samples[1][1];
      chosenColors[slot]=color;
      palette.innerHTML=samples.map(([label,value])=>
        `<button type="button" title="${label}" aria-label="${label}" data-sample="${value}" style="--sample:#${value.toString(16).padStart(6,'0')}"></button>`).join('');
    }
    const current=()=>dialog?.node===node;
    const tab=target=>find('[data-device="'+target+'"]');
    const composition=()=>JSON.stringify([kdModel,links.KD,model,links.NUM]);
    let pair=composition(),releasing=null,leaving=false,paused=false;
    function reason(){
      if(unavailable())return 'Дождитесь определения ревизии устройства.';
      for(const target of ['KD','NUM']){
        if(pinned[target]&&deviceModel(target)!==pinned[target])
          return 'Подключите '+(target==='KD'?'KD87A':'NumPad')+' '+pinned[target]+'. Черновик остался в этом окне.';
      }
      if(resetting||wantsInitial(device))return 'Дождитесь завершения начальной настройки подсветки.';
      return '';
    }
    function devicesChanged(){
      if(!current()||leaving)return;
      const next=composition();
      if(pair!==next){
        pair=next;
        // A preview owns a fixed set of channels. Wait for the old owner to
        // release them, even if a replacement has the same revision.
        if(!saving&&(active||dirty)){
          stop();
          dirty=!document.hidden;
        }
      }
      for(const target of ['KD','NUM']){
        if(!pinned[target]&&!wantsInitial(target))pinned[target]=deviceModel(target);
      }
      const problem=reason();
      if(!saving&&preparing()&&(active||dirty))stop();
      const blocked=!!(saving||releasing||problem);
      node.querySelectorAll('button,input').forEach(control=>control.disabled=blocked);
      find('[data-cancel]').disabled=saving;
      for(const target of ['KD','NUM']){
        tab(target).disabled=blocked||!deviceModel(target)||wantsInitial(target);
        tab(target).setAttribute('aria-pressed',String(target===device));
      }
      paint();
      if(saving)return;
      if(problem||releasing||preparing()){
        paused=true;
        status.textContent=problem||(releasing?'Восстанавливаем подсветку…':'Сохраните изменения и закройте окно для начальной настройки второго устройства.');
        return;
      }
      if(paused){paused=false;status.textContent='Выберите цвет или передвиньте ползунок для сравнения.';}
      if(dirty&&!sending&&!repaint&&!busy&&!document.hidden)preview();
    }
    function paint(){
      const kd=device==='KD';
      find('[data-revision]').textContent=key;
      slots.forEach((button,i)=>{
        const modified=drafts.get(device).modified.has(i);
        button.setAttribute('aria-pressed',String(i===slot));
        button.toggleAttribute('data-modified',modified);
        button.setAttribute('aria-label','Профиль '+slotNames[i]+(modified?', есть изменения':''));
      });
      find('[data-reset]').textContent='Сбросить профиль '+slotNames[slot];
      find('[data-instruction]').textContent=kd?
        'Обычные эффекты сохраняются в памяти KD87A.':
        'Обычные эффекты сохраняются в памяти NumPad и работают отдельно от KD87A.';
      find('[data-left]').textContent=referenceColor==null?'Образец':kd?'NumPad':'KD87A';
      find('[data-right]').textContent=kd?'KD87A':'NumPad';
      const rgb=[color>>16,(color>>8)&255,color&255];
      const corrected=rgb.map((v,i)=>Math.min(255,Math.round(v*draft[fields[i+1][0]]*draft.brightness/10000)));
      const channels=values=>values.map((v,i)=>'RGB'[i]+' '+v+(v===255?' (предел)':v===0?' (ноль)':'')).join(' · ');
      find('[data-rgb-source]').textContent='Проба (0–255) · '+channels(rgb);
      find('[data-rgb-output]').textContent='С поправкой · '+channels(corrected);
      find('[data-reference]').style.backgroundColor='#'+(referenceColor??color).toString(16).padStart(6,'0');
      find('[data-output]').style.backgroundColor='rgb('+corrected.join(',')+')';
      palette.querySelectorAll('[data-sample]').forEach(b=>b.setAttribute('aria-pressed',String(Number(b.dataset.sample)===color)));
      inputs.forEach(input=>{
        const value=draft[input.dataset.value];
        input.value=value;
        input.setAttribute('aria-valuetext',value+' %');
        input.nextElementSibling.textContent=value+' %';
      });
    }
    function interrupted(message){
      ++generation;
      active=dirty=false;
      referenceColor=null;
      if(current())paint();
      clearTimeout(repaint);repaint=0;
      status.textContent=message||'';
    }
    function stop(){
      const owned=active;
      interrupted('');
      if(!owned)return releasing;
      const wait=releasing=send(device,key,'stop');
      wait.then(result=>{
        if(releasing!==wait)return;
        releasing=null;
        if(!current()||saving||leaving)return;
        if(result.error)dirty=false;
        devicesChanged();
        if(result.error)status.textContent=result.error;
      });
      return wait;
    }
    function externalStop(message){
      if(!current()||leaving||saving||releasing)return;
      stop();
      status.textContent=message||'Предпросмотр остановлен.';
    }
    function dismiss(){
      if(!current()||leaving)return;
      leaving=true;hideNotice();lock(true);
      const release=stop();
      dialog=null;node.close();node.remove();
      // The window can close immediately. The pending map still gates both
      // a new editor and initialLightingReady until all replies arrive.
      updateSetting();initialReady();offer();
      release?.then(result=>{
        const hint=document.getElementById('numCalibrationSetting')?.querySelector('p');
        if(result.error&&hint&&!dialog)hint.textContent=result.error;
      });
    }
    async function preview(){
      repaint=0;
      if(!current()||saving||leaving||document.hidden||sending||!dirty||releasing||reason()||preparing()||(!active&&busy))return;
      const issued=generation;
      if(!active)status.textContent='Подключаем подсветку для сравнения…';
      sending=active=true;dirty=false;
      const other=device==='KD'?'NUM':'KD';
      const referenceModel=deviceModel(other);
      const reference=referenceModel?referenceValues(other):undefined;
      const result=await send(device,key,'preview',{...draft,profile:slot,color,...(reference?{reference}:{})});
      sending=false;
      if(!current()||saving)return;
      if(issued!==generation){devicesChanged();return;}
      if(result.error){stop();status.textContent=result.error;return;}
      hideNotice();
      if(dirty){preview();return;}
      referenceColor=referenceModel&&Number.isInteger(result.referenceColor)?result.referenceColor:null;
      paint();
      status.textContent=device==='KD'?(referenceColor==null?'Ползунки меняют подсветку KD87A.':
        'NumPad показывает образец. Ползунки меняют подсветку KD87A.'):
        (referenceColor!=null?'KD87A показывает образец. Ползунки меняют подсветку NumPad.':'Ползунки меняют подсветку NumPad.');
    }
    function lock(value){
      saving=value;
      node.querySelectorAll('button,input').forEach(control=>control.disabled=value);
      if(!value)devicesChanged();
    }
    async function switchDevice(target){
      if(saving||!current()||target===device||!deviceModel(target)||reason()||releasing||wantsInitial(target))return;
      const before=pair;
      lock(true);
      // When both displays already have the sample, changing sliders needs
      // no teardown of the LampArray channels or return to ordinary lighting.
      const reuse=active&&!sending&&!dirty&&!!model&&!!kdModel&&referenceColor!=null;
      const stopped=reuse?null:await stop();
      if(!current())return;
      if(stopped?.error||before!==pair||reason()||wantsInitial(target)||!deviceModel(target)){
        lock(false);status.textContent=stopped?.error||'Устройство отключено.';return;
      }
      referenceColor=null;
      device=target;key=deviceModel(device);draft=editDevice(device);
      loadSamples();
      lock(false);
      status.textContent=bank(device)[key]?.invalid?'Сохраните параметры заново.':
        'Выберите цвет или передвиньте ползунок для сравнения на устройстве.';
      if(reuse || target==='KD' && model)edit(true);
    }
    for(const target of ['KD','NUM'])tab(target).onclick=()=>switchDevice(target);
    slots.forEach((button,i)=>button.onclick=()=>{
      if(saving||!current()||slot===i)return;
      // Disregard a reply for the previous slot while keeping a single preview in flight.
      ++generation;
      slot=i;referenceColor=null;draft=editDevice(device);
      loadSamples();
      if(active||dirty)edit(true);
      else paint();
    });
    function edit(immediate=false){
      if(saving||!current())return;
      referenceColor=null;paint();dirty=true;
      if(sending)return;
      // Do not debounce continuous input. Send the latest slider position
      // throughout the drag, keeping at most one frame awaiting a reply.
      if(immediate){clearTimeout(repaint);preview();}
      else if(!repaint)repaint=setTimeout(preview,16);
    }
    async function finish(action){
      if(saving||!current())return;
      if(releasing||reason()){
        if(action==='skip')dismiss();
        else devicesChanged();
        return;
      }
      const before=pair;
      lock(true);dirty=false;clearTimeout(repaint);repaint=0;
      const notices=[];
      if(action==='save')status.textContent='Сохранение калибровки…';
      const targets=action==='skip'?['NUM']:[device,device==='KD'?'NUM':'KD'].filter(target=>
        drafts.get(target)?.modified.size || (automatic&&target==='NUM'));
      // A first confirmation can accept neutral gains without moving a slider.
      if(!targets.length)targets.push(device);
      for(const target of targets){
        const entry=drafts.get(target);
        if(before!==pair||reason()||wantsInitial(target)||!entry||deviceModel(target)!==entry.revision){
          lock(false);status.textContent='Устройство отключено. Проверьте подключение.';return;
        }
        const params=action==='skip'?{}:{profiles:entry.values.map((values,i)=>entry.modified.has(i)?values:null)};
        const result=await send(target,entry.revision,action,params);
        if(!current())return;
        active=false;
        if(result.error){
          lock(false);interrupted(result.error);return;
        }
        if(before!==pair||reason()){
          lock(false);interrupted('Подключение изменилось. Проверьте устройства и сохранённые параметры.');return;
        }
        if(result.notice)notices.push(result.notice);
        entry.modified.clear();
      }
      if(notices.length){
        lock(false);
        interrupted(notices.join(' '));
        find('[data-cancel]').textContent='Закрыть';
        find('[data-cancel]').onclick=()=>dismiss();
        return;
      }
      dismiss();
    }
    palette.onclick=e=>{
      const sample=e.target.closest('[data-sample]');
      if(!sample||saving)return;
      color=chosenColors[slot]=Number(sample.dataset.sample);edit(true);
    };
    inputs.forEach(input=>input.oninput=()=>{draft[input.dataset.value]=Number(input.value);drafts.get(device).modified.add(slot);edit();});
    find('[data-reset]').onclick=()=>{Object.assign(draft,base);drafts.get(device).modified.add(slot);edit(true);};
    find('[data-cancel]').onclick=()=>automatic?finish('skip'):dismiss();
    find('[data-save]').onclick=()=>finish('save');
    node.oncancel=e=>{e.preventDefault();if(!saving)dismiss();};
    node.onclose=dismiss;
    node.onclick=e=>{
      if(e.target!==node||saving)return;
      const r=node.getBoundingClientRect();
      if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)dismiss();
    };
    if(bank(device)[key]?.invalid)status.textContent='Калибровку не удалось прочитать. Сохраните параметры заново.';
    dialog={node,devicesChanged,dismiss,stop,externalStop};
    loadSamples();
    document.body.appendChild(node);devicesChanged();node.showModal();
    if(device==='NUM')offered.add(key);
    else if(model && !bank(device)[key]?.invalid)edit(true);
  }
  document.addEventListener('visibilitychange',()=>{if(document.hidden)dialog?.stop();else offer();});
  document.addEventListener('close',()=>{initialReady();offer();},true);
  window.addEventListener('focus',offer);
  window.__numCalibration={
    observe,observeKd,mount,syncSlots,refreshPairSlot,initialReady,initialPresence,get initialBusy(){return !!resetting;},
    get model(){return model;},get kdModel(){return kdModel;},
    kdScale(value,channel){return scale(value,levels('KD')[fields[channel+1][0]],255);},
    kdBrightness(value){return scale(value,levels('KD').brightness,100);},
    scale(value,channel){return scale(value,levels('NUM')[fields[channel+1][0]],255);},
    brightness(value){return scale(value,levels('NUM').brightness,100);}
  };
})();
