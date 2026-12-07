// Extend the existing palette preference; static colors need no repeating work.
(() => {
  'use strict';
  const originalSupports=supportsAllColors;
  supportsAllColors=effect=>effect==='Статичный'||effect==='Волна'||originalSupports(effect);
  const originalRender=renderModeColorConfig;
  let lastBox=null,lastStamp='';
  renderModeColorConfig=function(){
    const cfg=activeLightingConfig(false),box=$('#modeColorConfig');
    if(!box||cfg.effect!=='Статичный'){lastBox=null;return originalRender();}
    const on=allColorsEnabled(cfg),stamp=JSON.stringify([window.__lightingLayers?.editorRevision??0,on,cfg.color,state.colorTarget]);
    if(lastBox===box&&lastStamp===stamp)return;
    // Keep the original renderer's memo in sync before replacing its static panel.
    originalRender();
    lastBox=box;lastStamp=stamp;
    box.innerHTML='<div class="mode-color-title">Цвета эффекта</div><div class="mode-color-grid">'+
      '<button class="mode-chip '+(on?'active':'')+'" id="effectAllColors"><span class="mode-dot all-colors"></span><span>Все цвета</span><b>'+(on?'ВКЛ':'ВЫКЛ')+'</b></button>'+
      '<button class="mode-chip '+(!on?'active':'')+'" data-target="0"><span class="mode-dot" style="background:'+cfg.color+'"></span><span>Основной цвет</span><b>'+cfg.color+'</b></button></div>';
    $('#effectAllColors').onclick=()=>{
      const next=!allColorsEnabled(activeLightingConfig(false));
      mutateActiveConfigs(c=>setAllColorsEnabled(c,'Статичный',next));
      renderModeColorConfig();applyLighting();markLightingDirty();
    };
    box.querySelector('[data-target]').onclick=()=>{
      mutateActiveConfigs(c=>setAllColorsEnabled(c,'Статичный',false));state.colorTarget=0;
      buildSwatches();renderModeColorConfig();renderColorEditors();applyLighting();markLightingDirty();
    };
    renderColorEditors();
  };
  const originalApply=applyLighting;
  applyLighting=function(){
    const result=originalApply();
    const visibleKeys=$$('#keyboard .key,#numpad .key').filter(k=>k.dataset.device==='KD'?state.kd:state.num);
    const effects=medvedJoinedMotionPreview()?['Статичный','Волна','Пульсация']:['Статичный','Волна'];
    for(const effect of effects){
      const keys=visibleKeys.filter(k=>effectiveConfigForKey(k).effect===effect);
      keys.forEach((key,index)=>{
        const cfg=effectiveConfigForKey(key);if(!allColorsEnabled(cfg,effect))return;
        const color=spectrumColor(medvedPreviewColorPhase(key,index/keys.length),1),power=medvedRgbBrightness.power(cfg.brightness);
        setColorVars(key,'key',color,power);setColorVars(key,'hit',color,power);
      });
    }
    return result;
  };
})();
