// Choose a new spectrum color only on an actual preview hit; no background timer.
(() => {
  'use strict';
  const previousSupports=supportsAllColors;
  supportsAllColors=effect=>effect==='Интерактивный'||previousSupports(effect);
  let hue=0;
  window.__prepareInteractiveSpectrum=key=>{
    if(!key||!rgbPreviewDeviceEnabled(key.dataset.device)||state.view!=='home'||document.hidden||window.__windowsPreview?.forDevice(key.dataset.device)?.active)return;
    const cfg=effectiveConfigForKey(key);
    if(cfg.effect!=='Интерактивный'||!allColorsEnabled(cfg,'Интерактивный'))return;
    if(key.dataset.device==='KD'?!state.kd:!state.num)return;
    hue=(hue+137.50776405003785)%360;
    const rgb=hsvToRgb(hue,.94,1),power=medvedRgbBrightness.power(cfg.brightness);
    setColorVars(key,'hit',rgbToHex(rgb.r,rgb.g,rgb.b),power);
  };
  const previousWire=wireKeys;
  wireKeys=function(){
    previousWire();
    for(const key of $$('#keyboard .key,#numpad .key')){
      const click=key.onclick;
      key.onclick=function(event){window.__prepareInteractiveSpectrum(key);return click.call(this,event);};
    }
  };
  wireKeys();
  const baseSpectrum='Интерактивный:base',hitSpectrum='Интерактивный';
  const previousColor=setActiveColor;
  setActiveColor=function(hex){
    if(activeLightingConfig(false).effect!=='Интерактивный')return previousColor(hex);
    const part=state.colorTarget===1?1:0;
    mutateActiveConfigs(cfg=>{cfg.effectColors[part]=hex;setAllColorsEnabled(cfg,part===0?baseSpectrum:hitSpectrum,false);});
  };
  const previousApply=applyLighting;
  applyLighting=function(){
    const result=previousApply();
    const keys=$$('#keyboard .key,#numpad .key').filter(k=>(k.dataset.device==='KD'?state.kd:state.num)&&effectiveConfigForKey(k).effect==='Интерактивный');
    keys.forEach((key,index)=>{
      const cfg=effectiveConfigForKey(key);if(!allColorsEnabled(cfg,baseSpectrum))return;
      setColorVars(key,'key',spectrumColor(medvedPreviewColorPhase(key,index/keys.length),1),medvedRgbBrightness.power(cfg.brightness));
    });
    return result;
  };
  const previousRender=renderModeColorConfig;
  let lastBox=null,lastStamp='';
  renderModeColorConfig=function(){
    const cfg=activeLightingConfig(false),box=$('#modeColorConfig');
    if(!box||cfg.effect!=='Интерактивный'){lastBox=null;return previousRender();}
    normalizeEffectColorTarget(cfg.effect);
    const flags=[allColorsEnabled(cfg,baseSpectrum),allColorsEnabled(cfg,hitSpectrum)];
    const stamp=JSON.stringify([window.__lightingLayers?.editorRevision??0,cfg.effectColors,state.colorTarget,...flags]);
    if(lastBox===box&&lastStamp===stamp)return;
    previousRender();lastBox=box;lastStamp=stamp;
    box.innerHTML=[0,1].map(part=>
      '<div class="mode-color-title">'+(part===0?'Постоянное свечение':'При нажатии')+'</div><div class="mode-color-grid">'+
      '<button id="'+(part===0?'interactiveBaseAllColors':'effectAllColors')+'" data-interactive-part="'+part+'" class="mode-chip '+(flags[part]?'active':'')+'"><span class="mode-dot all-colors"></span><span>Все цвета</span><b>'+(flags[part]?'ВКЛ':'ВЫКЛ')+'</b></button>'+
      '<button data-target="'+part+'" class="mode-chip '+(!flags[part]&&state.colorTarget===part?'active':'')+'"><span class="mode-dot" style="background:'+cfg.effectColors[part]+'"></span><span>Выбрать цвет</span><b>'+cfg.effectColors[part]+'</b></button></div>'
    ).join('');
    const edit=(part,toggleSpectrum)=>{
      const flag=part===0?baseSpectrum:hitSpectrum;
      const next=toggleSpectrum?!allColorsEnabled(activeLightingConfig(false),flag):false;
      mutateActiveConfigs(c=>setAllColorsEnabled(c,flag,next));state.colorTarget=part;
      buildSwatches();renderModeColorConfig();renderColorEditors();applyLighting();markLightingDirty();
    };
    box.querySelectorAll('[data-interactive-part]').forEach(button=>button.onclick=()=>edit(+button.dataset.interactivePart,true));
    box.querySelectorAll('[data-target]').forEach(button=>button.onclick=()=>edit(+button.dataset.target,false));
    renderColorEditors();
  };
})();
