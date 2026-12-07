(() => {
  const checks=[],samples=[],check=(name,passed,detail)=>checks.push({name,passed:!!passed,detail});
  const before={lighting:lightingSnapshot(),presence:window.__desktop.presence,scope:state.scope,uids:[...state.selectedUids],uid:state.selectedUid,colorTarget:state.colorTarget};
  const gpu=window.__gpuPreview,key=uid=>$(`[data-uid="${uid}"]`);
  const noTransition=document.createElement('style');noTransition.textContent='.key{transition:none!important}';document.head.appendChild(noTransition);
  try {
    window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');state.scope='all';state.selectedUids=[];
    for(const effect of ['Радуга','Волна','Пульсация'])for(const brightness of [0,2,5])for(const direction of ['right','left']){
      gpu.setEnabled(false);mutateActiveConfigs(c=>{c.effect=effect;c.brightness=brightness;c.direction=direction;c.speed=6});state.light=true;applyLighting();
      for(const uid of ['KD:0','KD:48','NUM:0','NUM:18']){
        const k=key(uid),duration=parseFloat(k.style.getPropertyValue(effect==='Пульсация'?'--durFast':'--dur'));
        const delay=effect==='Пульсация'?0:parseFloat(k.style.getPropertyValue('--delay'));
        const phase=effect==='Волна'?0:effect==='Пульсация'?.5:.25;
        const time=phase*duration+delay+duration*2;
        const animation=k.getAnimations().find(a=>a.animationName?.startsWith('medved'));if(!animation)throw Error('Missing reference animation '+uid+' '+effect);
        animation.pause();animation.currentTime=time*1000;
        const css=getComputedStyle(k),expected=(css.borderTopColor.match(/[\d.]+/g)||[]).slice(0,3).map(Number),legend=css.color;
        gpu.setEnabled(true);gpu.freeze(time);const rgba=gpu.read(uid,time);
        const actual=rgba&&rgba[3]?[...rgba].slice(0,3).map(v=>Math.min(255,Math.round(v*255/rgba[3]))):[];
        check('Isolated GPU key matches reference color '+effect+' '+brightness+' '+direction+' '+uid,actual.length===3&&actual.every((v,i)=>Math.abs(v-expected[i])<=3),{expected,actual,rgba});
        check('Legend stays white '+effect+' '+brightness+' '+uid,getComputedStyle(k).color===legend&&legend==='rgb(255, 255, 255)');
        gpu.setEnabled(false);applyLighting();
      }
    }
    gpu.setEnabled(false);state.scope='all';mutateActiveConfigs(c=>{c.effect='Статичный';c.brightness=5});applyLighting();
    const untouched=getComputedStyle(key('KD:50')).borderTopColor;
    state.scope='selection';state.selectedUids=['KD:48','NUM:18'];state.selectedUid='KD:48';mutateActiveConfigs(c=>c.effect='Радуга');applyLighting();gpu.setEnabled(true);gpu.freeze(0);
    check('Only selected animated keys rendered',gpu.status().effects['Радуга']===2&&gpu.status().effects['Статичный']===103,gpu.status());
    const staticRgba=gpu.read('KD:50',10),staticRgb=staticRgba.slice(0,3).map(v=>Math.min(255,Math.round(v*255/staticRgba[3]))),staticExpected=untouched.match(/[\d.]+/g).slice(0,3).map(Number);
    check('Static keys preserved in mixed GPU scene',staticRgb.every((v,i)=>Math.abs(v-staticExpected[i])<=3),{staticRgb,staticExpected});
    state.light=false;applyLighting();check('Lighting off clears GPU preview',gpu.status().keyCount===0&&!gpu.status().running&&!$('.gpu-preview-key'));
    state.light=true;applyLighting();gpu.resume();navigate('settings');check('Other tabs stop GPU frames',!gpu.status().running);
    navigate('home');check('Home resumes GPU frames',gpu.status().running&&gpu.status().effects['Радуга']===2);
    gpu.setEnabled(false);check('Original renderer fallback works',!$('.gpu-preview-key')&&!gpu.status().running&&key('KD:48').getAnimations().some(a=>a.animationName==='medvedRainbow'));
    check('No JavaScript errors',window.__uiErrors.length===0,window.__uiErrors);
    samples.push(gpu.status());
  }catch(e){check('GPU preview test completes',false,e.stack)}
  finally{noTransition.remove();gpu.setEnabled(false);state.colorTarget=before.colorTarget;restoreLightingSnapshot(before.lighting);state.scope=before.scope;state.selectedUids=before.uids;state.selectedUid=before.uid;window.__nativePresence(before.presence);navigate('home');syncScopeUi()}
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,samples,provenance:'GPU_PIXEL_READBACK_VERSUS_ORIGINAL_UI_COLORS_NOT_HARDWARE_VALIDATION'});
})();
