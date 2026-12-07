(() => {
  const gpu=__gpuPreview,before=__desktop.exportData(),presence=__desktop.presence,checks=[];
  const baseFlag='Интерактивный:base',hitFlag='Интерактивный';
  const check=(name,ok,detail)=>checks.push({name,passed:!!ok,detail});
  const rgb=p=>p.slice(0,3).map(v=>Math.min(255,Math.round(v*255/p[3])));
  const kd=()=>$('#keyboard [data-uid="KD:48"]'),num=()=>$('#numpad [data-uid="NUM:18"]');
  const scaled=(color,brightness)=>rgbParts(color).map(v=>Math.round(v*brightness/5));
  const same=(a,b)=>a.every((v,i)=>Math.abs(v-b[i])<=5);
  try{
    __nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');gpu.setEnabled(true);
    for(let profile=1;profile<=3;profile++){
      setProfile(profile);state.scope='all';state.keyLighting={};state.light=true;state.effect='Интерактивный';state.effectColors=['#ff2638','#32d8e7','#ffb400'];
      for(const brightness of [0,2,5])for(const baseOn of [false,true])for(const hitOn of [false,true]){
        __nativeKeyBatch([],true);$$('#keyboard .key,#numpad .key').forEach(k=>k.classList.remove('reactive-hit'));
        state.brightness=brightness;setAllColorsEnabled(state,baseFlag,baseOn);setAllColorsEnabled(state,hitFlag,hitOn);applyLighting();gpu.freeze(0);
        const label='Profile '+profile+' / '+brightness+' / '+baseOn+','+hitOn;
        check(label+' independent controls',$('#interactiveBaseAllColors').classList.contains('active')===baseOn&&$('#effectAllColors').classList.contains('active')===hitOn);
        const keys=$$('#keyboard .key,#numpad .key');
        check(label+' base palette',new Set(keys.map(k=>k.style.getPropertyValue('--keyColor'))).size===(baseOn?105:1));
        for(const index of [0,48,102]){
          const key=keys[index],expected=scaled(baseOn?spectrumColor(index,keys.length):state.effectColors[0],brightness);
          check(label+' base pixels '+key.dataset.uid,same(rgb(gpu.read(key.dataset.uid,1.1)),expected));
        }
        kd().click();gpu.flush();const entry=gpu.inspect('KD:48'),hit=rgbParts(kd().style.getPropertyValue('--hitColor'));
        check(label+' hit pixels',same(rgb(gpu.read('KD:48',entry.start+entry.duration*.35)),hit));
        const fixedHit=scaled(state.effectColors[1],brightness);
        check(label+' hit palette independent',hitOn?JSON.stringify(hit)!==JSON.stringify(fixedHit):JSON.stringify(hit)===JSON.stringify(fixedHit));
        const expectedBase=rgbParts(kd().style.getPropertyValue('--keyColor'));
        check(label+' returns to own base',same(rgb(gpu.read('KD:48',entry.start+entry.duration+.08)),expectedBase));
      }
      setAllColorsEnabled(state,baseFlag,true);setAllColorsEnabled(state,hitFlag,true);applyLighting();
      $('#modeColorConfig [data-target="0"]').click();setActiveColor('#8fe71f');applyLighting();
      check('Profile '+profile+' fixed base keeps spectrum hit',!allColorsEnabled(state,baseFlag)&&allColorsEnabled(state,hitFlag)&&state.effectColors[0]==='#8fe71f'&&state.effectColors[1]==='#32d8e7');
      $('#interactiveBaseAllColors').click();$('#modeColorConfig [data-target="1"]').click();setActiveColor('#2582ff');applyLighting();
      check('Profile '+profile+' fixed hit keeps spectrum base',allColorsEnabled(state,baseFlag)&&!allColorsEnabled(state,hitFlag)&&state.effectColors[0]==='#8fe71f'&&state.effectColors[1]==='#2582ff');
      setAllColorsEnabled(state,baseFlag,profile!==2);setAllColorsEnabled(state,hitFlag,profile!==1);
    }
    for(const profile of [1,2,3,1]){setProfile(profile);check('Independent profile layer flags '+profile,allColorsEnabled(state,baseFlag)===(profile!==2)&&allColorsEnabled(state,hitFlag)===(profile!==1));}
    const data=JSON.parse(JSON.stringify(__desktop.exportData()));
    check('Both layer flags survive serialization',[1,2,3].every(p=>data.profiles[p].draft.allColors[baseFlag]===(p!==2)&&data.profiles[p].draft.allColors[hitFlag]===(p!==1)));
    check('Legacy hit preference keeps base disabled',allColorsEnabled({allColors:{'Интерактивный':true}},hitFlag)&&!allColorsEnabled({allColors:{'Интерактивный':true}},baseFlag));
    state.scope='all';state.effect='Интерактивный';state.keyLighting={};setAllColorsEnabled(state,baseFlag,false);setAllColorsEnabled(state,hitFlag,false);applyLighting();
    state.scope='key';state.selectedUid='KD:48';syncScopeUi();$('#interactiveBaseAllColors').click();
    state.selectedUid='NUM:18';syncScopeUi();$('#effectAllColors').click();
    check('KD base and NUM hit independent',allColorsEnabled(state.keyLighting['KD:48'],baseFlag)&&!allColorsEnabled(state.keyLighting['KD:48'],hitFlag)&&!allColorsEnabled(state.keyLighting['NUM:18'],baseFlag)&&allColorsEnabled(state.keyLighting['NUM:18'],hitFlag)&&!allColorsEnabled(state,baseFlag)&&!allColorsEnabled(state,hitFlag));
    check('No UI errors',window.__uiErrors.length===0,window.__uiErrors);
  }catch(e){check('Independent layer checks complete',false,String(e.stack));}
  finally{
    __nativeKeyBatch([],true);gpu.setEnabled(false);
    for(let p=1;p<=3;p++){setProfile(p);restoreLightingSnapshot(before.profiles[p].draft);savedLighting=JSON.parse(JSON.stringify(before.profiles[p].saved));}
    setProfile(before.profile);state.scope='all';state.selectedUids=[];__nativePresence(presence);navigate('home');
  }
  return JSON.stringify({passed:checks.every(c=>c.passed),profiles:3,checks,softwareOnly:true});
})();
