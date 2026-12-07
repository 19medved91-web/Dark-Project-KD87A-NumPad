(() => {
  const checks=[];
  const before={lighting:lightingSnapshot(),scope:state.scope,uid:state.selectedUid,key:state.selectedKey,selected:[...state.selectedUids],presence:window.__desktop.presence,view:state.view,colorTarget:state.colorTarget};
  const assert=(name,passed,detail)=>checks.push({name,passed:!!passed,detail});
  const key=uid=>$(`[data-uid="${uid}"]`);
  const chosen=['KD:48','KD:49','KD:50','NUM:8','NUM:9','NUM:10'];
  const rgb=hex=>'rgb('+rgbParts(hex).join(', ')+')';
  const noTransitions=document.createElement('style');noTransitions.textContent='#keyboard .key,#numpad .key{transition:none!important}';document.head.appendChild(noTransitions);
  const restore=()=>{
    noTransitions.remove();restoreLightingSnapshot(before.lighting);state.scope=before.scope;state.selectedUid=before.uid;state.selectedKey=before.key;state.selectedUids=before.selected;state.colorTarget=before.colorTarget;
    window.__nativePresence(before.presence);navigate(before.view);syncScopeUi();
  };
  function configure(background,uids=chosen) {
    window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');
    state.scope='all';state.selectedUids=[];mutateActiveConfigs(c=>{c.effect=background;c.color='#2582ff';c.brightness=4;c.speed=3;c.direction='right';c.effectColors=['#ff2638','#32d8e7','#8fe71f']});
    state.light=true;state.scope='selection';state.selectedUids=[...uids];state.selectedUid=uids[0];syncScopeUi();
    $$('[data-effect]').find(b=>b.dataset.effect==='Радар').click();
  }
  function pointAngle(target) {
    const pts=radarCandidates().map(k=>{const r=k.getBoundingClientRect();return {k,x:r.left+r.width/2,y:r.top+r.height/2}});
    const cx=(Math.min(...pts.map(p=>p.x))+Math.max(...pts.map(p=>p.x)))/2,cy=(Math.min(...pts.map(p=>p.y))+Math.max(...pts.map(p=>p.y)))/2;
    const p=pts.find(p=>p.k===target);return (Math.atan2(p.y-cy,p.x-cx)*180/Math.PI+360)%360;
  }
  function tickAt(target,offset=0) {
    // Aim inside the head sector, away from the floating-point 0/360-degree boundary.
    const delta=offset|| (effectiveConfigForKey(target).direction==='left'?-1:1);
    radarAngle=(pointAngle(target)+delta+360)%360;radarTick();clearTimeout(radarTimer);radarTimer=null;
  }
  try {
    for(const [background] of eff) {
      configure(background);
      assert('Radar assigned to selection over '+background,chosen.every(uid=>effectiveConfigForKey(key(uid)).effect==='Радар')&&effectiveConfigForKey(key('KD:1')).effect===background);
      const untouched=key('KD:1').style.cssText;
      for(const uid of ['KD:48','NUM:8']) {
        const k=key(uid);tickAt(k);
        const c=getComputedStyle(k),expected=rgb(k.style.getPropertyValue('--keyColor'));
        assert('Radar head visible over '+background+' '+uid,k.classList.contains('radar-head')&&c.borderTopColor===expected&&c.opacity==='1',{uid,border:c.borderTopColor,expected,opacity:c.opacity});
        tickAt(k,30);const trail1=getComputedStyle(k);
        assert('Radar first trail visible over '+background+' '+uid,k.classList.contains('radar-trail-1')&&trail1.borderTopColor===rgb(k.style.getPropertyValue('--keyColor'))&&trail1.opacity==='0.9');
        tickAt(k,60);const trail2=getComputedStyle(k);
        assert('Radar second trail visible over '+background+' '+uid,k.classList.contains('radar-trail-2')&&trail2.opacity==='0.72');
        tickAt(k,120);assert('Radar returns to idle over '+background+' '+uid,getComputedStyle(k).opacity==='0.56');
      }
      assert('Radar leaves other effects unchanged over '+background,key('KD:1').style.cssText===untouched&&!key('KD:1').matches('.radar-head,.radar-trail-1,.radar-trail-2'));
    }
    for(const uids of [['KD:48'],['NUM:8'],chosen]) {
      configure('Радуга',uids);
      for(const direction of ['left','right']) {
        mutateActiveConfigs(c=>{c.direction=direction;c.brightness=2;c.allColors['Радар']=true});applyLighting();
        for(const uid of uids) {
          const k=key(uid);tickAt(k);const css=getComputedStyle(k);
          assert('Radar spectrum and brightness '+uids.length+' '+direction+' '+uid,css.opacity==='1'&&css.borderTopColor===rgb(k.style.getPropertyValue('--keyColor'))&&k.style.getPropertyValue('--previewBrightness')===String(2/5),{opacity:css.opacity,border:css.borderTopColor,expected:rgb(k.style.getPropertyValue('--keyColor')),brightness:k.style.getPropertyValue('--previewBrightness')});
        }
      }
    }
    configure('Статичный');
    for(const [i,[effect]] of eff.filter(([effect])=>effect!=='Радар').entries())state.keyLighting['KD:'+i]={...cloneLightingConfig(state),effect};
    applyLighting();
    for(const uid of ['KD:48','NUM:8']) {
      const k=key(uid);tickAt(k);const css=getComputedStyle(k);
      assert('Radar visible with all nine effects '+uid,css.opacity==='1'&&css.borderTopColor===rgb(k.style.getPropertyValue('--keyColor')));
    }
    assert('All nine effects coexist',new Set($$('#keyboard .key,#numpad .key').map(k=>effectiveConfigForKey(k).effect)).size===9);
    configure('Волна');state.light=false;applyLighting();
    assert('Lighting switch stops mixed Radar',radarTimer===null&&!$('.radar-head,.radar-trail-1,.radar-trail-2'));
    assert('No JavaScript errors',window.__uiErrors.length===0,window.__uiErrors);
  }catch(e){assert('Mixed Radar scenario completes',false,e.stack)}
  finally{restore()}
  window.__restoreRadarMixFixture=restore;
  window.__showRadarMixFixture=()=>{configure('Радуга');const k=key('KD:48');radarAngle=pointAngle(k);radarTick();window.__radarInitialAngle=radarAngle};
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,provenance:'COMPUTED_BROWSER_CSS_FOR_MIXED_PER_KEY_EFFECTS'});
})();
