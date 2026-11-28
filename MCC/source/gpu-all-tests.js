(() => {
  const checks=[],check=(name,passed,detail)=>checks.push({name,passed:!!passed,detail}),gpu=window.__gpuPreview;
  const before={lighting:lightingSnapshot(),presence:window.__desktop.presence,scope:state.scope};
  const stop=()=>{clearRadar();clearStarTimers();clearRippleTimers();clearSnake();};
  const noTransition=document.createElement('style');noTransition.textContent='.key{transition:none!important}';document.head.appendChild(noTransition);
  const rgb=s=>s.match(/[\d.]+/g).slice(0,3).map(Number),unpm=p=>p.slice(0,3).map(v=>Math.min(255,Math.round(v*255/p[3])));
  try {
    window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');state.scope='all';state.selectedUids=[];state.light=true;
    const markers={'Радар':'radar-head','Звёзды':'star-hit','Змейка':'snake-hit'};
    for(const effect of ['Статичный','Радар','Звёзды','Рябь','Змейка','Интерактивный'])for(let brightness=0;brightness<=5;brightness++){
      gpu.setEnabled(false);mutateActiveConfigs(c=>{c.effect=effect;c.brightness=brightness;c.color='#ff2638';c.effectColors=['#ff2638','#32d8e7','#ffb400'];c.allColors={};});applyLighting();stop();
      const keys=['KD:0','NUM:0'].map(uid=>document.querySelector('#'+(uid.startsWith('KD')?'keyboard':'numpad')+' [data-uid="'+uid+'"]'));
      if(markers[effect])keys.forEach(k=>k.classList.add(markers[effect]));
      const expected=keys.map(k=>rgb(getComputedStyle(k).borderTopColor));
      gpu.setEnabled(true);gpu.freeze(0);
      keys.forEach((k,i)=>{const rgba=gpu.read(k.dataset.uid,2),actual=unpm(rgba);check(effect+' brightness '+brightness+' '+k.dataset.uid,rgba[3]>0&&actual.every((v,j)=>Math.abs(v-expected[i][j])<=4),{expected:expected[i],actual});check('White legend '+effect+' '+brightness+' '+k.dataset.uid,getComputedStyle(k).color==='rgb(255, 255, 255)');});
      check('All keys use shared rendering '+effect,gpu.status().keyCount===105,gpu.status());
    }
    gpu.setEnabled(false);state.scope='all';mutateActiveConfigs(c=>{c.effect='Радар';c.brightness=5;});applyLighting();stop();
    navigate('keys');check('Fn clones have no GPU canvases or GPU key styles',!$('#fnDeviceStage').querySelector('.gpu-preview-surface,.gpu-preview-key,.gpu-reactive-key'));navigate('home');stop();
    __appPerformance.reset();const path=buildSnakePath($$('#keyboard .key')),path2=buildSnakePath($$('#keyboard .key')),reference=__appPerformance.referenceSnakePath($$('#keyboard .key'));
    check('Snake path matches reference',path.every((k,i)=>k===reference[i])&&path2.every((k,i)=>k===reference[i]));
    const readBefore=__appPerformance.stats().geometryReads;buildSnakePath($$('#keyboard .key'));check('Snake reuses geometry',__appPerformance.stats().geometryReads===readBefore);
    for(const direction of ['right','left'])for(const angle of [0,37,90,181,270,359]){
      state.direction=direction;applyLighting();stop();radarAngle=angle;__appPerformance.referenceRadar();clearTimeout(radarTimer);radarTimer=null;
      const snapshot=()=>$$('#keyboard .key,#numpad .key').map(k=>[k.dataset.uid,...['radar-head','radar-trail-1','radar-trail-2'].filter(c=>k.classList.contains(c)),k.style.getPropertyValue('--keyColor')]);
      const expected=JSON.stringify(snapshot());radarAngle=angle;radarTick();clearTimeout(radarTimer);radarTimer=null;check('Radar matches reference '+direction+' '+angle,JSON.stringify(snapshot())===expected);
    }
    const radarReads=__appPerformance.stats().geometryReads;radarTick();clearTimeout(radarTimer);radarTimer=null;check('Radar reuses geometry',__appPerformance.stats().geometryReads===radarReads);
    check('Fn clones excluded from effect candidates',radarCandidates().length===105&&radarCandidates().every(k=>k.closest('#keyboard,#numpad')));
    for(const direction of ['right','left'])for(const angle of [0,90,270]){
      gpu.setEnabled(false);state.scope='all';mutateActiveConfigs(c=>{c.effect='Радар';c.direction=direction;c.brightness=5;});applyLighting();stop();radarAngle=angle;__appPerformance.referenceRadar();clearTimeout(radarTimer);radarTimer=null;
      const expected=$$('#keyboard .key,#numpad .key').map(k=>['radar-head','radar-trail-1','radar-trail-2'].find(c=>k.classList.contains(c))||null);
      gpu.setEnabled(true);gpu.freeze(0);radarAngle=angle;radarTick();clearTimeout(radarTimer);radarTimer=null;
      check('GPU Radar beam matches reference '+direction+' '+angle,$$('#keyboard .key,#numpad .key').every((k,i)=>gpu.inspect(k.dataset.uid).flag===expected[i]));
    }
    const probe=$('#keyboard .key'),oldColor=probe.style.getPropertyValue('--keyColor');gpu.setVisuals('Радар',[{key:probe,flag:'radar-head',color:'#32d8e7'}],true);
    const direct=unpm(gpu.read(probe.dataset.uid,2));check('Direct graphics update preserves color without changing RGB DOM styles',probe.style.getPropertyValue('--keyColor')===oldColor&&direct.every((v,i)=>Math.abs(v-[50,216,231][i])<=4),direct);
    state.scope='all';state.effect='Статичный';state.keyLighting={};$$('#keyboard .key,#numpad .key').forEach((k,i)=>{const c=cloneLightingConfig(state);c.effect=eff[i%eff.length][0];state.keyLighting[k.dataset.uid]=c;});applyLighting();stop();gpu.setEnabled(true);gpu.freeze(0);
    check('All nine effects coexist',Object.keys(gpu.status().effects).length===9&&gpu.status().keyCount===105,gpu.status());
    for(const view of ['keys','macros','display','settings','shop']){navigate(view);check('No schema frames on '+view,!gpu.status().running&&gpu.status().keyCount===0);}
    check('No JavaScript errors',window.__uiErrors.length===0,window.__uiErrors);
  }catch(e){check('All-effect checks complete',false,e.stack);}
  finally{noTransition.remove();gpu.setEnabled(false);state.scope=before.scope;restoreLightingSnapshot(before.lighting);window.__nativePresence(before.presence);navigate('home');}
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,provenance:'SOFTWARE_UI_AND_GPU_READBACK_NOT_DEVICE_OR_FIRMWARE_VALIDATION'});
})();
