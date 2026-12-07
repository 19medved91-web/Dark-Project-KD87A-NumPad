(() => {
  const checks=[],samples=[];
  const check=(name,ok,detail='')=>checks.push({name,passed:!!ok,detail});
  const baseline=window.__desktop.exportData();
  const oldPresence=window.__desktop.presence;
  const noTransition=document.createElement('style');noTransition.textContent='.keyboard .key,.num-pad .key{transition:none!important}';document.head.appendChild(noTransition);
  const rgb=c=>(c.match(/[\d.]+/g)||[]).slice(0,3).map(Number);
  const luminance=c=>{const p=rgb(c);return p[0]*.2126+p[1]*.7152+p[2]*.0722};
  const input=(id,n)=>{const el=document.querySelector(id);el.value=n;el.dispatchEvent(new Event('input',{bubbles:true}))};
  const snapshot=(effect,level)=>{
    input('#bright',level);
    const marks={'Радар':'radar-head','Звёзды':'star-hit','Рябь':'ripple-hit','Змейка':'snake-hit','Интерактивный':'reactive-hit'};
    return ['#keyboard .key','#numpad .key'].map(selector=>{
      const key=document.querySelector(selector);if(marks[effect])key.classList.add(marks[effect]);key.style.setProperty('--delay','0s');
      key.getAnimations().forEach(a=>{a.pause();a.currentTime=['Волна','Пульсация'].includes(effect)?Number(a.effect.getTiming().duration)/2:0});
      const css=getComputedStyle(key);return {border:css.borderTopColor,background:css.backgroundColor,legend:css.color,luminance:luminance(css.borderTopColor)};
    });
  };
  try {
    window.__nativePresence({ok:true,kd:true,num:true,error:'',devices:[{target:'KD',problem:0},{target:'NUM',problem:0}]});
    navigate('home');state.scope='all';state.light=true;state.color='#ffb400';
    for(const [effect] of eff) {
      mutateActiveConfigs(c=>{c.effect=effect;c.brightness=5});applyLighting();
      const levels=[];for(let n=0;n<=5;n++)levels.push(snapshot(effect,n));
      samples.push({effect,levels});
      for(let device=0;device<2;device++) {
        check(effect+' / '+(device?'NUM':'KD')+' / six levels including off',levels.every((v,i)=>i===0||v[device].luminance>levels[i-1][device].luminance),levels.map(v=>v[device].border).join(' → '));
        check(effect+' / '+(device?'NUM':'KD')+' / white legends',levels.every(v=>v[device].legend==='rgb(255, 255, 255)'));
      }
      $$('#keyboard .key,#numpad .key').forEach(k=>{k.getAnimations().forEach(a=>a.cancel());k.classList.remove('radar-head','star-hit','ripple-hit','snake-hit','reactive-hit')});
    }
    state.scope='all';mutateActiveConfigs(c=>{c.effect='Статичный';c.brightness=5});applyLighting();
    input('#bright',2);check('Main brightness slider updates rendered light',$('#bright').value==='2'&&getComputedStyle($('#keyboard .key')).borderTopColor==='rgb(102, 72, 0)');
    check('Brightness label updates without duplicate control',$('#brightVal').textContent==='2/5 · 40%'&&!$('#colorBrightness'));
    state.scope='key';state.selectedUid=$('#keyboard .key').dataset.uid;syncScopeUi();input('#bright',1);
    const kd=$$('#keyboard .key');check('Selected key dims independently',luminance(getComputedStyle(kd[0]).borderTopColor)<luminance(getComputedStyle(kd[1]).borderTopColor)&&state.brightness===2);
    const num=$$('#numpad .key');state.scope='selection';state.selectedUids=[kd[1].dataset.uid,num[0].dataset.uid];syncScopeUi();input('#bright',5);
    check('Selected KD/NUM group brightens independently',getComputedStyle(kd[1]).borderTopColor==='rgb(255, 180, 0)'&&getComputedStyle(num[0]).borderTopColor==='rgb(255, 180, 0)'&&getComputedStyle(kd[0]).borderTopColor==='rgb(51, 36, 0)');
    const darkBorders=[];state.scope='all';state.light=false;
    for(const n of [0,5]){input('#bright',n);darkBorders.push(getComputedStyle(kd[0]).borderTopColor)}
    check('Lighting off overrides brightness',darkBorders[0]===darkBorders[1]&&$('#keyboard').classList.contains('lighting-off'));
    state.light=true;input('#bright',1);saveLightingToKeyboard();input('#bright',5);cancelLightingChanges();
    check('Save/cancel restores actual rendered brightness',state.brightness===1&&getComputedStyle(kd[0]).borderTopColor==='rgb(51, 36, 0)');
    check('No JavaScript errors',window.__uiErrors.length===0,window.__uiErrors.join('; '));
  } catch(e) {check('Brightness test exception',false,e.stack)}
  finally {
    noTransition.remove();state.scope='all';state.selectedUids=[];state.light=true;
    $$('#keyboard .key,#numpad .key').forEach(k=>{k.getAnimations().forEach(a=>a.cancel());k.classList.remove('radar-head','star-hit','ripple-hit','snake-hit','reactive-hit')});
    restoreLightingSnapshot(baseline.profiles[baseline.profile].draft);
    window.__nativePresence(oldPresence);
  }
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,samples});
})();
