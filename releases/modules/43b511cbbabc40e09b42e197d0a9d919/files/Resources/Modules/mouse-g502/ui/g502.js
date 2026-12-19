const medvedG502 = (() => {
  'use strict';
  if(window.medvedModules?.mouse===false)return;
  const views = new Set();
  for(const tab of document.querySelectorAll('#mouseNav [data-view]')){
    views.add(tab.dataset.view);
    registerModuleView(tab,render);
  }
  let page = null, snapshot = null, pending = '', view = '', requestId = 0, deviceTimer = 0;
  let lightingTab = 'effects', readLightingAfterRequest = false;
  let deferredView = null;
  const content = `
    <div class="view-grid" id="g502Page">
      <div class="g502-overview">
      <section class="card" data-model-card aria-labelledby="g502Model">
        <div class="g502-portrait" data-portrait aria-hidden="true"></div>
        <div class="g502-heading"><h3 id="g502Model">Logitech G502</h3><div class="g502-connection">
          <span class="g502-battery" data-charge hidden><i aria-hidden="true"><b></b></i><span data-charge-text></span></span>
          <span data-status role="status"></span></div></div>
        <p data-transport hidden></p>
        <p data-error role="status" hidden></p>
        <button type="button" class="btn" data-read>Обновить состояние</button>
        <div class="g502-editor-bar" data-editor-bar hidden>
          <label data-profile-row hidden><span data-profile-label>Редактируемый профиль</span>
            <select class="field" data-edit-profile></select>
          </label>
          <button type="button" class="btn" data-slot-defaults hidden>Сбросить слот</button>
        </div>
      </section>
      <section class="card g502-mode" data-mode-card hidden>
        <h3>Управление мышью</h3>
        <div class="g502-mode-choice" role="group" aria-label="Режим управления мышью">
          <button type="button" class="btn" data-mode-host>Центр управления</button>
          <button type="button" class="btn" data-mode-memory>Память мыши</button>
        </div>
        <p data-mode-note></p>
        <p data-slot-count hidden></p>
        <div data-memory-slots hidden></div>
      </section>
      <section data-fw-card class="card" aria-labelledby="g502Firmware">
        <h3 id="g502Firmware">Прошивка</h3>
        <div class="setting"><span>Мышь</span><strong data-firmware></strong></div>
        <div class="setting" data-receiver-row><span>Приёмник LIGHTSPEED</span><strong data-receiver></strong></div>
        <div class="setting" data-mouse-latest-row hidden><span>Версия мыши в каталоге Logitech</span><strong data-mouse-latest></strong></div>
        <div class="setting" data-receiver-latest-row hidden><span>Версия приёмника в каталоге Logitech</span><strong data-receiver-latest></strong></div>
        <p role="status" data-update-note hidden></p>
        <p role="status" data-wizard-note hidden></p>
        <p data-downloaded-file hidden></p>
        <div class="g502-device-actions">
        <button type="button" class="btn" data-check>Проверить обновления</button>
        <button type="button" class="btn" data-download-receiver hidden>Скачать прошивку приёмника</button>
        <button type="button" class="btn" data-download-mouse hidden>Скачать прошивку мыши</button>
        <button type="button" class="btn active" data-install-official hidden>Мастер мыши</button>
        <button type="button" class="btn active" data-install-receiver hidden>Обновить приёмник</button>
        </div>
      </section>
      <section data-energy class="card" hidden>
        <div class="g502-charge-heading"><h3>Заряд мыши</h3><span data-charge-place></span></div>
        <h3 data-power-title>Оценка энергопотребления</h3>
        <div class="setting"><span>Система</span><strong data-power-system></strong></div>
        <div class="setting"><span>Частота опроса</span><strong data-power-radio></strong></div>
        <div class="setting"><span>Подсветка</span><strong data-power-lights></strong></div>
        <div class="setting"><span>По данным Logitech без подсветки</span><strong data-power-dark></strong></div>
        <div class="setting"><span>Со стандартной подсветкой</span><strong data-power-default></strong></div>
        <div class="setting" title="По снижению заряда за время работы мыши. Нужно не менее 30 минут работы, два снижения и суммарный расход от 5 процентных пунктов за сеанс."><span>Прогноз остатка</span><strong data-power-remaining></strong></div>
        <div class="setting"><span>На полном заряде при таком расходе</span><strong data-power-full></strong></div>
      </section>
      <section class="card g502-device-settings" data-device-settings hidden>
        <h3>Параметры мыши</h3>
        <label data-dpi-row><input type="checkbox" data-dpi-light> Всегда показывать индикатор DPI</label>
        <label data-boot-row><input type="checkbox" data-boot> Эффект при включении мыши</label>
        <div data-low-row hidden>
          <div class="g502-low-heading">
            <label><input type="checkbox" data-low-enable aria-describedby="g502LowThreshold"> Энергосберегающий режим</label>
            <span id="g502LowThreshold" data-low-threshold hidden>Включается при заряде 15 % и ниже.</span>
          </div>
          <select class="field" data-low-effect aria-label="Подсветка при низком заряде"><option value="breathing">Красная пульсация</option>
            <option value="fixed">Красный свет</option><option value="off">Выключить подсветку</option>
            <option value="logoBreathing">Красная пульсация логотипа</option><option value="primaryBreathing">Красная пульсация основной зоны</option></select>
          <p data-low-status hidden></p>
        </div>
      </section>
      </div>
      <section class="card span12" data-sensor-card aria-labelledby="g502Sensor" hidden>
        <h3 id="g502Sensor">Сенсор</h3>
        <div class="g502-sensor-grid">
          <div>
            <div class="setting"><span>Чувствительность</span><strong data-dpi></strong></div>
            <p class="g502-range" data-range-row hidden>Диапазон DPI <span data-range></span></p>
            <form data-dpi-form hidden>
              <input data-live-dpi type="range" min="0" step="1" aria-label="Текущая чувствительность мыши">
              <input class="field" data-new-dpi type="number" inputmode="numeric" required aria-label="Новая чувствительность, DPI">
              <button type="submit" class="btn" aria-label="Применить чувствительность">Применить</button>
            </form>
          </div>
          <div>
            <div class="setting"><span>Частота опроса</span><strong data-report-rate></strong></div>
            <form data-rate-form hidden>
              <select class="field" data-new-rate aria-label="Новая частота опроса"></select>
              <button type="submit" class="btn" aria-label="Применить частоту опроса">Применить</button>
            </form>
          </div>
        </div>
      </section>
      <section class="card span12" data-dpi-stages hidden></section>
      <div data-bindings-panel hidden></div>
      <div data-light-workspace hidden>
        <section class="card" data-light-diagram aria-label="Зоны подсветки мыши"></section>
        <section class="card g502-light-controls">
          <div class="tabs" role="tablist" aria-label="Настройки подсветки мыши">
            <button type="button" class="tab" role="tab" id="g502EffectsTab" aria-controls="g502EffectsPanel" data-light-tab="effects">Эффекты</button>
            <button type="button" class="tab" role="tab" id="g502MusicTab" aria-controls="g502EffectsPanel" data-light-tab="music">Музыкальные эффекты</button>
            <button type="button" class="tab" role="tab" id="g502AdvancedTab" aria-controls="g502AdvancedPanel" data-light-tab="advanced">Дополнительно</button>
          </div>
          <div id="g502EffectsPanel" role="tabpanel" aria-labelledby="g502EffectsTab">
            <div data-center-effects><div data-lights-panel hidden></div></div>
            ${medvedG502Windows.effects}
            <p class="hint" data-unread-lights hidden></p>
          </div>
          <div id="g502AdvancedPanel" role="tabpanel" aria-labelledby="g502AdvancedTab" hidden>
            ${medvedG502Windows.policy}
          </div>
        </section>
      </div>
      <div data-apps-panel hidden></div>
    </div>`;

  function currentEdit(action) {
    if (pending || !snapshot?.connected || !snapshot.deviceKey) return null;
    const dpi = action === 'setDpi';
    const input = page.querySelector(dpi ? '[data-new-dpi]' : '[data-new-rate]');
    const value = Number(input.value);
    const values = dpi ? snapshot.dpiValues : snapshot.reportRates;
    const editing=softwareEditor(snapshot);
    const live=dpi?snapshot.dpi:snapshot.reportRate;
    const saved=dpi?editing?.dpi:editing?.reportRate;
    const activeId=snapshot.apps?.selectedDpiId??snapshot.apps?.activeDpiId;
    const currentProfile=editing && (!activeId || activeId===editing.id);
    const unchanged=editing && saved!=null ? value===saved && ((!dpi && !currentProfile) || value===live) : value===live;
    if (!input.checkValidity() || !Number.isInteger(value) || !Array.isArray(values) || !values.includes(value) ||
        !(dpi ? snapshot.canSetDpi : snapshot.canSetReportRate) || unchanged) return null;
    return {value,deviceKey:snapshot.deviceKey};
  }
  function softwareEditor(device){
    return device?.onboardMode===false ? device.apps?.softwareEditing : null;
  }
  function slotCaption(device,id){
    const b=device.bindings;
    const name=b?.slotNames?.[id-1] || (b?.slot===id && b.slotName) || device.apps?.config?.names?.[id-1];
    return 'Слот '+id+(name?' · '+name:'');
  }
  function paintProfilePicker(device){
    const row=page.querySelector('[data-profile-row]'),picker=row.querySelector('select');
    const apps=device.apps,library=apps?.software,editing=softwareEditor(device);
    const editor=['mouse','mouseBindings','mouseLights','mouseProfiles'].includes(view);
    const b=device.bindings;
    const memory=editor && device.onboardMode===true && b?.onboardMode===true && b.slots?.includes(b.slot);
    page.toggleAttribute('data-common-memory-slot',!!memory);
    const reset=page.querySelector('[data-slot-defaults]');
    reset.hidden=!editor || !memory;
    reset.disabled=!!pending || !b?.canReset || !b?.writable || !b?.revision;
    row.hidden=!editor || (!memory && (view==='mouseProfiles' || !library || !editing));
    if(row.hidden)return;
    row.querySelector('[data-profile-label]').textContent=memory?'Слот памяти мыши':'Редактируемый профиль';
    picker.disabled=!!pending && pending!=='read';
    if(memory){
      const active=b.activeProfile??device.activeProfile;
      const options=b.slots.map(id=>[id,slotCaption(device,id)+(id===active?' · активен':'')]);
      const signature=JSON.stringify(options);
      if(picker.optionSignature!==signature){
        picker.replaceChildren(...options.map(([id,name])=>new Option(name,String(id))));
        picker.optionSignature=signature;picker.library=null;
      }
      if(picker.value!==String(b.slot))picker.value=String(b.slot);
      return;
    }
    const section=view==='mouse'?'selectedDpiId':view==='mouseLights'?'selectedLightId':
      view==='mouseBindings'&&window.medvedG502Bindings.luaSelected()?'selectedId':'selectedBindingsId';
    if(picker.library!==library){
      const groups=new Map(library.groups.map(g=>[g.id,{name:g.name,items:[]}]));
      picker.names=new Map();
      for(const p of library.profiles){
        groups.get(p.groupId)?.items.push([p.id,p.name]);picker.names.set(p.id,p.name);
      }
      const options=[...groups.values()].filter(g=>g.items.length);
      const signature=JSON.stringify(options);
      if(picker.optionSignature!==signature){
        const nodes=[new Option('','')];
        for(const group of options){
          const node=document.createElement('optgroup');node.label=group.name;
          for(const [id,name] of group.items)node.append(new Option(name,id));
          nodes.push(node);
        }
        picker.replaceChildren(...nodes);picker.optionSignature=signature;
      }
      picker.library=library;
    }
    const activeName=picker.names.get(apps[section]);
    const follow='Следовать активному профилю'+(activeName?' · '+activeName:'');
    if(picker.options[0].text!==follow)picker.options[0].text=follow;
    const lockedDpi=view==='mouse' && library.fixedDpiId;
    if(lockedDpi){
      row.querySelector('[data-profile-label]').textContent='Закреплённый профиль DPI';
      picker.disabled=true;
    }
    const selected=lockedDpi||library.editingId||'';
    if(picker.value!==selected)picker.value=selected;
  }
  function canChooseMode(device,memory){
    return typeof device?.onboardMode==='boolean' && (device.onboardMode!==memory ||
      (device.apps?.software?.preferredOnboardMode??false)!==memory);
  }
  function validateEdits() {
    page.querySelector('[data-dpi-form] button').disabled = !currentEdit('setDpi');
    page.querySelector('[data-rate-form] button').disabled = !currentEdit('setReportRate');
  }
  function paintDeviceSettings(device){
    const panel=page.querySelector('[data-device-settings]');
    const lights=device?.lights;
    const memory=device?.onboardMode===true;
    const hasLowPower=!!lights?.lowPower || (memory && (device.charge || device.receiverPid || /LIGHTSPEED|G502 X PLUS/i.test(device.model||'')));
    panel.hidden=!device || !(typeof lights?.dpiAlwaysOn==='boolean' || typeof lights?.bootEffect==='boolean' || hasLowPower);
    if(panel.hidden)return;
    const control=name=>panel.querySelector('[data-'+name+']');
    for(const [field,row,key,action] of [['dpiAlwaysOn','dpi-row','dpi-light','setDpiLight'],['bootEffect','boot-row','boot','setLightBoot']]){
      const input=control(key),known=typeof lights?.[field]==='boolean';
      control(row).hidden=!known;
      input.checked=known && lights[field];
      input.disabled=!!pending || !known;
      input.onchange=()=>{if(!pending && known)request(action,{deviceKey:device.deviceKey,enabled:input.checked});};
    }
    control('low-row').hidden=!hasLowPower;
    if(!hasLowPower)return;
    const low=lights?.lowPower, toggle=control('low-enable'), effect=control('low-effect');
    toggle.checked=!!low?.enabled;
    toggle.disabled=!!pending || memory || !low;
    effect.hidden=!low || !low.enabled || memory;
    effect.disabled=!!pending || !low?.enabled || memory;
    if(low)effect.value=low.behavior;
    control('low-threshold').hidden=!toggle.checked || memory;
    const status=low?.error || (memory?'Доступен при управлении из Центра.':
      low?.active?'Активен режим низкого заряда.':'');
    control('low-status').textContent=status;
    control('low-status').hidden=!status;
    function save(){if(!pending && low && !memory)request('setLowPower',{deviceKey:device.deviceKey,enabled:toggle.checked,behavior:effect.value});}
    toggle.onchange=save;effect.onchange=save;
  }
  function paint() {
    if (!page) return;
    const get = name => page.querySelector('[data-' + name + ']');
    const device = snapshot || {};
    const online = device.connected === true;
    page.dataset.connected=String(online);
    const reading = pending === 'read' && !online;
    const status = get('status');
    status.textContent = reading ? 'Чтение…' : online ? 'Подключена' : device.asleep ? 'Нет связи' : device.error ? 'Ошибка чтения' : 'Не подключена';
    status.classList.toggle('connected',online && !reading);
    paintProfilePicker(device);
    const devicePage=view==='mouseDevice';
    const memory=device.onboardMode===true;
    const art=get('portrait');
    const model=device.model||'';
    if(art.dataset.model!==model){
      art.dataset.model=model;
      art.replaceChildren(window.medvedG502Bindings.portrait(model));
    }
    paintMode(get,device,online,memory);
    const modelName=devicePage?model.replace(/\s+(?:Wireless )?Gaming Mouse$/i,''):model;
    page.querySelector('#g502Model').textContent = modelName || 'Logitech G502';
    get('fw-card').hidden = !devicePage || !online;
    if(devicePage)renderG502Power(page,device);else get('energy').hidden=true;
    get('transport').hidden=!devicePage || !online || !device.transport;
    get('transport').textContent = device.transport || '';
    renderG502Charge(page,device);
    if(devicePage)paintDeviceSettings(online ? device : null);
    get('sensor-card').hidden = view!=='mouse' || !online || !(device.dpi > 0 || device.reportRate > 0);
    if(view==='mouse')medvedG502Editors.dpi(get('dpi-stages'),device,pending,request);
    else get('dpi-stages').hidden=true;
    if(view==='mouseBindings' && (!online || device.bindings))
      window.medvedG502Bindings.render(get('bindings-panel'),device,pending,request,paintProfilePicker);
    else{
      get('bindings-panel').hidden=true;
      if(view==='mouseBindings')window.medvedG502Lua.detach();
    }
    get('light-workspace').hidden = view !== 'mouseLights' || !online;
    if(view==='mouseLights') {
      if(memory)lightingTab='effects';
      const lighting=medvedG502Windows.paint(page,device,pending,request);
      const musicTab=page.querySelector('#g502MusicTab');
      musicTab.disabled=lighting.windowsActive || !lighting.windowsKnown || device.onboardMode!==false ||
        !device.lights?.zones?.some(z=>z.effects.some(e=>e.name==='fixed'));
      if(musicTab.disabled && lightingTab==='music' && !pending)lightingTab='effects';
      page.querySelector('.g502-light-controls .tabs').hidden=memory;
      for(const tab of page.querySelectorAll('[data-light-tab]')){
        const selected=tab.dataset.lightTab===lightingTab;
        tab.classList.toggle('active',selected);
        tab.setAttribute('aria-selected',String(selected));tab.tabIndex=selected?0:-1;
      }
      const advanced=lightingTab==='advanced';
      const music=lightingTab==='music';
      page.querySelector('#g502EffectsPanel').hidden=advanced;
      page.querySelector('#g502EffectsPanel').setAttribute('aria-labelledby',music?'g502MusicTab':'g502EffectsTab');
      page.querySelector('#g502AdvancedPanel').hidden=!advanced;
      const slotScene=memory && device.lights?.slot!=null && device.lights.slot===device.bindings?.slot &&
        device.lights.slotRevision===device.bindings.revision;
      if(memory){lighting.windowsKnown=true;lighting.windowsActive=false;}
      get('center-effects').hidden=memory?!slotScene:lighting.windowsActive || !lighting.windowsKnown || device.onboardMode!==false;
      window.medvedG502Lights.paint(get('lights-panel'),slotScene || device.onboardMode===false?device.lights:null,pending,request,
        device.operationError,{...lighting,diagram:get('light-diagram'),mouse:device,advanced,music,
          onSelect:()=>{if(advanced)selectLightingTab('effects');}});
      const note=get('unread-lights');
      note.textContent=memory?(!slotScene && !pending && !device.operationError?'Для этой модели редактирование зон в слоте недоступно.':''):
        !lighting.windowsKnown?(device.windowsLighting?.error || (pending==='read'?'Чтение параметров освещения Windows…':
          'Не удалось определить, кто управляет подсветкой. Обновите состояние.')):
        !lighting.windowsActive && !device.lights?.zones?.length ?
          (pending==='read'?'Чтение зон подсветки…':device.operationError || 'Мышь не сообщила о доступных зонах подсветки.'):'';
      note.hidden=!note.textContent;
    }
    if(view==='mouseProfiles')medvedG502Editors.apps(get('apps-panel'),device,pending,request);
    else get('apps-panel').hidden=true;
    if(view==='mouse')paintSensor(get,device,online,memory);
    get('error').textContent = device.operationError || device.error || '';
    get('error').hidden = !get('error').textContent;
    get('read').disabled = !!pending;
    if(devicePage)paintFirmware(get,device,online);
  }

  function paintMode(get,device,online,memory){
    const overview=view==='mouseDevice';
    get('mode-card').hidden=!online || !overview;
    get('editor-bar').hidden=!online || overview;
    for(const [key,mode] of [['mode-host',false],['mode-memory',true]]){
      const control=get(key);
      control.setAttribute('aria-pressed',String(device.onboardMode===mode));
      control.disabled=!!pending || !canChooseMode(device,mode);
    }
    if(!overview)return;
    const library=device.apps?.software;
    const activeId=device.apps?.activeId || (library?.configured===false?'desktop-default':null);
    const activeProfile=library?.profiles?.find(p=>p.id===activeId);
    get('mode-note').textContent=memory?'Работает выбранный слот мыши.':
      device.onboardMode===false?(activeProfile?'Профиль Центра · '+activeProfile.name:'Управление из Центра включено.'):'Мышь не подтвердила режим управления.';
    get('slot-count').hidden=memory || !(device.profileCount>0);
    get('slot-count').textContent=device.profileCount>0?'Слотов в памяти мыши · '+device.profileCount:'';
    medvedG502Editors.memory(get('memory-slots'),memory?device:null,pending,request);
  }

  function paintSensor(get,device,online,memory){
    const editing=softwareEditor(device);
    const dpi=device.dpi,rate=editing?.reportRate??device.reportRate;
    const activeSlot=memory && device.bindings?.slot===device.activeProfile;
    get('dpi').textContent = dpi > 0 ? dpi + ' DPI' : '—';
    get('range-row').hidden = !(device.dpiMin > 0 && device.dpiMax >= device.dpiMin);
    get('range').textContent = device.dpiMin + '–' + device.dpiMax;
    get('report-rate').textContent = rate > 0 ? rate + ' Гц' : '—';
    const dpiForm = get('dpi-form'), rateForm = get('rate-form');
    dpiForm.hidden = !activeSlot || !!(device.bindings?.writable && !device.bindings.capabilitiesOnly) || !(online && device.deviceKey && device.canSetDpi && device.dpiValues?.length);
    rateForm.hidden = !(online && (activeSlot||editing) && device.deviceKey && device.canSetReportRate && device.reportRates?.length);
    const dpiInput = get('new-dpi'), rateInput = get('new-rate');
    if (!pending && !dpiForm.hidden) {
      dpiInput.min = device.dpiMin || Math.min(...device.dpiValues);
      dpiInput.max = device.dpiMax || Math.max(...device.dpiValues);
      dpiInput.step = device.dpiStep || 1;
      dpiInput.value = device.dpi;
      get('live-dpi').max = device.dpiValues.length-1;
      get('live-dpi').value = Math.max(0,device.dpiValues.indexOf(device.dpi));
      get('live-dpi').setAttribute('aria-valuetext',device.dpi+' DPI');
    }
    if (!pending && !rateForm.hidden) {
      const rates=device.reportRates.join(',');
      if(rateInput.dataset.rates!==rates){
        rateInput.replaceChildren(...device.reportRates.map(rate => new Option(rate + ' Гц',String(rate))));
        rateInput.dataset.rates=rates;
      }
      rateInput.value = String(rate);
    }
    dpiInput.disabled = rateInput.disabled = !!pending;
    get('live-dpi').disabled=!!pending;
    validateEdits();
  }

  function paintFirmware(get,device,online){
    get('firmware').textContent = online && device.firmware ? device.firmware : '—';
    get('receiver-row').hidden = !device.receiverFirmware && !/LIGHTSPEED|приёмник|приемник|receiver/i.test(device.transport || '');
    get('receiver').textContent = device.receiverFirmware || '—';
    const update = device.update;
    for (const [field, key] of [['mouseLatest','mouse-latest'],['receiverLatest','receiver-latest']]) {
      const version = online && update?.[field];
      get(key + '-row').hidden = !version;
      get(key).textContent = version || '';
    }
    const note = pending === 'check' ? 'Проверяем обновления Logitech…' :
      pending === 'downloadReceiver' ? 'Скачиваем прошивку приёмника…' :
      pending === 'downloadMouse' ? 'Скачиваем прошивку мыши…' :
      pending === 'installOfficial' || pending === 'installReceiver' ? 'Готовим мастер Logitech…' : update?.message || '';
    get('update-note').textContent = note;
    get('update-note').hidden = !note;
    get('wizard-note').textContent=device.wizardMessage||'';
    get('wizard-note').hidden=!device.wizardMessage;
    get('downloaded-file').textContent = update?.downloadedFile || '';
    get('downloaded-file').hidden = !get('downloaded-file').textContent;
    get('check').disabled = !!pending || !online;
    get('download-receiver').hidden = !(online && device.deviceKey && update?.canDownloadReceiver === true);
    get('download-receiver').disabled = !!pending;
    for(const [name,allowed] of [['download-mouse',update?.canDownloadMouseFirmware],['install-receiver',update?.canInstallReceiver]]){
      get(name).hidden=!(online && device.deviceKey && allowed===true);
      get(name).disabled=!!pending;
    }
    get('install-official').hidden = !(online && device.deviceKey && update?.canInstall === true);
    get('install-official').textContent = ['Мастер мыши', update?.mouseToolVersion].filter(Boolean).join(' ');
    get('install-receiver').textContent = ['Мастер приёмника', update?.receiverToolVersion].filter(Boolean).join(' ');
    get('install-official').disabled = !!pending;
  }

  function confirmSlotReset(){
    const b=snapshot?.bindings;
    if(pending || !snapshot?.onboardMode || !b?.onboardMode || !b.writable || !b.canReset || !b.revision)return;
    const key=snapshot.deviceKey,slot=b.slot,revision=b.revision;
    const dialog=document.createElement('dialog');
    dialog.className='g502-slot-confirm';
    dialog.innerHTML='<h3></h3><p>Восстановятся заводские настройки выбранного слота, включая имя, чувствительность, кнопки, G-Shift и подсветку. Остальные слоты и профили Центра сохранятся.</p><form method="dialog"><button class="btn" value="cancel" autofocus>Отмена</button><button class="btn" value="reset">Сбросить слот</button></form>';
    const title='Сбросить «'+slotCaption(snapshot,slot)+'»?';
    dialog.querySelector('h3').textContent=title;dialog.setAttribute('aria-label',title);
    dialog.onclose=()=>{
      dialog.remove();
      if(dialog.returnValue!=='reset' || !page || pending)return;
      if(key!==snapshot?.deviceKey || !snapshot.onboardMode || snapshot.bindings?.slot!==slot ||
         snapshot.bindings?.revision!==revision){toast('Слот изменился. Откройте его ещё раз.');return;}
      request('bindingsFactoryReset',{deviceKey:key,slot,revision,confirmed:true});
    };
    page.append(dialog);dialog.showModal();
  }
  function choosingProfile(){
    return ['appsSoftwareLua','appsSoftwareEdit','appsSoftwareSelect','bindingsRead','bindingsMode','bindingsFactoryReset','bindingsSlotLights'].includes(pending);
  }
  function request(action,fields = {}) {
    if(choosingProfile())return;
    const bridge = window.chrome?.webview;
    const id = ++requestId;
    pending = action;
    paint();
    try {
      if (!bridge) throw new Error();
      const selected=['setDpi','setReportRate','setLight'].includes(action)?softwareEditor(snapshot):null;
      const slot=snapshot?.onboardMode===true && action!=='bindingsMode' && action!=='read'?snapshot.bindings?.slot:undefined;
      bridge.postMessage({command:'g502', action, requestId:id, panel:view, profileId:selected?.id, slot, ...fields});
    } catch {
      window.__g502Result({requestId:id, error:'Не удалось связаться с Центром управления.'});
    }
  }

  let liveDpiSample=null;
  window.__g502Dpi=(key,value,stamp)=>{
    if(!page || view!=='mouse' || !Number.isInteger(value) || value<=0 || !Number.isFinite(stamp) ||
       snapshot?.deviceKey && snapshot.deviceKey!==key || liveDpiSample?.key===key && liveDpiSample.stamp>=stamp)return;
    liveDpiSample={key,value,stamp};
    if(snapshot?.deviceKey!==key || (snapshot.dpiStamp||0)>stamp)return;
    snapshot.dpi=value;snapshot.dpiStamp=stamp;
    page.querySelector('[data-dpi]').textContent=value+' DPI';
    const editor=page.querySelector('[data-dpi-stages]');
    if(!editor.hidden)editor.showLiveDpi?.(value);
    const form=page.querySelector('[data-dpi-form]');
    if(!form.hidden && !form.contains(document.activeElement)){
      const track=form.querySelector('[data-live-dpi]');
      track.value=Math.max(0,snapshot.dpiValues.indexOf(value));
      track.setAttribute('aria-valuetext',value+' DPI');
      form.querySelector('[data-new-dpi]').value=value;
      validateEdits();
    }
  };
  let liveCharge=null;
  window.__g502Charge = (key,charge) => {
    if(!page || !charge || snapshot?.deviceKey && snapshot.deviceKey!==key)return;
    if(liveCharge?.key===key && liveCharge.value.stamp>charge.stamp)return;
    liveCharge={key,value:charge};
    if(snapshot?.deviceKey===key && !(snapshot.charge?.stamp>charge.stamp)){
      snapshot.charge=charge;
      renderG502Charge(page,snapshot);
      if(view==='mouseDevice')renderG502Power(page,snapshot);
    }
  };
  window.__g502Result = result => {
    if (!page || result?.requestId !== requestId) return;
    result.confirmedDpi??=result.dpi;
    if(result.connected && liveDpiSample?.key===result.deviceKey && liveDpiSample.stamp>(result.dpiStamp||0)){
      result.dpi=liveDpiSample.value;result.dpiStamp=liveDpiSample.stamp;
    }else if(liveDpiSample?.key!==result.deviceKey)liveDpiSample=null;
    const same=snapshot?.deviceKey && result.deviceKey===snapshot.deviceKey && pending!=='read';
    if (same && result.update?.state === 'downloaded' && snapshot.update &&
        result.firmware === snapshot.firmware && result.receiverFirmware === snapshot.receiverFirmware) {
      result.update = {...snapshot.update, downloadedFile:result.update.downloadedFile};
    }
    if(same && result.onboardMode===snapshot.onboardMode){
      const b=result.bindings;
      if(b && !b.slotNames && snapshot.bindings?.slotNames && b.slots?.length===snapshot.bindings.slotNames.length){
        b.slotNames=[...snapshot.bindings.slotNames];
        b.slotNames[b.slot-1]=b.slotName;
      }
      const changedEditor=pending==='appsSoftwareEdit' || pending==='appsSoftwareSelect' ||
        (result.apps && snapshot.apps?.softwareEditing?.id!==result.apps.softwareEditing?.id);
      for(const key of ['bindings','apps','lights','update'])
        if(!result[key] && (key==='update' || !changedEditor && (view!=='mouseDevice' || !result.operationError)))result[key]=snapshot[key];
    }
    if(same && !pending.startsWith('setWindows') && result.windowsLighting === undefined)
      result.windowsLighting=snapshot.windowsLighting;
    if(result.connected && liveCharge?.key===result.deviceKey && liveCharge.value.stamp>(result.charge?.stamp??0))result.charge=liveCharge.value;
    else liveCharge=null;
    const completed=pending;
    snapshot = result;
    pending = '';
    if(!result.error && !result.operationError && result.connected){
      if(completed==='bindingsMode' && view!=='mouseDevice'){
        request('read');return;
      }
      if(completed==='bindingsSlotLights' && result.lights?.slot && result.bindings?.slot===result.lights.slot)
        toast('Подсветка сохранена в слоте '+result.bindings.slot+'.');
      if(completed==='bindingsFactoryReset' && result.bindings){
        page.querySelector('[data-dpi-stages]')?.removeAttribute('data-identity');
        window.medvedG502Lights.reset();
        toast('Слот '+result.bindings.slot+' сброшен до заводских настроек.');
      }
    }
    if(result.connected || !result.error)window.medvedDeviceNavigation?.mouse?.(result);
    paint();
    if(deferredView!==null){
      const next=deferredView;deferredView=null;
      if(!result.operationError && !result.error){navigate(next);return;}
    }
    if (readLightingAfterRequest && view === 'mouseLights') {
      readLightingAfterRequest = false;
      request('read');
    }
  };
  function selectLightingTab(tab) {
    if(!page || view!=='mouseLights' || lightingTab===tab)return;
    lightingTab=tab;paint();
  }
  window.__g502WindowsChanged=(key,policy)=>{
    if(!page || view!=='mouseLights' || !key || snapshot?.deviceKey!==key)return;
    if(pending){readLightingAfterRequest=true;return;}
    if(policy?.revision && policy.revision===snapshot.windowsLighting?.revision)return;
    const previous=snapshot.windowsLighting;
    snapshot.windowsLighting=policy;
    if(previous?.enabled!==policy?.enabled || previous?.globalEnabled!==policy?.globalEnabled || previous?.known!==policy?.known)
      request('read');
    else paint();
  };
  window.__g502DevicesChanged = (asleep=false) => {
    if (!page) return;
    if (asleep && pending && pending!=='read') return;
    liveDpiSample=null;
    liveCharge=null;
    ++requestId;
    clearTimeout(deviceTimer);
    if(asleep){
      snapshot={connected:false,asleep:true,model:snapshot?.model};
      readLightingAfterRequest=false;
      pending='';
      paint();
      return;
    }
    snapshot = null;
    pending = 'read';
    paint();
    deviceTimer = setTimeout(() => { if (page) request('read'); },200);
  };
  window.__g502ProfileChanged = () => {
    if(page && !pending && !snapshot?.asleep && !window.medvedG502Lights.hasSlotDraft())request('read');
  };

  const previousNavigate = navigate;
  navigate = function(view) {
    if(page && choosingProfile()){
      deferredView=view;return;
    }
    if (view!=='mouseBindings')window.medvedG502Bindings.detach();
    if (page && view!=='mouse')page.querySelector('[data-dpi-stages]')?.dpiObserver?.disconnect();
    if (view !== 'mouseLights') { readLightingAfterRequest=false; window.medvedG502Lights.reset(); }
    if (page && !views.has(view)) {
      liveDpiSample=null;
      page = null;
      snapshot = null;
      pending = '';
      clearTimeout(deviceTimer);
      window.chrome?.webview?.postMessage({command:'g502',action:'close',requestId:++requestId});
    }
    return previousNavigate(view);
  };
  function render(body,selected) {
    if (page?.isConnected && body.contains(page) && view===selected) return;
    view=selected;
    clearTimeout(deviceTimer);
    if(snapshot?.connected){
      // The model, power and transport belong to the same mouse on every tab.
      // Bindings, editor profiles and lighting drafts belong to the tab that read them.
      snapshot={...snapshot,bindings:null,apps:null,lights:null,windowsLighting:undefined,operationError:null};
    }else snapshot=null;
    body.innerHTML = content;
    page = body.querySelector('#g502Page');
    page.dataset.mouseView=selected;
    const profilePicker=page.querySelector('[data-edit-profile]');
    profilePicker.onchange=()=>{
      if(pending && pending!=='read')return;
      if(snapshot?.onboardMode===true){
        const slot=Number(profilePicker.value);
        if(snapshot.bindings?.slots?.includes(slot))
          request('bindingsRead',{deviceKey:snapshot.deviceKey,slot});
      }else if(softwareEditor(snapshot))
        request('appsSoftwareEdit',{deviceKey:snapshot.deviceKey,profileId:profilePicker.value||null});
    };
    if(selected!=='mouseDevice'){
      page.querySelector('[data-editor-bar]').prepend(page.querySelector('.g502-mode-choice'));
      page.querySelector('[data-slot-defaults]').onclick=confirmSlotReset;
    }
    if(selected==='mouseDevice'){
      const overview=page.querySelector('.g502-overview');
      const portrait=overview.querySelector('[data-portrait]');
      const details=document.createElement('div');
      details.className='medved-device-details g502-device-details';
      overview.classList.add('medved-device-showcase');
      portrait.classList.add('medved-device-portrait');
      for(const section of ['model-card','energy','fw-card','mode-card','device-settings'])
        details.append(overview.querySelector('[data-'+section+']'));
      details.querySelector('[data-model-card]').after(window.medvedIdleLighting('mouse'));
      overview.append(portrait,details);
      details.querySelector('[data-charge-place]').append(details.querySelector('[data-charge]'));
    }
    for(const [key,value] of [['host',0],['memory',1]]){
      page.querySelector('[data-mode-'+key+']').onclick=()=>{
        if(!pending && canChooseMode(snapshot,value===1))
          request('bindingsMode',{deviceKey:snapshot.deviceKey,value});
      };
    }
    page.querySelector('[data-read]').onclick = () => request('read',{retryMode:true});
    page.querySelector('[data-check]').onclick = () => request('check');
    page.querySelector('[data-download-mouse]').onclick=()=>request('downloadMouse',{deviceKey:snapshot.deviceKey});
    page.querySelector('[data-install-receiver]').onclick=()=>request('installReceiver',{deviceKey:snapshot.deviceKey});
    const lightingTabs=[...page.querySelectorAll('[data-light-tab]')];
    for(const tab of lightingTabs){
      tab.onclick=()=>selectLightingTab(tab.dataset.lightTab);
      tab.onkeydown=event=>{
        if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;
        event.preventDefault();
        const available=lightingTabs.filter(t=>!t.disabled);
        const next=event.key==='Home'?available[0]:event.key==='End'?available[available.length-1]:
          available[(available.indexOf(tab)+(event.key==='ArrowRight'?1:-1)+available.length)%available.length];
        next.focus();next.click();
      };
    }
    page.querySelector('[data-download-receiver]').onclick = () => {
      if (!pending && snapshot?.connected && snapshot.deviceKey && snapshot.update?.canDownloadReceiver === true)
        request('downloadReceiver',{deviceKey:snapshot.deviceKey});
    };
    page.querySelector('[data-install-official]').onclick = () => {
      if (!pending && snapshot?.connected && snapshot.deviceKey && snapshot.update?.canInstall === true)
        request('installOfficial',{deviceKey:snapshot.deviceKey});
    };
    page.querySelector('[data-new-dpi]').oninput = validateEdits;
    const liveDpi=page.querySelector('[data-live-dpi]');
    liveDpi.oninput=()=>{
      const dpi=snapshot?.dpiValues?.[Number(liveDpi.value)];
      if(!dpi || pending)return;
      page.querySelector('[data-new-dpi]').value=dpi;
      liveDpi.setAttribute('aria-valuetext',dpi+' DPI');
      validateEdits();
    };
    liveDpi.onchange=()=>{const fields=currentEdit('setDpi');if(fields)request('setDpi',fields);};
    page.querySelector('[data-new-rate]').onchange = validateEdits;
    for (const [selector, action] of [['[data-dpi-form]','setDpi'],['[data-rate-form]','setReportRate']]) {
      page.querySelector(selector).onsubmit = event => {
        event.preventDefault();
        const fields = currentEdit(action);
        if (fields) request(action,fields);
      };
    }
    request('read');
  }
  let mouseModel;
  function selector(snapshot,button,status){
    if(typeof snapshot?.connected !== 'boolean')return;
    const model = String(snapshot.model || 'G502').replace(/\s+(?:Wireless\s+|Wired\s+)?Gaming Mouse$/i,'');
    status('mouse',model,snapshot.connected);
    if(snapshot.connected && window.medvedG502Bindings?.portrait && model !== mouseModel){
      button.querySelector('.device-selector-icon').replaceChildren(window.medvedG502Bindings.portrait(model,true));
      mouseModel=model;
    }
  }
  return {selector};
})();
