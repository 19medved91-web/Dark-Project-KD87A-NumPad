(() => {
  'use strict';
  let detection={checking:false,model:'',message:''};
  let selection='Auto',generation='';
  let kdBusy=false;
  window.__kdCleanupModel=()=>selection;
  window.__kdSelectedCatalogTarget=()=>{
    const model=selection==='Auto'?detection.model:selection;
    return model==='GAM'?'kd-gam':model==='GMS'?'kd-gms':'kd';
  };
  function updateDownload(){
    window.__firmwareDownloadChoice?.('kd',selection==='Auto'?detection.model:selection,!!detection.checking);
  }

  function paintKdDetection(){
    if(state.view!=='firmware'||state.fwTab!=='kd')return;
    const controls=document.getElementById('chooseFw')?.parentElement;
    if(!controls)return;
    let row=document.getElementById('kdDetectionRow');
    if(!row){
      row=document.createElement('div');
      row.id='kdDetectionRow';
      row.className='setting kd-detection-row';
      row.innerHTML='<label for="kdDetectionModel">Ревизия KD87A</label>'+
        '<div class="kd-detection-actions"><select id="kdDetectionModel"><option value="Auto">Авто</option>'+
        '<option value="GAM">GAM</option><option value="GMS">GMS</option></select>'+
        '<button class="btn" type="button" id="kdDetect">Определить</button></div>';
      const status=document.createElement('p');
      status.id='kdDetectionMessage';
      status.className='small';
      status.setAttribute('role','status');
      controls.before(row,status);
      row.querySelector('select').onchange=event=>{
        selection=event.target.value;
        window.__refreshKdActions?.();
        updateDownload();
        window.chrome?.webview?.postMessage({command:'kdModel',model:selection,generation});
      };
      row.querySelector('#kdDetect').onclick=()=>{
        if(kdBusy||detection.checking)return;
        selection='Auto';
        window.__firmwareDownloadChoice?.('kd','',true);
        paintKdDetection();
        window.chrome?.webview?.postMessage({command:'kdDetect'});
      };
      window.chrome?.webview?.postMessage({command:'kdDetectionStatus'});
    }
    const select=row.querySelector('select');
    select.disabled=kdBusy||detection.checking;
    select.value=selection;
    select.options[0].textContent=detection.model?'Авто · '+detection.model:'Авто · ревизия не определена';
    const button=row.querySelector('#kdDetect');
    button.disabled=kdBusy||detection.checking;
    button.textContent=detection.checking?'Определение…':'Определить';
    const status=document.getElementById('kdDetectionMessage');
    const memory=detection.memory==='JEDEC недоступен'?'':detection.memory;
    const description=[detection.message,memory].filter(Boolean).join(' ');
    status.hidden=!description;
    if(status.textContent!==description)status.textContent=description;
  }

  const previousRender=renderView;
  renderView=function(view){previousRender(view);paintKdDetection();};
  const previousFirmwareStatus=window.__nativeFirmwareStatus;
  window.__nativeFirmwareStatus=value=>{
    previousFirmwareStatus(value);
    if(value?.target==='kd'){generation=value.generation??generation;kdBusy=!!value.busy;paintKdDetection();}
  };
  window.__nativeKdDetection=value=>{
    detection=value;
    generation=value.generation??generation;
    window.__numCalibration?.observeKd(value);
    if(value.selection)selection=value.selection;
    window.__refreshKdActions?.();
    updateDownload();
    paintKdDetection();
    if(state.fwTab==='kd'&&!detection.checking)window.__refreshFirmwareChoiceCatalog?.();
  };
})();
