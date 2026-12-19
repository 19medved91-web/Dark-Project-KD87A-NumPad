// The page subscribes while open. All sound controls bind to Windows endpoint IDs.
(() => {
  'use strict';
  if(window.medvedModules?.headphones===false)return;
  const bands = [32,64,125,250,500,1000,2000,4000,8000,16000];
  const presets = {
    medved:'Медведь', flat:'Ровный', bass:'Бас', vocal:'Вокал', rock:'Рок', pop:'Поп',
    classical:'Классика', cinema:'Кино', custom:'Свой I', custom2:'Свой II', custom3:'Свой III'
  };
  const customIds = ['custom','custom2','custom3'];
  const endpoints = {
    output: {title:'Воспроизведение', level:'Громкость наушников', mute:'Без звука'},
    input: {title:'Микрофон (HS5)', level:'Уровень микрофона', mute:'Выключить микрофон'}
  };
  const db = value => (value > 0 ? '+' : '') + value.toFixed(1).replace('.',',').replace('-','−') + ' дБ';
  const validGains = values => Array.isArray(values) && values.length === bands.length &&
    values.every(value => Number.isFinite(value) && value >= -12 && value <= 12);
  const same = (left,right) => left?.length === right?.length && left.every((value,i) => value === right[i]);
  let page = null, audio = null, eq = null, draft = null, eqReady = false;
  let editRevision = 0, editFrame = 0, outgoingEdit = null, editError = '';
  let system = null, systemPending = false;
  let spatial = null, auditionRequest = 0, playing = false, auditionOrigin = null;
  let microphone = null, micState = null, micRevision = 0, micFrame = 0;
  const micBands = [100,300,1000,3000,8000];
  const directions = ['Спереди слева','Спереди по центру','Спереди справа','Справа',
    'Сзади справа','Сзади по центру','Сзади слева','Слева'];
  const dragging = new Map();

  function send(command, fields = {}) {
    const bridge = window.chrome?.webview;
    if (!bridge) return false;
    bridge.postMessage({command,...fields});
    return true;
  }
  function card(target) {
    const labels = endpoints[target];
    const symbol = target === 'output'
      ? '<path d="M3 9h4l5-4v14l-5-4H3z"/><path class="hs5-sound-waves" d="M15.5 8.5a5 5 0 0 1 0 7m3-10a9 9 0 0 1 0 13"/>'
      : '<rect x="9" y="3" width="6" height="12" rx="3"/><path d="M6 11a6 6 0 0 0 12 0m-6 6v4m-3 0h6"/>';
    return `<section class="card hs5-endpoint" data-target="${target}" aria-labelledby="hs5-${target}-title">
      <div class="hs5-identity"><div class="hs5-title-line"><h3 id="hs5-${target}-title">${labels.title}</h3>
        <span class="hs5-connected" data-status role="status"><span></span></span></div>
        ${target === 'output' ? '<p class="hs5-name" data-name></p>' : ''}</div>
      <input id="hs5-${target}-level" data-level type="range" min="0" max="100" step="1" aria-label="${labels.level}" title="${labels.level}" disabled>
      <output for="hs5-${target}-level" data-level-value></output>
      <button type="button" class="btn" data-mute aria-pressed="false"
        aria-label="${target === 'output' ? 'Отключение звука наушников' : 'Отключение микрофона'}" disabled>
        <svg aria-hidden="true" focusable="false" viewBox="0 0 24 24">${symbol}<path class="hs5-mute-slash" d="m3 3 18 18"/></svg></button>
    </section>`;
  }
  function band(hz,index) {
    const short = hz < 1000 ? hz : hz / 1000;
    return `<div class="hs5-band"><output for="hs5-band-${index}">—</output>
      <div class="hs5-track"><input id="hs5-band-${index}" type="range" min="-12" max="12" step="0.1"
        aria-label="${hz} Гц" aria-orientation="vertical" data-band="${index}" disabled></div>
      <label for="hs5-band-${index}">${short} ${hz < 1000 ? 'Гц' : 'кГц'}</label></div>`;
  }
  function paintAudio() {
    const root = page || microphone;
    if (!root) return;
    for (const [target,labels] of Object.entries(endpoints)) {
      const row = root.querySelector(`[data-target="${target}"]`);
      if (!row) continue;
      const endpoint = audio?.[target], ready = endpoint?.connected === true && !!endpoint.id &&
        Number.isFinite(endpoint.level) && endpoint.level >= 0 && endpoint.level <= 100 && typeof endpoint.muted === 'boolean';
      const level = row.querySelector('[data-level]'), value = row.querySelector('[data-level-value]');
      const mute = row.querySelector('[data-mute]'), status = row.querySelector('[data-status]');
      status.title = ready ? 'Подключено' : audio ? 'Недоступно' : 'Поиск…';
      status.firstElementChild.textContent = status.title;
      status.classList.toggle('on',ready);
      const name = row.querySelector('[data-name]');
      if (name) {
        name.textContent = ready ? endpoint.name : audio ? 'Выход HS5 недоступен в Windows.' : '';
        name.title = name.textContent;
      }
      level.disabled = mute.disabled = !ready;
      const dragId = dragging.get(level);
      if (!dragId || !ready || dragId !== endpoint.id) {
        const shown = ready ? Math.round(endpoint.level) : endpoint?.savedLevel;
        level.value = shown ?? 0;
        value.textContent = Number.isFinite(shown) ? level.value + ' %' : '—';
      }
      const muted = ready ? endpoint.muted : endpoint?.savedMuted === true;
      mute.classList.toggle('active',muted);
      mute.setAttribute('aria-pressed',String(muted));
      mute.title = muted ? (target === 'input' ? 'Включить микрофон' : 'Включить звук') : labels.mute;
    }
    const error = root.querySelector('[data-audio-error]');
    error.textContent = audio?.error || '';
    error.hidden = !error.textContent;
  }
  function paintEq() {
    if (!page) return;
    const available = eqReady && !!draft;
    for (const button of page.querySelectorAll('[data-preset]')) {
      const selected = available && button.dataset.preset === draft.preset;
      button.disabled = !available;
      button.classList.toggle('active',selected);
      button.setAttribute('aria-pressed',String(selected));
    }
    for (const slider of page.querySelectorAll('[data-band]')) {
      slider.disabled = !available;
      const label = slider.closest('.hs5-band').querySelector('output');
      if (available) {
        const gain = draft.gains[Number(slider.dataset.band)];
        slider.value = gain;
        label.textContent = db(gain);
        slider.setAttribute('aria-valuetext',label.textContent);
        slider.title = bands[Number(slider.dataset.band)] + ' Гц · ' + label.textContent;
      }
    }
    const reset = page.querySelector('[data-eq-reset]');
    reset.disabled = !available || same(draft.gains, factoryCurve(draft.preset));
    const status = page.querySelector('[data-eq-status]');
    status.textContent = editError || (eqReady ? eq?.Status || '' : 'Чтение настроек эквалайзера…');
    status.hidden = !status.textContent;
  }
  function systemControl(threeD) {
    const label = threeD ? '3D-звук для игр, фильмов и музыки' : 'Включить обработку звука на HS5';
    return `<div class="hs5-system">
      <button type="button" class="hs5-system-toggle" data-system="${threeD ? 'hs5SystemSpatial' : 'hs5SystemEnable'}"
        role="switch" aria-checked="false" aria-describedby="hs5-driver-note" disabled>
        <span>${label}</span><span class="switch" aria-hidden="true"></span></button>
      <p class="hs5-status" data-system-status role="status"></p>
      <p class="hs5-status" id="hs5-driver-note" data-driver-note hidden>Windows запросит разрешение на установку драйвера FxSound. <button type="button" class="btn" data-setup-sound>Установить FxSound</button></p></div>`;
  }
  function settingOn(root) {
    if (system && (!system.available || !system.installed || system.busy))
      return system.enabled && (root === page || system.savedSpatial === true);
    return system?.routed === true && (root === page || system.spatial === true);
  }
  function paintSystem() {
    const root = page || spatial;
    if (!root) return;
    const button = root.querySelector('[data-system]'), on = settingOn(root);
    const busy = systemPending || system?.busy === true || (root === spatial && system?.spatialPending === true);
    button.disabled = !system || busy || !(audio?.output?.connected && audio.output.id && system.available);
    button.setAttribute('aria-checked',String(on));
    button.setAttribute('aria-busy',String(busy));
    button.querySelector('.switch').classList.toggle('on',on);
    root.querySelector('[data-driver-note]').hidden = !system?.available || system.installed === true;
    const setup = root.querySelector('[data-setup-sound]');
    setup.hidden = !on;
    setup.disabled = button.disabled;
    const status = root.querySelector('[data-system-status]');
    let message = system?.status || (!system ? 'Чтение состояния…' : '');
    if (root === spatial && system && busy) message = 'Переключение 3D-звука…';
    status.textContent = message;
    status.hidden = !status.textContent;
  }
  function bindSystem(root) {
    const button = root.querySelector('[data-system]');
    const request = value => {
      if (button.disabled) return;
      systemPending = true;
      paintSystem();
      try {
        if (send(button.dataset.system,{id:audio?.output?.id || '',value})) return;
      } catch { /* The window may close while forwarding the click. */ }
      systemPending = false;
      paintSystem();
      const status = root.querySelector('[data-system-status]');
      status.hidden = false;
      status.textContent = 'Связь с Центром недоступна.';
    };
    button.onclick = () => request(!settingOn(root));
    root.querySelector('[data-setup-sound]').onclick = () => request(true);
    paintSystem();
  }
  window.__nativeHs5System = snapshot => {
    system = snapshot;
    systemPending = false;
    paintSystem();
    if (page) paintEq();
  };
  function attachAudioControls(root) {
    for (const row of root.querySelectorAll('[data-target]')) {
      const target = row.dataset.target, level = row.querySelector('[data-level]');
      level.onpointerdown = () => { if (!level.disabled) dragging.set(level,audio[target].id); };
      level.onpointercancel = () => { dragging.delete(level); paintAudio(); };
      level.onpointerup = () => {
        // The range's change event follows pointerup. Keep its original endpoint ID through that event.
        const id = dragging.get(level);
        setTimeout(() => { if (dragging.get(level) === id) dragging.delete(level); },0);
      };
      level.oninput = () => { row.querySelector('[data-level-value]').textContent = level.value + ' %'; };
      level.onchange = () => {
        const id = dragging.get(level) || audio?.[target]?.id;
        dragging.delete(level);
        if (!level.disabled && id && id === audio?.[target]?.id)
          send('hs5Level',{target,id,value:Number(level.value)});
        else paintAudio();
      };
      row.querySelector('[data-mute]').onclick = () => {
        const endpoint = audio?.[target];
        if (endpoint?.connected && endpoint.id) send('hs5Mute',{target,id:endpoint.id,muted:!endpoint.muted});
      };
    }
  }
  function factoryCurve(id) { return customIds.includes(id) ? Array(10).fill(0) : eq.FactoryGains[id]; }
  function flushEq() {
    if (editFrame) cancelAnimationFrame(editFrame);
    editFrame = 0;
    if (!outgoingEdit) return;
    const message = outgoingEdit;
    outgoingEdit = null;
    if (!send('hs5Equalizer',message)) { editError = 'Связь с Центром недоступна.'; paintEq(); }
  }
  function queueEq(immediate) {
    const slot = customIds.indexOf(draft.preset);
    if (slot >= 0) eq.CustomProfiles[slot] = [...draft.gains];
    else eq.PresetGains[draft.preset] = [...draft.gains];
    editError = '';
    editRevision = Math.max(editRevision + 1, Date.now() * 1000);
    outgoingEdit = {id:audio?.output?.id || '',revision:editRevision,preset:draft.preset,gains:[...draft.gains]};
    if (immediate) flushEq();
    else if (!editFrame) {
      flushEq(); // deliver the first input immediately, merge further moves before the next frame
      editFrame = requestAnimationFrame(flushEq);
    }
    paintEq();
  }
  function flushHs5Changes() {
    flushEq();
    if (micFrame) flushMic();
  }
  window.__hs5ForUpdate=()=>{
    flushHs5Changes();
    return {equalizer:editRevision,microphone:micRevision};
  };
  document.addEventListener('visibilitychange',() => { if (document.hidden) flushHs5Changes(); });
  window.addEventListener('pagehide',flushHs5Changes);
  function attachEqControls() {
    for (const button of page.querySelectorAll('[data-preset]')) button.onclick = () => {
      if (!eq) return;
      const preset = button.dataset.preset;
      const slot = customIds.indexOf(preset);
      flushEq(); // retain the previous slot's pending slider input
      const gains = slot >= 0 ? eq.CustomProfiles[slot] : eq.PresetGains[preset];
      draft = {preset,gains:[...gains]};
      queueEq(true);
    };
    for (const slider of page.querySelectorAll('[data-band]')) {
      slider.oninput = () => {
        if (!draft) return;
        draft.gains[Number(slider.dataset.band)] = Number(slider.value);
        queueEq(false);
      };
      slider.onchange = flushEq;
    }
    page.querySelector('[data-eq-reset]').onclick = () => {
      if (!draft) return;
      draft.gains = [...factoryCurve(draft.preset)];
      queueEq(true);
    };
    page.querySelector('[data-action="hs5SoundSettings"]').onclick = () => send('hs5SoundSettings');
  }
  function paintAudition() {
    const root = spatial;
    if (!root) return;
    for (const button of root.querySelectorAll('[data-listen]'))
      button.disabled = playing || !audio?.output?.connected || !audio.output.id;
    const stop = root.querySelector('[data-stop-listen]');
    if (stop) stop.hidden = !playing;
    const autoplay = root.querySelector('[data-autoplay]');
    if (autoplay) autoplay.hidden = playing;
  }
  function showDirection(index) {
    if (!spatial) return;
    for (const marker of spatial.querySelectorAll('[data-position]')) {
      const current = Number(marker.dataset.position) === index;
      marker.classList.toggle('sounding', current);
      if (current) marker.setAttribute('aria-current','true');
      else marker.removeAttribute('aria-current');
    }
  }
  window.__hs5Direction = (request,index) => {
    if (!spatial || !playing || request !== auditionRequest || !Number.isInteger(index) || !directions[index]) return;
    showDirection(index);
    spatial.querySelector('[data-listen-status]').textContent = directions[index];
  };
  function bindAudition(root) {
    const status = root.querySelector('[data-listen-status]');
    const stop = root.querySelector('[data-stop-listen]');
    for (const button of root.querySelectorAll('[data-listen]')) button.onclick = () => {
      if (button.disabled || !audio?.output?.id) return;
      const kind = button.dataset.listen;
      const request = ++auditionRequest;
      const position = button.dataset.position;
      const moveFocus = stop && document.activeElement === button;
      playing = send('hs5Audition',{request,id:audio.output.id,kind,gains:[],
        ...(position === undefined ? {} : {position:Number(position)})});
      status.textContent = playing ? 'Воспроизведение…' : 'Связь с Центром недоступна.';
      auditionOrigin = playing && stop ? button : null;
      paintAudition();
      if (playing && moveFocus) stop.focus({preventScroll:true});
    };
    if (stop) stop.onclick = () => {
      send('hs5StopAudition',{request:auditionRequest});
      finishAudition(root,'');
      ++auditionRequest;
    };
    paintAudition();
  }
  function finishAudition(root,message) {
    const returnFocus = document.activeElement === root.querySelector('[data-stop-listen]');
    playing = false;
    showDirection(-1);
    root.querySelector('[data-listen-status]').textContent = message;
    paintAudition();
    if (returnFocus && auditionOrigin?.isConnected && !auditionOrigin.disabled) auditionOrigin.focus({preventScroll:true});
    auditionOrigin = null;
  }
  window.__hs5AuditionDone = (request,error) => {
    const root = spatial;
    if (request !== auditionRequest || !root || !playing) return;
    finishAudition(root,error || '');
  };
  window.__nativeHs5State = snapshot => {
    window.medvedDeviceNavigation?.headphones?.(!!snapshot?.output?.connected);
    if (page || spatial || microphone) {
      const previousOutput = audio?.output?.id;
      audio = snapshot;
      if (spatial && playing && (!audio?.output?.connected || audio.output.id !== previousOutput)) {
        send('hs5StopAudition',{request:auditionRequest});
        ++auditionRequest;
        finishAudition(spatial,'');
      }
      paintAudio();
      if (microphone) paintMic();
      paintSystem();
      paintAudition();
    }
  };
  window.__hs5EqError = (revision,error) => {
    if (revision !== editRevision) return;
    editError = String(error); paintEq();
  };
  window.__nativeHs5Eq = (snapshot,revision=0) => {
    if (!page || !snapshot || !Number.isSafeInteger(revision) || revision < editRevision) return;
    eqReady = true;
    if (!validGains(snapshot.Gains) || !Object.hasOwn(presets,snapshot.Preset) ||
        !Array.isArray(snapshot.CustomProfiles) || snapshot.CustomProfiles.length !== customIds.length ||
        !snapshot.CustomProfiles.every(validGains) ||
        !Object.keys(presets).every(id => customIds.includes(id) ||
          (validGains(snapshot.FactoryGains?.[id]) && validGains(snapshot.PresetGains?.[id])))) {
      if (!eq || snapshot.Status) eq = {...eq,Status:snapshot.Status || 'Не удалось прочитать настройки эквалайзера.'};
      paintEq();
      return;
    }
    eq = snapshot;
    editRevision=revision; editError='';
    draft = {preset:eq.Preset,gains:[...eq.Gains]};
    paintEq();
  };
  const previousNavigate = navigate;
  navigate = function(view) {
    if ((page && view !== 'headphones') || (spatial && view !== 'spatial') || (microphone && view !== 'microphone')) {
      flushEq();
      if (micFrame) flushMic();
      microphone = micState = null;
      page = null;
      spatial = null;
      playing = false;
      auditionOrigin = null;
      ++auditionRequest;
      dragging.clear();
      audio = null;
      eqReady = false;
      send('hs5Close');
    }
    return previousNavigate(view);
  };
  function renderDevice(body) {
    if (body.querySelector('#hs5DevicePage')) return;
    const controls = [
      [40, 'USB‑C', 'Зарядка гарнитуры'],
      [100, 'Индикатор', 'Зарядка и подключение'],
      [158, 'MODE · Эквалайзер', 'Переключение встроенных пресетов'],
      [232, 'Подключение', 'Bluetooth и радиоканал 2,4 ГГц'],
      [332, 'Колесо', 'Регулировка громкости'],
      [442, 'Питание', 'Включение и выключение']
    ];
    body.innerHTML = `<section id="hs5DevicePage" class="card medved-device-showcase" aria-labelledby="hs5-guide-title">
      <div class="medved-device-portrait">
        <svg viewBox="108 -1 279 271" role="img" aria-label="Контур гарнитуры HS5 v2, вид в три четверти">
          <defs>
            <linearGradient id="hs5-guide-shell" x2="1" y2="1">
              <stop offset="0" class="hs5-shell-light"/>
              <stop offset=".62" class="hs5-shell-mid"/>
              <stop offset="1" class="hs5-shell-dark"/>
            </linearGradient>
            <linearGradient id="hs5-guide-metal" x2="1" y2="1">
              <stop offset="0" class="hs5-metal-light"/>
              <stop offset="1" class="hs5-metal-dark"/>
            </linearGradient>
          </defs>
          <ellipse cx="246" cy="252" rx="103" ry="8" class="hs5-portrait-shadow"/>
          <g stroke-linecap="round" stroke-linejoin="round">
            <path class="hs5-portrait-shell" d="M150 98C151 60 167 30 196 17C214 8 234 5 248 9C270 13 287 27 298 48C306 63 310 81 310 98L279 98C278 76 268 53 255 42C242 30 225 30 212 36C193 46 184 68 181 98Z"/>
            <path class="hs5-portrait-pad" d="M181 98C182 59 203 27 230 22C254 17 274 34 286 57C293 70 297 83 297 98H279C278 76 268 53 255 42C242 30 225 30 212 36C193 46 184 68 181 98Z"/>
            <path class="hs5-portrait-detail" d="M155 85C160 55 175 32 199 21C215 14 228 12 241 13M188 77C198 45 212 29 234 27C255 25 275 45 286 71"/>
            <path class="hs5-portrait-shell" d="M150 95L182 95L181 119C181 128 175 134 165 136C155 137 149 130 149 121ZM279 97H310L309 114C307 123 303 129 295 130C286 131 279 125 278 116Z"/>
            <path class="hs5-portrait-detail" d="M155 105L155 117M159 109L159 123M163 114L163 121M285 108h2M297 108h2"/>
            <path class="hs5-portrait-detail" d="M162 130C158 138 142 136 142 143C143 150 157 145 162 142M294 127L295 144M302 127C301 135 306 140 306 150"/>
            <path class="hs5-portrait-shell" d="M246 132C258 118 278 118 290 129C304 142 311 164 309 182C308 203 298 222 282 232C270 240 252 239 242 229C229 215 225 192 229 166C231 152 238 140 246 132Z"/>
            <path class="hs5-portrait-pad" d="M239 138C252 120 271 119 284 130C297 143 301 162 298 183C296 204 286 224 270 231C257 236 245 231 238 220C228 203 226 179 231 160C233 151 236 142 239 138Z"/>
            <path class="hs5-portrait-inner" d="M248 150C255 144 267 144 274 151C282 161 284 173 280 187C277 203 269 211 260 209C251 206 246 199 243 186C240 171 242 157 248 150Z"/>
            <path class="hs5-portrait-detail" d="M283 136C293 153 296 176 289 194C285 207 280 216 271 222M249 153C245 162 243 173 246 182"/>
            <path class="hs5-portrait-shell" d="M282 217C291 227 304 234 321 237L339 240C344 242 353 247 354 252C355 255 351 255 347 254L322 250C304 247 288 242 276 230Z"/>
            <path class="hs5-portrait-detail" d="M319 238L317 248M333 244L337 249M337 244L342 250M341 246L346 251"/>
            <path class="hs5-portrait-shell" d="M155 158C165 146 181 130 198 126C216 122 232 131 244 147C259 165 265 186 264 207C262 229 249 244 232 247C211 252 187 244 172 230C158 216 149 196 148 179C147 172 149 164 155 158Z"/>
            <path class="hs5-portrait-pad" d="M169 148C180 138 191 130 204 130C223 130 240 146 250 167C260 190 259 213 249 230C245 238 238 243 230 245C243 231 243 211 237 190C230 170 215 154 200 148C189 143 178 143 169 148Z"/>
            <path class="hs5-portrait-shell" d="M155 163C162 152 174 148 187 149C205 151 222 166 232 184C243 203 244 222 236 235C229 246 215 248 203 244C184 240 166 224 156 206C148 190 147 173 155 163Z"/>
            <path class="hs5-portrait-trim" d="M168 151C189 139 214 154 230 178C245 202 250 221 239 237"/>
            <path class="hs5-portrait-metal" d="M163 134L171 133L169 156C183 160 198 173 215 191C219 195 219 199 215 202C212 205 208 204 205 201C192 185 178 169 163 166C153 164 152 176 158 188C160 192 164 198 165 201L163 205C157 201 152 193 149 185C144 172 147 161 155 157L161 154Z"/>
            <path class="hs5-portrait-detail" d="M167 161C183 165 196 180 208 194M288 130C303 139 310 155 310 170"/>
            <path class="hs5-portrait-trim" d="M306 165L310 167M307 171L310 172M307 176L310 177M307 181L309 182"/>
          </g>
        </svg>
      </div>
      <div class="medved-device-details">
        <h3 id="hs5-guide-title">Dark Project HS5 v2</h3>
        <svg class="hs5-guide-map" viewBox="0 0 482 85" role="img" aria-label="Панель на чашке с пронумерованными кнопками и разъёмом">
          <path class="hs5-map-shell" d="M9 33Q17 14 39 13H424Q451 13 472 30L476 41Q446 52 411 51H54Q29 51 9 44Z"/>
          <path class="hs5-map-seam" d="M17 49Q32 57 53 57H413Q446 56 471 47"/>
          <g class="hs5-map-control">
            <rect x="26" y="27" width="28" height="10" rx="4"/>
            <circle cx="100" cy="32" r="3" class="hs5-map-led"/>
            <rect x="133" y="22" width="50" height="20" rx="10"/>
            <rect x="207" y="22" width="50" height="20" rx="10"/>
            <rect x="290" y="20" width="84" height="24" rx="11"/>
            <circle cx="442" cy="32" r="10"/>
          </g>
          <g class="hs5-map-symbol">
            <path d="M31 32H49M227 27L236 36L232 39V25L236 28L227 36M304 25V39M313 25V39M322 25V39M331 25V39M340 25V39M349 25V39M358 25V39M442 26V32M439 28A5 5 0 1 0 445 28"/>
          </g>
          <text class="hs5-map-mode" x="158" y="32">MODE</text>
          ${controls.map(([x],i) => `
            <path class="hs5-map-leader" d="M${x} 39V62"/>
            <circle class="hs5-map-marker" cx="${x}" cy="70" r="9"/>
            <text class="hs5-map-number" x="${x}" y="70">${i + 1}</text>`).join('')}
        </svg>
        <dl class="hs5-guide-legend">
          ${controls.map(([,label,description],i) => `
            <div class="hs5-guide-item">
              <dt><span class="hs5-guide-index">${i + 1}</span>${label}</dt>
              <dd>${description}</dd>
            </div>`).join('')}
        </dl>
      </div>
    </section>`;
    body.closest('.view-page').scrollTop = 0;
  }
  function render(body) {
    if (page?.isConnected) return;
    body.innerHTML = `<div id="hs5Page">${card('output')}
      <p class="hs5-status hs5-wide" data-audio-error role="status" hidden></p>
      <section class="card hs5-equalizer hs5-wide" aria-labelledby="hs5-eq-title">
        <div class="hs5-card-head"><h3 id="hs5-eq-title">Эквалайзер</h3></div>
        ${systemControl(false)}
        <div class="choice hs5-presets" role="group" aria-label="Пресет эквалайзера">
          ${Object.entries(presets).map(([id,label])=>`<button class="btn" type="button" data-preset="${id}" disabled>${label}</button>`).join('')}</div>
        <div class="hs5-bands">${bands.map(band).join('')}</div>
        <div class="hs5-save-row"><button type="button" class="btn" data-eq-reset disabled>Сбросить пресет</button></div>
        <p class="hs5-status" data-eq-status role="status"></p>
      </section>
      <div class="hs5-windows hs5-wide"><button type="button" class="btn" data-action="hs5SoundSettings">Параметры звука Windows</button></div>
      </div>`;
    page = body.querySelector('#hs5Page');
    body.closest('.view-page').scrollTop = 0;
    attachAudioControls(page);
    attachEqControls();
    bindSystem(page);
    paintAudio();
    paintEq();
    if (!send('hs5Open')) {
      audio = {error:'Связь с приложением недоступна.'};
      paintAudio();
      page.querySelector('[data-eq-status]').textContent = 'Связь с приложением недоступна.';
    }
  }
  function renderSpatial(body) {
    if (spatial?.isConnected) return;
    body.innerHTML = `<section class="card" id="hs5Spatial">${systemControl(true)}
      <section class="hs5-directions" aria-labelledby="hs5-dir-title"><h3 id="hs5-dir-title">Проверка направлений</h3>
        <svg width="0" height="0" class="hs5-speaker-def" aria-hidden="true" focusable="false"><defs>
          <symbol id="hs5-speaker" viewBox="0 0 32 40">
            <rect x="4" y="2" width="24" height="34" rx="4" fill="var(--app-surface-inset)" stroke="currentColor" stroke-width="1.7"/>
            <circle cx="16" cy="10" r="3" fill="none" stroke="currentColor" stroke-width="1.5"/>
            <circle cx="16" cy="24" r="8" fill="none" stroke="currentColor" stroke-width="1.7"/>
            <circle cx="16" cy="24" r="4" fill="currentColor"/>
            <path d="M8 38h4m8 0h4" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>
          </symbol></defs></svg>
        <div class="hs5-position-map" role="group" aria-labelledby="hs5-dir-title">
          ${directions.map((label,i)=>`<button type="button" class="btn" data-listen="spatial" data-position="${i}" disabled><svg aria-hidden="true" focusable="false" viewBox="0 0 32 40"><use href="#hs5-speaker"/></svg><span>${label}</span></button>`).join('')}
          <div class="hs5-listener" aria-label="Слушатель, лицом вперёд" role="img"><svg viewBox="0 0 48 48" aria-hidden="true" focusable="false"><path d="m20 9 4-5 4 5" fill="currentColor"/><g fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M11 28v-4a13 13 0 0 1 26 0v4M14 42c1-5 6-7 10-7s9 2 10 7"/><path d="M17 25c0 5 3 8 7 8s7-3 7-8v-2a7 7 0 0 0-14 0z"/><rect x="9" y="24" width="5" height="9" rx="2"/><rect x="34" y="24" width="5" height="9" rx="2"/></g></svg></div>
        </div><div class="hs5-check-actions">
        <button type="button" class="btn" data-listen="spatial" data-autoplay title="Три круга по восьми направлениям, 48 секунд" disabled><svg aria-hidden="true" focusable="false" viewBox="0 0 16 16"><path d="M3 2.5a.7.7 0 0 1 1.1-.6l9 5.5a.7.7 0 0 1 0 1.2l-9 5.5a.7.7 0 0 1-1.1-.6z"/></svg>Автопроигрывание</button>
        <button type="button" class="btn" data-stop-listen hidden><svg aria-hidden="true" focusable="false" viewBox="0 0 16 16"><rect x="2.5" y="2.5" width="11" height="11" rx="2"/></svg>Остановить</button>
        <span data-listen-status role="status"></span></div></section></section>`;
    spatial = body.firstElementChild;
    bindSystem(spatial);
    bindAudition(spatial);
    if (!send('hs5Open')) spatial.querySelector('[data-listen-status]').textContent = 'Связь с Центром недоступна.';
  }
  function paintMic() {
    if (!microphone) return;
    const root = microphone, s = micState;
    const toggle = root.querySelector('[data-mic-enable]');
    toggle.disabled = !s || s.installing || (!s.enabled && !(audio?.input?.connected && audio.input.id));
    toggle.setAttribute('aria-checked', String(!!s?.enabled));
    toggle.setAttribute('aria-busy', String(!!s?.installing));
    toggle.querySelector('.switch').classList.toggle('on',!!s?.enabled);
    root.querySelector('[data-mic-status]').textContent = s ? s.status || '' : 'Чтение настроек микрофона…';
    const source = root.querySelector('[data-mic-source]');
    source.value = s?.source === 'direct' || s?.source === 'processed' ? s.source : '';
    source.disabled = !s || s.installing || !audio?.input?.connected || !audio.input.id;
    root.querySelector('[data-mic-eq-reset]').disabled = !s || s.gains.every(gain => gain === 0);
    for (const input of root.querySelectorAll('[data-mic-boost],[data-mic-noise],[data-band]')) input.disabled = !s;
    if (!s) return;
    const boost = root.querySelector('[data-mic-boost]');
    boost.value = s.boost;
    root.querySelector('[data-mic-boost-value]').textContent = db(s.boost);
    root.querySelector('[data-mic-noise]').checked = s.noise;
    for (const slider of root.querySelectorAll('[data-band]')) {
      const gain = s.gains[Number(slider.dataset.band)];
      slider.value = gain;
      slider.setAttribute('aria-valuetext',db(gain));
      slider.closest('.hs5-band').querySelector('output').textContent = db(gain);
    }
  }
  function flushMic() {
    if (micFrame) cancelAnimationFrame(micFrame);
    micFrame = 0;
    if (micState && microphone) send('hs5MicConfigure',{revision:micRevision,boost:micState.boost,gains:[...micState.gains],noise:micState.noise});
  }
  function queueMicEdit(immediate = false) {
    micRevision = Math.max(micRevision+1,Date.now()*1000);
    paintMic();
    if (immediate) flushMic();
    else if (!micFrame) micFrame = requestAnimationFrame(flushMic);
  }
  window.__nativeHs5Mic = snapshot => {
    if (!microphone || !snapshot || !Array.isArray(snapshot.gains) || snapshot.gains.length !== micBands.length) return;
    if (micState && snapshot.revision < micRevision)
      snapshot = {...snapshot,boost:micState.boost,gains:micState.gains,noise:micState.noise};
    else micRevision = snapshot.revision;
    micState = snapshot;
    paintMic();
  };
  function renderMicrophone(body) {
    if (microphone?.isConnected) return;
    body.innerHTML = `<div id="hs5Page" class="hs5-microphone">${card('input')}
      <p class="hs5-status hs5-wide" data-audio-error role="status" hidden></p>
      <section class="card hs5-wide">
        <div class="hs5-voice-controls">
        <button type="button" class="hs5-system-toggle" data-mic-enable role="switch" aria-checked="false" disabled><span>Обработка голоса</span><span class="switch" aria-hidden="true"></span></button>
        <p data-mic-status class="hs5-status" role="status"></p>
        <div class="hs5-mic-source">
          <label for="hs5-mic-source">Микрофон для приложений</label>
          <select class="field" id="hs5-mic-source" data-mic-source disabled>
            <option value="" disabled selected>Источник HS5 не подтверждён</option>
            <option value="direct">HS5 — без обработки</option>
            <option value="processed">HS5 — с обработкой</option>
          </select>
        </div>
        <div class="hs5-mic-controls">
          <label for="hs5-mic-boost">Усиление голоса</label><input id="hs5-mic-boost" data-mic-boost type="range" min="0" max="24" step="1" disabled><output for="hs5-mic-boost" data-mic-boost-value>—</output>
        </div>
        <div class="hs5-mic-actions">
          <label class="hs5-mic-noise"><input type="checkbox" data-mic-noise disabled> Автоматическое шумоподавление</label>
          <button type="button" class="btn" data-mic-eq-reset aria-label="Сбросить эквалайзер микрофона" disabled>Сбросить</button>
        </div>
        </div>
        <h3>Эквалайзер микрофона</h3><div class="hs5-bands">${micBands.map(band).join('')}</div>
      </section></div>`;
    microphone = body.firstElementChild;
    body.closest('.view-page').scrollTop = 0;
    attachAudioControls(microphone);
    microphone.querySelector('[data-mic-enable]').onclick = () => {
      if (micState) send('hs5MicEnable',{enabled:!micState.enabled,id:audio?.input?.id || ''});
    };
    microphone.querySelector('[data-mic-source]').onchange = event => {
      const source = event.target.value;
      paintMic();
      if (!event.target.disabled && (source === 'direct' || source === 'processed'))
        send('hs5MicSelect',{source,id:audio.input.id});
    };
    microphone.querySelector('[data-mic-eq-reset]').onclick = () => {
      if (!micState) return;
      micState.gains = micBands.map(() => 0);
      queueMicEdit(true);
    };
    microphone.addEventListener('change',() => { if (micFrame) flushMic(); });
    microphone.addEventListener('input',event => {
      if (!micState) return;
      const el = event.target;
      const noiseToggle = el.hasAttribute('data-mic-noise');
      if (el.hasAttribute('data-mic-boost')) micState.boost = Number(el.value);
      else if (noiseToggle) micState.noise = el.checked;
      else if (el.hasAttribute('data-band')) micState.gains[Number(el.dataset.band)] = Number(el.value);
      else return;
      queueMicEdit(noiseToggle);
    });
    paintAudio(); paintMic();
    if (!send('hs5Open',{view:'microphone'})) {
      audio = {error:'Связь с Центром недоступна.'}; paintAudio();
      microphone.querySelector('[data-mic-status]').textContent = 'Настройки микрофона недоступны.';
    }
  }
  const views = {headphonesDevice:renderDevice, headphones:render, microphone:renderMicrophone, spatial:renderSpatial};
  for(const tab of document.querySelectorAll('#headphoneNav [data-view]'))
    registerModuleView(tab,views[tab.dataset.view]);
})();
