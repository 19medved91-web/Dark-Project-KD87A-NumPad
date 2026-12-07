(() => {
  'use strict';
  let status={legacyAvailable:false,busy:false,message:'Проверка комплекта…',error:''};
  let legacy=true;
  let lcdStatus="Синхронизация LCD работает по событиям подключения и изменения времени.";
  const previousRender=renderView;
  const send=()=>{
    if(status.busy)return;
    if(legacy&&!state.kd){toast('Для установки имеющегося комплекта подключите KD');return;}
    const selection=legacy?1:0;
    if(!selection)return toast('Выберите компоненты для установки');
    window.chrome?.webview?.postMessage({command:'installDrivers',selection});
  };
  function paint(){
    if(document.hidden||state.view!=='settings')return;
    let card=document.getElementById('driverSetupCard');
    if(!card){
      card=document.createElement('div');card.id='driverSetupCard';card.className='card span12';
      card.innerHTML=`<h3>Имя устройства в Windows</h3>
        <div class="driver-component"><label><input type="checkbox" id="installLegacyDrivers"> Имя клавиатуры MEDVED в Windows</label><b id="legacyDriverStatus"></b></div>
        <p class="small" style="margin:4px 0 10px">Время и индикацию NUM передаёт Control Center, пока открыто окно или приложение находится в трее. Установка служб не требуется. Этот компонент меняет только имя KD в Windows.</p>
        <p class="small" id="lcdSyncStatus"></p>
        <div class="choice"><button class="btn active" id="installSelectedDrivers">Установить выбранное</button><button class="btn" id="refreshDriverStatus">Обновить статус</button></div>
        <p class="small" id="driverSetupMessage" role="status" aria-live="polite" style="margin-top:10px;overflow-wrap:anywhere"></p>`;
      const grid=document.querySelector('#viewBody .view-grid');grid.prepend(card);
      card.querySelector('#installLegacyDrivers').onchange=e=>{legacy=e.target.checked;paint()};
      card.querySelector('#installSelectedDrivers').onclick=send;
      card.querySelector('#refreshDriverStatus').onclick=()=>window.chrome?.webview?.postMessage({command:'driverStatus'});
    }
    document.getElementById('lcdSyncStatus').textContent=lcdStatus;
    const base=card.querySelector('#installLegacyDrivers');
    base.checked=legacy;base.disabled=status.busy||!status.legacyAvailable;
    document.getElementById('legacyDriverStatus').textContent=!status.legacyAvailable?'Недоступен':'Доступен в комплекте';
    document.getElementById('driverSetupMessage').textContent=status.busy?'Идёт установка. Подтвердите запрос Windows, если он появился.':status.message||status.error||'Изменение имени устройства требует прав администратора.';
    const canInstall=!status.busy&&!status.error&&legacy&&status.legacyAvailable;
    document.getElementById('installSelectedDrivers').disabled=!canInstall;
    document.getElementById('refreshDriverStatus').disabled=status.busy;
  }
  renderView=function(view){previousRender(view);if(view==='settings')paint()};
  window.__nativeLcdSync=message=>{if(message&&message!==lcdStatus){lcdStatus=message;paint()}};
  window.__nativeDriverSetup=next=>{status={...status,...next};paint()};
  document.addEventListener('visibilitychange',()=>{if(!document.hidden)paint()});
  const style=document.createElement('style');style.textContent='.driver-component{display:flex;align-items:center;justify-content:space-between;gap:14px;font-size:12px;margin:8px 0}.driver-component label{display:flex;align-items:center;gap:8px}.driver-component input{accent-color:var(--accent)}.driver-component b{font-size:11px;white-space:nowrap;color:var(--muted)}';document.head.appendChild(style);
})();
