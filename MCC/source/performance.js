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
      const rate=playbackRate(key.dataset.device);
      if(animation){if(animation.updatePlaybackRate)animation.updatePlaybackRate(rate);else animation.playbackRate=rate;animation.finished.then(finish,finish);}
      else entry.timer=setTimeout(finish,760/Math.max(.01,rate));
      return entry.cancel;
    }
  });
  const originalApply=applyLighting,originalPhase=rainbowSpatialPhase;
  let phases=null;
  function rainbowPhases() { return medvedSpatialPhases(spatialLightingItems()); }
  rainbowSpatialPhase=function(key,cfg) {
    return phases?medvedSpatialOffset(phases.get(key),cfg.direction):originalPhase(key,cfg);
  };
  applyLighting=function() {
    // Read all geometry before the first key style write; never retain it across renders.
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
  buildEffects=memoize(buildEffects,'#effectGrid',()=>activeLightingConfig(false).effect);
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
  addEventListener('resize',()=>{editorColor=null;if(state.view==='home')renderColorEditors()},{passive:true});
  // A hidden schema has no frames to show. Resume its engines on return to Home.
  const originalActive=activeDynamicEffects;
  activeDynamicEffects=function(){return state.view==='home'?originalActive():new Set()};
  const originalNavigate=navigate;
  navigate=function(view){const before=state.view;originalNavigate(view);if(before!==state.view){if(state.view==='home'){editorColor=null;applyLighting()}else syncAnimationEngines()}};
  const style=document.createElement('style');
  style.textContent='.home-only.hidden .key,.home-only.hidden .wave{animation-play-state:paused!important}.keyboard .key,.num-pad .key{will-change:auto}';
  document.head.appendChild(style);
})();
