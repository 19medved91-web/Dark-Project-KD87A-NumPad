// Device-local constellations share the existing event timer; KD masters never retime NUM.
(() => {
  'use strict';
  const previousClear=clearStarTimers,groups=[];
  const visible=()=>rgbPreviewAnyEnabled()&&state.view==='home'&&!document.hidden;
  const eligible=()=>$$('#keyboard .key,#numpad .key').filter(k=>(k.dataset.device==='KD'?state.kd:state.num)&&rgbPreviewDeviceEnabled(k.dataset.device)&&!window.__windowsPreview?.forDevice(k.dataset.device)?.active&&effectiveConfigForKey(k).effect==='Звёзды');
  const clock=device=>window.__appPerformance.clock(device),factor=device=>window.__appPerformance.speedFactor(device);
  const shuffled=values=>{const a=[...values];for(let i=a.length-1;i>0;i--){const j=Math.floor(Math.random()*(i+1));[a[i],a[j]]=[a[j],a[i]];}return a;};
  const pick=values=>values[Math.floor(Math.random()*values.length)];
  function constellationGroup(device,keys){
    let points=[],near=null,distances=null,pitch=1,separation=1.65,live=new Set(),pending=null,target=0,geometryReads=0,layoutDirty=false,swaps=0,lastAdded=null,due=Infinity;
    const compatible=(candidate,others)=>others.every(index=>!near[candidate*points.length+index]);
    function layout(items){
      points=items.map(key=>{const r=key.getBoundingClientRect();geometryReads++;return {key,x:r.left+r.width/2,y:r.top+r.height/2};});
      const n=points.length,closest=[];distances=new Float32Array(n*n);
      for(let i=0;i<n;i++){let nearest=Infinity;for(let j=0;j<n;j++)if(i!==j){const d=Math.hypot(points[i].x-points[j].x,points[i].y-points[j].y);distances[i*n+j]=d;if(d>0)nearest=Math.min(nearest,d);}if(isFinite(nearest))closest.push(nearest);}
      closest.sort((a,b)=>a-b);pitch=closest.length?closest[Math.floor(closest.length/2)]:1;updateSpacing();layoutDirty=false;
    }
    function updateSpacing(){const n=points.length,radius=pitch*separation;near=new Uint8Array(n*n);for(let i=0;i<n;i++)for(let j=0;j<n;j++)near[i*n+j]=i===j||distances[i*n+j]<radius?1:0;}
    function constellation(){let best=[];for(let attempt=0;attempt<32;attempt++){const chosen=[];for(const index of shuffled(points.map((_,i)=>i)))if(compatible(index,chosen)){chosen.push(index);if(chosen.length===target)return chosen;}if(chosen.length>best.length)best=chosen;}return best;}
    function paint(index,on){const key=points[index]?.key;if(!key)return;if(on){const cfg=effectiveConfigForKey(key);let color=cfg.effectColors[index%Math.min(3,cfg.effectColors.length)];if(allColorsEnabled(cfg,'Звёзды')){const rgb=hsvToRgb(Math.random()*360,.94,1);color=rgbToHex(rgb.r,rgb.g,rgb.b);}setColorVars(key,'key',color,medvedRgbBrightness.power(cfg.brightness));}key.classList.toggle('star-hit',on);}
    function hold(){if(points.length<=live.size){due=Infinity;return;}const speed=Math.max(1,Math.min(6,Math.round(points.reduce((sum,p)=>sum+effectiveConfigForKey(p.key).speed,0)/points.length)));due=clock(device)+1800-(speed-1)*260;}
    function beginMove(){
      due=Infinity;if(layoutDirty)layout(points.map(p=>p.key));const free=points.map((_,i)=>i).filter(i=>!live.has(i));
      for(const outgoing of shuffled(live).sort((a,b)=>(a===lastAdded)-(b===lastAdded))){const remaining=[...live].filter(i=>i!==outgoing),safe=free.filter(i=>compatible(i,remaining));if(!safe.length)continue;const distant=safe.filter(i=>!near[i*points.length+outgoing]),incoming=pick(distant.length?distant:safe);live.delete(outgoing);paint(outgoing,false);pending={outgoing,incoming};due=clock(device)+380;return;}
      if(free.length&&separation>1.35){separation=1.35;updateSpacing();beginMove();}
    }
    function finishMove(){if(!pending)return;const incoming=pending.incoming;pending=null;live.add(incoming);lastAdded=incoming;paint(incoming,true);swaps++;hold();}
    layout(keys);target=Math.min(keys.length,2*Math.max(1,Math.round(keys.length*.12)));let chosen=constellation();if(chosen.length<target){separation=1.35;updateSpacing();chosen=constellation();}for(const index of chosen){live.add(index);paint(index,true);}hold();
    return {device,get due(){return due;},advance(){pending?finishMove():beginMove();},resize(){layoutDirty=true;},snapshot(){return {active:[...live].map(i=>points[i].key.dataset.uid),pending:pending?{outgoing:points[pending.outgoing].key.dataset.uid,incoming:points[pending.incoming].key.dataset.uid}:null,target,pool:points.length,separationFactor:separation,geometryReads,swaps};}};
  }
  function cancelTimer(){clearTimeout(starBatchTimer);starBatchTimer=null;}
  function schedule(){cancelTimer();if(!visible())return;let delay=Infinity;for(const group of groups)delay=Math.min(delay,(group.due-clock(group.device))/factor(group.device));if(Number.isFinite(delay))starBatchTimer=setTimeout(tick,Math.max(1,delay));}
  function tick(){cancelTimer();if(!visible()){clearStarTimers();return;}for(const group of groups)if(group.due<=clock(group.device)+.5)group.advance();schedule();}
  clearStarTimers=function(){previousClear();groups.length=0;};
  scheduleStars=function(){clearStarTimers();if(!visible())return;const keys=eligible();for(const device of ['KD','NUM']){const selected=keys.filter(k=>k.dataset.device===device);if(selected.length)groups.push(constellationGroup(device,selected));}schedule();};
  window.__starsScatterMastersChanged=()=>{if(starBatchTimer!==null)schedule();};
  addEventListener('resize',()=>{for(const group of groups)group.resize();},{passive:true});
  if(window.__nativeTestMode)window.__starsScatter={
    snapshot(){const values=groups.map(g=>g.snapshot());return {active:values.flatMap(v=>v.active),pending:values.find(v=>v.pending)?.pending||null,target:values.reduce((n,v)=>n+v.target,0),pool:values.reduce((n,v)=>n+v.pool,0),separationFactor:values[0]?.separationFactor||1.65,geometryReads:values.reduce((n,v)=>n+v.geometryReads,0),swaps:values.reduce((n,v)=>n+v.swaps,0),hasTimer:starBatchTimer!==null,extraTimers:starTimers.length};},
    advance(){cancelTimer();for(const group of groups)group.advance();schedule();return this.snapshot();}
  };
})();
