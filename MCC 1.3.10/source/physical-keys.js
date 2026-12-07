// The native host supplies physical codes only; these events never enter macro recording.
(() => {
  'use strict';
  const kd=[
    'Escape','F1','F2','F3','F4','F5','F6','F7','F8','F9','F10','F11','F12',
    'Backquote','Digit1','Digit2','Digit3','Digit4','Digit5','Digit6','Digit7','Digit8','Digit9','Digit0','Minus','Equal','Backspace','Insert','Home','PageUp',
    'Tab','KeyQ','KeyW','KeyE','KeyR','KeyT','KeyY','KeyU','KeyI','KeyO','KeyP','BracketLeft','BracketRight','Backslash','Delete','End','PageDown',
    'CapsLock','KeyA','KeyS','KeyD','KeyF','KeyG','KeyH','KeyJ','KeyK','KeyL','Semicolon','Quote','Enter',
    'ShiftLeft','KeyZ','KeyX','KeyC','KeyV','KeyB','KeyN','KeyM','Comma','Period','Slash','ShiftRight','ArrowUp',
    'ControlLeft','MetaLeft','AltLeft','Space','AltRight','Fn','ContextMenu','ControlRight','ArrowLeft','ArrowDown','ArrowRight',
    'PrintScreen'
  ];
  const num=['MediaPlayPause','MediaTrackPrevious','MediaTrackNext','AudioVolumeMute','NumLock','NumpadDivide','NumpadMultiply','NumpadSubtract','Numpad7','Numpad8','Numpad9','NumpadAdd','Numpad4','Numpad5','Numpad6','Numpad1','Numpad2','Numpad3','NumpadEnter','Numpad0','NumpadDecimal'];
  const map=new Map();
  for(const [target,codes] of [['KD',kd],['NUM',num]])codes.forEach((code,index)=>map.set(target+':'+code,target+':'+index));
  const lockKeys=[
    ['caps','KD:CapsLock'],['win','KD:MetaLeft'],['fn','KD:Fn'],
    ['insert','KD:Insert'],['num','NUM:NumLock']
  ];
  let windowsLocks={caps:null,num:null}, keyboardLocks={}, publishedLocks=Object.freeze({...windowsLocks});
  let focusedLockSample=-Infinity;
  const root=document.documentElement;
  function publishLocks(){
    const caps=keyboardLocks.caps??windowsLocks.caps, num=windowsLocks.num;
    const states={...keyboardLocks,caps,num};
    for(const [name] of lockKeys){
      const attribute='data-medved-'+name+'-lock', value=states[name];
      if(typeof value!=='boolean'){root.removeAttribute(attribute);continue;}
      const next=value?'on':'off';
      if(root.getAttribute(attribute)!==next)root.setAttribute(attribute,next);
    }
    if(publishedLocks.caps===caps&&publishedLocks.num===num)return;
    publishedLocks=Object.freeze({caps,num});
    window.dispatchEvent(new CustomEvent('medved-key-locks',{detail:publishedLocks}));
  }
  Object.defineProperty(window,'__medvedKeyLocks',{get:()=>publishedLocks});
  window.addEventListener('medved-kd-locks',event=>{
    keyboardLocks=event.detail||{};
    publishLocks();
  });
  function sampleFocusedLocks(event){
    if(!event.isTrusted||(event.code!=='CapsLock'&&event.code!=='NumLock'))return;
    focusedLockSample=performance.now();
    windowsLocks={caps:event.getModifierState('CapsLock'),num:event.getModifierState('NumLock')};
    publishLocks();
  }
  document.addEventListener('keydown',sampleFocusedLocks,true);
  document.addEventListener('keyup',sampleFocusedLocks,true);
  const held=new Map(),releaseTimers=new Map(),hitTimers=new Map();
  const elements=uid=>Array.from(document.querySelectorAll('[data-uid="'+uid+'"]'));
  function clearUid(uid){
    held.delete(uid);clearTimeout(releaseTimers.get(uid));releaseTimers.delete(uid);
    for(const key of elements(uid))key.classList.remove('physical-pressed');
  }
  function clearTarget(target){
    for(const uid of new Set([...held.keys(),...releaseTimers.keys(),...hitTimers.keys()])){
      if(target&& !uid.startsWith(target+':'))continue;
      clearUid(uid);hitTimers.get(uid)?.();hitTimers.delete(uid);
      for(const key of elements(uid))key.classList.remove('reactive-hit');
    }
  }
  function eventKey(event){
    if(!event||typeof event.down!=='boolean')return false;
    const uid=map.get(event.target+':'+event.code);if(!uid)return false;
    if(!event.down){
      if(!held.has(uid))return true;
      const remaining=Math.max(0,85-(performance.now()-held.get(uid)));
      held.delete(uid);clearTimeout(releaseTimers.get(uid));
      if(remaining)releaseTimers.set(uid,setTimeout(()=>clearUid(uid),remaining));else clearUid(uid);
      return true;
    }
    if((event.target==='KD'&&!state.kd)||(event.target==='NUM'&&!state.num))return false;
    if(held.has(uid))return true;
    clearTimeout(releaseTimers.get(uid));releaseTimers.delete(uid);held.set(uid,performance.now());
    for(const key of elements(uid))key.classList.add('physical-pressed');
    if(rgbPreviewDeviceEnabled(event.target)&&!window.__windowsPreview?.forDevice(event.target)?.active){
      const key=document.querySelector((event.target==='KD'?'#keyboard':'#numpad')+' [data-uid="'+uid+'"]');
      if(key&&(effectiveConfigForKey(key).effect==='Интерактивный'||window.__lightingLayers?.enabledForKey(key))){
        window.__prepareInteractiveSpectrum?.(key);
        hitTimers.get(uid)?.();key.classList.remove('reactive-hit');void key.offsetWidth;key.classList.add('reactive-hit');
        hitTimers.set(uid,window.__medvedRgbTiming.finishHit(key,()=>{key.classList.remove('reactive-hit');hitTimers.delete(uid)}));
      }
    }
    return true;
  }
  window.__nativeKeyBatch=(events,reset=false,locks=-1)=>{
    if(reset)clearTarget();
    if(!Array.isArray(events)||events.length>4096)return false;
    // A focused WebView input event owns the immediate modifier state.
    if(Number.isInteger(locks)&&locks>=0&&locks<=3&&performance.now()-focusedLockSample>250){
      windowsLocks={caps:!!(locks&1),num:!!(locks&2)};
      publishLocks();
    }
    for(const event of events)eventKey(event);return true;
  };
  const originalPresence=window.__nativePresence;
  window.__nativePresence=snapshot=>{
    originalPresence(snapshot);
    if(!state.kd){clearTarget('KD');keyboardLocks={};publishLocks();}
    if(!state.num)clearTarget('NUM');
  };
  const style=document.createElement('style');style.id='physicalKeyboardStyles';
  // Outline does not alter RGB colors or the white legends, including incoming LampArray frames.
  const lockSelector=(name,code,value='')=>`:root[data-medved-${name}-lock${value}] .key[data-uid="${map.get(code)}"]::after`;
  const knownLocks=lockKeys.map(([name,code])=>lockSelector(name,code)).join(',');
  const activeLocks=lockKeys.map(([name,code])=>lockSelector(name,code,'="on"')).join(',');
  style.textContent=`
    .key.physical-pressed{outline:2px solid var(--preview-pressed-outline)!important;outline-offset:-3px!important}
    ${knownLocks}{content:"";position:absolute;top:4px;right:4px;width:6px;height:6px;border-radius:50%;border:1px solid #aab3bb;background:var(--preview-lock-off);pointer-events:none;z-index:2}
    ${activeLocks}{border-color:#ffe2a1;background:#ffb400;box-shadow:0 0 5px #ffb400}
  `;
  document.head.appendChild(style);
})();
