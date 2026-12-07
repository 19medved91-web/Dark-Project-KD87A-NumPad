// Record every keyboard event in a ten-second session; update only the event list.
(() => {
  'use strict';
  let recording=null,session=null,deadline=0,frame=null,rendered=0,list=null;
  const oldRender=renderView,oldStop=stopMacroRecording,oldClear=clearActiveMacro;
  const cancelFrame=()=>{if(frame!==null)cancelAnimationFrame(frame);frame=null;};
  function paint(){
    frame=null;if(state.view!=='macros')return;
    const macro=activeMacro(),host=$('.macro-record-list');if(!host||!macro)return;
    if(host!==list){list=host;rendered=host.querySelectorAll('.macro-record-row').length;}
    if(rendered<macro.steps.length){
      host.querySelector('.macro-record-empty')?.remove();
      const fragment=document.createDocumentFragment();
      for(let i=rendered;i<macro.steps.length;i++){
        const step=macro.steps[i],row=document.createElement('div');row.className='macro-record-row';
        const cells=[(i+1)+'.',step.type==='delay'?'Задержка '+step.delay+' ms':(step.type==='wheel'?'Прокрутка ':step.type==='down'?'Press ':'Release ')+(step.key||''),step.type==='delay'?'—':(step.delay||0)+' ms'];
        for(let j=0;j<cells.length;j++){const cell=document.createElement('span');cell.className=['macro-record-index','macro-record-action','macro-record-delay'][j];cell.textContent=cells[j];row.appendChild(cell);}
        fragment.appendChild(row);
      }
      host.appendChild(fragment);rendered=macro.steps.length;
    }
    const counter=$('#macroActionCount');if(counter)counter.textContent='Действий: '+macro.steps.length;
    host.scrollTop=host.scrollHeight;
  }
  renderView=function(view){
    oldRender(view);
    if(view==='macros'){
      const counter=document.createElement('div');counter.id='macroActionCount';counter.className='small';counter.style.marginTop='12px';
      $('.macro-record-list').before(counter);list=null;paint();
      $('#recState').textContent=state.macroRecording?'ИДЁТ ЗАПИСЬ · 10 секунд · без лимита действий':'Остановлена · запись до 10 секунд';
      $('#delayMacro').disabled=state.macroRecording;
      $('#viewSubtitle').textContent='Запись до 10 секунд. Сохранённый в KD макрос запускается выбранной клавишей.';
      const status=document.createElement('p');status.id='macroFormatStatus';status.className='small';
      const selected=activeMacro();
      if(state.macroRecording)status.textContent='После остановки запись будет проверена.';
      else if(selected?.steps.length){const result=medvedMacroAnalyze(selected);status.textContent=result.ok?'Последовательность проверена.':result.message;}
      else status.textContent='Начните запись нового макроса.';
      counter.after(status);
    }
  };
  appendMacroKeyStep=function(type,event){
    if(!state.macroRecording||state.view!=='macros'||!recording)return;
    event.preventDefault();event.stopPropagation();
    const now=performance.now();if(now>=deadline){stopMacroRecording(true);return;}
    session.append(type,{code:event.code,key:macroKeyName(event),repeat:!!event.repeat},now);
    state.macroRecordingLastTs=now;
    if(frame===null)frame=requestAnimationFrame(paint);
  };
  stopMacroRecording=function(auto=false){
    const wasRecording=state.macroRecording;
    if(state.macroRecording&&recording){
      recording.durationMs=session.finish(Math.min(performance.now(),deadline));
    }
    cancelFrame();recording=null;session=null;deadline=0;oldStop(auto);
    if(wasRecording)window.__desktop.persist();
  };
  toggleMacroRecording=function(){
    if(state.macroRecording){stopMacroRecording();return;}
    const selected=activeMacro(),id=nextFreeMacroId();if((!selected||selected.steps.length||selected.id>20)&&id===null)return toast('В библиотеке не более 20 макросов.');const macro=medvedMacroRecordingTarget(selected,id);
    if(macro!==selected){state.macros.push(macro);state.activeMacroId=macro.id;}
    cancelFrame();recording=macro;
    state.macroRecording=true;state.macroRecordingLastTs=performance.now();deadline=state.macroRecordingLastTs+MACRO_RECORDING_MAX_MS;
    session=medvedMacroSession(state.macroRecordingLastTs);macro.steps=session.steps;macro.captureSchema=2;macro.durationMs=0;
    clearTimeout(macroRecordingTimer);macroRecordingTimer=setTimeout(()=>stopMacroRecording(true),MACRO_RECORDING_MAX_MS);
    renderView('macros');
  };
  clearActiveMacro=function(){if(state.macroRecording)stopMacroRecording();cancelFrame();oldClear();const m=activeMacro();if(m){m.durationMs=0;m.captureSchema=2;}};
  addEventListener('blur',()=>{if(state.macroRecording)stopMacroRecording();});
  document.addEventListener('visibilitychange',()=>{if(document.hidden&&state.macroRecording)stopMacroRecording();});
  const mouseCodes=['MouseLeft','MouseMiddle','MouseRight','MouseBack','MouseForward'];
  function mouse(event,type){
    if(!state.macroRecording||!session||event.target.closest('button,select,input'))return;
    const code=mouseCodes[event.button];if(!code)return;
    event.preventDefault();event.stopImmediatePropagation();
    session.append(type,{code,key:medvedMacroCommands.find(c=>c.code===code)?.key||code,repeat:false},performance.now());
    if(frame===null)frame=requestAnimationFrame(paint);
  }
  document.addEventListener('mousedown',e=>mouse(e,'down'),true);
  document.addEventListener('mouseup',e=>mouse(e,'up'),true);
  document.addEventListener('wheel',e=>{
    if(!state.macroRecording||!session||!e.deltaY)return;
    e.preventDefault();e.stopImmediatePropagation();const code=e.deltaY<0?'WheelUp':'WheelDown';
    session.append('wheel',{code,key:e.deltaY<0?'Колесо вверх':'Колесо вниз'},performance.now());
    if(frame===null)frame=requestAnimationFrame(paint);
  },{capture:true,passive:false});
  const style=document.createElement('style');style.textContent='.macro-record-list{scrollbar-width:thin;scrollbar-color:var(--app-selected-bg) var(--panel)}.macro-record-list::-webkit-scrollbar{display:block;width:8px}.macro-record-list::-webkit-scrollbar-thumb{background:var(--app-selected-bg);border-radius:5px}.macro-record-list::-webkit-scrollbar-track{background:var(--panel)}';document.head.appendChild(style);
})();
