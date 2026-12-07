// Retain effect formulas; geometry is valid until configuration/layout changes.
(() => {
  'use strict';
  let radarLayout=null,snakeLayout=null,geometryReads=0;const candidateCache=new Map(),radarClocks=new Map(),snakeClocks=new Map(),rippleClocks=new Map(),pathCache=new Map();
  const medvedTimeFactor=window.__medvedRgbTiming.rate;
  const levelFactor=()=>medvedTimeFactor*Math.max(1,Math.min(6,Number(state.masterSpeed)||4))/4;
  let clockPaused=!!window.__windowsPreview?.forDevice('KD')?.active,changingProfile=false;
  const profileTimes=new Map();
  const profileFactor=(index,device='KD')=>medvedTimeFactor*Math.max(1,Math.min(6,Number(window.__rgbProfiles?.controls(index,device)?.speed)||4))/4;
  const phaseKey=device=>state.profile+':'+device;
  function settleClocks(){
    const raw=performance.now();
    for(let index=1;index<=3;index++){
      const entry=profileTimes.get(index)||{raw,time:raw,numTime:raw,factor:profileFactor(index),numFactor:profileFactor(index,'NUM')};
      const elapsed=Math.max(0,raw-entry.raw);
      entry.time+=elapsed*(clockPaused?0:entry.factor);
      entry.numTime+=elapsed*entry.numFactor;
      entry.raw=raw;
      entry.factor=profileFactor(index);
      entry.numFactor=profileFactor(index,'NUM');
      profileTimes.set(index,entry);
    }
    clockPaused=!!window.__windowsPreview?.forDevice('KD')?.active;
  }
  settleClocks();
  const clock=device=>{const raw=performance.now(),entry=profileTimes.get(state.profile);return device==='KD'||medvedJoinedMotionPreview()?entry.time+Math.max(0,raw-entry.raw)*(clockPaused?0:entry.factor):entry.numTime+Math.max(0,raw-entry.raw)*entry.numFactor;};
  const factor=device=>device==='KD'||medvedJoinedMotionPreview()?(profileTimes.get(state.profile)?.factor??levelFactor()):(profileTimes.get(state.profile)?.numFactor??profileFactor(state.profile,'NUM'));
  const clearProfile=entries=>{if(!changingProfile)for(const key of entries.keys())if(key.startsWith(state.profile+':'))entries.delete(key);};
  const grouped=medvedPreviewGroups;
  const reset=()=>{settleClocks();radarLayout=null;snakeLayout=null;candidateCache.clear();pathCache.clear();};
  function candidates(effect){if(!candidateCache.has(effect))candidateCache.set(effect,$$('#keyboard .key,#numpad .key').filter(k=>(k.dataset.device==='KD'?state.kd:state.num)&&rgbPreviewDeviceEnabled(k.dataset.device)&&!window.__windowsPreview?.forDevice(k.dataset.device)?.active&&effectiveConfigForKey(k).effect===effect));return candidateCache.get(effect);}
  radarCandidates=()=>candidates('Радар');rippleCandidates=()=>candidates('Рябь');snakeCandidates=()=>candidates('Змейка');
  function points(keys){return keys.map(k=>{const r=k.getBoundingClientRect();geometryReads++;return {k,x:r.left+r.width/2,y:r.top+r.height/2};});}
  const originalApply=applyLighting;applyLighting=function(){reset();return originalApply();};
  const originalPath=buildSnakePath;
  const originalStrip=stripFnPreviewNode;stripFnPreviewNode=function(root,id){const result=originalStrip(root,id);if(result){result.querySelectorAll('.gpu-preview-surface').forEach(c=>c.remove());result.querySelectorAll('.gpu-preview-key,.gpu-reactive-key').forEach(k=>k.classList.remove('gpu-preview-key','gpu-reactive-key'));}return result;};
  buildSnakePath=function(keys,vertical=false){
    const id=(keys[0]?.dataset.device||'none')+':'+vertical;
    let cached=pathCache.get(id);
    if(!cached||cached.keys.length!==keys.length||keys.some((k,i)=>k!==cached.keys[i])){
      let path;
      if(medvedJoinedMotionPreview()){
        // Keep the row/column grouping tolerance in layout pixels at every window zoom.
        const zoom=window.__medvedScale||1;
        path=medvedSnakePath(points(keys).map(p=>({key:p.k,x:p.x/zoom,y:p.y/zoom})),vertical);
      }else{path=originalPath(keys,vertical);geometryReads+=keys.length;}
      cached={keys:[...keys],vertical,path};pathCache.set(id,cached);
    }
    snakeLayout=cached;return [...cached.path];
  };
  const previousClearRadar=clearRadar;clearRadar=function(){clearProfile(radarClocks);return previousClearRadar();};
  const originalRadar=radarTick;
  radarTick=function(){
    clearTimeout(radarTimer);radarTimer=null;if(!rgbPreviewAnyEnabled()){clearRadar();return;}
    const keys=radarCandidates();if(!keys.length){clearRadar();return;}
    if(!radarLayout||radarLayout.keys.length!==keys.length||keys.some((k,i)=>k!==radarLayout.keys[i])){
      const groups=grouped(keys).map(group=>{
        const pts=points(group.keys),xs=pts.map(p=>p.x),ys=pts.map(p=>p.y);
        const cx=(Math.min(...xs)+Math.max(...xs))/2,cy=(Math.min(...ys)+Math.max(...ys))/2;
        const angles=pts.map(p=>({...p,angle:(Math.atan2(p.y-cy,p.x-cx)*180/Math.PI+360)%360}));
        return {...group,speed:sharedEffectSpeed(group.keys),pts:angles};
      });
      radarLayout={keys:[...keys],groups};
    }
    const shared=window.__gpuPreview?.canRender('Радар'),updates=[];
    if(!shared)$$('.key.radar-head,.key.radar-trail-1,.key.radar-trail-2').forEach(k=>k.classList.remove('radar-head','radar-trail-1','radar-trail-2'));
    for(const group of radarLayout.groups){const stamp=clock(group.device),base=effectiveConfigForKey(group.keys[0]),speed=group.speed;let phase=radarClocks.get(phaseKey(group.device));if(!phase)phase={angle:270,time:stamp};else phase.angle=(phase.angle+(base.direction==='left'?-1:1)*360*(stamp-phase.time)/(14000-(speed-1)*1400)%360+360)%360;phase.time=stamp;radarClocks.set(phaseKey(group.device),phase);const angle=phase.angle;
    for(const p of group.pts){
      const cfg=effectiveConfigForKey(p.k),diff=cfg.direction!=='left'?(angle-p.angle+360)%360:(p.angle-angle+360)%360;
      const cls=diff<=18?'radar-head':diff<=48?'radar-trail-1':diff<=82?'radar-trail-2':'';if(!cls)continue;
      let color;if(allColorsEnabled(cfg,'Радар')){const rgb=hsvToRgb((angle-diff*.55+360)%360,.94,1);color=rgbToHex(rgb.r,rgb.g,rgb.b);}else color=cfg.effectColors[cls==='radar-head'?0:1];
      if(shared)updates.push({key:p.k,flag:cls,color});else{const power=effectForegroundPower(p.k.dataset.uid,cfg);setColorVars(p.k,'key',color,power);setColorVars(p.k,'hit',color,power);p.k.classList.add(cls);}
    }}
    if(shared)window.__gpuPreview.setVisuals('Радар',updates,true);
    radarAngle=radarClocks.get(phaseKey('KD'))?.angle||radarClocks.get(phaseKey('NUM'))?.angle||270;radarTimer=setTimeout(radarTick,70);
  };
  activeDynamicEffects=function(){return state.view==='home'&&rgbPreviewAnyEnabled()&&!document.hidden?new Set($$('#keyboard .key,#numpad .key').filter(k=>(k.dataset.device==='KD'?state.kd:state.num)&&rgbPreviewDeviceEnabled(k.dataset.device)&&!window.__windowsPreview?.forDevice(k.dataset.device)?.active).map(k=>effectiveConfigForKey(k).effect)):new Set();};
  const previousClearSnake=clearSnake;clearSnake=function(){clearProfile(snakeClocks);return previousClearSnake();};
  const scheduleDue=(entries,tick)=>{
    let delay=Infinity;
    for(const [key,entry] of entries){
      if(!key.startsWith(state.profile+':'))continue;
      const device=key.slice(key.indexOf(':')+1);
      if(device==='NUM'&&medvedJoinedMotionPreview())continue;
      delay=Math.min(delay,(entry.due-clock(device))/factor(device));
    }
    return Number.isFinite(delay)?setTimeout(tick,Math.max(1,delay)):null;
  };
  snakeTick=function(){
    clearTimeout(snakeTimer);snakeTimer=null;const groups=grouped(snakeCandidates());if(!rgbPreviewAnyEnabled()||!groups.length){clearSnake();return;}
    const shared=window.__gpuPreview?.canRender('Змейка'),updates=[],updatedDevices=new Set();
    for(const group of groups){const stamp=clock(group.device);let phase=snakeClocks.get(phaseKey(group.device));if(!phase)phase={index:0,due:stamp};if(phase.due>stamp+.5){snakeClocks.set(phaseKey(group.device),phase);continue;}let path=buildSnakePath(group.keys);const base=effectiveConfigForKey(path[0]);if(base.direction==='down'||base.direction==='up')path=buildSnakePath(group.keys,true);if(base.direction==='left'||base.direction==='up')path.reverse();
      if(shared)for(const key of group.keys)updatedDevices.add(key.dataset.device);
      else for(const key of group.keys)key.classList.remove('snake-hit','snake-fade-1','snake-fade-2','snake-fade-3','snake-fade-4');
      for(let tail=0;tail<Math.min(7,path.length);tail++){const key=path[(phase.index-tail+path.length)%path.length],cfg=effectiveConfigForKey(key),color=allColorsEnabled(cfg,'Змейка')?spectrumColor((phase.index-tail)%Math.max(1,path.length),path.length):cfg.effectColors[tail%Math.min(3,cfg.effectColors.length)],flag=tail<3?'snake-hit':'snake-fade-'+(tail-2);if(shared)updates.push({key,color,flag});else{const power=effectForegroundPower(key.dataset.uid,cfg);setColorVars(key,'key',color,power);setColorVars(key,'hit',color,power);key.classList.add(flag);}}
      const head=path[phase.index%path.length],speed=effectMotionSpeed(head.dataset.uid,effectiveConfigForKey(head));
      phase.index=(phase.index+1)%path.length;phase.due=stamp+155+(6-speed)*55;snakeClocks.set(phaseKey(group.device),phase);snakeIndex=phase.index;
    }
    if(shared&&updates.length)window.__gpuPreview.setVisuals('Змейка',updates,true,updatedDevices);snakeTimer=scheduleDue(snakeClocks,snakeTick);
  };
  const previousClearRipple=clearRippleTimers;clearRippleTimers=function(){clearProfile(rippleClocks);return previousClearRipple();};
  rippleTick=function(){
    clearTimeout(rippleTimer);rippleTimer=null;if(!rgbPreviewAnyEnabled())return;const groups=grouped(rippleCandidates());if(!groups.length)return;const shared=window.__gpuPreview?.canRender('Рябь'),updates=[];
    for(const group of groups){const stamp=clock(group.device),phase=rippleClocks.get(phaseKey(group.device))||{due:stamp};if(phase.due>stamp+.5)continue;const keys=group.keys,shuffled=[...keys].sort(()=>Math.random()-.5),amount=Math.max(1,Math.round(keys.length*(.22+Math.random()*.18)));
    for(const key of shuffled.slice(0,amount)){const cfg=effectiveConfigForKey(key);let color;if(allColorsEnabled(cfg,'Рябь')){const rgb=hsvToRgb(Math.random()*360,.92,1);color=rgbToHex(rgb.r,rgb.g,rgb.b);}else{const next=key.dataset.rippleSlot==='1'?0:1;key.dataset.rippleSlot=String(next);color=cfg.effectColors[next];}if(shared)updates.push({key,color});else{const power=medvedRgbBrightness.power(cfg.brightness);setColorVars(key,'key',color,power);setColorVars(key,'hit',color,power);}}
      phase.due=stamp+260+(6-Math.max(1,Math.min(6,effectiveConfigForKey(keys[0]).speed)))*120;rippleClocks.set(phaseKey(group.device),phase);
    }
    if(shared&&updates.length)window.__gpuPreview.setVisuals('Рябь',updates);rippleTimer=scheduleDue(rippleClocks,rippleTick);
  };
  document.addEventListener('visibilitychange',()=>{if(document.hidden)reset();});
  addEventListener('resize',reset,{passive:true});
  const originalLcd=syncLiveLcdPreview;let lcdMemo=null;
  syncLiveLcdPreview=function(){const el=$('#liveLcdPreview'),time=$('#lcd')?.dataset.time;if(el&&lcdMemo&&lcdMemo.el===el&&lcdMemo.power===state.lcd&&lcdMemo.time===time)return;originalLcd();lcdMemo={el:$('#liveLcdPreview'),power:state.lcd,time};};
  window.__appPerformance={reset,clock,speedFactor:factor,profileChanging(){settleClocks();changingProfile=true;},profileChanged(){settleClocks();changingProfile=false;reset();},mastersChanged(){settleClocks();if(snakeTimer!==null&&snakeClocks.size){clearTimeout(snakeTimer);snakeTimer=scheduleDue(snakeClocks,snakeTick);}if(rippleTimer!==null&&rippleClocks.size){clearTimeout(rippleTimer);rippleTimer=scheduleDue(rippleClocks,rippleTick);}},stats:()=>({geometryReads,radarCached:!!radarLayout,snakeCached:!!snakeLayout,lcdCached:!!lcdMemo}),referenceRadar:originalRadar,referenceSnakePath:originalPath};
})();
