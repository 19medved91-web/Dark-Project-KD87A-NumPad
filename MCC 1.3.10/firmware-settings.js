(() => {
  'use strict';
  let kd={busy:false,file:'',version:'',sha256:'',chosenDescription:'',message:'Выберите образ MEDVED для KD.',canBoot:false,canClean:false,canProgram:false,canUpdate:false};
  let num={model:'GAM',busy:false,file:'',version:'',sha256:'',numChosenDescription:'',message:'Выберите образ .nmd для НАМ.',canBoot:false,canProgram:false,connectionPhase:'error',connectionChecking:true};
  const catalogNames={kd:'KD87A','kd-gam':'KD87A GAM','kd-gms':'KD87A GMS',gam:'NumPad GAM',gms:'NumPad GMS'};
  const firmwareActions=[['bootFw','canBoot','boot'],['cleanFw','canClean','clean'],['flashFw','canProgram','program'],['checkFw','canUpdate','update']];
  let catalogRequest=0;
  const previousRender=renderView;
  function choiceCatalogTarget(){
    if(state.fwTab==='kd')return window.__kdSelectedCatalogTarget?.()||'kd';
    return num.model==='GMS'?'gms':'gam';
  }
  window.openFirmwareCatalog=(target,includeRemote=false)=>{
    const name=catalogNames[target];
    if(!name||!includeRemote&&(kd.busy||num.busy)||document.getElementById('firmwareCatalog')?.open)return;
    const dialog=document.createElement('dialog');
    const request=++catalogRequest;
    dialog.id='firmwareCatalog';dialog.className='fn-modal game-picker';
    dialog.dataset.request=String(request);dialog.dataset.target=target;
    dialog.dataset.includeRemote=String(includeRemote);
    dialog.setAttribute('aria-labelledby','firmwareCatalogTitle');
    dialog.innerHTML=`<div class="fn-modal-head"><h3 id="firmwareCatalogTitle"></h3>
      <button class="fn-modal-close" type="button" aria-label="Закрыть">×</button></div>
      <p class="small" role="status"></p>
      <div class="game-picker-list"></div>
      ${includeRemote?'':'<div class="fn-modal-actions"><button type="button" class="btn" data-firmware-local>Выбрать файл на ПК</button></div>'}`;
    dialog.querySelector('h3').textContent=(includeRemote?'Скачать прошивку ':'Выбрать прошивку ')+name;
    dialog.querySelector('[role="status"]').textContent=target==='kd'?'Поиск сохранённых прошивок…':'Загрузка каталога…';
    dialog.querySelector('.fn-modal-close').onclick=()=>dialog.close();
    const localButton=dialog.querySelector('[data-firmware-local]');
    if(localButton)localButton.onclick=()=>{
      dialog.close();
      window.chrome?.webview?.postMessage({command:'firmwareLocalChoose',target});
    };
    dialog.addEventListener('close',()=>dialog.remove(),{once:true});
    document.body.append(dialog);dialog.showModal();
    window.chrome?.webview?.postMessage({command:'firmwareChoose',target,request,includeRemote});
  };
  window.__refreshFirmwareChoiceCatalog=()=>{
    const dialog=document.getElementById('firmwareCatalog');
    if(state.view!=='firmware'||!dialog?.open||dialog.dataset.includeRemote==='true')return;
    const target=choiceCatalogTarget();
    if(dialog.dataset.target!==target){
      dialog.close();dialog.remove();window.openFirmwareCatalog(target);
    }
  };
  window.__nativeFirmwareCatalog=result=>{
    const dialog=document.getElementById('firmwareCatalog');
    if(!dialog?.open||!result||dialog.dataset.request!==String(result.request)||dialog.dataset.target!==result.target)return;
    const files=Array.isArray(result.files)?result.files:[];
    const notice=dialog.querySelector('[role="status"]');
    const downloadOnly=dialog.dataset.includeRemote==='true';
    const emptyMessage='В каталоге '+catalogNames[result.target]+' пока нет прошивок.';
    const list=dialog.querySelector('.game-picker-list');
    const start=result.start||0;
    if(start===0)list.replaceChildren();
    files.forEach((entry,index)=>{
      if(downloadOnly&&entry.remote!==true)return;
      const row=document.createElement('button'),label=document.createElement('span'),action=document.createElement('span');
      row.type='button';row.className='fn-command';
      label.textContent=entry.name;action.className='cmd-code';
      action.textContent=entry.remote===true?(downloadOnly?'Скачать':'Скачать и выбрать'):'Выбрать';
      if(entry.description){
        const description=document.createElement('span');
        description.className='firmware-file-description';description.textContent=entry.description;
        label.append(description);
      }
      row.append(label,action);list.append(row);
      row.onclick=()=>{
        dialog.close();
        window.chrome?.webview?.postMessage({command:'firmwareCatalogSelect',target:result.target,request:result.request,index:start+index});
      };
    });
    notice.textContent=result.message||(list.childElementCount?'':emptyMessage);
    notice.hidden=!notice.textContent;
    return true;
  };
  function prepareControls(controls,target){
    const isKd=target==='kd';
    controls.dataset.firmwareTarget=target;
    const numTab=document.querySelector('[data-fwtab="num"]');
    if(numTab)numTab.textContent='NumPad';
    const kdTab=document.querySelector('[data-fwtab="kd"]');if(kdTab)kdTab.textContent='KD87A';
    document.getElementById('numModelRow')?.remove();
    if(!isKd){
      const modelRow=document.createElement('div');
      modelRow.id='numModelRow';modelRow.className='setting';
      modelRow.innerHTML='<span>Модель NumPad</span><select id="numModelSelect"><option value="GAM">GAM</option><option value="GMS">GMS</option></select>';
      controls.before(modelRow);
      const select=modelRow.querySelector('select');
      select.onchange=()=>{
        const model=select.value;
        select.value=num.model==='GMS'?'GMS':'GAM';
        window.chrome?.webview?.postMessage({command:'numModel',model});
      };
      const heading=controls.closest('.card')?.querySelector('h3');
      if(heading)heading.textContent='Прошивка НАМ';
    }
    controls.style.flexWrap='wrap';
    controls.innerHTML='<button id="chooseFw" class="btn active">Выбрать образ</button><button id="bootFw" class="btn">Перейти в boot</button>'+
      '<button id="cleanFw" class="btn">Полностью очистить</button><button id="flashFw" class="btn">Прошить</button>'+
      (isKd?'<button id="checkFw" class="btn">Обновить</button>':'');
    document.getElementById('fwFileInput')?.remove();
    document.getElementById('fwFileName').parentElement.classList.add('firmware-file-row');
    const choose=controls.querySelector('#chooseFw');
    choose.title='Выбрать прошивку из каталога или с ПК';
    choose.onclick=()=>window.openFirmwareCatalog(choiceCatalogTarget());
    for(const [id,,operation] of firmwareActions){
      const button=controls.querySelector('#'+id);
      if(button)button.onclick=()=>{
        const message={command:'firmwareAction',target,operation};
        if(isKd&&operation==='clean')message.model=window.__kdCleanupModel?.()||'Auto';
        window.chrome?.webview?.postMessage(message);
      };
    }
  }
  function paint(){
    if(state.view!=='firmware')return;
    const isKd=state.fwTab==='kd',device=isKd?kd:num,target=isKd?'kd':'num';
    const controls=document.getElementById('chooseFw')?.parentElement;
    if(!controls)return;
    if(controls.dataset.firmwareTarget!==target)prepareControls(controls,target);
    if(!isKd){
      const select=document.getElementById('numModelSelect');
      const model=num.model==='GMS'?'GMS':'GAM';
      if(select.value!==model)select.value=model;
      select.disabled=!!num.busy||!!num.modelDetected;
      const modelLabel=document.querySelector('#numModelRow > span');
      if(modelLabel)modelLabel.textContent=num.modelDetected?'Модель NumPad · автоматически':'Модель NumPad';
    }
    for(const row of document.querySelectorAll('#viewBody .setting')){
      if(row.querySelector('span')?.textContent==='Текущая версия'){
        const b=row.querySelector('b'),version=device.installedVersion||(isKd?'Не определена':'Не прочитана');
        if(b&&b.textContent!==version)b.textContent=version;
      }
      if(!isKd&&row.querySelector('span')?.textContent==='Состояние'){
        const b=row.querySelector('b');
        if(b){
          const labels={user:'Подключён · рабочий режим',rom:'Подключён · BOOT',absent:'Отключён',busy:'Подключён · запрос завершается',error:'Не удалось определить'};
          const status=num.connectionChecking?'Проверяется…':labels[num.connectionPhase]||labels.error;
          if(b.textContent!==status)b.textContent=status;
          b.style.color=!num.connectionChecking&&['user','rom'].includes(num.connectionPhase)?'var(--green)':'var(--muted)';
        }
      }
    }
    const file=document.getElementById('fwFileName');
    const fileName=device.file||'Не выбран';
    const imageVersion=device.file&&device.version?'Версия образа: '+device.version:'';
    const chosenDescription=device.file&&(isKd?device.chosenDescription:device.numChosenDescription)||'';
    if(file.firstChild?.nodeValue!==fileName||(file.querySelector('.firmware-file-version')?.textContent||'')!==imageVersion||
        (file.querySelector('.firmware-file-description')?.textContent||'')!==chosenDescription){
      file.textContent=fileName;
      if(imageVersion){
        const version=document.createElement('span');
        version.className='firmware-file-version';version.textContent=imageVersion;
        file.append(version);
      }
      if(chosenDescription){
        const description=document.createElement('span');
        description.className='firmware-file-description';description.textContent=chosenDescription;
        file.append(description);
      }
    }
    file.title=device.sha256?'SHA-256: '+device.sha256+(device.version?'\nВерсия образа: '+device.version:''):'';
    const busy=!!(kd.busy||num.busy);
    controls.querySelector('#chooseFw').disabled=busy;
    for(const [id,capability,operation] of firmwareActions){
      const button=controls.querySelector('#'+id);
      if(!button)continue;
      button.disabled=busy||!device[capability];
      button.title=button.disabled?'Операция недоступна для текущего подключения.':!isKd?(operation==='clean'?'Полностью удалить прошивку и сохранённые настройки NumPad. Устройство останется в BOOT.':operation==='program'?(device.connectionPhase==='rom'?'Установить образ .nmd из BOOT. При отсутствии снимка настройки берутся из образа.':'Установить совместимый образ .nmd с сохранением доступных настроек.'):'Штатная команда перехода в BOOT без записи и очистки. Резерв настроек сохраняется для текущего подключения.'):operation==='program'?(device.installedVersion==='BOOT'?'Запись выбранного образа из BOOT.':'Автоматический переход в boot и запись выбранного образа. Полная очистка запускается отдельно.'):operation==='update'?'Автоматический переход в boot и обновление с сохранением профилей.':operation==='clean'?'Самостоятельная полная очистка прошивки, настроек и пользовательских изображений. Запускается только этой кнопкой; KD останется в BOOT.':'Переход в boot без стирания памяти.';
    }
    let retry=controls.querySelector('#retryFw');
    if(device.canRetryMetadata){
      if(!retry){
        retry=document.createElement('button');
        retry.id='retryFw';retry.type='button';retry.className='btn';retry.textContent='Проверить подключение';
        retry.onclick=()=>window.chrome?.webview?.postMessage({command:'firmwareStatus',target});
        controls.append(retry);
      }
      retry.disabled=busy;
    }else retry?.remove();
    let note=document.getElementById('firmwareStatus');
    if(!note){note=document.createElement('p');note.id='firmwareStatus';note.className='small';note.setAttribute('role','status');controls.after(note);}
    const message=device.message+(!isKd&&num.running?' '+Math.max(0,Math.min(100,num.progress||0))+'%':'');
    if(note.textContent!==message)note.textContent=message;
  }
  renderView=function(view){previousRender(view);paint();};
  window.__nativeFirmwareStatus=value=>{
    const wasBusy=!!(kd.busy||num.busy);
    if(value?.target==='kd')kd={...kd,...value};
    else if(value?.target==='num'){
      num={...num,...value};
      window.__medvedNumInput?.firmwarePhase(num.connectionPhase);
      if(value.model==='GAM'||value.model==='GMS')state.numModel=value.model;
      if(state.fwTab==='num')window.__refreshFirmwareChoiceCatalog();
    }
    else return;
    const visibleTarget=state.fwTab==='kd'?'kd':'num';
    if(value.target===visibleTarget||wasBusy!==!!(kd.busy||num.busy))paint();
  };
})();
