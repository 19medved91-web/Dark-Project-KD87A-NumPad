(() => {
  const g=__gpuPreview,layers=__lightingLayers,before=__desktop.exportData(),presence=__desktop.presence,checks=[];
  const check=(name,ok,detail)=>checks.push({name,passed:!!ok,detail});
  const rgb=p=>p.slice(0,3).map(v=>Math.min(255,Math.round(v*255/p[3]))),near=(a,b)=>a.every((v,i)=>Math.abs(v-b[i])<=5);
  const kd=()=>$('#keyboard [data-uid="KD:48"]'),num=()=>$('#numpad [data-uid="NUM:18"]');
  try{
    layers.select(0);__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');g.setEnabled(true);state.scope='all';state.light=true;state.keyLighting={};
    for(const [effect] of eff)for(const brightness of [1,5]){
      state.effect=effect;state.brightness=3;state.speed=6;state.direction='right';state.allColors={};state.effectColors=['#ff2638','#32d8e7','#ffb400'];
      state.reactiveLayer={enabled:true,color:'#32d8e7',allColors:false,brightness};applyLighting();g.freeze(0);
      for(const key of [kd(),num()]){
        key.click();const info=g.inspect(key.dataset.uid),hit=info.overlay,label=effect+' / '+brightness+' / '+key.dataset.uid;
        check(label+' base effect retained',info.effect===effect&&!!hit);
        if(!hit)continue;
        const power=layers.reactionLevels(key.dataset.uid,effectiveConfigForKey(key)).power,end=hit.start+hit.duration+.1;
        check(label+' white flash',near(rgb(g.read(key.dataset.uid,hit.start)),[255,255,255].map(v=>Math.round(v*power))));
        check(label+' reaction color',near(rgb(g.read(key.dataset.uid,hit.start+hit.duration*.35)),rgbParts('#32d8e7').map(v=>Math.round(v*power))));
        check(label+' returns to current base',near(g.read(key.dataset.uid,end),g.read(key.dataset.uid,end,false)));
        if(effect==='Радуга')check(label+' rainbow clock continues',!near(g.read(key.dataset.uid,hit.start,false),g.read(key.dataset.uid,hit.start+1.1,false)));
      }
    }
    for(let profile=1;profile<=3;profile++){
      layers.select(0);setProfile(profile);state.scope='all';state.keyLighting={};state.effect='Радуга';state.brightness=profile+2;state.reactiveLayer=layers.normalize(null);applyLighting();
      const baseBrightness=state.brightness,baseColors=JSON.stringify(state.effectColors);
      $('#reactionLayerButton').click();$('#reactionLayerEnabled').click();
      mutateActiveConfigs(c=>{c.brightness=profile;c.effectColors[1]=['#ff2638','#8fe71f','#2582ff'][profile-1];setAllColorsEnabled(c,'Интерактивный',profile===2);});applyLighting();
      check('Profile '+profile+' reaction edits preserve base',state.effect==='Радуга'&&state.brightness===baseBrightness&&JSON.stringify(state.effectColors)===baseColors&&state.reactiveLayer.enabled&&state.reactiveLayer.brightness===profile);
      check('Profile '+profile+' toolbar shows two layers',$('#baseLayerButton').textContent.includes('Радуга')&&$('#reactionLayerButton').classList.contains('active')&&$('#reactionLayerEnabled').getAttribute('aria-pressed')==='true');
      const reaction=JSON.stringify(state.reactiveLayer);$('#baseLayerButton').click();mutateActiveConfigs(c=>{c.effect='Волна';c.speed=5;});applyLighting();
      check('Profile '+profile+' base edits preserve reaction',JSON.stringify(state.reactiveLayer)===reaction);
    }
    const data=JSON.parse(JSON.stringify(__desktop.exportData()));
    check('Layer settings saved in all profiles',[1,2,3].every(p=>data.profiles[p].draft.effect==='Волна'&&data.profiles[p].draft.reactiveLayer.enabled&&data.profiles[p].draft.reactiveLayer.brightness===p));
    for(const p of [1,2,3,1]){setProfile(p);check('Profile '+p+' reaction restored',state.reactiveLayer.brightness===p&&state.reactiveLayer.allColors===(p===2));}
    state.scope='all';layers.setEnabled(false);state.keyLighting={};state.effect='Радуга';applyLighting();
    state.scope='key';state.selectedUid='KD:48';layers.select(1);layers.setEnabled(true);mutateActiveConfigs(c=>{c.effectColors[1]='#8fe71f';c.brightness=2;});
    layers.select(0);mutateActiveConfigs(c=>c.effect='Пульсация');const kdLayer=JSON.stringify(state.keyLighting['KD:48'].reactiveLayer);
    state.scope='all';mutateActiveConfigs(c=>c.effect='Радуга');
    check('Global base edits keep per-key reaction',JSON.stringify(state.keyLighting['KD:48'].reactiveLayer)===kdLayer&&!state.reactiveLayer.enabled&&state.keyLighting['KD:48'].effect==='Радуга');
    state.scope='key';state.selectedUid='NUM:18';mutateActiveConfigs(c=>c.effect='Радар');state.scope='all';layers.select(1);mutateActiveConfigs(c=>c.brightness=4);
    check('Global reaction edits keep per-key base',state.keyLighting['NUM:18'].effect==='Радар'&&state.keyLighting['NUM:18'].reactiveLayer.brightness===4&&state.effect==='Радуга');
    layers.select(0);state.scope='all';state.keyLighting={};state.reactiveLayer={enabled:true,color:'#32d8e7',allColors:true,brightness:5};applyLighting();g.freeze(0);__nativeKeyBatch([],true);
    __nativeKeyBatch([{target:'KD',code:'KeyA',down:true}]);const first=JSON.stringify(g.inspect('KD:48').overlay);
    __nativeKeyBatch([{target:'KD',code:'KeyA',down:true}]);check('Held key does not restart upper layer',JSON.stringify(g.inspect('KD:48').overlay)===first);
    __nativeKeyBatch([{target:'KD',code:'KeyA',down:false},{target:'KD',code:'KeyA',down:true}]);check('New press chooses new spectrum color',JSON.stringify(g.inspect('KD:48').overlay)!==first);
    __nativeKeyBatch([{target:'NUM',code:'NumpadEnter',down:true}]);check('NUM code path triggers upper layer',!!g.inspect('NUM:18').overlay);__nativeKeyBatch([],true);
    state.effect='Статичный';state.brightness=2;
    const origin='KD:48',next='KD:50';
    const press=(code,down=true)=>__nativeKeyBatch([{target:'KD',code,down}]);
    for(const mode of ['tap','cross','ripple']){
      state.reactiveLayer={enabled:true,color:'#32d8e7',allColors:true,brightness:5,mode};
      applyLighting();g.freeze(0);press('KeyA');press('KeyA',false);
      const firstHit=g.inspect(origin).overlays[0];
      check(mode+' first press reaches the origin',!!firstHit);
      if(!firstHit)continue;
      const firstPeak=firstHit.start+firstHit.duration*(mode==='tap'?.15/.72:.032/.18);
      const originalPixel=g.read(origin,firstPeak),basePixel=g.read(origin,firstPeak,false);
      press('KeyD');
      const pulses=g.inspect(origin).overlays;
      check(mode+' first pulse keeps its timing and color',JSON.stringify(pulses[0])===JSON.stringify(firstHit));
      check(mode+' first pulse still draws after second press',!near(originalPixel,basePixel)&&near(g.read(origin,firstPeak),originalPixel));
      if(mode==='tap'){
        check('tap second origin lights independently',pulses.length===1&&!!g.inspect(next).overlay&&!near(g.read(next,firstPeak),g.read(next,firstPeak,false)));
      }else{
        const secondHit=pulses[1];
        check(mode+' a later arrival overlaps on the same key',pulses.length===2&&secondHit.start>firstPeak&&secondHit.start<firstHit.start+firstHit.duration);
        if(secondHit){
          const firstEnd=firstHit.start+firstHit.duration,secondEnd=secondHit.start+secondHit.duration;
          const secondOnly=(firstEnd+secondEnd)/2;
          check(mode+' second pulse remains after first expires',!near(g.read(origin,secondOnly),g.read(origin,secondOnly,false)));
          check(mode+' returns to base after both expire',near(g.read(origin,secondEnd+.02),g.read(origin,secondEnd+.02,false)));
        }
      }
      __nativeKeyBatch([],true);
    }
    layers.setEnabled(false);applyLighting();g.freeze(0);kd().click();check('Disabled layer does not react',!g.inspect('KD:48').overlay);
    const old=lightingSnapshot();delete old.reactiveLayer;check('Old profiles default to disabled reaction',!layers.normalize(old.reactiveLayer).enabled&&lightingEqual(old,{...old,reactiveLayer:layers.normalize(null)}));
    check('No UI errors',window.__uiErrors.length===0,window.__uiErrors);
  }catch(e){check('Layer checks complete',false,String(e.stack));}
  finally{
    layers.select(0);__nativeKeyBatch([],true);g.setEnabled(false);
    for(let p=1;p<=3;p++){setProfile(p);restoreLightingSnapshot(before.profiles[p].draft);savedLighting=JSON.parse(JSON.stringify(before.profiles[p].saved));}
    setProfile(before.profile);state.scope='all';state.selectedUids=[];__nativePresence(presence);navigate('home');
  }
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,softwareOnly:true,hardwareValidation:false});
})();
