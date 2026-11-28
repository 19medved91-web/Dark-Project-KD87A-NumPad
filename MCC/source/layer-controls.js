(() => {
  'use strict';
  const layers=window.__lightingLayers,toolbar=document.createElement('div');
  toolbar.id='lightingLayerToolbar';toolbar.innerHTML='<button id="baseLayerButton" class="layer-choice active">1 · Основной</button><button id="reactionLayerButton" class="layer-choice">2 · Интерактивный</button><button id="reactionLayerEnabled" class="layer-enable" aria-label="Включить второй слой">ВЫКЛ</button>';
  $('.effects .tabs').after(toolbar);
  const reactions=[['tap','Интерактивный','∿∿'],['cross','Крест','✚'],['ripple','Капля','◎']],oldBuildEffects=buildEffects;
  buildEffects=function(){
    if(layers.editing!==1)return oldBuildEffects();
    const mode=layers.editorLayer().mode||'tap';
    $('#effectGrid').innerHTML=reactions.map(([id,label,icon])=>'<button class="effect '+(mode===id?'active':'')+'" data-layer-effect="'+id+'"><span class="wave green">'+icon+'</span><span>'+label+'</span></button>').join('');
    $('#effectGrid').querySelectorAll('[data-layer-effect]').forEach(button=>button.onclick=()=>{
      clear();window.__gpuPreview?.discardLayerPulses?.();
      layers.setMode(button.dataset.layerEffect);syncScopeUi();applyLighting();markLightingDirty();
    });
  };
  const scopeText={all:$('#scopeAll').textContent,key:$('#scopeKey').textContent};
  const update=()=>{
    const cfg=layers.baseConfig(),layer=layers.editorLayer(),enabled=layer.enabled;
    $('#baseLayerButton').textContent='1 · '+cfg.effect;$('#baseLayerButton').title='Слой 1 — '+cfg.effect;$('#baseLayerButton').classList.toggle('active',layers.editing===0);
    const reactionName=reactions.find(([id])=>id===(layer.mode||'tap'))[1];
    $('#reactionLayerButton').textContent='2 · '+reactionName;$('#reactionLayerButton').title='Слой 2 — '+reactionName;
    $('#reactionLayerButton').classList.toggle('active',layers.editing===1);
    $('#reactionLayerEnabled').textContent=enabled?'ВКЛ':'ВЫКЛ';$('#reactionLayerEnabled').classList.toggle('active',enabled);$('#reactionLayerEnabled').setAttribute('aria-pressed',String(enabled));
    const reactive=layers.editing===1,hideDirection=reactive||cfg.effect==='Статичный'||cfg.effect==='Интерактивный';
    $('#scopeAll').textContent=reactive?'KD + NUM':scopeText.all;$('#scopeKey').textContent=reactive?'Устройство':scopeText.key;
    if(reactive){$('#scopeSelected').innerHTML='Все клавиши: <b>'+layers.devices().join(' + ')+'</b>';$$('#keyboard .key,#numpad .key').forEach(key=>key.classList.remove('scope-selected-key','active-key'));}
    if(reactive){$('#bright').max='5';$('#bright').value=layer.brightness;$('#brightVal').textContent=medvedRgbBrightness.label(layer.brightness);$('#bright').closest('.range').querySelector('label span').textContent='Яркость интерактивного слоя';}
    $('#speed').closest('.range').hidden=false;$('#directionButtons').hidden=hideDirection;$('#directionButtons').previousElementSibling.hidden=hideDirection;
  };
  const oldScope=syncScopeUi;syncScopeUi=function(){const r=oldScope();update();return r;};
  $('#baseLayerButton').onclick=()=>{layers.select(0);syncScopeUi();};
  $('#reactionLayerButton').onclick=()=>{layers.select(1);syncScopeUi();};
  $('#reactionLayerEnabled').onclick=()=>{layers.setEnabled(!layers.editorLayer().enabled);applyLighting();syncScopeUi();markLightingDirty();};
  $('#devicePanel').addEventListener('pointerdown',event=>{if(layers.editing===1)event.stopImmediatePropagation();},true);
  let hue=0;
  const patternHues={KD:[0,0,0],NUM:[0,0,0]},tapTimers=new Map(),spatialPulses=new Set(),oldPrepare=window.__prepareInteractiveSpectrum;
  const clear=()=>{
    for(const [key,entry] of tapTimers){clearTimeout(entry.timer);key.classList.remove('layer-reactive-hit','layer-css-hit');}
    tapTimers.clear();
    for(const pulse of spatialPulses){pulse.animation.cancel();pulse.overlay.remove();}
    spatialPulses.clear();
  };
  const setRate=(animation,rate)=>{if(animation.updatePlaybackRate)animation.updatePlaybackRate(rate);else animation.playbackRate=rate;};
  layers.mastersChanged=()=>{
    for(const pulse of spatialPulses){setRate(pulse.animation,window.__medvedRgbTiming.playbackRate(pulse.device));pulse.recolor();}
  };
  const fallbackPattern=(origin,mode,eventHue)=>{
    const device=origin.dataset.device,keys=$$(device==='KD'?'#keyboard .key':'#numpad .key');
    const rects=device==='KD'?null:new Map(keys.map(key=>[key,key.getBoundingClientRect()]));
    const pitch=rects?[...rects.values()].map(r=>r.width).sort((a,b)=>a-b)[Math.floor(rects.size/2)]+5:1;
    const point=key=>layers.point(key.dataset.uid,rects?[(rects.get(key).left+rects.get(key).width/2)*190/pitch,(rects.get(key).top+rects.get(key).height/2)*190/pitch]:null);
    const from=point(origin),factor=Math.max(.01,window.__medvedRgbTiming.playbackRate(device)),spectrum=hsvToRgb(eventHue,.94,1);
    for(const key of keys){
      const layer=layers.forConfig(effectiveConfigForKey(key));if(!layer.enabled||layer.brightness===0||(layer.mode||'tap')!==mode)continue;
      const delay=layers.delay(from,point(key),mode);if(delay===null)continue;
      const color=layer.allColors?rgbToHex(spectrum.r,spectrum.g,spectrum.b):layer.color;
      const overlay=document.createElement('span');
      overlay.className='layer-spatial-overlay';overlay.setAttribute('aria-hidden','true');key.appendChild(overlay);
      const recolor=()=>{const power=medvedRgbBrightness.power(layer.brightness)*(window.__gpuPreview?.fallbackBrightness(key)??1),rgb=rgbParts(color).map(v=>Math.round(v*power)),hex=rgbToHex(...rgb);overlay.style.borderColor=hex;overlay.style.backgroundColor='rgba('+rgb.join(',')+',.12)';overlay.style.boxShadow='inset 0 0 1px '+hex+',0 0 '+(3+12*power)+'px '+hex;};recolor();
      const curve='cubic-bezier(.333333,0,.666667,1)',animation=overlay.animate([{opacity:0,offset:0,easing:curve},{opacity:1,offset:32/180,easing:curve},{opacity:0,offset:1}],{delay,duration:180,fill:'none'});
      setRate(animation,factor);
      const pulse={device,animation,overlay,recolor};
      spatialPulses.add(pulse);
      const finish=()=>{if(spatialPulses.delete(pulse))overlay.remove();};
      animation.finished.then(finish,finish);
    }
  };
  window.__prepareInteractiveSpectrum=key=>{
    if(key&&window.__windowsPreview?.forDevice(key.dataset.device)?.active)return;
    // Layer1 owns its own hit colour even while layer2 is enabled.
    oldPrepare?.(key);
    if(!layers.enabledForKey(key))return;
    if(!rgbPreviewDeviceEnabled(key.dataset.device)||state.view!=='home'||document.hidden||(key.dataset.device==='KD'?!state.kd:!state.num))return;
    const layer=layers.forConfig(effectiveConfigForKey(key));let color=layer.color;
    const mode=layer.mode||'tap';
    if(mode!=='tap'){
      const spectrum=layer.allColors||$$(key.dataset.device==='KD'?'#keyboard .key':'#numpad .key').some(target=>{
        const value=layers.forConfig(effectiveConfigForKey(target));
        if(!value.enabled||value.brightness===0||!value.allColors||(value.mode||'tap')!==mode)return false;
        return key.dataset.device!=='KD'||layers.delay(layers.point(key.dataset.uid),layers.point(target.dataset.uid),mode)!==null;
      });
      const profile=Math.max(0,Math.min(2,state.profile-1));
      const hues=patternHues[key.dataset.device]||patternHues.KD;
      if(spectrum)hues[profile]=(hues[profile]+137.51)%360;
      const eventHue=hues[profile];
      if(!window.__gpuPreview?.hitOverlay(key.dataset.uid,color,layer.brightness,mode,eventHue))fallbackPattern(key,mode,eventHue);
      return;
    }
    if(layer.allColors){hue=(hue+137.50776405003785)%360;const c=hsvToRgb(hue,.94,1);color=rgbToHex(c.r,c.g,c.b);}
    const accelerated=window.__gpuPreview?.hitOverlay(key.dataset.uid,color,layer.brightness);
    if(!accelerated){setColorVars(key,'overlay',color,medvedRgbBrightness.power(layer.brightness));const master=window.__gpuPreview?.fallbackBrightness(key)??1;key.style.setProperty('--overlayWhite',rgbToHex(...[255,255,255].map(v=>v*medvedRgbBrightness.power(layer.brightness)*(key.dataset.device==='KD'?master:1))));}
    key.classList.toggle('layer-css-hit',!accelerated);
    clearTimeout(tapTimers.get(key)?.timer);key.classList.remove('layer-reactive-hit');void key.offsetWidth;key.classList.add('layer-reactive-hit');
    const entry={timer:null};tapTimers.set(key,entry);const finish=()=>{if(tapTimers.get(key)!==entry)return;tapTimers.delete(key);key.classList.remove('layer-reactive-hit','layer-css-hit');};
    const animation=key.getAnimations({subtree:true}).find(a=>a.animationName===(accelerated?'medvedLayerKey':'medvedLayerFallback'));
    if(animation){setRate(animation,window.__medvedRgbTiming.playbackRate(key.dataset.device));animation.finished.then(finish,finish);}else entry.timer=setTimeout(finish,760/Math.max(.01,window.__medvedRgbTiming.playbackRate(key.dataset.device)));
  };
  const oldApply=applyLighting;applyLighting=function(){clear();return oldApply();};
  const oldNavigate=navigate;navigate=function(view){if(state.view==='home'&&view!=='home'&&view!=='lighting')clear();return oldNavigate(view);};
  document.addEventListener('visibilitychange',()=>{if(document.hidden)clear();});
  const style=document.createElement('style');style.textContent=`
    #lightingLayerToolbar{display:flex;gap:5px;margin:-4px 0 8px;height:29px}.layer-choice,.layer-enable{min-width:0;border:1px solid var(--app-control-line);background:var(--panel);border-radius:6px;color:var(--app-text-tertiary);font:inherit;font-size:11px;padding:0 5px}.layer-choice{flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.layer-enable{flex:none;width:43px}.layer-choice.active,.layer-enable.active{border-color:var(--accent);color:var(--app-active-text)}.effects .effect{height:62px}.effects .effect-content{height:237px}
    .editing-reaction-layer #effectGrid .effect:not([data-layer-effect]){display:none}.editing-reaction-layer #modeColorConfig>.mode-color-title:first-child,.editing-reaction-layer #modeColorConfig>.mode-color-grid:nth-child(2){display:none}#directionButtons[hidden],.title[hidden],.range[hidden]{display:none!important}
    #keyboard .key.gpu-preview-key.layer-reactive-hit,#numpad .key.gpu-preview-key.layer-reactive-hit{animation:medvedLayerKey .72s ease-out 1!important}@keyframes medvedLayerKey{from{transform:scale(.95)}to{transform:scale(1)}}
    .key.layer-css-hit::after{content:'';position:absolute;inset:-1px;border:1px solid var(--overlayColor);border-radius:inherit;pointer-events:none;background:var(--overlayA12);box-shadow:inset 0 0 1px var(--overlayA82),0 0 18px var(--overlayA55);animation:medvedLayerFallback .72s ease-out 1;opacity:0}@keyframes medvedLayerFallback{0%{opacity:1;border-color:var(--overlayWhite);background:var(--overlayWhite)}35%{opacity:1;border-color:var(--overlayColor);background:var(--overlayA12)}100%{opacity:0}}
    .layer-spatial-overlay{position:absolute;inset:-1px;border:1px solid;border-radius:inherit;pointer-events:none;opacity:0}
  `;document.head.appendChild(style);update();
})();
