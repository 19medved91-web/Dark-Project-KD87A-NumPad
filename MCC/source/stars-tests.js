(() => {
  const g=__gpuPreview,stars=__starsScatter,before=__desktop.exportData(),presence=__desktop.presence,checks=[];
  const check=(name,ok,detail)=>checks.push({name,passed:!!ok,detail});
  const element=uid=>document.querySelector('#'+(uid.startsWith('KD')?'keyboard':'numpad')+' [data-uid="'+uid+'"]');
  const rgb=p=>p.slice(0,3).map(v=>Math.min(255,Math.round(v*255/p[3])));
  function exercise(label,kd,num,cycles){
    __nativePresence({ok:true,kd,num,devices:[]});state.scope='all';state.keyLighting={};state.effect='Звёзды';state.light=true;state.speed=6;state.reactiveLayer=__lightingLayers.normalize(null);applyLighting();g.setEnabled(true);g.freeze(0);
    const keys=$$('#keyboard .key,#numpad .key').filter(k=>k.dataset.device==='KD'?kd:num),positions=new Map(keys.map(key=>{const r=key.getBoundingClientRect();return [key.dataset.uid,{x:r.left+r.width/2,y:r.top+r.height/2}];}));
    const nearest=[...positions.values()].map(p=>Math.min(...[...positions.values()].filter(q=>q!==p).map(q=>Math.hypot(p.x-q.x,p.y-q.y)))).sort((a,b)=>a-b),pitch=nearest[Math.floor(nearest.length/2)];
    const separated=active=>active.every((uid,i)=>active.slice(i+1).every(other=>{const p=positions.get(uid),q=positions.get(other);return Math.hypot(p.x-q.x,p.y-q.y)>=pitch*stars.snapshot().separationFactor-.1;}));
    let snapshot=stars.snapshot(),count=snapshot.active.length,reads=snapshot.geometryReads;
    const doubled=Math.min(keys.length,2*Math.max(1,Math.round(keys.length*.12)));
    check(label+' doubled scattered initial set',count===doubled&&snapshot.target===doubled&&separated(snapshot.active),{actual:count,expected:doubled,separation:snapshot.separationFactor});
    check(label+' one scheduler only',snapshot.hasTimer&&snapshot.extraTimers===0);
    for(let cycle=0;cycle<cycles;cycle++){
      const before=new Set(stars.snapshot().active),off=stars.advance();
      check(label+' one fades out '+cycle,off.active.length===count-1&&off.active.every(uid=>before.has(uid))&&!!off.pending);
      const on=stars.advance(),newKeys=on.active.filter(uid=>!before.has(uid));
      check(label+' one lights elsewhere '+cycle,on.active.length===count&&newKeys.length===1&&on.pending===null&&separated(on.active));
      snapshot=on;
    }
    check(label+' geometry cached through swaps',snapshot.geometryReads===reads);
    const uid=snapshot.active[0],key=element(uid);g.flush();const entry=g.inspect(uid),actual=rgb(g.read(uid,entry.start+.5)),expected=rgbParts(key.style.getPropertyValue('--keyColor'));
    check(label+' rendered star color and brightness',actual.every((v,i)=>Math.abs(v-expected[i])<=5),{actual,expected});
  }
  try{
    __lightingLayers.select(0);navigate('home');
    for(let p=1;p<=3;p++){setProfile(p);state.brightness=[1,3,6][p-1];state.allColors={'Звёзды':p===2};exercise('Profile '+p,true,true,10);}
    state.brightness=5;state.allColors={};exercise('KD only',true,false,8);exercise('NUM only',false,true,8);
    state.allColors={'Звёзды':true};applyLighting();g.freeze(0);
    check('All colors use the spectrum',stars.snapshot().active.every(uid=>{const c=rgbParts(element(uid).style.getPropertyValue('--keyColor'));return Math.max(...c)===255&&Math.min(...c)>=14&&Math.min(...c)<=16;}));
    __nativePresence({ok:true,kd:true,num:true,devices:[]});state.scope='all';state.keyLighting={};state.effect='Звёзды';state.reactiveLayer={enabled:true,color:'#32d8e7',allColors:false,brightness:5};applyLighting();g.freeze(0);
    const off=stars.advance(),uid=off.pending.outgoing;g.flush();element(uid).click();const hit=g.inspect(uid).overlay;stars.advance();g.flush();
    check('Reaction remains above a moving star',!!hit&&rgb(g.read(uid,hit.start+.252)).every((v,i)=>Math.abs(v-[50,216,231][i])<=5));
    check('Reaction returns to current star state',g.read(uid,hit.start+1.1).every((v,i)=>Math.abs(v-g.read(uid,hit.start+1.1,false)[i])<=5));
    navigate('settings');check('Other views stop stars',starBatchTimer===null&&starTimers.length===0&&stars.snapshot().active.length===0);navigate('home');
    state.light=false;applyLighting();check('Lighting off stops stars',starBatchTimer===null&&stars.snapshot().active.length===0);
    state.light=true;state.effect='Статичный';state.keyLighting={};state.keyLighting['KD:48']={...cloneLightingConfig(state),effect:'Звёзды'};applyLighting();
    check('One selected star remains still without pointless timers',stars.snapshot().active.length===1&&stars.snapshot().active[0]==='KD:48'&&!stars.snapshot().hasTimer);
    check('No UI errors',window.__uiErrors.length===0,window.__uiErrors);
  }catch(e){check('Scattered stars checks complete',false,String(e.stack));}
  finally{
    clearStarTimers();__lightingLayers.select(0);g.setEnabled(false);
    for(let p=1;p<=3;p++){setProfile(p);restoreLightingSnapshot(before.profiles[p].draft);savedLighting=JSON.parse(JSON.stringify(before.profiles[p].saved));}
    setProfile(before.profile);state.scope='all';state.selectedUids=[];__nativePresence(presence);navigate('home');
  }
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,softwareOnly:true});
})();
