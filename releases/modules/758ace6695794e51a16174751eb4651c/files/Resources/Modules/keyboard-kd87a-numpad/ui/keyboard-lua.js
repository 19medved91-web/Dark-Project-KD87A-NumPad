// The three script slots follow the active keyboard profile. Selecting a slot
// in this editor never sends a profile-selection or programming command to USB.
window.medvedKeyboardLua=(()=>{
  'use strict';
  if(window.medvedModules?.keyboard===false)return;
  const bridge=window.chrome?.webview, roman=['','I','II','III'];
  const slots=Array.from({length:4},()=>({source:'',enabled:false,savedEnabled:false,draft:null,
    revision:0,dirty:false,log:[],error:'',notice:'',failed:false}));
  const sections=[['macros','Макросы'],['script','Сценарии Lua'],['help','Справка']];
  let section='macros',current=state.profile,selected=current,running=false,loaded=false,loading=false;
  let frame=null,editor=null,guide=null,grid=null,request=null,serial=0,inputFocus=false,readError='';
  let positions=null;
  const send=(action,extra={})=>{
    if(!bridge)throw Error('Нет связи с Центром управления.');
    bridge.postMessage({command:'keyboardLua',action,...extra});
  };
  const find=s=>frame.querySelector(s);
  function notify(slot,text,failed=false){
    slot.notice=text;slot.failed=failed;
    if(slot===slots[selected])paint();
  }
  function changed(toggle=false){
    const slot=slots[selected];
    // Every edit invalidates pending results. Only repaint when the toolbar changes.
    slot.revision++;
    if(!toggle&&slot.dirty&&!slot.notice&&!slot.failed)return;
    slot.dirty=true;notify(slot,'');
  }
  function detach(){
    if(editor){
      slots[selected].draft=editor.getDraft();
      editor.destroy();editor=null;
    }
    if(guide){guide.destroy();guide=null;}
  }
  function updateFocus(){
    const active=!!(frame?.isConnected && section!=='macros' && document.hasFocus() &&
      document.activeElement?.matches('textarea,input,[contenteditable=true]'));
    if(inputFocus!==active){
      inputFocus=active;
      if(bridge)send('editing',{active});
    }
  }
  function leave(){
    detach();frame=null;grid=null;section='macros';selected=current;updateFocus();
  }
  function load(){
    if(loading||loaded)return;
    loading=true;readError='';
    try{send('read');}catch(e){loading=false;readError=e.message;}
  }
  function paintLog(){
    if(!frame||section!=='script'||!loaded)return;
    const log=slots[selected].log,out=find('.kl-log pre');
    find('.kl-count').textContent=log.length?' ('+log.length+')':'';
    find('.kl-clear').disabled=!log.length;
    if(!out.parentElement.open)return;
    const end=out.scrollTop+out.clientHeight>=out.scrollHeight-4;
    out.textContent=log.join('\n')||'Журнал пуст.';
    if(end)out.scrollTop=out.scrollHeight;
  }
  function paint(){
    if(!frame)return;
    const slot=slots[selected],live=current===selected;
    for(const button of frame.querySelectorAll('[data-kl-tab]')){
      const active=button.dataset.klTab===section;
      button.classList.toggle('active',active);
      button.setAttribute('aria-pressed',String(active));
      button.disabled=state.macroRecording && !active;
    }
    find('.kl-profiles').hidden=section==='macros';
    for(const button of frame.querySelectorAll('[data-kl-profile]')){
      const n=+button.dataset.klProfile;
      button.setAttribute('aria-pressed',String(n===selected));
      button.classList.toggle('active',n===selected);
      button.classList.toggle('kl-dirty',slots[n].dirty);
      button.title='Профиль '+roman[n]+(n===current?' · активен':'')+(slots[n].dirty?' · есть изменения':'');
    }
    find('.kl-live').textContent='Активен '+roman[current];
    find('.kl-loading').hidden=section==='macros'||loaded;
    find('.kl-loading span').textContent=readError||'Чтение сценариев…';
    find('.kl-retry').hidden=!readError;
    find('.kl-content').hidden=section==='macros'||!loaded;
    find('.kl-controls').hidden=find('.kl-footer').hidden=find('.kl-log').hidden=section!=='script';
    if(section!=='script'||!loaded)return;
    const status=find('.kl-status');
    const switching=slot.enabled!==slot.savedEnabled;
    status.textContent=switching?(slot.enabled?'Сохраните, чтобы включить':'Сохраните, чтобы выключить'):
      slot.error?'Ошибка сценария':!slot.savedEnabled?'Сценарий выключен':
      !live?'Запустится с профилем '+roman[selected]:running?'Сценарий работает':'Ожидание устройства';
    status.dataset.active=String(!switching&&live&&running&&!slot.error);
    find('.kl-enable input').checked=slot.enabled;
    find('.kl-check').disabled=!!request;
    find('.kl-save').disabled=!!request||(!slot.dirty&&!slot.error);
    find('.kl-revert').hidden=!slot.dirty;
    find('.kl-revert').disabled=!!request;
    const waiting=request?.profile===selected;
    const message=find('.kl-feedback');
    message.textContent=waiting?(request.action==='save'?'Сохранение…':'Проверка…'):
      slot.notice||(slot.dirty&&!switching?'Есть несохранённые изменения.':'');
    message.classList.toggle('kl-error',!waiting&&slot.failed);
    find('.kl-runtime').textContent=slot.error;
    paintLog();
  }
  function submit(action){
    if(!editor||request)return;
    const slot=slots[selected];
    try{
      const source=editor.getSource();
      if((action==='check'||slot.enabled)&&!source.trim())throw Error('Добавьте правило или введите сценарий Lua.');
      const packet={profile:selected,requestId:++serial,source,enabled:slot.enabled};
      request={...packet,action,revision:slot.revision};
      send(action,packet);paint();
    }catch(e){request=null;notify(slot,e.message,true);}
  }
  function attach(){
    if(!frame)return;
    grid.classList.toggle('kl-inactive',section!=='macros');
    if(section!=='macros')load();
    paint();
    if(!loaded||section==='macros')return;
    const host=find('.kl-host'),slot=slots[selected];
    host.replaceChildren();
    if(section==='script'){
      editor=window.medvedKeyboardLuaEditor.mount(host,{source:slot.source,draft:slot.draft,positions,onChange:changed,check:()=>submit('check')});
    }else{
      guide=window.medvedKeyboardLuaHelp.mount(host,{insert(text){
        changeSection('script');editor?.insert(text);
      }});
    }
  }
  function changeSection(next){
    if(next===section||state.macroRecording)return;
    detach();section=next;
    if(section==='script'&&bridge)send('positions');
    if(section==='macros')renderView('macros');
    else attach();
    document.getElementById('viewPage').scrollTop=0;
    updateFocus();
  }
  function select(n){
    if(n===selected)return;
    detach();selected=n;attach();updateFocus();
  }
  function mount(){
    grid=document.querySelector('#viewBody .macro-workspace');
    if(!grid)return;
    frame=document.createElement('section');frame.className='kl-workspace';
    frame.innerHTML=`
      <div class="kl-bar">
        <div class="kl-tabs" role="group" aria-label="Раздел макросов">${sections.map(([id,label])=>'<button class="btn" type="button" data-kl-tab="'+id+'">'+label+'</button>').join('')}</div>
        <div class="kl-profiles" hidden>
          <span class="kl-live"></span><span>Профиль сценария</span>
          <div class="kl-tabs" role="group" aria-label="Профиль для редактирования">${[1,2,3].map(n=>'<button type="button" class="btn" data-kl-profile="'+n+'">'+roman[n]+'</button>').join('')}</div>
        </div>
      </div>
      <div class="kl-loading card" hidden><span></span><button type="button" class="btn kl-retry" hidden>Повторить</button></div>
      <div class="kl-content card" hidden>
        <div class="kl-controls">
          <label class="kl-enable"><input type="checkbox" class="switch" role="switch">Включить сценарий Lua</label>
          <span class="kl-status"></span>
          <div class="kl-actions">
            <button type="button" class="btn kl-revert">Отменить изменения</button>
            <button type="button" class="btn kl-check">Проверить</button>
            <button type="button" class="btn active kl-save">Сохранить</button>
          </div>
        </div>
        <div class="kl-footer"><div class="kl-runtime kl-error" role="alert"></div><div class="kl-feedback" role="status"></div></div>
        <div class="kl-host"></div>
        <details class="kl-log"><summary>Журнал Lua<span class="kl-count"></span></summary><pre></pre><button type="button" class="btn kl-clear">Очистить журнал</button></details>
      </div>`;
    grid.before(frame);
    for(const b of frame.querySelectorAll('[data-kl-tab]'))b.onclick=()=>changeSection(b.dataset.klTab);
    for(const b of frame.querySelectorAll('[data-kl-profile]'))b.onclick=()=>select(+b.dataset.klProfile);
    find('.kl-check').onclick=()=>submit('check');
    find('.kl-save').onclick=()=>submit('save');
    find('.kl-retry').onclick=()=>{load();paint();};
    find('.kl-enable input').onchange=e=>{slots[selected].enabled=e.target.checked;changed(true);};
    find('.kl-revert').onclick=()=>{
      detach();const slot=slots[selected];
      slot.enabled=slot.savedEnabled;slot.draft=null;slot.dirty=false;slot.revision++;slot.notice='';slot.failed=false;attach();
    };
    find('.kl-log').ontoggle=paintLog;
    find('.kl-clear').onclick=()=>{slots[selected].log.length=0;paintLog();};
    attach();
  }
  bridge?.addEventListener('message',event=>{
    if(event.data?.command!=='keyboardLua')return;
    const data=event.data.data;
    if(data.type==='positions'){
      positions=data;
      editor?.updatePositions(data);
      return;
    }
    if(data.type==='log'){
      const slot=slots[data.profile];if(!slot)return;
      slot.log.push(String(data.text).slice(0,2048));if(slot.log.length>40)slot.log.shift();
      if(data.profile===selected)paintLog();
      return;
    }
    if(data.type==='result'){
      if(!request||request.requestId!==data.requestId||request.profile!==data.profile)return;
      const sent=request,slot=slots[sent.profile];request=null;
      if(data.error){slot.notice=data.error;slot.failed=true;}
      else{
        if(sent.action==='save'){
          slot.source=sent.source;slot.savedEnabled=sent.enabled;
          if(sent.revision===slot.revision)slot.dirty=false;
        }
        if(slot.revision===sent.revision){
          slot.notice=sent.action==='save'?'Сценарий сохранён.':'Синтаксис Lua проверен.';
          slot.failed=false;
        }
      }
      paint();return;
    }
    if(data.type!=='loaded'&&data.type!=='status')return;
    running=!!data.running;
    for(let i=1;i<=3;i++){
      slots[i].error=data.errors?.[i-1]||'';
      if(data.type==='loaded'){
        const saved=data.scripts[i-1];
        slots[i].source=saved.source;slots[i].enabled=slots[i].savedEnabled=!!saved.enabled;
      }
    }
    if(data.type==='loaded'){
      loaded=true;loading=false;attach();
    }else paint();
  });
  for(const event of ['focusin','focusout'])document.addEventListener(event,()=>{
    if(inputFocus||section!=='macros')queueMicrotask(updateFocus);
  });
  window.addEventListener('blur',updateFocus);window.addEventListener('focus',updateFocus);

  const previous=renderView;
  renderView=function(view){
    if(view!=='macros'){if(frame)leave();return previous(view);}
    // Connection notifications can redraw the macro library. Keep the caret,
    // keyboard capture and a partially built rule intact during such a redraw.
    if(frame?.isConnected&&section!=='macros')return;
    if(frame)detach();
    previous(view);mount();
  };
  const navigateBefore=navigate;
  navigate=function(view){
    if(frame&&view!=='macros')leave();
    return navigateBefore(view);
  };
  return {
    profile(n){
      if(current===n)return;
      const follow=selected===current;current=n;running=false;
      if(bridge)send('profile',{profile:n});
      if(follow)select(n);else paint();
    },
    get editing(){return section!=='macros';}
  };
})();
