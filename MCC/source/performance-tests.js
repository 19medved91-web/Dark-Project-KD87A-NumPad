(() => {
  const saved={lighting:lightingSnapshot(),scope:state.scope,uid:state.selectedUid,selection:[...state.selectedUids],presence:window.__desktop.presence,view:state.view};
  const checks=[],measurements=[];
  const assert=(name,passed,actual)=>checks.push({name,passed:!!passed,actual});
  const originalRect=Element.prototype.getBoundingClientRect;
  let reads=0;
  Element.prototype.getBoundingClientRect=function(){if(this.matches('#keyboard .key,#numpad .key'))reads++;return originalRect.call(this)};
  try {
    window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');
    state.scope='all';state.keyLighting={};state.light=true;
    const keys=$$('#keyboard .key,#numpad .key');
    for(const [effect,direction] of [['Статичный','right'],['Радуга','right'],['Радуга','down']]) {
      mutateActiveConfigs(c=>{c.effect=effect;c.direction=direction});applyLighting();
      const samples=[];reads=0;
      for(let i=0;i<7;i++) {
        state.brightness=i%6+1;
        const start=performance.now();applyLighting();samples.push(performance.now()-start);
      }
      const sorted=[...samples].sort((a,b)=>a-b);
      measurements.push({effect,direction,keys:keys.length,samplesMs:samples,medianMs:sorted[3],maxMs:sorted[6],geometryReadsPerApply:reads/7});
    }
    // Independently calculate phase from one geometry snapshot, including mixed per-key directions.
    for(const target of ['both','KD','NUM']) {
      window.__nativePresence({ok:true,kd:target!=='NUM',num:target!=='KD',devices:[]});
      state.effect='Радуга';state.keyLighting={};state.speed=3;state.brightness=4;
      const active=keys.filter(k=>target==='both'||k.dataset.device===target);
      for(const [i,k] of active.entries())if(i%3===0)state.keyLighting[k.dataset.uid]={...cloneLightingConfig(state),direction:i%2?'up':'left'};
      for(const direction of ['right','left','up','down']) {
        state.direction=direction;applyLighting();
        const pts=active.map(k=>{const r=originalRect.call(k);return {k,x:r.left+r.width/2,y:r.top+r.height/2}});
        const xs=pts.map(p=>p.x),ys=pts.map(p=>p.y),minX=Math.min(...xs),maxX=Math.max(...xs),minY=Math.min(...ys),maxY=Math.max(...ys);
        let same=true;
        for(const p of pts) {
          const cfg=effectiveConfigForKey(p.k),vertical=['up','down'].includes(cfg.direction);
          let phase=((vertical?p.y:p.x)-(vertical?minY:minX))/Math.max(1,(vertical?maxY-minY:maxX-minX));
          if(['left','up'].includes(cfg.direction))phase=1-phase;
          const duration=8-(cfg.speed-1)*.75,expected=(-(phase*Math.max(1.8,duration*.58))).toFixed(3)+'s';
          if(p.k.style.getPropertyValue('--delay')!==expected)same=false;
        }
        assert('Rainbow phase preserved '+target+' '+direction,same);
      }
    }
    if(window.__originalColorControls) {
      window.__nativePresence({ok:true,kd:true,num:true,devices:[]});
      const controls=()=>({effects:$('#effectGrid').innerHTML,swatches:$('#swatches').innerHTML,mode:$('#modeColorConfig').innerHTML,rgb:['rgbR','rgbG','rgbB'].map(id=>$('#'+id).value),picker:$('#wheelPicker').style.cssText});
      state.keyLighting={};
      for(const [effect] of eff) {
        state.effect=effect;state.colorTarget=2;applyLighting();
        const optimized=controls();
        for(const fn of Object.values(window.__originalColorControls))fn();
        const reference=controls();
        // These mode panels intentionally add independent spectrum controls.
        if(effect==='Статичный'||effect==='Интерактивный'){delete reference.mode;delete optimized.mode;}
        assert('Color controls preserved '+effect,JSON.stringify(reference)===JSON.stringify(optimized));
      }
      state.effect='Статичный';state.color='#ff2638';applyLighting();
      const button=$('#effectGrid button'),swatch=$('#swatches button');
      state.brightness=5;applyLighting();
      assert('Brightness preserves existing control elements',button===$('#effectGrid button')&&swatch===$('#swatches button'));
      $('#rgbR').value='999';renderColorEditors();assert('RGB input still normalized',$('#rgbR').value==='255');
      for(const effect of ['Радар','Звёзды','Рябь','Змейка']) {
        state.effect=effect;applyLighting();navigate('settings');
        assert('Hidden schema stops '+effect,radarTimer===null&&starBatchTimer===null&&starTimers.length===0&&rippleTimer===null&&snakeTimer===null);
        navigate('home');
        assert('Home resumes '+effect,effect==='Радар'?radarTimer!==null:effect==='Звёзды'?starBatchTimer!==null:effect==='Рябь'?rippleTimer!==null:snakeTimer!==null);
      }
      // A resize/device change must never reuse coordinates from a previous render.
      state.effect='Радуга';applyLighting();const beforeDelay=$('#numpad .key').style.getPropertyValue('--delay');
      const panel=$('#devicePanel'),beforeTransform=panel.style.transform;
      panel.style.transform='scaleX(.9)';reads=0;applyLighting();
      assert('Rainbow geometry refreshed after layout change',reads===105);
      panel.style.transform=beforeTransform;applyLighting();
      assert('Rainbow phase restored after layout change',$('#numpad .key').style.getPropertyValue('--delay')===beforeDelay);
    }
    assert('No JavaScript errors',window.__uiErrors.length===0,window.__uiErrors);
  } catch(e) {assert('Performance workload completes',false,e.stack)}
  finally {
    Element.prototype.getBoundingClientRect=originalRect;
    restoreLightingSnapshot(saved.lighting);state.scope=saved.scope;state.selectedUid=saved.uid;state.selectedUids=saved.selection;
    window.__nativePresence(saved.presence);navigate(saved.view);syncScopeUi();
  }
  return JSON.stringify({passed:checks.every(c=>c.passed),measurements,checks,provenance:'EMBEDDED_WEBVIEW_CPU_TIME_AND_KEY_GEOMETRY_READS_NOT_FPS'});
})();
