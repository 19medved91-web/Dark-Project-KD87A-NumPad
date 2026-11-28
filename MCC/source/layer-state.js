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
  const layerFor=cfg=>{const value=cfg?.reactiveLayer??state.reactiveLayer,mode=value?.mode??state.reactiveLayer?.mode??'tap';return withMode(value,mode,mode==='tap'&&state.reactiveLayer?.mode&&state.reactiveLayer.mode!=='tap');};
  state.reactiveLayer=normalize(null);
  const oldClone=cloneLightingConfig;
  cloneLightingConfig=cfg=>({...oldClone(cfg),reactiveLayer:layerFor(cfg)});
  const oldSnapshot=lightingSnapshot;
  lightingSnapshot=()=>normalizedSnapshot({...oldSnapshot(),reactiveLayer:layerFor(state)});
  const oldEqual=lightingEqual;
  lightingEqual=(a,b)=>oldEqual(normalizedSnapshot(a),normalizedSnapshot(b));
  const oldRestore=restoreLightingSnapshot;
  restoreLightingSnapshot=function(snapshot){snapshot=normalizedSnapshot(snapshot?.brightnessSchema===2?snapshot:medvedRgbBrightness.snapshot(snapshot));if(snapshot)state.reactiveLayer=normalize(snapshot.reactiveLayer);return oldRestore(snapshot);};
  const oldActive=activeLightingConfig,oldMutate=mutateActiveConfigs;
  const devices=()=>new Set(window.__rgbEditTargets?.()??['KD','NUM']);
  const editLayer=()=>deviceLayer(state,devices().has('KD')?'KD':'NUM');
  const writeLayers=(nextKd,nextNum)=>{
    state.reactiveLayer=withMode(nextKd,nextKd.mode||'tap');
    for(const [uid,cfg] of Object.entries(state.keyLighting))if(uid.startsWith('KD:'))cfg.reactiveLayer={...state.reactiveLayer};
    // Retain NUM's independent base settings and full overlay when KD changes.
    for(let i=0;i<21;i++){const uid='NUM:'+i;if(state.keyLighting[uid]||layerKey(nextNum)!==layerKey(nextKd)){const cfg=keyConfig(uid,true);cfg.reactiveLayer=withMode(nextNum,nextNum.mode||'tap',(nextNum.mode||'tap')==='tap'&&(nextKd.mode||'tap')!=='tap');}}
  };
  const mutateLayers=mutate=>{
    const targets=devices(),kd=deviceLayer(state,'KD'),num=deviceLayer(state,'NUM');
    const nextKd=targets.has('KD')?normalize(mutate({...kd})):kd,nextNum=targets.has('NUM')?normalize(mutate({...num})):num;
    writeLayers(nextKd,nextNum);
  };
  const firstNumConfig=()=>keyConfig('NUM:0')||state;
  const projection=(cfg,layer=layerFor(cfg))=>{
    return {...cfg,effect:'Интерактивный',brightness:layer.brightness,effectColors:[cfg.effectColors?.[0]||cfg.color,layer.color,'#ffb400'],allColors:{'Интерактивный':layer.allColors,'Интерактивный:base':false}};
  };
  activeLightingConfig=function(create=false){
    const cfg=!activeScopeUids().length&&!devices().has('KD')?firstNumConfig():oldActive(create);
    if(!editing)return cfg;
    state.colorTarget=1;return projection(cfg,editLayer());
  };
  mutateActiveConfigs=function(mutate){
    if(editing){
      mutateLayers(previous=>{const view=projection(state,previous);mutate(view);return {...previous,color:view.effectColors[1],brightness:view.brightness,allColors:allColorsEnabled(view,'Интерактивный')};});
      return;
    }
    if(activeScopeUids().length)return oldMutate(mutate);
    const targets=devices();
    if(!targets.has('KD')){
      for(let i=0;i<21;i++)mutate(keyConfig('NUM:'+i,true));
      return;
    }
    // Freeze the independent NumPad settings before changing KD's base.
    const keepNum=!targets.has('NUM');
    if(keepNum)for(let i=0;i<21;i++)keyConfig('NUM:'+i,true);
    const common=layerKey(layerFor(state)),overrides=[];
    for(const [uid,cfg] of Object.entries(state.keyLighting)){
      if(keepNum&&uid.startsWith('NUM:'))overrides.push([uid,cfg]);
      else if(layerKey(layerFor(cfg))!==common)overrides.push([uid,layerFor(cfg)]);
    }
    oldMutate(mutate);
    for(const [uid,value] of overrides)
      state.keyLighting[uid]=keepNum&&uid.startsWith('NUM:')?value:{...cloneLightingConfig(state),reactiveLayer:value};

  };
  window.__lightingLayers={
    normalize,normalizeSnapshot:normalizedSnapshot,overlayNeedsNormalization,forConfig:layerFor,
    baseConfig:()=>!activeScopeUids().length&&!devices().has('KD')?firstNumConfig():oldActive(false),
    editorLayer:editLayer,devices:()=>[...devices()],
    modeFor:cfg=>layerFor(cfg).mode||'tap',
    point(uid,fallback=null){if(!uid?.startsWith('KD:'))return fallback;if(!geometry)geometry=new Map(medvedKdRgbMap.slots.map((key,index)=>[key,points[index]]));return geometry.get(uid)||null;},
    delay(from,to,mode){if(!from||!to)return null;const dx=Math.abs(from[0]-to[0]),dy=Math.abs(from[1]-to[1]);if(mode==='cross'&&dx>95&&dy>95)return null;return Math.floor((Math.floor(Math.sqrt(dx*dx+dy*dy))+8)/16)*3;},
    enabledForKey:key=>{if(!key)return false;const layer=layerFor(effectiveConfigForKey(key));return layer.enabled&&(layer.brightness>0||layer.mode==='cross'||layer.mode==='ripple');},
    get editing(){return editing;},
    get editorRevision(){return editorRevision;},
    select(index){const next=index===1?1:0;if(next!==editing)editorRevision++;if(next&&!editing)baseSelection={profile:state.profile,scope:state.scope,selectedUid:state.selectedUid,selectedKey:state.selectedKey,selectedUids:[...(state.selectedUids||[])],colorTarget:state.colorTarget};if(!next&&editing&&baseSelection){const {profile,...selection}=baseSelection;if(profile===state.profile)Object.assign(state,selection);baseSelection=null;}editing=next;if(editing)state.colorTarget=1;document.body.classList.toggle('editing-reaction-layer',!!editing);},
    setEnabled(enabled){mutateLayers(layer=>({...layer,enabled:!!enabled}));},
    setMode(mode){
      if(!['tap','cross','ripple'].includes(mode))return;
      mutateLayers(layer=>withMode(layer,mode));
    }
  };
})();
