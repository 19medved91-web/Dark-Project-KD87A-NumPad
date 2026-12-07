(() => {
  'use strict';
  const bridge=window.chrome?.webview;
  if(!bridge)return;

  let completed=false;
  let frame=0;
  let deadline=0;

  function finish(){
    if(completed)return;
    completed=true;
    if(frame)cancelAnimationFrame(frame);
    if(deadline)clearTimeout(deadline);

    const desktop=window.__medvedDesktopStartup;
    let message;
    try{
      if(!window.__medvedEarlyReady||!window.__medvedShellReady||!window.__medvedExtensionsReady||!desktop){
        const errors=window.__uiErrors;
        const detail=Array.isArray(errors)?errors[errors.length-1]:null;
        throw new Error(detail||'Не удалось инициализировать интерфейс.');
      }
      const stage=document.getElementById('stage');
      const topbar=stage?.querySelector('.topbar');
      const sidebar=stage?.querySelector('.sidebar');
      if(!topbar||!sidebar)throw new Error('Основное окно интерфейса отсутствует.');
      if(!document.hidden){
        const bounds=topbar.getBoundingClientRect();
        if(bounds.width<=1||bounds.height<=1||getComputedStyle(topbar).visibility!=='visible')
          throw new Error('Основное окно интерфейса не отображается.');
      }
      message={command:'ready',...desktop.data(),settingsLoaded:window.__desktop.canSaveData};
    }catch(error){
      message={command:'startupError',error:String(error.message||error).slice(0,800)};
    }
    bridge.postMessage(message);
    if(message.command==='ready')desktop.saveMigratedSettings();
  }

  // Two animation callbacks give a visible document a paint opportunity.
  // A hidden or suspended compositor still gets one bounded handshake.
  if(document.hidden){
    deadline=setTimeout(finish,0);
  }else{
    deadline=setTimeout(finish,400);
    frame=requestAnimationFrame(()=>{frame=requestAnimationFrame(finish);});
  }
})();
