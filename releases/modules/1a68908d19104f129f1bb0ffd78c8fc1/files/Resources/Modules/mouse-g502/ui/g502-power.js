function renderG502Charge(page,mouse) {
  const badge=page.querySelector('[data-charge]');
  const value=mouse.charge;
  badge.hidden=!mouse.connected || !(value || Number.isInteger(mouse.battery) || /LIGHTSPEED|G502 X PLUS/i.test(mouse.model||'') || mouse.receiverPid);
  if(badge.hidden)return;
  const pct=value?.percent??(value?null:mouse.battery);
  const hasPct=Number.isInteger(pct)&&pct>=0&&pct<=100;
  const label=value?.label||(hasPct?pct+' %':'Заряд неизвестен');
  badge.querySelector('[data-charge-text]').textContent=label;
  badge.style.setProperty('--charge',hasPct?pct+'%':'0%');
  badge.classList.toggle('low',hasPct?pct<=15:value?.level==='Низкий'||value?.level==='Критический');
  badge.classList.toggle('charging',value?.state==='charging');
  badge.title='Заряд мыши · '+label;
  badge.setAttribute('aria-label',badge.title);
}
function renderG502Power(page, mouse) {
  const box=page.querySelector('[data-energy]');
  const hasModel=/^(?:Logitech )?G502 LIGHTSPEED(?: Wireless Gaming Mouse)?$/i.test(mouse.model || '');
  const wireless=!!(mouse.charge || Number.isInteger(mouse.battery) || mouse.receiverPid || /LIGHTSPEED|G502 X PLUS/i.test(mouse.model||''));
  box.hidden=!mouse.connected || !wireless;
  if(box.hidden)return;
  box.querySelector('[data-power-title]').hidden=!hasModel;
  if(!hasModel){
    for(const item of box.querySelectorAll('.setting'))item.hidden=true;
    return;
  }
  // Power calibration for model 407F. The charge reading is shared with the header.
  const charge=mouse.charge?(mouse.charge.percent??null):(mouse.battery??null);
  const baseline=5.92;
  const radio={125:2.23,250:3.08,500:4.77,1000:8.16}[mouse.reportRate];
  const watts=[{off:0,fixed:16.80,breathing:7.57,cycle:17.88},{off:0,fixed:4.01,breathing:2.98,cycle:3.87}];
  let lo=0, hi=0;
  for(let i=0;i<watts.length;i++) {
    const zones=mouse.lights?.zones;
    const zone=zones?.find(z=>z.location===i+1)??zones?.find(z=>!z.location&&z.index===i);
    const mode=zone?.effect;
    if(mode==='off')continue;
    if(mode==='fixed' && /^#?[0-9a-f]{6}$/i.test(zone.color||'')) {
      const rgb=parseInt(zone.color.replace('#',''),16);
      const fraction=(((rgb>>16)&255)+((rgb>>8)&255)+(rgb&255))/765;
      lo+=watts[i].fixed*fraction;hi+=watts[i].fixed*fraction;
    }else hi+=watts[i][mode] ?? Math.max(...Object.values(watts[i]));
  }
  const range=(a,b)=>Math.round(a)===Math.round(b)?String(Math.round(a)):Math.round(a)+'–'+Math.round(b);
  const show=(name,value)=>{const label=box.querySelector('[data-power-'+name+']');label.parentElement.hidden=value===null;label.textContent=value||'';};
  show('system',Math.round(baseline)+' мВт');
  show('radio',radio?Math.round(radio)+' мВт':null);
  show('lights',range(lo,hi)+' мВт');
  // Published G502 LIGHTSPEED limits and the user's discharge trend are separate.
  show('dark','до 60 ч');
  show('default','до 48 ч');
  const onBattery=mouse.charge?.state==='battery'&&Number.isInteger(charge);
  const hours=mouse.charge?.forecastHours;
  const ready=onBattery&&Number.isFinite(hours)&&hours>0;
  const duration=h=>h<1?'≈ '+Math.round(h*60)+' мин':'≈ '+Math.round(h)+' ч';
  show('remaining',!onBattery?null:ready?duration(hours*charge/100):'Сбор данных');
  show('full',ready?duration(hours):null);
}
