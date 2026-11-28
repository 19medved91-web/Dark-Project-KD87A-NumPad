(() => {
  const checks=[];
  const check=(name,passed)=>checks.push({name,passed:!!passed});
  const send=(target,code,down)=>window.__nativeKeyBatch([{target,code,down}]);
  const reset=()=>window.__nativeKeyBatch([],true);
  const pressed=uid=>document.querySelector('[data-uid="'+uid+'"]').classList.contains('physical-pressed');
  const reactive=uid=>document.querySelector('[data-uid="'+uid+'"]').classList.contains('reactive-hit');
  const previous=lightingSnapshot(),selected=state.selectedUid,macros=JSON.stringify(state.macros);
  const presence=window.__desktop.presence;
  try {
    window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');state.scope='all';
    mutateActiveConfigs(c=>{c.effect='Интерактивный';c.brightness=3});state.light=true;applyLighting();
    const snapshot=JSON.stringify(lightingSnapshot());
    for(const fixture of window.__physicalKeyFixtures){
      reset();send(fixture.target,fixture.code,true);
      check(fixture.target+' '+fixture.code+' mapped to '+fixture.uid,pressed(fixture.uid)&&reactive(fixture.uid)&&$$('#keyboard .physical-pressed,#numpad .physical-pressed').length===1);
      send(fixture.target,fixture.code,false);
    }
    reset();send('KD','KeyA',true);send('NUM','NumpadEnter',true);
    check('Simultaneous KD and NUM presses',pressed('KD:48')&&pressed('NUM:18'));
    const animation=$('[data-uid="KD:48"]').getAnimations()[0];send('KD','KeyA',true);
    check('Held key repeat does not restart animation',animation&&$('[data-uid="KD:48"]').getAnimations()[0]===animation);
    check('Input does not change selected key',state.selectedUid===selected);
    check('Input does not alter RGB settings',JSON.stringify(lightingSnapshot())===snapshot);
    check('Input does not record background macros',JSON.stringify(state.macros)===macros);
    send('KD','KeyA',false);check('Quick tap remains briefly visible',pressed('KD:48'));
    window.__nativePresence({ok:true,kd:false,num:true,devices:[]});
    check('Unplug clears only disconnected device',!pressed('KD:48')&&pressed('NUM:18'));
    send('KD','KeyA',true);check('Disconnected key cannot light up',!pressed('KD:48'));
    reset();window.__nativePresence({ok:true,kd:true,num:true,devices:[]});
    send('KD','UnknownKey',true);send('NUM','KeyA',true);
    check('Unknown and wrong-device keys ignored',!$('.physical-pressed'));
    state.light=false;applyLighting();send('KD','KeyA',true);
    check('Lighting off keeps press indicator without RGB flash',pressed('KD:48')&&!reactive('KD:48'));
    reset();state.light=true;applyLighting();
    window.__desktop.setWindowsMode(true);send('KD','KeyA',true);
    check('Reserved Windows switch preserves reactive input',pressed('KD:48')&&reactive('KD:48'));
    reset();window.__desktop.setWindowsMode(false);
    mutateActiveConfigs(c=>{c.effect='Интерактивный';c.brightness=3});state.light=true;applyLighting();
    send('KD','KeyA',true);send('NUM','NumpadEnter',true);
  }catch(e){check('Physical key test exception: '+e.stack,false)}
  window.__releasePhysicalKeyFixtures=()=>{send('KD','KeyA',false);send('NUM','NumpadEnter',false)};
  window.__finishPhysicalKeyChecks=()=>{
    check('Release timers remove pressed outlines',!$('.physical-pressed'));
    check('Keyboard input creates no JavaScript errors',window.__uiErrors.length===0);
    reset();window.__desktop.setWindowsMode(false);restoreLightingSnapshot(previous);window.__nativePresence(presence);
    return JSON.stringify({passed:checks.every(c=>c.passed),checks,provenance:'NATIVE_SCAN_CODE_FIXTURES_NOT_PHYSICAL_KEYSTROKES'});
  };
  return JSON.stringify({checks,provenance:'NATIVE_SCAN_CODE_FIXTURES_NOT_PHYSICAL_KEYSTROKES'});
})();
