// MEDVED preview plus Windows built-in effects driven by per-device settings.
// Windows animation is representative; no host frame/phase is read from devices.
(() => {
  'use strict';
  const continuous={'Радуга':1,'Волна':2,'Пульсация':3},surfaces=new Map(),visuals=new Map(),legendOpacity=new Map(),overlays=new Map();
  let enabled=true,coverage='all',failed=false,error='',frame=0,nextFrame=0,epoch=performance.now(),frozen=null,draws=0,presentedFrames=0,animationFrames=0,needsDraw=false,geometryReads=0,drawingBufferAllocations=0;
  const previewFramesPerSecond=60;
  const medvedTimeFactor=window.__medvedRgbTiming.rate;
  const now=()=>frozen===null?(performance.now()-epoch)/1000:frozen;
  const masterSpeed=()=>medvedTimeFactor*Math.max(1,Math.min(6,Number(state.masterSpeed)||4))/4;
  const masterBrightness=(device='KD')=>{
    const controls=window.__rgbProfiles?.controls(state.profile,device);
    const brightness=Number(controls?.brightness);
    return (controls?.enabled??state.light)?Math.max(0,Math.min(5,Number.isFinite(brightness)?brightness:5))/5:0;
  };
  let masterFactor=masterSpeed(),masterPaused=!!window.__windowsPreview?.forDevice('KD')?.active;
  const profileTimes=new Map();
  const profileFactor=(index,device='KD')=>medvedTimeFactor*Math.max(1,Math.min(6,Number(window.__rgbProfiles?.controls(index,device)?.speed)||4))/4;
  function settleProfileTimes(raw=now()){
    if(frozen!==null)return;
    for(let index=1;index<=3;index++){
      const entry=profileTimes.get(index)||{raw,time:0,numTime:0,factor:profileFactor(index),numFactor:profileFactor(index,'NUM')};
      entry.time+=Math.max(0,raw-entry.raw)*(masterPaused?0:entry.factor);entry.numTime+=Math.max(0,raw-entry.raw)*entry.numFactor;entry.raw=raw;entry.factor=profileFactor(index);entry.numFactor=profileFactor(index,'NUM');profileTimes.set(index,entry);
    }
    masterPaused=!!window.__windowsPreview?.forDevice('KD')?.active;masterFactor=profileTimes.get(state.profile)?.factor??masterSpeed();
  }
  settleProfileTimes();
  const windowsCache=new Map(),windowsLayouts=new Map();
  function windowsInfo(device){
    const raw=window.__windowsPreview?.forDevice(device);
    if(!raw?.active)return null;
    const cached=windowsCache.get(device);if(cached?.source===raw)return cached.value;
    const hex=v=>/^#[0-9a-f]{6}$/i.test(v||''),effect=Number(raw.effect),primary=raw.usesAccent?raw.accentColor:raw.color;
    const known=(raw.known??raw.appearanceKnown)===true&&[0,1,2,4,5,6].includes(effect)&&
      (effect===2||hex(primary))&&(![4,5,6].includes(effect)||hex(raw.color2))&&raw.brightnessKnown!==false&&raw.brightness!=null&&Number.isFinite(Number(raw.brightness));
    const power=known?Math.max(0,Math.min(100,Number(raw.brightness)))/100:1;
    const value={active:true,known,effect:known?effect:0,mode:Math.max(0,Math.min(7,Number(raw.mode)||0)),power,
      primary:known&&hex(primary)?primary:'#4c5962',secondary:known&&hex(raw.color2)?raw.color2:'#4c5962',
      period:Number(raw.period)>0?Number(raw.period):11-Math.max(1,Math.min(10,Number(raw.speed)||1))};
    windowsCache.set(device,{source:raw,value});return value;
  }
  const windowsActive=()=>!!windowsInfo('KD')||!!windowsInfo('NUM');
  const previewSources=new Map();
  function changedPreviewSources(){
    const changed=new Set();
    for(const device of ['KD','NUM']){
      const source=windowsInfo(device)?'windows':device==='NUM'?window.__numPreviewSourceId():state.profile;
      if(previewSources.has(device)&&previewSources.get(device)!==source)changed.add(device);
      previewSources.set(device,source);
    }
    return changed;
  }
  const clock=(device,raw=now(),windows=windowsInfo(device))=>{
    if(windows)return raw;
    if(device==='NUM'&&medvedJoinedMotionPreview())device='KD';
    const entry=profileTimes.get(state.profile);
    if(frozen!==null)return raw*profileFactor(state.profile,device);
    return entry?(device==='KD'?entry.time+Math.max(0,raw-entry.raw)*(masterPaused?0:entry.factor):entry.numTime+Math.max(0,raw-entry.raw)*entry.numFactor):0;
  };
  const speedFactor=device=>windowsInfo(device)?1:device==='KD'||medvedJoinedMotionPreview()?masterFactor:profileTimes.get(state.profile)?.numFactor??profileFactor(state.profile,'NUM');
  const surfaceClock=(s,raw=now())=>clock(s.host.id==='keyboard'?'KD':'NUM',raw);
  const fallbackMaterials=new WeakMap(),fallbackReactions=new Map(),hitColors=new WeakMap(),colorProperties=['Color','A12','A28','A55','A82'];
  const fallbackKey=key=>!!key?.dataset.device&&!key.classList.contains('gpu-preview-key');
  const styleValue=(key,name,value)=>{if(key.style.getPropertyValue(name)!==value)key.style.setProperty(name,value);};
  function scaledColor(value,power){
    if(power===1||!value)return value;
    if(value[0]==='#')return rgbToHex(...rgbParts(value).map(v=>v*power));
    return value.replace(/^(rgba?\()\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)/,(_,start,r,g,b)=>start+[r,g,b].map(v=>Math.round(Number(v)*power)).join(','));
  }
  function captureColors(key,prefix){
    let material=fallbackMaterials.get(key);if(!material){material=new Map();fallbackMaterials.set(key,material);}
    const values=new Map();for(const suffix of colorProperties){const name='--'+prefix+suffix,value=key.style.getPropertyValue(name);if(value)values.set(name,value);}material.set(prefix,values);return material;
  }
  function replayColors(key,material,power){for(const values of material.values())for(const [name,value] of values)styleValue(key,name,scaledColor(value,power));}
  const originalSetColorVars=setColorVars;
  setColorVars=function(key,prefix,color,power){const result=originalSetColorVars(key,prefix,color,power);if(key?.dataset.device){if(prefix==='hit')hitColors.set(key,color);const material=captureColors(key,prefix);if(fallbackKey(key))replayColors(key,material,masterBrightness(key.dataset.device));}return result;};
  const reactionLevels=(key,standalone=false)=>window.__lightingLayers.reactionLevels(key.dataset.uid,effectiveConfigForKey(key),standalone);
  function windowsPosition(key){
    const host=key.closest('#keyboard,#numpad');if(!host)return {x:.5,y:.5};
    let layout=windowsLayouts.get(host);
    if(!layout){
      const keys=[...host.querySelectorAll('.key')],points=keys.map(k=>{const r=k.getBoundingClientRect();geometryReads++;return {key:k,x:r.left+r.width*.5,y:r.top+r.height*.5};});
      const xs=points.map(v=>v.x),ys=points.map(v=>v.y),x=Math.min(...xs),y=Math.min(...ys),w=Math.max(.001,Math.max(...xs)-x),h=Math.max(.001,Math.max(...ys)-y);
      // KD's Windows lamp X axis runs opposite to the drawing's DOM X axis.
      const mirrorX=host.id==='keyboard';
      layout={width:host.clientWidth,height:host.clientHeight,count:keys.length,points:new Map(points.map(v=>[v.key,{x:mirrorX?1-(v.x-x)/w:(v.x-x)/w,y:(v.y-y)/h}]))};windowsLayouts.set(host,layout);
    }
    return layout.points.get(key)||{x:.5,y:.5};
  }
  function windowsAxis(info,pos){
    if(info.effect===5)return Math.atan2(pos.y-.5,pos.x-.5)/(2*Math.PI);
    if(info.effect===6)return info.mode===1?1-pos.y:info.mode===2?Math.min(1,Math.hypot(pos.x-.5,pos.y-.5)*Math.SQRT2):info.mode===3?0:pos.x;
    return info.mode===1?-pos.x:info.mode===2?-pos.y:info.mode===3?pos.y:info.mode===4||info.mode===5?0:info.mode===6||info.mode===7?Math.hypot(pos.x-.5,pos.y-.5)*Math.SQRT2*(info.mode===7?-1:1):pos.x;
  }
  function windowsFallback(key,info){
    if(!info){if(key.classList.contains('windows-preview-fallback'))key.classList.remove('windows-preview-fallback');key.removeAttribute('data-windows-effect');return false;}
    if(key.classList.contains('gpu-preview-key')){if(key.classList.contains('windows-preview-fallback'))key.classList.remove('windows-preview-fallback');return true;}
    const rgb=hex=>rgbParts(hex).map(v=>Math.round(v*info.power)),a=rgb(info.primary),b=rgb(info.secondary),axis=windowsAxis(info,windowsPosition(key));
    const color=(values,alpha)=>`rgba(${values.join(',')},${alpha})`;
    const phase=info.effect===5?(info.mode===1?-axis:axis):info.effect===4?axis:0;
    if(!key.classList.contains('windows-preview-fallback'))key.classList.add('windows-preview-fallback');if(key.dataset.windowsEffect!==String(info.effect))key.dataset.windowsEffect=String(info.effect);
    styleValue(key,'--windows-primary',color(a,1));styleValue(key,'--windows-primary-fill',color(a,.12));styleValue(key,'--windows-primary-inner',color(a,.82));styleValue(key,'--windows-primary-shadow',color(a,.55));
    styleValue(key,'--windows-secondary',color(b,1));styleValue(key,'--windows-secondary-fill',color(b,.12));styleValue(key,'--windows-secondary-inner',color(b,.82));styleValue(key,'--windows-secondary-shadow',color(b,.55));
    const gradient=a.map((v,i)=>Math.round(v+(b[i]-v)*Math.max(0,Math.min(1,axis))));
    styleValue(key,'--windows-gradient',color(gradient,1));styleValue(key,'--windows-gradient-fill',color(gradient,.12));styleValue(key,'--windows-gradient-inner',color(gradient,.82));styleValue(key,'--windows-gradient-shadow',color(gradient,.55));
    const wrappedDelay=(((phase%1)+1)%1-1)*info.period;
    styleValue(key,'--windows-period',info.period+'s');styleValue(key,'--windows-delay',wrappedDelay+'s');
    styleValue(key,'--windows-direction',info.mode===1&&info.effect===2?'reverse':'normal');
    styleValue(key,'--windows-power',String(info.power));return true;
  }
  function fallbackStyles(keys=$$('#keyboard .key,#numpad .key'),restarts=null,changedSources=null){
    const joinedTime=!restarts&&medvedJoinedMotionPreview()?clock('KD')*1000:null;
    const animationKeys=new Set(),devices=new Set();
    for(const key of keys){
      if(windowsFallback(key,windowsInfo(key.dataset.device)))continue;
      const gpu=key.classList.contains('gpu-preview-key');
      if(!gpu){
        const power=masterBrightness(key.dataset.device);
        let material=fallbackMaterials.get(key);if(!material){for(const prefix of ['key','hit'])captureColors(key,prefix);material=fallbackMaterials.get(key);}
        replayColors(key,material,power);
        const cfg=effectiveConfigForKey(key);
        updateFallbackBackground(key,cfg,material,power);
        styleValue(key,'--previewBrightness',String(effectForegroundPower(key.dataset.uid,cfg)*power));
        if(cfg.effect==='Интерактивный'){
          const power=reactionLevels(key,true).power;
          window.__lightingLayers.paintReaction(key,'press',hitColors.get(key)||cfg.effectColors[1],power);
          styleValue(key,'--pressGlow',(3+12*power)*1.45+'px');
        }
      }
      const reactive=!gpu&&effectiveConfigForKey(key).effect==='Интерактивный';
      key.toggleAttribute('data-muted-press',effectiveConfigForKey(key).effect==='Интерактивный'&&key.classList.contains('reactive-hit')&&reactionLevels(key,true).power===0);
      if(reactive&&key.classList.contains('reactive-hit'))key.setAttribute('data-master-fallback-reactive','');
      else if(!reactive){key.removeAttribute('data-master-fallback-reactive');fallbackReactions.delete(key);}
      animationKeys.add(key);devices.add(key.dataset.device);
    }
    // Let the browser resolve all style writes before querying animations.
    // A single-key change only needs that key's own subtree.
    const roots=animationKeys.size===1?animationKeys:Array.from(devices,device=>device==='KD'?$('#keyboard'):$('#numpad'));
    for(const root of roots){
      // Retiming active MEDVED animations/transitions preserves their current
      // phase. Windows and the physical key transform keep their own clocks.
      for(const animation of root.getAnimations({subtree:true})){
        const target=animation.effect?.target;
        const key=animationKeys.has(target)?target:(target?.element??target)?.closest?.('.key');
        if(!animationKeys.has(key))continue;
        if(changedSources?.has(key.dataset.device)&&/^(border(-(top|right|bottom|left))?-color|background-color|box-shadow|opacity)$/.test(animation.transitionProperty)){
          animation.finish();continue;
        }
        if(!['medvedRainbow','medvedWave','medvedPulse','medvedBackgroundPulse','medvedHit','medvedGpuTransform','medvedLayerFallback','medvedLayerKey'].includes(animation.animationName)&&!['border-color','background-color','box-shadow','opacity'].includes(animation.transitionProperty))continue;
        const reactionRate=['medvedLayerFallback','medvedLayerKey'].includes(animation.animationName)?reactionLevels(key).rate:['medvedHit','medvedGpuTransform'].includes(animation.animationName)?reactionLevels(key,true).rate:speedFactor(key.dataset.device);
        if(animation.playbackRate!==reactionRate){if(animation.updatePlaybackRate)animation.updatePlaybackRate(reactionRate);else animation.playbackRate=reactionRate;}
        if(joinedTime!==null&&!key.classList.contains('gpu-preview-key')&&['medvedRainbow','medvedWave','medvedPulse','medvedBackgroundPulse'].includes(animation.animationName))animation.currentTime=joinedTime;
        if(animation.animationName==='medvedHit'&&key.hasAttribute('data-master-fallback-reactive')){
          const restart=!!restarts?.has(key);if(restart)animation.currentTime=0;
          if(restart||fallbackReactions.get(key)?.animation!==animation){const entry={animation};fallbackReactions.set(key,entry);const finished=()=>{if(fallbackReactions.get(key)!==entry)return;fallbackReactions.delete(key);key.removeAttribute('data-master-fallback-reactive');key.classList.remove('reactive-hit');};animation.finished.then(finished,finished);}
        }
      }
    }
  }
  const vertex=`
    precision highp float;
    attribute vec3 aPoint;attribute vec4 aRect;attribute vec4 aClock;attribute vec4 aStyle;attribute vec4 aBackground;
    attribute vec4 aFromBorder;attribute vec4 aFromFill;attribute vec4 aFromInner;attribute vec4 aFromShadow;
    attribute vec4 aToBorder;attribute vec4 aToFill;attribute vec4 aToInner;attribute vec4 aToShadow;
    attribute vec4 aReactive;attribute vec4 aReactiveColor;
    uniform vec4 uIdleFill;uniform vec4 uIdleBorder;uniform vec4 uIdleInner;uniform vec2 uSize;uniform vec4 uWindowsBounds;uniform float uWindowsMirrorX;uniform float uTime;uniform float uRawTime;uniform float uMasterBrightness;uniform float uOverlayEnabled;
    uniform float uAA;
    #ifdef INSTANCED_PASSES
    attribute float aPass;
    #else
    uniform float uPass;
    #endif
    varying float vPass;
    varying vec4 vGeometry;varying vec4 vBorder;varying vec4 vFill;varying vec4 vInner;varying vec4 vShadow;varying vec3 vStyle;
    vec4 pm(vec3 c,float a){return vec4(c*a,a);}
    float curve(float x,vec4 b){float t=clamp(x,0.,1.);for(int i=0;i<7;i++){float a=1.-t,bx=3.*a*a*t*b.x+3.*a*t*t*b.z+t*t*t,dx=3.*a*a*b.x+6.*a*t*(b.z-b.x)+3.*t*t*(1.-b.z);t=clamp(t-(bx-x)/max(.001,dx),0.,1.);}return 3.*(1.-t)*(1.-t)*t*b.y+3.*(1.-t)*t*t*b.w+t*t*t;}
    vec3 spectrum(float p){float t=fract(p)*8.;vec3 c0=vec3(255.,38.,56.),c1=vec3(255.,122.,24.),c2=vec3(255.,213.,31.),c3=vec3(98.,228.,58.),c4=vec3(50.,216.,231.),c5=vec3(37.,130.,255.),c6=vec3(116.,77.,255.),c7=vec3(234.,46.,184.);if(t<1.)return mix(c0,c1,t)/255.;if(t<2.)return mix(c1,c2,t-1.)/255.;if(t<3.)return mix(c2,c3,t-2.)/255.;if(t<4.)return mix(c3,c4,t-3.)/255.;if(t<5.)return mix(c4,c5,t-4.)/255.;if(t<6.)return mix(c5,c6,t-5.)/255.;if(t<7.)return mix(c6,c7,t-6.)/255.;return mix(c7,c0,t-7.)/255.;}
    vec3 windowsSpectrum(float h){vec3 p=abs(fract(h+vec3(0.,2./3.,1./3.))*6.-3.);return clamp(p-1.,0.,1.);}
    void main(){
      float mode=aClock.z,glow=aStyle.z,opacity=aStyle.w,scale=1.,backgroundMix=aBackground.w;
      if(mode>=19.5){
        vec2 pos=clamp((aRect.xy+aRect.zw*.5-uWindowsBounds.xy)/max(uWindowsBounds.zw,vec2(.001)),0.,1.);
        if(uWindowsMirrorX>.5)pos.x=1.-pos.x;
        float t=uTime/max(.01,aClock.x),direction=aClock.y,amount=1.,axis=pos.x;
        vec3 c0=aFromBorder.rgb/max(.0001,aFromBorder.a),c1=aToBorder.rgb/max(.0001,aToBorder.a),c=c0;
        if(mode<20.5){c=c0;}
        else if(mode<21.5){amount=.5-.5*cos(t*6.283185307);c=c0*amount;}
        else if(mode<22.5){c=windowsSpectrum(direction>.5?-t:t);}
        else if(mode<24.5){
          if(direction>.5&&direction<1.5)axis=-pos.x;
          else if(direction<2.5&&direction>1.5)axis=-pos.y;
          else if(direction<3.5&&direction>2.5)axis=pos.y;
          else if(direction<5.5&&direction>3.5)axis=0.;
          else if(direction>5.5)axis=length(pos-vec2(.5))*1.414213562*(direction>6.5?-1.:1.);
          c=mix(c0,c1,.5-.5*cos((t-axis)*6.283185307));
        }else if(mode<25.5){
          axis=atan(pos.y-.5,pos.x-.5)/6.283185307;
          c=mix(c0,c1,.5-.5*cos((axis-(direction>.5?-t:t))*6.283185307));
        }else{
          if(direction>.5&&direction<1.5)axis=1.-pos.y;
          else if(direction>1.5&&direction<2.5)axis=length(pos-vec2(.5))*1.414213562;
          else if(direction>2.5)axis=0.;
          c=mix(c0,c1,clamp(axis,0.,1.));
        }
        vBorder=pm(c,1.);vFill=pm(c,.12);vInner=pm(c,.82);vShadow=pm(c,.55);glow*=amount;
      }
      else if(mode<1.5){vec3 c=spectrum((uTime+aClock.y)/aClock.x)*aClock.w;vBorder=pm(c,1.);vFill=pm(c,.12);vInner=pm(c,.82);vShadow=pm(c,.55);}
      else if(mode<2.5){float p=fract((uTime+aClock.y)/aClock.x),k=1.-abs(2.*p-1.);vBorder=mix(uIdleBorder,aToBorder,k);vFill=mix(uIdleFill,aToFill,k);vInner=mix(uIdleInner,aToInner,k);vShadow=aToShadow*k;glow*=k;}
      else if(mode<3.5){float p=fract(uTime/aClock.x),k=p<.5?curve(p*2.,vec4(.42,0.,.58,1.)):1.-curve((p-.5)*2.,vec4(.42,0.,.58,1.));vBorder=mix(aFromBorder,aToBorder,k);vFill=mix(aFromFill,aToFill,k);vInner=mix(aFromInner,aToInner,k);vShadow=mix(aFromShadow,aToShadow,k);glow=mix(aStyle.x,aStyle.z,k);backgroundMix=mix(1.,aBackground.w,k);}
      else if(mode<4.5){float k=curve(clamp((uTime-aClock.x)/max(.001,aClock.y),0.,1.),vec4(.25,.1,.25,1.));vBorder=mix(aFromBorder,aToBorder,k);vFill=mix(aFromFill,aToFill,k);vInner=mix(aFromInner,aToInner,k);vShadow=mix(aFromShadow,aToShadow,k);glow=mix(aStyle.x,aStyle.z,k);opacity=mix(aStyle.y,aStyle.w,k);backgroundMix=mix(aPoint.z,backgroundMix,k);}
      else if(mode<5.5){
        float p=clamp((uRawTime-aClock.x)/aClock.y,0.,1.),k;scale=mix(.95,1.,curve(p,vec4(0.,0.,.58,1.)));
        if(p<.35){k=curve(p/.35,vec4(0.,0.,.58,1.));vec3 white=vec3(aClock.w),color=aToBorder.rgb/max(.0001,aToBorder.a);vBorder=mix(pm(white,1.),aToBorder,k);vFill=mix(pm(white,.25),aToFill,k);vInner=mix(pm(white,1.),aToInner,k);vShadow=mix(pm(color,1.),aToShadow,k);glow=aStyle.z;}
        else{k=curve((p-.35)/.65,vec4(0.,0.,.58,1.));vec4 master=vec4(vec3(uMasterBrightness),1.);vBorder=mix(aToBorder,aFromBorder*master,k);vFill=mix(aToFill,aFromFill*master,k);vInner=mix(aToInner,aFromInner*master,k);vShadow=mix(aToShadow,aFromShadow*master,k);glow=mix(aStyle.z,aStyle.x,k);}
      }
      else{vBorder=aToBorder;vFill=aToFill;vInner=aToInner;vShadow=aToShadow;}
      if(aBackground.y>0.){
        float power=aBackground.z,phase=aBackground.x;
        vec3 delta=(windowsSpectrum(phase+uRawTime*aBackground.y)-windowsSpectrum(phase))*.94*power*backgroundMix;
        vBorder.rgb+=delta;vFill.rgb+=delta*(.05+.10*power);vInner.rgb+=delta*(.35+.58*power);vShadow.rgb+=delta*(.20+.45*power);
      }
      // Composite the reaction over the base evaluated at the SAME current time.
      if(aBackground.z==0.&&(mode<4.5||mode>5.5)){vBorder.rgb*=uMasterBrightness;vFill.rgb*=uMasterBrightness;vInner.rgb*=uMasterBrightness;vShadow.rgb*=uMasterBrightness;}
      if(mode<19.5&&uOverlayEnabled>.5&&aReactive.y>.5){
        float reactionDuration=aReactiveColor.w>0.?aReactiveColor.w:.72;
        float reaction=(uRawTime-aReactive.x)/reactionDuration;
        bool combined=aReactive.y>2.5;
        if(combined||(reaction>=0.&&reaction<1.)){
          float power=aReactive.z,k,hitGlow=(3.+12.*power)*1.45;
          vec3 hit=aReactiveColor.rgb,white=vec3(power);
          vec4 a=floor(vec4(.05+.10*power,.10+.24*power,.20+.45*power,.35+.58*power)*100.+.5)/100.;
          if(aReactive.y>1.5){
            float age=reaction*180.,t=clamp(age<=32.?age/32.:(180.-age)/148.,0.,1.);
            float amount=combined?aReactive.x:t*t*(3.-2.*t);
            vBorder=mix(vBorder,pm(hit,1.),amount);vFill=mix(vFill,pm(hit,a.x),amount);
            vInner=mix(vInner,pm(hit,a.w),amount);vShadow=mix(vShadow,pm(hit,a.z),amount);
            glow=mix(glow,hitGlow,amount);opacity=mix(opacity,1.,amount);
          }else{
            scale=mix(.95,1.,curve(reaction,vec4(0.,0.,.58,1.)));
            if(reaction<.35){
              k=curve(reaction/.35,vec4(0.,0.,.58,1.));
              vBorder=mix(pm(white,1.),pm(hit,1.),k);vFill=mix(pm(white,.25),pm(hit,a.x),k);vInner=mix(pm(white,1.),pm(hit,a.w),k);vShadow=mix(pm(hit,1.),pm(hit,a.z),k);glow=hitGlow;opacity=1.;
            }else{
              k=curve((reaction-.35)/.65,vec4(0.,0.,.58,1.));
              vBorder=mix(pm(hit,1.),vBorder,k);vFill=mix(pm(hit,a.x),vFill,k);vInner=mix(pm(hit,a.w),vInner,k);vShadow=mix(pm(hit,a.z),vShadow,k);glow=mix(hitGlow,glow,k);opacity=mix(1.,opacity,k);
            }
          }
        }
      }
      vec2 point=aPoint.xy;
      #ifdef INSTANCED_PASSES
      vPass=aPass;
      #else
      vPass=uPass;
      #endif
      // Only the shadow pass needs the full glow margin around the key.
      if(vPass>.5)point=clamp(point,vec2(-uAA),aRect.zw+uAA);
      vec2 xy=aRect.xy+aRect.zw*.5+(point-aRect.zw*.5)*scale;
      gl_Position=vec4(xy/uSize*vec2(2.,-2.)+vec2(-1.,1.),0.,1.);vGeometry=vec4(point,aRect.zw);vStyle=vec3(glow,opacity,aReactive.w);
    }`;
  const fragment=`precision highp float;uniform float uAA;varying float vPass;varying vec4 vGeometry;varying vec4 vBorder;varying vec4 vFill;varying vec4 vInner;varying vec4 vShadow;varying vec3 vStyle;
    float rounded(vec2 p,vec2 size){float radius=vStyle.z;vec2 q=abs(p-size*.5)-(size*.5-vec2(radius));return length(max(q,0.))+min(max(q.x,q.y),0.)-radius;}
    vec4 over(vec4 src,vec4 dst){return src+dst*(1.-src.a);}
    void main(){float d=rounded(vGeometry.xy,vGeometry.zw),outer=1.-smoothstep(-uAA,uAA,d);vec4 c=vec4(0.);if(vPass<.5){if(d< -uAA)discard;float sigma=max(.25,vStyle.x*.5),x=max(d,0.)/(1.41421356*sigma),t=1./(1.+.3275911*x),tail=(((((1.061405429*t-1.453152027)*t)+1.421413741)*t-.284496736)*t+.254829592)*t*exp(-x*x);c=vShadow*(.5*tail*(1.-outer));}else{if(d>uAA)discard;float inside=1.-smoothstep(-uAA,uAA,d+1.),inset=1.-smoothstep(-uAA,uAA,d+2.);c=over(vFill*inside,c);c=over(vInner*max(0.,inside-inset),c);c=over(vBorder*max(0.,outer-inside),c);}gl_FragColor=c*vStyle.y;}`;
  const fields=[['aPoint',3],['aRect',4],['aClock',4],['aStyle',4],['aFromBorder',4],['aFromFill',4],['aFromInner',4],['aFromShadow',4],['aToBorder',4],['aToFill',4],['aToInner',4],['aToShadow',4],['aReactive',4],['aReactiveColor',4],['aBackground',4]];
  const offsets={};
  const stride=fields.reduce((offset,[name,width])=>{offsets[name]=offset;return offset+width;},0);
  const verticesPerKey=4,indicesPerKey=6,floatsPerKey=verticesPerKey*stride;
  const spatialDuration=.18,spatialPeak=.032;
  const eligible=k=>!!windowsInfo(k.dataset.device)||coverage==='all'||!!continuous[effectiveConfigForKey(k).effect];
  const visible=()=>enabled&&!failed&&state.view==='home'&&!document.hidden&&(rgbPreviewAnyEnabled()||windowsActive());
  const pm=(rgb,a=1)=>[rgb[0]*a,rgb[1]*a,rgb[2]*a,a];
  let dark,grey,inner,idleAlpha;
  function previewPalette(){
    const style=getComputedStyle(document.documentElement);
    const rgb=name=>rgbParts(style.getPropertyValue(name).trim()).map(channel=>channel/255);
    dark=rgb('--preview-key-bg');grey=rgb('--preview-idle-border');inner=rgb('--preview-idle-inner');
    // In light mode the transparent idle fill exposes the light case beneath it.
    // This keeps the key face light even when the LED brightness is reduced.
    idleAlpha=document.documentElement.dataset.theme==='light'?0:1;
  }
  function previewUniforms(surface){
    const gl=surface.gl;
    gl.uniform4fv(surface.idleFill,pm(dark,idleAlpha));
    gl.uniform4fv(surface.idleBorder,pm(grey));
    gl.uniform4fv(surface.idleInner,pm(inner));
  }
  previewPalette();
  window.addEventListener('medved-app-theme-changed',()=>{
    previewPalette();
    for(const surface of surfaces.values())previewUniforms(surface);
    refresh(false);
  });
  function effectBackground(key,cfg){
    if(!supportsEffectBackground(cfg.effect)||!rgbPreviewDeviceEnabled(key.dataset.device))return null;
    const bg=window.__lightingLayers?.renderBackground(key.dataset.uid,cfg);
    if(!bg)return null;
    const power=Math.min(100,Number(bg.brightness))/100;
    if(!(power>0))return null;
    const index=Number(key.dataset.uid.split(':')[1]),count=key.dataset.device==='KD'?85:21;
    const phase=bg.allColors?medvedPreviewColorPhase(key,index/count):index/count;
    const color=bg.allColors?spectrumColor(phase,1):bg.color;
    const rgb=rgbParts(color).map(channel=>channel*power/255);
    return {colors:[pm(rgb),pm(rgb,.05+.10*power),pm(rgb,.35+.58*power),pm(rgb,.20+.45*power)],glow:3+12*power,power,
      phase,cycles:bg.allColors?effectBackgroundRate(key.dataset.uid,cfg)/6:0};
  }
  function updateFallbackBackground(key,cfg,originalColors,master){
    const bg=effectBackground(key,cfg);
    const muted=supportsEffectBackground(cfg.effect)&&(effectForegroundPower(key.dataset.uid,cfg)===0||(bg&&master===0));
    const moving=!!bg?.cycles&&state.view==='home'&&(key.dataset.device==='KD'?state.kd:state.num);
    key.toggleAttribute('data-moving-background',moving);
    if(!bg&&!muted){key.removeAttribute('data-effect-background');return;}
    const pulse=cfg.effect==='Пульсация'&&!muted;
    const frame=material(key,cfg,bg,originalColors.get('key')?.get('--keyColor'));
    if(moving)styleValue(key,'--effect-spectrum','hsl(calc('+bg.phase*360+' + var(--spectrum-seconds) * '+bg.cycles*360+') 100% 53%)');
    const rgba=([r,g,b,a],i,weight)=>{
      const channels=[r,g,b],scale=bg?1:master;
      if(!moving||!weight||!a)return 'rgba('+channels.map(v=>a?Math.round(v/a*scale*255):0).join(',')+','+a+')';
      // Replace only the stored background contribution with the current hue.
      const base=bg.colors[i],gain=base[3]*weight*bg.power/a;
      const values=channels.map((v,c)=>'calc('+'rgb'[c]+' * '+gain+' + '+Math.max(0,(v-base[c]*weight)*255/a)+')');
      return 'rgb(from var(--effect-spectrum) '+values.join(' ')+' / '+a+')';
    };
    const paint=(prefix,part,weight)=>{
      const [border,fill,inner,shadow]=part.colors.map((color,i)=>rgba(color,i,weight));
      styleValue(key,prefix+'border',border);
      styleValue(key,prefix+'fill',fill);
      styleValue(key,prefix+'shadow','inset 0 0 0 1px '+inner+', 0 0 '+part.glow+'px '+shadow);
    };
    if(pulse)paint('--effect-pulse-',frame,frame.backgroundWeight);
    paint('--effect-bg-',pulse?bg:frame,pulse?1:frame.backgroundWeight);
    const kind=pulse?'pulse':'frame';
    if(key.dataset.effectBackground!==kind)key.dataset.effectBackground=kind;
  }
  function blendForeground(m,background,weight){
    m.backgroundWeight=1-weight;
    m.colors=m.colors.map((color,i)=>mix(background.colors[i],color,weight));
    m.glow=background.glow+(m.glow-background.glow)*weight;
    m.opacity=1;
  }
  function material(k,cfg=effectiveConfigForKey(k),background=effectBackground(k,cfg),fallbackColor=null){
    const win=windowsInfo(k.dataset.device);
    if(win){
      const primary=rgbParts(win.primary).map(v=>v/255),secondary=rgbParts(win.secondary).map(v=>v/255);
      const colors=c=>[pm(c),pm(c,.12),pm(c,.82),pm(c,.55)];
      return {windows:true,known:win.known,effect:win.effect,mode:20+win.effect,power:win.power,glow:3+12*win.power,opacity:1,duration:0,
        period:win.period,direction:win.mode,colors:colors(primary),windowsFrom:colors(primary),windowsTo:colors(secondary)};
    }
    const p=effectForegroundPower(k.dataset.uid,cfg),g=3+12*p;
    const visual=fallbackColor?null:visuals.get(k),has=flag=>visual&&'flag' in visual?visual.flag===flag:k.classList.contains(flag);
    const rgb=visual?.rgb||rgbParts(fallbackColor||k.style.getPropertyValue('--keyColor')).map(v=>v/255);
    const a=[.05+.10*p,.10+.24*p,.20+.45*p,.35+.58*p].map(v=>+v.toFixed(2));
    const m={colors:[pm(rgb),pm(rgb,a[0]),pm(rgb,a[3]),pm(rgb,a[2])],glow:g,opacity:1,duration:.14,power:p,mode:continuous[cfg.effect]||6};
    const neutral=()=>[pm(grey),pm(dark,idleAlpha),pm(inner),[0,0,0,0]];
    if(background){m.backgroundPower=background.power;m.backgroundPhase=background.phase;m.backgroundCycles=background.cycles;}
    const foregroundMaster=background?masterBrightness(k.dataset.device):1;
    if((p===0||foregroundMaster===0)&&supportsEffectBackground(cfg.effect)){
      m.colors=background?.colors||neutral();m.glow=background?.glow||0;m.mode=6;m.duration=0;m.backgroundWeight=background?1:0;
      return m;
    }
    if(m.mode<4){
      m.base=m.mode===3?(background?.colors||neutral()):m.colors;
      m.baseGlow=background?.glow||0;
      if(m.mode===3){
        m.glow*=1.45;
        if(background)blendForeground(m,background,foregroundMaster);
      }
      return m;
    }
    let resting=false;
    const idle=opacity=>{resting=true;m.colors=background?.colors||neutral();m.glow=background?.glow||0;m.opacity=background?1:opacity;m.backgroundWeight=background?1:0;};
    switch(cfg.effect){
      case 'Статичный':m.colors[2]=pm(rgb,a[2]);m.colors[3]=pm(rgb,a[1]);break;
      case 'Радар':
        if(has('radar-head'))m.glow=g*1.45;
        else if(has('radar-trail-1')){m.colors[2]=pm(rgb,a[2]);m.colors[3]=pm(rgb,a[1]);m.opacity=.9;}
        else if(has('radar-trail-2')){m.colors=[pm(rgb,a[2]),pm([1,1,1],.018),pm(rgb,a[1]),pm(rgb,a[1])];m.glow=g*.45;m.opacity=.72;}
        else idle(.56);break;
      case 'Звёзды':m.duration=.38;if(has('star-hit'))m.glow=g*1.45;else idle(.72);break;
      case 'Рябь':m.duration=.55;break;
      case 'Змейка':{
        m.duration=.18;let fade=0;for(let i=1;i<=4;i++)if(has('snake-fade-'+i))fade=i;
        if(has('snake-hit'))m.glow=g*1.45;
        else if(fade){m.colors=[pm(rgb,a[[0,3,2,1,0][fade]]),pm(rgb,a[0]),pm(rgb,a[fade===1?2:fade===4?0:1]),pm(rgb,a[fade===1?1:0])];m.opacity=[0,.72,.42,.28,.16][fade];m.glow=g*1.45*[0,.65,.35,.22,.12][fade];}
        else idle(.58);break;
      }
      case 'Интерактивный':
        m.colors=[pm(rgb,a[2]),pm(rgb,a[0]),pm(rgb,a[2]),pm(rgb,a[1])];m.glow=g*.35;
        if(k.classList.contains('reactive-hit')){
          const {power,rate}=reactionLevels(k,true);
          if(power>0){
            const hit=rgbParts(hitColors.get(k)||cfg.effectColors[1]).map(channel=>channel*power/255);
            m.mode=5;m.base=m.colors;m.baseGlow=m.glow;m.pressPower=power;m.duration=.72/rate;
            m.colors=[pm(hit),pm(hit,.05+.10*power),pm(hit,.35+.58*power),pm(hit,.20+.45*power)];m.glow=(3+12*power)*1.45;
          }
        }
        break;
    }
    if(background&&!resting)blendForeground(m,background,m.opacity*foregroundMaster);
    return m;
  }
  function ease(x){let t=Math.max(0,Math.min(1,x));for(let i=0;i<7;i++){const a=1-t,bx=3*a*a*t*.25+3*a*t*t*.25+t*t*t,dx=3*a*a*.25+3*t*t*.75;t=Math.max(0,Math.min(1,t-(bx-x)/Math.max(.001,dx)));}return 3*(1-t)*(1-t)*t*.1+3*(1-t)*t*t+t*t*t;}
  function easeOut(x){let t=Math.max(0,Math.min(1,x));for(let i=0;i<7;i++){const a=1-t,bx=3*a*t*t*.58+t*t*t,dx=6*a*t*.58+3*t*t*.42;t=Math.max(0,Math.min(1,t-(bx-x)/Math.max(.001,dx)));}return 3*(1-t)*t*t+t*t*t;}
  const mix=(a,b,t)=>a.map((v,i)=>v+(b[i]-v)*t);
  function evaluate(e,time){if(e.mode===5){const m=e.target,p=Math.max(0,Math.min(1,(now()-e.pressStart)/e.duration)),k=easeOut(p<.35?p/.35:(p-.35)/.65),from=p<.35?[pm([m.pressPower,m.pressPower,m.pressPower]),pm([m.pressPower,m.pressPower,m.pressPower],.25),pm([m.pressPower,m.pressPower,m.pressPower]),pm(m.colors[0].slice(0,3))]:m.colors,to=p<.35?m.colors:m.base;return {colors:from.map((v,i)=>mix(v,to[i],k)),glow:p<.35?m.glow:m.glow+(m.baseGlow-m.glow)*k,opacity:1};}if(e.mode!==4)return e.target;const t=ease(Math.max(0,Math.min(1,(time-e.start)/e.duration)));return {colors:e.from.colors.map((v,i)=>mix(v,e.target.colors[i],t)),glow:e.from.glow+(e.target.glow-e.from.glow)*t,opacity:e.from.opacity+(e.target.opacity-e.from.opacity)*t,backgroundWeight:(e.from.backgroundWeight||0)*(1-t)+(e.target.backgroundWeight||0)*t};}
  function reactionPulse(start,span,rate,power,color,pattern=false){
    return {start,duration:span/rate,rate,power,color,pattern,rgb:color.map(v=>Math.round(v*power)/255)};
  }
  function retimePulses(s,raw){
    for(const entry of s.keys){
      const {key}=entry,pulses=s.spatialPulses.get(key),tap=overlays.get(key);
      if(!pulses&&!tap&&entry.mode!==5)continue;
      const {power,rate}=reactionLevels(key);
      const retime=pulse=>{
        const ratio=pulse.rate/rate;
        pulse.start=raw-(raw-pulse.start)*ratio;
        pulse.duration*=ratio;pulse.rate=rate;pulse.power=power;
        pulse.rgb=pulse.color.map(v=>Math.round(v*power)/255);
      };
      if(pulses){for(const pulse of pulses)retime(pulse);entry.spatialOverlay=null;}
      if(tap)retime(tap);
      if(entry.mode===5){
        const next=material(key);
        if(next.mode===5){entry.pressStart=raw-(raw-entry.pressStart)*next.duration/entry.duration;entry.duration=next.duration;}
        else entry.mode=next.mode;
        entry.target=next;entry.signature=JSON.stringify(next);
      }
      const offset=entry.index*floatsPerKey;
      s.data.set(vertices(entry),offset);
      const range=s.dirtyRange;
      s.dirtyRange=range?[Math.min(range[0],offset),Math.max(range[1],offset+floatsPerKey)]:[offset,offset+floatsPerKey];
    }
  }
  function reactionAttributes(e){
    const hit=e.target.windows?null:e.spatialOverlay??overlays.get(e.key);
    if(!hit)return [0,0,0,e.radius,0,0,0,0];
    return [hit.amount??hit.start,hit.amount!==undefined?3:hit.pattern?2:1,hit.power,e.radius,...hit.rgb,hit.duration||0];
  }
  function combinedSpatialPulse(pulses,time){
    // A lone pulse runs on the GPU. Composite only while waves overlap on this key.
    let first=null,amount=0,power=0,red=0,green=0,blue=0;
    for(const pulse of pulses){
      const age=(time-pulse.start)/pulse.duration;
      if(age<=0||age>=1)continue;
      const peak=spatialPeak/spatialDuration,t=age<=peak?age/peak:(1-age)/(1-peak);
      const a=t*t*(3-2*t),keep=1-a;
      amount=a+amount*keep;
      power=pulse.power*a+power*keep;
      red=pulse.rgb[0]*a+red*keep;
      green=pulse.rgb[1]*a+green*keep;
      blue=pulse.rgb[2]*a+blue*keep;
      first=first===null?pulse:false;
    }
    if(first!==false)return first;
    return {amount,power:power/amount,rgb:[red/amount,green/amount,blue/amount]};
  }
  function writeSpatialPulse(s,e,hit){
    if(e.spatialOverlay===hit)return;
    e.spatialOverlay=hit;
    const attrs=reactionAttributes(e),offset=e.index*floatsPerKey;
    for(let i=0;i<verticesPerKey;i++)s.data.set(attrs,offset+i*stride+offsets.aReactive);
    const range=s.dirtyRange;
    s.dirtyRange=range?[Math.min(range[0],offset),Math.max(range[1],offset+floatsPerKey)]:[offset,offset+floatsPerKey];
  }
  function updateSpatialPulses(s,time,prune){
    let active=false;
    for(const [key,pulses] of s.spatialPulses){
      if(prune){
        for(let i=pulses.length-1;i>=0;i--)if(time>=pulses[i].start+pulses[i].duration)pulses.splice(i,1);
        if(!pulses.length)s.spatialPulses.delete(key);
      }
      const e=s.byKey.get(key);
      if(!e||e.target.windows)continue;
      if(prune?pulses.length>0:pulses.some(pulse=>time<pulse.start+pulse.duration))active=true;
      writeSpatialPulse(s,e,pulses.length===1?pulses[0]:combinedSpatialPulse(pulses,time));
    }
    return active;
  }
  function clearReactionPulses(){
    overlays.clear();
    for(const s of surfaces.values()){
      for(const key of s.spatialPulses.keys()){
        const e=s.byKey.get(key);
        if(e?.spatialOverlay)writeSpatialPulse(s,e,null);
      }
      s.spatialPulses.clear();
    }
  }
  function vertices(e){
    const m=e.target,from=m.windows?m.windowsFrom:e.mode<4?m.base:e.mode===5?m.base:e.from.colors,to=m.windows?m.windowsTo:m.colors,glowFrom=m.windows?m.glow:e.mode===5||e.mode<4?m.baseGlow:e.from.glow;
    const clock=m.windows?[m.period,m.direction,m.mode,m.power]:e.mode<4?[parseFloat(e.key.style.getPropertyValue(e.mode===3?'--durFast':'--dur')),-parseFloat(e.key.style.getPropertyValue('--delay')),e.mode,m.power]:[e.mode===5?e.pressStart:e.start,e.duration,e.mode,m.pressPower??m.power];
    const layer=m.windows?null:window.__lightingLayers?.forConfig(effectiveConfigForKey(e.key));
    const styles=[glowFrom,e.mode===5?1:e.mode<4?m.opacity:e.from.opacity,m.glow,m.opacity],margin=(3+12*Math.max(m.power,m.pressPower||0,m.backgroundPower||0,layer?.enabled?reactionLevels(e.key).power:0))*3;
    const data=e.vertexData||(e.vertexData=new Float32Array(floatsPerKey)),common=e.commonData||(e.commonData=new Float32Array(stride-3));
    common.set([e.x,e.y,e.w,e.h,...clock,...styles],0);let at=12;for(const color of from){common.set(color,at);at+=4;}for(const color of to){common.set(color,at);at+=4;}
    common.set(reactionAttributes(e),offsets.aReactive-offsets.aRect);
    common.set([m.backgroundPhase||0,m.backgroundCycles||0,m.backgroundPower||0,m.backgroundWeight||0],offsets.aBackground-offsets.aRect);
    const points=[-margin,-margin,e.w+margin,-margin,-margin,e.h+margin,e.w+margin,e.h+margin];
    for(let i=0;i<verticesPerKey;i++){const offset=i*stride;data[offset]=points[i*2];data[offset+1]=points[i*2+1];data[offset+2]=e.from.backgroundWeight||0;data.set(common,offset+3);}return data;
  }
  function stop(){cancelAnimationFrame(frame);frame=0;nextFrame=0;}
  function clearKeys(){for(const k of $$('.gpu-preview-key'))k.classList.remove('gpu-preview-key','gpu-reactive-key');for(const [key,old] of legendOpacity){if(old.value)key.style.setProperty('opacity',old.value,old.priority);else key.style.removeProperty('opacity');}legendOpacity.clear();visuals.clear();clearReactionPulses();}
  function legend(key,value){if(!legendOpacity.has(key))legendOpacity.set(key,{value:key.style.getPropertyValue('opacity'),priority:key.style.getPropertyPriority('opacity')});if(key.style.getPropertyValue('opacity')!==String(value))key.style.setProperty('opacity',String(value),'important');}
  function fallback(reason){failed=true;error=String(reason);stop();clearKeys();for(const s of surfaces.values())s.canvas.style.display='none';fallbackStyles();}
  function makeSurface(host){
    const canvas=document.createElement('canvas');canvas.className='gpu-preview-surface';canvas.setAttribute('aria-hidden','true');host.insertBefore(canvas,host.firstChild);
    const gl=canvas.getContext('webgl',{alpha:true,depth:false,stencil:false,antialias:false,premultipliedAlpha:true,preserveDrawingBuffer:false,powerPreference:'low-power'});
    if(!gl||gl.getParameter(gl.MAX_VERTEX_ATTRIBS)<fields.length){canvas.remove();throw Error('Graphics capability unavailable; original preview restored');}
    const instancing=gl.getParameter(gl.MAX_VERTEX_ATTRIBS)>fields.length?gl.getExtension('ANGLE_instanced_arrays'):null;
    function compile(type,text){const shader=gl.createShader(type);gl.shaderSource(shader,text);gl.compileShader(shader);if(!gl.getShaderParameter(shader,gl.COMPILE_STATUS))throw Error(gl.getShaderInfoLog(shader));return shader;}
    const program=gl.createProgram();gl.attachShader(program,compile(gl.VERTEX_SHADER,instancing?'#define INSTANCED_PASSES\n'+vertex:vertex));gl.attachShader(program,compile(gl.FRAGMENT_SHADER,fragment));gl.linkProgram(program);if(!gl.getProgramParameter(program,gl.LINK_STATUS))throw Error(gl.getProgramInfoLog(program));
    gl.useProgram(program);const buffer=gl.createBuffer();gl.bindBuffer(gl.ARRAY_BUFFER,buffer);
    for(const [name,count] of fields){const loc=gl.getAttribLocation(program,name);gl.enableVertexAttribArray(loc);gl.vertexAttribPointer(loc,count,gl.FLOAT,false,stride*4,offsets[name]*4);}
    gl.enable(gl.BLEND);gl.blendFunc(gl.ONE,gl.ONE_MINUS_SRC_ALPHA);gl.clearColor(0,0,0,0);
    const s={host,canvas,gl,program,buffer,idleFill:gl.getUniformLocation(program,'uIdleFill'),idleBorder:gl.getUniformLocation(program,'uIdleBorder'),idleInner:gl.getUniformLocation(program,'uIdleInner'),size:gl.getUniformLocation(program,'uSize'),time:gl.getUniformLocation(program,'uTime'),rawTime:gl.getUniformLocation(program,'uRawTime'),aa:gl.getUniformLocation(program,'uAA'),pass:gl.getUniformLocation(program,'uPass'),brightness:gl.getUniformLocation(program,'uMasterBrightness'),windowsBounds:gl.getUniformLocation(program,'uWindowsBounds'),overlayEnabled:gl.getUniformLocation(program,'uOverlayEnabled'),keys:[],byKey:new Map(),count:0};
    s.instancing=instancing;
    s.indexBuffer=gl.createBuffer();
    s.indexedKeys=0;
    if(instancing){
      s.passAttribute=gl.getAttribLocation(program,'aPass');
      s.passBuffer=gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER,s.passBuffer);
      gl.bufferData(gl.ARRAY_BUFFER,new Float32Array([0,1]),gl.STATIC_DRAW);
      gl.enableVertexAttribArray(s.passAttribute);
      gl.vertexAttribPointer(s.passAttribute,1,gl.FLOAT,false,0,0);
      instancing.vertexAttribDivisorANGLE(s.passAttribute,1);
    }
    s.spatialPulses=new Map();
    previewUniforms(s);
    gl.uniform1f(s.overlayEnabled,1);
    gl.uniform1f(gl.getUniformLocation(program,'uWindowsMirrorX'),host.id==='keyboard'?1:0);
    canvas.addEventListener('webglcontextlost',event=>{event.preventDefault();fallback('Graphics context lost; original preview restored')});surfaces.set(host.id,s);return s;
  }
  function prepareKeyIndices(s,keyCount){
    if(keyCount<=s.indexedKeys)return;
    const pattern=[0,1,2,2,1,3],indices=new Uint16Array(keyCount*indicesPerKey);
    for(let key=0;key<keyCount;key++){
      const first=key*verticesPerKey,offset=key*indicesPerKey;
      for(let i=0;i<indicesPerKey;i++)indices[offset+i]=first+pattern[i];
    }
    const gl=s.gl;
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER,s.indexBuffer);
    gl.bufferData(gl.ELEMENT_ARRAY_BUFFER,indices,gl.STATIC_DRAW);
    s.indexedKeys=keyCount;
  }
  function samePreviewColors(left,right){
    if(left===right)return true;
    if(left.length!==right.length)return false;
    for(let i=0;i<left.length;i++){
      const a=left[i],b=right[i];
      if(a[0]!==b[0]||a[1]!==b[1]||a[2]!==b[2]||a[3]!==b[3])return false;
    }
    return true;
  }
  function refresh(resetTime=false){
    if(document.hidden){if(resetTime)settleProfileTimes();return;}
    const changedSources=changedPreviewSources();
    stop();const previous=new Map(),time=now();for(const s of surfaces.values())for(const e of s.keys)previous.set(e.key,{effect:e.effect,material:evaluate(e,surfaceClock(s,time)),entry:e});
    if(!visible())clearKeys();else for(const key of $$('.gpu-preview-key'))if(!eligible(key))key.classList.remove('gpu-preview-key','gpu-reactive-key');if(resetTime)settleProfileTimes();
    for(const s of surfaces.values()){s.count=0;s.keys=[];s.byKey.clear();s.canvas.style.display='none';}
    if(!visible()){fallbackStyles(undefined,null,changedSources);return;}
    if(resetTime){visuals.clear();clearReactionPulses();}
    try{for(const id of ['keyboard','numpad']){
      if(id==='keyboard'?!state.kd:!state.num)continue;
      const host=$('#'+id),keys=[...host.querySelectorAll('.key')].filter(eligible);if(!keys.length)continue;
      const s=surfaces.get(id)||makeSurface(host);s.canvas.style.display='block';
      const r=s.canvas.getBoundingClientRect(),w=s.canvas.clientWidth,h=s.canvas.clientHeight;if(!w||!h||!r.width)continue;
      const scale=r.width/w,dpr=devicePixelRatio||1,pixelWidth=Math.max(1,Math.round(r.width*dpr)),pixelHeight=Math.max(1,Math.round(r.height*dpr));
      if(s.canvas.width!==pixelWidth||s.canvas.height!==pixelHeight){s.canvas.width=pixelWidth;s.canvas.height=pixelHeight;drawingBufferAllocations++;}
      s.gl.viewport(0,0,s.canvas.width,s.canvas.height);s.gl.uniform2f(s.size,w,h);s.gl.uniform1f(s.aa,.5/(scale*dpr));
      const layoutStamp=[r.left,r.top,r.width,r.height,w,h,dpr,state.kd,state.num].join('|');
      if(s.layoutStamp!==layoutStamp||keys.some(k=>!s.geometry?.has(k))){s.geometry=new Map();for(const key of host.querySelectorAll('.key')){let rect=key.getBoundingClientRect();if(key.classList.contains('reactive-hit')||key.classList.contains('layer-reactive-hit')){const transform=getComputedStyle(key).transform;if(transform!=='none'){const matrix=new DOMMatrixReadOnly(transform),width=rect.width/Math.abs(matrix.a),height=rect.height/Math.abs(matrix.d);rect={left:rect.left+(rect.width-width)/2,top:rect.top+(rect.height-height)/2,width,height};}}s.geometry.set(key,rect);geometryReads++;}s.layoutStamp=layoutStamp;}
      const centers=keys.map(key=>{const k=s.geometry.get(key);return [(k.left-r.left+k.width*.5)/scale,(k.top-r.top+k.height*.5)/scale];});
      const xs=centers.map(v=>v[0]),ys=centers.map(v=>v[1]),minX=Math.min(...xs),minY=Math.min(...ys);
      s.gl.uniform4f(s.windowsBounds,minX,minY,Math.max(.001,Math.max(...xs)-minX),Math.max(.001,Math.max(...ys)-minY));
      prepareKeyIndices(s,keys.length);
      const length=keys.length*floatsPerKey;
      const upload=s.data?.length===length?s.data:new Float32Array(length);
      for(const key of keys){
        const rawColors=fallbackMaterials.get(key);if(rawColors)replayColors(key,rawColors,1);
        const cfg=effectiveConfigForKey(key),kr=s.geometry.get(key),m=material(key),effect=m.windows?'Windows:'+m.effect:cfg.effect;
        const old=changedSources.has(key.dataset.device)?null:previous.get(key),from=old&&old.effect===effect?old.material:m;
        const changed=!samePreviewColors(from.colors,m.colors)||from.glow!==m.glow||from.opacity!==m.opacity;
        const e={key,uid:key.dataset.uid,effect,x:(kr.left-r.left)/scale,y:(kr.top-r.top)/scale,w:kr.width/scale,h:kr.height/scale,radius:key.classList.contains('volume-wheel')?Math.min(kr.width,kr.height)/scale*.5:4,target:m,from,mode:m.mode===6&&changed&&m.duration>0?4:m.mode,start:surfaceClock(s),pressStart:time,duration:m.duration,index:s.keys.length,signature:JSON.stringify(m)};
        if(!resetTime&&old&&old.entry.signature===e.signature){e.from=old.entry.from;e.mode=old.entry.mode;e.start=old.entry.start;e.pressStart=old.entry.pressStart;e.duration=old.entry.duration;}
        s.keys.push(e);s.byKey.set(key,e);upload.set(vertices(e),e.index*floatsPerKey);key.classList.add('gpu-preview-key');key.classList.toggle('gpu-reactive-key',!m.windows&&cfg.effect==='Интерактивный');legend(key,m.opacity);
      }
      s.gl.bindBuffer(s.gl.ARRAY_BUFFER,s.buffer);s.data=upload;s.dirtyRange=null;if(s.bufferBytes===upload.byteLength)s.gl.bufferSubData(s.gl.ARRAY_BUFFER,0,upload);else{s.gl.bufferData(s.gl.ARRAY_BUFFER,upload,s.gl.DYNAMIC_DRAW);s.bufferBytes=upload.byteLength;}s.count=s.keys.length*indicesPerKey;
    }fallbackStyles(undefined,null,changedSources);draw();needsDraw=false;if(frozen===null&&animated())schedule();}catch(e){fallback(e);}
  }
  function updateTargets(keys,restarts=new Set()){
    if(!visible())return;const time=now(),dirty=new Map();let changed=false;
    for(const s of surfaces.values())for(const key of keys){const e=s.byKey.get(key);if(!e||e.mode<4||e.target.windows)continue;if(e.mode===5&&!key.classList.contains('reactive-hit')&&time<e.pressStart+e.duration)continue;const m=material(key),signature=JSON.stringify(m);if(signature===e.signature&&!restarts.has(key))continue;
      const local=surfaceClock(s,time),from=evaluate(e,local);e.from=from;e.target=m;e.signature=signature;e.mode=m.duration>0&&m.mode===6?4:m.mode;e.start=local;e.pressStart=time;e.duration=m.duration;
      const offset=e.index*floatsPerKey;s.data.set(vertices(e),offset);const range=dirty.get(s)||[offset,offset+floatsPerKey];range[0]=Math.min(range[0],offset);range[1]=Math.max(range[1],offset+floatsPerKey);dirty.set(s,range);legend(key,m.opacity);changed=true;
    }
    for(const [s,range] of dirty){if(s.dirtyRange){range[0]=Math.min(range[0],s.dirtyRange[0]);range[1]=Math.max(range[1],s.dirtyRange[1]);}s.dirtyRange=range;}
    if(changed){needsDraw=true;if(frozen===null)schedule();else draw();}
  }
  const observer=new MutationObserver(records=>{
    if(document.hidden)return;
    const keys=new Set(),restarts=new Set();
    for(const r of records)if(r.target.classList?.contains('key')){
      keys.add(r.target);
      if(r.attributeName==='class'&&r.target.classList.contains('reactive-hit')&&!(r.oldValue||'').split(' ').includes('reactive-hit'))restarts.add(r.target);
    }
    if(keys.size){
      fallbackStyles(keys,restarts);
      // These synchronous style writes are already reflected in this pass.
      // Keep later opacity changes, which can start a CSS transition.
      observer.takeRecords();
      updateTargets(keys,restarts);
    }
  });
  for(const id of ['keyboard','numpad'])observer.observe($('#'+id),{subtree:true,attributes:true,attributeOldValue:true,attributeFilter:['class','style']});
  function surfaceAnimated(s,time,raw){
    for(const e of s.keys){
      if(e.target.windows){
        const effect=e.target.effect;
        if(e.target.known&&(effect===1||effect===2||effect===4||effect===5))return true;
        continue;
      }
      if(e.target.backgroundCycles||e.mode<4||e.mode===4&&time<e.start+e.duration||e.mode===5&&raw<e.pressStart+e.duration)return true;
      const overlay=overlays.get(e.key);
      if(overlay&&raw<overlay.start+overlay.duration)return true;
    }
    return false;
  }
  function animated(){for(const s of surfaces.values())if(s.count&&s.animating)return true;return false;}
  function upload(s){if(!s.dirtyRange)return;const r=s.dirtyRange;s.gl.bindBuffer(s.gl.ARRAY_BUFFER,s.buffer);s.gl.bufferSubData(s.gl.ARRAY_BUFFER,r[0]*4,s.data.subarray(r[0],r[1]));s.dirtyRange=null;}
  function drawBody(s,first,count){
    const gl=s.gl;
    if(s.instancing){
      gl.disableVertexAttribArray(s.passAttribute);
      gl.vertexAttrib1f(s.passAttribute,1);
    }else gl.uniform1f(s.pass,1);
    gl.drawElements(gl.TRIANGLES,count,gl.UNSIGNED_SHORT,first*Uint16Array.BYTES_PER_ELEMENT);
    if(s.instancing)gl.enableVertexAttribArray(s.passAttribute);
  }
  function draw(seconds=now(),force=true){
    if(force&&!visible())return;
    let changed=false;
    for(const s of surfaces.values())if(s.count){
      if(!force&&!s.dirtyRange&&!s.animating&&!s.spatialPulses.size)continue;
      const target=s.host.id==='keyboard'?'KD':'NUM',windows=windowsInfo(target);
      const local=clock(target,seconds,windows),spatial=updateSpatialPulses(s,seconds,frozen===null);
      const active=spatial||surfaceAnimated(s,local,seconds);
      if(!force&&!s.dirtyRange&&!s.animating&&!active)continue;
      upload(s);
      const gl=s.gl,brightness=windows?.power??masterBrightness(target);
      gl.clear(gl.COLOR_BUFFER_BIT);
      gl.uniform1f(s.time,local);gl.uniform1f(s.rawTime,seconds);
      if(s.lastBrightness!==brightness){
        gl.uniform1f(s.brightness,brightness);
        s.lastBrightness=brightness;
      }
      if(s.instancing)s.instancing.drawElementsInstancedANGLE(gl.TRIANGLES,s.count,gl.UNSIGNED_SHORT,0,2);
      else{
        gl.uniform1f(s.pass,0);gl.drawElements(gl.TRIANGLES,s.count,gl.UNSIGNED_SHORT,0);
        gl.uniform1f(s.pass,1);gl.drawElements(gl.TRIANGLES,s.count,gl.UNSIGNED_SHORT,0);
      }
      s.animating=active;draws++;changed=true;
    }
    if(changed)presentedFrames++;
  }
  function schedule(){if(!frame&&visible()&&frozen===null)frame=requestAnimationFrame(tick);}
  function tick(time){frame=0;if(!visible()||frozen!==null)return;const interval=1000/previewFramesPerSecond;if(time+.5>=nextFrame){if(time>nextFrame+interval)nextFrame=time;nextFrame+=interval;const before=presentedFrames;draw(now(),false);if(presentedFrames>before)animationFrames++;needsDraw=false;}if(needsDraw||animated())frame=requestAnimationFrame(tick);}
  const originalApply=applyLighting;
  applyLighting=function(){
    // The shell reapplies the current profile on visibilitychange. Keep its
    // animation clocks current without rebuilding 106 hidden key elements.
    if(document.hidden){window.__appPerformance?.reset();settleProfileTimes();return;}
    originalApply();refresh(true);
  };
  const originalNavigate=navigate;navigate=function(view){const before=state.view;const result=originalNavigate(view);if(before==='home'&&state.view!=='home')refresh();return result;};
  let resizeFrame=0;
  addEventListener('resize',()=>{
    if(document.hidden||resizeFrame)return;
    resizeFrame=requestAnimationFrame(()=>{
      resizeFrame=0;
      if(document.hidden)return;
      windowsLayouts.clear();
      for(const surface of surfaces.values())surface.layoutStamp=null;
      refresh();
    });
  },{passive:true});
  document.addEventListener('visibilitychange',()=>{
    document.documentElement.toggleAttribute('data-rgb-hidden',document.hidden);
    if(!document.hidden)return;
    if(resizeFrame){cancelAnimationFrame(resizeFrame);resizeFrame=0;}
    stop();visuals.clear();clearReactionPulses();
  });
  window.__gpuPreview={
    clock(device){return clock(device);},speedFactor,
    refreshWindows(){
      settleProfileTimes();windowsCache.clear();
      if(document.hidden){windowsLayouts.clear();return;}
      for(const [host,layout] of windowsLayouts)if(host.clientWidth!==layout.width||host.clientHeight!==layout.height||host.querySelectorAll('.key').length!==layout.count)windowsLayouts.delete(host);
      refresh();
    },
    windowsChanged(){this.refreshWindows();},
    mastersChanged(){
      const raw=now();settleProfileTimes(raw);window.__appPerformance?.mastersChanged();
      if(document.hidden)return;
      window.__starsScatterMastersChanged?.();window.__lightingLayers?.mastersChanged?.();
      for(const s of surfaces.values())retimePulses(s,raw);
      if([...surfaces.values()].some(s=>s.keys.some(e=>e.target.backgroundPower))){refresh();return;}
      fallbackStyles();draw(raw,true);needsDraw=false;if(frozen===null&&animated())schedule();
    },
    profileChanging(){settleProfileTimes();for(const key of $$('#keyboard .key.reactive-hit,#keyboard .key.layer-reactive-hit,#numpad .key.reactive-hit,#numpad .key.layer-reactive-hit')){key.classList.remove('reactive-hit','layer-reactive-hit');key.removeAttribute('data-master-fallback-reactive');}clearReactionPulses();},
    fallbackBrightness(key){return fallbackKey(key)?masterBrightness(key.dataset.device):1;},
    discardLayerPulses(){clearReactionPulses();},
    setEnabled(value){enabled=!!value;refresh();return this.status();},setCoverage(value){coverage=value==='previous'?'previous':'all';refresh();return this.status();},
    freeze(seconds){stop();frozen=seconds;refresh();draw(seconds);},resume(){frozen=null;refresh(true);},
    flush(){updateTargets(new Set($$('#keyboard .key,#numpad .key')));},
    canRender(effect){return visible()&&coverage==='all'&&[...surfaces.values()].some(s=>s.keys.some(e=>e.effect===effect));},
    hitOverlay(uid,color,brightness,mode='tap',eventHue=0){
      if(!visible()||!rgbPreviewDeviceEnabled(uid?.split(':')[0])||coverage!=='all'||windowsInfo(uid?.split(':')[0]))return false;
      for(const s of surfaces.values()){
        const e=s.keys.find(e=>e.uid===uid);if(!e)continue;
        const update=(target,value)=>{
          overlays.set(target.key,value);const offset=target.index*floatsPerKey;s.data.set(vertices(target),offset);
          const range=[offset,offset+floatsPerKey];if(s.dirtyRange){range[0]=Math.min(range[0],s.dirtyRange[0]);range[1]=Math.max(range[1],s.dirtyRange[1]);}s.dirtyRange=range;
        };
        if(mode==='tap'){
          const {power,rate}=reactionLevels(e.key);
          if(power===0)return true;
          update(e,reactionPulse(now(),.72,rate,power,rgbParts(color)));
        }else if(mode==='cross'||mode==='ripple'||window.__lightingLayers?.isPreviewMode(mode)){
          const layers=window.__lightingLayers;if(!layers)return false;
          const joined=layers.joinedPoints();
          const kd=s.host.id==='keyboard',pitch=joined||kd?1:s.keys.map(k=>k.w).sort((a,b)=>a-b)[Math.floor(s.keys.length/2)]+5;
          const point=key=>joined?joined.get(key.key):kd?layers.point(key.uid):layers.point(key.uid,[(key.x+key.w/2)*190/pitch,(key.y+key.h/2)*190/pitch]);
          const from=point(e),start=now(),spectrum=hsvToRgb(eventHue,.94,1);
          for(const surface of joined?surfaces.values():[s])for(const target of surface.keys){
            const layer=layers.layerAt(target.key),{power,rate}=reactionLevels(target.key);
            if(!rgbPreviewDeviceEnabled(target.key.dataset.device)||!layer.enabled||power===0||(layer.mode||'tap')!==mode)continue;
            const delay=layers.delay(from,point(target),mode);if(delay===null)continue;
            const rgb=layer.allColors?[spectrum.r,spectrum.g,spectrum.b]:rgbParts(layer.color);
            const pulse=reactionPulse(start+delay/(1000*rate),layers.pulseDuration(mode)/1000,rate,power,rgb,true);
            const pending=surface.spatialPulses.get(target.key);
            if(pending)pending.push(pulse);
            else surface.spatialPulses.set(target.key,[pulse]);
          }
        }else return false;
        needsDraw=true;if(frozen===null)schedule();else draw();return true;
      }return false;
    },
    setVisuals(effect,updates,resetFlags=false,devices=null){if(!this.canRender(effect))return false;const changes=new Set(),map=new Map(updates.map(v=>[v.key,v]));for(const s of surfaces.values())for(const e of s.keys)if(e.effect===effect&&(!devices||devices.has(e.key.dataset.device))){const update=map.get(e.key);if(!update&&!resetFlags)continue;const old=visuals.get(e.key)||{},value={...old};if(resetFlags||update&&'flag' in update)value.flag=update?.flag||null;if(update?.color){const power=effectForegroundPower(e.uid,effectiveConfigForKey(e.key));value.rgb=rgbParts(update.color).map(v=>Math.round(v*power)/255);}if(value.flag===old.flag&&(value.rgb===old.rgb||value.rgb&&old.rgb&&value.rgb.every((v,i)=>v===old.rgb[i])))continue;visuals.set(e.key,value);changes.add(e.key);}updateTargets(changes);return true;},
    inspect(uid){for(const s of surfaces.values()){const e=s.keys.find(e=>e.uid===uid);if(e){const pulses=s.spatialPulses.get(e.key),tap=overlays.get(e.key);return {effect:e.effect,mode:e.mode,start:e.mode===5?e.pressStart:e.start,duration:e.duration,width:e.w,height:e.h,flag:visuals.get(e.key)?.flag||null,overlay:pulses?.at(-1)||tap||null,overlays:pulses?.slice()??(tap?[tap]:[])};}}return null;},
    status(){const effects={};for(const s of surfaces.values())for(const e of s.keys)effects[e.effect]=(effects[e.effect]||0)+1;return {enabled,available:!failed,error,running:!!frame,draws,presentedFrames,animationFrames,keyCount:[...surfaces.values()].reduce((n,s)=>n+s.keys.length,0),surfaces:surfaces.size,coverage,effects,geometryReads,drawingBufferAllocations,previewFramesPerSecond};},
    read(uid,seconds,withOverlay=true){this.flush();for(const s of surfaces.values()){const e=s.keys.find(e=>e.uid===uid);if(!e)continue;updateSpatialPulses(s,seconds,false);upload(s);const gl=s.gl;gl.clear(gl.COLOR_BUFFER_BIT);gl.uniform1f(s.time,seconds);gl.uniform1f(s.rawTime,seconds);gl.uniform1f(s.overlayEnabled,withOverlay?1:0);drawBody(s,e.index*indicesPerKey,indicesPerKey);const sx=s.canvas.width/s.canvas.clientWidth,sy=s.canvas.height/s.canvas.clientHeight,rgba=new Uint8Array(4),hit=withOverlay?overlays.get(e.key):null,overlayActive=hit&&seconds>=hit.start&&seconds<hit.start+hit.duration,scale=overlayActive?.95+.05*easeOut((seconds-hit.start)/hit.duration):e.mode===5?.95+.05*easeOut(Math.max(0,Math.min(1,(seconds-e.pressStart)/e.duration))):1;gl.readPixels(Math.max(0,Math.floor((e.x+e.w*.5*(1-scale)+.5*scale)*sx)),Math.max(0,Math.floor(s.canvas.height-(e.y+e.h/2)*sy)),1,1,gl.RGBA,gl.UNSIGNED_BYTE,rgba);gl.uniform1f(s.overlayEnabled,1);draw();return [...rgba];}return null;}
  };
  const style=document.createElement('style');style.id='gpuPreviewStyles';style.textContent=`#keyboard,#numpad{position:relative;isolation:isolate}.gpu-preview-surface{position:absolute;left:0;top:0;width:100%;height:100%;z-index:0;pointer-events:none}#keyboard .key.gpu-preview-key,#numpad .key.gpu-preview-key{background:transparent!important;border-color:transparent!important;box-shadow:none!important;animation:none!important;transition:opacity .14s ease!important}#keyboard .key.gpu-preview-key.fx-stars,#numpad .key.gpu-preview-key.fx-stars,#keyboard.fx-stars .gpu-preview-key,#numpad.fx-stars .gpu-preview-key{transition:opacity .38s ease!important}#keyboard .key.gpu-preview-key.fx-snake,#numpad .key.gpu-preview-key.fx-snake,#keyboard.fx-snake .gpu-preview-key,#numpad.fx-snake .gpu-preview-key{transition:opacity .18s ease!important}@keyframes medvedGpuTransform{from{transform:scale(.95)}to{transform:scale(1)}}#keyboard .key.gpu-preview-key.gpu-reactive-key.reactive-hit:not(.layer-reactive-hit),#numpad .key.gpu-preview-key.gpu-reactive-key.reactive-hit:not(.layer-reactive-hit){animation:medvedGpuTransform .72s ease-out 1!important}`;
  style.textContent+='#keyboard .key[data-master-fallback-reactive],#numpad .key[data-master-fallback-reactive]{animation:medvedHit .72s ease-out 1!important}';
  style.textContent+=':is(#keyboard,#numpad) .key.reactive-hit[data-muted-press]:not(.layer-reactive-hit){animation:none!important}';
  const backgroundKey=':is(#keyboard,#numpad):not(.lighting-off) .key:not(.gpu-preview-key):not(.windows-preview-fallback)';
  style.textContent+=`
    @property --spectrum-seconds{syntax:'<number>';inherits:true;initial-value:0}
    @keyframes medvedSpectrumClock{from{--spectrum-seconds:0}to{--spectrum-seconds:86400}}
    :root:not([data-rgb-hidden]) :is(#keyboard,#numpad):not(.lighting-off):has(.key[data-moving-background]:not(.gpu-preview-key):not(.windows-preview-fallback)){
      animation:medvedSpectrumClock 86400s linear infinite
    }`;
  style.textContent+=`${backgroundKey}[data-effect-background="frame"]{animation:none!important;opacity:1!important;border-color:var(--effect-bg-border)!important;background:var(--effect-bg-fill)!important;box-shadow:var(--effect-bg-shadow)!important}
    ${backgroundKey}[data-effect-background="pulse"]{animation-name:medvedBackgroundPulse!important}
    @keyframes medvedBackgroundPulse{0%,100%{border-color:var(--effect-bg-border);background:var(--effect-bg-fill);box-shadow:var(--effect-bg-shadow)}50%{border-color:var(--effect-pulse-border);background:var(--effect-pulse-fill);box-shadow:var(--effect-pulse-shadow)}}`;
  style.textContent+=`@keyframes medvedHit{
    0%{border-color:var(--pressWhite);background:var(--pressWhiteFill);box-shadow:0 0 var(--pressGlow) var(--pressColor),inset 0 0 0 1px var(--pressWhite);transform:scale(.95)}
    35%{border-color:var(--pressColor);background:var(--pressA12);box-shadow:0 0 var(--pressGlow) var(--pressA55),inset 0 0 0 1px var(--pressA82)}
    100%{border-color:var(--keyA55);background:var(--keyA12);box-shadow:inset 0 0 0 1px var(--keyA55),0 0 calc(var(--glow)*.35) var(--keyA28);transform:scale(1)}}`;
  const windowsRule='#keyboard .key.windows-preview-fallback,#numpad .key.windows-preview-fallback';
  const windowsPseudo=windowsRule.split(',').map(v=>v+'::before').join(',');
  const light=(main,fill,inner,shadow)=>`border-color:${main};background:${fill};box-shadow:inset 0 0 0 1px ${inner},0 0 12px ${shadow}`;
  const primary=light('var(--windows-primary)','var(--windows-primary-fill)','var(--windows-primary-inner)','var(--windows-primary-shadow)');
  const secondary=light('var(--windows-secondary)','var(--windows-secondary-fill)','var(--windows-secondary-inner)','var(--windows-secondary-shadow)');
  const off=light('rgba(0,0,0,1)','rgba(0,0,0,.12)','rgba(0,0,0,.82)','rgba(0,0,0,0)');
  const rainbow=[[255,0,0],[255,255,0],[0,255,0],[0,255,255],[0,0,255],[255,0,255],[255,0,0]];
  style.textContent+=`${windowsRule}{isolation:isolate;border-color:transparent!important;background:transparent!important;box-shadow:none!important;opacity:1!important;transform:none!important;animation:none!important;transition:none!important}
    ${windowsPseudo}{content:"";position:absolute;inset:-1px;border:1px solid transparent;border-radius:inherit;z-index:-1;pointer-events:none;${primary};animation:none}
    ${windowsRule.split(',').map(v=>v+'[data-windows-effect="1"]::before').join(',')}{animation:windowsPreviewBreathing var(--windows-period) ease-in-out infinite!important}
    ${windowsRule.split(',').map(v=>v+'[data-windows-effect="2"]::before').join(',')}{animation:windowsPreviewRainbow var(--windows-period) linear infinite var(--windows-direction)!important}
    ${windowsRule.split(',').map(v=>v+'[data-windows-effect="4"]::before,'+v+'[data-windows-effect="5"]::before').join(',')}{animation:windowsPreviewWave var(--windows-period) ease-in-out var(--windows-delay) infinite var(--windows-direction)!important}
    ${windowsRule.split(',').map(v=>v+'[data-windows-effect="6"]::before').join(',')}{${light('var(--windows-gradient)','var(--windows-gradient-fill)','var(--windows-gradient-inner)','var(--windows-gradient-shadow)')}}
    @keyframes windowsPreviewBreathing{0%,100%{${off}}50%{${primary}}}
    @keyframes windowsPreviewWave{0%,100%{${primary}}50%{${secondary}}}
    @keyframes windowsPreviewRainbow{${rainbow.map((c,i)=>{const rgb=c.map(v=>`calc(${v} * var(--windows-power))`).join(',');return (i*100/6)+'%{'+light('rgb('+rgb+')','rgba('+rgb+',.12)','rgba('+rgb+',.82)','rgba('+rgb+',.55)')+'}';}).join('')}}`;
  document.head.appendChild(style);refresh(true);
})();
