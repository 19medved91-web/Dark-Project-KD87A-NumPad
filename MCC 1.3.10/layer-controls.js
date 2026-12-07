(() => {
  'use strict';
  const layers=window.__lightingLayers,toolbar=document.createElement('div');
  toolbar.id='lightingLayerToolbar';
  toolbar.innerHTML=`
    <div class="layer-cards" role="group" aria-label="Слои подсветки">
      <button type="button" id="baseLayerButton" class="layer-choice active" aria-haspopup="dialog" aria-controls="layerEffectPicker" aria-expanded="false">
        <span class="layer-label"><small>Основной слой</small><strong></strong></span><i class="layer-graphic" aria-hidden="true"></i>
      </button>
      <button type="button" id="reactionLayerButton" class="layer-choice" aria-haspopup="dialog" aria-controls="layerEffectPicker" aria-expanded="false">
        <span class="layer-label"><small>Второй слой</small><strong></strong></span><i class="layer-graphic" aria-hidden="true"></i>
      </button>
    </div>
    <div id="layerEffectPicker" role="dialog" aria-labelledby="layerPickerTitle" hidden><div id="layerPickerTitle"></div></div>
    <div id="reactionEnabledRow" hidden><span>Второй слой</span><button type="button" id="reactionLayerEnabled" class="switch" aria-label="Включить второй слой" aria-pressed="false"></button></div>`;
  $('.effects .tabs').after(toolbar);
  const cards=[$('#baseLayerButton'),$('#reactionLayerButton')],picker=$('#layerEffectPicker'),grid=$('#effectGrid');
  picker.append(grid);
  const closePicker=(restoreFocus=false)=>{
    if(picker.hidden)return;
    picker.hidden=true;
    const opener=cards.find(card=>card.getAttribute('aria-expanded')==='true');
    if(opener){opener.setAttribute('aria-expanded','false');if(restoreFocus)opener.focus({preventScroll:true});}
  };
  const selectLayer=index=>{
    const wasOpen=cards[index].getAttribute('aria-expanded')==='true';
    closePicker();
    layers.select(index);syncScopeUi();
    if(wasOpen)return;
    $('#layerPickerTitle').textContent=index?'Эффект второго слоя':'Эффект основного слоя';
    picker.hidden=false;
    cards[index].setAttribute('aria-expanded','true');
    (grid.querySelector('.effect.active')||grid.querySelector('.effect'))?.focus({preventScroll:true});
  };
  grid.addEventListener('click',event=>{if(event.target.closest('button.effect'))closePicker(true);});
  toolbar.addEventListener('keydown',event=>{
    if(picker.hidden)return;
    if(event.key==='Escape'){event.preventDefault();closePicker(true);return;}
    const buttons=[...grid.querySelectorAll('button.effect')],at=buttons.indexOf(event.target);
    if(at<0)return;
    const shift={ArrowLeft:-1,ArrowRight:1,ArrowUp:-1,ArrowDown:1}[event.key];
    if(shift){event.preventDefault();buttons[(at+shift+buttons.length)%buttons.length].focus();}
  });
  document.addEventListener('pointerdown',event=>{if(!picker.hidden&&!toolbar.contains(event.target))closePicker();},true);
  toolbar.addEventListener('focusout',event=>{if(event.relatedTarget&&!toolbar.contains(event.relatedTarget))closePicker();});
  for(const tab of $$('.effects [data-etab]'))tab.addEventListener('click',()=>closePicker());
  const reactions=[['tap','Интерактивный','∿∿'],['cross','Крест','✚'],['ripple','Капля','◎'],['glow','Сияние','✧'],['launch','Запуск','↔'],['wavefront','Рябь','≋']],oldBuildEffects=buildEffects;
  buildEffects=function(){
    if(layers.editing!==1)return oldBuildEffects();
    const mode=layers.editorLayer().mode||'tap';
    $('#effectGrid').innerHTML=reactions.map(([id,label,icon])=>'<button class="effect '+(mode===id?'active':'')+'" data-layer-effect="'+id+'"><span class="wave green">'+icon+'</span><span>'+label+'</span></button>').join('');
    $('#effectGrid').querySelectorAll('[data-layer-effect]').forEach(button=>button.onclick=()=>{
      clear();window.__gpuPreview?.discardLayerPulses?.();
      layers.setMode(button.dataset.layerEffect);syncScopeUi();applyLighting();markLightingDirty();
    });
    if(layers.isPreviewMode(mode)){
      const note=document.createElement('small');note.id='reactionCapabilityNote';
      note.textContent='Для записи эффекта устройство должно подтвердить поддержку двухслойной подсветки.';
      note.hidden=layers.devices().every(target=>window.__supportsLayers3(target));
      note.style.gridColumn='1 / -1';$('#effectGrid').appendChild(note);
    }
  };
  const background=document.createElement('div');
  background.id='effectBackgroundControls';background.hidden=true;
  background.innerHTML=`
    <div class="mode-color-title">Цвет фона</div>
    <div class="mode-color-grid">
      <button type="button" class="mode-chip" id="backgroundSpectrum" aria-label="Все цвета фона"><span class="mode-dot all-colors"></span><span>Все цвета</span><b></b></button>
      <button type="button" class="mode-chip" id="effectBackgroundColor" aria-label="Выбрать цвет фона"><span class="mode-dot"></span><span>Выбрать цвет</span><b></b></button>
    </div>
    <label class="reaction-link" id="backgroundMotionRow" hidden><input id="backgroundMotion" type="checkbox"> Движение со скоростью эффекта</label>`;
  $('#modeColorConfig').after(background);
  const baseLevels=document.createElement('div');
  baseLevels.id='baseEffectLevelControls';baseLevels.hidden=true;
  baseLevels.innerHTML=`
    <div class="range"><label for="backgroundBrightness">Яркость фона <b id="backgroundPercent"></b></label><input id="backgroundBrightness" type="range" min="0" max="100" step="20"></div>`;
  $('#speed').closest('.range').after(baseLevels);
  const reaction=document.createElement('div');
  reaction.id='reactionLevelControls';reaction.hidden=true;
  reaction.innerHTML=`
    <label class="reaction-link"><input id="linkReactionLevels" type="checkbox"> Яркость и скорость как у основного</label>
    <div id="separateReactionLevels">
      <div class="range"><label for="reactionBrightness">Яркость при нажатии <b id="reactionPercent"></b></label><input id="reactionBrightness" type="range" min="0" max="5" step="1"></div>
      <div class="range"><label for="reactionSpeed">Скорость отклика <b id="reactionSpeedValue"></b></label><input id="reactionSpeed" type="range" min="1" max="6" step="1"></div>
    </div>`;
  $('#speed').closest('.range').after(reaction);
  const fieldStyle=document.createElement('style');fieldStyle.textContent=`
    #effectBackgroundControls,#baseEffectLevelControls,#reactionLevelControls{border-top:1px solid var(--app-control-line);padding-top:7px;margin-top:8px}
    .reaction-link{display:flex;align-items:center;gap:8px;font-size:13px;min-height:28px;cursor:pointer}
    .reaction-link[hidden]{display:none}
    .reaction-link input{appearance:none;box-sizing:border-box;flex:0 0 16px;width:16px;height:16px;margin:0;border:1.5px solid var(--app-text-tertiary);border-radius:50%;background:var(--panel);display:grid;place-items:center;cursor:pointer}
    .reaction-link input:checked{border-color:var(--accent)}
    .reaction-link input:checked::after{content:'';width:8px;height:8px;border-radius:50%;background:var(--accent)}
    .reaction-link input:focus-visible{outline:2px solid var(--accent);outline-offset:3px}
    @media(forced-colors:active){.reaction-link input:checked::after{background:Highlight;forced-color-adjust:none}}
    body.windows-lighting #baseEffectLevelControls,body.windows-lighting #reactionLevelControls,body.windows-lighting #effectBackgroundControls{display:none!important}
  `;document.head.appendChild(fieldStyle);
  const updateBackgroundControls=(cfg,reactive)=>{
    background.hidden=reactive||!supportsEffectBackground(cfg.effect);
    baseLevels.hidden=background.hidden;
    if(!background.hidden){
      const bg=layers.editorBackground(cfg.effect),spectrum=$('#backgroundSpectrum'),solid=$('#effectBackgroundColor');
      $('#backgroundMotionRow').hidden=!bg.allColors;$('#backgroundMotion').checked=!!bg.movesWithEffect;
      const selected=state.colorTarget==='background'&&!bg.allColors;
      solid.classList.toggle('active',selected);solid.setAttribute('aria-pressed',String(selected));
      solid.querySelector('.mode-dot').style.backgroundColor=bg.color;solid.querySelector('b').textContent=bg.color;
      spectrum.classList.toggle('active',bg.allColors);spectrum.setAttribute('aria-pressed',String(bg.allColors));
      spectrum.querySelector('b').textContent=bg.allColors?'ВКЛ':'ВЫКЛ';
      $('#backgroundBrightness').value=bg.brightness;$('#backgroundPercent').textContent=bg.brightness+'%';
    }
  };
  const renderColors=renderModeColorConfig;
  renderModeColorConfig=function(){renderColors();updateBackgroundControls(layers.baseConfig(),layers.editing===1);};
  const customColor=document.createElement('label');
  customColor.className='custom-editor-color';
  customColor.innerHTML='<input id="customEffectColor" type="color"> Свой цвет';
  $('#swatches').after(customColor);
  const colorInput=customColor.querySelector('input'),renderEditors=renderColorEditors;
  renderColorEditors=function(){
    renderEditors();
    const color=getActiveColor();
    if(colorInput.value!==color)colorInput.value=color;
  };
  colorInput.addEventListener('change',()=>{
    setActiveColor(colorInput.value);
    buildSwatches();renderModeColorConfig();renderColorEditors();applyLighting();markLightingDirty();
  });
  const updateEffectControls=(cfg,reactive)=>{
    updateBackgroundControls(cfg,reactive);
    reaction.hidden=!reactive&&cfg.effect!=='Интерактивный';
    if(!reaction.hidden){
      const levels=layers.editorReaction();
      $('#linkReactionLevels').checked=levels.linked;$('#separateReactionLevels').hidden=levels.linked;
      $('#reactionBrightness').value=levels.brightness;$('#reactionPercent').textContent=levels.brightness*20+'%';
      $('#reactionSpeed').value=levels.speed;$('#reactionSpeedValue').textContent=levels.speed+'/6';
    }
  };
  const applyControl=()=>{
    updateEffectControls(layers.baseConfig(),layers.editing===1);applyLighting();
  };
  const changeBackground=patch=>{layers.setBackground(layers.baseConfig().effect,patch);applyControl();};
  const editBackground=()=>{state.colorTarget='background';buildSwatches();renderModeColorConfig();renderColorEditors();};
  $('#effectBackgroundColor').onclick=()=>{
    if(layers.editorBackground(layers.baseConfig().effect).allColors){changeBackground({allColors:false});markLightingDirty();}
    editBackground();
  };
  $('#backgroundSpectrum').onclick=()=>{
    changeBackground({allColors:!layers.editorBackground(layers.baseConfig().effect).allColors});editBackground();markLightingDirty();
  };
  $('#backgroundBrightness').oninput=e=>changeBackground({brightness:Number(e.target.value)});
  $('#backgroundMotion').onchange=e=>{changeBackground({movesWithEffect:e.target.checked});markLightingDirty();};
  $('#linkReactionLevels').onchange=e=>{layers.setReactionSettings({linked:e.target.checked});applyControl();};
  $('#reactionBrightness').oninput=e=>{layers.setReactionSettings({brightness:Number(e.target.value)});applyControl();};
  $('#reactionSpeed').oninput=e=>{layers.setReactionSettings({speed:Number(e.target.value)});applyControl();};
  for(const panel of [baseLevels,reaction])panel.addEventListener('change',()=>markLightingDirty());
  const update=()=>{
    const cfg=layers.baseConfig(),layer=layers.editorLayer(),enabled=layer.enabled;
    const reactionName=reactions.find(([id])=>id===(layer.mode||'tap'))[1];
    const names=[cfg.effect,reactionName];
    for(let i=0;i<cards.length;i++){
      const card=cards[i],label=card.querySelector('strong'),graphic=card.querySelector('.layer-graphic');
      if(label.textContent!==names[i])label.textContent=names[i];
      const icon=i?(layer.mode||'tap'):cfg.effect;
      if(graphic.dataset.layerIcon!==icon)graphic.dataset.layerIcon=icon;
      card.classList.toggle('active',layers.editing===i);card.setAttribute('aria-pressed',String(layers.editing===i));
    }
    const secondLabel=cards[1].querySelector('small'),secondTitle=enabled?'Второй слой':'Второй слой · выкл';
    if(secondLabel.textContent!==secondTitle)secondLabel.textContent=secondTitle;
    const effectName=enabled?names.join(' + '):cfg.effect;
    const previewLabel=$('#previewEffectName'),caption=window.__lightingPreviewCaption?.(effectName)||effectName;
    if(previewLabel&&previewLabel.textContent!==caption)previewLabel.textContent=caption;
    $('#reactionEnabledRow').hidden=layers.editing!==1;
    $('#reactionLayerEnabled').classList.toggle('on',enabled);$('#reactionLayerEnabled').setAttribute('aria-pressed',String(enabled));
    const reactive=layers.editing===1,hideDirection=reactive||cfg.effect==='Статичный'||cfg.effect==='Интерактивный'||cfg.effect==='Рябь';
    if(reactive){$('#scopeSelected').innerHTML='Все клавиши: <b>'+layers.devices().join(' + ')+'</b>';$$('#keyboard .key,#numpad .key').forEach(key=>key.classList.remove('scope-selected-key','active-key'));}
    updateEffectControls(cfg,reactive);
    $('#speed').closest('.range').hidden=false;$('#directionButtons').hidden=hideDirection;$('#directionButtons').previousElementSibling.hidden=hideDirection;
  };
  const oldScope=syncScopeUi;syncScopeUi=function(){const r=oldScope();update();return r;};
  cards.forEach((card,index)=>card.onclick=()=>selectLayer(index));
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
  const levels=(key,standalone=false)=>layers.reactionLevels(key.dataset.uid,effectiveConfigForKey(key),standalone);
  layers.paintReaction=(key,prefix,color,power)=>{
    const rgb=rgbParts(color).map(channel=>Math.round(channel*power));
    const set=(suffix,value)=>{const name='--'+prefix+suffix;if(key.style.getPropertyValue(name)!==value)key.style.setProperty(name,value);};
    const white=Math.round(255*power);
    set('Color',rgbToHex(...rgb));set('White',rgbToHex(white,white,white));
    set('WhiteFill','rgba('+[white,white,white].join(',')+',.25)');
    set('A12','rgba('+rgb.join(',')+','+(.05+.10*power).toFixed(2)+')');
    set('A55','rgba('+rgb.join(',')+','+(.20+.45*power).toFixed(2)+')');
    set('A82','rgba('+rgb.join(',')+','+(.35+.58*power).toFixed(2)+')');
  };
  layers.mastersChanged=()=>{
    for(const pulse of spatialPulses){setRate(pulse.animation,levels(pulse.key).rate);pulse.recolor();}
    for(const [key,entry] of tapTimers){if(entry.animation)setRate(entry.animation,levels(key).rate);if(entry.recolor)entry.recolor();}
  };
  const fallbackPattern=(origin,mode,eventHue)=>{
    const device=origin.dataset.device,joined=layers.joinedPoints();
    const keys=joined?[...joined.keys()]:$$(device==='KD'?'#keyboard .key':'#numpad .key');
    const rects=joined||device==='KD'?null:new Map(keys.map(key=>[key,key.getBoundingClientRect()]));
    const pitch=rects?[...rects.values()].map(r=>r.width).sort((a,b)=>a-b)[Math.floor(rects.size/2)]+5:1;
    const point=key=>joined?joined.get(key):layers.point(key.dataset.uid,rects?[(rects.get(key).left+rects.get(key).width/2)*190/pitch,(rects.get(key).top+rects.get(key).height/2)*190/pitch]:null);
    const from=point(origin),spectrum=hsvToRgb(eventHue,.94,1);
    for(const key of keys){
      const layer=layers.layerAt(key);if(!rgbPreviewDeviceEnabled(key.dataset.device)||!layer.enabled||levels(key).power===0||(layer.mode||'tap')!==mode)continue;
      const delay=layers.delay(from,point(key),mode);if(delay===null)continue;
      const color=layer.allColors?rgbToHex(spectrum.r,spectrum.g,spectrum.b):layer.color;
      const overlay=document.createElement('span');
      overlay.className='layer-spatial-overlay';overlay.setAttribute('aria-hidden','true');key.appendChild(overlay);
      const recolor=()=>{const power=levels(key).power,rgb=rgbParts(color).map(v=>Math.round(v*power)),hex=rgbToHex(...rgb);overlay.style.borderColor=hex;overlay.style.backgroundColor='rgba('+rgb.join(',')+',.12)';overlay.style.boxShadow='inset 0 0 1px '+hex+',0 0 '+(3+12*power)+'px '+hex;};recolor();
      const curve='cubic-bezier(.333333,0,.666667,1)',animation=overlay.animate([{opacity:0,offset:0,easing:curve},{opacity:1,offset:32/180,easing:curve},{opacity:0,offset:1}],{delay,duration:layers.pulseDuration(mode),fill:'none'});
      setRate(animation,levels(key).rate);
      const pulse={key,animation,overlay,recolor};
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
    const layer=layers.layerAt(key);let color=layer.color;
    const mode=layer.mode||'tap';
    if(mode!=='tap'){
      const joined=layers.joinedPoints();
      const keys=joined?[...joined.keys()]:$$(key.dataset.device==='KD'?'#keyboard .key':'#numpad .key');
      const spectrum=layer.allColors||keys.some(target=>{
        const value=layers.layerAt(target);
        if(!value.enabled||levels(target).power===0||!value.allColors||(value.mode||'tap')!==mode)return false;
        if(joined)return layers.delay(joined.get(key),joined.get(target),mode)!==null;
        return key.dataset.device!=='KD'||layers.delay(layers.point(key.dataset.uid),layers.point(target.dataset.uid),mode)!==null;
      });
      const profile=Math.max(0,Math.min(2,state.profile-1));
      const hues=joined?patternHues.KD:patternHues[key.dataset.device]||patternHues.KD;
      if(spectrum)hues[profile]=(hues[profile]+137.51)%360;
      const eventHue=hues[profile];
      if(!window.__gpuPreview?.hitOverlay(key.dataset.uid,color,layer.brightness,mode,eventHue))fallbackPattern(key,mode,eventHue);
      return;
    }
    if(levels(key).power===0)return;
    if(layer.allColors){hue=(hue+137.50776405003785)%360;const c=hsvToRgb(hue,.94,1);color=rgbToHex(c.r,c.g,c.b);}
    const accelerated=window.__gpuPreview?.hitOverlay(key.dataset.uid,color,layer.brightness);
    const recolor=accelerated?null:()=>layers.paintReaction(key,'overlay',color,levels(key).power);
    if(recolor)recolor();
    key.classList.toggle('layer-css-hit',!accelerated);
    clearTimeout(tapTimers.get(key)?.timer);key.classList.remove('layer-reactive-hit');void key.offsetWidth;key.classList.add('layer-reactive-hit');
    const entry={timer:null,recolor};tapTimers.set(key,entry);const finish=()=>{if(tapTimers.get(key)!==entry)return;tapTimers.delete(key);key.classList.remove('layer-reactive-hit','layer-css-hit');};
    const animation=key.getAnimations({subtree:true}).find(a=>a.animationName===(accelerated?'medvedLayerKey':'medvedLayerFallback'));
    if(animation){entry.animation=animation;setRate(animation,levels(key).rate);animation.finished.then(finish,finish);}else entry.timer=setTimeout(finish,760/levels(key).rate);
  };
  const oldApply=applyLighting;applyLighting=function(){clear();return oldApply();};
  const oldNavigate=navigate;navigate=function(view){if(state.view==='home'&&view!=='home'&&view!=='lighting'){closePicker();clear();}return oldNavigate(view);};
  document.addEventListener('visibilitychange',()=>{if(document.hidden)clear();});
  const style=document.createElement('style');style.textContent=`
    .editing-reaction-layer #effectGrid .effect:not([data-layer-effect]){display:none}.editing-reaction-layer #modeColorConfig>.mode-color-title:first-child,.editing-reaction-layer #modeColorConfig>.mode-color-grid:nth-child(2){display:none}#directionButtons[hidden],.title[hidden],.range[hidden]{display:none!important}
    #keyboard .key.gpu-preview-key.layer-reactive-hit,#numpad .key.gpu-preview-key.layer-reactive-hit{animation:medvedLayerKey .72s ease-out 1!important}@keyframes medvedLayerKey{from{transform:scale(.95)}to{transform:scale(1)}}
    .key.layer-css-hit::after{content:'';position:absolute;inset:-1px;border:1px solid var(--overlayColor);border-radius:inherit;pointer-events:none;background:var(--overlayA12);box-shadow:inset 0 0 1px var(--overlayA82),0 0 18px var(--overlayA55);animation:medvedLayerFallback .72s ease-out 1;opacity:0}@keyframes medvedLayerFallback{0%{opacity:1;border-color:var(--overlayWhite);background:var(--overlayWhite)}35%{opacity:1;border-color:var(--overlayColor);background:var(--overlayA12)}100%{opacity:0}}
    .layer-spatial-overlay{position:absolute;inset:-1px;border:1px solid;border-radius:inherit;pointer-events:none;opacity:0}
  `;document.head.appendChild(style);update();
})();
