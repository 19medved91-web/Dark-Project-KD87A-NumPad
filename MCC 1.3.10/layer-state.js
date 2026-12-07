// Layer 1 retains the existing lighting config. Layer 2 is an independent reaction.
(() => {
  'use strict';
  let editing=0,editorRevision=0,baseSelection=null;
  const normalize=value=>({enabled:!!value?.enabled,color:/^#[0-9a-f]{6}$/i.test(value?.color||'')?value.color:'#32d8e7',allColors:!!value?.allColors,brightness:medvedRgbBrightness.level(value?.brightness),...(['tap','cross','ripple'].includes(value?.mode)?{mode:value.mode}:{})});
  const withMode=(value,mode,explicitTap=false)=>{mode=['tap','cross','ripple'].includes(mode)?mode:'tap';const result=normalize(value);delete result.mode;if(mode!=='tap'||explicitTap)result.mode=mode;return result;};
  const layerKey=value=>{const layer=normalize(value);return JSON.stringify([layer.enabled,layer.color.toLowerCase(),layer.allColors,layer.brightness,layer.mode||'tap']);};
  const deviceLayer=(s,device)=>{
    const global=normalize(s.reactiveLayer);
    if(device==='KD'){
      if(!global.enabled){
        for(let i=0;i<85;i++){
          const layer=s.keyLighting?.['KD:'+i]?.reactiveLayer;
          if(layer?.enabled)return normalize(layer);
        }
      }
      return global;
    }
    const first=normalize(s.keyLighting?.['NUM:0']?.reactiveLayer??global);
    const firstColor=first.color.toLowerCase();
    let firstActive=first.enabled?first:null,mixed=false;
    for(let i=1;i<21;i++){
      const raw=s.keyLighting?.['NUM:'+i]?.reactiveLayer;
      const layer=raw==null?global:normalize(raw);
      if(layer.enabled&&!firstActive)firstActive=layer;
      if(!mixed){
        const color=layer.color.toLowerCase();
        mixed=layer.enabled!==first.enabled||layer.allColors!==first.allColors||
          layer.brightness!==first.brightness||color!==firstColor||(layer.mode||'tap')!==(first.mode||'tap');
      }
      if(mixed&&(global.enabled||firstActive))return global.enabled?global:firstActive;
    }
    return mixed?global:first;
  };
  const normalizedSnapshot=s=>{
    if(!s)return s;
    const kd=deviceLayer(s,'KD'),num=deviceLayer(s,'NUM');
    // Canonicalize only overlay fields. Every base effect/color stays per-key.
    const keys=Object.fromEntries(Object.entries(s.keyLighting||{}).map(([uid,c])=>{
      const layer=uid.startsWith('NUM:')?num:kd;
      return [uid,{...c,reactiveLayer:withMode(layer,layer.mode||'tap',(layer.mode||'tap')==='tap'&&(kd.mode||'tap')!=='tap')}];
    }));
    if(layerKey(kd)!==layerKey(num))for(let i=0;i<21;i++){const uid='NUM:'+i;if(!keys[uid])keys[uid]={effect:s.effect,brightness:s.brightness,speed:s.speed,direction:s.direction,color:s.color,effectColors:[...(s.effectColors||[])],starAllColors:!!s.starAllColors,allColors:{...(s.allColors||{})},reactiveLayer:withMode(num,num.mode||'tap',(num.mode||'tap')==='tap'&&(kd.mode||'tap')!=='tap')};}
    return {...s,reactiveLayer:withMode(kd,kd.mode||'tap'),keyLighting:keys};
  };
  const overlayNeedsNormalization=s=>{if(!s)return false;const next=normalizedSnapshot(s);for(const [device,count] of [['KD',85],['NUM',21]])for(let i=0;i<count;i++){const uid=device+':'+i;if(layerKey(s.keyLighting?.[uid]?.reactiveLayer??s.reactiveLayer)!==layerKey(next.keyLighting?.[uid]?.reactiveLayer??next.reactiveLayer))return true;}return false;};
  // Authorised physical85-key RGB geometry, in medvedKdRgbMap.slots order.
  // One key pitch is about190 units; Print/wheel stays RGBslot13 / KD:84.
  const points=[[95,95],[476,95],[664,95],[857,95],[1045,95],[1334,95],[1522,95],[1715,95],[1903,95],[2188,95],[2375,95],[2569,95],[2756,95],[3019,95],[95,379],[288,379],[476,379],[664,379],[857,379],[1045,379],[1238,379],[1426,379],[1613,379],[1807,379],[1994,379],[2188,379],[2375,379],[2660,379],[3019,379],[3207,379],[3395,379],[143,567],[379,567],[572,567],[760,567],[948,567],[1141,567],[1329,567],[1522,567],[1710,567],[1903,567],[2091,567],[2279,567],[2472,567],[2708,567],[3019,567],[3207,567],[3395,567],[167,760],[427,760],[615,760],[808,760],[996,760],[1189,760],[1377,760],[1570,760],[1758,760],[1946,760],[2139,760],[2327,760],[2636,760],[213,948],[524,948],[712,948],[905,948],[1093,948],[1281,948],[1474,948],[1662,948],[1855,948],[2043,948],[2236,948],[2590,948],[3207,948],[119,1147],[360,1147],[596,1147],[1310,1147],[2024,1147],[2260,1147],[2496,1147],[2732,1147],[3019,1147],[3207,1147],[3395,1147]];
  let geometry=null;
  const numPoints=[[95,95],[286,95],[476,95],[667,95],[95,286],[286,286],[476,286],[667,286],[95,476],[286,476],[476,476],[667,572],[95,667],[286,667],[476,667],[95,857],[286,857],[476,857],[667,953],[191,1048],[476,1048]];
  function kdPoint(uid){
    if(!geometry)geometry=new Map(medvedKdRgbMap.slots.map((key,index)=>[key,points[index]]));
    return geometry.get(uid)||null;
  }
  let joinedReactionField=null;
  function joinedReactionPoints(){
    if(!medvedJoinedOverlayPreview())return null;
    const field=medvedJoinedGeometry(),side=state.numSide;
    if(joinedReactionField?.field===field && joinedReactionField.side===side)return joinedReactionField.points;
    // Both renderers use the same local centres and JOIN displacement as the devices.
    const result=new Map(),dx=side==='left'?-762:3490;
    for(const key of field.points.keys()){
      const uid=key.dataset.uid;
      if(uid.startsWith('NUM:')){
        const p=numPoints[Number(uid.slice(4))];
        if(p)result.set(key,[p[0]+dx,p[1]+8]);
      }else{
        const p=kdPoint(uid);
        if(p)result.set(key,p);
      }
    }
    joinedReactionField={field,side,points:result};
    return result;
  }
  const layerFor=cfg=>{const value=cfg?.reactiveLayer??state.reactiveLayer,mode=value?.mode??state.reactiveLayer?.mode??'tap';return withMode(value,mode,mode==='tap'&&state.reactiveLayer?.mode&&state.reactiveLayer.mode!=='tap');};
  state.reactiveLayer=normalize(null);
  const oldClone=cloneLightingConfig;
  cloneLightingConfig=cfg=>({...oldClone(cfg),reactiveLayer:layerFor(cfg)});
  const oldSnapshot=lightingSnapshot;
  lightingSnapshot=()=>normalizedSnapshot({...oldSnapshot(),reactiveLayer:layerFor(state),
    ...(state.previewBackgrounds?{previewBackgrounds:JSON.parse(JSON.stringify(state.previewBackgrounds))}:{}),
    ...(state.previewReactions?{previewReactions:JSON.parse(JSON.stringify(state.previewReactions))}:{})});
  const oldEqual=lightingEqual;
  lightingEqual=(a,b)=>oldEqual(normalizedSnapshot(a),normalizedSnapshot(b));
  const oldRestore=restoreLightingSnapshot;
  restoreLightingSnapshot=function(snapshot){
    snapshot=normalizedSnapshot(snapshot?.brightnessSchema===2?snapshot:medvedRgbBrightness.snapshot(snapshot));
    if(snapshot){
      state.reactiveLayer=normalize(snapshot.reactiveLayer);
      state.previewBackgrounds=snapshot.previewBackgrounds?JSON.parse(JSON.stringify(snapshot.previewBackgrounds)):undefined;
      state.previewReactions=snapshot.previewReactions?JSON.parse(JSON.stringify(snapshot.previewReactions)):undefined;
    }
    return oldRestore(snapshot);
  };
  const oldActive=activeLightingConfig,oldMutate=mutateActiveConfigs;
  const devices=(overlay=editing===1)=>new Set(overlay&&medvedJoinedOverlayPreview()?['KD','NUM']:(window.__rgbEditTargets?.()??['KD','NUM']));
  const editLayer=()=>deviceLayer(state,devices().has('KD')?'KD':'NUM');
  // These modes run in the editor until the devices support them.
  const previewOnly=new Set(['glow','launch','wavefront']);
  const previewMode=(snapshot,device)=>snapshot.previewReactions?.modes?.[device];
  const displayLayer=(layer,device,snapshot=state)=>{
    const mode=previewMode(snapshot,device);
    return previewOnly.has(mode)?{...layer,mode}:layer;
  };
  const layerAt=key=>displayLayer(layerFor(effectiveConfigForKey(key)),key.dataset.device,previewSnapshotFor(key.dataset.device));
  const writeLayers=(nextKd,nextNum)=>{
    state.reactiveLayer=withMode(nextKd,nextKd.mode||'tap');
    for(const [uid,cfg] of Object.entries(state.keyLighting))if(uid.startsWith('KD:'))cfg.reactiveLayer={...state.reactiveLayer};
    // Retain NUM's independent base settings and full overlay when KD changes.
    for(let i=0;i<21;i++){const uid='NUM:'+i;if(state.keyLighting[uid]||layerKey(nextNum)!==layerKey(nextKd)){const cfg=keyConfig(uid,true);cfg.reactiveLayer=withMode(nextNum,nextNum.mode||'tap',(nextNum.mode||'tap')==='tap'&&(nextKd.mode||'tap')!=='tap');}}
  };
  const mutateLayers=mutate=>{
    window.__editNumPreview?.('overlay');
    const targets=devices(true),kd=deviceLayer(state,'KD'),num=deviceLayer(state,'NUM');
    const nextKd=targets.has('KD')?normalize(mutate({...kd})):kd,nextNum=targets.has('NUM')?normalize(mutate({...num})):num;
    writeLayers(nextKd,nextNum);
  };
  const firstNumConfig=()=>keyConfig('NUM:0')||state;
  const copy=value=>JSON.parse(JSON.stringify(value));
  const defaultColors={color:state.color,effectColors:[...state.effectColors],starAllColors:!!state.starAllColors,flags:{}};
  const effectBank=(kind,target,prefs=window.__rgbProfiles?.effectSettings?.()||(state.effectSettings||={}))=>{
    const groups=prefs[kind]||={};
    return groups[target]||={};
  };
  const palette=cfg=>({color:cfg.color,effectColors:[...cfg.effectColors],starAllColors:!!cfg.starAllColors,
    flags:Object.fromEntries((cfg.effect==='Радуга'?[]:[cfg.effect,...(cfg.effect==='Интерактивный'?['Интерактивный:base']:[])]).map(name=>[name,!!cfg.allColors?.[name]]))});
  const baseConfig=(target,s=state)=>s.keyLighting[target]||(target==='NUM'&&s.keyLighting['NUM:0'])||s;
  const rememberEffectLevels=device=>{
    const cfg=baseConfig(device),{brightness,speed}=window.__rgbProfiles.effectLevels(device);
    effectBank('levels',device)[cfg.effect]={brightness,speed};
  };
  const reactionPreset=(layer,settings,device)=>({
    color:layer.color,allColors:layer.allColors,brightness:layer.brightness,
    levels:Object.fromEntries(Object.entries(settings||{}).filter(([uid])=>uid===device||uid.startsWith(device+':')).map(([uid,value])=>[uid,copy(value)]))
  });
  const rememberReaction=device=>{
    const layer=displayLayer(deviceLayer(state,device),device);
    effectBank('reaction',device)[layer.mode||'tap']=reactionPreset(layer,state.previewReactions?.layer,device);
  };
  function migrateEffectSettings(profile){
    const prefs=profile.effectSettings;
    if(!prefs||prefs.version===2)return false;
    // Older builds stored the outgoing effect on a switch. Its latest edits
    // could still exist only in the active draft at the time it was closed.
    const s=profile.draft;
    for(const device of ['KD','NUM']){
      const cfg=baseConfig(device,s),controls=device==='KD'?profile.controls:profile.numControls;
      const currentPalette=palette(cfg),encodedPalette=JSON.stringify(currentPalette);
      effectBank('base',device,prefs)[cfg.effect]=currentPalette;
      effectBank('levels',device,prefs)[cfg.effect]={brightness:controls.brightness,speed:controls.speed};
      const layer=displayLayer(deviceLayer(s,device),device,s);
      effectBank('reaction',device,prefs)[layer.mode||'tap']=reactionPreset(layer,s.previewReactions?.layer,device);
      for(const [uid,key] of Object.entries(s.keyLighting)){
        if(!uid.startsWith(device+':'))continue;
        const keyPalette=palette(key);
        if(prefs.base[uid]||key.effect!==cfg.effect||JSON.stringify(keyPalette)!==encodedPalette)
          effectBank('base',uid,prefs)[key.effect]=keyPalette;
      }
    }
    prefs.version=2;return true;
  }
  const selectBaseEffect=effect=>{
    window.__editNumPreview?.('effect');
    const selected=activeScopeUids(),targets=selected.length?selected:[...devices()];
    const settings=new Map(),levels=new Map();
    for(const target of targets){
      const device=target.split(':')[0],cfg=baseConfig(target);
      const bank=effectBank('base',target),shared=effectBank('base',device);
      bank[cfg.effect]??=palette(cfg);
      settings.set(target,bank[effect]||shared[effect]||defaultColors);
      // These controls apply to the entire device profile.
      if(!selected.length&&!levels.has(device)){
        const byEffect=effectBank('levels',device);
        const current=window.__rgbProfiles?.effectLevels?.(device);
        if(current)byEffect[cfg.effect]??={brightness:current.brightness,speed:current.speed};
        levels.set(device,byEffect[effect]||{brightness:5,speed:4});
      }
    }
    const apply=(cfg,target)=>{
      const {flags,...colors}=settings.get(target);
      Object.assign(cfg,copy(colors));cfg.effect=effect;
      cfg.allColors={...cfg.allColors,...flags};
      if(effect==='Радар'&&!['left','right'].includes(cfg.direction))cfg.direction='right';
    };
    if(selected.length)selected.forEach(uid=>apply(keyConfig(uid,true),uid));
    else{
      mutateBase(cfg=>apply(cfg,targets[0]));
      if(targets.length>1)for(let i=0;i<21;i++)apply(keyConfig('NUM:'+i,true),'NUM');
      for(const device of targets){
        const keys=device==='KD'?medvedKdRgbMap.slots:medvedNumRgbMap.slots;
        const prefs=state.previewReactions;
        for(const uid of keys){
          delete state.keyColors[uid];
          if(state.previewBackgrounds?.[uid])delete state.previewBackgrounds[uid][effect];
          if(prefs?.base)delete prefs.base[uid];
        }
      }
      window.__checkWholeRgbEffect?.();
    }
    for(const [device,value] of levels)window.__rgbProfiles?.setEffectLevels?.(device,value);
  };
  const projection=(cfg,layer=layerFor(cfg))=>{
    return {...cfg,effect:'Интерактивный',brightness:layer.brightness,effectColors:[cfg.effectColors?.[0]||cfg.color,layer.color,'#ffb400'],allColors:{'Интерактивный':layer.allColors,'Интерактивный:base':false}};
  };
  activeLightingConfig=function(create=false){
    const cfg=!activeScopeUids().length&&!devices().has('KD')?firstNumConfig():oldActive(create);
    if(!editing)return cfg;
    state.colorTarget=1;return projection(cfg,editLayer());
  };
  function mutateBase(mutate){
    if(activeScopeUids().length)return oldMutate(mutate);
    const targets=devices();
    if(!targets.has('KD')){
      for(let i=0;i<21;i++)mutate(keyConfig('NUM:'+i,true));
      return;
    }
    // Freeze the independent NumPad settings before changing KD's base.
    const changeNum=targets.has('NUM');
    const keepNum=!changeNum||!medvedJoinedPreview();
    if(keepNum)for(let i=0;i<21;i++)keyConfig('NUM:'+i,true);
    const common=layerKey(layerFor(state)),overrides=[];
    for(const [uid,cfg] of Object.entries(state.keyLighting)){
      if(keepNum&&uid.startsWith('NUM:'))overrides.push([uid,cfg]);
      else if(layerKey(layerFor(cfg))!==common)overrides.push([uid,layerFor(cfg)]);
    }
    oldMutate(mutate);
    for(const [uid,value] of overrides){
      if(keepNum&&uid.startsWith('NUM:')){
        if(changeNum)mutate(value);
        state.keyLighting[uid]=value;
      }else state.keyLighting[uid]={...cloneLightingConfig(state),reactiveLayer:value};
    }

  }
  mutateActiveConfigs=function(mutate){
    if(editing){
      mutateLayers(previous=>{const view=projection(state,previous);mutate(view);return {...previous,color:view.effectColors[1],brightness:view.brightness,allColors:allColorsEnabled(view,'Интерактивный')};});
      for(const device of devices())rememberReaction(device);
      return;
    }
    window.__editNumPreview?.();
    mutateBase(mutate);
    const selected=activeScopeUids();
    for(const target of selected.length?selected:devices()){
      const cfg=baseConfig(target);
      effectBank('base',target)[cfg.effect]=palette(cfg);
    }
  };
  const defaultBackground=Object.freeze({color:'#ffffff',allColors:false,brightness:0});
  const backgroundFor=(uid,effect,snapshot=state)=>{
    const saved=snapshot.previewBackgrounds;
    return saved?.[uid]?.[effect]||saved?.[uid.split(':')[0]]?.[effect]||defaultBackground;
  };
  const backgroundTarget=()=>activeScopeUids()[0]||[...devices()][0];
  const updateScopedEffect=(saved,effect,valueFor)=>{
    const selected=activeScopeUids(),targets=selected.length?selected:[...devices()];
    for(const target of targets){
      const overrides=selected.length?[]:Object.keys(saved).filter(uid=>uid.startsWith(target+':')&&Object.hasOwn(saved[uid],effect));
      for(const uid of [...overrides,target]){
        saved[uid]={...saved[uid],[effect]:valueFor(uid)};
      }
    }
  };
  const setBackground=(effect,patch)=>{
    window.__editNumPreview?.();
    if(Number.isFinite(patch.brightness))patch={...patch,brightness:medvedRgbBrightness.snapPercent(patch.brightness)};
    updateScopedEffect(state.previewBackgrounds||={},effect,uid=>{
      const previous=backgroundFor(uid,effect);
      const brightness=previous===defaultBackground&&patch.brightness===undefined?100:previous.brightness;
      return {...previous,brightness,...patch};
    });
  };
  const reactionKey=standalone=>standalone?'base':'layer';
  const reactionSettings=(uid,standalone,snapshot=state)=>{
    const saved=snapshot.previewReactions?.[reactionKey(standalone)];
    return saved?.[uid]||saved?.[uid.split(':')[0]];
  };
  const sharedControls=device=>window.__rgbProfiles?.controls(state.profile,device)||{brightness:5,speed:4};
  const reactionLevels=(uid,cfg,standalone=false,editing=false)=>{
    const device=uid.split(':')[0],settings=reactionSettings(uid,standalone,editing?state:previewSnapshotFor(device));
    const shared=sharedControls(device),legacyLevel=standalone?5:medvedRgbBrightness.level((cfg.reactiveLayer||state.reactiveLayer)?.brightness);
    // Older profiles already carry a separately dimmed reaction but no link switch.
    const legacy=!settings&&legacyLevel!==5;
    const custom=settings?.linked===false||legacy;
    const source=legacy?{brightness:Math.round(shared.brightness*legacyLevel/5),speed:shared.speed}:custom?settings:shared;
    const brightness=medvedRgbBrightness.level(source.brightness);
    const speed=Math.max(1,Math.min(6,Number(source.speed)||4));
    const base=effectForegroundPower(uid,cfg);
    const power=shared.enabled===false?0:legacy?shared.brightness*legacyLevel/25:(custom?1:base)*brightness/5;
    return {linked:!custom,brightness,speed,power,rate:window.__medvedRgbTiming.rate*speed/4};
  };
  const reactionTarget=()=>editing?[...devices()][0]:backgroundTarget();
  const setReactionSettings=patch=>{
    window.__rgbProfiles?.effectSettings?.();
    window.__editNumPreview?.(editing?'overlay':undefined);
    const standalone=!editing,kind=reactionKey(standalone);
    state.previewReactions||={};
    const saved=state.previewReactions[kind]||(state.previewReactions[kind]={});
    const selected=standalone?activeScopeUids():[],targets=selected.length?selected:[...devices()];
    for(const target of targets){
      const overrides=selected.length?[]:Object.keys(saved).filter(uid=>uid.startsWith(target+':'));
      for(const uid of [...overrides,target]){
        const cfg=keyConfig(uid)||(!uid.includes(':')&&uid==='NUM'?firstNumConfig():state);
        const levels=reactionLevels(uid,cfg,standalone,true);
        const previous=reactionSettings(uid,standalone)||{linked:levels.linked,brightness:levels.brightness,speed:levels.speed};
        saved[uid]={...previous,...patch};
      }
      if(editing)rememberReaction(target);
    }
  };
  window.__lightingLayers={
    selectBaseEffect,rememberEffectLevels,migrateEffectSettings,backgroundFor,editorBackground:effect=>backgroundFor(backgroundTarget()||'KD',effect),setBackground,
    renderBackground:(uid,cfg)=>backgroundFor(uid,cfg.effect,previewSnapshotFor(uid.startsWith('NUM:')?'NUM':'KD')),
    reactionLevels,editorReaction(){const uid=reactionTarget()||'KD';return reactionLevels(uid,keyConfig(uid)||(uid==='NUM'?firstNumConfig():state),!editing,true);},setReactionSettings,
    normalize,normalizeSnapshot:normalizedSnapshot,overlayNeedsNormalization,forConfig:layerFor,
    baseConfig:()=>!activeScopeUids().length&&!devices().has('KD')?firstNumConfig():oldActive(false),
    editorLayer:()=>displayLayer(editLayer(),devices().has('KD')?'KD':'NUM'),devices:()=>[...devices()],
    layerAt,isPreviewMode:mode=>previewOnly.has(mode),
    activePreview(snapshot,device){return previewOnly.has(previewMode(snapshot,device))&&deviceLayer(snapshot,device).enabled;},
    modeFor:cfg=>layerFor(cfg).mode||'tap',
    joinedPoints:joinedReactionPoints,
    point(uid,fallback=null){return uid?.startsWith('KD:')?kdPoint(uid):fallback;},
    delay(from,to,mode){
      if(!from||!to)return null;
      const dx=Math.abs(from[0]-to[0]),dy=Math.abs(from[1]-to[1]);
      if(mode==='glow')return dy<=95?36*Math.round(dx/190):null;
      if(mode==='launch')return 80*Math.round(dx/190);
      if(mode==='wavefront')return 50*(Math.round(dx/190)+Math.round(dy/190));
      if(mode==='cross'&&dx>95&&dy>95)return null;
      return Math.floor((Math.floor(Math.sqrt(dx*dx+dy*dy))+8)/16)*3;
    },
    pulseDuration(mode){return mode==='glow'?240:mode==='launch'?80:180;},
    enabledForKey:key=>{if(!key)return false;const layer=layerAt(key);return layer.enabled&&(layer.mode&&layer.mode!=='tap'||reactionLevels(key.dataset.uid,effectiveConfigForKey(key)).power>0);},
    get editing(){return editing;},
    get editorRevision(){return editorRevision;},
    select(index){const next=index===1?1:0;if(next!==editing)editorRevision++;if(next&&!editing)baseSelection={profile:state.profile,scope:state.scope,selectedUid:state.selectedUid,selectedKey:state.selectedKey,selectedUids:[...(state.selectedUids||[])],colorTarget:state.colorTarget};if(!next&&editing&&baseSelection){const {profile,...selection}=baseSelection;if(profile===state.profile)Object.assign(state,selection);baseSelection=null;}editing=next;if(editing)state.colorTarget=1;document.body.classList.toggle('editing-reaction-layer',!!editing);},
    setEnabled(enabled){mutateLayers(layer=>({...layer,enabled:!!enabled}));},
    setMode(mode){
      if(!previewOnly.has(mode)&&!['tap','cross','ripple'].includes(mode))return;
      window.__editNumPreview?.('overlay');
      const next={KD:deviceLayer(state,'KD'),NUM:deviceLayer(state,'NUM')};
      const preview=state.previewReactions||={},modes=preview.modes||={},settings=preview.layer||={};
      for(const device of devices()){
        const layer=next[device],previous=displayLayer(layer,device).mode||'tap';
        const bank=effectBank('reaction',device);
        const keys=Object.keys(settings).filter(key=>key===device||key.startsWith(device+':'));
        bank[previous]??=reactionPreset(layer,settings,device);
        const preset=bank[mode]||normalize(null);
        next[device]=withMode({...layer,color:preset.color,allColors:preset.allColors,brightness:preset.brightness},
          previewOnly.has(mode)?layer.mode:mode);
        for(const key of keys)delete settings[key];
        Object.assign(settings,copy(preset.levels||{}));
        if(previewOnly.has(mode))modes[device]=mode;else delete modes[device];
      }
      if(medvedJoinedOverlayPreview())next.NUM.enabled=next.KD.enabled;
      writeLayers(next.KD,next.NUM);
    }
  };
})();
