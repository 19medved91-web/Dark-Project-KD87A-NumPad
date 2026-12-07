(() => {
  const gpu=__gpuPreview,before=__desktop.exportData(),presence=__desktop.presence,checks=[];
  const check=(name,ok,detail)=>checks.push({name,passed:!!ok,detail});
  const rgb=p=>p.slice(0,3).map(v=>Math.min(255,Math.round(v*255/p[3])));
  const kd=()=>$('#keyboard [data-uid="KD:48"]'),num=()=>$('#numpad [data-uid="NUM:18"]');
  const hit=key=>key.style.getPropertyValue('--hitColor');
  const verifyHit=(name,key)=>{
    gpu.flush();const entry=gpu.inspect(key.dataset.uid),expected=rgbParts(hit(key));
    const actual=rgb(gpu.read(key.dataset.uid,entry.start+.252));
    check(name+' spectrum pixels',entry.mode===5&&actual.every((v,i)=>Math.abs(v-expected[i])<=5),{expected,actual});
    const base=rgbParts(key.style.getPropertyValue('--keyColor')),returned=rgb(gpu.read(key.dataset.uid,entry.start+.8));
    check(name+' base color returns',returned.every((v,i)=>Math.abs(v-base[i])<=5),{base,returned});
  };
  try{
    __nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');gpu.setEnabled(true);
    for(let profile=1;profile<=3;profile++){
      setProfile(profile);state.scope='all';state.selectedUids=[];state.keyLighting={};state.light=true;
      state.effect='Интерактивный';state.effectColors=['#ff2638','#32d8e7','#ffb400'];setAllColorsEnabled(state,'Интерактивный',false);applyLighting();
      check('Profile '+profile+' toggle available',!!$('#effectAllColors'));
      $('#effectAllColors').click();
      check('Profile '+profile+' toggle enabled',allColorsEnabled(state,'Интерактивный')&&$('#effectAllColors').classList.contains('active'));
      for(const brightness of [0,2,5]){
        state.brightness=brightness;applyLighting();gpu.freeze(0);
        const base=kd().style.getPropertyValue('--keyColor'),saved=JSON.stringify(state.effectColors);
        kd().click();const first=hit(kd());verifyHit('Profile '+profile+' KD click '+brightness,kd());
        kd().click();check('Repeated KD click changes color '+profile+' '+brightness,hit(kd())!==first);verifyHit('Profile '+profile+' KD repeat '+brightness,kd());
        num().click();verifyHit('Profile '+profile+' NUM click '+brightness,num());
        __nativeKeyBatch([],true);__nativeKeyBatch([{target:'KD',code:'KeyA',down:true}]);
        verifyHit('Profile '+profile+' KD physical-code path '+brightness,kd());
        const held=hit(kd());__nativeKeyBatch([{target:'KD',code:'KeyA',down:true}]);
        check('Held KD does not retrigger spectrum '+profile+' '+brightness,hit(kd())===held);
        __nativeKeyBatch([{target:'KD',code:'KeyA',down:false},{target:'NUM',code:'NumpadEnter',down:true}]);
        verifyHit('Profile '+profile+' NUM physical-code path '+brightness,num());__nativeKeyBatch([],true);
        check('Saved colors and base retained '+profile+' '+brightness,JSON.stringify(state.effectColors)===saved&&kd().style.getPropertyValue('--keyColor')===base);
      }
      $('#modeColorConfig [data-target="0"]').click();
      check('Editing permanent color keeps spectrum '+profile,allColorsEnabled(state,'Интерактивный'));
      $('#modeColorConfig [data-target="1"]').click();
      check('Choosing fixed hit color disables spectrum '+profile,!allColorsEnabled(state,'Интерактивный'));
      applyLighting();gpu.freeze(0);kd().click();
      check('Fixed hit color restored '+profile,hit(kd())===rgbToHex(...rgbParts(state.effectColors[1]).map(v=>v*state.brightness/5)));
      setAllColorsEnabled(state,'Интерактивный',profile!==2);
    }
    for(const profile of [1,2,3,1]){setProfile(profile);check('Independent interactive flag '+profile,allColorsEnabled(state,'Интерактивный')===(profile!==2));}
    const data=JSON.parse(JSON.stringify(__desktop.exportData()));
    check('Interactive flags survive serialization',[1,2,3].every(p=>data.profiles[p].draft.allColors['Интерактивный']===(p!==2)));
    state.scope='all';state.effect='Интерактивный';state.keyLighting={};setAllColorsEnabled(state,'Интерактивный',false);applyLighting();
    state.scope='key';state.selectedUid='KD:48';syncScopeUi();$('#effectAllColors').click();
    const fixedNum=hit(num());kd().click();num().click();
    check('Per-key spectrum affects selected key only',allColorsEnabled(state.keyLighting['KD:48'],'Интерактивный')&&!allColorsEnabled(state,'Интерактивный')&&hit(num())===fixedNum);
    state.light=false;const last=hit(kd());kd().click();check('Lighting off does not prepare hits',hit(kd())===last);
    check('No UI errors',window.__uiErrors.length===0,window.__uiErrors);
  }catch(e){check('Interactive spectrum checks complete',false,String(e.stack));}
  finally{
    __nativeKeyBatch([],true);gpu.setEnabled(false);
    for(let p=1;p<=3;p++){setProfile(p);restoreLightingSnapshot(before.profiles[p].draft);savedLighting=JSON.parse(JSON.stringify(before.profiles[p].saved));}
    setProfile(before.profile);state.scope='all';state.selectedUids=[];__nativePresence(presence);navigate('home');
  }
  return JSON.stringify({passed:checks.every(c=>c.passed),profiles:3,checks,softwareOnly:true,physicalCodeEventsAreSoftwareFixtures:true});
})();
