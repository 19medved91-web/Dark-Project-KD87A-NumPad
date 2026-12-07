const medvedKeyRemapping=(()=>{
  'use strict';
  const defaults=Object.freeze([0xf0,0xf1,0xf2,0xf3,0x53,0x54,0x55,0x56,0x5f,0x60,0x61,0x57,0x5c,0x5d,0x5e,0x59,0x5a,0x5b,0x58,0x62,0x63]);
  const key=(label,code,width=1)=>({label,code,width}),gap=(width=1)=>({width});
  const main=[
    [key('Esc',0x29),gap(.4),...Array.from({length:4},(_,i)=>key('F'+(i+1),0x3a+i)),gap(.3),...Array.from({length:4},(_,i)=>key('F'+(i+5),0x3e+i)),gap(.3),...Array.from({length:4},(_,i)=>key('F'+(i+9),0x42+i))],
    [key('` ~',0x35),...Array.from({length:9},(_,i)=>key(String(i+1),0x1e+i)),key('0',0x27),key('- _',0x2d),key('= +',0x2e),key('Backspace',0x2a,2)],
    [key('Tab',0x2b,1.5),...['Q','W','E','R','T','Y','U','I','O','P'].map((label,i)=>key(label,[0x14,0x1a,8,0x15,0x17,0x1c,0x18,0x0c,0x12,0x13][i])),key('[ {',0x2f),key('] }',0x30),key('\\ |',0x31,1.5)],
    [key('Caps Lock',0x39,1.75),...['A','S','D','F','G','H','J','K','L'].map((label,i)=>key(label,[4,0x16,7,9,0x0a,0x0b,0x0d,0x0e,0x0f][i])),key('; :',0x33),key("' \"",0x34),key('Enter',0x28,2.25)],
    [key('Shift L',0xe1,2.25),...['Z','X','C','V','B','N','M'].map((label,i)=>key(label,[0x1d,0x1b,6,0x19,5,0x11,0x10][i])),key(', <',0x36),key('. >',0x37),key('/ ?',0x38),key('Shift R',0xe5,2.75)],
    [key('Ctrl L',0xe0,1.25),key('Win L',0xe3,1.25),key('Alt L',0xe2,1.25),key('Пробел',0x2c,6.25),key('Alt R',0xe6,1.25),key('Win R',0xe7,1.25),key('Menu',0x65,1.25),key('Ctrl R',0xe4,1.25)]
  ];
  const navigation=[
    [key('Print\nScreen',0x46),key('Scroll\nLock',0x47),key('Pause',0x48)],
    [key('Insert',0x49),key('Home',0x4a),key('Page Up',0x4b)],
    [key('Delete',0x4c),key('End',0x4d),key('Page Down',0x4e)],[],[gap(),key('↑',0x52),gap()],
    [key('←',0x50),key('↓',0x51),key('→',0x4f)]
  ];
  const pad=[
    {...key('Num Lock',0x53),col:1,row:2},{...key('/',0x54),col:2,row:2},{...key('*',0x55),col:3,row:2},{...key('-',0x56),col:4,row:2},
    {...key('7 Home',0x5f),col:1,row:3},{...key('8 ↑',0x60),col:2,row:3},{...key('9 PgUp',0x61),col:3,row:3},{...key('+',0x57),col:4,row:3,rows:2},
    {...key('4 ←',0x5c),col:1,row:4},{...key('5',0x5d),col:2,row:4},{...key('6 →',0x5e),col:3,row:4},
    {...key('1 End',0x59),col:1,row:5},{...key('2 ↓',0x5a),col:2,row:5},{...key('3 PgDn',0x5b),col:3,row:5},{...key('Num Enter',0x58),col:4,row:5,rows:2},
    {...key('0 Ins',0x62),col:1,row:6,cols:2},{...key('. Del',0x63),col:3,row:6}
  ];
  const commands=[
    ['launch_computer',0xa0],['launch_calculator',0xa1],['launch_mail',0xa2],['launch_player',0xa3],
    ['play_pause',0xf0],['media_stop',0xa4],['media_prev',0xf1],['media_next',0xf2],
    ['vol_up',0xa5],['vol_down',0xa6],['mute',0xf3],['browser_home',0xa7],
    ['browser_refresh',0xa8],['browser_stop',0xa9],['browser_back',0xaa],['browser_forward',0xab],
    ['browser_favorites',0xac],['browser_search',0xad]
  ].map(([id,code])=>({id,code,label:fnCommandById(id)[1]}));
  const commandCodes=new Set(commands.map(item=>item.code));
  const names=new Map([...main.flat(),...navigation.flat(),...pad,...commands].filter(item=>item.code!==undefined).map(item=>[item.code,item.label.replaceAll('\n',' ')]));
  function validTarget(device,code,extended){
    if(!Number.isInteger(code))return false;
    return code>=4&&code<=0x65||code>=0xe0&&code<=0xe7||
      device==='NUM'&&code>=0xf0&&code<=0xf3||extended===true&&commandCodes.has(code);
  }
  const validCode=code=>validTarget('NUM',code,actual?.ExtendedTargets);
  const validMap=(map,extended)=>Array.isArray(map)&&map.length===21&&map.every(code=>validTarget('NUM',code,extended));
  const sameMap=(a,b)=>Array.isArray(a)&&Array.isArray(b)&&a.length===b.length&&a.every((value,i)=>value===b[i]);
  const codeName=code=>names.get(code)||'HID 0x'+code.toString(16).toUpperCase().padStart(2,'0');
  let connection=0,connected=false,transportBusy=false,backgroundBusy=false,actual=null,draft=null,work=null,nativePending=false,nextId=0,message='',modal=null,readOnEntry=true,snapshotRequested=false;
  let numBoot=false;

  function supported(){return connected&&connection>0&&actual?.Supported===true;}
  function ready(){return supported()&&!transportBusy&&!nativePending&&!work&&!actual.Pending&&!actual.Error;}
  function dirty(){return supported()&&draft&&!sameMap(draft,actual.Map);}
  function closeModal(){if(modal){modal.remove();modal=null;}}
  function closeFor(device){if(modal?.dataset.device===device)closeModal();}
  function viewChanged(view){
    if(state.view==='remap'&&view!=='remap'){
      closeModal();
      document.getElementById('viewBody').replaceChildren();
    }
    if(view==='home'&&!actual){snapshotRequested=false;ensureSnapshot();}
  }
  function stateMessage(){
    if(!connected)return 'NumPad не подключён.';
    if(transportBusy&&!backgroundBusy)return 'Дождитесь завершения операции с устройством.';
    if(message)return message;
    if(!actual)return 'Чтение настроек NumPad…';
    if(!actual.Supported)return actual.Message||'Прошивка NumPad не поддерживает эти настройки.';
    if(work||nativePending||actual.Pending)return 'Сохранение и проверка настроек NumPad…';
    if(actual.Error)return 'Ошибка сохранения NumPad '+actual.Error+'.';
    return dirty()?'Есть изменения назначений. Нажмите «Применить».':'Настройки прочитаны из NumPad.';
  }
  function refresh(){
    if(state.view!=='remap'||!document.getElementById('remapNumpad'))return;
    const note=document.getElementById('numRemapStatus');if(note)note.textContent=stateMessage();
    const apply=document.getElementById('numRemapApply'),reset=document.getElementById('numRemapReset');
    if(apply)apply.disabled=!ready()||!dirty();if(reset)reset.disabled=!ready();
    for(const node of document.querySelectorAll('#remapNumpad .key')){
      const index=Number(node.dataset.sourceIndex),code=draft?.[index];
      node.classList.toggle('remap-changed',validCode(code)&&code!==defaults[index]);
      node.setAttribute('aria-disabled',String(!supported()||!!(work?.fields&2)));
      const badge=node.querySelector('.remap-assigned');if(badge)badge.textContent=validCode(code)?codeName(code):'—';
      node.title=node.dataset.sourceLabel+(validCode(code)?' → '+codeName(code):' · назначение не прочитано');
    }
  }
  function observeConnection(value){
    if(!Number.isInteger(value)||value<=connection)return;
    connection=value;actual=draft=work=null;nativePending=false;message='';snapshotRequested=false;closeFor('NUM');refresh();
  }
  function presence(value,busy,background){
    connected=!!value;transportBusy=!!busy;backgroundBusy=!!background;
    // General presence can fail while the exact control generation remains
    // valid. Disable the UI, but let its confirmed state survive that gap.
    if(!connected){closeFor('NUM');snapshotRequested=false;}
    refresh();ensureSnapshot();readNumOnEntry();
  }
  function ensureSnapshot(){
    if(snapshotRequested||!connected||numBoot||actual||work||nativePending||transportBusy||!window.chrome?.webview)return;
    snapshotRequested=true;
    window.chrome.webview.postMessage({command:'numInputSnapshot'});
  }
  function send(fields,map){
    if(fields!==0&&!ready())return;
    if(fields===0&&(!connected||connection<1||work||nativePending||transportBusy))return;
    if(nextId===0x7fffffff){message='Перезапустите ПО для новой операции NumPad.';refresh();return;}
    if((fields&2)&&!validMap(map,actual.ExtendedTargets))return;
    const request={command:fields?'numInputWrite':'numInputRead',requestId:++nextId,connection};
    if(fields){request.epoch=actual.Epoch;request.revision=actual.Revision;request.fields=fields;request.map=map.slice();}
    work={...request};message='';refresh();
    try{
      if(!window.chrome?.webview?.postMessage)throw Error('Связь с приложением недоступна.');
      window.chrome.webview.postMessage(request);
    }catch(error){work=null;message=error.message;refresh();}
  }
  function accept(envelope){
    if(!envelope||!Number.isInteger(envelope.connection)||envelope.connection<connection)return;
    if(envelope.connection<1)return;
    observeConnection(envelope.connection);
    const job=work&&envelope.requestId===work.requestId&&envelope.connection===work.connection?work:null;
    const pending=!!envelope.pending;
    nativePending=pending;
    if(pending&&envelope.operation==='read')message='';
    const next=envelope.state;
    if(next){
      const valid=typeof next.Supported==='boolean'&&(!next.Supported||Number.isInteger(next.Epoch)&&next.Epoch>0&&next.Epoch<=0xffffffff&&Number.isInteger(next.Revision)&&next.Revision>0&&next.Revision<=0xffffffff&&typeof next.InvertNumLock==='boolean'&&typeof next.Pending==='boolean'&&Number.isInteger(next.Error)&&next.Error>=0&&next.Error<=3&&validMap(next.Map,next.ExtendedTargets)&&sameMap(next.DefaultMap,defaults));
      if(!valid){message='NumPad вернул неподтверждённые настройки.';if(job&&!pending)work=null;refresh();return;}
      if(actual?.Supported&&next.Supported&&actual.Epoch===next.Epoch&&next.Revision<actual.Revision){
        if(job&&!pending){work=null;message='Настройки NumPad изменились до подтверждения операции.';}refresh();return;
      }
      if(actual?.Supported&&next.Supported&&actual.Epoch===next.Epoch&&next.Revision===actual.Revision&&(!sameMap(actual.Map,next.Map)||actual.InvertNumLock!==next.InvertNumLock)){
        actual=null;draft=null;work=null;message='Состояние NumPad изменилось без подтверждения. Откройте раздел заново.';refresh();return;
      }
      if(next.Supported){
        const epochChanged=actual?.Supported&&actual.Epoch!==next.Epoch,mapChanged=actual?.Supported&&!sameMap(actual.Map,next.Map);
        const capabilitiesChanged=actual?.Supported&&(actual.ExtendedTargets===true)!==(next.ExtendedTargets===true);
        if(capabilitiesChanged)closeFor('NUM');
        if(!draft||epochChanged||mapChanged||capabilitiesChanged||job&&(job.fields&2)&&!nativePending&&envelope.ok)draft=next.Map.slice();
        if(epochChanged){work=null;closeFor('NUM');message='Сеанс NumPad изменился; назначения перечитаны.';}
        else if(mapChanged&&!job&&dirty())message='Назначения изменились в NumPad; локальный черновик обновлён.';
        actual={...next,Map:next.Map.slice(),DefaultMap:next.DefaultMap.slice()};
      }else{actual={...next};draft=null;closeFor('NUM');}
    }
    if(!next&&!pending&&!envelope.ok&&envelope.operation!=='connection')actual=null;
    if(job&&!pending){
      work=null;
      if(!envelope.ok)message=envelope.error||'NumPad не подтвердил сохранение настроек.';
      else if(job.fields){
        const verified=actual?.Supported&&actual.Epoch===job.epoch&&!actual.Pending&&!actual.Error&&sameMap(actual.Map,job.map);
        message=verified?'Назначения сохранены и проверены в NumPad.':'Сохранение настроек NumPad не подтверждено.';
      }else message=envelope.error||'';
    }else if(!pending&&!envelope.ok&&envelope.error)message=envelope.error;
    refresh();
    if(envelope.operation==='connection')ensureSnapshot();
  }
  function virtualKey(item,current,extra=''){
    if(item.code===undefined)return '<span class="remap-space" style="--key-width:'+item.width+'"></span>';
    return '<button type="button" class="remap-key'+(item.code===current?' active':'')+'" data-hid="'+item.code+'" aria-pressed="'+(item.code===current)+'" style="--key-width:'+item.width+';'+extra+'">'+escapeHtml(item.label)+'</button>';
  }
  function choose(device,title,current,pick,extended,note){
    closeModal();
    modal=document.createElement('div');modal.className='fn-modal-backdrop';modal.dataset.device=device;
    const buttons=commands.map(({id,code,label})=>{
      const available=validTarget(device,code,extended), selected=code===current;
      const hint=available?label:label+' · Требуется прошивка с поддержкой расширенных назначений';
      return '<button type="button" class="remap-key'+(selected?' active':'')+'" data-hid="'+code+'" aria-label="'+escapeHtml(label)+'" title="'+escapeHtml(hint)+'" aria-pressed="'+selected+'"'+(available?'':' disabled')+'>'+fnCommandIcon(id)+'</button>';
    }).join('');
    const row='<div class="remap-command-row" role="group" aria-label="Приложения, мультимедиа и браузер">'+buttons+'</div>';
    const keyboard='<div class="remap-virtual"><div class="remap-main">'+main.map(row=>'<div class="remap-row">'+row.map(item=>virtualKey(item,current)).join('')+'</div>').join('')+'</div><div class="remap-nav">'+navigation.map(row=>'<div class="remap-nav-row">'+row.map(item=>virtualKey(item,current)).join('')+'</div>').join('')+'</div><div class="remap-pad">'+pad.map(item=>virtualKey(item,current,'grid-column:'+item.col+' / span '+(item.cols||1)+';grid-row:'+item.row+' / span '+(item.rows||1))).join('')+'</div></div>';
    const help=extended===true?note:note+' Для недоступных команд нужна прошивка с поддержкой расширенных назначений.';
    modal.innerHTML='<div class="fn-modal remap-modal" role="dialog" aria-modal="true" aria-labelledby="keyRemapTitle"><div class="fn-modal-head"><div><h3 id="keyRemapTitle">'+escapeHtml(title)+'</h3><p class="small">Сейчас: '+escapeHtml(codeName(current))+'</p></div><button class="fn-modal-close" type="button" aria-label="Закрыть">×</button></div>'+row+keyboard+'<p class="remap-modal-note">'+escapeHtml(help)+'</p><div class="fn-modal-actions"><button class="btn remap-cancel" type="button">Отмена</button></div></div>';
    modal.onclick=event=>{if(event.target===modal)closeModal();};
    modal.onkeydown=event=>{if(event.key==='Escape'){event.stopPropagation();closeModal();}};
    modal.querySelector('.fn-modal-close').onclick=closeModal;modal.querySelector('.remap-cancel').onclick=closeModal;
    modal.querySelectorAll('[data-hid]').forEach(button=>button.onclick=()=>{
      const code=Number(button.dataset.hid);if(!validTarget(device,code,extended))return;
      closeModal();pick(code);
    });
    document.getElementById('stage').appendChild(modal);(modal.querySelector('.remap-key.active')||modal.querySelector('.fn-modal-close')).focus();
  }
  function open(index){
    if(!supported()||work?.fields&2)return;
    const source=document.querySelector('#remapNumpad [data-source-index="'+index+'"]'),current=draft[index];
    choose('NUM','Назначение для NUM: '+(source?.dataset.sourceLabel||String(index+1)),current,code=>{
      if(!supported()||work?.fields&2||!validCode(code))return;draft[index]=code;message='';refresh();source?.focus();
    },actual.ExtendedTargets,'Нажмите назначение на схеме. Для сохранения в NumPad нажмите «Применить» в разделе переназначения.');
  }
  function render(container){
    if(!container.querySelector('#remapDeviceStage')){
      const actions=(id,label)=>'<section id="'+id+'RemapControls" hidden><h3>'+label+'</h3><div class="num-remap-actions"><button id="'+id+'RemapApply" class="btn active" type="button">Применить</button><button id="'+id+'RemapReset" class="btn" type="button">Сбросить</button></div><p id="'+id+'RemapStatus" class="small num-remap-message" role="status"></p></section>';
      container.innerHTML='<div class="view-grid"><div class="card span12 fn-device-card"><h3>Выберите клавишу</h3><div id="remapDeviceStage" class="fn-device-stage"><div id="kdRemapSourceHost" class="fn-kd"></div><div id="numRemapSourceHost" class="fn-num"></div></div><div class="remap-controls">'+actions('kd','KD87A')+actions('num','NumPad')+'</div></div></div>';
      container.querySelector('#numRemapApply').onclick=()=>send(2,draft);
      container.querySelector('#numRemapReset').onclick=()=>send(2,defaults);
    }
    const stage=container.querySelector('#remapDeviceStage');
    stage.classList.toggle('only-kd',state.kd&&!state.num);
    stage.classList.toggle('only-num',state.num&&!state.kd);
    stage.classList.toggle('none',!state.kd&&!state.num);
    const kdHost=container.querySelector('#kdRemapSourceHost'),numHost=container.querySelector('#numRemapSourceHost');
    container.querySelector('#kdRemapControls').hidden=!state.kd;
    container.querySelector('#numRemapControls').hidden=!state.num;
    if(!state.kd)kdHost.replaceChildren();
    else if(!kdHost.firstElementChild)window.__medvedKdRemap.render(kdHost);
    if(!state.num)numHost.replaceChildren();
    else if(!numHost.firstElementChild){renderNum(numHost);readOnEntry=true;readNumOnEntry();}
  }
  function readNumOnEntry(){
    if(!readOnEntry||state.view!=='remap'||!connected||!document.getElementById('remapNumpad')||numBoot||transportBusy||window.__medvedKdRemap?.pending)return;
    readOnEntry=false;
    if(!actual){ensureSnapshot();return;}
    send(0);
  }
  function renderNum(host){
    const source=document.getElementById('numpad').cloneNode(true);source.id='remapNumpad';source.className='num-pad num-remap-source';source.removeAttribute('style');
    source.querySelectorAll('canvas,.gpu-preview-surface').forEach(node=>node.remove());
    source.querySelectorAll('[id]').forEach(node=>node.removeAttribute('id'));
    source.querySelectorAll('.key').forEach((node,index)=>{
      const label=keyLabelFromEl(node);node.className=[...node.classList].filter(name=>/^(key|u\d+|media|plus|enter|zero)$/.test(name)).join(' ');node.removeAttribute('style');
      for(const attribute of [...node.attributes])if(attribute.name.startsWith('data-'))node.removeAttribute(attribute.name);
      node.dataset.sourceIndex=index;node.dataset.sourceLabel=label;node.setAttribute('role','button');node.tabIndex=0;
      const badge=document.createElement('span');badge.className='remap-assigned';node.appendChild(badge);
      node.onclick=()=>open(index);node.onkeydown=event=>{if(event.key==='Enter'||event.key===' '){event.preventDefault();open(index);}};
    });
    host.appendChild(source);
    refresh();
  }
  function firmwarePhase(phase){const boot=phase==='rom';if(boot!==numBoot){numBoot=boot;refresh();}}
  const api={render,accept,connection:value=>{observeConnection(value);ensureSnapshot();},presence,firmwarePhase,view:viewChanged,choose,closeFor,codeName,validTarget};window.__medvedNumInput=api;window.__nativeNumInputState=accept;
  presence(!!window.__desktop?.presence?.num,false);
  return api;
})();
