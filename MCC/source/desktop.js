// Confirmed device state and local application preferences.
const escapeHtml = value => String(value).replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
(() => {
  'use strict';
  const clone = v => JSON.parse(JSON.stringify(v));
  const native = (command, data = {}) => window.chrome?.webview?.postMessage({command, ...data});
  const originalRender = renderView;
  const originalNavigate = navigate;
  const originalApplyDevices = applyDevices;
  const originalRestoreLightingSnapshot=restoreLightingSnapshot;
  const originalColorVars = setColorVars;
  const originalApplyLighting = applyLighting;
  const originalSyncScopeUi=syncScopeUi;
  const previewLevel = value => medvedRgbBrightness.power(Number(value));
  // Scale the light itself, not the whole key: legends remain white.
  setColorVars = function(el,prefix,color,k) {
    const power=previewLevel(k*5),rgb=rgbParts(color);
    originalColorVars(el,prefix,rgbToHex(...rgb.map(channel=>channel*power)),power);
  };
  applyLighting = function() {

    $$('#keyboard .key,#numpad .key').forEach(key=>key.style.setProperty('--previewBrightness',previewLevel(effectiveConfigForKey(key).brightness)));
    originalApplyLighting();
    for(const [id,device] of [['keyboard','KD'],['numpad','NUM']])$('#'+id).classList.toggle('lighting-off',!rgbPreviewDeviceEnabled(device));
  };
  // Rainbow and the initial interactive flash used hardcoded full-intensity colors.
  const scaledRgb=(hex,alpha=1)=>{const [r,g,b]=rgbParts(hex);return `rgba(calc(${r} * var(--previewBrightness,1)),calc(${g} * var(--previewBrightness,1)),calc(${b} * var(--previewBrightness,1)),${alpha})`};
  const rainbowColors=['#ff2638','#ff7a18','#ffd51f','#62e43a','#32d8e7','#2582ff','#744dff','#ea2eb8'];
  const brightnessStyle=document.createElement('style');brightnessStyle.id='previewBrightnessStyles';
  brightnessStyle.textContent=`
    .keyboard.fx-static .key,.num-pad.fx-static .key{border-color:var(--keyColor);background:var(--keyA12);box-shadow:inset 0 0 0 1px var(--keyA55),0 0 var(--glow) var(--keyA28)}
    @keyframes medvedRainbow{${rainbowColors.map((color,i)=>`${i===0?'0%,100%':i*12.5+'%'}{border-color:${scaledRgb(color)};background:${scaledRgb(color,.12)};box-shadow:inset 0 0 0 1px ${scaledRgb(color,.82)},0 0 var(--glow) ${scaledRgb(color,.55)}}`).join('')}}
    @keyframes medvedHit{
      0%{border-color:${scaledRgb('#ffffff')};background:${scaledRgb('#ffffff',.25)};box-shadow:0 0 var(--glow2) var(--hitColor),inset 0 0 0 1px ${scaledRgb('#ffffff')};transform:scale(.95)}
      35%{border-color:var(--hitColor);background:var(--hitA12);box-shadow:0 0 var(--glow2) var(--hitA55),inset 0 0 0 1px var(--hitA82)}
      100%{border-color:var(--keyA55);background:var(--keyA12);box-shadow:inset 0 0 0 1px var(--keyA55),0 0 calc(var(--glow)*.35) var(--keyA28);transform:scale(1)}
    }`;
  document.head.appendChild(brightnessStyle);
  let saveTimer, loading = true, lastPersistedJson = null, settingsImportFailed=false;
  const generalKeys = ['numModel','lcd','fwTab','fwFileKD','fwFileNUM','tray','appTheme','syncAppThemeWithWindows'];
  Object.assign(state, {kd:false, num:false, startup: !!window.__nativeStartup, tray: true,masterBrightness:5,masterSpeed:4,appTheme:'dark',syncAppThemeWithWindows:false});
  let startupError=window.__nativeStartupError||null, startupPending=false;
  let presence = {ok:false,kd:false,num:false,devices:[],error:''};
  let presenceReceived = false;
  let servicePresence = {devices:[],error:null};

  const systemSettings={connection:0,ready:false,supported:null,os:null,winLock:null,work:null,needsRead:false,message:'',error:false,lockSequence:0};
  let systemSettingsRequestId=0;
  function paintSystemSettings(){
    if(state.view!=='settings')return;
    let lock=$('#winLock');if(!lock)return;
    if(lock.tagName!=='BUTTON'){
      const button=document.createElement('button');button.id='winLock';button.type='button';button.className=lock.className;
      button.setAttribute('role','switch');button.setAttribute('aria-label','Win Lock');lock.replaceWith(button);lock=button;
    }
    const disabled=!systemSettings.ready||systemSettings.supported===false||!!systemSettings.work;
    for(const button of $$('[data-os]')){
      button.classList.toggle('active',systemSettings.os===button.dataset.os);button.disabled=disabled;
      button.onclick=()=>sendSystemSettings('set','os',button.dataset.os);
    }
    lock.classList.toggle('on',systemSettings.winLock===true);lock.disabled=disabled||typeof systemSettings.winLock!=='boolean';
    lock.setAttribute('aria-checked',systemSettings.winLock===true?'true':'false');
    lock.onclick=()=>sendSystemSettings('set','winLock',!systemSettings.winLock);
    let note=$('#systemSettingsStatus');
    if(!note){note=document.createElement('p');note.id='systemSettingsStatus';note.className='small';note.setAttribute('role','status');lock.closest('.card').appendChild(note);}
    note.textContent=systemSettings.message||(!systemSettings.connection?'KD87A не подключена.':!systemSettings.ready?'Ожидание готовности KD87A.':systemSettings.supported===true?'Настройки прочитаны из KD87A.':'Чтение настроек KD87A…');
    note.style.color=systemSettings.error?'var(--danger)':'var(--muted)';
  }
  function readSystemSettings(){
    if(state.view!=='settings'||!systemSettings.needsRead||!systemSettings.ready||systemSettings.work)return;
    systemSettings.needsRead=false;sendSystemSettings('read');
  }
  function sendSystemSettings(action,field,value){
    if(!systemSettings.ready||systemSettings.work||action==='set'&&systemSettings.supported===false)return;
    if(action==='set'&&(field==='os'?!['Windows','macOS'].includes(value):field!=='winLock'||typeof value!=='boolean'))return;
    // Always send an explicit choice: a physical OS switch may have changed
    // the device since the last snapshot. The device setter is idempotent.
    if(systemSettingsRequestId===0x7fffffff){systemSettings.message='Перезапустите ПО для новой операции настроек KD87A.';systemSettings.error=true;paintSystemSettings();return;}
    const request={action,requestId:++systemSettingsRequestId,connection:systemSettings.connection};
    if(action==='set'){request.field=field;request.value=value;}
    systemSettings.work={...request,lockSequence:systemSettings.lockSequence};systemSettings.error=false;
    systemSettings.message=action==='read'?'Чтение настроек KD87A…':'Применение настройки KD87A…';paintSystemSettings();
    try{
      if(!window.chrome?.webview?.postMessage)throw Error('Связь с приложением недоступна.');
      native('systemSettings',request);
    }catch(error){systemSettings.work=null;systemSettings.error=true;systemSettings.message=error.message;paintSystemSettings();}
  }
  function observeSystemSettingsConnection(kd,maintenance){
    const connection=Number.isInteger(kd?.connection)&&kd.connection>0?kd.connection:0;
    if(connection!==systemSettings.connection){
      Object.assign(systemSettings,{connection,supported:null,os:null,winLock:null,work:null,needsRead:connection>0,message:'',error:false,lockSequence:0});
    }
    systemSettings.ready=connection>0&&kd.ready===true&&!maintenance;
    paintSystemSettings();
  }
  window.__nativeSystemSettings=result=>{
    const work=systemSettings.work;
    if(!result||!work||result.requestId!==work.requestId||result.connection!==work.connection||result.connection!==systemSettings.connection||!['pending','ok','error'].includes(result.status))return;
    if(result.status==='pending'){
      if(result.message)systemSettings.message=String(result.message);paintSystemSettings();return;
    }
    systemSettings.work=null;systemSettings.error=result.status!=='ok';
    systemSettings.message=result.message?String(result.message):result.status==='ok'?'Настройки KD87A подтверждены.':'Не удалось подтвердить настройки KD87A.';
    if(result.status==='ok'){
      if(!['Windows','macOS'].includes(result.os)||typeof result.winLock!=='boolean'){
        systemSettings.error=true;systemSettings.message='KD87A вернула неподтверждённые системные настройки.';
      }else{
        systemSettings.supported=true;systemSettings.os=state.os=result.os;
        if(systemSettings.lockSequence===work.lockSequence)systemSettings.winLock=state.winLock=result.winLock;
      }
    }else if(result.supported===false){systemSettings.supported=false;}
    paintSystemSettings();readSystemSettings();
  };
  window.addEventListener('medved-kd-locks',event=>{
    if(!systemSettings.connection||typeof event.detail?.win!=='boolean')return;
    systemSettings.lockSequence++;systemSettings.winLock=state.winLock=event.detail.win;paintSystemSettings();
  });

  let numWindows={connection:0,epoch:0,registryRevision:0,state:null,policy:null,pending:false,error:null},numWindowsRequestId=0,numWindowsBrightnessEpoch=0,numWindowsModeQueued=null;
  let windowsPreviewStamp='',windowsPreviewRows={KD:null,NUM:null};
  window.__windowsPreview={enabled:false,forDevice:device=>windowsPreviewRows[device]??null};
  function updateWindowsPreview(){
    const rows={};
    for(const target of ['KD','NUM']){
      if(!(target==='KD'?kdWindowsMode():numWindowsMode())){rows[target]=null;continue;}
      const candidates=lightingRows().filter(row=>row.target===target),row=candidates.length===1?candidates[0]:null;
      const hex=value=>/^#[0-9a-f]{6}$/i.test(value||'');
      const effect=row?.effect,primary=row?.usesAccent?row?.accentColor:row?.color;
      const known=row?.known===true&&row.appearanceKnown===true&&[0,1,2,4,5,6].includes(effect)&&
        (effect===2||hex(primary))&&(![4,5,6].includes(effect)||hex(row.color2))&&row.brightnessKnown===true;
      rows[target]={active:true,known,appearanceKnown:known,effect,color:row?.color??null,color2:row?.color2??null,
        usesAccent:!!row?.usesAccent,accentColor:row?.usesAccent?row.accentColor:null,
        brightness:row?.brightness??null,brightnessKnown:row?.brightnessKnown===true,speed:row?.speed??null,mode:row?.mode??null};
    }
    const stamp=JSON.stringify(rows);if(stamp===windowsPreviewStamp)return;
    const sourceChanged=['KD','NUM'].some(target=>!!windowsPreviewRows[target]!==!!rows[target]);
    windowsPreviewStamp=stamp;windowsPreviewRows=rows;window.__windowsPreview.enabled=!!(rows.KD||rows.NUM);
    if(sourceChanged){window.__appPerformance?.reset();syncAnimationEngines();}
    window.__gpuPreview?.refreshWindows();
  }
  const defaultLighting = lightingSnapshot();delete defaultLighting.windowsLightSync;
  const defaultMacros = clone(state.macros);
  let profiles = {};
  const fnUpload=new MedvedFnUploadState();
  const rgbUpload=new MedvedRgbUploadState();
  let rgbStatus='',rgbConnection=0,cachedLightingDirty=false,dirtyProfiles=[],deferredDirtyCheck=false;
  let rgbReset=null;
  let rgbSelection=null,rgbSelectionId=0;
  let deviceProfileState={connection:0,epoch:null,eventRevision:0,revision:0,selected:null,objectRevisions:[0,0,0],persisting:false};
  const deviceProfileObjects=new Map();
  let linkedRgbBusy=false,kdSaveWait=null,kdSelectWait=null,numStateDeferred=null;
  let numMirrorQueued=false,numMirrorAttempt='',numMirrorStatus='';
  const numMirrorScenes=new WeakMap();
  const kdSaveReceiptDeadline=32000;
  const numRgb=new MedvedNumRgb({
    send:message=>{if(!window.chrome?.webview?.postMessage)throw Error('Связь с приложением недоступна.');native(message.command,message);},
    blocked:()=>loading||settingsImportFailed||linkedRgbBusy||!!rgbUpload.active||!!rgbSelection||directLevels.busy||!!fnUpload.active||kdLightingBusy()||!!servicePresence.maintenance,
    changed:()=>{if(!loading){renderSaveState(cachedLightingDirty);directLevels.resume();}},
    stateChanged:observeNumRgbState,
    notify:message=>{if(!loading){renderSaveState(cachedLightingDirty);toast(message);}}
  });
  window.__nativeNumRgbState=message=>{numRgb.accept(message);window.__medvedNumInput?.connection(numRgb.connection);if(numWindowsModeQueued&&(numWindowsModeQueued.connection!==numRgb.connection||numWindowsModeQueued.epoch!==numRgb.state?.Epoch))numWindowsModeQueued=null;queueNumRgbMirror();};
  const sameControls=(a,b)=>a?.brightness===b?.brightness&&a?.speed===b?.speed;
  const kdEncoded=new WeakMap();
  function kdBytes(snapshot,seed){
    const previous=kdEncoded.get(snapshot);
    if(previous?.seed===seed)return previous.bytes;
    const bytes=medvedEncodeRgbProfile(medvedKdRgbMap,snapshot,seed);
    kdEncoded.set(snapshot,{seed,bytes});
    return bytes;
  }
  function importNumScene(object,snapshot){
    const decoded=medvedDecodeNumRgbProfile(object,snapshot);
    // Only NUM key records change. Previously encoded KD bytes remain valid
    // for this snapshot, with the original seed check in kdBytes.
    const cached=kdEncoded.get(snapshot);
    if(cached)kdEncoded.set(decoded.snapshot,cached);
    return decoded;
  }
  const kdSceneDirty=p=>!!p.overlayMigrationRequired||!medvedRgbBytesEqual(kdBytes(p.draft,p.rgbSeeds.kd),kdBytes(p.saved,p.savedRgbSeeds.kd));
  function profileDirty(p){
    if(!p)return false;
    try{return kdSceneDirty(p)||p.draft.light!==p.saved.light||!sameControls(p.controls,p.savedControls)||medvedNumRgbDirty(p);}
    catch(error){return true;} // Keep an invalid draft visible; Apply shows the codec error.
  }
  const lightingDirtyProfiles=()=>[1,2,3].filter(i=>profileDirty(profiles[i]));
  const linkedTargets=()=>state.sync&&state.kd&&state.num;
  window.__rgbProfiles={get selected(){return state.profile;},controls(index,device='KD'){
    const p=profiles[index];
    if(device==='NUM')return p?.numControls??{brightness:5,speed:4,enabled:true};
    return {...(index===state.profile?{brightness:state.masterBrightness,speed:state.masterSpeed}:p?.controls??{brightness:5,speed:4}),enabled:index===state.profile?state.light:p?.draft.light??true};
  }};
  function editTargets(){
    const selected=activeScopeUids(),targets=[];
    if(selected.some(uid=>uid.startsWith('KD:')))targets.push('KD');
    if(selected.some(uid=>uid.startsWith('NUM:')))targets.push('NUM');
    return targets.length?targets:!state.kd&&state.num?['NUM']:['KD'];
  }
  const masterTargets=()=>linkedTargets()?['KD','NUM']:editTargets();
  const rgbApplyTargets=()=>linkedTargets()?['KD']:masterTargets();
  window.__rgbEditTargets=masterTargets;
  function rgbApplyBusyReason(){
    if(loading)return 'Дождитесь загрузки настроек.';
    if(settingsImportFailed)return 'Настройки на ПК повреждены; применение RGB недоступно.';
    if(linkedRgbBusy||rgbUpload.active||numRgb.busy)return 'Дождитесь завершения записи RGB.';
    if(rgbSelection||directLevels.busy||numRgb.hasPending)return 'Дождитесь подтверждения выбранного профиля и параметров RGB.';
    if(fnUpload.active)return 'Дождитесь завершения записи Fn.';
    if(lightingUiBusy||servicePresence.windowsLighting?.pending||numWindows.pending||numWindowsModeQueued||windowsBrightness.busy||windowsAppearance.busy||numWindowsBrightness.busy)
      return 'Дождитесь подтверждения настроек подсветки Windows.';
    if(servicePresence.maintenance)return 'Дождитесь завершения операции с устройством.';
    return '';
  }
  function rgbApplyReadiness(target){
    if(target==='KD'){
      const rows=servicePresence.devices.filter(d=>d.target==='KD'&&d.connected),device=rows.length===1?rows[0]:null,rgb=device?.rgb;
      const reason=rows.length>1?'Подключено несколько KD; для применения оставьте одну.':!device?servicePresence.error||'Устройство KD не подключено.':
        device.error||rgb?.profileReadError||(!device.ready?'Сеанс KD ещё не подтверждён.':!rgb?.supported?'Поддержка RGB KD не подтверждена.':
        kdWindowsMode()?'Подсветкой KD управляет Windows; применение MEDVED недоступно.':
        device.lighting?.pending?'Дождитесь подтверждения режима подсветки KD.':
        !profilesReadReady(rgb)?rgb.profileReadError||Object.values(profiles).find(p=>p.deviceReadError)?.deviceReadError||'Чтение сохранённых RGB-профилей KD ещё не завершено.':'');
      return {target,device,ready:!reason,reason:reason?'KD: '+reason:''};
    }
    const actual=numRgb.state;
    const reason=!state.num?'Устройство NumPad не подключено.':!actual?numRgb.error||'Состояние RGB NumPad ещё не прочитано.':
      !actual.Supported?numRgb.error||actual.Message||'Поддержка схем MEDVED не подтверждена.':
      actual.WindowsPreferred?'Подсветкой NumPad управляет Windows; применение MEDVED недоступно.':
      actual.ObjectJob?'NumPad ещё выполняет запись RGB.':actual.Error?'Ошибка RGB NumPad '+actual.Error+'. Применение сейчас недоступно.':
      !numRgb.ready?'Состояние RGB NumPad не подтверждено.':'';
    return {target,ready:!reason,reason:reason?'NumPad: '+reason:''};
  }
  function kdRgbApplyError(error){
    const reasons={reactive_patterns_unsupported:'Подключённая KD не поддерживает эффекты второго слоя «Крест» и «Капля».',
      windows_mode:'Подсветкой KD управляет Windows; применение MEDVED недоступно.',
      windows_policy_unconfirmed:'Не удалось подтвердить отключение Windows для KD. Обновите состояние синхронизации.',
      busy:'Устройство занято другой операцией.',unsupported_or_busy:'Устройство занято другой операцией RGB.',disconnected:'Подключение KD прервано.',ambiguous:'Подключено несколько KD.',
      conflict:'Подтверждённое состояние RGB изменилось. Проверьте настройки и нажмите «Применить» ещё раз.',
      stale_request:'Подключение или состояние RGB KD изменилось. Повторите применение.'};
    return 'KD: '+(reasons[error]||error||'Запись RGB не подтверждена.');
  }
  function rgbApplyFailure(target,error){
    const label=target==='NUM'?'NumPad':target,message=error?.message||'Применение RGB не подтверждено.';
    return message.startsWith(label+':')?message:label+': '+message;
  }
  function observeNumRgbState(value,operation){
    if(loading){numStateDeferred={value,operation};return;}
    rememberProfile();
    let changed=false,activeSceneChanged=false,activeControlsChanged=false;
    for(let i=0;i<3;i++){
      if(!(value.ValidMask&(1<<i)))continue;
      const p=profiles[i+1],object=value.Profiles?.[i];
      if(object&&!medvedRgbBytesEqual(object,p.numSavedScene)){
        const current=medvedNumRgbBytes(p.draft,p.rgbSeeds.num,p.numDefaults);
        const clean=medvedRgbBytesEqual(current,p.numSavedScene);
        const decoded=importNumScene(object,p.saved);
        p.saved=decoded.snapshot;p.savedRgbSeeds.num=decoded.seed;p.numSavedScene=object;
        if(clean&&!medvedRgbBytesEqual(current,object)){
          const draft=importNumScene(object,p.draft);
          p.draft=draft.snapshot;p.rgbSeeds.num=draft.seed;p.numDefaults=draft.defaults;
          activeSceneChanged||=i+1===state.profile;
        }
        changed=true;
      }
      const controls={brightness:value.Brightness[i],speed:value.Speed[i],enabled:value.Enabled[i]};
      if(!medvedNumControlsEqual(controls,p.savedNumControls)){
        if(!numRgb.hasPending&&medvedNumControlsEqual(p.numControls,p.savedNumControls)){
          p.numControls={...controls};activeControlsChanged||=i+1===state.profile;
        }
        p.savedNumControls=controls;changed=true;
      }
    }
    const next=!state.kd&&value.ValidMask&(1<<value.Selected)?value.Selected+1:state.profile;
    if(next!==state.profile){loadProfile(next);changed=true;}
    else if(activeSceneChanged)restoreActiveDraft();
    else if(activeControlsChanged){applyLighting();updateMasterPreview();}
    if(changed){savedLighting=clone(profiles[state.profile].saved);deviceLightingChanged();}
  }
  function preserveNumSaved(p){
    const decoded=importNumScene(p.numSavedScene,p.saved);
    p.saved=decoded.snapshot;p.savedRgbSeeds.num=decoded.seed;
  }
  function profilesStateReady(rgb){
    return !rgb?.profilesSupported||rgb.profileStateKnown===true&&rgbConnection!==0&&
      deviceProfileState.connection===rgbConnection&&deviceProfileState.epoch===rgb.profileEpoch&&
      deviceProfileState.eventRevision>0&&deviceProfileState.revision>0&&
      deviceProfileState.eventRevision===rgb.profileEventRevision&&deviceProfileState.revision===rgb.profileRevision;
  }
  function profilesReadReady(rgb){
    return profilesStateReady(rgb)&&(!rgb?.profilesSupported||deviceProfileState.objectRevisions.every((revision,i)=>{
      const profile=profiles[i+1];
      return revision===0||profile?.deviceConnection===rgbConnection&&profile.deviceEpoch===deviceProfileState.epoch&&
        profile.deviceRevision===revision&&!profile.deviceReadError;
    }));
  }
  function profileMasterPaused(){const rgb=directLevelsDevice()?.rgb;return rgb?.profilesSupported&&(!profilesStateReady(rgb)||rgb.selected!==state.profile-1);}
  function applyDeviceProfileObject(profile){
    const rgb=directLevelsDevice()?.rgb;
    if(!rgb?.profilesSupported||!profilesStateReady(rgb))return;
    const record=deviceProfileObjects.get(deviceProfileState.connection+':'+deviceProfileState.epoch+':'+profile),revision=deviceProfileState.objectRevisions[profile];
    if(!record||record.revision!==revision||!revision)return;
    const index=profile+1,p=profiles[index];
    if(!p||p.deviceConnection===deviceProfileState.connection&&p.deviceEpoch===deviceProfileState.epoch&&p.deviceRevision===revision&&!p.deviceReadError)return;
    if(index===state.profile)rememberProfile();
    try{
      const current=kdBytes(p.draft,p.rgbSeeds.kd);
      const clean=!kdSceneDirty(p);
      const decoded=medvedDecodeRgbProfile(medvedKdRgbMap,record.object,p.saved);
      p.overlayMigrationRequired=decoded.overlayCanonicalized;
      p.saved=decoded.snapshot;p.saved.light=rgb.profilePower[profile];
      p.savedRgbSeeds.kd=decoded.seed;
      if(clean&&!medvedRgbBytesEqual(current,record.object)){
        const draft=medvedDecodeRgbProfile(medvedKdRgbMap,record.object,p.draft);
        p.draft=draft.snapshot;p.rgbSeeds.kd=draft.seed;
        if(index===state.profile)restoreActiveDraft();
      }
    }catch(error){p.deviceReadError=error.message;rgbStatus=error.message;renderSaveState(cachedLightingDirty);return;}
    p.deviceConnection=deviceProfileState.connection;p.deviceEpoch=deviceProfileState.epoch;p.deviceRevision=revision;delete p.deviceReadError;
    if(index===state.profile)savedLighting=clone(p.saved);
    rgbStatus=p.overlayMigrationRequired?'KD: интерактивный слой приведён ко всем клавишам. Нажмите «Применить» для записи.':kdSceneDirty(p)?'KD: профиль '+index+' прочитан. В ПО сохранён локальный черновик.':'KD: сохранённый профиль '+index+' прочитан.';
    deviceLightingChanged();
  }
  function syncDeviceProfiles(device){
    const rgb=device?.rgb;
    if(!rgb?.profilesSupported||!rgb.profileStateKnown)return;
    const valid=typeof rgb.profileEpoch==='string'&&/^[0-9a-f]{16}:[0-9a-f]{8}$/i.test(rgb.profileEpoch)&&Number.isInteger(rgb.selected)&&rgb.selected>=0&&rgb.selected<3&&Number.isInteger(rgb.profileRevision)&&rgb.profileRevision>0&&Number.isInteger(rgb.profileEventRevision)&&rgb.profileEventRevision>0&&
      [rgb.profileBrightness,rgb.profileSpeed,rgb.profilePower,rgb.profileObjectRevisions].every(a=>Array.isArray(a)&&a.length===3)&&rgb.profileBrightness.every(v=>Number.isInteger(v)&&v>=0&&v<=5)&&rgb.profileSpeed.every(v=>Number.isInteger(v)&&v>=1&&v<=6)&&rgb.profilePower.every(v=>typeof v==='boolean')&&rgb.profileObjectRevisions.every(v=>Number.isInteger(v)&&v>=0);
    if(!valid||device.connection===deviceProfileState.connection&&(rgb.profileEventRevision<deviceProfileState.eventRevision||rgb.profileRevision<deviceProfileState.revision))return;
    if(device.connection===deviceProfileState.connection&&rgb.profileEventRevision===deviceProfileState.eventRevision){
      // An object can arrive while the transport reports the state unknown.
      // Reconcile cached objects if the same confirmed snapshot returns.
      for(let i=0;i<3;i++)applyDeviceProfileObject(i);
      return;
    }
    rememberProfile();
    deviceProfileState={connection:device.connection,epoch:rgb.profileEpoch,eventRevision:rgb.profileEventRevision,revision:rgb.profileRevision,selected:rgb.selected,objectRevisions:[...rgb.profileObjectRevisions],persisting:!!rgb.profilePersisting};
    let anyMasterChanged=false;
    for(let i=0;i<3;i++){
      const p=profiles[i+1],cleanControls=sameControls(p.controls,p.savedControls),cleanPower=p.draft.light===p.saved.light;
      p.savedControls={brightness:rgb.profileBrightness[i],speed:rgb.profileSpeed[i]};
      if(cleanControls){anyMasterChanged||=!sameControls(p.controls,p.savedControls);p.controls={...p.savedControls};}
      // A missing scene has no saved power to import from the keyboard.
      if(rgb.profileObjectRevisions[i]!==0){
        p.saved.light=rgb.profilePower[i];if(cleanPower)p.draft.light=rgb.profilePower[i];
      }
    }
    if(state.profile!==rgb.selected+1)loadProfile(rgb.selected+1);
    else{
      const p=profiles[state.profile],changed=state.masterBrightness!==p.controls.brightness||state.masterSpeed!==p.controls.speed;
      state.masterBrightness=p.controls.brightness;state.masterSpeed=p.controls.speed;
      if(state.light!==p.draft.light){state.light=p.draft.light;toggle($('#lightSwitch'),state.light);applyLighting();}
      if(changed)updateMasterPreview();else if(anyMasterChanged)window.__gpuPreview?.mastersChanged();
    }
    for(let i=0;i<3;i++)applyDeviceProfileObject(i);
    savedLighting=clone(profiles[state.profile].saved);deviceLightingChanged();
  }
  window.__nativeRgbProfileData=message=>{
    if(!message||!Number.isInteger(message.connection)||message.connection<1||!Number.isInteger(message.profile)||message.profile<0||message.profile>2||!Number.isInteger(message.revision)||message.revision<1||typeof message.profileEpoch!=='string'||!/^[0-9a-f]{16}:[0-9a-f]{8}$/i.test(message.profileEpoch)||!Array.isArray(message.object)||message.object.length!==2048)return;
    const key=message.connection+':'+message.profileEpoch+':'+message.profile,previous=deviceProfileObjects.get(key);
    if(previous&&previous.revision>message.revision)return;
    deviceProfileObjects.set(key,{revision:message.revision,object:message.object});
    while(deviceProfileObjects.size>6)deviceProfileObjects.delete(deviceProfileObjects.keys().next().value);
    if(message.connection===deviceProfileState.connection&&message.profileEpoch===deviceProfileState.epoch)applyDeviceProfileObject(message.profile);
    queueNumRgbMirror();
  };
  function setNumMirrorStatus(text){
    if(numMirrorStatus===text)return;
    numMirrorStatus=text;renderSaveState(cachedLightingDirty);
  }
  function queueNumRgbMirror(){
    if(numMirrorQueued||loading||!linkedTargets())return;
    numMirrorQueued=true;
    queueMicrotask(()=>{numMirrorQueued=false;syncNumRgbFromKd();});
  }
  async function syncNumRgbFromKd(){
    if(!linkedTargets()||rgbApplyBusyReason())return;
    if(kdWindowsMode()||numWindowsMode()){
      setNumMirrorStatus('синхронизация RGB MEDVED приостановлена, подсветкой управляет Windows.');
      return;
    }
    const kd=directLevelsDevice(),rgb=kd?.rgb,actual=numRgb.state;
    if((kd?.ready&&!rgb?.profilesSupported)||actual?.Supported===false){
      setNumMirrorStatus('текущая прошивка одного из устройств не поддерживает синхронизацию RGB-профилей.');
      return;
    }
    if(!kd?.ready||!rgb?.profilesSupported||!profilesStateReady(rgb)||!numRgb.ready){
      setNumMirrorStatus('ожидание подтверждённых настроек подсветки.');
      return;
    }
    const profile=rgb.selected,revision=deviceProfileState.objectRevisions[profile];
    const record=deviceProfileObjects.get(kd.connection+':'+rgb.profileEpoch+':'+profile),p=profiles[profile+1];
    if(!record||record.revision!==revision||p.deviceConnection!==kd.connection||
      p.deviceEpoch!==rgb.profileEpoch||p.deviceRevision!==revision||p.deviceReadError){
      setNumMirrorStatus('ожидание активного RGB-профиля KD87A.');
      return;
    }
    const brightness=rgb.profileBrightness[profile],speed=rgb.profileSpeed[profile],enabled=rgb.profilePower[profile];
    const attempt=[kd.connection,rgb.profileEpoch,rgb.profileRevision,profile,revision,brightness,speed,enabled,
      numRgb.connection,actual.Epoch,actual.Selected,actual.Revisions[profile],actual.Crcs[profile],
      actual.Brightness[profile],actual.Speed[profile],actual.Enabled[profile]].join(':');
    try{
      let scene=numMirrorScenes.get(record.object);
      if(!scene){
        scene=medvedNumRgbFromKd(record.object);
        numMirrorScenes.set(record.object,scene);
      }
      if(actual.Selected===profile&&(actual.ValidMask&(1<<profile))&&
        actual.Brightness[profile]===brightness&&actual.Speed[profile]===speed&&actual.Enabled[profile]===enabled&&
        medvedRgbBytesEqual(actual.Profiles?.[profile],scene)){
        numMirrorAttempt='';
        setNumMirrorStatus('подсветка совпадает с активным профилем KD87A.');
        return;
      }
      if(attempt===numMirrorAttempt)return;
      numMirrorAttempt=attempt;
      setNumMirrorStatus('применение активного профиля KD87A…');
      await numRgb.mirror({profile,scene,brightness,speed,enabled,kdConnection:kd.connection,
        kdEpoch:rgb.profileEpoch,kdRevision:rgb.profileRevision,kdObjectRevision:revision});
    }catch(error){
      numMirrorAttempt=attempt;
      setNumMirrorStatus(error.message||'синхронизация подсветки не подтверждена.');
    }
    queueNumRgbMirror();
  }
  function directLevelsDevice(){const kd=servicePresence.devices.filter(d=>d.target==='KD'&&d.connected);return kd.length===1?kd[0]:null;}
  function kdWindowsRow(){const rows=lightingRows().filter(row=>row.target==='KD');return rows.length===1?rows[0]:null;}
  function kdWindowsMode(){const kd=directLevelsDevice(),row=kdWindowsRow(),global=servicePresence.windowsLighting?.globalEnabled;if(global===false||row?.known&&row.enabled===false)return false;return kd?.lighting?.known&&kd.lighting.enabled===true||global===true&&row?.known&&row.enabled===true;}
  function kdLightingBusy(){return lightingUiBusy||!!servicePresence.windowsLighting?.pending||!!directLevelsDevice()?.lighting?.pending;}
  function numWindowsCurrent(){return numWindows.connection===numRgb.connection&&numWindows.state?.Supported===true&&(!numRgb.state?.Supported||numWindows.epoch===numRgb.state.Epoch);}
  function numWindowsMode(){return numWindowsCurrent()&&numWindows.state.Preferred===true||numRgb.state?.WindowsPreferred===true;}
  function numWindowsBrightnessContext(){
    const current=numWindowsCurrent(),policy=numWindows.policy,value=policy?.brightness,active=numWindowsMode();
    return {active,connection:numRgb.connection,revision:Math.max(numWindows.registryRevision,servicePresence.windowsLighting?.revision??0),value,
      available:current&&active&&!numWindows.pending&&policy?.known===true&&policy.enabled===true&&policy.globalEnabled===true&&policy.brightnessKnown===true&&Number.isInteger(value)&&value>=0&&value<=100};
  }
  function masterWindows(target){return target==='KD'?!!kdWindowsMode():numWindowsMode();}
  function windowsBrightnessContext(){
    const kd=directLevelsDevice(),row=kdWindowsRow(),active=!!kdWindowsMode(),value=row?.brightness;
    return {active,connection:kd?.connection??0,revision:servicePresence.windowsLighting?.revision??0,value,
      available:active&&!!kd?.ready&&servicePresence.windowsLighting?.globalEnabled===true&&row?.known&&row.enabled===true&&row.brightnessKnown===true&&Number.isInteger(value)&&value>=0&&value<=100};
  }
  function windowsAppearanceContext(){
    const kd=directLevelsDevice(),row=kdWindowsRow(),active=!!kdWindowsMode();
    return {active,connection:kd?.connection??0,revision:servicePresence.windowsLighting?.revision??0,
      effect:row?.effect,color:row?.color,color2:row?.color2,speed:row?.speed,usesAccent:!!row?.usesAccent,error:row?.appearanceError,
      available:active&&!!kd?.ready&&servicePresence.windowsLighting?.globalEnabled===true&&row?.known&&row.enabled===true&&row.appearanceKnown===true};
  }
  function renderWindowsAppearance(){
    const context=windowsAppearanceContext(),value={...context,...windowsAppearance.value};
    document.body.classList.toggle('windows-lighting',context.active);
    $('#colorPanelTitle').textContent=context.active?'Цвет KD в Windows':'Цвет';
    const locked=!context.available||loading||settingsImportFailed||kdLightingBusy()||!!servicePresence.maintenance;
    const effect=$('#windowsEffect');effect.disabled=locked;effect.value=[0,1,2,4,5,6].includes(value.effect)?String(value.effect):'';
    $('#windowsAppearanceMessage').textContent=context.error||(!context.available?'Состояние эффекта Windows не подтверждено.':windowsAppearance.busy?'Применение настроек KD…':'Подсветкой KD управляет Windows.');
    const rainbow=value.effect===2,secondary=[4,5,6].includes(value.effect),hex=v=>/^#[0-9a-f]{6}$/i.test(v||'');
    $('#windowsPrimaryRow').hidden=rainbow;$('#windowsSecondaryRow').hidden=rainbow||!secondary;
    for(const [id,field] of [['windowsColor','color'],['windowsColor2','color2']]){
      const input=$('#'+id),known=hex(value[field]);input.value=known?value[field]:'#ffffff';input.disabled=locked||rainbow||!known;
      $('#'+id+'Hex').textContent=known?value[field].toUpperCase():'—';
    }
    const apply=$('#windowsApplyColor');apply.hidden=rainbow;apply.disabled=locked||!hex(value.color);
    $('#windowsColorStatus').textContent=rainbow?'Цвета «Радуги» задаёт Windows.':windowsAppearance.busy?'Применение цвета KD…':value.usesAccent?'Сейчас используется акцентный цвет Windows. Выберите цвет для ручной настройки KD.':'Цвет применяется только к KD.';
  }
  function syncMasterControls(){
    const targets=masterTargets(),numOnly=targets.length===1&&targets[0]==='NUM',controls=numOnly?profiles[state.profile]?.numControls:null;
    const windows=targets.some(masterWindows),kdWindows=targets.includes('KD')&&!!kdWindowsMode();
    const context=numOnly?numWindowsBrightnessContext():windowsBrightnessContext(),busy=(!numOnly&&kdLightingBusy())||!!servicePresence.maintenance&&!numRgb.editingLevels;
    const bright=$('#bright'),speed=$('#speed');
    bright.min='0';bright.max=windows?'100':'5';bright.step='1';
    const name=targets.length===2?'KD87A + NumPad':numOnly?'NumPad':'KD87A';
    bright.closest('.range').querySelector('label span').textContent='Яркость '+name+(windows?' · %':' · '+state.profile);
    const sourceWindows=numOnly?numWindowsMode():!!kdWindowsMode(),queue=numOnly?numWindowsBrightness:windowsBrightness;
    const sourceValue=sourceWindows?(queue.value??context.value):controls?.brightness??state.masterBrightness;
    const value=windows&&!sourceWindows&&Number.isInteger(sourceValue)?sourceValue*20:sourceValue;
    bright.value=Number.isInteger(value)?value:0;
    $('#brightVal').textContent=windows?(Number.isInteger(value)?value+'%':'Не подтверждена'):medvedRgbBrightness.label(value);
    bright.disabled=busy||targets.some(target=>masterWindows(target)&&!(target==='KD'?windowsBrightnessContext():numWindowsBrightnessContext()).available);
    bright.title=windows?'Windows: 0–100%; MEDVED: ближайший уровень с шагом 20%.':'Общая яркость '+name+' для всех эффектов, клавиш и слоёв';
    const appearance=windowsAppearanceContext(),appearanceValue=windowsAppearance.value;
    const speedValue=kdWindows?(appearanceValue.speed??appearance.speed):controls?.speed??state.masterSpeed;
    const animatedWindows=[1,2,4,5].includes(appearanceValue.effect??appearance.effect),speedKnown=Number.isInteger(speedValue)&&speedValue>=1&&speedValue<=(kdWindows?10:6);
    speed.min='1';speed.max=kdWindows?'10':'6';speed.step='1';
    speed.closest('.range').querySelector('label span').textContent=kdWindows?'Скорость KD в Windows':'Скорость '+name+' · '+state.profile;
    speed.value=speedKnown?speedValue:1;$('#speedVal').textContent=speedKnown?speedValue+(kdWindows?'/10':'/6'):'Не подтверждена';
    speed.disabled=busy||numOnly&&numWindowsMode()||kdWindows&&(!appearance.available||loading||settingsImportFailed||!animatedWindows||!speedKnown);
    speed.title=kdWindows?'Системная скорость эффекта Windows только для KD':'Общая скорость эффектов MEDVED на '+name;
    if(window.__lightingLayers?.editing===1){const layer=window.__lightingLayers.editorLayer();bright.min='0';bright.max='5';bright.step='1';bright.value=layer.brightness;$('#brightVal').textContent=medvedRgbBrightness.label(layer.brightness);bright.disabled=busy;bright.title='Яркость второго слоя для всех клавиш выбранного устройства';bright.closest('.range').querySelector('label span').textContent='Яркость интерактивного слоя';}
    for(const control of [bright,speed]){control.setAttribute('aria-disabled',String(control.disabled));control.closest('.range').classList.toggle('disabled',control.disabled);}
    toggle($('#lightSwitch'),numOnly?controls?.enabled??true:state.light);
  }
  function updateMasterPreview(){if(!document.hidden)syncMasterControls();window.__gpuPreview?.mastersChanged();}
  const directLevels=new MedvedDirectRgbLevels({
    device:directLevelsDevice,profile:()=>state.profile-1,
    blocked:()=>loading||settingsImportFailed||linkedRgbBusy||!!rgbUpload.active||!!rgbSelection||!!fnUpload.active||numRgb.busy||!!servicePresence.maintenance,
    paused:()=>!!kdWindowsMode()||kdLightingBusy()||profileMasterPaused(),
    send:request=>{if(!window.chrome?.webview?.postMessage)throw Error('Связь с приложением недоступна.');native('rgbLevels',request);},
    notify:message=>{rgbStatus=message;renderSaveState(cachedLightingDirty);},
    actual:(brightness,speed,pending,receipt)=>{
      if(receipt?.connection!==rgbConnection||receipt.profile!==state.profile-1)return;
      const p=profiles[state.profile],values={brightness,speed};let changed=false,confirmedChanged=false;
      for(const field of ['brightness','speed']){
        const canReplace=!receipt.observed||p.controls[field]===p.savedControls[field];
        confirmedChanged||=p.savedControls[field]!==values[field];
        p.savedControls[field]=values[field];
        if(!pending[field]&&canReplace){p.controls[field]=values[field];const key=field==='brightness'?'masterBrightness':'masterSpeed';if(state[key]!==values[field]){state[key]=values[field];changed=true;}}
      }
      if(changed)updateMasterPreview();
      if(changed||!receipt.observed||confirmedChanged)deviceLightingChanged();
    }
  });
  const windowsBrightness=new MedvedWindowsBrightness({
    context:windowsBrightnessContext,
    blocked:()=>loading||settingsImportFailed||kdLightingBusy()||numWindows.pending||!!numWindowsModeQueued||!!numWindowsBrightness.inFlight||!!servicePresence.maintenance||!!windowsAppearance.inFlight,
    send:request=>{if(!window.chrome?.webview?.postMessage)throw Error('Связь с приложением недоступна.');native('windowsBrightness',request);},
    changed:updateWindowsControl,
    notify:message=>{rgbStatus=message;renderSaveState(cachedLightingDirty);}
  });
  const windowsAppearance=new MedvedWindowsAppearance({
    context:windowsAppearanceContext,
    blocked:()=>loading||settingsImportFailed||kdLightingBusy()||numWindows.pending||!!numWindowsModeQueued||!!numWindowsBrightness.inFlight||!!servicePresence.maintenance||!!rgbUpload.active||!!rgbSelection||!!windowsBrightness.inFlight,
    send:request=>{if(!window.chrome?.webview?.postMessage)throw Error('Связь с приложением недоступна.');native('windowsAppearance',request);},
    changed:updateWindowsControl,
    notify:message=>{rgbStatus=message;renderSaveState(cachedLightingDirty);}
  });
  const numWindowsBrightness=new MedvedWindowsBrightness({
    context:numWindowsBrightnessContext,
    blocked:()=>loading||settingsImportFailed||numWindows.pending||!!numWindowsModeQueued||numRgb.busy||directLevels.busy||kdLightingBusy()||!!windowsBrightness.inFlight||!!windowsAppearance.inFlight||!!servicePresence.maintenance,
    send:request=>{numWindowsBrightnessEpoch=numWindows.epoch;native('numWindowsBrightness',{...request,epoch:numWindows.epoch,registryRevision:request.revision});},
    changed:updateWindowsControl,
    notify:message=>{rgbStatus=message.replaceAll('KD','NUM');renderSaveState(cachedLightingDirty);}
  });
  syncScopeUi=function(){
    const result=originalSyncScopeUi();
    if(state.scope==='all'){
      const label=$('#scopeSelected'),devices=masterTargets().map(target=>target==='KD'?'KD87A':'NumPad');
      label.textContent='Применение: все клавиши '+devices.join(' + ');
    }
    updateWindowsControl();return result;
  };
  let fnStatus='';
  let fnConnection=0;
  const newRgbSeed=()=>crypto.getRandomValues(new Uint32Array(1))[0];
  function emptyProfile(legacy={}) {
    return medvedNumRgbProfile(medvedRgbProfileData.withControls(medvedRgbProfileData.withSeeds({draft:clone(defaultLighting),saved:clone(defaultLighting)},newRgbSeed),legacy));
  }
  for (let i=1;i<=PROFILE_COUNT;i++) profiles[i]=emptyProfile();
  function rememberProfile() {
    const p=profiles[state.profile],next=lightingSnapshot();
    delete next.windowsLightSync;
    if(linkedTargets()||!state.kd&&state.num)for(const field of ['brightness','speed'])
      if(next[field]!==p.draft[field])p.numDefaults[field]=next[field];
    if(JSON.stringify(next)!==JSON.stringify(p.draft))p.draft=next;
    if(p.controls.brightness!==state.masterBrightness||p.controls.speed!==state.masterSpeed)
      p.controls={brightness:state.masterBrightness,speed:state.masterSpeed};
  }
  function restoreActiveDraft(){
    savedLighting=clone(profiles[state.profile].saved);
    restoreLightingSnapshot(profiles[state.profile].draft);
  }
  function loadProfile(n) {
    const p=profiles[n] || emptyProfile();
    const switching=state.profile!==n;
    if(switching){window.__gpuPreview?.profileChanging();window.__appPerformance?.profileChanging();directLevels.reset(rgbConnection);}
    state.profile=n; state.scope='all';state.selectedUids=[];
    state.masterBrightness=p.controls.brightness;state.masterSpeed=p.controls.speed;
    savedLighting=clone(p.saved || p.draft);
    restoreLightingSnapshot(p.draft);
    if(switching)window.__appPerformance?.profileChanged();
    else updateMasterPreview();
    $$('[data-topprofile]').forEach(b=>b.classList.toggle('active',+b.dataset.topprofile===n));
  }
  function resetRgbProfile() {
    if(loading||settingsImportFailed||linkedRgbBusy||numRgb.busy||numRgb.hasPending||rgbUpload.active||rgbSelection||directLevels.busy||kdLightingBusy()||servicePresence.maintenance)return;
    const profile=profiles[state.profile],defaults=emptyProfile();
    profile.draft={...defaults.draft,sync:state.sync};
    profile.controls=defaults.controls;
    profile.numControls=defaults.numControls;
    profile.numDefaults=defaults.numDefaults;
    profile.rgbSeeds=defaults.rgbSeeds;
    state.selectedUids=[];
    loadProfile(state.profile);
    updateSaveState();queueSave();
    toast('Настройки RGB-профиля '+state.profile+' сброшены. Для записи нажмите «Применить».');
  }
  rgbReset=document.createElement('button');
  rgbReset.id='resetRgbProfile';rgbReset.className='sync-action';rgbReset.textContent='Сбросить';
  rgbReset.style.gridColumn='1 / -1';rgbReset.onclick=resetRgbProfile;
  $('#saveToKeyboard').parentElement.appendChild(rgbReset);
  cancelLightingChanges=function(){
    if(linkedRgbBusy||numRgb.busy||numRgb.hasPending||directLevels.busy||rgbUpload.active||rgbSelection)return;
    const p=profiles[state.profile];if(!profileDirty(p))return toast('Несохранённых изменений нет');
    p.controls={...p.savedControls};p.rgbSeeds=clone(p.savedRgbSeeds);
    p.numControls={...p.savedNumControls};
    p.numDefaults={speed:p.numSavedScene[2],brightness:p.numSavedScene[3]};
    state.masterBrightness=p.controls.brightness;state.masterSpeed=p.controls.speed;
    // The synchronisation switch is a local preference, outside RGB bytes.
    restoreLightingSnapshot({...savedLighting,sync:state.sync});
    toast('Несохранённые изменения отменены');queueSave();
  };
  function settingsData() {
    rememberProfile();
    const general={};generalKeys.forEach(k=>general[k]=state[k]);
    general.rgbSync=state.sync;
    const storedProfiles={};
    for(const [index,profile] of Object.entries(profiles)){
      const {deviceConnection,deviceEpoch,deviceRevision,deviceReadError,...stored}=profile;
      storedProfiles[index]=stored;
    }
    return {schema:1,version:'1.0.1',profile:state.profile,general,profiles:storedProfiles,macros:{library:state.macros,activeMacroId:state.activeMacroId},fn:{draft:state.fnAssignments,saved:savedFnAssignments}};
  }
  function exportData() {return clone(settingsData());}
  function exportRgbScene(layout) {
    if(loading||settingsImportFailed)throw new Error('Профили ещё не загружены или повреждены');
    rememberProfile();return medvedRgbProfileData.scene(layout,profiles,state.profile-1);
  }
  function persist() {
    if(loading||settingsImportFailed)return;
    const data=settingsData(),json=JSON.stringify(data);
    if(json===lastPersistedJson)return;
    native('save',{data});lastPersistedJson=json;
  }
  function queueSave() { clearTimeout(saveTimer);saveTimer=setTimeout(persist,180); }
  function deviceLightingChanged(){
    // The device handlers capture the active draft before changing it, and
    // settingsData captures it before persistence. Only the UI label is pending.
    if(document.hidden)deferredDirtyCheck=true;
    else updateSaveState();
    queueSave();
  }
  let lightingUiBusy=false;
  function lightingRows(){return servicePresence.windowsLighting?.devices??[]}
  function updateWindowsControl() {
    windowsBrightness.observe(windowsBrightnessContext());windowsAppearance.observe(windowsAppearanceContext());
    numWindowsBrightness.observe(numWindowsBrightnessContext());
    updateWindowsPreview();
    directLevels.resume();windowsBrightness.resume();windowsAppearance.resume();numWindowsBrightness.resume();numRgb.resume();
    queueNumRgbMirror();
    if(!document.hidden)paintLightingControls();
  }
  document.addEventListener('visibilitychange',()=>{
    if(document.hidden)return;
    if(deferredDirtyCheck){
      rememberProfile();
      dirtyProfiles=lightingDirtyProfiles();cachedLightingDirty=dirtyProfiles.length>0;deferredDirtyCheck=false;
    }
    paintLightingControls();
  });
  function paintLightingControls(){
    syncMasterControls();renderWindowsAppearance();renderSaveState(cachedLightingDirty);
    const control=$('#windowsLightSync');if(!control)return;
    const targets=masterTargets(),kdRow=kdWindowsRow(),rows=targets.map(target=>target==='KD'?{target,known:kdRow?.known===true,enabled:kdRow?.enabled===true,preferred:directLevelsDevice()?.lighting?.enabled===true}:{target,known:numWindowsCurrent()&&numWindows.policy?.known===true,enabled:numWindowsMode()&&numWindows.policy?.enabled===true,preferred:numWindowsMode()});
    const known=rows.length>0&&rows.every(d=>d.known),busy=!!numWindowsModeQueued||targets.includes('KD')&&(kdLightingBusy()||windowsBrightness.busy||windowsAppearance.busy)||targets.includes('NUM')&&(numWindows.pending||numWindowsBrightness.busy||numRgb.busy);
    const systemEnabled=servicePresence.windowsLighting?.globalEnabled===true;
    const enabled=known&&rows.every(d=>d.enabled),mixed=known&&rows.some(d=>d.enabled)&&!enabled;
    const available=known&&!busy&&(systemEnabled||rows.some(d=>d.preferred));
    control.classList.toggle('on',enabled);control.classList.toggle('disabled',!available);control.classList.toggle('mixed',mixed);
    control.setAttribute('role','switch');control.setAttribute('aria-checked',String(enabled));control.setAttribute('aria-disabled',String(!available));control.tabIndex=available?0:-1;
    control.onclick=()=>{if(available)setWindowsMode(systemEnabled?!enabled:false)};
    control.onkeydown=e=>{if(e.key===' '||e.key==='Enter'){e.preventDefault();control.click()}};
    control.title=busy?'Ожидание подтверждения устройства':!systemEnabled&&!rows.some(d=>d.preferred)?'Включите динамическое освещение в настройках Windows':known?'Управление Windows для '+targets.join(' + '):'Состояние устройства не подтверждено';
    control.closest('.setting').querySelector('span').textContent='Освещение Windows · '+targets.join(' + ');
    let note=$('#windowsLightingStatus');
    if(!note){note=document.createElement('p');note.className='small';note.id='windowsLightingStatus';control.closest('.card').appendChild(note)}
    note.textContent=rows.map(d=>{
      const device=servicePresence.devices.find(item=>item.target===d.target&&item.connected);
      const actual=device?.lighting;
      return d.target+': '+(!d.known?'настройка Windows не подтверждена':
        (d.enabled?'синхронизация Windows включена':'синхронизация Windows выключена')+
        (actual?.pending?' · применяется…':actual?.known?' · подтверждён источник '+(actual.owner==='windows'?'Windows':'MEDVED'):' · режим устройства не подтверждён'));
    }).join('; ')||'Подключение для Windows не подтверждено';
    if(targets.includes('NUM')&&numWindows.error)note.textContent+=' · '+numWindows.error;
    if(servicePresence.windowsLighting?.globalEnabled===false)note.textContent+=' · Динамическое освещение выключено в настройках Windows';
    if(servicePresence.windowsLighting?.error)note.textContent+=' · '+servicePresence.windowsLighting.error;
    let refresh=$('#windowsLightingRefresh');if(!refresh){refresh=document.createElement('button');refresh.id='windowsLightingRefresh';refresh.className='btn';refresh.textContent='Обновить состояние';refresh.onclick=()=>{native('lightingRefresh');if(numRgb.connection)native('numWindowsRefresh',{requestId:++numWindowsRequestId,connection:numRgb.connection});};control.closest('.card').appendChild(refresh)}
    refresh.disabled=busy;

  }
  function setWindowsMode(enabled) {
    const targets=masterTargets(),kd=directLevelsDevice();
    if(windowsBrightness.busy||windowsAppearance.busy||numWindowsBrightness.busy||numWindows.pending||numWindowsModeQueued||numRgb.busy){toast('Дождитесь применения настроек Windows.');return false;}
    if(typeof enabled!=='boolean')enabled=!targets.every(masterWindows);
    if(targets.includes('KD')&&!kdWindowsRow()?.known||targets.includes('NUM')&&(!numWindowsCurrent()||!numWindows.policy?.known)){toast('Состояние Windows выбранного устройства не подтверждено.');return false;}
    if(targets.includes('KD')&&(!kd?.lighting?.supported||!kd.lighting.known)){toast('Устройство KD не подтвердило переключение подсветки.');return false;}
    if(enabled&&servicePresence.windowsLighting?.globalEnabled!==true){toast('Включите динамическое освещение в настройках Windows.');return false;}
    const kdAlready=kdWindowsRow()?.enabled===enabled&&kd?.lighting?.known&&kd.lighting.enabled===enabled&&!kd.lighting.pending;
    if(targets.includes('KD')&&!kdAlready){
      if(targets.includes('NUM'))numWindowsModeQueued={connection:numRgb.connection,epoch:numWindows.epoch,kdConnection:kd?.connection,enabled};
      lightingUiBusy=true;native('lightingSet',{enabled,revision:servicePresence.windowsLighting.revision,targets:[{target:'KD'}]});
    }else if(targets.includes('NUM'))sendNumWindowsMode({connection:numRgb.connection,epoch:numWindows.epoch,enabled});
    updateWindowsControl();return true;
  }
  function sendNumWindowsMode(request){
    if(request.connection!==numRgb.connection||request.epoch!==numWindows.epoch||!numWindowsCurrent())return;
    numWindows.pending=true;native('numWindowsMode',{requestId:++numWindowsRequestId,connection:request.connection,epoch:request.epoch,enabled:request.enabled,registryRevision:Math.max(servicePresence.windowsLighting?.revision??0,numWindows.registryRevision)});
  }
  function resumeNumWindowsMode(){
    const request=numWindowsModeQueued;if(!request)return;
    const kd=directLevelsDevice(),row=kdWindowsRow();
    if(!kd||kd.connection!==request.kdConnection||request.connection!==numRgb.connection||request.epoch!==numWindows.epoch){numWindowsModeQueued=null;return;}
    if(servicePresence.windowsLighting?.pending||kd.lighting?.pending||!row?.known||row.enabled!==request.enabled||!kd.lighting?.known||kd.lighting.enabled!==request.enabled)return;
    numWindowsModeQueued=null;sendNumWindowsMode(request);
  }
  window.__nativeNumWindowsState=message=>{
    if(!message||!Number.isInteger(message.connection)||message.connection<1||message.connection<numWindows.connection||message.connection<numRgb.connection)return;
    const changed=message.connection!==numWindows.connection||message.state&&message.epoch!==numWindows.epoch;
    if(changed){numWindowsBrightness.reset(message.connection);numWindowsBrightnessEpoch=0;if(numWindowsModeQueued&&(numWindowsModeQueued.connection!==message.connection||numWindowsModeQueued.epoch!==message.epoch))numWindowsModeQueued=null;}
    numWindows={...message,state:message.state??(changed?null:numWindows.state),policy:message.policy??(changed?null:numWindows.policy)};
    updateWindowsControl();
  };
  window.__nativeNumWindowsBrightnessResult=result=>{
    if(result?.connection!==numWindows.connection||result.epoch!==numWindowsBrightnessEpoch)return;
    acceptWindowsSetting(numWindowsBrightness,result);
  };
  window.__nativeNumBrightnessSync=result=>{if(result?.message){rgbStatus=result.message;renderSaveState(cachedLightingDirty);}};
  window.__nativeLightingError=message=>{numWindowsModeQueued=null;lightingUiBusy=false;updateWindowsControl();toast(message)};
  restoreLightingSnapshot=function(snapshot){
    originalRestoreLightingSnapshot({...snapshot,sync:state.sync,windowsLightSync:!!kdWindowsMode()});
    if(document.hidden){deferredDirtyCheck=true;updateWindowsControl();}
  };
  function connectionLabel(target) {
    if(!presenceReceived)return 'Определение…';
    if(!presence.ok)return 'Не определено';
    const device=presence.devices.find(d=>d.target===target);
    if(device?.problem)return 'Ошибка Windows ('+device.problem+')';
    return target==='KD'?(state.kd?'Подключена':'Отключена'):(state.num?'Подключён':'Отключён');
  }
  function labelConnections() {
    $('#kdLabel').textContent=connectionLabel('KD');
    $('#numLabel').textContent=connectionLabel('NUM');
    for(const [selector,target] of [['#kdLabel','KD'],['#numLabel','NUM']]) {
      const ready=servicePresence.devices.some(item=>item.target===target&&item.ready);
      $(selector).title=ready?'Связь с новой прошивкой установлена. Fn для KD сохраняется отдельной кнопкой.':servicePresence.error?'Не удалось проверить связь с новой прошивкой.':presence.ok?'Автоматически определено Windows. Связь с новой прошивкой не подтверждена.':presence.error;
    }
    $('#devicePanel').dataset.emptyState=!presenceReceived?'Определение устройств…':presence.ok?'Устройства не подключены':'Не удалось определить устройства';
    $('#saveToKeyboard').textContent='Применить';
  }
  function renderSaveState(dirty) {
    if(document.hidden)return dirty;
    const kd=servicePresence.devices.filter(d=>d.target==='KD'&&d.connected);
    const busy=kdLightingBusy()||!!servicePresence.maintenance,joined=linkedRgbBusy||numRgb.busy||numRgb.hasPending;
    const sync=$('#syncSwitch'),syncDisabled=!state.kd||!state.num||!!rgbUpload.active||joined||directLevels.busy||!!servicePresence.maintenance;
    sync.classList.toggle('disabled',syncDisabled);sync.setAttribute('aria-disabled',String(syncDisabled));
    const targets=masterTargets(),plan=rgbApplyTargets().map(rgbApplyReadiness),applyBusy=rgbApplyBusyReason();
    if(rgbReset){
      rgbReset.disabled=loading||settingsImportFailed||busy||joined||!!rgbUpload.active||!!rgbSelection||directLevels.busy;
      rgbReset.title='Сбросить настройки выбранного RGB-профиля';
    }
    const save=$('#saveToKeyboard');
    save.disabled=!!applyBusy||!plan.every(item=>item.ready);
    save.title=applyBusy||plan.map(item=>item.ready?item.target+': применить три RGB-профиля':item.reason).join('\n');
    $('#cancelLightingChanges').disabled=!dirtyProfiles.includes(state.profile)||joined||directLevels.busy||!!rgbUpload.active||!!rgbSelection;
    for(const button of $$('[data-topprofile]')){
      const number=Number(button.dataset.topprofile);
      button.disabled=busy||joined||!!rgbUpload.active||!!rgbSelection||directLevels.busy||!profilesStateReady(kd[0]?.rgb);
      button.title=kd[0]?.rgb?.profilesSupported&&deviceProfileState.objectRevisions[number-1]===0?'Профиль '+number+' ещё не записан на KD':deviceProfileState.selected===number-1?'Профиль '+number+' активен на KD':'Профиль '+number+(dirtyProfiles.includes(number)?': есть локальный черновик':': сохранённые настройки');
    }
    let status=rgbUpload.active?'KD: запись и проверка трёх профилей…':rgbStatus||applyBusy||
      plan.map(item=>item.ready?item.target+': готово к применению RGB.':item.reason).join(' · ');
    if(targets.includes('KD')&&deviceProfileState.persisting)status+=' Сохранение параметров в памяти KD ещё выполняется.';
    if(targets.includes('NUM')&&numRgb.busy)status+=' · NumPad: ожидание подтверждения…';
    if(linkedTargets()&&numMirrorStatus)status+=' · NumPad: '+numMirrorStatus;
    if(dirty&&!rgbUpload.active)status+=' Есть локальные черновики профилей '+dirtyProfiles.join(', ')+'.';
    const label=$('#syncDirtyState');
    if(label.textContent!==status)label.textContent=status;
    label.classList.toggle('clean',!dirty&&!rgbUpload.active);
    return dirty;
  }
  updateSaveState = function() {
    rememberProfile();dirtyProfiles=lightingDirtyProfiles();cachedLightingDirty=dirtyProfiles.length>0;
    return renderSaveState(cachedLightingDirty);
  };
  function prepareKdLightingSave(){
    const entry=rgbApplyReadiness('KD');if(!entry.ready)throw Error(entry.reason);
    const device=entry.device,layout={...medvedKdRgbMap,effects:device.rgb.effects},scene=exportRgbScene(layout);
    if(!device.rgb.reactivePatterns&&scene.profiles.some(bytes=>bytes.some((value,index)=>index>=12&&(index-12)%24===0&&(value&96)!==0)))throw Error('KD: эффекты второго слоя «Крест» и «Капля» не поддерживаются.');
    return {connection:device.connection,scene,snapshots:profiles,scoped:device.rgb.profilesSupported,
      epoch:device.rgb.profileEpoch,revision:device.rgb.profileRevision,controls:medvedRgbProfileData.controls(profiles)};
  }
  function startKdLightingSave(prepared){
    const entry=rgbApplyReadiness('KD');if(!entry.ready)throw Error(entry.reason);
    if(entry.device.connection!==prepared.connection||prepared.scoped&&(entry.device.rgb.profileEpoch!==prepared.epoch||entry.device.rgb.profileRevision!==prepared.revision))throw Error('KD: подключение или RGB-профили изменились. Повторите применение.');
    if(!window.chrome?.webview?.postMessage)throw Error('KD: связь с приложением недоступна.');
    const message=rgbUpload.start(prepared.connection,prepared.scene,prepared.snapshots);
    if(prepared.scoped){message.profileControls=prepared.controls;message.profileEpoch=prepared.epoch;message.profileRevision=prepared.revision;}
    const completion=new Promise((resolve,reject)=>{
      const wait={requestId:message.requestId,resolve,reject};
      kdSaveWait=wait;
      // The device deadline lives in the host. This only releases a UI request
      // whose terminal response never reached the document.
      wait.timer=setTimeout(()=>{
        if(kdSaveWait!==wait)return;
        rgbUpload.failSend();
        finishKdSave(message.requestId,Error('KD: подтверждение применения RGB не получено.'));
      },kdSaveReceiptDeadline);
    });
    try{native(message.command,message);}
    catch(error){rgbUpload.failSend();finishKdSave(message.requestId,error);}
    return completion;
  }
  function finishKdSave(requestId,error){
    if(kdSaveWait?.requestId!==requestId)return;
    const wait=kdSaveWait;kdSaveWait=null;clearTimeout(wait.timer);
    if(error)wait.reject(error);else wait.resolve();
  }
  window.__nativeRgbResult=result=>{
    const completed=rgbUpload.accept(result);if(!completed)return;
    if(completed.saved){
      const rgb=directLevelsDevice()?.rgb;
      if(rgb?.profilesSupported&&result.profileEpoch!==deviceProfileState.epoch){rgbStatus='Подключение KD изменилось; подтверждение профилей устарело.';finishKdSave(result.requestId,Error(rgbStatus));updateSaveState();updateWindowsControl();return;}
      rememberProfile();
      const newerState=rgb?.profileStateKnown&&rgb.profileEpoch===result.profileEpoch&&rgb.profileRevision>=result.profileRevision;
      for(const i of [1,2,3]){
        const p=profiles[i],captured=completed.snapshots[i];
        if(p.deviceEpoch!==result.profileEpoch||!p.deviceRevision||p.deviceRevision<=result.revisions[i-1]){p.saved=clone(captured.draft);p.savedRgbSeeds=clone(captured.rgbSeeds);p.overlayMigrationRequired=false;}
        if(rgb?.profilesSupported)p.savedControls=newerState?{brightness:rgb.profileBrightness[i-1],speed:rgb.profileSpeed[i-1]}:clone(captured.controls);
        if(newerState)p.saved.light=rgb.profilePower[i-1];
        preserveNumSaved(p);
      }
      if(result.profileEventRevision>deviceProfileState.eventRevision)deviceProfileState.persisting=!!result.profilePersisting;
      savedLighting=clone(profiles[state.profile].saved);
      rgbStatus=!rgb?.profilesSupported?'KD: RGB-сцены сохранены. Отдельные параметры трёх профилей требуют новой прошивки.':deviceProfileState.persisting?'KD: три RGB-профиля проверены; параметры применены, запись в память продолжается.':'KD: три RGB-профиля и их параметры сохранены.';
      persist();
    }else rgbStatus=kdRgbApplyError(completed.error);
    updateSaveState();if(!linkedRgbBusy)toast(rgbStatus);updateWindowsControl();
    finishKdSave(result.requestId,completed.saved?null:Error(rgbStatus));
    numRgb.resume();
  };
  window.chrome?.webview?.addEventListener('message',event=>{
    if(event.data?.command==='rgbSaveResult')window.__nativeRgbResult(event.data.result);
  });
  saveLightingToKeyboard=async function(){
    const blocked=rgbApplyBusyReason();if(blocked)return toast(blocked);
    const plan=rgbApplyTargets().map(rgbApplyReadiness),results=[],prepared={};
    const unavailable=plan.filter(entry=>!entry.ready);
    if(unavailable.length)return toast(unavailable.map(entry=>entry.reason).join(' · '));
    // Capture every selected scene and connection before the first write.
    rememberProfile();
    for(const entry of plan){
      try{
        prepared[entry.target]=entry.target==='KD'?prepareKdLightingSave():
          {scene:medvedNumRgbScene(profiles,state.profile-1),connection:numRgb.connection,epoch:numRgb.state.Epoch};
      }catch(error){
        rgbStatus=rgbApplyFailure(entry.target,error);renderSaveState(cachedLightingDirty);return toast(rgbStatus);
      }
    }
    linkedRgbBusy=true;rgbStatus='';renderSaveState(cachedLightingDirty);
    try{
      let kdConfirmed=!prepared.KD;
      for(const target of ['KD','NUM']){
        const work=prepared[target];if(!work)continue;
        try{
          if(target==='KD'){
            await startKdLightingSave(work);kdConfirmed=true;results.push(work.scoped?'KD: три RGB-профиля и параметры проверены.':'KD: три RGB-сцены проверены; отдельные параметры профилей не поддерживаются.');
          }else{
            if(!kdConfirmed)throw Error('Совместное применение прервано: KD не подтвердила запись.');
            const entry=rgbApplyReadiness('NUM');if(!entry.ready)throw Error(entry.reason);
            if(numRgb.connection!==work.connection||numRgb.state?.Epoch!==work.epoch)throw Error('Подключение NumPad изменилось. Повторите сохранение RGB.');
            await numRgb.save(work.scene);results.push('NumPad: три RGB-профиля и параметры сохранены.');
          }
        }catch(error){results.push(rgbApplyFailure(target,error));}
      }
    }finally{
      rgbStatus=results.join(' · ');linkedRgbBusy=false;updateSaveState();updateWindowsControl();numRgb.resume();toast(rgbStatus);
    }
  };
  function updateFnUploadUi(){
    const button=$('#fnUploadToKeyboard');if(!button)return;
    const connected=servicePresence.devices.filter(item=>item.target==='KD'&&item.connected).length;
    button.textContent='Сохранить Fn на KD';button.disabled=!!fnUpload.active||connected!==1||!medvedFnKdDirty(state.fnAssignments,savedFnAssignments);
    const cancel=$('#fnCancelChanges');if(cancel)cancel.disabled=!!fnUpload.active||!fnAssignmentsDirty();
    const reset=$('#resetFnAssignments');
    if(reset)reset.disabled=loading||settingsImportFailed||!!fnUpload.active||!!servicePresence.maintenance||Object.keys(state.fnAssignments).length===0;
    let status=$('#fnUploadStatus');
    if(!status){status=document.createElement('p');status.id='fnUploadStatus';status.className='small';button.closest('.fn-device-card').appendChild(status);}
    status.textContent=fnUpload.active?'Записываются назначения Fn на KD…':fnStatus||
      (connected===1?'Fn сохраняется в памяти KD после проверки записи. Сохранение Fn на NUM пока недоступно.':connected>1?'Подключено несколько KD. Для записи оставьте одну клавиатуру.':'Для записи Fn нужна связь с новой прошивкой KD.');
    if(!fnUpload.active&&medvedFnKdDirty(state.fnAssignments,savedFnAssignments))status.textContent+=' Есть изменения Fn для KD, которые ещё не записаны.';
  }
  uploadFnAssignments = function() {
    if(!medvedFnKdDirty(state.fnAssignments,savedFnAssignments))return toast('Изменений Fn для KD нет.');
    if(servicePresence.devices.filter(item=>item.target==='KD'&&item.connected).length!==1)return toast('Для записи нужна одна подключённая KD с новой прошивкой.');
    try{
      if(!window.chrome?.webview?.postMessage)throw new Error('Связь с приложением недоступна.');
      const request=fnUpload.start(cloneFnAssignments());
      try{window.chrome.webview.postMessage(request);}catch(error){fnUpload.failSend();throw error;}
      updateFnUploadUi();
    }catch(error){toast(error.message);}
  };
  window.__nativeFnResult=result=>{
    const completed=fnUpload.accept(result);if(!completed)return;
    if(completed.saved){
      savedFnAssignments=medvedMergeFnSaved(savedFnAssignments,completed.snapshot);
      fnStatus='Запись назначений Fn в память KD подтверждена.';
      persist();
    }else{
      const reasons={ambiguous:'Подключено несколько KD.',disconnected:'Связь с KD прервана.',busy:'Другая запись Fn ещё выполняется.',invalid_request:'Назначения Fn не прошли проверку.',stale_request:'Запрос устарел. Повторите сохранение.',unavailable:'Связь с KD недоступна.',unconfirmed:'Устройство не подтвердило сохранение и чтение назначений.',
        fn_device_busy:'KD занята. Дождитесь завершения других операций с клавиатурой, отпустите клавиши с назначениями Fn и повторите запись.',
        'Fn commands not supported':'Прошивка KD не поддерживает одно или несколько назначенных действий Fn.',
        'Fn command set or key map not supported':'Назначенные действия или карта Fn не поддерживаются прошивкой KD.',
        'KD Fn save completion timed out':'KD не прислала подтверждение записи.',
        'Invalid durable Fn receipt':'KD прислала неверное подтверждение записи.',
        'Fn readback differs from applied plan':'Прочитанные из KD назначения отличаются от отправленных.'};
      let reason=Object.hasOwn(reasons,completed.error)?reasons[completed.error]:completed.error||reasons.unconfirmed;
      if(/^fn_unsupported:\d+(,\d+)*$/.test(completed.error)){
        const unsupported=new Set(completed.error.slice('fn_unsupported:'.length).split(',').map(Number));
        const labels=fnCommands.filter(([id])=>unsupported.has(medvedFnCommands[id])).map(([,label])=>label);
        reason='Прошивка KD не поддерживает следующие назначения ('+(labels.length?labels.join(', '):Array.from(unsupported).join(', '))+').';
      }
      fnStatus='Запись Fn не подтверждена. '+reason+' Черновик оставлен в приложении.';
    }
    if(state.view==='keys')renderView('keys');toast(fnStatus);directLevels.resume();
  };

  setProfile = function(n,confirmed=false) {
    n=+n;if(!Number.isInteger(n)||n<1||n>PROFILE_COUNT)return;
    if(n!==state.profile){
      rememberProfile();loadProfile(n);
      if(state.view==='keys')renderView('keys');
      persist();
    }else if(!confirmed)return;
    toast(confirmed?'KD: выбран профиль '+n:'Профиль '+n);
  };
  function selectProfileByClick(n){
    if(rgbSelection)return;
    const kd=servicePresence.devices.filter(d=>d.target==='KD'&&d.connected);
    const profile=n-1;
    if(rgbUpload.active||directLevels.busy||kdLightingBusy()||servicePresence.maintenance)return toast('Дождитесь завершения операции с KD.');
    if(kd.length===1&&!profilesStateReady(kd[0].rgb))return toast('Дождитесь подтверждения текущего профиля KD.');
    if(kd.length!==1||!(kd[0].rgb?.selectable&(1<<profile))||!window.chrome?.webview?.postMessage){
      setProfile(n);return;
    }
    rgbSelection={requestId:++rgbSelectionId,connection:kd[0].connection,profile};
    if(kd[0].rgb.profilesSupported)rgbSelection.profileEpoch=kd[0].rgb.profileEpoch;
    try{native('rgbSelect',rgbSelection);updateSaveState();}
    catch(error){rgbSelection=null;updateWindowsControl();toast(error.message||'Не удалось передать выбор профиля KD.');}
  }
  window.__nativeRgbSelection=result=>{
    if(!rgbSelection||result.requestId!==rgbSelection.requestId||
      result.connection!==rgbSelection.connection||result.profile!==rgbSelection.profile)return;
    const stale=rgbSelection.profileEpoch&&(rgbSelection.profileEpoch!==deviceProfileState.epoch||result.profileEpoch!==rgbSelection.profileEpoch);
    rgbSelection=null;updateSaveState();updateWindowsControl();
    if(kdSelectWait){const wait=kdSelectWait;kdSelectWait=null;!stale&&result.confirmed?wait.resolve():wait.reject(Error('KD не подтвердила переключение профиля.'));}
    if(stale)return;
    if(result.confirmed){if(!directLevelsDevice()?.rgb?.profilesSupported)setProfile(result.profile+1,true);}

    else toast('KD не подтвердила переключение профиля.');
  };
  const selectKdProfileByClick=selectProfileByClick;
  selectProfileByClick=async function(n){
    if(linkedRgbBusy||numRgb.busy||numRgb.hasPending)return;
    if(linkedTargets()){selectKdProfileByClick(n);return;}
    const kd=directLevelsDevice(),selectNum=state.num&&numRgb.ready&&!!(numRgb.state.ValidMask&(1<<(n-1)));
    if(!selectNum){selectKdProfileByClick(n);return;}
    if(rgbUpload.active||rgbSelection||directLevels.busy||kdLightingBusy()||servicePresence.maintenance)return;
    if(kd&&!(kd.rgb?.selectable&(1<<(n-1)))){selectKdProfileByClick(n);return;}
    linkedRgbBusy=true;renderSaveState(cachedLightingDirty);
    try{
      if(kd){
        selectKdProfileByClick(n);
        if(!rgbSelection)throw Error('Выбор профиля KD не подтверждён.');
        await new Promise((resolve,reject)=>{kdSelectWait={resolve,reject};});
      }
      await numRgb.select(n-1);setProfile(n);toast('NumPad: выбран профиль '+n);
    }catch(error){toast(error.message||'NumPad не подтвердил выбор профиля.');}
    finally{linkedRgbBusy=false;updateSaveState();updateWindowsControl();}
  };
  $$('[data-topprofile]').forEach(b=>b.onclick=()=>selectProfileByClick(+b.dataset.topprofile));
  applyDevices = function() {originalApplyDevices();labelConnections();};
  let mediaRequest=0,mediaBusy=false,mediaMessage='';
  function mediaTarget(){const kd=servicePresence.devices.filter(d=>d.target==='KD'&&d.connected);return kd.length===1?kd[0]:null}
  function updateMediaControls(){
    if(state.view!=='display')return;
    const kd=mediaTarget(),available=kd?.media&&kd.ready&&!servicePresence.maintenance&&!mediaBusy;
    const refresh=$('#lcdRefresh');if(refresh)refresh.disabled=!available;
    const note=$('#lcdTransferStatus');
    if(note)note.textContent=mediaMessage||(!kd?'KD не подключена':!kd.media?'Управление дисплеем недоступно на этой прошивке':'');
  }
  function mediaSend(action,extra={}){
    const kd=mediaTarget();if(mediaBusy||!kd?.media||!kd.ready||servicePresence.maintenance)return toast('Клавиатура пока недоступна');
    mediaBusy=true;mediaMessage='Ожидание клавиатуры';
    mediaRequest++;native('lcdMedia',{action,requestId:mediaRequest,connection:kd.connection,...extra});updateMediaControls();
  }
  window.__nativeMediaResult=result=>{
    if(result.requestId!==mediaRequest)return;
    mediaMessage=result.message;
    if(result.status!=='pending'){
      mediaBusy=false;
      if(typeof result.power==='boolean'){state.lcd=result.power;persist()}
      syncLiveLcdPreview();toast(result.message);
    }
    updateMediaControls();
  };
  function paintStartupControl(){
    const button=$('#startup'),note=$('#startupNote');if(!button||!note)return;
    button.classList.toggle('on',state.startup);button.disabled=startupPending;
    note.textContent=startupError||'Запуск после входа в Windows. Доступен в диспетчере задач → Автозагрузка приложений.';
  }
  renderView = function(v) {
    originalRender(v);
    if(v==='keys') {
      $('#viewSubtitle').textContent='Общие назначения Fn для трёх RGB-профилей. Работают из памяти клавиатуры.';
      const b=$('#fnUploadToKeyboard');b.onclick=uploadFnAssignments;
      const reset=document.createElement('button');
      reset.id='resetFnAssignments';reset.className='btn fn-bottom-action';reset.textContent='Сбросить';
      reset.style.gridColumn='1 / -1';
      reset.onclick=()=>{
        if(reset.disabled)return;
        state.fnAssignments={};fnStatus='Общие назначения Fn сброшены. Сохраните Fn на KD для применения.';
        queueSave();renderView('keys');
      };
      b.closest('.fn-device-card').querySelector('.fn-bottom-grid').appendChild(reset);
      updateFnUploadUi();
    }
    if(v==='macros') {
      $('#viewSubtitle').textContent='Запись до 10 секунд. Общая библиотека из 20 макросов и общие назначения для RGB-профилей.';
    }
    if(v==='display') {
      $('#viewSubtitle').textContent='Выбор, настройка и применение темы дисплея KD87.';
      $('#viewCenterStatus').style.display='none';
      $('#lcdRefresh').onclick=()=>mediaSend('refresh');
      $('#lcdRefresh').title='Обновить состояние дисплея';
      updateMediaControls();
      $('#syncTime').onclick=()=>{native('clockSync');toast('Запрошена синхронизация времени и даты клавиатуры')};
      updateClockControl();
    }
    if(v==='settings') {
      $('#viewSubtitle').textContent='Система и параметры Центра управления.';
      const rows=$$('#viewBody .setting');
      for(const row of rows) {
        const label=row.querySelector('span')?.textContent;const b=row.querySelector('b');
        if(label==='KD87'&&b)b.textContent=connectionLabel('KD');
        if(label==='NUMPAD'&&b)b.textContent=connectionLabel('NUM');
      }
      $('#tray').classList.toggle('on',state.tray);
      $('#startup').onclick=()=>{startupPending=true;$('#startup').disabled=true;native('startup',{enabled:!state.startup})};
      const startupNote=document.createElement('p');startupNote.id='startupNote';startupNote.className='hint';
      $('#startup').closest('.setting').after(startupNote);
      paintStartupControl();
      $('#tray').onclick=()=>{state.tray=!state.tray;native('tray',{enabled:state.tray});$('#tray').classList.toggle('on',state.tray);persist()};
      $('#applicationVersionLabel').textContent='Медведь — Центр управления 1.0.1';
      paintSystemSettings();
    }
  };
  navigate = function(v) {
    if(v==='lighting')v='home';
    if(v===state.view){if(v==='shop'||v==='display')displayShop.retry();return;}
    if(state.macroRecording)stopMacroRecording();
    window.__medvedNumInput?.view(v);
    originalNavigate(v);
    if(v==='settings'){systemSettings.needsRead=true;readSystemSettings();}
  };
  const hostData=window.__nativeConfig;
  let fnMigrated=false,profilesMigrated=hostData==null;
  if(hostData?.schema===1) {
    try {
      if(hostData.general) for(const k of generalKeys)if(Object.hasOwn(hostData.general,k))state[k]=hostData.general[k];
      const legacyControls={masterBrightness:hostData.general?.masterBrightness,masterSpeed:hostData.general?.masterSpeed};
      const previous=hostData.profiles?.[hostData.profile]||hostData.profiles?.[1];
      const syncChoice=hostData.general?.rgbSync;
      if(typeof syncChoice==='boolean')state.sync=syncChoice;
      else if(typeof previous?.draft?.sync==='boolean')state.sync=previous.draft.sync;
      profilesMigrated=typeof syncChoice!=='boolean'||Object.hasOwn(hostData.general||{},'masterBrightness')||Object.hasOwn(hostData.general||{},'masterSpeed');
      for(let i=1;i<=PROFILE_COUNT;i++){
        if(hostData.profiles?.[i]?.draft){
          const rgb=medvedRgbBrightness.profile(hostData.profiles[i]);
          delete rgb.fn;delete rgb.savedFn;delete rgb.macros;delete rgb.activeMacroId;delete rgb.draft.windowsLightSync;if(rgb.saved)delete rgb.saved.windowsLightSync;
          rgb.overlayMigrationRequired=!!rgb.overlayMigrationRequired||window.__lightingLayers.overlayNeedsNormalization(rgb.saved||rgb.draft);
          const draft=window.__lightingLayers.normalizeSnapshot(rgb.draft),saved=window.__lightingLayers.normalizeSnapshot(rgb.saved);
          profilesMigrated||=JSON.stringify(draft)!==JSON.stringify(rgb.draft)||JSON.stringify(saved)!==JSON.stringify(rgb.saved);
          rgb.draft=draft;if(saved)rgb.saved=saved;
          profilesMigrated||=!rgb.controls||!rgb.savedControls||!rgb.savedRgbSeeds;
          profiles[i]=medvedNumRgbProfile(medvedRgbProfileData.withControls(medvedRgbProfileData.withSeeds(rgb,newRgbSeed),legacyControls));
        }else{profiles[i]=emptyProfile(legacyControls);profilesMigrated=true;}
      }
      // Fn and the20-macro library are shared and never replaced by RGB selection.
      const importedFn=hostData.fn?.draft??previous?.fn??{};
      const importedSavedFn=hostData.fn?.saved??previous?.savedFn??{};
      state.fnAssignments=medvedRemoveRetiredFnBindings(importedFn);
      savedFnAssignments=medvedRemoveRetiredFnBindings(importedSavedFn);
      fnMigrated=Object.keys(state.fnAssignments).length!==Object.keys(importedFn).length||
        Object.keys(savedFnAssignments).length!==Object.keys(importedSavedFn).length;
      const importedMacros=hostData.macros?.library??previous?.macros??defaultMacros;
      if(!Array.isArray(importedMacros)||importedMacros.some(m=>!m||typeof m!=='object'))throw Error('Некорректная библиотека макросов');
      state.macros=clone(importedMacros);
      state.activeMacroId=hostData.macros?.activeMacroId??previous?.activeMacroId??1;
      loadProfile([1,2,3].includes(hostData.profile)?hostData.profile:1);
    } catch(e) {settingsImportFailed=true;window.__uiErrors.push('Settings: '+e.message);state.profile=1;profiles={1:emptyProfile(),2:emptyProfile(),3:emptyProfile()};loadProfile(1);}
  }
  // The start page is always Home, including when importing older settings.
  state.view='home';
  $('#saveToKeyboard').onclick=saveLightingToKeyboard;
  $('#cancelLightingChanges').onclick=cancelLightingChanges;
  $$('[data-etab]').forEach(button=>{
    const activate=button.onclick;
    button.onclick=e=>{
      activate.call(button,e);
      updateWindowsControl();
    };
  });
  $('#minBtn').onclick=()=>native('minimize');$('#maxBtn').onclick=()=>native('maximize');$('#closeBtn').onclick=()=>native('close');
  $('.topbar').addEventListener('pointerdown',e=>{if(e.button===0&&!e.target.closest('button,input,select,.switch'))native('drag')});
  $('.topbar').addEventListener('dblclick',e=>{if(!e.target.closest('button,input,select,.switch'))native('maximize')});
  function changeMaster(field,event){
    if(event.target.disabled)return;
    if(field==='brightness'&&window.__lightingLayers?.editing===1){
      const value=Number(event.target.value);if(!Number.isInteger(value)||value<0||value>5)return;
      mutateActiveConfigs(cfg=>cfg.brightness=value);applyLighting();syncScopeUi();markLightingDirty();return;
    }
    const targets=linkedTargets()&&!kdWindowsMode()&&!numWindowsMode()?['KD']:masterTargets();
    const value=Number(event.target.value),key=field==='brightness'?'masterBrightness':'masterSpeed';
    const percent=field==='brightness'&&targets.some(masterWindows),kdSpeed=field==='speed'&&targets.includes('KD')&&kdWindowsMode();
    if(!Number.isInteger(value)||value<(field==='brightness'?0:1)||value>(percent?100:kdSpeed?10:field==='brightness'?5:6))return;
    for(const target of targets){
      if(masterWindows(target)){
        if(field==='brightness')(target==='KD'?windowsBrightness:numWindowsBrightness).input(percent?value:value*20);
        else if(target==='KD')windowsAppearance.input('speed',value);
        continue;
      }
      if(target==='KD'&&kdLightingBusy())continue;
      // Windows speed is KD-only. Brightness uses the common 20% steps.
      if(kdSpeed)continue;
      const level=percent?Math.max(0,Math.min(5,Math.round(value/20))):value;
      if(target==='KD'){
        if(state[key]!==level){state[key]=level;profiles[state.profile].controls[field]=level;}
        directLevels.input(field,level);
      }else{profiles[state.profile].numControls[field]=level;numRgb.input(state.profile-1,field,level);}
    }
    updateMasterPreview();updateSaveState();queueSave();
  }
  for(const [id,field] of [['bright','brightness'],['speed','speed']]){
    const control=$('#'+id);
    control.closest('.range').querySelector('label span').textContent=field==='brightness'?'Общая яркость KD':'Общая скорость KD';
    control.title=field==='brightness'?'Общая яркость KD для всех эффектов, клавиш и слоёв':'Общая скорость эффектов MEDVED на KD. При управлении Windows скорость задаёт Windows.';
    control.oninput=control.onchange=event=>changeMaster(field,event);
    control.addEventListener('pointerdown',()=>{if(masterTargets().includes('KD')&&!(field==='brightness'&&window.__lightingLayers?.editing===1))directLevels.beginGesture(field);});
    control.addEventListener('keydown',()=>{if(masterTargets().includes('KD')&&!(field==='brightness'&&window.__lightingLayers?.editing===1))directLevels.beginGesture(field);});
  }
  $('#syncSwitch').onclick=()=>{
    if(!state.kd||!state.num||linkedRgbBusy||rgbUpload.active||numRgb.busy||numRgb.hasPending||directLevels.busy||servicePresence.maintenance)return;
    state.sync=!state.sync;toggle($('#syncSwitch'),state.sync);
    numMirrorAttempt='';numMirrorStatus='';
    queueNumRgbMirror();
    applyLighting();updateSaveState();queueSave();
  };
  $('#lightSwitch').onclick=()=>{
    if(linkedRgbBusy||numRgb.busy&&!numRgb.editingLevels||servicePresence.maintenance)return;
    const targets=masterTargets(),p=profiles[state.profile];
    if(targets.includes('KD')&&!kdWindowsMode())state.light=!state.light;
    if(targets.includes('NUM')&&!numWindowsMode()){
      p.numControls.enabled=targets.includes('KD')&&!kdWindowsMode()?state.light:!p.numControls.enabled;
      // A linked power toggle is stored with the scenes when Apply confirms both.
      if(!linkedTargets()||kdWindowsMode())numRgb.input(state.profile-1,'enabled',p.numControls.enabled);
    }
    applyLighting();updateSaveState();queueSave();
  };
  window.__nativeRgbLevelsResult=result=>{directLevels.accept(result);renderSaveState(cachedLightingDirty);numRgb.resume();};
  function acceptWindowsSetting(queue,result){
    const request=queue.inFlight?.request??queue.inFlight;
    const matched=request&&result?.requestId===request.requestId&&result.connection===request.connection;
    queue.accept(result);if(!matched)return;
    const queues=[windowsBrightness,windowsAppearance,numWindowsBrightness],others=queues.filter(other=>other!==queue);
    if(Number.isInteger(result.revision)){
      numWindows.registryRevision=Math.max(numWindows.registryRevision,result.revision);
      for(const item of queues)item.revision=Math.max(item.revision,result.revision);
    }
    // All three editors share the registry revision. Only one native write
    // runs; already waiting other devices get the next existing queue turn.
    for(const other of others)other.resume();updateWindowsControl();
    if(others.some(other=>other.busy&&!other.inFlight)){clearTimeout(queue.timer);queue.timer=null;}
  }
  window.__nativeWindowsBrightnessResult=result=>acceptWindowsSetting(windowsBrightness,result);
  window.__nativeWindowsAppearanceResult=result=>acceptWindowsSetting(windowsAppearance,result);
  $('#windowsEffect').onchange=event=>windowsAppearance.input('effect',Number(event.target.value));
  for(const [id,field] of [['windowsColor','color'],['windowsColor2','color2']]){const input=$('#'+id);input.oninput=input.onchange=event=>windowsAppearance.input(field,event.target.value);}
  $('#windowsApplyColor').onclick=()=>windowsAppearance.input('color',$('#windowsColor').value,true);
  $('[data-etab="advanced"]').addEventListener('click',()=>native('lightingRefresh'));
  const queueLocalSettings=event=>{const target=event.target;if(target?.closest?.('#keyboard .key,#numInputHome,#remapNumpad,#remapKeyboard,#remapDeviceChoice,.remap-modal,#numRemapApply,#numRemapReset,#kdRemapApply,#kdRemapReset,[data-os],#winLock,#systemSettingsStatus,[data-view],[data-nav],[data-shop-select],[data-shop-catalog]'))return;if(masterTargets().some(masterWindows)&&(target?.id==='bright'||target?.id==='speed'||target?.closest?.('#windowsAppearancePanel,#windowsColorControls')))return;queueSave();};
  document.addEventListener('click',queueLocalSettings);document.addEventListener('input',queueLocalSettings);document.addEventListener('change',queueLocalSettings);
  $('#mainColorWheel').addEventListener('pointerup',queueLocalSettings);
  $('#mainColorWheel').addEventListener('pointercancel',queueLocalSettings);
  window.__nativeSettingResult=(enabled,error,notify=true)=>{startupPending=false;state.startup=!!enabled;startupError=error||null;paintStartupControl();if(error&&notify)toast(error);};
  window.__saveFailed=()=>{lastPersistedJson=null;toast('Не удалось сохранить настройки на ПК')};
  window.__nativePresence=snapshot=>{
    const kd=!!snapshot.ok&&!!snapshot.kd,num=!!snapshot.ok&&!!snapshot.num;
    const layoutChanged=state.kd!==kd||state.num!==num;
    presence=snapshot;presenceReceived=true;
    state.kd=kd;state.num=num;
    window.__medvedNumInput?.presence(state.num,!!servicePresence.maintenance);
    window.__medvedKdRemap?.presence(state.kd,!!servicePresence.maintenance);
    if(layoutChanged){
      applyDevices();
      if(state.view==='keys'||state.view==='settings'||state.view==='firmware'||state.view==='macros'||state.view==='game')renderView(state.view);
    }else labelConnections();
    if(layoutChanged)displayShop.updateIndicators();
    queueNumRgbMirror();
  };
  function updateClockControl(){
    const button=$('#syncTime');if(!button)return;
    const kd=servicePresence.devices.filter(d=>d.target==='KD'&&d.connected);
    button.disabled=!!servicePresence.maintenance||kd.length!==1||!kd[0].ready;
    button.title=kd.length===1&&kd[0].clock?'Время и дата подтверждены клавиатурой':kd[0]?.clockError||'Передать клавиатуре текущее время и дату ПК';
  }
  let lastKdIndicators;
  window.__nativeService=snapshot=>{
    window.__nativeLcdSync?.(snapshot.lcd);
    servicePresence=clone(snapshot);const kd=servicePresence.devices.filter(item=>item.target==='KD'&&item.connected);
    observeSystemSettingsConnection(kd.length===1?kd[0]:null,!!snapshot.maintenance);
    window.__medvedNumInput?.presence(state.num,!!snapshot.maintenance);
    window.__medvedKdRemap?.presence(state.kd,!!snapshot.maintenance);
    window.__medvedStoreThemeFormat=kd.length===1?kd[0].themeFormat??0:0;
    const flags=kd.length===1?kd[0].keyIndicators??null:null;
    if(flags!==lastKdIndicators){
      lastKdIndicators=flags;
      const bit=mask=>flags===null?null:(flags&mask)!==0;
      const locks=Object.freeze({caps:bit(1),insert:bit(2),win:bit(4),fn:bit(16)});
      window.__medvedKdLocks=locks;
      window.dispatchEvent(new CustomEvent('medved-kd-locks',{detail:locks}));
    }
    const connection=kd.length===1?kd[0].connection:0;
    if(connection!==fnConnection){fnStatus='';fnConnection=connection;}
    const epoch=kd.length===1?kd[0].rgb?.profileEpoch??null:null;
    if(connection!==rgbConnection||epoch!==deviceProfileState.epoch){
      if(kdSaveWait)finishKdSave(kdSaveWait.requestId,Error('Подключение KD изменилось.'));
      if(kdSelectWait){kdSelectWait.reject(Error('Подключение KD изменилось.'));kdSelectWait=null;}
      const previousScope=rgbConnection+':'+deviceProfileState.epoch+':';
      if(connection!==rgbConnection){rgbUpload.disconnected(connection);windowsBrightness.reset(connection);windowsAppearance.reset(connection);}else rgbUpload.failSend();
      rgbSelection=null;rgbConnection=connection;rgbStatus='';directLevels.reset(connection);
      deviceProfileState={connection,epoch,eventRevision:0,revision:0,selected:null,objectRevisions:[0,0,0],persisting:false};
      for(const p of Object.values(profiles)){delete p.deviceConnection;delete p.deviceEpoch;delete p.deviceRevision;delete p.deviceReadError;}
      for(const key of deviceProfileObjects.keys())if(key.startsWith(previousScope)&&!key.startsWith(connection+':'+epoch+':'))deviceProfileObjects.delete(key);
    }
    if(kd.length===1)syncDeviceProfiles(kd[0]);
    directLevels.observe(kd.length===1?kd[0]:null);directLevels.resume();numRgb.resume();
    lightingUiBusy=false;resumeNumWindowsMode();labelConnections();updateFnUploadUi();updateWindowsControl();
    updateClockControl();updateMediaControls();readSystemSettings();
  };
  window.__desktop={exportData,exportRgbScene,persist,setWindowsMode,get canSaveData(){return !loading&&!settingsImportFailed},getLightingLayout:()=>({kd:$$('#keyboard .key').map(k=>k.dataset.uid),num:$$('#numpad .key').map(k=>k.dataset.uid)}),get presence(){return clone(presence)}};
  const badge=document.createElement('div');badge.id='localModeBadge';badge.textContent='Версия 1.0.1';
  badge.style.cssText='position:absolute;left:26px;top:67px;font-size:9px;letter-spacing:.08em;color:var(--muted);pointer-events:none';$('.topbar').appendChild(badge);
  const style=document.createElement('style');style.textContent='.toast{bottom:18px}.device-panel.none::after{content:attr(data-empty-state)}button:disabled{opacity:.4;cursor:default}.range.disabled{opacity:.45}.range input:disabled{cursor:default}.iconbtn:focus-visible,.nav:focus-visible,.btn:focus-visible{outline:2px solid var(--accent);outline-offset:2px}';document.head.appendChild(style);
  loading=false;applyDevices();syncScopeUi();
  if(numStateDeferred){const deferred=numStateDeferred;numStateDeferred=null;observeNumRgbState(deferred.value,deferred.operation);}
  if(window.__nativeRecovery)setTimeout(()=>toast('Настройки восстановлены из резервной копии'),500);
  window.__medvedDesktopStartup={
    data:()=>({
      general:{tray:state.tray,numModel:state.numModel},
      macros:{library:state.macros.map(m=>({id:m.id,macro20Bindings:{NUM:m.macro20Bindings?.NUM}}))}
    }),
    saveMigratedSettings:()=>{if(fnMigrated||profilesMigrated)persist();}
  };
})();
