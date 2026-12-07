(() => {
  const checks=[],gpu=__gpuPreview,before=__desktop.exportData(),presence=__desktop.presence;
  const check=(name,passed,detail)=>checks.push({name,passed:!!passed,detail});
  const stop=()=>{clearRadar();clearStarTimers();clearRippleTimers();clearSnake();};
  const rgbaRgb=p=>p.slice(0,3).map(v=>Math.min(255,Math.round(v*255/p[3])));
  const keyColor=k=>k.style.getPropertyValue('--keyColor');
  try {
    __nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');gpu.setEnabled(true);
    for(let profile=1;profile<=3;profile++){
      setProfile(profile);state.scope='all';state.light=true;state.keyLighting={};
      for(const effect of ['Статичный','Волна']){
        mutateActiveConfigs(c=>{c.effect=effect;c.color='#ffb400';c.effectColors=['#ff2638','#32d8e7','#ffb400'];setAllColorsEnabled(c,effect,false);});
        applyLighting();
        check('Profile '+profile+' / '+effect+' toggle available',!!$('#effectAllColors')&&!$('#effectAllColors').classList.contains('active'));
        $('#effectAllColors').click();
        check('Profile '+profile+' / '+effect+' toggle enables spectrum',allColorsEnabled(state,effect)&&$('#effectAllColors').classList.contains('active'));
        for(const brightness of [0,2,5]){
          state.brightness=brightness;applyLighting();stop();gpu.freeze(0);
          const keys=$$('#keyboard .key,#numpad .key');
          check('Profile '+profile+' / '+effect+' full palette '+brightness,new Set(keys.map(keyColor)).size>80);
          for(const index of [0,36,83,84,104]){
            const key=keys[index],expected=rgbParts(spectrumColor(index,keys.length)).map(v=>Math.round(v*brightness/5));
            // At the wave crest, its border/fill show the unblended palette color.
            const duration=parseFloat(key.style.getPropertyValue('--dur')),delay=parseFloat(key.style.getPropertyValue('--delay'));
            const sampleTime=effect==='Волна'?(duration*1.5+delay%duration)%duration:1.1;
            const rgba=gpu.read(key.dataset.uid,sampleTime),actual=rgbaRgb(rgba);
            check('Profile '+profile+' / '+effect+' RGB '+brightness+' '+key.dataset.uid,rgba[3]>0&&actual.every((v,i)=>Math.abs(v-expected[i])<=4),{expected,actual});
          }
        }
        gpu.resume();
        check('Profile '+profile+' / '+effect+' renderer policy',gpu.status().previewFramesPerSecond===60&&gpu.status().effects[effect]===105&&(effect==='Статичный'||gpu.status().running));
        $('#effectAllColors').click();applyLighting();stop();gpu.freeze(0);
        const colors=new Set($$('#keyboard .key,#numpad .key').map(keyColor));
        check('Profile '+profile+' / '+effect+' original palette restored',!allColorsEnabled(state,effect)&&colors.size===(effect==='Статичный'?1:3));
      }
      // Independent choices for both new effect flags are retained in each profile.
      setAllColorsEnabled(state,'Статичный',profile!==2);setAllColorsEnabled(state,'Волна',profile!==1);
    }
    for(const profile of [1,2,3,1]){
      setProfile(profile);
      check('Profile '+profile+' / independent spectrum settings',allColorsEnabled(state,'Статичный')===(profile!==2)&&allColorsEnabled(state,'Волна')===(profile!==1));
    }
    const serialized=JSON.parse(JSON.stringify(__desktop.exportData()));
    check('Both flags survive profile serialization',[1,2,3].every(p=>serialized.profiles[p].draft.allColors['Статичный']===(p!==2)&&serialized.profiles[p].draft.allColors['Волна']===(p!==1)));
    for(const connected of [{kd:true,num:false},{kd:false,num:true}]){
      __nativePresence({ok:true,...connected,devices:[]});state.scope='all';state.keyLighting={};state.effect='Статичный';setAllColorsEnabled(state,'Статичный',true);state.brightness=5;applyLighting();stop();gpu.freeze(0);
      const keys=$$(connected.kd?'#keyboard .key':'#numpad .key');
      check('Single board gets full spectrum '+(connected.kd?'KD':'NUM'),keys.every((k,i)=>keyColor(k)===spectrumColor(i,keys.length)));
    }
    __nativePresence({ok:true,kd:true,num:true,devices:[]});state.scope='all';state.keyLighting={};state.effect='Статичный';setAllColorsEnabled(state,'Статичный',false);state.color='#ffb400';state.brightness=5;applyLighting();
    const untouched=$('#keyboard [data-uid="KD:0"]'),original=keyColor(untouched);
    state.scope='selection';state.selectedUids=['KD:48','NUM:18'];syncScopeUi();$('#effectAllColors').click();stop();gpu.freeze(0);
    check('Selected KD and NUM keys get spectrum only',keyColor(untouched)===original&&keyColor($('#keyboard [data-uid="KD:48"]'))!==keyColor($('#numpad [data-uid="NUM:18"]'))&&state.keyLighting['KD:48'].allColors['Статичный']&&state.keyLighting['NUM:18'].allColors['Статичный']);
    $('#modeColorConfig [data-target]').click();
    check('Primary color disables selected static spectrum',!allColorsEnabled(state.keyLighting['KD:48'],'Статичный')&&!allColorsEnabled(state.keyLighting['NUM:18'],'Статичный'));
    check('No UI errors',window.__uiErrors.length===0,window.__uiErrors);
  }catch(e){check('New spectrum checks complete',false,String(e.stack));}
  finally{
    try{
      gpu.setEnabled(false);stop();
      for(let p=1;p<=3;p++){setProfile(p);restoreLightingSnapshot(before.profiles[p].draft);savedLighting=JSON.parse(JSON.stringify(before.profiles[p].saved));}
      setProfile(before.profile);state.scope='all';state.selectedUids=[];__nativePresence(presence);navigate('home');
    }catch(e){check('Restore profile fixtures',false,String(e.stack));}
  }
  return JSON.stringify({passed:checks.every(c=>c.passed),profiles:3,effects:['Статичный','Волна'],checks,softwareOnly:true});
})();
