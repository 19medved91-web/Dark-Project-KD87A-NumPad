const medvedG502Windows = (() => {
  'use strict';
  const effectNames = [[0,'Статичный','fixed'],[1,'Дыхание','breathing'],[2,'Радуга','cycle'],
    [4,'Волна','wave'],[5,'Колесо','wheel'],[6,'Градиент','gradient']];
  const colorRow = (field,title) => `<label class="g502-system-color"><span>${title}</span>
    <input type="color" data-windows-${field}><output></output></label>`;
  const rangeRow = (field,title,min,max) => `<label class="g502-effect-range"><span>${title}</span>
    <input type="range" min="${min}" max="${max}" step="1" data-windows-${field}><output></output></label>`;
  const effects = `<section class="g502-system-effects" data-windows-effects hidden>
    <h3>Эффекты Windows</h3>
    <div class="effect-grid g502-effect-grid" data-windows-modes role="group" aria-label="Эффекты Windows"></div>
    <div class="g502-system-colors">${colorRow('color','Основной цвет')}${colorRow('color2','Второй цвет')}</div>
    ${rangeRow('brightness','Яркость',0,100)}${rangeRow('speed','Скорость',1,10)}
    <p class="hint" data-windows-effect-note role="status" hidden></p>
  </section>`;
  const policy = `<label class="g502-system-policy"><span>Динамическое освещение Windows</span>
    <input type="checkbox" role="switch" data-windows-toggle></label>
    <div class="windows-appearance-panel" data-windows-picker hidden>
      <label class="windows-effect-label" for="g502WindowsEffect">Эффект Windows</label>
      <select class="field" id="g502WindowsEffect" data-windows-effect>
        <option value="" disabled hidden>Не подтверждён</option>
        ${effectNames.map(([id,label])=>`<option value="${id}">${label}</option>`).join('')}
      </select>
    </div>
    <p class="hint" data-windows-policy-note role="status"></p>`;
  const isColor=value=>/^#[\da-f]{6}$/i.test(value||'');
  function staticColor(s){
    if(!s?.appearanceKnown || s.effect!==0 || !s.brightnessKnown || !Number.isInteger(s.brightness))return null;
    const color=s.usesAccent?s.accentColor:s.color;
    if(!isColor(color) || s.brightness<0 || s.brightness>100)return null;
    const channels=color.slice(1).match(/../g).map(v=>Math.round(parseInt(v,16)*s.brightness/100));
    return '#'+channels.map(v=>v.toString(16).padStart(2,'0')).join('');
  }
  function paint(page,device,pending,send){
    const s=device.windowsLighting;
    const get=key=>page.querySelector('[data-windows-'+key+']');
    const knownFlag=!!s?.known && typeof s.enabled==='boolean';
    const windowsKnown=s===null || s?.globalEnabled===false || (knownFlag && (!s.enabled || s.globalEnabled===true));
    const windowsActive=!!(knownFlag && s.enabled && s.globalEnabled===true && device.onboardMode===false);
    const busy=!!pending || !device.connected || !device.deviceKey || device.onboardMode!==false || !s?.revision;
    const dispatch=(action,fields)=>send(action,{deviceKey:device.deviceKey,revision:s.revision,...fields});
    const toggle=get('toggle');
    toggle.checked=knownFlag && s.enabled;
    toggle.indeterminate=!!s && !knownFlag;
    toggle.disabled=busy || !knownFlag || (!s.enabled && s.globalEnabled!==true);
    toggle.onchange=()=>{
      const enabled=toggle.checked;
      toggle.checked=knownFlag && s.enabled;
      if(!toggle.disabled)dispatch('setWindowsLighting',{enabled});
    };
    get('policy-note').textContent=device.onboardMode===true?'Подсветкой управляет активный слот мыши.':
      s===undefined?'Состояние динамического освещения ещё не прочитано.':
      !s?'Windows не предоставила динамическое освещение для этой мыши.':
      s.error || (!knownFlag?'Не удалось прочитать настройку Windows для этой мыши.':
      s.globalEnabled===false?'Общий переключатель динамического освещения в Windows выключен.':
      s.globalEnabled!==true?'Не удалось прочитать общий переключатель Windows.':
      windowsActive?'':
      'Подсветка мыши настраивается в Центре.');
    get('policy-note').hidden=!get('policy-note').textContent;
    get('picker').hidden=!windowsActive;
    get('effects').hidden=!windowsActive;
    const context={windowsKnown,windowsActive,windowsColor:windowsActive?staticColor(s):null};
    if(!windowsActive)return context;
    const hasEffect=s.appearanceKnown && effectNames.some(([value])=>value===s.effect);
    const picker=get('effect'),locked=busy || !hasEffect || !s.speedKnown;
    const choose=effect=>{
      if(!locked && effect!==s.effect && effectNames.some(([id])=>id===effect))
        dispatch('setWindowsAppearance',{fields:1,effect});
    };
    picker.disabled=locked;
    picker.value=hasEffect?String(s.effect):'';
    picker.onchange=()=>{if(picker.value!=='')choose(Number(picker.value));};
    window.medvedG502Lights.paintEffectCards(get('modes'),effectNames,hasEffect?s.effect:null,locked,choose);
    for(const [field,mask,visible] of [['color',2,s.effect!==2],['color2',4,[4,5,6].includes(s.effect)]]){
      const input=get(field),row=input.closest('label');
      row.hidden=!hasEffect || !visible;
      const accent=field==='color' && s.usesAccent;
      const shown=accent?s.accentColor:s[field];
      input.disabled=busy || row.hidden;
      input.value=isColor(shown)?shown:'#ffffff';
      row.querySelector('output').textContent=isColor(shown)?shown.toUpperCase():'—';
      input.onchange=()=>{if(!input.disabled)dispatch('setWindowsAppearance',{fields:mask,[field]:input.value});};
    }
    for(const [field,readable,min,max,unit] of [
      ['brightness',s.brightnessKnown,0,100,' %'],['speed',s.speedKnown,1,10,'/10']]){
      const input=get(field),row=input.closest('label'),out=row.querySelector('output');
      row.hidden=field==='speed' && (!hasEffect || ![1,2,4,5].includes(s.effect));
      const valid=readable && Number.isInteger(s[field]) && s[field]>=min && s[field]<=max;
      input.disabled=busy || row.hidden || !valid;
      input.value=valid?s[field]:min;
      out.textContent=valid?s[field]+unit:'—';
      input.oninput=()=>{out.textContent=input.value+unit;};
      input.onchange=()=>{
        if(input.disabled)return;
        if(field==='brightness')dispatch('setWindowsBrightness',{value:Number(input.value)});
        else dispatch('setWindowsAppearance',{fields:8,speed:Number(input.value)});
      };
    }
    const note=get('effect-note');
    note.textContent=s.appearanceError || s.brightnessError || (!get('speed').closest('label').hidden && s.speedError) ||
      (!hasEffect?'Windows не подтвердила параметры эффекта.':s.usesAccent && s.effect!==2?'Используется акцентный цвет Windows.':'');
    note.hidden=!note.textContent;
    return context;
  }
  return {effects,policy,paint};
})();
