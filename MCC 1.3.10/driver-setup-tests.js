(() => {
  const checks=[];const check=(name,passed)=>checks.push({name,passed:!!passed});
  try{
    window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('settings');
    check('Common driver install button is available',!$('#driverInstallBtn').disabled);
    check('Driver components shown in Settings',!!$('#driverSetupCard')&&$('#driverSetupCard').textContent.includes('Control Center')&&$('#driverSetupCard').textContent.includes('NUM'));
    check('Identity package selected for common installation',$('#installLegacyDrivers').checked);
    check('Removed lighting installer absent',!$('#installLightingDriver')&&!$('#lightingDriverStatus')&&!$('#lightingDriverDetail'));
    check('Certificate prompts removed',!/(подпис|сертифик|Hardware Developer|EV-)/i.test($('#driverSetupCard').textContent));
    $('#driverInstallBtn').click();
    window.chrome.webview.postMessage({command:'installDrivers',selection:2});
    window.chrome.webview.postMessage({command:'installDrivers',selection:7});
    window.__nativeDriverSetup({busy:true});
    check('Duplicate installation disabled while busy',$('#driverInstallBtn').disabled&&$('#installSelectedDrivers').disabled&&$('#refreshDriverStatus').disabled);
    window.__nativeDriverSetup({busy:false});navigate('home');navigate('settings');
    check('Installation panel survives tab changes',!!$('#driverSetupCard')&&!$('#driverInstallBtn').disabled);
    check('Firmware operations remain separate',['flashFw','checkFw','softwareUpdateBtn'].every(id=>$('#'+id).disabled));
    check('No UI errors',window.__uiErrors.length===0);
  }catch(e){check('Driver UI exception: '+e.stack,false)}
  return JSON.stringify({passed:checks.every(c=>c.passed),checks,systemInstallPerformed:false});
})();
