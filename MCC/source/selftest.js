(() => {
  const checks=[];
  const assert=(name,ok,detail='')=>checks.push({name,passed:!!ok,detail});
  const click=s=>{const e=document.querySelector(s);if(!e)throw Error('Missing '+s);e.click();return e};
  const input=(s,value)=>{const e=document.querySelector(s);e.value=value;e.dispatchEvent(new Event('input',{bubbles:true}));};
  const connected=(kd,num)=>window.__nativePresence({ok:true,kd,num,error:'',devices:[...(kd?[{target:'KD',instanceId:'USB\\VID_0C45&PID_8009\\FIXTURE_KD',problem:0}]:[]),...(num?[{target:'NUM',instanceId:'USB\\VID_0C45&PID_8007\\FIXTURE_NUM',problem:0}]:[])]});
  try {
    assert('Application always starts on Home',state.view==='home'&&$('[data-view="home"]').classList.contains('active'));
    assert('Manual device emulator removed',!$('.emulator')&&!$('#emuKd')&&!$('#emuNum'));
    connected(true,true);
    click('[data-etab="advanced"]');const windowsSync=$('#windowsLightSync');windowsSync.click();
    assert('Windows switch retained as a local preference',windowsSync.getAttribute('aria-disabled')==='false'&&state.windowsLightSync&&!!$('#windowsLightingStatus'));windowsSync.click();
    click('[data-etab="effects"]');
    assert('Both Windows devices shown',state.kd&&state.num&&$('#kdLabel').textContent==='Подключена'&&$('#numLabel').textContent==='Подключён');
    assert('Keyboard and numpad geometry', $$('#keyboard .key').length>=80&&$$('#numpad .key').length===21);
    for(const v of ['keys','macros','display','settings','shop','home']) {click('[data-view="'+v+'"]');assert('Navigation '+v,state.view===v&&(v==='home'||$('#viewPage').classList.contains('show')));}
    const effects=eff.map(x=>x[0]);
    const fx={'Статичный':'fx-static','Волна':'fx-wave','Радар':'fx-radar','Интерактивный':'fx-reactive','Радуга':'fx-rainbow','Пульсация':'fx-pulse','Звёзды':'fx-stars','Рябь':'fx-ripple','Змейка':'fx-snake'};
    for(const name of effects) {
      const b=$$('[data-effect]').find(x=>x.dataset.effect===name);b.click();
      assert('RGB effect '+name,state.effect===name&&['#keyboard','#numpad'].every(id=>$(id).classList.contains(fx[name])));
      input('#bright',2);input('#speed',3);assert('RGB controls '+name,state.brightness===2&&state.speed===3);
    }
    click('[data-effect="Статичный"]');input('#rgbR',12);input('#rgbG',34);input('#rgbB',56);
    assert('Numeric RGB inputs',state.color==='#0c2238',state.color);
    input('#bright',4);assert('Single brightness control and MEDVED brand',state.brightness===4&&!$('#colorBrightness')&&$('.medved-brand')&&!document.body.innerText.includes('DARK ПРОДЖЕКТ'));
    saveLightingToKeyboard();input('#bright',1);click('#cancelLightingChanges');assert('Lighting save/cancel',state.brightness===4&&!updateSaveState());
    setProfile(2);assert('Independent profile defaults',state.brightness===5);
    input('#bright',5);setProfile(1);assert('Profile restoration',state.brightness===4);setProfile(2);assert('Profile edits retained',state.brightness===5);setProfile(1);
    click('#scopeKey');click('#keyboard .key');input('#bright',1);const kdUid=state.selectedUid;
    click('#numpad .key');input('#bright',3);const numUid=state.selectedUid;
    assert('Per-key KD and NUM settings',state.keyLighting[kdUid].brightness===1&&state.keyLighting[numUid].brightness===3);
    click('#scopeAll');const beforePresence=lightingSnapshot();
    connected(false,true);assert('KD removal snapshot applied',!state.kd&&state.num&&$('#kdWrap').classList.contains('off')&&$('#devicePanel').classList.contains('only-num'));
    connected(true,false);assert('NUM removal snapshot applied',state.kd&&!state.num&&$('#numWrap').classList.contains('off')&&$('#devicePanel').classList.contains('only-kd'));
    connected(false,false);assert('No devices shown',!state.kd&&!state.num&&$('#devicePanel').classList.contains('none'));
    window.__nativePresence({ok:false,kd:false,num:false,devices:[],error:'fixture: unavailable'});
    assert('Detection error distinct from unplugged',$('#kdLabel').textContent==='Не определено'&&$('#devicePanel').dataset.emptyState==='Не удалось определить устройства');
    connected(true,true);assert('Reconnect preserves lighting settings',lightingEqual(beforePresence,lightingSnapshot()));
    assert('Presence never restored from saved preferences',!Object.hasOwn(__desktop.exportData().general,'kd')&&!Object.hasOwn(__desktop.exportData().general,'num'));
    click('[data-view="keys"]');assert('Fn device previews',!!$('#fnKeyboard')&&!!$('#fnNumpad'));
    const free=$$('#fnKeyboard .key').find(e=>!fixedFnCommand(e.dataset.uid));free.click();
    const command=$$('[data-fncmd]').find(e=>!e.disabled);command.click();assert('Fn assignment',Object.keys(state.fnAssignments).length===1);
    click('#fnUploadToKeyboard');assert('Unintegrated Fn upload must remain unconfirmed',fnAssignmentsDirty());
    click('[data-view="macros"]');const n=state.macros.length;click('#newMacro');click('#delayMacro');
    assert('Create macro with delay',state.macros.length===n+1&&activeMacro().steps[0].delay===50);
    click('#recMacro');document.dispatchEvent(new KeyboardEvent('keydown',{key:'a',code:'KeyA',bubbles:true}));document.dispatchEvent(new KeyboardEvent('keyup',{key:'a',code:'KeyA',bubbles:true}));click('#recMacro');
    assert('Record macro only inside app',activeMacro().steps.some(s=>s.type==='down'&&s.key==='A')&&activeMacro().steps.some(s=>s.type==='up'));
    const id=state.activeMacroId;click('[data-runmacro="'+id+'"]');__desktop.stopPlayback();click('#clearMacro');assert('Clear macro',activeMacro().steps.length===0);
    click('[data-delmacro="'+id+'"]');assert('Delete macro',state.macros.length===n);
    click('[data-view="display"]');click('#syncTime');
    assert('LCD local clock',!!$('#liveLcdTime').textContent);
    click('[data-view="firmware"]');assert('Firmware operations disabled',['flashFw','checkFw'].every(id=>$('#'+id).disabled));
    connected(false,true);assert('Settings track automatic connection',state.view==='settings'&&$('#viewBody').textContent.includes('Отключена'));connected(true,true);
    click('[data-fwtab="num"]');assert('NUM firmware tab',state.fwTab==='num');click('[data-fwtab="kd"]');assert('KD firmware tab',state.fwTab==='kd');
    click('.top-actions [data-nav="settings"]');assert('Settings opened from gear',state.view==='settings'&&!document.querySelector('.nav[data-view="settings"]'));
    const tray=state.tray;click('#tray');navigate('home');navigate('settings');assert('Tray setting stable across navigation',state.tray!==tray&&$('#tray').classList.contains('on')===state.tray);
    click('[data-os="macOS"]');const locked=state.winLock;click('#winLock');navigate('home');navigate('settings');
    assert('Local OS/WinLock preferences',state.os==='macOS'&&state.winLock!==locked);
    assert('Three independently stored profiles',Object.keys(__desktop.exportData().profiles).length===3);
    assert('No JavaScript errors',window.__uiErrors.length===0,window.__uiErrors.join('; '));
    assert('Prototype effect list intact',effects.length===9,effects.join(', '));
  } catch(e) {assert('Test exception',false,e.stack)}
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,errors:window.__uiErrors});
})();
