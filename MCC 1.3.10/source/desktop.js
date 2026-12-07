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
  let linkedNumDraft=null;
  let appliedCustomProfiles=0;
  const lightingEditRevisions=[0,0,0];
  // Session-only: a saved draft becomes the preview only after an editor action.
  const previewEdits=[0,0,0];
  const unreadPreview={snapshot:null,enabled:false,brightness:0,speed:4,name:'Состояние не прочитано'};
  const previewReadback={KD:unreadPreview,NUM:unreadPreview};
  let failedKdPreviewRecord=null;
  // Scale the light itself, not the whole key: legends remain white.
  setColorVars = function(el,prefix,color,k) {
    const power=Math.max(0,Math.min(1,k)),rgb=rgbParts(color);
    originalColorVars(el,prefix,rgbToHex(...rgb.map(channel=>channel*power)),power);
  };
  applyLighting = function() {
    linkedNumDraft=null;
    $$('#keyboard .key,#numpad .key').forEach(key=>key.style.setProperty('--previewBrightness',effectForegroundPower(key.dataset.uid,effectiveConfigForKey(key))));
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
  const generalKeys = ['numModel','numSide','lcd','fwTab','fwFileKD','fwFileNUM','appTheme','syncAppThemeWithWindows','storeTheme'];
  const savedTray = window.__nativeConfig?.schema === 1 ? window.__nativeConfig.general?.tray : undefined;
  state.automaticUpdateChecks=window.__nativeConfig?.schema!==1||window.__nativeConfig.general?.automaticUpdateChecks!==false;
  let hasTrayPreference = typeof savedTray === 'boolean';
  Object.assign(state, {kd:false, num:false, startup: !!window.__nativeStartup, tray:hasTrayPreference ? savedTray : window.__nativeDefaultTray === true,masterBrightness:5,masterSpeed:4,appTheme:'dark',syncAppThemeWithWindows:false});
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
    const linkedBefore=medvedJoinedPreview();
    const rows={};
    for(const target of ['KD','NUM']){
      const owner=target==='KD'?confirmedKdLightingOwner(directLevelsDevice()):null;
      const windows=target==='KD'?(owner?owner==='windows':kdWindowsMode()):numWindowsMode()&&numWindowsActive();
      if(!windows){rows[target]=null;continue;}
      const candidates=lightingRows().filter(row=>row.target===target),row=candidates.length===1?candidates[0]:null;
      const hex=value=>/^#[0-9a-f]{6}$/i.test(value||'');
      const effect=row?.effect,primary=row?.usesAccent?row?.accentColor:row?.color;
      const sourceConfirmed=(target==='KD'?owner==='windows':numWindowsActive())&&row?.enabled===true&&servicePresence.windowsLighting?.globalEnabled===true;
      const known=sourceConfirmed&&row?.known===true&&row.appearanceKnown===true&&[0,1,2,4,5,6].includes(effect)&&
        (effect===2||hex(primary))&&(![4,5,6].includes(effect)||hex(row.color2))&&row.brightnessKnown===true;
      rows[target]={active:true,known,appearanceKnown:known,effect,color:row?.color??null,color2:row?.color2??null,
        usesAccent:!!row?.usesAccent,accentColor:row?.usesAccent?row.accentColor:null,
        brightness:row?.brightness??null,brightnessKnown:row?.brightnessKnown===true,speed:row?.speed??null,mode:row?.mode??null};
    }
    const stamp=JSON.stringify(rows);if(stamp===windowsPreviewStamp)return;
    const sourceChanged=['KD','NUM'].some(target=>!!windowsPreviewRows[target]!==!!rows[target]);
    windowsPreviewStamp=stamp;windowsPreviewRows=rows;window.__windowsPreview.enabled=!!(rows.KD||rows.NUM);
    if(sourceChanged){window.__appPerformance?.reset();syncAnimationEngines();}
    if(linkedBefore!==medvedJoinedPreview())refreshNumPreview();
    window.__gpuPreview?.refreshWindows();
  }
  const defaultLighting = lightingSnapshot();delete defaultLighting.windowsLightSync;
  for(const uid of medvedNumRgbMap.slots){
    const config=cloneLightingConfig(defaultLighting);
    config.color='#000000';
    defaultLighting.keyLighting[uid]=config;
  }
  const defaultMacros = clone(state.macros);
  let profiles = {};
  const fnUpload=new MedvedFnUploadState();
  const rgbUpload=new MedvedRgbUploadState();
  let rgbStatus='',rgbConnection=0,cachedLightingDirty=false,dirtyProfiles=[],deferredDirtyCheck=false;
  let rgbReset=null;
  let rgbSelection=null,rgbSelectionId=0;
  let deviceProfileState={connection:0,epoch:null,eventRevision:0,revision:0,selected:null,objectRevisions:[0,0,0],persisting:false};
  const deviceProfileObjects=new Map();
  let numReadback={connection:0,epoch:0,scenes:0,controls:0,edits:0};
  function numReadbackCurrent(){
    return !!numRgb.state?.Supported&&numReadback.connection===numRgb.connection&&numReadback.epoch===numRgb.state.Epoch;
  }
  function numSceneEdited(index){
    return numReadbackCurrent()&&(!!(numReadback.edits&(1<<index))||profiles[index+1]?.numUserDraft===true);
  }
  function numWriteMask(){
    if(!numReadbackCurrent())return 0;
    return [1,2,3].reduce((mask,i)=>profiles[i]?.numUserDraft?mask|1<<(i-1):mask,
      numRgb.state.ValidMask|numReadback.edits);
  }
  function numReadbackCanRetryWrite(actual){
    return !!actual?.Supported&&!actual.ObjectJob&&(actual.Error===1||actual.Error===3);
  }
  const installedEffectNames=new WeakMap();
  let linkedRgbBusy=false,kdSaveWait=null,kdSelectWait=null,numStateDeferred=null;
  let numMirrorQueued=false,numMirrorStatus='';
  let pairedNumScene=null;
  let editingNumPreview=null;
  const numMirrorScenes=new WeakMap();
  const kdSaveReceiptDeadline=32000;
  const numRgb=new MedvedNumRgb({
    windowsBlocksRgb:numWindowsBlocksRgb,
    send:message=>{if(!window.chrome?.webview?.postMessage)throw Error('Связь с приложением недоступна.');native(message.command,message);},
    blocked:()=>loading||settingsImportFailed||linkedRgbBusy||!!rgbUpload.active||!!rgbSelection||directLevels.busy||!!fnUpload.active||kdLightingBusy()||!!servicePresence.maintenance,
    changed:()=>{if(!loading){renderSaveState(cachedLightingDirty);directLevels.resume();}},
    stateChanged:observeNumRgbState,
    notify:message=>{if(!loading){renderSaveState(cachedLightingDirty);toast(message);}}
  });
  window.__nativeNumRgbState=message=>{
    const independent=!medvedJoinedPreview(),before=independent&&numPreviewSnapshot(),levels=independent&&numPreviewControls();
    const source=independent&&numPreviewSourceId(),current=numWindowsCurrent(),preferred=numWindowsPreferred();
    numRgb.accept(message);
    refreshNumReadback();
    if(independent&&(source!==numPreviewSourceId()||before!==numPreviewSnapshot()||levels!==numPreviewControls()))refreshNumPreview();
    window.__medvedNumInput?.connection(numRgb.connection);resumeNumWindowsMode();queueNumRgbMirror();
    if(current!==numWindowsCurrent()||preferred!==numWindowsPreferred())updateWindowsControl();
  };
  const sameControls=(a,b)=>a?.brightness===b?.brightness&&a?.speed===b?.speed;
  const supportsLayers3=target=>target==='KD'?directLevelsDevice()?.rgb?.layersV3===true:numRgb.state?.LayersV3===true;
  window.__supportsLayers3=supportsLayers3;
  const kdEncoded=new WeakMap();
  function kdBytes(snapshot,seed){
    const previous=kdEncoded.get(snapshot);
    if(previous?.seed===seed)return previous.bytes;
    // Include local extended settings when comparing drafts, also on an older device.
    const bytes=medvedEncodeRgbProfile({...medvedKdRgbMap,schema:3},snapshot,seed);
    kdEncoded.set(snapshot,{seed,bytes});
    return bytes;
  }
  function importNumScene(object,snapshot){
    const decoded=medvedDecodeNumRgbProfile(object,snapshot);
    if(object[0]===2)clearExtendedSettings(decoded.snapshot,'NUM');
    // Only NUM key records change. Previously encoded KD bytes remain valid
    // for this snapshot, with the original seed check in kdBytes.
    const cached=kdEncoded.get(snapshot);
    if(cached)kdEncoded.set(decoded.snapshot,cached);
    return decoded;
  }
  function clearExtendedSettings(snapshot,target){
    const prefs=snapshot.previewReactions;
    for(const entries of [snapshot.previewBackgrounds,prefs?.base,prefs?.layer,prefs?.modes,prefs?.preserved]){
      if(entries)for(const key of Object.keys(entries))if(key===target||key.startsWith(target+':'))delete entries[key];
    }
  }
  const kdSceneDirty=p=>!!p.overlayMigrationRequired||!medvedRgbBytesEqual(kdBytes(p.draft,p.rgbSeeds.kd),kdBytes(p.saved,p.savedRgbSeeds.kd));
  function profileDirty(p){
    if(!p)return false;
    if(p.numUserDraft===true||p.lightingEdits)return true;
    try{return kdSceneDirty(p)||p.draft.light!==p.saved.light||!sameControls(p.controls,p.savedControls)||medvedNumRgbDirty(p);}
    catch(error){return true;} // Keep an invalid draft visible; Apply shows the codec error.
  }
  const lightingDirtyProfiles=()=>[1,2,3].filter(i=>profileDirty(profiles[i]));
  const linkedTargets=()=>state.sync&&state.kd&&state.num;
  const profileBit=i=>1<<(i-1);
  function confirmedCustom(i){
    if(appliedCustomProfiles&profileBit(i))return true;
    const p=profiles[i],actual=numRgb.state;
    const kd=deviceProfileObjects.get(deviceProfileState.connection+':'+deviceProfileState.epoch+':'+(i-1));
    return !!(kd&&!medvedWholeRgbScene(kd.object)||actual?.Profiles?.[i-1]&&!medvedWholeRgbScene(actual.Profiles[i-1])||
      !kd&&p&&!medvedWholeRgbScene(kdBytes(p.saved,p.savedRgbSeeds.kd))||
      !actual?.Profiles?.[i-1]&&p&&!medvedWholeRgbScene(p.numSavedScene));
  }
  function draftCustom(i){
    const p=profiles[i];
    if(typeof p?.customLighting==='boolean')return p.customLighting;
    if(confirmedCustom(i))return true;
    return !!p&&(!medvedWholeRgbScene(kdBytes(p.draft,p.rgbSeeds.kd))||
      !medvedWholeRgbScene(medvedNumRgbBytes(p.draft,p.rgbSeeds.num,p.numDefaults,3)));
  }
  const customMask=()=>[1,2,3].reduce((mask,i)=>mask|(draftCustom(i)?profileBit(i):0),0);
  const pairedProfile=i=>linkedTargets()&&!draftCustom(i)&&!confirmedCustom(i);
  window.__rgbWholePreview=()=>!draftCustom(state.profile);
  window.__rgbSharedMotion=()=>{
    const pair=displayedNumPair();
    if(!pair?.independentScenes||!pair.sharedBaseMotion||pair.profile!==state.profile-1)return false;
    if(window.__rgbProfiles.controls(state.profile,'KD').speed!==window.__rgbProfiles.controls(state.profile,'NUM').speed)return false;
    // The device acknowledges the saved pair. A pending edit can already change what the preview draws.
    const edits=previewEdits[state.profile-1],kdRead=displayedReadback('KD');
    let kd=kdRead?.object,num=pair.scene;
    if(edits){
      const current=profiles[state.profile],draft=lightingSnapshot();
      try{
        if(edits&1)kd=kdBytes(draft,current.rgbSeeds.kd);
        if(edits&2)num=medvedNumRgbBytes(draft,current.rgbSeeds.num,current.numDefaults,3);
      }catch{return false;}
    }
    return medvedMatchingBaseMotion(kd,num);
  };
  window.__checkWholeRgbEffect=()=>{
    const p=profiles[state.profile],snapshot=lightingSnapshot();
    if(state.kd&&!medvedWholeRgbScene(kdBytes(snapshot,p.rgbSeeds.kd))||
        !linkedTargets()&&state.num&&!medvedWholeRgbScene(medvedNumRgbBytes(snapshot,p.rgbSeeds.num,p.numDefaults,3)))
      p.customLighting=true;
  };
  function displayedNumPair(){
    return linkedTargets()&&pairedNumScene?.side===state.numSide&&pairedNumScene.kdConnection===rgbConnection&&
      pairedNumScene.numEpoch===numRgb.state?.Epoch&&pairedNumScene.profile===deviceProfileState.selected?pairedNumScene:null;
  }
  function separateNumProfile(){
    const actual=numRgb.state;
    return state.kd&&state.num&&actual?.Supported&&actual.Profiles?.[actual.Selected]&&(actual.ValidMask&(1<<actual.Selected))&&actual.Selected+1!==state.profile
      ?profiles[actual.Selected+1]:null;
  }
  function editingCurrentNumSlot(){
    return numSceneEdited(state.profile-1)||editingNumPreview&&editingNumPreview.connection===numRgb.connection&&
      editingNumPreview.kd===rgbConnection&&editingNumPreview.profile===state.profile;
  }
  function independentNumPair(){
    if(!pairedNumScene?.independentScenes||pairedNumScene.profile!==state.profile-1||
      !medvedJoinedOverlayPreview()||(profiles[state.profile].lightingEdits&2)||editingCurrentNumSlot())return null;
    return displayedNumPair();
  }
  function numPreviewSnapshot(){
    if(medvedJoinedPreview()){
      if(!linkedNumDraft)linkedNumDraft=medvedNumDraftPreview(state);
      return linkedNumDraft;
    }
    const pair=independentNumPair();
    if(pair)return pair.snapshot;
    if(editingCurrentNumSlot())return null;
    return separateNumProfile()?.draft??null;
  }
  function numPreviewUnlit(){
    if(medvedJoinedPreview()||independentNumPair()||window.__windowsPreview?.forDevice('NUM')?.active||numSceneEdited(state.profile-1))return false;
    if(!numReadbackCurrent())return true;
    const actual=numRgb.state,slot=editingCurrentNumSlot()?state.profile-1:actual.Selected,bit=1<<slot;
    return !(actual.ValidMask&numReadback.scenes&bit)||!actual.Profiles?.[slot]||!state.kd&&slot!==state.profile-1;
  }
  let unlitNumControls={brightness:5,speed:4,enabled:false};
  function numPreviewControls(){
    const pair=independentNumPair();
    if(pair)return pair;
    const separate=editingCurrentNumSlot()?null:separateNumProfile();
    if(!numPreviewUnlit())return separate?.numControls??null;
    const controls=(separate??profiles[state.profile])?.numControls;
    const brightness=controls?.brightness??5,speed=controls?.speed??4;
    if(unlitNumControls.brightness!==brightness||unlitNumControls.speed!==speed)
      unlitNumControls={brightness,speed,enabled:false};
    return unlitNumControls;
  }
  function refreshNumPreview(){
    if(loading)return;
    if(document.hidden){lightingPaintPending=true;return;}
    applyLighting();updateMasterPreview();
  }
  function displayedReadback(device){
    if(!(device==='KD'?state.kd:state.num)||window.__windowsPreview?.forDevice(device)?.active)return null;
    return previewEdits[state.profile-1]&(device==='KD'?1:2)?null:previewReadback[device];
  }
  window.__rgbPreviewSnapshot=device=>{
    const read=displayedReadback(device);
    if(read)return read.snapshot;
    return device==='NUM'?numPreviewSnapshot():null;
  };
  window.__lightingPreviewCaption=effect=>{
    const target=editTargets().find(device=>device==='KD'?state.kd:state.num);
    if(!target||window.__windowsPreview?.forDevice(target)?.active)return '';
    const read=displayedReadback(target);
    return read?(target==='KD'?'KD87A':'NumPad')+' · '+read.name:'Черновик · '+effect;
  };
  function updateReadbackPreview(device,object,snapshot,enabled,brightness,speed){
    const old=previewReadback[device];
    if(!object&&old===unreadPreview||object===old.object&&enabled===old.enabled&&brightness===old.brightness&&speed===old.speed)return;
    previewReadback[device]=object?{object,snapshot,enabled,brightness,speed,
      name:enabled?(medvedInstalledEffects(object,device==='KD'?85:21)||'Эффект не определён'):'Подсветка выключена'}:unreadPreview;
    if(!displayedReadback(device)||loading)return;
    if(document.hidden){lightingPaintPending=true;return;}
    applyLighting();syncScopeUi();updateMasterPreview();
  }
  function refreshKdReadback(){
    const kd=directLevelsDevice(),rgb=kd?.rgb,slot=rgb?.selected,p=profiles[slot+1];
    if(!kd?.ready||kd.error||!rgb?.profilesSupported||!profilesStateReady(rgb)||!p||p.deviceReadError||
       !rgb.profileObjectRevisions[slot]||p.deviceRevision!==rgb.profileObjectRevisions[slot]||p.deviceEpoch!==rgb.profileEpoch||p.deviceConnection!==kd.connection){
      updateReadbackPreview('KD',null);return;
    }
    const record=deviceProfileObjects.get(kd.connection+':'+rgb.profileEpoch+':'+slot);
    updateReadbackPreview('KD',record!==failedKdPreviewRecord&&record?.revision===p.deviceRevision?record.object:null,p.saved,rgb.profilePower[slot],rgb.profileBrightness[slot],rgb.profileSpeed[slot]);
  }
  function refreshNumReadback(){
    const pair=displayedNumPair();
    if(pair){updateReadbackPreview('NUM',pair.scene,pair.snapshot,pair.enabled,pair.brightness,pair.speed);return;}
    const actual=numRgb.state,slot=actual?.Selected,p=profiles[slot+1];
    if(!actual||!numReadbackCurrent()||actual.Error||!(numReadback.scenes&actual.ValidMask&(1<<slot))||!p){
      updateReadbackPreview('NUM',null);return;
    }
    updateReadbackPreview('NUM',p.numSavedScene,p.saved,actual.Enabled[slot],actual.Brightness[slot],actual.Speed[slot]);
  }
  function numPreviewSourceId(){
    if(medvedJoinedPreview())return 'pair:'+state.profile+':'+state.numSide;
    const pair=independentNumPair();
    if(pair)return 'num:'+(pair.numProfile+1);
    if(numPreviewUnlit())return 'num:unlit';
    return 'num:'+(numPreviewSnapshot()?numRgb.state.Selected+1:state.profile);
  }
  window.__numPreviewSourceId=numPreviewSourceId;
  window.__editNumPreview=kind=>{
    const p=profiles[state.profile],selected=activeScopeUids();
    const targets=kind==='overlay'&&medvedJoinedOverlayPreview()?['KD','NUM']:masterTargets();
    for(const device of targets)previewEdits[state.profile-1]|=device==='KD'?1:2;
    lightingEditRevisions[state.profile-1]++;
    if(selected.length&&kind!=='levels'&&kind!=='overlay'){
      // Capture an explicitly edited whole effect before the first local key edit.
      if(p.lightingEdits&&medvedJoinedPreview()){
        const scene=medvedNumRgbFromKd(Array.from(kdBytes(lightingSnapshot(),p.rgbSeeds.kd)),state.numSide);
        const decoded=importNumScene(scene,lightingSnapshot());
        for(const uid of medvedNumRgbMap.slots){
          state.keyLighting[uid]=decoded.snapshot.keyLighting[uid];delete state.keyColors[uid];
        }
        state.previewBackgrounds=decoded.snapshot.previewBackgrounds;
        state.previewReactions=decoded.snapshot.previewReactions;
        p.numControls={...p.controls,enabled:state.light};p.numDefaults=decoded.defaults;p.rgbSeeds.num=decoded.seed;
        p.numUserDraft=true;
      }
      p.customLighting=true;
    }else if(!selected.length&&kind==='effect')p.customLighting=false;
    for(const target of targets)p.lightingEdits=(p.lightingEdits||0)|(target==='KD'?1:2);
    if(state.num&&targets.includes('NUM')&&numReadbackCurrent()&&!numWindowsMode()){
      const index=state.profile-1,bit=1<<index;
      if(!(numRgb.state.ValidMask&bit)&&!numSceneEdited(index)){
        const profile=profiles[state.profile];
        if(!profile.numUserDraft){
          for(const uid of medvedNumRgbMap.slots){
            state.keyLighting[uid]=clone(defaultLighting.keyLighting[uid]);
            delete state.keyColors[uid];
          }
          clearExtendedSettings(state,'NUM');
        }
        numReadback.edits|=bit;
        profile.numUserDraft=true;
      }
    }
    if(!medvedJoinedPreview()&&numPreviewSnapshot()&&targets.includes('NUM'))
      editingNumPreview={connection:numRgb.connection,kd:rgbConnection,profile:state.profile};
  };
  function effectLevels(device){
    const profile=profiles[state.profile];
    return device==='NUM'&&!medvedJoinedPreview()?profile.numControls:profile.controls;
  }
  function setEffectLevels(device,values){
    const controls=effectLevels(device);
    for(const field of ['brightness','speed'])if(values[field]!==undefined){
      controls[field]=values[field];
      if(controls===profiles[state.profile].controls)state[field==='brightness'?'masterBrightness':'masterSpeed']=values[field];
    }
  }
  window.__rgbProfiles={get selected(){return state.profile;},effectLevels,setEffectLevels,
    effectSettings:()=>profiles[state.profile].effectSettings||={version:2},controls(index,device='KD'){
    const read=index===state.profile&&displayedReadback(device);
    if(read)return read;
    const p=profiles[index];
    if(device==='NUM'&&!(index===state.profile&&medvedJoinedPreview()))return (index===state.profile&&numPreviewControls())||p?.numControls||{brightness:5,speed:4,enabled:true};
    return {...(index===state.profile?{brightness:state.masterBrightness,speed:state.masterSpeed}:p?.controls??{brightness:5,speed:4}),enabled:index===state.profile?state.light:p?.draft.light??true};
  }};
  function editTargets(){
    const selected=activeScopeUids(),targets=[];
    if(state.kd&&selected.some(uid=>uid.startsWith('KD:')))targets.push('KD');
    if(state.num&&selected.some(uid=>uid.startsWith('NUM:')))targets.push('NUM');
    if(selected.length)return targets;
    return state.kd&&state.num?['KD','NUM']:!state.kd&&state.num?['NUM']:['KD'];
  }
  function windowsTargets(){
    if(linkedTargets())return ['KD','NUM'];
    const selected=activeScopeUids().length?editTargets():[];
    return selected.length?selected:!state.kd&&state.num?['NUM']:['KD'];
  }
  const masterTargets=()=>kdWindowsMode()||numWindowsMode()?windowsTargets():editTargets();
  const powerTargets=()=>(linkedTargets()?['KD','NUM']:masterTargets()).filter(target=>!masterWindows(target));
  function editorPower(target){
    const read=target&&displayedReadback(target);
    if(read&&read!==unreadPreview)return read.enabled;
    return target==='NUM'?profiles[state.profile].numControls.enabled:state.light;
  }
  function pairedApply(){
    return pairedProfile(state.profile)&&![1,2,3].some(i=>profiles[i].lightingEdits&&
      (draftCustom(i)||confirmedCustom(i)));
  }
  function rgbApplyTargets(){
    if(pairedApply())return ['KD'];
    if(activeScopeUids().length&&(kdWindowsMode()||numWindowsMode()))return editTargets();
    const edits=[1,2,3].reduce((mask,i)=>mask|(profiles[i].lightingEdits||0),0);
    return edits?[...(state.kd&&(edits&1)?['KD']:[]),...(state.num&&(edits&2)?['NUM']:[])]:editTargets();
  }
  window.__rgbEditTargets=()=>medvedJoinedPreview()&&!activeScopeUids().length?['KD']:masterTargets();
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
    if(!supportsLayers3(target))for(let i=1;i<=PROFILE_COUNT;i++){
      if(target==='NUM'&&!(numWriteMask()&(1<<(i-1))))continue;
      if(medvedNeedsLayers3(profiles[i]?.draft,target))
        return {target,ready:false,reason:target+' · Профиль '+i+'. Для записи этих настроек устройство должно подтвердить поддержку двухслойной подсветки.'};
    }
    if(target==='KD'){
      const rows=servicePresence.devices.filter(d=>d.target==='KD'&&d.connected),device=rows.length===1?rows[0]:null,rgb=device?.rgb;
      const reason=rows.length>1?'Подключено несколько KD; для применения оставьте одну.':!device?servicePresence.error||'Устройство KD не подключено.':
        device.error||rgb?.profileReadError||(!device.ready?'Сеанс KD ещё не подтверждён.':!rgb?.supported?'Поддержка RGB KD не подтверждена.':
        kdWindowsMode()?'Подсветкой KD управляет Windows; применение MEDVED недоступно.':
        device.lighting?.pending?'Дождитесь подтверждения режима подсветки KD.':
        device.lighting?.supported&&device.lighting.known===false?'Клавиатура ещё не подтвердила режим подсветки.':
        !profilesReadReady(rgb)?rgb.profileReadError||Object.values(profiles).find(p=>p.deviceReadError)?.deviceReadError||'Чтение сохранённых RGB-профилей KD ещё не завершено.':'');
      return {target,device,ready:!reason,reason:reason?'KD: '+reason:''};
    }
    const actual=numRgb.state;
    const reason=!state.num?'Устройство NumPad не подключено.':!actual?numRgb.error||'Состояние RGB NumPad ещё не прочитано.':
      !actual.Supported?numRgb.error||actual.Message||'Поддержка схем MEDVED не подтверждена.':
      numWindowsBlocksRgb()?'Управление подсветкой NumPad со стороны МЕДВЕДЬ не подтверждено.':
      actual.ObjectJob?'NumPad ещё выполняет запись RGB.':actual.Error&&!numReadbackCanRetryWrite(actual)?'Ошибка RGB NumPad '+actual.Error+'. Применение сейчас недоступно.':
      !numRgb.ready&&!numReadbackCanRetryWrite(actual)||!numReadbackCurrent()||(actual.ValidMask&~numReadback.scenes)!==0?'Состояние RGB NumPad не подтверждено.':
      !(numWriteMask()&(1<<(state.profile-1)))?'Профиль NumPad пуст. Выберите подсветку для этого профиля.':'';
    return {target,ready:!reason,reason:reason?'NumPad: '+reason:''};
  }
  function kdRgbApplyError(error){
    const reasons={unconfirmed:'Клавиатура не подтвердила запись RGB. Черновик сохранён для повторного применения.',
      owner_unconfirmed:'Клавиатура ещё не подтвердила режим подсветки.',
      timeout:'Истекло время ожидания подтверждения записи RGB. Черновик сохранён для повторного применения.',
      reactive_patterns_unsupported:'Подключённая KD не поддерживает эффекты второго слоя «Крест» и «Капля».',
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
    if(numReadback.connection!==numRgb.connection||numReadback.epoch!==value.Epoch)
      numReadback={connection:numRgb.connection,epoch:value.Epoch,scenes:0,controls:0,edits:0};
    numReadback.scenes&=value.ValidMask;
    numReadback.controls&=value.ValidMask;
    rememberProfile();
    let changed=false,activeSceneChanged=false,activeControlsChanged=false;
    for(let i=0;i<3;i++){
      if(!(value.ValidMask&(1<<i)))continue;
      const p=profiles[i+1],object=value.Profiles?.[i];
      const bit=1<<i,firstScene=!(numReadback.scenes&bit),firstControls=!(numReadback.controls&bit);
      if(!object)numReadback.scenes&=~bit;
      if(object&&(firstScene||!medvedRgbBytesEqual(object,p.numSavedScene))){
        numReadback.scenes&=~bit;
        const importFirst=firstScene&&!p.effectSettings;
        const current=importFirst?null:medvedNumRgbBytes(p.draft,p.rgbSeeds.num,p.numDefaults,p.numSavedScene[0]);
        const useDeviceScene=importFirst||medvedRgbBytesEqual(current,p.numSavedScene)&&
          (p.numSavedScene[0]===3||!medvedNeedsLayers3(p.draft,'NUM'))&&!medvedRgbBytesEqual(current,object);
        const decoded=importNumScene(object,p.saved);
        p.saved=decoded.snapshot;p.savedRgbSeeds.num=decoded.seed;p.numSavedScene=object;
        if(useDeviceScene){
          const draft=importNumScene(object,p.draft);
          p.draft=draft.snapshot;p.rgbSeeds.num=draft.seed;p.numDefaults=draft.defaults;
          delete p.numUserDraft;numReadback.edits&=~bit;
          activeSceneChanged||=i+1===state.profile;
        }
        numReadback.scenes|=bit;changed=true;
      }
      const controls={brightness:value.Brightness[i],speed:value.Speed[i],enabled:value.Enabled[i]};
      if(firstControls||!medvedNumControlsEqual(controls,p.savedNumControls)){
        if(!numRgb.hasPending&&(firstControls&&!p.effectSettings||medvedNumControlsEqual(p.numControls,p.savedNumControls))){
          p.numControls={...controls};activeControlsChanged||=i+1===state.profile;
        }
        p.savedNumControls=controls;numReadback.controls|=bit;changed=true;
      }
    }
    const next=!state.kd&&!directLevelsDevice()&&(value.ValidMask&(1<<value.Selected))?value.Selected+1:state.profile;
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
      const first=p.deviceConnection!==deviceProfileState.connection||p.deviceEpoch!==deviceProfileState.epoch||!p.deviceRevision;
      const localKdEdit=!!(p.lightingEdits&1),importFirst=first&&!p.effectSettings&&!localKdEdit;
      const current=importFirst?null:kdBytes(p.draft,p.rgbSeeds.kd);
      const useDeviceScene=importFirst||!localKdEdit&&!kdSceneDirty(p)&&!(record.object[0]===2&&medvedNeedsLayers3(p.draft,'KD'))&&
        !medvedRgbBytesEqual(current,record.object);
      const decoded=medvedDecodeRgbProfile(medvedKdRgbMap,record.object,p.saved);
      if(record.object[0]===2)clearExtendedSettings(decoded.snapshot,'KD');
      p.overlayMigrationRequired=decoded.overlayCanonicalized;
      p.saved=decoded.snapshot;p.saved.light=rgb.profilePower[profile];
      p.savedRgbSeeds.kd=decoded.seed;
      if(useDeviceScene){
        const draft=medvedDecodeRgbProfile(medvedKdRgbMap,record.object,p.draft);
        if(record.object[0]===2)clearExtendedSettings(draft.snapshot,'KD');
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
    const firstControls=!deviceProfileState.eventRevision,previousObjects=deviceProfileState.objectRevisions;
    deviceProfileState={connection:device.connection,epoch:rgb.profileEpoch,eventRevision:rgb.profileEventRevision,revision:rgb.profileRevision,selected:rgb.selected,objectRevisions:[...rgb.profileObjectRevisions],persisting:!!rgb.profilePersisting};
    let anyMasterChanged=false;
    for(let i=0;i<3;i++){
      const p=profiles[i+1],localKdEdit=!!(p.lightingEdits&1);
      const cleanControls=firstControls&&!p.effectSettings&&!localKdEdit||sameControls(p.controls,p.savedControls);
      const cleanPower=!previousObjects[i]&&!localKdEdit||p.draft.light===p.saved.light;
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
    refreshKdReadback();
    queueNumRgbMirror();
  };
  function setNumMirrorStatus(text){
    if(numMirrorStatus===text)return false;
    numMirrorStatus=text;renderSaveState(cachedLightingDirty);
    return true;
  }
  window.__nativeGmsPair=value=>{
    const previous=independentNumPair(),previousMotion=pairedNumScene?.sharedBaseMotion;
    linkedNumDraft=null;
    pairedNumScene=null;
    if(value?.active&&Array.isArray(value.scene)&&value.scene.length===512){
      try{
        const decoded=medvedDecodeNumRgbProfile(value.scene,defaultLighting);
        pairedNumScene={...value,snapshot:decoded.snapshot};
      }catch{ /* Keep the independently read NumPad profile if this scene cannot be decoded. */ }
    }
    refreshNumReadback();
    if(previous||independentNumPair()||previousMotion!==pairedNumScene?.sharedBaseMotion)refreshNumPreview();
    if((pairedProfile(state.profile)||pairedNumScene?.independentScenes)&&setNumMirrorStatus(value?.message||''))return;
    if(!document.hidden)paintInstalledEffects();
  };
  const publishPairChoice=()=>native('gmsPair',{enabled:!!state.sync,side:state.numSide,customProfiles:appliedCustomProfiles});
  function queueNumRgbMirror(){
    if(numMirrorQueued||loading||!linkedTargets())return;
    numMirrorQueued=true;
    queueMicrotask(()=>{numMirrorQueued=false;syncNumRgbFromKd();});
  }
  async function syncNumRgbFromKd(){
    if(!pairedProfile(state.profile)||rgbApplyBusyReason())return;
    const kd=directLevelsDevice(),rgb=kd?.rgb,actual=numRgb.state;
    const numPolicy=numWindowsPolicy();
    const windowsClaim=systemLightingUnavailable()?numWindowsBlocksRgb():numWindowsPreferred();
    if(numPolicy.globalEnabled===false){
      const kdOwner=confirmedKdLightingOwner(kd),numActive=numWindowsActive();
      if(actual?.LayersV3&&pairedNumScene?.side===state.numSide&&kdOwner==='medved'&&!numActive){
        setNumMirrorStatus(pairedNumScene.message);
        return;
      }
      if(numActive||kdOwner==='windows'||windowsClaim||numPolicy.enabled===true||
          (kdWindowsRow()?.enabled===true&&kdOwner!=='medved')){
        setNumMirrorStatus('синхронизация RGB MEDVED приостановлена на время отключения освещения Windows.');
        return;
      }
    }
    if(kdWindowsMode()||windowsClaim){
      setNumMirrorStatus('синхронизация RGB MEDVED приостановлена, подсветкой управляет Windows.');
      return;
    }
    if(rgb?.layersPending)return;
    if(actual?.LayersV3){
      if(rgb?.supported&&!rgb.layersV3)setNumMirrorStatus('Для временной пары KD87A должна подтвердить поддержку схемы 3.');
      return;
    }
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
    if(record.object[0]===3){
      setNumMirrorStatus('Для синхронизации этого профиля NumPad должен подтвердить поддержку схемы 3.');
      return;
    }
    try{
      let cached=numMirrorScenes.get(record.object);
      if(!cached||cached.side!==state.numSide){
        cached={side:state.numSide,scene:medvedNumRgbFromKd(record.object,state.numSide)};
        numMirrorScenes.set(record.object,cached);
      }
      const scene=cached.scene;
      if(actual.Selected===profile&&(actual.ValidMask&(1<<profile))&&
        actual.Brightness[profile]===brightness&&actual.Speed[profile]===speed&&actual.Enabled[profile]===enabled&&
        medvedRgbBytesEqual(actual.Profiles?.[profile],scene)){
        setNumMirrorStatus('параметры профиля согласованы с KD87A.');
        return;
      }
      setNumMirrorStatus('для сохранения выбранного профиля нажмите «Применить».');
    }catch(error){
      setNumMirrorStatus(error.message||'синхронизация подсветки не подтверждена.');
    }
  }
  function directLevelsDevice(){const kd=servicePresence.devices.filter(d=>d.target==='KD'&&d.connected);return kd.length===1?kd[0]:null;}
  function confirmedKdLightingOwner(device){
    const lighting=device?.lighting;
    if(!device?.ready||device.error||!lighting?.known||lighting.pending||lighting.error)return null;
    return ['windows','medved'].includes(lighting.owner)?lighting.owner:null;
  }
  function windowsRow(target){const rows=lightingRows().filter(row=>row.target===target);return rows.length===1?rows[0]:null;}
  function kdWindowsRow(){return windowsRow('KD');}
  function systemLightingUnavailable(){return servicePresence.windowsLighting?.supported===false;}
  function kdWindowsMode(){const kd=directLevelsDevice(),row=kdWindowsRow(),global=servicePresence.windowsLighting?.globalEnabled;if(systemLightingUnavailable())return confirmedKdLightingOwner(kd)==='windows';if(global===false||row?.known&&row.enabled===false)return false;return kd?.lighting?.known&&kd.lighting.enabled===true||global===true&&row?.known&&row.enabled===true;}
  function kdLightingBusy(){return lightingUiBusy||!!servicePresence.windowsLighting?.pending||!!directLevelsDevice()?.lighting?.pending;}
  function numWindowsCurrent(){return numWindows.connection===numRgb.connection&&numWindows.state?.Supported===true&&(!numRgb.state?.Supported||numWindows.epoch===numRgb.state.Epoch);}
  function numWindowsPreferred(){return numWindowsCurrent()?numWindows.state.Preferred===true:numRgb.state?.WindowsPreferred===true;}
  function numWindowsActive(){return numWindowsCurrent()?numWindows.state.Active===true:numRgb.state?.WindowsActive===true;}
  function numWindowsBlocksRgb(){
    const rgb=numRgb.state;
    if(!systemLightingUnavailable())return rgb?.WindowsPreferred===true;
    if(rgb?.WindowsActive||numWindowsCurrent()&&(numWindows.state.Active||numWindows.state.Pending))return true;
    return !!(rgb?.WindowsPreferred||rgb?.WindowsAllowed)&&!numWindowsCurrent();
  }
  function numWindowsPolicy(){
    const registry=servicePresence.windowsLighting;
    if(systemLightingUnavailable())return {globalEnabled:false};
    const policy=numWindowsCurrent()?numWindows.policy:null;
    if(policy&&numWindows.registryRevision>=(registry?.revision??0))return policy.known?policy:{globalEnabled:policy.globalEnabled};
    const rows=lightingRows().filter(row=>row.target==='NUM');
    const device=rows.length===1&&rows[0].known?rows[0]:policy;
    return {globalEnabled:registry?.globalEnabled,enabled:device?.known?device.enabled:null};
  }
  function numWindowsMode(){
    if(systemLightingUnavailable())return numWindowsActive();
    const policy=numWindowsPolicy();
    return policy.globalEnabled!==false&&policy.enabled!==false&&numWindowsPreferred();
  }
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
  function windowsAppearanceContext(target){
    const kd=target==='KD',device=kd?directLevelsDevice():numWindows.state,row=windowsRow(target);
    const knownPolicy=kd?device?.lighting?.known:numWindowsCurrent()||numRgb.state?.WindowsSupported===true;
    const preferred=kd?device?.lighting?.enabled:numWindowsPreferred();
    const active=(kd?state.kd:state.num)&&servicePresence.windowsLighting?.globalEnabled!==false&&
      !(row?.known&&row.enabled===false)&&(knownPolicy?preferred===true:row?.enabled===true);
    const ready=kd?device?.ready&&device.lighting?.known&&device.lighting.enabled&&!device.lighting.pending:
      numWindowsCurrent()&&numWindows.epoch>0&&device.Preferred&&device.Allowed&&!device.Pending;
    return {active,connection:kd?device?.connection??0:numWindows.connection,epoch:kd?0:numWindows.epoch,
      revision:servicePresence.windowsLighting?.revision??0,effect:row?.effect,color:row?.color,color2:row?.color2,
      speed:row?.speed,usesAccent:!!row?.usesAccent,error:row?.appearanceError||row?.speedError,
      available:active&&!!ready&&servicePresence.windowsLighting?.globalEnabled===true&&row?.known===true&&row.enabled===true&&row.appearanceKnown===true&&row.speedKnown===true};
  }
  function windowsEditors(){
    return windowsTargets().map(target=>{
      const context=windowsAppearanceContext(target);
      return {target,...context,...(context.available?windowsAppearance.value(target):{}),error:windowsAppearance.devices[target].error||context.error};
    }).filter(editor=>editor.active);
  }
  const windowsDeviceName=target=>target==='NUM'?'NumPad':'KD';
  function windowsEditLocked(editors){
    return loading||settingsImportFailed||kdLightingBusy()||numWindows.pending||!!numWindowsModeQueued||
      !!servicePresence.maintenance||editors.some(editor=>!editor.available);
  }
  function changeWindowsAppearance(field,value,force=false){
    const editors=windowsEditors();
    if(!editors.length||windowsEditLocked(editors))return;
    if(field==='speed'&&editors.some(editor=>![1,2,4,5].includes(editor.effect))||
       field==='color'&&editors.some(editor=>editor.effect===2)||
       field==='color2'&&editors.some(editor=>![4,5,6].includes(editor.effect)))return;
    windowsAppearance.input(editors.map(editor=>editor.target),field,value,force);
  }
  function renderWindowsAppearance(){
    const editors=windowsEditors(),showWindows=editors.length>0;
    document.body.classList.toggle('independent-device-lighting',state.kd&&state.num&&!linkedTargets());
    document.body.classList.toggle('windows-lighting',showWindows);
    const label=editors.map(editor=>windowsDeviceName(editor.target)).join(' + ');
    $('#colorPanelTitle').textContent=showWindows?'Цвет '+label+' в Windows':'Цвет';
    if(!showWindows)return;
    $('#windowsEffectTitle').textContent='Эффекты Windows · '+label;
    const first=editors[0],locked=windowsEditLocked(editors),busy=editors.some(editor=>windowsAppearance.busyFor(editor.target));
    const mixed=editors.some(editor=>editor.effect!==first.effect),effect=$('#windowsEffect');
    effect.disabled=locked;effect.options[0].textContent=mixed?'Разные эффекты':'Не подтверждён';
    effect.value=!mixed&&[0,1,2,4,5,6].includes(first.effect)?String(first.effect):'';
    const errors=editors.filter(editor=>editor.error||!editor.available).map(editor=>windowsDeviceName(editor.target)+' · '+(editor.error||'Состояние эффекта Windows не подтверждено.'));
    $('#windowsAppearanceMessage').textContent=errors.join(' ')||(busy?'Применение · '+label+'…':'');
    const rainbow=editors.every(editor=>editor.effect===2),primary=editors.every(editor=>editor.effect!==2);
    const secondary=editors.every(editor=>[4,5,6].includes(editor.effect)),hex=v=>/^#[0-9a-f]{6}$/i.test(v||'');
    $('#windowsPrimaryRow').hidden=!primary;$('#windowsSecondaryRow').hidden=!secondary;
    for(const [id,field] of [['windowsColor','color'],['windowsColor2','color2']]){
      const input=$('#'+id),known=editors.every(editor=>hex(editor[field]));
      input.value=known?first[field]:'#ffffff';input.disabled=locked||!known||(field==='color'?!primary:!secondary);
      $('#'+id+'Hex').textContent=known?first[field].toUpperCase():'—';
    }
    const apply=$('#windowsApplyColor');apply.hidden=!primary;apply.disabled=locked||!primary||!hex(first.color);
    const differentColors=editors.some(editor=>editor.color!==first.color||editor.usesAccent!==first.usesAccent);
    $('#windowsColorStatus').textContent=rainbow?'Цвета «Радуги» задаёт Windows.':!primary?'Выберите общий эффект для настройки цвета.':
      differentColors?'Цвета различаются. Кнопка «Применить цвет» установит показанный цвет на обоих устройствах.':
      first.usesAccent?'Сейчас используется акцентный цвет Windows.':'';
  }
  function syncMasterControls(){
    const targets=masterTargets(),numOnly=targets.length===1&&targets[0]==='NUM',controls=numOnly?profiles[state.profile]?.numControls:null;
    const windows=targets.some(masterWindows);
    const context=numOnly?numWindowsBrightnessContext():windowsBrightnessContext(),busy=(!numOnly&&kdLightingBusy())||!!servicePresence.maintenance&&!numRgb.editingLevels;
    const bright=$('#bright'),speed=$('#speed');
    bright.min='0';bright.max=windows?'100':'5';bright.step=windows?'20':'1';
    bright.closest('.range').querySelector('label span').textContent=windows?'Яркость в Windows':'Яркость основного слоя';
    const sourceWindows=numOnly?numWindowsMode():!!kdWindowsMode(),queue=numOnly?numWindowsBrightness:windowsBrightness;
    const sourceValue=sourceWindows?(queue.value??context.value):controls?.brightness??state.masterBrightness;
    const value=windows&&!sourceWindows&&Number.isInteger(sourceValue)?sourceValue*20:sourceValue;
    bright.value=Number.isInteger(value)?value:0;
    $('#brightVal').textContent=windows?(Number.isInteger(value)?value+'%':'Не подтверждена'):medvedRgbBrightness.label(value);
    bright.disabled=busy||targets.some(target=>masterWindows(target)&&!(target==='KD'?windowsBrightnessContext():numWindowsBrightnessContext()).available);
    bright.title=windows?'Яркость в Windows с шагом 20%':'Яркость основного слоя с шагом 20%';
    const editors=windowsEditors(),systemSpeed=editors.length>0;
    const speedValue=systemSpeed?editors[0].speed:controls?.speed??state.masterSpeed;
    const speedKnown=Number.isInteger(speedValue)&&speedValue>=1&&speedValue<=(systemSpeed?10:6);
    speed.min='1';speed.max=systemSpeed?'10':'6';speed.step='1';
    speed.closest('.range').querySelector('label span').textContent=systemSpeed?'Скорость в Windows':'Скорость основного слоя';
    speed.value=speedKnown?speedValue:1;$('#speedVal').textContent=editors.some(editor=>editor.speed!==speedValue)?'Разная':speedKnown?speedValue+(systemSpeed?'/10':'/6'):'Не подтверждена';
    speed.disabled=busy||systemSpeed&&(windowsEditLocked(editors)||editors.some(editor=>![1,2,4,5].includes(editor.effect))||!speedKnown);
    speed.title=windows?'Скорость системного эффекта Windows':'Скорость эффекта основного слоя';
    for(const control of [bright,speed]){control.setAttribute('aria-disabled',String(control.disabled));control.closest('.range').classList.toggle('disabled',control.disabled);}
    toggle($('#lightSwitch'),editorPower(powerTargets()[0]));
  }
  function updateMasterPreview(){
    if(!document.hidden){if(refreshJoinedMotion())applyLighting();syncMasterControls();}
    window.__gpuPreview?.mastersChanged();
  }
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
        const canReplace=!receipt.observed&&!p.effectSettings||p.controls[field]===p.savedControls[field];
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
    if(linkedTargets()&&!medvedJoinedPreview()||!state.kd&&state.num)for(const field of ['brightness','speed'])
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
    state.scope='all';state.selectedUids=[];
    window.__editNumPreview('effect');
    const profile=profiles[state.profile],defaults=emptyProfile();
    profile.draft={...defaults.draft,sync:state.sync};
    profile.controls=defaults.controls;
    profile.numControls=defaults.numControls;
    profile.numDefaults=defaults.numDefaults;
    delete profile.effectSettings;
    profile.rgbSeeds=defaults.rgbSeeds;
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
    const p=profiles[state.profile];if(!profileDirty(p)&&!numSceneEdited(state.profile-1))return toast('Несохранённых изменений нет');
    previewEdits[state.profile-1]=0;
    delete p.numUserDraft;numReadback.edits&=~(1<<(state.profile-1));
    editingNumPreview=null;delete p.customLighting;delete p.lightingEdits;
    p.controls={...p.savedControls};p.rgbSeeds=clone(p.savedRgbSeeds);
    p.numControls={...p.savedNumControls};
    p.numDefaults={speed:p.numSavedScene[2],brightness:p.numSavedScene[3]};
    state.masterBrightness=p.controls.brightness;state.masterSpeed=p.controls.speed;
    // The synchronisation switch is a local preference, outside RGB bytes.
    restoreLightingSnapshot({...savedLighting,sync:state.sync,previewBackgrounds:state.previewBackgrounds,previewReactions:state.previewReactions});
    toast('Несохранённые изменения отменены');queueSave();
  };
  function settingsData() {
    rememberProfile();
    const general={};generalKeys.forEach(k=>general[k]=state[k]);
    if(hasTrayPreference)general.tray=state.tray;
    general.automaticUpdateChecks=state.automaticUpdateChecks;
    general.rgbSync=state.sync;general.rgbCustomProfiles=appliedCustomProfiles;
    const storedProfiles={};
    for(const [index,profile] of Object.entries(profiles)){
      const {deviceConnection,deviceEpoch,deviceRevision,deviceReadError,...stored}=profile;
      storedProfiles[index]=stored;
    }
    return {schema:1,version:'1.3.10',profile:state.profile,general,profiles:storedProfiles,macros:{library:state.macros,activeMacroId:state.activeMacroId},fn:{draft:state.fnAssignments,saved:savedFnAssignments}};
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
    windowsBrightness.observe(windowsBrightnessContext());windowsAppearance.observe();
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
    paintServiceControls();
    paintLightingControls();
  });
  function paintLightingControls(){
    syncMasterControls();renderWindowsAppearance();renderSaveState(cachedLightingDirty);
    const control=$('#windowsLightSync');if(!control)return;
    const targets=windowsTargets(),kdRow=kdWindowsRow(),rows=targets.map(target=>target==='KD'?{target,known:kdRow?.known===true,enabled:kdRow?.enabled===true,preferred:directLevelsDevice()?.lighting?.enabled===true}:{target,known:numWindowsCurrent()&&numWindows.policy?.known===true,enabled:numWindowsPreferred()&&numWindows.policy?.enabled===true,preferred:numWindowsPreferred()});
    const known=rows.length>0&&rows.every(d=>d.known),busy=!!numWindowsModeQueued||targets.some(target=>windowsAppearance.busyFor(target))||targets.includes('KD')&&(kdLightingBusy()||windowsBrightness.busy)||targets.includes('NUM')&&(numWindows.pending||numWindowsBrightness.busy||numRgb.busy);
    const systemEnabled=servicePresence.windowsLighting?.globalEnabled===true;
    const enabled=systemEnabled&&known&&rows.every(d=>d.enabled),mixed=systemEnabled&&known&&rows.some(d=>d.enabled)&&!enabled;
    const available=!systemLightingUnavailable()&&known&&!busy&&(systemEnabled||rows.some(d=>d.preferred));
    control.classList.toggle('on',enabled);control.classList.toggle('disabled',!available);control.classList.toggle('mixed',mixed);
    control.setAttribute('role',targets.length>1?'checkbox':'switch');control.setAttribute('aria-checked',mixed?'mixed':String(enabled));control.setAttribute('aria-disabled',String(!available));control.tabIndex=available?0:-1;
    control.onclick=()=>{if(available)setWindowsMode(systemEnabled&&!enabled&&!mixed)};
    control.onkeydown=e=>{if(e.key===' '||e.key==='Enter'){e.preventDefault();control.click()}};
    control.title=busy?'Ожидание подтверждения устройства':mixed?'Разные режимы. Нажмите, чтобы выключить освещение Windows для обоих устройств.':!systemEnabled&&!rows.some(d=>d.preferred)?'Включите динамическое освещение в настройках Windows':known?'Управление Windows для '+targets.join(' + '):'Состояние устройства не подтверждено';
    control.closest('.setting').querySelector('span').textContent='Освещение Windows · '+targets.join(' + ');
    let note=$('#windowsLightingStatus');
    if(!note){note=document.createElement('p');note.className='small';note.id='windowsLightingStatus';control.closest('.card').appendChild(note)}
    note.textContent=rows.map(d=>{
      const device=servicePresence.devices.find(item=>item.target===d.target&&item.connected);
      const actual=d.target==='NUM'&&numWindowsCurrent()
        ?{pending:numWindows.pending,known:true,owner:numWindowsActive()?'windows':'medved'}:device?.lighting;
      return d.target+': '+(!d.known?'настройка Windows не подтверждена':
        (systemEnabled&&d.enabled?'синхронизация Windows включена':'синхронизация Windows выключена')+
        (actual?.pending?' · применяется…':actual?.known?' · подтверждён источник '+(actual.owner==='windows'?'Windows':'MEDVED'):' · режим устройства не подтверждён'));
    }).join('; ')||'Подключение для Windows не подтверждено';
    if(targets.includes('NUM')&&numWindows.error)note.textContent+=' · '+numWindows.error;
    if(servicePresence.windowsLighting?.globalEnabled===false)note.textContent+=' · Динамическое освещение выключено в настройках Windows';
    if(servicePresence.windowsLighting?.error)note.textContent+=' · '+servicePresence.windowsLighting.error;
    if(systemLightingUnavailable()){
      control.title='В этой версии Windows нет системной настройки динамического освещения.';
      note.textContent=control.title+' Для связи KD87A и NumPad используйте «Синхронизировать подсветку».';
    }
    let refresh=$('#windowsLightingRefresh');if(!refresh){refresh=document.createElement('button');refresh.id='windowsLightingRefresh';refresh.className='btn';refresh.textContent='Обновить состояние';refresh.onclick=()=>{native('lightingRefresh');if(numRgb.connection)native('numWindowsRefresh',{requestId:++numWindowsRequestId,connection:numRgb.connection});};control.closest('.card').appendChild(refresh)}
    refresh.disabled=busy;

  }
  function setWindowsMode(enabled) {
    const targets=windowsTargets(),kd=directLevelsDevice();
    if(windowsBrightness.busy||windowsAppearance.busy||numWindowsBrightness.busy||numWindows.pending||numWindowsModeQueued||numRgb.busy){toast('Дождитесь применения настроек Windows.');return false;}
    if(typeof enabled!=='boolean')enabled=!targets.some(masterWindows);
    if(targets.includes('KD')&&!kdWindowsRow()?.known||targets.includes('NUM')&&(!numWindowsCurrent()||!numWindows.policy?.known)){toast('Состояние Windows выбранного устройства не подтверждено.');return false;}
    if(targets.includes('KD')&&(!kd?.lighting?.supported||!kd.lighting.known)){toast('Устройство KD не подтвердило переключение подсветки.');return false;}
    if(enabled&&servicePresence.windowsLighting?.globalEnabled!==true){toast('Включите динамическое освещение в настройках Windows.');return false;}
    const kdAlready=kdWindowsRow()?.enabled===enabled&&kd?.lighting?.known&&kd.lighting.enabled===enabled&&!kd.lighting.pending;
    const paired=linkedTargets()&&targets.includes('KD')&&targets.includes('NUM');
    if(targets.includes('KD')&&(paired||!kdAlready)){
      const message={enabled,revision:servicePresence.windowsLighting.revision,targets:[{target:'KD'}]};
      if(paired){
        // The native coordinator confirms KD and applies the same choice to this NumPad.
        Object.assign(message,{mirrorNum:true,kdConnection:kd.connection,numConnection:numRgb.connection,numEpoch:numWindows.epoch});
      }else if(targets.includes('NUM')){
        numWindowsModeQueued={connection:numRgb.connection,epoch:numWindows.epoch,kdConnection:kd.connection,enabled};
      }
      lightingUiBusy=true;native('lightingSet',message);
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
    if(!kd||kd.connection!==request.kdConnection||request.connection!==numRgb.connection||
        numRgb.state?.Supported&&request.epoch!==numRgb.state.Epoch||
        numWindows.state&&(!numWindows.state.Supported||request.epoch!==numWindows.epoch)){numWindowsModeQueued=null;return;}
    if(!numWindowsCurrent()||numWindows.pending||numRgb.busy||numWindowsBrightness.busy||servicePresence.maintenance||servicePresence.numBackgroundBusy)return;
    if(servicePresence.windowsLighting?.pending||kd.lighting?.pending||!row?.known||row.enabled!==request.enabled||!kd.lighting?.known||kd.lighting.enabled!==request.enabled)return;
    numWindowsModeQueued=null;sendNumWindowsMode(request);
  }
  window.__nativeNumWindowsState=message=>{
    if(!message||!Number.isInteger(message.connection)||message.connection<1||message.connection<numWindows.connection||message.connection<numRgb.connection)return;
    const changed=message.connection!==numWindows.connection||message.operation==='connection'||message.state&&message.epoch!==numWindows.epoch;
    if(changed){
      numWindowsBrightness.reset(message.connection);numWindowsBrightnessEpoch=0;
      windowsAppearance.reset('NUM',message.connection,message.epoch);
      if(numWindowsModeQueued&&(numWindowsModeQueued.connection!==message.connection||message.operation==='connection'||
          message.state&&numWindowsModeQueued.epoch!==message.epoch))numWindowsModeQueued=null;
    }
    // A background notification without a report carries epoch 0; it cannot supersede a confirmed device identity.
    if(!changed&&!message.state&&(message.pending||message.requestId===0&&['read','policy','rgb'].includes(message.operation))){
      numWindows={...message,state:numWindows.state,epoch:numWindows.epoch,policy:message.policy??numWindows.policy,
        registryRevision:message.policy?message.registryRevision:numWindows.registryRevision};
    }else numWindows={...message};
    resumeNumWindowsMode();updateWindowsControl();if(!document.hidden)paintInstalledEffects();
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
  function labelConnections(paintEffects=true) {
    $('#kdLabel').textContent=connectionLabel('KD');
    $('#numLabel').textContent=connectionLabel('NUM');
    for(const [selector,target] of [['#kdLabel','KD'],['#numLabel','NUM']]) {
      const ready=servicePresence.devices.some(item=>item.target===target&&item.ready);
      $(selector).title=ready?'Связь с новой прошивкой установлена. Fn для KD сохраняется отдельной кнопкой.':servicePresence.error?'Не удалось проверить связь с новой прошивкой.':presence.ok?'Автоматически определено Windows. Связь с новой прошивкой не подтверждена.':presence.error;
    }
    $('#devicePanel').dataset.emptyState=!presenceReceived?'Определение устройств…':presence.ok?'Устройства не подключены':'Не удалось определить устройства';
    $('#saveToKeyboard').textContent='Применить';
    if(paintEffects)paintInstalledEffects();
  }
  function installedEffectLabel(target){
    const kd=target==='KD',slots=kd?85:21;
    if(!(kd?state.kd:state.num))return '';
    const device=kd?directLevelsDevice():null,owner=kd?confirmedKdLightingOwner(device):null;
    if(kd&&!owner){
      if(device?.ready&&device.lighting?.supported===false)return 'Чтение режима недоступно';
      return 'Режим не подтверждён';
    }
    if(!kd&&numWindowsActive()&&!numWindowsMode())return 'Ожидание отключения освещения Windows';
    if(kd?owner==='windows':numWindowsMode()&&numWindowsActive()){
      const rows=lightingRows().filter(row=>row.target===target);
      const row=rows.length===1?rows[0]:null;
      const current=row?.enabled===true&&servicePresence.windowsLighting?.globalEnabled===true;
      const option=current&&row?.known&&row.appearanceKnown&&Number.isInteger(row.effect)?Array.from($('#windowsEffect').options).find(o=>o.value===String(row.effect)):null;
      return option?'Windows · '+option.textContent:kd?'Windows · эффект не подтверждён':'Эффект Windows не подтверждён';
    }
    let scene,enabled;
    if(kd){
      const rgb=device.rgb;
      if(!rgb?.supported||!rgb.profilesSupported)return 'MEDVED · чтение эффекта недоступно';
      if(!rgb.profileStateKnown||!profilesStateReady(rgb))return 'MEDVED · эффект не подтверждён';
      const profile=rgb.selected,revision=rgb.profileObjectRevisions[profile];
      if(!revision)return 'MEDVED · в профиле нет сохранённой схемы';
      const record=deviceProfileObjects.get(device.connection+':'+rgb.profileEpoch+':'+profile);
      if(record?.revision===revision)scene=record.object;
      enabled=rgb.profilePower[profile];
    }else if(displayedNumPair()){
      scene=pairedNumScene.scene;enabled=pairedNumScene.enabled;
    }else{
      const actual=numRgb.state;
      if(actual?.Supported===false)return 'Чтение эффекта недоступно';
      if(!actual?.Supported||actual.Error||actual.ObjectJob||numRgb.error)return 'Эффект не подтверждён';
      if(!(actual.ValidMask&(1<<actual.Selected)))return 'В профиле нет сохранённой схемы';
      scene=actual.Profiles?.[actual.Selected];enabled=actual.Enabled[actual.Selected];
    }
    if(!scene)return kd?'MEDVED · эффект не подтверждён':'Эффект не подтверждён';
    if(!installedEffectNames.has(scene))installedEffectNames.set(scene,medvedInstalledEffects(scene,slots));
    const name=installedEffectNames.get(scene);
    if(kd)return 'MEDVED · '+(enabled?'':'выключено · ')+(name||'эффект не подтверждён');
    return name?name+(enabled?'':' · выключено'):'Эффект не подтверждён';
  }
  function paintInstalledEffects(){
    for(const [target,selector] of [['KD','#kdInstalledEffect'],['NUM','#numInstalledEffect']]){
      const label=$(selector),name=installedEffectLabel(target);
      if(label.textContent!==name){label.textContent=name;label.title=name;}
    }
  }
  function renderSaveState(dirty) {
    if(document.hidden)return dirty;
    const note=$('#reactionCapabilityNote');
    if(note)note.hidden=window.__lightingLayers.devices().every(supportsLayers3);
    paintInstalledEffects();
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
    save.disabled=!!applyBusy||!plan.length||!plan.every(item=>item.ready);
    save.title=applyBusy||(!plan.length?'Устройство с изменённой подсветкой не подключено.':
      plan.map(item=>item.ready?item.target+': применить настроенные RGB-профили':item.reason).join('\n'));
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
    if(pairedProfile(state.profile)&&numMirrorStatus)status+=' · NumPad: '+numMirrorStatus;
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
    const device=entry.device,layout={...medvedKdRgbMap,effects:device.rgb.effects,schema:supportsLayers3('KD')?3:2},scene=exportRgbScene(layout);
    if(layout.schema===2&&!device.rgb.reactivePatterns&&scene.profiles.some(bytes=>bytes.some((value,index)=>index>=12&&(index-12)%24===0&&(value&96)!==0)))throw Error('KD: эффекты второго слоя «Крест» и «Капля» не поддерживаются.');
    const pairSave=pairedApply()?preparePairedNumSave(scene):null;
    return {connection:device.connection,scene,snapshots:profiles,scoped:device.rgb.profilesSupported,pairSave,
      epoch:device.rgb.profileEpoch,revision:device.rgb.profileRevision,controls:medvedRgbProfileData.controls(profiles)};
  }
  function preparePairedNumSave(scene){
    const actual=numRgb.state,selected=scene.selected;
    if(!actual?.Supported||!numReadbackCurrent()||actual.ObjectJob||actual.Error&&!numReadbackCanRetryWrite(actual)||!actual.Epoch||
        (actual.ValidMask&~numReadback.scenes)!==0)throw Error('NumPad: дождитесь подтверждения постоянных профилей.');
    if(numWindowsActive()||numWindowsPolicy().globalEnabled!==false&&numWindowsPreferred())
      throw Error('NumPad: подсветкой управляет Windows.');
    const result={connection:numRgb.connection,epoch:actual.Epoch,side:state.numSide,
      expectedRevisions:[...actual.Revisions],writeMask:0,profiles:[null,null,null],keyMasks:[0,0,0],resetMask:0};
    const kdDevice=directLevelsDevice()?.rgb;
    if(kdDevice?.pairNumConnection===result.connection&&kdDevice.pairNumEpoch===result.epoch&&
        /^[0-9a-f]{32}\.[0-9a-f]{32}$/.test(kdDevice.pairDeviceKey))result.deviceKey=kdDevice.pairDeviceKey;
    for(let i=0;i<3;i++){
      const p=profiles[i+1];
      if(draftCustom(i+1)||!medvedWholeRgbScene(scene.profiles[i]))continue;
      if(i!==selected&&!p.lightingEdits&&!kdSceneDirty(p)&&sameControls(p.controls,p.savedControls)&&p.draft.light===p.saved.light)continue;
      const kd=Array.from(scene.profiles[i]);
      if(kd[0]===3&&!actual.LayersV3)throw Error('NumPad: для выбранной сцены требуется поддержка схемы 3.');
      result.profiles[i]=medvedNumRgbFromKd(kd,state.numSide);
      result.writeMask|=1<<i;
    }
    result.resetMask=result.writeMask;
    if(!(result.writeMask&(1<<selected)))throw Error('Для синхронизации выберите эффект для всех клавиш текущего профиля.');
    return result;
  }
  function startKdLightingSave(prepared){
    const entry=rgbApplyReadiness('KD');if(!entry.ready)throw Error(entry.reason);
    if(entry.device.connection!==prepared.connection||prepared.scoped&&(entry.device.rgb.profileEpoch!==prepared.epoch||entry.device.rgb.profileRevision!==prepared.revision))throw Error('KD: подключение или RGB-профили изменились. Повторите применение.');
    if(!window.chrome?.webview?.postMessage)throw Error('KD: связь с приложением недоступна.');
    const message=rgbUpload.start(prepared.connection,prepared.scene,prepared.snapshots);
    if(prepared.scoped){message.profileControls=prepared.controls;message.profileEpoch=prepared.epoch;message.profileRevision=prepared.revision;}
    if(prepared.pairSave)message.pairSave=prepared.pairSave;
    const completion=new Promise((resolve,reject)=>{
      const wait={requestId:message.requestId,resolve,reject,pairSave:prepared.pairSave,profile:state.profile-1,editRevision:lightingEditRevisions[state.profile-1]};
      kdSaveWait=wait;
      // The device deadline lives in the host. This only releases a UI request
      // whose terminal response never reached the document.
      wait.timer=setTimeout(()=>{
        if(kdSaveWait!==wait)return;
        rgbUpload.failSend();
        finishKdSave(message.requestId,Error('KD: подтверждение применения RGB не получено.'));
      },prepared.pairSave?180000:kdSaveReceiptDeadline);
    });
    try{
      native(message.command,message);
    }
    catch(error){rgbUpload.failSend();finishKdSave(message.requestId,error);}
    return completion;
  }
  function finishKdSave(requestId,error){
    if(kdSaveWait?.requestId!==requestId)return;
    const wait=kdSaveWait;kdSaveWait=null;clearTimeout(wait.timer);
    if(error){
      failedKdPreviewRecord=deviceProfileObjects.get(rgbConnection+':'+deviceProfileState.epoch+':'+deviceProfileState.selected);
      if(wait.editRevision===lightingEditRevisions[wait.profile])previewEdits[wait.profile]&=~1;
      updateReadbackPreview('KD',null);
      if(!document.hidden){applyLighting();syncScopeUi();}
      wait.reject(error);
    }else wait.resolve();
  }
  window.__nativeRgbResult=result=>{
    const completed=rgbUpload.accept(result);if(!completed)return;
    if(completed.saved){
      const rgb=directLevelsDevice()?.rgb;
      if(rgb?.profilesSupported&&result.profileEpoch!==deviceProfileState.epoch){rgbStatus='Подключение KD изменилось; подтверждение профилей устарело.';finishKdSave(result.requestId,Error(rgbStatus));updateSaveState();updateWindowsControl();return;}
      if(linkedTargets())editingNumPreview=null;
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
    }else rgbStatus=kdRgbApplyError(completed.error)+(result.detail?' '+result.detail:'');
    updateSaveState();if(!linkedRgbBusy)toast(rgbStatus);updateWindowsControl();
    if(completed.saved&&result.numError)rgbStatus='KD: профили проверены. NumPad: '+result.numError;
    finishKdSave(result.requestId,completed.saved&&!result.numError?null:Error(rgbStatus));
    numRgb.resume();
  };
  window.chrome?.webview?.addEventListener('message',event=>{
    if(event.data?.command==='rgbSaveResult')window.__nativeRgbResult(event.data.result);
    if(event.data?.command==='numRgbResult')window.__nativeNumRgbState(event.data.result);
  });
  saveLightingToKeyboard=async function(){
    const blocked=rgbApplyBusyReason();if(blocked)return toast(blocked);
    const plan=rgbApplyTargets().map(rgbApplyReadiness),results=[],prepared={};
    if(!plan.length)return toast('Устройство с изменённой подсветкой не подключено.');
    const unavailable=plan.filter(entry=>!entry.ready);
    if(unavailable.length)return toast(unavailable.map(entry=>entry.reason).join(' · '));
    // Capture every selected scene and connection before the first write.
    rememberProfile();
    const edits=[1,2,3].map(i=>profiles[i].lightingEdits||0),custom=customMask(),editRevisions=lightingEditRevisions.slice();
    for(const entry of plan){
      try{
        if(entry.target==='KD')prepared.KD=prepareKdLightingSave();
        else{
          const schema=supportsLayers3('NUM')?3:2,selected=state.profile-1;
          const mask=edits.reduce((bits,targets,i)=>bits|((targets&2)?1<<i:0),1<<selected)&numWriteMask();
          const scene=medvedNumRgbScene(profiles,selected,schema,mask);
          if(linkedTargets()&&prepared.KD)for(let i=0;i<3;i++){
            if(!(mask&(1<<i))||(custom&(1<<i))||!(edits[i]&2))continue;
            scene.profiles[i]=medvedNumRgbFromKd(Array.from(prepared.KD.scene.profiles[i]),state.numSide);
            scene.brightness[i]=prepared.KD.controls.brightness[i];scene.speed[i]=prepared.KD.controls.speed[i];scene.enabled[i]=prepared.KD.controls.enabled[i];
          }
          prepared.NUM={scene:{...scene,writeMask:mask,expectedRevisions:[...numRgb.state.Revisions]},connection:numRgb.connection,epoch:numRgb.state.Epoch};
        }
      }catch(error){
        rgbStatus=rgbApplyFailure(entry.target,error);renderSaveState(cachedLightingDirty);return toast(rgbStatus);
      }
    }
    const guarded=edits.reduce((mask,targets,i)=>mask|(targets&&((custom&(1<<i))||linkedTargets()&&!prepared.KD?.pairSave&&targets===3)?1<<i:0),appliedCustomProfiles);
    if(guarded!==appliedCustomProfiles){appliedCustomProfiles=guarded;persist();publishPairChoice();}
    let confirmedTargets=0;
    linkedRgbBusy=true;rgbStatus='';renderSaveState(cachedLightingDirty);
    try{
      for(const target of ['KD','NUM']){
        const work=prepared[target];if(!work)continue;
        try{
          if(target==='KD'){
            await startKdLightingSave(work);confirmedTargets|=work.pairSave?3:1;results.push(work.scoped?'KD: три RGB-профиля и параметры проверены.':'KD: три RGB-сцены проверены; отдельные параметры профилей не поддерживаются.');
            if(work.pairSave)results.push('NumPad: постоянные профили '+[0,1,2].filter(i=>work.pairSave.writeMask&(1<<i)).map(i=>['I','II','III'][i]).join(', ')+' и активный слот проверены.');
          }else{
            const entry=rgbApplyReadiness('NUM');if(!entry.ready)throw Error(entry.reason);
            if(numRgb.connection!==work.connection||numRgb.state?.Epoch!==work.epoch)throw Error('Подключение NumPad изменилось. Повторите сохранение RGB.');
            await numRgb.save(work.scene);confirmedTargets|=2;results.push('NumPad: настроенные профили и параметры сохранены.');
          }
        }catch(error){
          const mask=target==='KD'?(work.pairSave?3:1):2;
          for(let i=0;i<3;i++)if(editRevisions[i]===lightingEditRevisions[i])previewEdits[i]&=~mask;
          results.push(rgbApplyFailure(target,error));
        }
      }
    }finally{
      for(let i=0;i<3;i++){
        if(!edits[i]||editRevisions[i]!==lightingEditRevisions[i])continue;
        const p=profiles[i+1],bit=1<<i;
        let confirmed=confirmedTargets;
        if(!((prepared.KD?.pairSave?.writeMask||prepared.NUM?.scene.writeMask||0)&bit))confirmed&=~2;
        previewEdits[i]&=~confirmed;
        const remaining=edits[i]&~confirmed;
        if(remaining){
          // A whole pair must retry both captures with the same common scene.
          if(custom&bit||!linkedTargets())p.lightingEdits=remaining;
          continue;
        }
        delete p.lightingEdits;delete p.customLighting;
        if(confirmed&2){delete p.numUserDraft;numReadback.edits&=~bit;}
        if(custom&bit)appliedCustomProfiles|=bit;else appliedCustomProfiles&=~bit;
      }
      persist();publishPairChoice();
      rgbStatus=results.join(' · ');linkedRgbBusy=false;updateSaveState();updateWindowsControl();numRgb.resume();applyLighting();syncScopeUi();toast(rgbStatus);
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
    if(!fnUpload.active&&medvedFnKdDirty(state.fnAssignments,savedFnAssignments)){
      status.textContent+=' Есть изменения Fn для KD, которые ещё не записаны.';
      if(Object.entries(state.fnAssignments).some(([uid,id])=>uid.startsWith('KD:')&&medvedFnCommands[id]>=25))
        status.textContent+=' Для записи команд приложений и браузера нужна прошивка KD87A с их поддержкой.';
    }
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
    const linked=pairedProfile(n);
    if(linked){
      const actual=numRgb.state;
      if(kdWindowsMode()||numWindowsActive()||numWindowsMode()||
          (systemLightingUnavailable()?numWindowsBlocksRgb():numWindowsPreferred()||actual?.WindowsAllowed))
        return toast('Для выбора профиля пары переключите управление подсветкой обоих устройств на МЕДВЕДЬ.');
      if(!numRgb.ready||!numReadbackCurrent())return toast('Дождитесь чтения постоянных профилей NumPad.');
      if(!(actual.ValidMask&(1<<profile))){
        setProfile(n);return toast('Профиль '+n+' открыт для редактирования. Нажмите «Применить», чтобы сохранить его на обоих устройствах.');
      }
    }
    rgbSelection={requestId:++rgbSelectionId,connection:kd[0].connection,profile};
    if(linked)
      Object.assign(rgbSelection,{numConnection:numRgb.connection,numEpoch:numRgb.state.Epoch,numRevision:numRgb.state.Revisions[profile],side:state.numSide});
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

    else toast(result.error||'KD не подтвердила переключение профиля.');
  };
  const selectKdProfileByClick=selectProfileByClick;
  selectProfileByClick=async function(n){
    if(linkedRgbBusy||numRgb.busy||numRgb.hasPending)return;
    if(pairedProfile(n)){selectKdProfileByClick(n);return;}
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
      $('#tray').onclick=()=>{state.tray=!state.tray;hasTrayPreference=true;native('tray',{enabled:state.tray});$('#tray').classList.toggle('on',state.tray);persist()};
      $('#applicationVersionLabel').textContent='Медведь — Центр управления 1.3.10';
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
      const custom=hostData.general?.rgbCustomProfiles;
      if(Number.isInteger(custom)&&custom>=0&&custom<=7)appliedCustomProfiles=custom;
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
          if(window.__lightingLayers.migrateEffectSettings(profiles[i]))profilesMigrated=true;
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
    } catch(e) {settingsImportFailed=true;window.__recordUiError?.('Settings: '+e.message);state.profile=1;profiles={1:emptyProfile(),2:emptyProfile(),3:emptyProfile()};loadProfile(1);}
  }
  // The start page is always Home, including when importing older settings.
  state.view='home';
  function setNumSide(value){
    state.numSide=value==='left'?'left':'right';
    document.body.dataset.numSide=state.numSide;
    $('#numSide').value=state.numSide;
  }
  setNumSide(state.numSide);
  $('#numSide').onchange=event=>{
    setNumSide(event.target.value);
    publishPairChoice();
    queueNumRgbMirror();
    applyLighting();
    queueSave();
  };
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
    const targets=medvedJoinedPreview()&&!activeScopeUids().length?['KD']:masterTargets();
    const value=Number(event.target.value);
    if(field==='speed'&&windowsEditors().length){changeWindowsAppearance('speed',value);return;}
    const percent=field==='brightness'&&targets.some(masterWindows);
    if(!Number.isInteger(value)||value<(field==='brightness'?0:1)||value>(percent?100:field==='brightness'?5:6))return;
    for(const target of targets){
      if(masterWindows(target)){
        if(field==='brightness')(target==='KD'?windowsBrightness:numWindowsBrightness).input(percent?value:value*20);
        continue;
      }
      if(target==='KD'&&kdLightingBusy())continue;
      const level=percent?Math.max(0,Math.min(5,Math.round(value/20))):value;
      window.__editNumPreview?.('levels');
      window.__rgbProfiles.effectSettings();
      setEffectLevels(target,{[field]:level});
      window.__lightingLayers.rememberEffectLevels(target);
    }
    updateMasterPreview();updateSaveState();queueSave();
  }
  for(const [id,field] of [['bright','brightness'],['speed','speed']]){
    const control=$('#'+id);
    control.oninput=control.onchange=event=>changeMaster(field,event);
  }
  $('#syncSwitch').onclick=()=>{
    if(!state.kd||!state.num||linkedRgbBusy||rgbUpload.active||numRgb.busy||numRgb.hasPending||directLevels.busy||servicePresence.maintenance)return;
    state.sync=!state.sync;toggle($('#syncSwitch'),state.sync);
    editingNumPreview=null;
    publishPairChoice();
    numMirrorStatus='';
    queueNumRgbMirror();
    applyLighting();updateWindowsControl();updateSaveState();queueSave();
  };
  $('#lightSwitch').onclick=()=>{
    if(linkedRgbBusy||numRgb.busy&&!numRgb.editingLevels||servicePresence.maintenance)return;
    const targets=powerTargets(),p=profiles[state.profile];
    if(!targets.length)return;
    const enabled=!editorPower(targets[0]);
    for(const device of targets)previewEdits[state.profile-1]|=device==='KD'?1:2;
    if(targets.includes('KD'))state.light=enabled;
    if(targets.includes('NUM')&&!medvedJoinedPreview()){
      p.numControls.enabled=enabled;
      if(!linkedTargets()||kdWindowsMode())numRgb.input(state.profile-1,'enabled',p.numControls.enabled);
      else if(separateNumProfile())editingNumPreview={connection:numRgb.connection,kd:rgbConnection,profile:state.profile};
    }
    if(linkedTargets()&&targets.length===2){
      // Apply power to both slots even when the editor is scoped to one key.
      p.lightingEdits=(p.lightingEdits||0)|3;
      lightingEditRevisions[state.profile-1]++;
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
  window.__nativeWindowsAppearanceResult=result=>{
    const request=windowsAppearance.inFlight?.request;
    if(request&&result?.target===request.target&&result.epoch===request.epoch)acceptWindowsSetting(windowsAppearance,result);
  };
  $('#windowsEffect').onchange=event=>changeWindowsAppearance('effect',Number(event.target.value));
  for(const [id,field] of [['windowsColor','color'],['windowsColor2','color2']]){
    const input=$('#'+id);input.oninput=input.onchange=event=>changeWindowsAppearance(field,event.target.value);
  }
  $('#windowsApplyColor').onclick=()=>changeWindowsAppearance('color',$('#windowsColor').value,true);
  $('[data-etab="advanced"]').addEventListener('click',()=>{if(!systemLightingUnavailable())native('lightingRefresh');});
  const queueLocalSettings=event=>{const target=event.target;if(target?.closest?.('#keyboard .key,#remapNumpad,#remapKeyboard,.remap-modal,#numRemapApply,#numRemapReset,#kdRemapApply,#kdRemapReset,[data-os],#winLock,#systemSettingsStatus,[data-view],[data-nav],[data-shop-select],[data-shop-catalog]'))return;if(masterTargets().some(masterWindows)&&(target?.id==='bright'||target?.id==='speed'||target?.closest?.('#windowsAppearancePanel,#windowsColorControls')))return;queueSave();};
  document.addEventListener('click',queueLocalSettings);document.addEventListener('input',queueLocalSettings);document.addEventListener('change',queueLocalSettings);
  $('#mainColorWheel').addEventListener('pointerup',queueLocalSettings);
  $('#mainColorWheel').addEventListener('pointercancel',queueLocalSettings);
  window.__nativeSettingResult=(enabled,error,notify=true)=>{startupPending=false;state.startup=!!enabled;startupError=error||null;paintStartupControl();if(error&&notify)toast(error);};
  window.__saveFailed=()=>{lastPersistedJson=null;toast('Не удалось сохранить настройки на ПК')};
  window.__nativePresence=snapshot=>{
    const kd=!!snapshot.ok&&!!snapshot.kd,num=!!snapshot.ok&&!!snapshot.num;
    const layoutChanged=state.kd!==kd||state.num!==num;
    if(layoutChanged){
      const keep=(state.kd===kd?1:0)|(state.num===num?2:0);
      for(let i=0;i<3;i++)previewEdits[i]&=keep;
      if(!kd)previewReadback.KD=unreadPreview;
      if(!num)previewReadback.NUM=unreadPreview;
    }
    presence=snapshot;presenceReceived=true;
    state.kd=kd;state.num=num;
    window.__medvedNumInput?.presence(state.num,!!servicePresence.maintenance,!!servicePresence.numBackgroundBusy);
    window.__medvedKdRemap?.presence(state.kd,!!servicePresence.maintenance);
    if(layoutChanged){
      const numState=numRgb.state;
      if(num&&!kd&&numState?.Supported&&(numState.ValidMask&(1<<numState.Selected))&&state.profile!==numState.Selected+1){
        rememberProfile();loadProfile(numState.Selected+1);
      }
      applyDevices();
      if(document.hidden)lightingPaintPending=true;else syncScopeUi();
      if(state.view==='remap')medvedKeyRemapping.render($('#viewBody'));
      else if(state.view==='keys'||state.view==='settings'||state.view==='firmware'||state.view==='macros'||state.view==='game')renderView(state.view);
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
  function paintServiceControls(){
    labelConnections(false);
    updateFnUploadUi();
    updateClockControl();
    updateMediaControls();
  }
  let lastKdIndicators;
  window.__nativeService=snapshot=>{
    window.__nativeLcdSync?.(snapshot.lcd);
    servicePresence=snapshot;const kd=servicePresence.devices.filter(item=>item.target==='KD'&&item.connected);
    observeSystemSettingsConnection(kd.length===1?kd[0]:null,!!snapshot.maintenance);
    window.__medvedNumInput?.presence(state.num,!!snapshot.maintenance,!!snapshot.numBackgroundBusy);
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
    if(connection!==rgbConnection||epoch!=null&&epoch!==deviceProfileState.epoch){
      if(rgbConnection)for(let i=0;i<3;i++)previewEdits[i]&=~1;
      if(kdSaveWait)finishKdSave(kdSaveWait.requestId,Error('Подключение KD изменилось.'));
      if(kdSelectWait){kdSelectWait.reject(Error('Подключение KD изменилось.'));kdSelectWait=null;}
      const previousScope=rgbConnection+':'+deviceProfileState.epoch+':';
      if(connection!==rgbConnection){rgbUpload.disconnected(connection);windowsBrightness.reset(connection);windowsAppearance.reset('KD',connection,0);}else rgbUpload.failSend();
      rgbSelection=null;rgbConnection=connection;rgbStatus='';directLevels.reset(connection);
      deviceProfileState={connection,epoch,eventRevision:0,revision:0,selected:null,objectRevisions:[0,0,0],persisting:false};
      for(const p of Object.values(profiles)){delete p.deviceConnection;delete p.deviceEpoch;delete p.deviceRevision;delete p.deviceReadError;}
      for(const key of deviceProfileObjects.keys())if(key.startsWith(previousScope)&&!key.startsWith(connection+':'+epoch+':'))deviceProfileObjects.delete(key);
    }
    if(kd.length===1)syncDeviceProfiles(kd[0]);
    refreshKdReadback();refreshNumReadback();
    directLevels.observe(kd.length===1?kd[0]:null);
    lightingUiBusy=false;resumeNumWindowsMode();
    if(!document.hidden)paintServiceControls();
    updateWindowsControl();readSystemSettings();
  };
  window.__desktop={exportData,exportRgbScene,persist,setWindowsMode,get canSaveData(){return !loading&&!settingsImportFailed},getLightingLayout:()=>({kd:$$('#keyboard .key').map(k=>k.dataset.uid),num:$$('#numpad .key').map(k=>k.dataset.uid)}),get presence(){return clone(presence)}};
  const badge=document.createElement('div');badge.id='localModeBadge';badge.textContent='Версия 1.3.10';
  $('.topbar').appendChild(badge);
  const style=document.createElement('style');style.textContent='.toast{bottom:18px}.device-panel.none::after{content:attr(data-empty-state)}button:disabled{opacity:.4;cursor:default}.range.disabled{opacity:.45}.range input:disabled{cursor:default}.iconbtn:focus-visible,.nav:focus-visible,.btn:focus-visible{outline:2px solid var(--accent);outline-offset:2px}#windowsLightSync.mixed{background:linear-gradient(to right,var(--accent) 50%,var(--line) 50%);border-color:var(--accent)}#windowsLightSync.mixed::after{left:50%;transform:translateX(-50%)}';document.head.appendChild(style);
  loading=false;applyDevices();syncScopeUi();
  if(numStateDeferred){const deferred=numStateDeferred;numStateDeferred=null;observeNumRgbState(deferred.value,deferred.operation);}
  if(window.__nativeRecovery&&!settingsImportFailed)setTimeout(()=>toast('Настройки восстановлены из резервной копии'),500);
  window.__medvedDesktopStartup={
    data:()=>({
      general:{tray:state.tray,automaticUpdateChecks:state.automaticUpdateChecks,numModel:state.numModel,numSide:state.numSide,rgbSync:!!state.sync,rgbCustomProfiles:appliedCustomProfiles},
      macros:{library:state.macros.map(m=>({id:m.id,macro20Bindings:{NUM:m.macro20Bindings?.NUM}}))}
    }),
    saveMigratedSettings:()=>{if(fnMigrated||profilesMigrated)persist();}
  };
})();
