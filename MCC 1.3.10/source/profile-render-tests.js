(() => {
  const gpu=window.__gpuPreview,before=__desktop.exportData(),presence=__desktop.presence,checks=[],expected={};
  const check=(name,passed)=>checks.push({name,passed:!!passed});
  const stop=()=>{clearRadar();clearStarTimers();clearRippleTimers();clearSnake();};
  try {
    __nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');gpu.setEnabled(true);
    for(let n=1;n<=3;n++) {
      setProfile(n);state.scope='all';state.light=true;state.keyLighting={};
      for(const [effect] of eff) {
        mutateActiveConfigs(c=>{c.effect=effect;c.brightness=n+1;c.speed=n+2;c.effectColors=['#ff2638','#32d8e7','#ffb400'];});
        applyLighting();stop();gpu.freeze(0);
        const s=gpu.status();
        check('Profile '+n+' / '+effect+' uses shared 60 FPS renderer',state.profile===n&&s.available&&s.previewFramesPerSecond===60&&s.keyCount===105&&s.effects[effect]===105);
      }
      mutateActiveConfigs(c=>{c.effect='Радар';c.color=['#ff2638','#32d8e7','#ffb400'][n-1];});
      const custom=cloneLightingConfig(state);custom.effect='Интерактивный';custom.brightness=n;
      state.keyLighting['KD:48']=custom;state.keyLighting['NUM:18']={...cloneLightingConfig(state),effect:'Статичный'};
      applyLighting();stop();gpu.freeze(0);expected[n]=JSON.stringify(lightingSnapshot());
      check('Profile '+n+' / mixed effects',gpu.inspect('KD:48').effect==='Интерактивный'&&gpu.inspect('NUM:18').effect==='Статичный'&&gpu.status().effects['Радар']===103);
    }
    for(const n of [1,3,2,1]) {
      setProfile(n);gpu.resume();
      check('Profile '+n+' / independent settings restored',JSON.stringify(lightingSnapshot())===expected[n]);
      check('Profile '+n+' / animation resumes after switch',gpu.status().running&&gpu.status().effects['Радар']===103);
      stop();
    }
    check('No profile errors',window.__uiErrors.length===0);
  } catch(e) { checks.push({name:'Profile checks complete',passed:false,error:String(e.stack)}); }
  finally {
    gpu.setEnabled(false);stop();
    for(let n=1;n<=3;n++){setProfile(n);const p=before.profiles[n];restoreLightingSnapshot(p.draft);savedLighting=JSON.parse(JSON.stringify(p.saved));}
    setProfile(before.profile);__nativePresence(presence);navigate('home');
  }
  return JSON.stringify({passed:checks.every(c=>c.passed),profileCount:3,effectsPerProfile:9,checks,softwareOnly:true});
})();
