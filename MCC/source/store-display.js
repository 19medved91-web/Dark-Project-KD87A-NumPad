const displayShop=(()=>{
  const designs=[
    {id:'animation', themeId:5, name:'Анимация', version:'0.0.1', description:'GIF или до 69 картинок. Самостоятельное воспроизведение на KD.'},
    {id:'clock', themeId:3, name:'Часы', version:'0.0.32', description:'Крупные часы с календарём, настраиваемым фоном и индикаторами клавиш.'},
    {id:'bear', themeId:1, name:'Медведь рассвет', version:'0.0.90', description:'Медведь с анимированными глазами, часы и дата.'},
    {id:'base', themeId:2, name:'Медведь вечер', version:'0.2.28', description:'Медведь, часы Times New Roman и красная линия на всю ширину панели.'},
    {id:'daisy', themeId:4, name:'Ромашка', version:'0.0.8', description:'Лесная тема с часами, индикаторами и анимациями в зелёных и светлых тонах.'}
  ];
  const clockFields=[['clock','Время'],['date','Дата'],['weekday','День недели']];
  const savedClock=storeClockStorage.saved;
  const clockSettings={
    fonts:{...savedClock.fonts},
    fontFiles:{...savedClock.assets},
    colors:{...savedClock.colors},
    image:savedClock.assets?.background??null
  };
  const fontRequests=new Map();
  const appliedFonts={};
  const savingAssets=new Set();
  let fontFileTarget=null;
  let requestSequence=0, backgroundRequest=null;
  let body=null, frame=null, loadTimeout=null, previewReads=null, ready=false;
  let exportReady=false, install=null, installStatus={message:'',error:false};
  let selected=0, profile=1, flashConnected=false, backlightLevel=5, muted=false;
  let chosen=0, editor=false;
  const isClock=()=>designs[selected].id==='clock';
  const isAnimation=()=>designs[selected].id==='animation';
  let animationInfo=null,animationBusy=false,animationRequest=0,clockResetting=false;
  function animationAction(action){
    if(!window.chrome?.webview)return;
    const fps=Number(body?.querySelector('[data-animation-fps]')?.value??30);
    if(['images','gif','fps'].includes(action)&&(!Number.isInteger(fps)||fps<1||fps>50)){
      const status=body?.querySelector('[data-animation-status]');if(status)status.textContent='Укажите частоту от 1 до 50 кадров/с.';return;
    }
    animationRequest=++requestSequence;
    if(action==='preview')animationInfo=null;
    if(action==='release')animationBusy=false;else animationBusy=true;
    window.chrome.webview.postMessage({command:'screenAnimation',action,fps,requestId:animationRequest});
    if(action!=='release')syncInstall();
  }
  window.__nativeScreenAnimationResult=result=>{
    if(result?.requestId!==animationRequest)return;
    animationBusy=false;
    if(result.ok)animationInfo=result.count?result:null;
    if(result.ok&&result.count===0&&body&&isAnimation())showInstall('Выбор анимации сброшен.');
    if(body&&isAnimation()){
      const status=body.querySelector('[data-animation-status]');
      if(status)status.textContent=result.ok?(result.count?result.count+' кадров · '+(result.mode==='gif'?'Время кадров из GIF':'Набор картинок'):'Выберите GIF или набор кадров'):(result.error||result.message||'Не удалось подготовить анимацию.');
      const fps=body.querySelector('[data-animation-fps]');
      if(fps){fps.disabled=result.mode==='gif';if(result.fps)fps.value=result.fps;}
      if(result.ok&&ready)send({type:'animation',id:result.id,delays:result.delays??[]});
      syncInstall();
    }
  };

  function syncInstall(){
    if(!body)return;
    const button=body.querySelector('[data-shop-install]');
    if(!button)return;
    button.disabled=!ready||!exportReady||!!install||clockResetting||(isAnimation()&&(animationBusy||!animationInfo))||
      (isClock()&&(!!backgroundRequest||fontRequests.size>0||savingAssets.size>0));
    body.querySelector('.shop-clock-settings').disabled=!ready||clockResetting||!!(install&&!install.sent);
    const animationSettings=body.querySelector('.shop-animation-settings');
    if(animationSettings)animationSettings.disabled=animationBusy||!!install;
    const reset=body.querySelector('[data-screen-reset]');
    if(reset){
      reset.hidden=!(isClock()||isAnimation());
      reset.disabled=!ready||!!install||animationBusy||clockResetting||!!backgroundRequest||fontRequests.size>0||savingAssets.size>0;
    }
    const refresh=body.querySelector('#lcdRefresh');if(refresh)refresh.hidden=isClock()||isAnimation();
    const status=body.querySelector('#shopInstallStatus');
    status.textContent=installStatus.message;
    status.dataset.error=String(installStatus.error);
  }

  function showInstall(message,error=false){
    installStatus={message,error};
    syncInstall();
  }

  function installError(error,fallback){
    const detail=typeof error?.message==='string'?error.message.trim().slice(0,1000):'';
    return fallback+(detail?' '+detail:'');
  }

  function startInstall(){
    if(!editor||body.querySelector('[data-shop-install]').disabled)return;
    if(!window.chrome?.webview){
      showInstall('Связь с приложением недоступна.',true);
      return;
    }
    const {name,themeId}=designs[selected];
    const themeFormat=window.__medvedStoreThemeFormat;
    if(!themeFormat){
      showInstall('Подключите одну KD с поддержкой загрузки тем.',true);
      return;
    }
    install={requestId:++requestSequence,themeId,name,sent:false,exporting:false,startedAt:performance.now()};
    showInstall('Проверка возможностей KD…');
    try{
      window.chrome.webview.postMessage({command:'storeThemePrepare',requestId:install.requestId,themeId});
    }catch(error){
      install=null;
      showInstall(installError(error,'Не удалось проверить возможности KD.'),true);
    }
  }

  window.__nativeStoreThemePrepareResult=result=>{
    if(!install||install.sent||install.exporting||result?.requestId!==install.requestId)return;
    if(!result.ok||!Number.isInteger(result.themeFormat)||result.themeFormat<1||result.themeFormat>11){
      install=null;
      showInstall(result.message||'KD не подтвердила формат темы.',true);return;
    }
    if(isAnimation()&&result.themeFormat<10){
      install=null;showInstall('Подключённая KD пока не поддерживает загрузку анимаций.',true);return;
    }
    install.connection=result.connection;
    install.themeFormat=result.themeFormat;
    if(isAnimation()){
      if(!result.movieProfiles){sendInstall({nativeAnimation:true});return;}
      install.exporting=true;showInstall('Подготовка профилей анимации…');
      send({type:'exportMovieProfiles',requestId:install.requestId});return;
    }
    if(install.themeId===1&&result.themeFormat===2){sendInstall({preparedBear:true});return;}
    showInstall('Подготовка оформления «'+install.name+'»…');
    install.exporting=true;
    try{
      send({type:'exportTheme',requestId:install.requestId,themeFormat:result.themeFormat});
    }catch(error){
      install=null;
      showInstall(installError(error,'Не удалось начать подготовку оформления.'),true);
    }
  };

  function finishExport(data){
    if(!install||install.sent||!install.exporting||data.requestId!==install.requestId||data.themeId!==install.themeId)return;
    if(typeof data.base64!=='string'||!data.base64){
      install=null;
      const message=typeof data.message==='string'?data.message.trim().slice(0,1500):'';
      showInstall(message||'Не удалось подготовить оформление для KD.',true);
      return;
    }
    sendInstall(isAnimation()?{nativeAnimation:true,profilesBase64:data.base64}:{base64:data.base64});
  }

  function sendInstall(resource){
    const {requestId,themeId,name}=install;
    try{
      window.chrome.webview.postMessage({command:'storeThemeInstall',requestId,themeId,connection:install.connection,...resource});
      install.sent=true;
      showInstall('Установка оформления «'+name+'»…');
    }catch(error){
      install=null;
      showInstall(installError(error,'Не удалось начать установку оформления.'),true);
    }
  }

  window.__nativeStoreThemeResult=result=>{
    if(!install?.sent||result?.requestId!==install.requestId)return;
    const {name,startedAt}=install;
    if(result.done){
      install=null;
      const message=result.message||(result.ok?'Оформление «'+name+'» установлено.':'KD не подтвердила установку оформления.');
      const seconds=((performance.now()-startedAt)/1000).toLocaleString('ru-RU',{maximumFractionDigits:1});
      showInstall(message+(result.ok?' От нажатия '+seconds+' с.':''),!result.ok);
      return;
    }
    const percent=Number.isInteger(result.percent)?' '+result.percent+'%':'';
    showInstall((result.message||'Установка оформления «'+name+'»…')+percent);
  };

  function syncControls(){
    for(const card of body.querySelectorAll('[data-shop-design]')){
      card.setAttribute('aria-pressed',String(Number(card.dataset.shopDesign)===selected));
    }
    const themeName=body.querySelector('[data-screen-theme-name]');
    if(themeName)themeName.textContent=designs[selected].name;
    if(!editor)return;
    for(const button of body.querySelectorAll('[data-shop-profile]')){
      button.disabled=!ready;
      button.setAttribute('aria-pressed',String(Number(button.dataset.shopProfile)===profile));
    }
    const flashButton=body.querySelector('[data-shop-flash]');
    flashButton.disabled=!ready;
    flashButton.setAttribute('aria-pressed',String(flashConnected));
    flashButton.textContent=flashConnected?'Отключить флешку':'Подключить флешку';
    body.querySelector('.shop-levels').disabled=!ready;
    const muteButton=body.querySelector('[data-shop-mute]');
    muteButton.setAttribute('aria-pressed',String(muted));
    muteButton.textContent=muted?'Включить звук':'Без звука';
    muteButton.setAttribute('aria-label',muted?'Включить звук в предпросмотре':'Отключить звук в предпросмотре');
    const animationSettings=body.querySelector('.shop-animation-settings');
    if(animationSettings){animationSettings.hidden=!isAnimation();animationSettings.disabled=!!install||animationBusy;}
    for(const node of body.querySelectorAll('.shop-profile-label,.shop-profile-buttons,[data-shop-flash]'))node.hidden=isAnimation();
    body.querySelector('.shop-levels').hidden=false;
    const settings=body.querySelector('.shop-clock-settings');
    settings.hidden=!isClock();
    const savingBackground=savingAssets.has('background');
    body.querySelector('[data-shop-upload-background]').disabled=savingBackground;
    body.querySelector('[data-shop-reset-background]').disabled=savingBackground||(!clockSettings.image&&!backgroundRequest);
    if(isClock())for(const [target] of clockFields)syncFontControls(target);
    syncInstall();
  }

  function unloadPreview(){
    if(frame&&isAnimation())animationAction('release');
    clearTimeout(loadTimeout);
    frame?.remove();
    frame=null;
    previewReads?.abort();
    previewReads=null;
    ready=false;
    exportReady=false;
    backgroundRequest=null;
    fontRequests.clear();
    fontFileTarget=null;
    if(install&&!install.sent){
      install=null;
      showInstall('Подготовка оформления прервана.');
    }
  }

  function loadPreview(index){
    unloadPreview();
    selected=index;
    profile=1;
    flashConnected=false;
    backlightLevel=5;
    muted=false;
    const design=designs[index];
    body.querySelector('#shopPreviewTitle').textContent=design.name;
    body.querySelector('#shopPreviewDescription').textContent=design.description;
    syncControls();
    if(document.hidden)return;

    const status=body.querySelector('#shopPreviewStatus');
    status.textContent='Загружается предпросмотр…';
    status.hidden=false;
    previewReads=new AbortController();
    frame=document.createElement('iframe');
    frame.title='Предпросмотр «'+design.name+'»';
    frame.tabIndex=-1;
    frame.setAttribute('sandbox','allow-scripts');
    frame.referrerPolicy='no-referrer';
    frame.src='https://medved.local/store/'+design.id+'.html';
    body.querySelector('.shop-display').append(frame);
    loadTimeout=setTimeout(()=>{
      unloadPreview();
      status.textContent='Предпросмотр не загрузился. Выберите интерфейс ещё раз.';
    },12000);
  }

  function send(action){
    frame.contentWindow.postMessage({kind:'medved-store-action',action},'*');
  }

  function updateIndicators(){
    if(!ready||!frame)return;
    const kd=window.__medvedKdLocks??{};
    const system=window.__medvedKeyLocks??{};
    send({type:'indicators',value:{
      win:kd.win??null,caps:kd.caps??system.caps??null,fn:kd.fn??null,
      insert:kd.insert??null,num:system.num??null,numpadConnected:!!state.num
    }});
  }

  function fontSelect(target){
    return body?.querySelector('#shopFont-'+target)??null;
  }

  function syncFontControls(target){
    const pending=fontRequests.has(target)||savingAssets.has(target);
    const select=fontSelect(target),upload=body?.querySelector('#shopUploadFont-'+target);
    if(select)select.disabled=pending;
    if(upload)upload.disabled=pending;
    syncInstall();
  }

  function setFontFileStatus(message,error=false){
    const status=body?.querySelector('#shopFontFileStatus');
    if(!status)return;
    status.textContent=message;
    status.dataset.error=String(error);
  }

  function showUploadedFont(target){
    const file=clockSettings.fontFiles[target];
    if(!file)return;
    const select=fontSelect(target);
    if(!select)return;
    const option=Array.from(select.options).find(item=>item.value==='custom');
    const label='Свой · '+file.name;
    if(option)option.textContent=label;
    else select.add(new Option(label,'custom'));
  }

  async function changeFont(target,value,file=null,saveChoice=true){
    const asset=file??(value==='custom'?clockSettings.fontFiles[target]:null);
    if(value==='custom'&&!asset)return;
    const requestId=++requestSequence;
    const request={requestId,file:saveChoice&&asset instanceof File?asset:null,value,saveChoice};
    fontRequests.set(target,request);
    syncFontControls(target);
    if(asset){
      setFontFileStatus('Загружается шрифт…');
      try{
        const fontFile=await storeClockStorage.readAsset(asset,previewReads.signal);
        if(fontRequests.get(target)===request)send({type:'clockFontFile',target,value:fontFile,requestId});
      }catch(error){
        if(fontRequests.get(target)!==request)return;
        applyFontResult({kind:'medved-store-font-file',target,requestId,ok:false,
          value:appliedFonts[target],message:error.message});
      }
    }else{
      if(saveChoice)setFontFileStatus('');
      send({type:'clockFont',target,value,requestId});
    }
  }

  function saveClockValue(target,field,value){
    storeClockStorage.saveValue(target,field,value).catch(error=>toast(error.message));
  }

  async function saveClockAsset(slot,file){
    savingAssets.add(slot);
    if(body)syncControls();
    const setStatus=slot==='background'?setBackgroundStatus:setFontFileStatus;
    if(body&&ready&&isClock())setStatus('Сохраняется оформление…');
    try{
      const asset=await storeClockStorage.saveAsset(slot,file);
      if(slot==='background')clockSettings.image=asset??null;
      else clockSettings.fontFiles[slot]=asset;
      if(body&&ready&&isClock())setStatus(file?'Сохранено.':'Чёрный фон сохранён.');
    }catch(error){
      if(body&&ready&&isClock())setStatus(error.message,true);
      else toast(error.message);
    }finally{
      savingAssets.delete(slot);
      if(body)syncControls();
    }
  }

  function applyFontResult(data){
    const request=fontRequests.get(data.target);
    if(!request||request.requestId!==data.requestId)return;
    fontRequests.delete(data.target);
    if(data.kind==='medved-store-font-file'){
      if(data.ok&&request.file){
        clockSettings.fontFiles[data.target]=request.file;
        showUploadedFont(data.target);
      }
      setFontFileStatus(data.message,!data.ok);
    }
    appliedFonts[data.target]=data.value;
    clockSettings.fonts[data.target]=data.value;
    const select=fontSelect(data.target);
    if(select)select.value=data.value;
    if(request.saveChoice&&data.value===request.value&&data.ok!==false){
      if(request.file)void saveClockAsset(data.target,request.file);
      else saveClockValue(data.target,'font',data.value);
    }
    syncFontControls(data.target);
  }

  function setBackgroundStatus(message,error=false){
    const status=body?.querySelector('#shopBackgroundStatus');
    if(!status)return;
    status.textContent=message;
    status.dataset.error=String(error);
  }

  async function changeBackground(asset,saveChange=true){
    const requestId=++requestSequence;
    const request={asset,requestId,saveChange};
    backgroundRequest=request;
    setBackgroundStatus(asset?'Загружается изображение…':'');
    syncControls();
    try{
      const file=asset?await storeClockStorage.readAsset(asset,previewReads.signal):null;
      if(backgroundRequest===request)send({type:'clockBackground',value:file,requestId});
    }catch(error){
      if(backgroundRequest!==request)return;
      backgroundRequest=null;
      setBackgroundStatus(error.message,true);
      syncControls();
    }
  }

  function restoreClockSettings(data){
    setFontFileStatus('');
    for(const [target] of clockFields){
      const select=fontSelect(target);
      const fonts=data.fonts[target];
      if(select)select.replaceChildren(...fonts.map(font=>new Option(font.label,font.id)));
      showUploadedFont(target);
      const defaultFont=data.selectedFonts[target];
      appliedFonts[target]=defaultFont;
      const choice=clockSettings.fonts[target];
      const available=fonts.some(font=>font.id===choice)||(choice==='custom'&&clockSettings.fontFiles[target]);
      const value=available?choice:defaultFont;
      if(select)select.value=value;
      syncFontControls(target);
      if(value!==defaultFont)void changeFont(target,value,null,false);

      const colorInput=body.querySelector('#shopColor-'+target);
      const defaultColor=data.selectedColors[target];
      const color=clockSettings.colors[target]??defaultColor;
      if(colorInput)colorInput.value=color;
      if(color!==defaultColor)send({type:'clockColor',target,value:color});
    }
    if(clockSettings.image)void changeBackground(clockSettings.image,false);
    else setBackgroundStatus('');
  }

  async function resetScreenTheme(){
    const button=body?.querySelector('[data-screen-reset]');
    if(!button||button.disabled)return;
    if(isAnimation()){animationAction('reset');return;}
    if(!isClock())return;
    const owner=body,themeIndex=selected;
    clockResetting=true;syncInstall();
    try{
      await storeClockStorage.reset();
      clockSettings.fonts={};clockSettings.fontFiles={};clockSettings.colors={};clockSettings.image=null;
      if(body===owner&&isClock()){
        loadPreview(themeIndex);
        showInstall('Стандартное оформление восстановлено.');
      }
    }catch(error){showInstall(installError(error,'Не удалось сбросить оформление.'),true);}
    finally{clockResetting=false;syncInstall();}
  }

  function onClick(event){
    const button=event.target.closest('button');
    if(!button)return;
    if(button.hasAttribute('data-shop-design')){
      const index=Number(button.dataset.shopDesign);
      if(editor)chosen=index;
      if(index!==selected||!frame)loadPreview(index);
    }else if(button.hasAttribute('data-shop-select')){
      chosen=selected;
      navigate('display');
    }else if(button.hasAttribute('data-shop-catalog')){
      navigate('shop');
    }else if(button.hasAttribute('data-screen-reset')){
      void resetScreenTheme();
    }else if(button.hasAttribute('data-shop-install')){
      startInstall();
    }else if(ready&&isAnimation()&&button.dataset.animationLoad){
      animationAction(button.dataset.animationLoad);
    }else if(ready&&button.hasAttribute('data-shop-profile')){
      profile=Number(button.dataset.shopProfile);
      send({type:'keyboardMode',value:profile});
      syncControls();
    }else if(ready&&button.hasAttribute('data-shop-flash')){
      flashConnected=!flashConnected;
      send({type:'flashConnect',value:flashConnected});
      syncControls();
    }else if(ready&&button.dataset.shopBrightness){
      backlightLevel=Math.max(0,Math.min(5,backlightLevel+Number(button.dataset.shopBrightness)));
      send({type:'backlight',level:backlightLevel});
    }else if(ready&&button.dataset.shopVolume){
      send({type:'volume',direction:button.dataset.shopVolume});
    }else if(ready&&button.hasAttribute('data-shop-mute')){
      muted=!muted;
      send({type:'mute',enabled:muted});
      syncControls();
    }else if(ready&&isClock()&&button.hasAttribute('data-shop-upload-background')){
      body.querySelector('#shopBackgroundFile').click();
    }else if(ready&&isClock()&&button.hasAttribute('data-shop-reset-background')){
      changeBackground(null);
    }else if(ready&&isClock()&&button.dataset.shopUploadFont){
      fontFileTarget=button.dataset.shopUploadFont;
      body.querySelector('#shopFontFile').click();
    }
  }

  function onChange(event){
    if(clockResetting)return;
    if(ready&&isAnimation()&&event.target.hasAttribute('data-animation-fps')){
      if(animationInfo&&animationInfo.mode!=='gif')animationAction('fps');return;
    }
    if(!ready||!isClock())return;
    const control=event.target;
    if(control.dataset.shopFont){
      void changeFont(control.dataset.shopFont,control.value);
    }else if(control.dataset.shopColor){
      const target=control.dataset.shopColor;
      clockSettings.colors[target]=control.value;
      saveClockValue(target,'color',control.value);
    }else if(control.id==='shopBackgroundFile'){
      const file=control.files[0];
      control.value='';
      if(file)void changeBackground(file);
    }else if(control.id==='shopFontFile'){
      const file=control.files[0];
      const target=fontFileTarget;
      control.value='';
      fontFileTarget=null;
      if(file&&target&&!fontRequests.has(target))void changeFont(target,'custom',file);
    }
  }

  function onInput(event){
    if(clockResetting)return;
    if(!ready||!isClock())return;
    const {shopColor:target}=event.target.dataset;
    if(!target)return;
    const value=event.target.value;
    clockSettings.colors[target]=value;
    send({type:'clockColor',target,value});
  }

  function close(){
    unloadPreview();
    if(body){
      body.removeEventListener('click',onClick);
      body.removeEventListener('change',onChange);
      body.removeEventListener('input',onInput);
    }
    body=null;
  }

  function open(container){
    paint(container,false);
  }

  function openScreen(container){
    paint(container,true);
  }

  function paint(container,editing){
    close();
    body=container;
    editor=editing;
    if(editor)selected=chosen;
    body.innerHTML=`
      ${editor?`<div class="screen-theme-choice">
        <span>Тема экрана</span>
        <strong data-screen-theme-name>${designs[selected].name}</strong>
        <button type="button" class="btn" data-shop-catalog>Магазин</button>
      </div>`:''}
      <section class="card shop-preview" aria-labelledby="shopPreviewTitle">
        <div class="shop-display">
          <p id="shopPreviewStatus" class="shop-loading" role="status">Загружается предпросмотр…</p>
        </div>
        <div class="shop-preview-info">
          <span class="shop-kicker">ПРЕДПРОСМОТР LCD</span>
          <h3 id="shopPreviewTitle"></h3>
          <p id="shopPreviewDescription"></p>
          ${editor?`<button type="button" class="btn active" data-shop-install disabled>Применить на KD</button>
          <p id="shopInstallStatus" class="shop-clock-status" role="status"></p>
          <p class="shop-profile-label">Анимация переключения профилей</p>
          <div class="choice shop-profile-buttons" role="group" aria-label="Профили предпросмотра">
            <button type="button" class="btn" data-shop-profile="1">Профиль I</button>
            <button type="button" class="btn" data-shop-profile="2">Профиль II</button>
            <button type="button" class="btn" data-shop-profile="3">Профиль III</button>
          </div>
          <button type="button" class="btn" data-shop-flash aria-label="Флешка в предпросмотре">Подключить флешку</button>
          <fieldset class="shop-levels" disabled>
            <legend>Индикация на дисплее</legend>
            <div class="shop-level-row" role="group" aria-label="Яркость подсветки">
              <span>Яркость</span>
              <button type="button" class="btn" data-shop-brightness="-1" aria-label="Уменьшить яркость в предпросмотре">−</button>
              <button type="button" class="btn" data-shop-brightness="1" aria-label="Увеличить яркость в предпросмотре">+</button>
            </div>
            <div class="shop-level-row" role="group" aria-label="Громкость">
              <span>Громкость</span>
              <button type="button" class="btn" data-shop-volume="down" aria-label="Уменьшить громкость в предпросмотре">−</button>
              <button type="button" class="btn" data-shop-volume="up" aria-label="Увеличить громкость в предпросмотре">+</button>
            </div>
            <div class="shop-level-row">
              <span>Звук</span>
              <button type="button" class="btn" data-shop-mute aria-pressed="false" aria-label="Отключить звук в предпросмотре">Без звука</button>
            </div>
          </fieldset>
          <fieldset class="shop-animation-settings" hidden>
            <legend>Анимация</legend>
            <div class="choice">
              <button type="button" class="btn" data-animation-load="images">Выбрать кадры</button>
              <button type="button" class="btn" data-animation-load="gif">Выбрать GIF</button>
            </div>
            <label>Кадров в секунду для набора картинок
              <input type="number" class="field" data-animation-fps min="1" max="50" step="1" value="30">
            </label>
            <p class="small">До 69 кадров. Картинки сортируются по номеру в имени. GIF сохраняет свои интервалы кадров. Изображение занимает весь экран.</p>
            <p class="shop-clock-status" data-animation-status role="status">Выберите GIF или набор кадров</p>
          </fieldset>
          <fieldset class="shop-clock-settings" hidden disabled>
            <legend>Оформление часов</legend>
            <div class="shop-clock-fields">
              ${clockFields.map(([target,label])=>`
                <label for="shopFont-${target}">${label}</label>
                <select id="shopFont-${target}" class="field" data-shop-font="${target}" aria-label="Шрифт · ${label}"></select>
                <input id="shopColor-${target}" type="color" value="#ffffff" data-shop-color="${target}" aria-label="Цвет · ${label}">
                <button id="shopUploadFont-${target}" type="button" class="btn" data-shop-upload-font="${target}" aria-label="Загрузить шрифт · ${label}">Свой…</button>`).join('')}
            </div>
            <input id="shopFontFile" type="file" accept=".otf,.ttf,.woff,.woff2" hidden>
            <p id="shopFontFileStatus" class="shop-clock-status" role="status"></p>
            <div class="shop-clock-actions">
              <button type="button" class="btn" data-shop-upload-background>Загрузить фон</button>
              <button type="button" class="btn" data-shop-reset-background>Чёрный фон</button>
              <input id="shopBackgroundFile" type="file" accept="image/*" hidden>
            </div>
            <p id="shopBackgroundStatus" class="shop-clock-status" role="status"></p>
          </fieldset>`:`<button type="button" class="btn active" data-shop-select>Выбрать</button>`}
        </div>
      </section>
      ${editor?`<section class="card screen-device-controls" aria-labelledby="screenDeviceTitle">
        <h3 id="screenDeviceTitle">Дисплей KD</h3>
        <div class="choice">
          <button id="lcdThemeReset" type="button" class="btn" data-screen-reset hidden>Сброс</button>
          <button id="lcdRefresh" type="button" class="btn">Обновить</button>
          <button id="syncTime" type="button" class="btn">Синхронизировать время</button>
        </div>
        <p id="lcdTransferStatus" class="small"></p>
      </section>`:`<div class="shop-catalog" role="group" aria-label="Интерфейсы дисплея">
        ${designs.map((design,index)=>`
          <button type="button" class="card shop-item" data-shop-design="${index}">
            <strong>${design.name}</strong>
            <span class="shop-price">Бесплатно</span>
          </button>`).join('')}
      </div>`}`;
    body.addEventListener('click',onClick);
    body.addEventListener('change',onChange);
    body.addEventListener('input',onInput);
    loadPreview(selected);
  }

  window.addEventListener('message',event=>{
    if(!frame||event.source!==frame.contentWindow||event.origin!=='null')return;
    const data=event.data;
    if(data?.kind==='medved-store-export-ready'&&data.themeId===designs[selected].themeId){
      exportReady=true;
      if(installStatus.exportUnavailable)installStatus={message:'',error:false};
      syncInstall();
    }else if(data?.kind==='medved-store-theme-export'){
      finishExport(data);
    }else if(data?.kind==='medved-store-ready'&&!ready){
      clearTimeout(loadTimeout);
      ready=true;
      body.querySelector('#shopPreviewStatus').hidden=true;
      if(!exportReady&&!install)installStatus={message:'Модуль подготовки оформления недоступен.',error:true,exportUnavailable:true};
      if(isClock())restoreClockSettings(data);
      if(isAnimation())animationAction('preview');
      updateIndicators();
      syncControls();
    }else if(ready&&isClock()&&(data?.kind==='medved-store-font'||data?.kind==='medved-store-font-file')){
      applyFontResult(data);
    }else if(ready&&isClock()&&data?.kind==='medved-store-background'&&backgroundRequest?.requestId===data.requestId){
      const request=backgroundRequest;
      backgroundRequest=null;
      setBackgroundStatus(data.message,!data.ok);
      if(data.ok&&request.saveChange){
        clockSettings.image=request.asset;
        void saveClockAsset('background',request.asset);
      }
      syncControls();
    }
  });
  document.addEventListener('visibilitychange',()=>{
    if(!body)return;
    if(document.hidden)unloadPreview();
    else loadPreview(selected);
  });
  window.addEventListener('medved-key-locks',updateIndicators);
  window.addEventListener('medved-kd-locks',updateIndicators);
  function retry(){if(body&&!frame&&!document.hidden)loadPreview(selected);}
  return {open,openScreen,close,updateIndicators,retry};
})();
