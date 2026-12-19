// This package owns the device pages. Shared settings and the lighting workspace stay in the shell.
(() => {
  'use strict';
  if(window.medvedModules?.keyboard===false)return;
  let gameStatus={busy:false,message:'',file:'',progress:null},gameCatalogRequest=0;
  function gamePicker(){
    const dialog=document.createElement('dialog');
    dialog.id='kdGameCatalog';dialog.className='fn-modal game-picker';
    const request=String(++gameCatalogRequest);
    dialog.dataset.request=request;
    dialog.setAttribute('aria-labelledby','kdGameCatalogTitle');
    dialog.innerHTML=`<div class="fn-modal-head"><h3 id="kdGameCatalogTitle">Выбрать игру</h3>
      <button class="fn-modal-close" type="button" aria-label="Закрыть">×</button></div>
      <p id="kdGameCatalogStatus" class="small" role="status">Загрузка каталога…</p>
      <div class="game-picker-list"></div>
      <div class="fn-modal-actions"><button type="button" class="btn" data-game-local disabled>Выбрать файл на ПК</button></div>`;
    dialog.querySelector('.fn-modal-close').onclick=()=>dialog.close();
    dialog.querySelector('[data-game-local]').onclick=()=>{
      dialog.close();
      window.chrome?.webview?.postMessage({command:'chooseLocalGame'});
    };
    dialog.addEventListener('close',()=>dialog.remove(),{once:true});
    document.body.append(dialog);dialog.showModal();
    window.chrome?.webview?.postMessage({command:'chooseKdGame',request});
  }
  window.__nativeGameCatalog=result=>{
    const dialog=$('#kdGameCatalog');if(!dialog?.open||dialog.dataset.request!==result.request)return;
    dialog.querySelector('[data-game-local]').disabled=false;
    const notice=dialog.querySelector('#kdGameCatalogStatus');
    notice.textContent=result.message||'';notice.hidden=!notice.textContent;
    const list=dialog.querySelector('.game-picker-list');
    list.replaceChildren();
    for(const entry of result.entries||[]){
      const row=document.createElement('button'),name=document.createElement('span'),state=document.createElement('span');
      row.type='button';row.className='fn-command';
      name.textContent=entry.name;state.className='cmd-code';
      state.textContent=entry.saved?(entry.remote?'Загрузить заново':'Сохранена в GAMES'):'Скачать';
      row.append(name,state);list.append(row);
      row.onclick=()=>{
        dialog.close();
        window.chrome?.webview?.postMessage({command:'selectCatalogGame',request:result.request,id:entry.id});
      };
    }
  };
  function paintGameStatus(){
    const choose=$('#chooseKdGame'),install=$('#installKdGame'),file=$('#kdGameFile'),notice=$('#kdGameStatus'),progress=$('#kdGameProgress');
    if(!choose||!install||!file||!notice||!progress)return;
    choose.disabled=gameStatus.busy;
    install.disabled=!state.kd||!gameStatus.file||gameStatus.busy;
    file.textContent=gameStatus.file||'Не выбран';
    notice.textContent=gameStatus.message||(state.kd?'':'Подключите KD87A.');
    progress.hidden=gameStatus.progress===null;
    if(!progress.hidden)progress.value=gameStatus.progress;
  }
  window.__nativeKdGame=status=>{
    const progress=Number.isInteger(status.progress)&&status.progress>=0&&status.progress<=100?status.progress:null;
    gameStatus={busy:status.busy===true,message:String(status.message||''),file:String(status.file||''),progress};
    paintGameStatus();
  };
  function renderGameView(body){
    body.innerHTML=`<div class="view-grid">
      <section class="card span12">
        <h3>Установка на КД</h3>
        <div class="setting"><span>Файл игры</span><b id="kdGameFile">Не выбран</b></div>
        <div class="choice">
          <button id="chooseKdGame" type="button" class="btn">Выбрать</button>
          <button id="installKdGame" type="button" class="btn active" disabled>Установить</button>
        </div>
        <p id="kdGameStatus" class="small" role="status"></p>
        <progress id="kdGameProgress" class="game-progress" max="100" aria-labelledby="kdGameStatus" hidden></progress>
      </section>
      <section class="card span12">
        <h3>Управление</h3>
        <div class="setting"><span>Крестовина</span><b>← ↑ ↓ →</b></div>
        <div class="setting"><span>Кнопки X · Y · Z</span><b>Q · W · E</b></div>
        <div class="setting"><span>Кнопки A · B · C</span><b>A · S · D</b></div>
        <div class="setting"><span>Start</span><b>Enter</b></div>
        <div class="setting"><span>Select</span><b>Левый Shift</b></div>
        <div class="setting"><span>Запуск / выход</span><b>Fn + G</b></div>
        <h3 class="game-start-instruction">Для запуска удерживайте сочетание 3 секунды. Для выхода нажмите его быстро.</h3>
      </section>
    </div>`;
    $('#chooseKdGame').onclick=gamePicker;
    $('#installKdGame').onclick=()=>window.chrome?.webview?.postMessage({command:'installKdGame'});
    paintGameStatus();
  }

  function renderKeyboardView(body,v){
    if(v==='home'){body.replaceChildren();return;}
    if(v==='keys'){body.innerHTML=`<div class="view-grid"><div class="card span12 fn-device-card"><h3>Клавиши Fn</h3><div id="fnDeviceStage" class="fn-device-stage"><div id="fnKdHost" class="fn-kd"></div><div id="fnNumHost" class="fn-num"></div></div><div class="fn-assignment-summary">Нажмите любую клавишу на схеме для назначения Fn-команды.<br>Выбрано: <b>${state.selectedKey}</b> · Текущее назначение: <b>${fnAssignmentText(state.selectedUid)}</b></div><div class="fn-bottom-grid"><div class="fn-system-binding"><b>Fn + Esc</b><span>Включает / выключает функцию Fn Lock (блокировка Fn)</span></div><button id="fnUploadToKeyboard" class="btn active fn-bottom-action" ${fnAssignmentsDirty()?'':'disabled'}>Загрузить на клавиатуру</button><div class="fn-system-binding"><b>Fn + Delete</b><span>Сброс настроек клавиатуры к заводским настройкам</span></div><button id="fnCancelChanges" class="btn fn-bottom-action" ${fnAssignmentsDirty()?'':'disabled'}>Отменить изменения</button><div class="fn-system-binding fn-system-wide"><b>Fn + F1</b><span>Информация о версии ПО</span></div><div class="fn-system-binding fn-system-wide"><b>Fn + Win</b><span>Блокировка Win</span></div>${extraFnBindingMarkup()}</div>${fnAssignedListMarkup()}</div></div>`;renderFnDevicePreview();const fnUpload=$('#fnUploadToKeyboard'),fnCancel=$('#fnCancelChanges');if(fnUpload)fnUpload.onclick=uploadFnAssignments;if(fnCancel)fnCancel.onclick=cancelFnAssignments}
    else if(v==='remap'){
      medvedKeyRemapping.render(body);
    }
    else if(v==='macros'){
      ensureMacroData();
      const current=activeMacro();
      const macroRows=(state.macros&&state.macros.length)?[...state.macros].sort((a,b)=>a.id-b.id).map(m=>`<div class="macro-row ${m.id===state.activeMacroId?'macro-selected':''}" data-selectmacro="${m.id}"><span class="macro-row-name">${escapeHtml(m.name)}</span><div class="macro-actions"><button class="macro-icon-btn macro-rename" data-renamemacro="${m.id}" title="Переименовать макрос">✎</button><button class="macro-icon-btn macro-delete" data-delmacro="${m.id}" title="Удалить макрос">🗑</button></div></div>`).join(''):'<div class="macro-empty">Макросов нет</div>';
      body.innerHTML=`<div class="view-grid macro-workspace"><div class="card span5 macro-library">
        <div class="macro-library-head"><h3>Список макросов</h3><button id="newMacro" class="btn active">＋ Новый макрос</button></div>
        <div class="macro-library-list" role="group" aria-label="Сохранённые макросы">${macroRows}</div>
      </div><div class="card span7 macro-recorder">
        <div class="macro-record-head"><h3>Запись${current?' — '+escapeHtml(current.name):''}</h3><div class="setting"><span>Состояние</span><b id="recState" class="${state.macroRecording?'macro-recording':''}">${state.macroRecording?'ИДЁТ ЗАПИСЬ · 10 сек · без лимита клавиш':'Остановлена'}</b></div></div>
        <div class="choice macro-record-tools"><button id="recMacro" class="btn active">${state.macroRecording?'■ Стоп':'● Запись'}</button><button id="delayMacro" class="btn">＋ 50 ms</button><button id="clearMacro" class="btn">Очистить</button></div>
        <div class="macro-record-list">${macroStepMarkup(current)}</div>
      </div></div>`;
      $$('[data-selectmacro]').forEach(row=>row.onclick=e=>{if(e.target.closest('button'))return;selectMacro(+row.dataset.selectmacro)});
      $$('[data-renamemacro]').forEach(b=>b.onclick=e=>{e.stopPropagation();renameMacro(+b.dataset.renamemacro)});
      $$('[data-delmacro]').forEach(b=>b.onclick=e=>{e.stopPropagation();window.__deleteMacro?.(+b.dataset.delmacro)});
      $('#newMacro').onclick=()=>{const id=nextFreeMacroId();if(id===null)return toast('В библиотеке не более 20 макросов.');if(state.macroRecording)stopMacroRecording(false);state.macros.push({id,name:'M'+id+' — Новый макрос',steps:[],captureSchema:2,durationMs:0});state.activeMacroId=id;renderView('macros');toast('Создан макрос M'+id)};
      $('#recMacro').onclick=toggleMacroRecording;$('#delayMacro').onclick=()=>addMacroDelay(50);$('#clearMacro').onclick=clearActiveMacro;
    }
    else if(v==='display'){displayShop.openScreen(body)}
    else if(v==='keyboardDevice'){
      body.innerHTML='<section id="keyboardDeviceView"></section>';
      window.medvedKeyboardDevice.render(state);
    }
    else if(v==='game'){renderGameView(body)}
    else if(v==='shop'){displayShop.open(body)}
    else if(v==='firmware'){const isKD=state.fwTab==='kd';const fwName=isKD?state.fwFileKD:state.fwFileNUM;const connected=isKD?state.kd:state.num;const devName=isKD?'KD87A':'NumPad';const fwVer='Не считывается';body.innerHTML=`<div class="view-grid"><div class="card span12"><h3>Устройство</h3><div class="choice" style="margin-top:6px;display:flex;align-items:center;width:100%"><button class="btn ${isKD?'active':''}" data-fwtab="kd">KD87A</button><button class="btn ${!isKD?'active':''}" data-fwtab="num">NumPad</button></div></div><div class="card span12"><h3>${isKD?'Прошивка KD':'Прошивка NUM'}</h3><div class="setting"><span>Устройство</span><b>${devName}</b></div><div class="setting"><span>Состояние</span><b style="color:${connected?'var(--green)':'var(--muted)'}">${connected?'Подключено':'Отключено'}</b></div><div class="setting"><span>Текущая версия</span><b>${fwVer}</b></div><div class="setting"><span>Файл прошивки</span><b id="fwFileName">${escapeHtml(fwName)||'Не выбран'}</b></div><input id="fwFileInput" type="file" accept=".mdvd" hidden><div class="choice" style="margin-top:14px"><button id="chooseFw" class="btn active">Выбрать</button><button id="flashFw" class="btn">Прошить</button><button id="checkFw" class="btn">Проверить обновления</button></div></div></div>`;$$('[data-fwtab]').forEach(b=>b.onclick=()=>{state.fwTab=b.dataset.fwtab;renderView(v)});['chooseFw','flashFw','checkFw'].forEach(id=>$('#'+id).disabled=true)}
  }
  for(const tab of document.querySelectorAll('#keyboardNav [data-view]'))
    registerModuleView(tab,renderKeyboardView);
})();
