// Manual checks in the real candidate UI only; not executed by software/data builds.
(() => {
  const checks=[],check=(name,passed)=>checks.push({name,passed:!!passed});
  const before=lightingSnapshot(),wasSaved=JSON.parse(JSON.stringify(savedLighting));
  try {
    navigate('home');$('[data-etab="advanced"]').click();
    const preference=state.windowsLightSync,control=$('#windowsLightSync');control.click();
    check('Unknown owner does not enable Windows switch',!control.classList.contains('on')&&control.getAttribute('aria-disabled')==='true');
    check('Unconfirmed click does not mutate preference',state.windowsLightSync===preference);
    check('Unconfirmed click does not save',JSON.stringify(savedLighting)===JSON.stringify(wasSaved));
    check('Owner is explicitly unknown',$('#windowsLightingStatus').textContent.includes('не подтверждено'));
    $('[data-etab="effects"]').click();$('[data-etab="advanced"]').click();
    check('Panel recreation retains unknown owner',$('#windowsLightSync').getAttribute('aria-disabled')==='true');
    const snapshot=lightingSnapshot();snapshot.windowsLightSync=true;restoreLightingSnapshot(snapshot);
    check('Saved preference is not actual ownership',!$('#windowsLightSync').classList.contains('on'));
    check('Old driver callbacks removed',typeof window.__nativeLightingFrame==='undefined'&&typeof window.__nativeLightingStatus==='undefined');
    navigate('settings');
    check('Lighting driver installer absent',!$('#installLightingDriver')&&!$('#lightingDriverDetail'));
    check('Identity installer retained',!!$('#installLegacyDrivers'));
    check('No JavaScript errors',window.__uiErrors.length===0);
  }catch(e){checks.push({name:'Windows state check completes',passed:false,detail:e.stack})}
  finally{savedLighting=wasSaved;restoreLightingSnapshot(before);navigate('home');$('[data-etab="effects"]').click()}
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,liveWindowsSynchronization:false});
})();
