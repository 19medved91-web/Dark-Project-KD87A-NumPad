// Both MEDVED renderers use KD's time and the visible positions of the two devices when linked.
function medvedJoinedOverlayPreview() {
  return state.sync && state.kd && state.num &&
    !window.__windowsPreview?.forDevice('KD')?.active && !window.__windowsPreview?.forDevice('NUM')?.active;
}
function medvedJoinedPreview() {
  return medvedJoinedOverlayPreview() && window.__rgbWholePreview?.()!==false;
}
let medvedIndependentMotion=false;
function refreshJoinedMotion() {
  const before=medvedIndependentMotion;
  medvedIndependentMotion=medvedJoinedOverlayPreview() && window.__rgbSharedMotion?.()===true;
  return before!==medvedIndependentMotion;
}
function medvedJoinedMotionPreview() {
  return medvedJoinedPreview() || medvedIndependentMotion && medvedJoinedOverlayPreview();
}
function medvedPreviewGroups(keys) {
  if(medvedJoinedMotionPreview())return keys.length?[{device:'KD',keys}]:[];
  return ['KD','NUM'].map(device=>({device,keys:keys.filter(key=>key.dataset.device===device)})).filter(group=>group.keys.length);
}
// Cross and ripple distances use 190 units per key pitch. Screen coordinates include the
// gap between devices and follow the selected order, including at a different window zoom.
let medvedJoinedField=null;
function medvedJoinedGeometry() {
  if(medvedJoinedField)return medvedJoinedField;
  const points=new Map(),num=[];
  let minX=Infinity,maxX=-Infinity;
  for(const key of $$('#keyboard .key,#numpad .key')){
    const r=key.getBoundingClientRect(),center=[r.left+r.width/2,r.top+r.height/2];
    points.set(key,center);
    minX=Math.min(minX,center[0]);maxX=Math.max(maxX,center[0]);
    if(key.dataset.device==='NUM')num.push(center);
  }
  const pitch=num.length>1?Math.abs(num[1][0]-num[0][0]):0,scale=pitch>0?190/pitch:1;
  for(const p of points.values()){p[0]*=scale;p[1]*=scale;}
  medvedJoinedField={points,minX:minX*scale,spanX:Math.max(1,(maxX-minX)*scale)};
  return medvedJoinedField;
}
function medvedPreviewColorPhase(key,fallback) {
  if(!medvedJoinedMotionPreview()||document.hidden||state.view!=='home')return fallback;
  const field=medvedJoinedGeometry(),point=field.points.get(key);
  return point?(point[0]-field.minX)/field.spanX:fallback;
}
// Preserve the prototype's effect formulas and CSS; batch repeated layout work.
(() => {
  'use strict';
  const medvedTimeFactor=.5,hitCompletions=new WeakMap();
  const playbackRate=device=>window.__gpuPreview?.speedFactor(device)??window.__appPerformance?.speedFactor(device)??medvedTimeFactor;
  window.__medvedRgbTiming=Object.freeze({rate:medvedTimeFactor,playbackRate,
    finishHit(key,done=()=>key.classList.remove('reactive-hit')){
      hitCompletions.get(key)?.cancel();
      const entry={timer:null,cancel(){clearTimeout(entry.timer);if(hitCompletions.get(key)===entry)hitCompletions.delete(key);}};
      hitCompletions.set(key,entry);
      const finish=()=>{if(hitCompletions.get(key)!==entry)return;hitCompletions.delete(key);done();};
      const animation=key.getAnimations({subtree:true}).find(value=>['medvedHit','medvedGpuTransform'].includes(value.animationName));
      const rate=window.__lightingLayers?.reactionLevels?.(key.dataset.uid,effectiveConfigForKey(key),true)?.rate??playbackRate(key.dataset.device);
      if(animation){if(animation.updatePlaybackRate)animation.updatePlaybackRate(rate);else animation.playbackRate=rate;animation.finished.then(finish,finish);}
      else entry.timer=setTimeout(finish,760/Math.max(.01,rate));
      return entry.cancel;
    }
  });
  const originalApply=applyLighting,originalPhase=rainbowSpatialPhase;
  const rows=[4,4,4,3,4,2];
  const kdRowSlots=edges=>edges.flatMap((slot,row)=>Array(rows[row]).fill(slot));
  const leftRows=kdRowSlots([0,14,31,48,61,74]),rightRows=kdRowSlots([13,30,47,60,73,84]);
  let phases=null;
  function rainbowPhases() {
    const items=spatialLightingItems();
    if(medvedJoinedMotionPreview()){
      const edge=state.numSide==='left'?leftRows:rightRows;
      for(const item of items){
        item.group=effectiveConfigForKey(item.key).effect;
        if(item.group==='Волна'){
          // Use the physical KD row for the vertical phase, even on a tall NUM key.
          // X stays in screen coordinates so horizontal effects follow the selected side.
          const {uid,device}=item.key.dataset;
          const rowKey=device==='NUM'?medvedKdRgbMap.slots[edge[Number(uid.slice(4))]]:uid;
          item.y=window.__lightingLayers.point(rowKey)[1];
        }
      }
    }
    return medvedSpatialPhases(items);
  }
  rainbowSpatialPhase=function(key,cfg) {
    if(phases)return medvedSpatialOffset(phases.get(key),cfg.direction);
    if(cfg.effect==='Волна'&&(cfg.direction==='up'||cfg.direction==='down')&&medvedJoinedMotionPreview())
      return medvedSpatialOffset(rainbowPhases().get(key),cfg.direction);
    return originalPhase(key,cfg);
  };
  applyLighting=function() {
    // Read all geometry before the first key style write; never retain it across renders.
    medvedJoinedField=null;
    refreshJoinedMotion();
    phases=rainbowPhases();
    try{return originalApply()}finally{phases=null}
  };
  // Sliders used to recreate every effect button and color editor several times per event.
  if(window.__nativeTestMode)window.__originalColorControls={buildEffects,buildSwatches,renderModeColorConfig,renderColorEditors};
  function memoize(render,selector,signature) {
    let element=null,stamp;
    const editorStamp=()=>JSON.stringify([window.__lightingLayers?.editorRevision??0,signature()]);
    return function(...args) {
      const current=$(selector),next=editorStamp();
      if(current&&current===element&&next===stamp)return;
      const result=render.apply(this,args);element=current;stamp=editorStamp();return result;
    };
  }
  buildEffects=memoize(buildEffects,'#effectGrid',selectedBaseEffect);
  buildSwatches=memoize(buildSwatches,'#swatches',()=>getActiveColor());
  renderModeColorConfig=memoize(renderModeColorConfig,'#modeColorConfig',()=>{
    const cfg=activeLightingConfig(false);
    return JSON.stringify([cfg.effect,cfg.effectColors,state.colorTarget,allColorsEnabled(cfg)]);
  });
  const originalEditors=renderColorEditors;
  let editorColor=null,editorRevision=-1;
  renderColorEditors=function(){
    const color=getActiveColor(),channels=rgbParts(color),revision=window.__lightingLayers?.editorRevision??0;
    const unchanged=['rgbR','rgbG','rgbB'].every((id,i)=>!$('#'+id)||$('#'+id).value===String(channels[i]));
    if(color===editorColor&&unchanged&&revision===editorRevision)return;
    originalEditors();editorColor=color;editorRevision=revision;
  };
  addEventListener('resize',()=>{editorColor=null;medvedJoinedField=null;if(state.view==='home')renderColorEditors()},{passive:true});
  // A hidden schema has no frames to show. Resume its engines on return to Home.
  const originalActive=activeDynamicEffects;
  activeDynamicEffects=function(){return state.view==='home'?originalActive():new Set()};
  const originalNavigate=navigate;
  navigate=function(view){const before=state.view;originalNavigate(view);if(before!==state.view){if(state.view==='home'){editorColor=null;applyLighting()}else syncAnimationEngines()}};
  const style=document.createElement('style');
  style.textContent='.home-only.hidden .key,.home-only.hidden .wave{animation-play-state:paused!important}.keyboard .key,.num-pad .key{will-change:auto}';
  document.head.appendChild(style);
})();
