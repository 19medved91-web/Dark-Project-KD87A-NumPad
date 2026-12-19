// The native session starts after detecting a compatible display.
(() => {
  'use strict';
  if(window.medvedModules?.display===false)return;
  const modes={home:'Основной',monitor:'Мониторинг',game:'Игровой',media:'Мультимедиа',music:'Музыкальный',clock:'Часы',custom:'Своя тема'};
  const alerts={volume:'Громкость',mic:'Микрофон',dpi:'Смена DPI',profile:'Смена профиля',battery:'Низкий заряд',devices:'Подключение устройств',track:'Композиция',heat:'Нагрев CPU и GPU'};
  const fonts=['Segoe UI','Arial','Arial Black','Calibri','Cambria','Consolas','Courier New','Georgia','Tahoma','Verdana'];
  const styles={value:'Значение',bar:'Полоса',graph:'График',ring:'Кольцо'};
  const gfx=window.trofeoCanvas, effects=window.medvedMusicModes;
  const keys={...gfx.widgets,text:'Текст'};
  const categorical=new Set(['clock','analog','date','weekday','weather','mic','mouseProfile','kdProfile','track','artist','uptime','logo','cover','text']);
  const storageKey='medved.trofeo.v1', amber='#eabe84';
  const limit=(v,min,max,d)=>Number.isFinite(+v)?Math.min(max,Math.max(min,+v)):d;
  const valid=(v,obj,fallback)=>Object.hasOwn(obj,v)?v:fallback;
  const color=v=>typeof v==='string' && /^#[0-9a-f]{6}$/i.test(v)?v:amber;
  const esc=v=>String(v??'').replace(/[<>"'&]/g,k=>({'<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;','&':'&amp;'})[k]);
  const send=(action,fields={})=>window.chrome?.webview?.postMessage({command:'trofeo',action,...fields});
  const picks=(obj,value)=>Object.entries(obj).map(([k,v])=>'<option value="'+esc(k)+'"'+(String(value)===k?' selected':'')+'>'+esc(v)+'</option>').join('');
  const cleanItem=t=>{
    if(t?.key==='stock'){
      const src=gfx.stockPart(t.part);
      if(!src)throw Error('Неизвестный элемент готового макета.');
      const w=limit(t.w,12,1280,src.w),h=limit(t.h,12,480,src.h);
      return {key:'stock',part:src.part,x:limit(t.x,0,1280-w,src.x),y:limit(t.y,0,480-h,src.y),w,h,
        opacity:limit(t.opacity,0,1,1),inherit:t.inherit!==false,color:color(t.color),allColors:t.allColors===true};
    }
    if(!t||typeof t!=='object'||!Object.hasOwn(keys,t.key))throw Error('Неизвестный виджет.');
    const w=limit(t.w,58,1280,270),h=limit(t.h,32,480,118);
    return {key:t.key,x:limit(t.x,0,1280-w,50),y:limit(t.y,0,480-h,50),w,h,
      kind:t.key==='text'?'text':categorical.has(t.key)?'value':valid(t.kind,styles,'value'),text:String(t.text??'Текст').slice(0,200),
      size:limit(t.size,8,400,48),color:color(t.color),allColors:t.allColors===true&&t.key!=='logo'&&t.key!=='cover',font:fonts.includes(t.font)?t.font:fonts[0],
      opacity:limit(t.opacity,0,1,1),label:t.label!==false,warn:t.warn==null||t.warn===''?null:limit(t.warn,0,100000,null)};
  };
  const presets=[
    ['Рабочий стол','home','#eabe84','Компьютер и устройства'],
    ['Медь','monitor','#ff956a','Графики и датчики'],
    ['Север','game','#88d3f0','Показатели игры'],
    ['Винил','media','#dab5f3','Обложка и плеер'],
    ['Полярная ночь','music','#6cddd2','Зеркальный спектр'],
    ['Утро','clock','#f4bd6d','Время и погода']
  ];
  const layoutNames=Object.fromEntries(presets.map(([name,mode])=>[mode,modes[mode]+' · '+name]));
  layoutNames.custom=modes.custom;
  const initial=[
    {key:'logo',x:52,y:40,w:380,h:120},{key:'clock',x:55,y:178,w:380,h:145,size:118,label:false},
    {key:'date',x:50,y:316,w:390,h:80,size:42,label:false,color:'#f9eddb'},
    ...['cpu','gpu','ram'].map((key,i)=>({key,x:492+i*244,y:65,w:216,h:215,size:40,kind:'ring',warn:92})),
    ...['battery','dpi','volume'].map((key,i)=>({key,x:492+i*244,y:313,w:216,h:108,color:'#f9eddb'}))
  ].map(cleanItem);
  function cleanLayout(src,mode){
    if(!Array.isArray(src)||src.length>48)throw Error('В теме должно быть до 48 слоёв.');
    const result=src.map(cleanItem);
    // Keep size, position, opacity and colour of the old stock slot.
    if(mode==='home')for(const item of result){
      if(item.key==='stock'&&item.part==='home-mic')item.part='home-weather';
    }
    return result;
  }
  function newLayer(key,index,accent){
    const offset=index%7*20;
    return cleanItem(key==='analog'?{key,x:520,y:120,w:240,h:240,color:accent}:
      {key,x:420+offset,y:115+offset,w:345,h:136,color:accent});
  }
  // The editable array and its objects must never alias the factory layout.
  // Earlier versions stored a boolean for the single half-turn option.
  const rotation=value=>+value===1?180:[90,180,270].includes(+value)?+value:0;
  let cfg={layouts:{},mode:'home',accent:amber,accentAllColors:false,rotate:0,brightness:100,economy:false,musicStyle:0,sync:false,
    auto:true,modeOrder:Object.keys(modes),autoModes:{},idle:300,media:'media',rules:[],alerts:{},city:'',items:cleanLayout(initial),heat:90,background:false};
  const nativeData=window.__nativeTrofeo;
  delete window.__nativeTrofeo;
  let storageWarning=nativeData?.warning||'',legacy=false;
  let readOnly=!nativeData||!!(storageWarning&&!nativeData.json),restoring=false,saveWhileRestoring=false;
  try{
    let raw=nativeData?.json;
    if(!readOnly&&raw==null){
      raw=localStorage.getItem(storageKey); // One-time migration only. Leave 1.7.X intact.
      legacy=raw!==null;
    }
    if(nativeData)delete nativeData.json;
    const s=raw==null?null:JSON.parse(raw);
    if(raw!=null&&(!s||typeof s!=='object'))throw Error();
    if(s && typeof s==='object'){
      const items=cleanLayout(s.items);
      if(legacy){delete s.backgroundAsset;s.background=!!s.background;}
      if(s.layouts!=null&&(typeof s.layouts!=='object'||Array.isArray(s.layouts)))throw Error();
      delete s.fps; // Ignore the old display rate without affecting game FPS widgets.
      // Retain explicit board sensor bindings, even if a different backend was last open.
      const saved=s.coolingBySource||{};
      const boardPair=s.sensorProvider==='libre'?[s.fanSource,s.pumpSource]:saved.libre;
      const rpmId=(value,n)=>[value,boardPair?.[n],saved.auto?.[n]].find(id=>typeof id==='string'&&id.startsWith('lhm:'))||'';
      s.fanSource=rpmId(s.fanSource,0);s.pumpSource=rpmId(s.pumpSource,1);
      if(s.fanSource===s.pumpSource)s.pumpSource='';
      delete s.sensorProvider;delete s.coolingBySource;
      const layouts={};
      for(const mode of Object.keys(gfx.layouts)){
        if(s.layouts?.[mode]==null)continue;
        try{layouts[mode]=cleanLayout(s.layouts[mode],mode);}
        catch{readOnly=true;storageWarning='Часть макетов не удалось прочитать. Настройки оставлены без изменений.';}
      }
      cfg={...cfg,...s,auto:true,items,layouts,rotate:rotation(s.rotate),mode:valid(s.mode,modes,'home'),accent:color(s.accent),musicStyle:Math.round(limit(s.musicStyle,0,8,0)),
        brightness:limit(s.brightness,0,100,100),heat:limit(s.heat,50,110,90),
        modeOrder:[...new Set([...(Array.isArray(s.modeOrder)?s.modeOrder:[]).filter(k=>typeof k==='string'&&Object.hasOwn(modes,k)),...Object.keys(modes)])],
        autoModes:Object.fromEntries(Object.keys(modes).map(k=>[k,s.autoModes?.[k]!==false])),
        rules:Array.isArray(s.rules)?s.rules.filter(r=>r&&typeof r.app==='string'&&Object.hasOwn(modes,r.mode)).slice(0,30):[],
        accentAllColors:s.accentAllColors===true,alerts:s.alerts&&typeof s.alerts==='object'?s.alerts:{},city:typeof s.city==='string'?s.city.slice(0,80):''};
    }
  }catch{readOnly=true;storageWarning='Не удалось прочитать настройки панели. Данные оставлены без изменений.';}
  // Preserve the original renderers until a change is actually made. Each editor
  // has its own live copy, independent of the factory and of the user's custom theme.
  const layouts={custom:cfg.items};
  for(const [mode,template] of Object.entries(gfx.layouts))layouts[mode]=cfg.layouts[mode]||cleanLayout(template);
  let editorMode='custom',requestedEditor=null,previewPreset=null;
  const presetAccent=()=>previewPreset?previewPreset[2]:cfg.accent;
  const rows=()=>layouts[editorMode];
  const defaults=mode=>mode==='custom'?initial:gfx.layouts[mode];
  const layerName=it=>it.key==='stock'?gfx.stockPart(it.part).name:it.key==='text'?it.text:keys[it.key];
  const originals=Object.fromEntries(Object.keys(gfx.layouts).map(mode=>[mode,JSON.stringify(cleanLayout(defaults(mode)))]));
  const features={};
  function scanLayout(mode){
    const used=new Set();
    for(const item of layouts[mode]){
      if(!item.opacity)continue;
      if(item.key==='stock'){
        for(const key of gfx.stockPart(item.part).needs)used.add(key);
      }else used.add(item.key);
      if(item.kind==='graph')used.add('history');
      if(item.key==='ramUsed')used.add('ramTotal');
      if(item.key==='vramUsed')used.add('vramTotal');
      if(item.allColors&&!item.inherit)used.add('rainbow');
    }
    if(used.has('volume'))used.add('muted');
    if(used.has('battery'))used.add('mouseCharging');
    features[mode]=used;
  }
  for(const mode of Object.keys(layouts))scanLayout(mode);
  function recordLayout(mode=editorMode){
    const items=layouts[mode];
    if(mode==='custom')cfg.items=items;
    else if(JSON.stringify(items)===originals[mode])delete cfg.layouts[mode];
    else cfg.layouts[mode]=items;
    scanLayout(mode);
  }
  function selectLayout(mode,preset=null){
    previewPreset=preset;
    editorMode=valid(mode,modes,'custom');
    selected=rows().length-1;
    editDrag=null;
  }
  function openEditor(mode,preset=null){
    requestedEditor={mode,preset};
    navigate('trofeoEditor');
  }
  let view='',container=null,selected=cfg.items.length-1,phase='off',present=null,epoch=0,sent=false,problem='',warning=storageWarning;
  let previewVisible=false,showLayoutStatus=false;
  const showingPreview=()=>!!view&&previewVisible&&!document.hidden;
  let metrics={},previous=null,weather='',weatherAt=0,cover=null,coverUrl='',background=null,backgroundUrl='',motion=false;
  let mediaCard={},incomingMedia=mediaCard,mediaPixel=-1;
  let notification='',until=0,slide=false,lastCadence='',dirty=true,latest='',requested=false,editDrag=null,oldStamp=null,oldMode='';
  let lastImage=null, gifDecoder=null, gifFrame=null;
  const makeCanvas=()=>{const c=document.createElement('canvas');c.width=1280;c.height=480;return c;};
  const frame=makeCanvas(), preview=makeCanvas(), wire=makeCanvas();
  // Keep the last good picture on the panel across a temporary GPU reset.
  // Encode a black reference only once, without reading pixels on every frame.
  let blankJpeg=null,skippedFrames=0,retryPictureAt=0;
  const encode=canvas=>canvas.toDataURL('image/jpeg',.9).split(',')[1];
  function blankStockFrame(jpeg,mode){
    if(mode==='custom'||cfg.layouts[mode]||cfg.brightness<=0)return false;
    if(blankJpeg===null){
      const empty=makeCanvas();
      const context=empty.getContext('2d',{alpha:false});
      if(!context||context.isContextLost?.())return true;
      context.fillRect(0,0,empty.width,empty.height);
      blankJpeg=encode(empty)||'';
      empty.width=0;
    }
    return jpeg===blankJpeg;
  }
  function lost(canvas){
    const ctx=canvas.getContext('2d');
    return !ctx||ctx.isContextLost?.()===true;
  }
  function skipFrame(payload){
    dirty=true;
    if(++skippedFrames===1){
      latest='';gfx.releaseBackgrounds();
      send('graphicsLost',{epoch});
    }
    payload.nextMs=skippedFrames<=3?250:2000;
    retryPictureAt=performance.now()+payload.nextMs;
  }
  for(const canvas of [frame,preview,wire])canvas.addEventListener('contextrestored',()=>{
    retryPictureAt=0;gfx.releaseBackgrounds();latest='';invalidate();
  });
  // The host schedules just one outstanding tick. Coalesce UI edits until it arrives.
  function invalidate(){
    dirty=true;
    if(!requested&&(phase==='stream'||showingPreview())){
      requested=true;send('invalidate');
    }
  }
  const logo=new Image();
  logo.onload=()=>{invalidate();paint();};
  logo.src='https://medved.local/brand.png';
  const el=id=>container?.querySelector('#tp-'+id);
  function writeData(fields){
    if(!nativeData||!window.chrome?.webview)throw Error('Хранилище панели недоступно.');
    window.chrome.webview.postMessage({command:'panelData',...fields});
  }
  let settingsRevision=0,importingFile=false;
  function persist(){
    if(readOnly)return;
    if(restoring){saveWhileRestoring=true;return;}
    try{
      writeData({revision:++settingsRevision,json:JSON.stringify(cfg),migrate:legacy,recovered:!!nativeData.recovered});
      legacy=false;
    }catch{report('Не удалось записать настройки панели в Data.');}
  }
  function save(){
    persist();
    invalidate();paint();cadence();status();
  }
  function report(message){
    warning=String(message||'');status();
  }
  // The allow-list applies only to event targets. A manually selected default
  // is always available, even when every automatic target is disabled.
  const allowed=key=>Object.hasOwn(modes,key)&&cfg.autoModes[key]!==false;
  const idleRule=()=>cfg.auto&&cfg.idle>0&&allowed('clock');
  const mediaRule=()=>cfg.auto&&allowed(cfg.media);
  const gameRule=()=>cfg.auto&&allowed('game');
  const appRule=r=>allowed(r.mode);
  function active(){
    if(cfg.auto){
      if(idleRule()&&metrics.idle>=cfg.idle)return 'clock';
      const app=(metrics.foreground||'').toLowerCase();
      const rule=cfg.rules.find(r=>appRule(r)&&r.app.toLowerCase()===app);
      if(rule)return rule.mode;
      if(gameRule()&&metrics.gameActive)return 'game';
      if(mediaCard.playing&&mediaRule())return cfg.media;
    }
    return cfg.mode;
  }
  const editing=()=>view==='trofeoEditor'?editorMode:view==='trofeoMusic'?'music':null;
  const usesMusic=mode=>!!mode&&features[mode].has('music');
  const animatedView=mode=>!!mode&&((cfg.accentAllColors&&(mode!=='custom'||!background))||
    features[mode].has('rainbow'));
  // The screen and editor can show different layouts. Request their union plus
  // enabled notification sources, even when output runs in the tray.
  function measurementNeeds(output,shown){
    if(!output&&!shown)return 0;
    const has=(...keys)=>keys.some(k=>features[output]?.has(k)||features[shown]?.has(k));
    const thermal=cfg.alerts.heat!==false;
    // A single subscription survives automatic layout changes. The card
    // arrives separately from the temperature, volume and device readings.
    const playback=cfg.alerts.track!==false||mediaRule()||has('track','artist','cover','position');
    const devices=has('battery','dpi','kdProfile','mouseProfile')||(cfg.sync&&has('music'))||
      ['battery','devices','dpi','profile'].some(k=>cfg.alerts[k]!==false);
    // Keep the flags in sync with TrofeoMetrics. There is no sampler with an empty mask.
    return (has('fan','pump')?1:0)|
      (thermal||has('cpuTemp','cpuPower')?2:0)|
      (thermal||has('gpuTemp','gpuPower','gpuMHz','vramTotal','vramUsed')?4:0)|
      (has('gpu','vramUsed')?8:0)|
      (has('fps','frameMs')?16:0)|
      (has('diskRead','diskWrite','up','down')?32:0)|
      (cfg.alerts.volume!==false||has('volume')?64:0)|
      (playback?128:0)|
      (cfg.auto&&cfg.rules.some(appRule)?256:0)|
      (has('cpuMHz')?512:0)|
      (has('disk')?1024:0)|
      (has('vramUsed')?4096:0)|
      (has('cpu')?8192:0)|(has('ram','ramUsed','ramTotal')?16384:0)|
      (idleRule()?32768:0)|(has('uptime')?65536:0)|
      (devices?131072:0)|(cfg.alerts.mic!==false||has('mic')?262144:0)|
      (gameRule()?2097152:0);
  }
  let deviceRequests=0,micReadFailed=false;
  function deviceReadWarning(){
    const mask=((deviceRequests&131072)?(metrics.deviceErrors&7):0)|
      ((deviceRequests&262144)&&micReadFailed?8:0);
    if(!mask)return '';
    const t=window.medvedLanguage?.t??(s=>s);
    const failed=[];
    if(mask&1)failed.push(t('состояние HS5'));
    if(mask&2)failed.push(t('данные G502'));
    if(mask&4)failed.push(t('режим подсветки KD87A'));
    if(mask&8)failed.push(t('состояние микрофона HS5'));
    return t('Не удалось получить {0}. Подробности в журнале Центра.').replace('{0}',failed.join(', '));
  }
  function cadence(){
    const output=phase==='stream'?active():null;
    const shown=showingPreview()?(editing()||active()):null;
    const running=!!(output||shown);
    if(!running){requested=false;gfx.releaseBackgrounds();}
    // Return unused 1280x480 surfaces. gfx.draw restores the size before painting.
    if(!output&&frame.width)frame.width=0;
    if(!view&&preview.width)preview.width=0;
    if(wire.width&&(!output||(cfg.rotate!==180&&cfg.brightness===100)))wire.width=0;
    const music=usesMusic(output)||usesMusic(shown);
    const animated=running&&(motion||slide||animatedView(output)||animatedView(shown));
    const needs=measurementNeeds(output,shown);
    if(!(needs&131072))delete metrics.deviceErrors;
    deviceRequests=needs;
    const signature=[music,animated,cfg.economy,needs].join('/');
    if(signature!==lastCadence){
      lastCadence=signature;send('cadence',{music,animated,economy:cfg.economy,needs});
    }
    if(background?.tagName==='VIDEO'){
      if(running&&background.paused)background.play().catch(()=>{});
      else if(!running&&!background.paused)background.pause();
    }
  }
  function values(){
    const desktop=window.__desktop;
    const modern=desktop&&'panelDevices' in desktop;
    const p=modern?desktop.panelDevices:desktop?.presence;
    const kd=modern?p?.profile:desktop?.panelKdProfile;
    const v={...metrics,...mediaCard,weather,forecast,
      weatherCity:cfg.weatherOn?cfg.place?.name:'',
      weatherState:!cfg.weatherOn?'Выключена':weatherPending?'Обновление…':'Нет данных',
      kd:p?.kd,num:p?.num,kdProfile:p?.kd&&Number.isInteger(kd)&&kd>=0&&kd<3?['I','II','III'][kd]:null,
      mic:typeof metrics.micMuted==='boolean'?(metrics.micMuted?'Выключен':'Включён'):null};
    return v;
  }
  function changedView(mode,v,last){
    if(!mode)return false;
    const used=features[mode];
    // Graphs also have to advance during a constant load or a gap in the readings.
    if(used.has('history'))return true;
    for(const key of used){
      if(key==='uptime'){
        if(Math.floor(v.uptime/60)!==Math.floor(last.uptime/60))return true;
      }else if(v[key]!==last[key])return true;
    }
    return false;
  }
  function watch(){
    const v=values();v.mouse=metrics.mouseConnected;
    const last=previous; previous=v;
    if(!last){invalidate();return;}
    const messages=[];
    const note=(type,text)=>{if(cfg.alerts[type]!==false)messages.push(text);};
    const changed=k=>last[k]!=null&&v[k]!=null&&last[k]!==v[k];
    if(changed('volume')||changed('muted')){
      if(v.muted===true)note('volume','Звук выключен');
      else if(Number.isFinite(v.volume))note('volume','Громкость · '+v.volume+' %');
    }
    if(changed('track')&&v.track)note('track',v.track);
    if(changed('mic'))note('mic','Микрофон · '+v.mic);
    if(changed('dpi'))note('dpi',v.dpi+' DPI');
    if(changed('kdProfile'))note('profile','KD87A · Профиль '+v.kdProfile);
    if(changed('mouseProfile'))note('profile','G502 · '+v.mouseProfile);
    for(const [k,n] of Object.entries({kd:'KD87A',num:'NumPad',headphones:'HS5',mouse:'G502'}))
      if(changed(k))note('devices',n+(v[k]?' · Подключение':' · Отключение'));
    if(last.battery>=10&&v.battery!=null&&v.battery<10)note('battery','G502 · Осталось '+v.battery+' %');
    for(const name of ['cpu','gpu']){
      const k=name+'Temp';
      if(v[k]>=cfg.heat&&last[k]<cfg.heat)note('heat',name.toUpperCase()+' · '+v[k]+' °C');
    }
    if(messages.length){notification=messages[messages.length-1];until=performance.now()+3000;slide=true;}
    const mode=active();
    if(messages.length||mode!==oldMode||
       (phase==='stream'&&changedView(mode,v,last))||
       (showingPreview()&&changedView(editing()||mode,v,last)))invalidate();
  }
  function acceptMedia(card){
    if(card.timelineOnly){
      // The cover can still be decoding. Update that same pending item without
      // replacing the current card or changing the active layout.
      if(!incomingMedia.playing)return;
      incomingMedia.position=card.position;
      incomingMedia.duration=card.duration;
      incomingMedia.rate=card.rate;
      incomingMedia.clockAt=performance.now();
      if(incomingMedia===mediaCard){
        if((phase==='stream'&&features[active()].has('position'))||
           (showingPreview()&&features[editing()||active()].has('position')))invalidate();
      }
      return;
    }
    // Commit title and artwork together. A delayed image must not bring back
    // a previous video after a stop or a fast track change.
    const url=card.cover||'';
    const item=incomingMedia=card.playing?{playing:true,track:card.track,artist:card.artist,
      duration:card.duration,position:card.position,rate:card.rate,clockAt:performance.now()}:{};
    const commit=image=>{
      if(item!==incomingMedia)return;
      cover=image;coverUrl=image?url:'';
      mediaPixel=-1;mediaCard=item;
      watch();invalidate();cadence();status();
    };
    if(!url||url===coverUrl){commit(url?cover:null);return;}
    const next=new Image();
    next.onload=()=>commit(next);
    next.onerror=()=>commit(null);
    next.src=url;
  }
  function mediaProgress(now){
    if(!mediaCard.playing||!(mediaCard.duration>0))return null;
    const elapsed=Math.max(0,now-mediaCard.clockAt)/1000;
    return limit((mediaCard.position+elapsed*mediaCard.rate)/mediaCard.duration,0,1,0);
  }
  function style(){
    if(cfg.sync){
      let i=effects.findIndex(v=>v[0]===metrics.keyboardMusic);
      if(i<0&&metrics.mouseConnected!==false)i=effects.findIndex(v=>v[0]===metrics.mouseMusic);
      if(i>=0)return i;
    }
    return cfg.musicStyle;
  }
  const mirrorsPanel=mode=>phase==='stream'&&showingPreview()&&!previewPreset&&
    cfg.rotate!==90&&cfg.rotate!==270&&mode===active();
  function draw(target,mode,timestamp,rotation=0){
    const preset=target===preview&&view==='trofeoEditor'?previewPreset:null;
    gfx.draw(target,mode,values(),{logo,cover,rotation,background:gifFrame||background,
      historyKey:target===preview&&mirrorsPanel(mode)?frame:target,
      accent:preset?preset[2]:cfg.accent,accentAllColors:!preset&&cfg.accentAllColors,timestamp,
      musicStyle:preset&&mode==='music'?7:style(),items:layouts[mode],edited:!!cfg.layouts[mode],notice:performance.now()<until?notification:'',
      progress:mediaProgress(timestamp??performance.now())});
  }
  function paint(rasterOnly=false,timestamp){
    if(!container)return;
    draw(preview,editing()||active(),timestamp);
    if(rasterOnly)return;
    const border=el('selection'),item=rows()[selected];
    if(border){
      border.hidden=!item;
      if(item)Object.assign(border.style,{left:item.x/12.8+'%',top:item.y/4.8+'%',width:item.w/12.8+'%',height:item.h/4.8+'%'});
    }
    preview.style.filter='brightness('+cfg.brightness+'%)';
    const label=el('previewName');
    if(label)label.textContent=view==='trofeoEditor'?layoutNames[editorMode]:modes[editing()||active()];
  }
  // The host keeps these deadlines even when the WebView is hidden in the tray.
  function tick(m){
    requested=false;
    const payload={id:m.tick,epoch};
    try{
      const now=performance.now(),wall=Date.now(),mode=active(),shownMode=editing()||mode;
      const showing=showingPreview(),stream=phase==='stream';
      const has=key=>(stream&&features[mode].has(key))||(showing&&features[shownMode].has(key));
      const weatherNeeded=cfg.weatherOn&&(has('weather')||(showing&&el('weatherLive')?.closest('details')?.open));
      if(weatherNeeded&&wall>=weatherAt){
        loadWeather();
        if(!forecast)dirty=true;
        if(showing)weatherStatus();
      }
      if(notification&&now>=until){notification='';slide=false;dirty=true;cadence();}
      if(motion&&gifDecoder)advanceGif();
      if(m.spectrum)metrics.spectrum=m.spectrum;
      // The hour bar in the default dashboard follows its existing graph samples.
      const period=has('analog')||(has('second')&&!has('history'))?1000:
        has('clock')||has('date')||has('weekday')?60000:0;
      const stamp=period?Math.floor(wall/period):null;
      if(oldStamp!==stamp||mode!==oldMode){dirty=true;oldStamp=stamp;oldMode=mode;}
      // Advance the bar locally only when visible. Neither a clock tick nor
      // a USB keep-alive frame queries the player.
      const progress=has('position')?mediaProgress(now):null;
      const pixel=progress===null?-1:Math.floor(progress*724);
      if(pixel!==mediaPixel){mediaPixel=pixel;dirty=true;}
      const common=dirty||(motion&&!gifDecoder)||slide;
      if(slide&&now>=until-2650){slide=false;cadence();}
      const redraw=common||usesMusic(mode)||animatedView(mode);
      if(showing&&(common||usesMusic(shownMode)||animatedView(shownMode)))paint(!dirty,now);
      // Animated previews keep ticking during a GPU reset. Respect the same
      // retry deadline for the display encoder as for a stationary layout.
      if(stream&&now<retryPictureAt){
        payload.nextMs=Math.ceil(retryPictureAt-now);
        return;
      }
      // One in-flight write, no queue. If data changed, recompute the final frame
      // when the write completes rather than sending the superseded frame.
      if(stream&&m.canSend===false&&redraw)payload.retry=true;
      if(stream&&m.canSend!==false&&(redraw||!latest)){
        const same=mirrorsPanel(shownMode)&&!lost(preview);
        if(!same)draw(frame,mode,now,cfg.rotate);
        const base=same?preview:frame;
        if(lost(base))return skipFrame(payload);
        const transform=cfg.rotate===180||cfg.brightness<100;
        if(transform){
          if(!wire.width)wire.width=1280;
          const c=wire.getContext('2d',{alpha:false});
          if(!c||c.isContextLost?.())return skipFrame(payload);
          c.save();
          if(cfg.rotate===180){c.translate(1280,480);c.rotate(Math.PI);}
          c.drawImage(base,0,0);
          if(cfg.brightness<100){c.fillStyle='rgba(0,0,0,'+(1-cfg.brightness/100)+')';c.fillRect(0,0,1280,480);}
          c.restore();
        }
        const surface=transform?wire:base;
        const jpeg=encode(surface);
        if(!jpeg||lost(surface)||blankStockFrame(jpeg,mode))return skipFrame(payload);
        skippedFrames=0;retryPictureAt=0;
        if(latest!==jpeg){latest=jpeg;payload.jpeg=jpeg;}
      }
      dirty=!!payload.retry;
      // No timer for a still layout without deadlines. Changes to values, assets,
      // display state or user settings explicitly wake the renderer.
      let next=period?period-wall%period:Infinity;
      if(progress!==null&&progress<1&&mediaCard.rate>0){
        const seconds=((pixel+1)/724-progress)*mediaCard.duration/mediaCard.rate;
        next=Math.min(next,Math.max(cfg.economy?6000:1000,seconds*1000));
      }
      if(notification)next=Math.min(next,until-now);
      if(weatherNeeded)next=Math.min(next,weatherAt-wall);
      if(Number.isFinite(next))payload.nextMs=Math.max(1,Math.ceil(next-(performance.now()-now)));
    }catch(e){
      if(phase==='stream'&&(e.name==='InvalidStateError'||[frame,preview,wire].some(c=>c.width&&lost(c)))){
        delete payload.jpeg;
        return skipFrame(payload);
      }
      if(phase==='stream')send('stop');
      report(e.message);
    }
    finally{send('tick',payload);}
  }
  function status(){
    if(!container)return;
    const button=el('power');
    if(button){button.checked=phase==='stream'||phase==='starting';button.disabled=phase==='off'&&!present;}
    const summary=el('status');
    const connection=problem||(phase==='starting'?'Проверка модели…':phase==='stream'?
        (sent?'':'Подготовка первого кадра…'):
        present==null?'Поиск дисплея…':present?'USB обнаружен · Вывод выключен':'Дисплей не подключён');
    if(summary&&summary.textContent!==connection)summary.textContent=connection;
    const extra=el('warning');
    if(extra){
      let text=readOnly&&storageWarning?storageWarning:warning;
      const issue=deviceReadWarning();
      if(issue)text=text?text+' '+issue:issue;
      if(!text&&showLayoutStatus){
        const mode=active();
        text=cfg.auto&&mode!==cfg.mode?'Авторежим «'+modes[mode]+'».':'«'+modes[mode]+'».';
      }
      const hidden=!text;
      if(extra.hidden!==hidden)extra.hidden=hidden;
      if(extra.textContent!==text)extra.textContent=text;
    }
    if(el('currentApp'))el('currentApp').textContent=metrics.foreground?metrics.foreground+'.exe':'—';
    weatherStatus();
    if(el('audioLive'))el('audioLive').textContent=effects[style()][1];
  }
  const providers={auto:'Автоматически',met:'MET Norway',wttr:'wttr.in',aviation:'AviationWeather'};
  const skies={clear:'Ясно',night:'Ясно',partly:'Переменная облачность',cloud:'Облачно',rain:'Дождь',snow:'Снег',storm:'Гроза',fog:'Туман',sleet:'Мокрый снег'};
  cfg.weatherSource=valid(cfg.weatherSource,providers,'auto');
  if(!cfg.place||typeof cfg.place.id!=='string'||typeof cfg.place.name!=='string')cfg.place=null;
  cfg.weatherOn=!!cfg.place&&cfg.weatherOn===true;
  const weatherIntervalMs=()=>(cfg.economy?8:4)*60*60*1000;
  let weatherEconomy=false;
  let weatherId=0,forecast=null,weatherPending=false,weatherMessage='',cityTimer,cityRows=[];
  function cityLabel(p){return [...new Set([p.name,p.region,p.country].filter(Boolean))].join(', ');}
  function weatherControls(){
    const link=(key,label)=>'<button type="button" class="tp-credit" data-act="weatherLink" data-link="'+key+'">'+label+'</button>';
    return '<div class="tp-weather">'+
      switcher('Показывать погоду','id="tp-weatherOn"'+(!cfg.place?' disabled':''),cfg.weatherOn)+
      '<div class="tp-location"><input class="field" id="tp-city" maxlength="100" autocomplete="off" placeholder="Город или город, регион" aria-label="Город" '+
        'value="'+esc(cfg.place?cityLabel(cfg.place):cfg.city)+'" aria-controls="tp-cityList" aria-expanded="false">'+
        '<div id="tp-cityList" hidden></div></div>'+
      line('Источник','<select class="field" id="tp-provider">'+picks(providers,cfg.weatherSource)+'</select>')+
      '<div class="tp-weather-live" id="tp-weatherLive" role="status"></div>'+
      '<p class="tp-sub" id="tp-weatherHint"></p>'+
      group('Данные и условия','<p class="tp-sub">Поиск города работает на компьютере. При включении сервисы получают координаты города и видят IP-адрес. Последние данные хранятся в Data.</p>'+
        '<p class="tp-sub">'+link('met','Условия MET Norway')+' · '+link('wttr','wttr.in')+' · '+link('aviation','NOAA / AviationWeather')+'</p>'+
        '<p class="tp-sub">Прогноз MET Norway и справочник '+link('cities','GeoNames')+' адаптированы для панели по лицензии '+link('license','CC BY 4.0')+'.</p>')+'</div>';
  }
  function weatherStatus(){
    const live=el('weatherLive');if(!live)return;
    const hint=el('weatherHint');
    hint.hidden=cfg.weatherSource==='auto';
    const info={auto:'',
      met:'Прогноз по координатам города на момент обновления.',wttr:'Погода по координатам города.',
      aviation:'Ближайшая сводка за два часа в радиусе 50 км. Температура на станции может отличаться от городской.'};
    if(hint.textContent!==info[cfg.weatherSource])hint.textContent=info[cfg.weatherSource];
    let str=!cfg.place?'Выберите город из списка.':!cfg.weatherOn?'Погода выключена.':
      weatherMessage||(weatherPending?'Получаем погоду…':'Ожидание данных…');
    if(cfg.weatherOn&&forecast){
      const f=forecast;
      const label=f.source==='met'?'Прогноз на ':f.source==='aviation'?'Наблюдение в ':'Получено в ';
      const moment=new Date(f.time*1000).toLocaleTimeString(window.medvedLanguage?.code||'ru-RU',{hour:'2-digit',minute:'2-digit'});
      str=[f.city+'  '+f.temp+' °C',skies[f.sky],providers[f.source],f.station&&f.station+' · '+f.km+' км',
        f.stale?'Сохранено '+cacheTime(f):label+moment,weatherPending?'Обновляем…':''].filter(Boolean).join(' · ');
    }
    if(live.textContent!==str)live.textContent=str;
  }
  function cacheTime(f){
    return new Date(f.stamp*1000).toLocaleString(window.medvedLanguage?.code||'ru-RU',{day:'2-digit',month:'2-digit',hour:'2-digit',minute:'2-digit'});
  }
  function clearForecast(){
    if(weatherPending)send('weatherStop');
    weatherId++;forecast=null;weatherPending=false;weatherAt=0;weather='';weatherMessage='';invalidate();
  }
  function weatherChanged(){
    clearForecast();save();loadWeather();weatherStatus();
  }
  function loadWeather(){
    if(!cfg.weatherOn||(!view&&phase!=='stream')||Date.now()<weatherAt)return;
    weatherAt=Date.now()+weatherIntervalMs();
    weatherEconomy=!!cfg.economy;
    weatherPending=true;
    send('weather',{location:cfg.place.id,provider:cfg.weatherSource,economy:weatherEconomy,request:++weatherId});
  }
  function acceptForecast(m){
    if(m.weatherRequest!==weatherId||!cfg.weatherOn)return;
    const f=m.forecast;
    weatherAt=Math.max(Date.now()+10000,Number(f.next)*1000||Date.now()+weatherIntervalMs());
    if(f.next && weatherEconomy!==!!cfg.economy)weatherAt=0;
    weatherPending=false;
    weatherMessage=f.error||'';
    // Two named places can share the same weather point.
    if(Number.isFinite(f.temp))forecast={...f,city:cfg.place.name};
    else if(forecast&&Date.now()-forecast.stamp*1000<86400000)forecast.stale=true;
    else forecast=null;
    if(forecast){
      const q=forecast;
      q.shortLabel=q.stale?'На '+cacheTime(q):skies[q.sky]||'';
      q.note=[q.station,q.stale?'Сохранено '+cacheTime(q):''].filter(Boolean).join(' · ');
      weather=[q.city+'  '+q.temp+' °C',skies[q.sky],q.note].filter(Boolean).join(' · ');
    }else weather='';
    invalidate();
  }
  function closeCities(){
    clearTimeout(cityTimer);cityRows=[];
    const list=el('cityList');
    if(list){list.hidden=true;list.replaceChildren();el('city').setAttribute('aria-expanded','false');}
  }
  function cityResults(m){
    const input=el('city'),list=el('cityList');
    if(!input||input!==document.activeElement||input.value.trim()!==m.cityQuery)return;
    cityRows=m.cityMatches;
    list.innerHTML=cityRows.map((place,i)=>'<button type="button" data-act="chooseCity" data-index="'+i+'">'+esc(cityLabel(place))+'</button>').join('');
    if(!cityRows.length)list.textContent=m.cityError?'Справочник недоступен.':'Город не найден. Попробуйте другое название.';
    list.hidden=false;input.setAttribute('aria-expanded','true');
  }
  function wireCities(){
    const input=el('city');if(!input)return;
    const parent=input.parentElement,list=el('cityList');
    function suggest(){
      closeCities();
      const query=input.value.trim();
      if(query.length>=2)cityTimer=setTimeout(()=>send('cities',{query}),175);
    }
    input.onfocus=()=>{input.select();if(!cfg.place)suggest();};
    input.oninput=suggest;
    list.onmousedown=e=>{if(e.target.closest('button'))e.preventDefault();};
    parent.onfocusout=e=>{
      if(!parent.contains(e.relatedTarget)){
        closeCities();input.value=cfg.place?cityLabel(cfg.place):cfg.city;
      }
    };
    parent.onkeydown=e=>{
      if(e.key==='Escape'){e.preventDefault();e.stopPropagation();document.activeElement?.blur();closeCities();return;}
      if(!cityRows.length)return;
      const i=Array.prototype.indexOf.call(list.children,document.activeElement);
      if(e.key==='ArrowDown'||e.key==='ArrowUp'){
        e.preventDefault();const step=e.key==='ArrowDown'?1:-1;
        const b=list.children[Math.max(-1,Math.min(cityRows.length-1,i+step))];
        (b||input).focus();
      }else if(e.key==='Enter'&&i<0){e.preventDefault();list.firstElementChild.click();}
    };
  }
  function selectCity(index){
    const choice=cityRows[index];if(!choice)return;
    cfg.place=choice;cfg.city=choice.name;
    el('city').value=cityLabel(choice);el('weatherOn').disabled=false;
    closeCities();weatherChanged();
  }

  function selectCooling(v){
    const sensors=v.rpmSensors;
    if(!sensors?.length){v.fan=v.pump=undefined;return;}
    const pick=(id,other)=>id&&id!==other?.id?sensors.find(s=>s.id===id&&Number.isFinite(s.rpm)):undefined;
    // Reserve both saved channels before using an automatic fallback for either role.
    let fan=pick(cfg.fanSource),pump=pick(cfg.pumpSource,fan);
    fan??=pick(v.fanId,pump);
    pump??=pick(v.pumpId,fan);
    v.fan=fan?.rpm;
    v.pump=pump?.rpm;
  }
  window.chrome?.webview?.addEventListener('message',e=>{
    const m=e.data?.trofeo;if(!m)return;
    if(m.tick){tick(m);return;}
    if(m.sent){
      if(epoch===m.epoch&&!sent){
        sent=true;
        status();
      }
      return;
    }
    if(typeof m.previewVisible==='boolean'){
      previewVisible=m.previewVisible;requested=false;
      if(previewVisible)invalidate();
    }
    if(m.phase){phase=m.phase;epoch=m.epoch;problem='';latest='';skippedFrames=0;retryPictureAt=0;sent=false;requested=false;invalidate();}
    if(m.discoveryOk)problem='';
    if(m.error)problem=m.error;
    if(typeof m.micReadFailed==='boolean')micReadFailed=m.micReadFailed;
    if(m.warning)warning=m.warning;
    if(m.notice)report(m.notice);
    if(m.present!=null){present=m.present;window.medvedDeviceNavigation?.connected('trofeo',present);}
    if(m.cityMatches){cityResults(m);return;}
    if(m.weatherStopped){weatherPending=false;weatherAt=0;weatherId++;}
    if(m.forecast)acceptForecast(m);
    if(m.media){acceptMedia(m.media);return;}
    if(m.metrics){
      metrics={...m.metrics,spectrum:metrics.spectrum};
      selectCooling(metrics);
      watch();
    }
    cadence();status();
  });
  document.addEventListener('visibilitychange',()=>{requested=false;invalidate();cadence();});

  // This store is read only during migration from 1.7.X. Never modify the original.
  async function legacyBackground(){
    const db=await new Promise((ok,fail)=>{
      const req=indexedDB.open('medved-trofeo',1);
      req.onupgradeneeded=()=>req.transaction.abort();
      req.onblocked=()=>fail(Error('База фонов занята.'));
      req.onerror=()=>fail(req.error);req.onsuccess=()=>ok(req.result);
    });
    try{return await new Promise((ok,fail)=>{
      const tx=db.transaction('assets','readonly'),req=tx.objectStore('assets').get('background');
      tx.oncomplete=()=>ok(req.result);tx.onabort=()=>fail(tx.error);
    });}finally{db.close();}
  }
  const checkFile=file=>{
    if(!(file instanceof Blob)||!/^(image\/(jpeg|png|gif|webp)|video\/(mp4|webm))$/.test(file.type)||!file.size||file.size>128*1024*1024)
      throw Error('Выберите PNG, JPEG, WebP, GIF, MP4 или WebM до 128 МБ.');
  };
  let chunkId=0,pendingChunk=null;
  window.chrome?.webview?.addEventListener('message',e=>{
    const reply=e.data?.panelData;
    if(!reply)return;
    if(reply.request==null){if(reply.error)report(reply.error);return;}
    if(pendingChunk?.request!==reply.request)return;
    if(reply.error)pendingChunk.reject(Error(reply.error));else pendingChunk.resolve(reply.asset);
  });
  async function storeBackground(file){
    checkFile(file);
    const size=file.size,type=file.type,step=384*1024;
    let id;
    try{
      for(let offset=0;offset<size;offset+=step){
        const reader=new FileReader(),request=++chunkId;
        const chunk=await new Promise((resolve,reject)=>{
          reader.onerror=()=>reject(reader.error);
          reader.onload=()=>resolve(reader.result.split(',')[1]);
          reader.readAsDataURL(file.slice(offset,offset+step));
        });
        id=await new Promise((resolve,reject)=>{
          const timer=setTimeout(()=>reject(Error('Центр не подтвердил запись фона.')),45000);
          pendingChunk={request,resolve,reject,timer};
          writeData({request,type,size,offset,chunk});
        }).finally(()=>{clearTimeout(pendingChunk.timer);pendingChunk=null;});
      }
      if(!id)throw Error('Файл фона передан не полностью.');
      return {id,type,size,name:file.name||'Фон темы'};
    }catch(error){writeData({cancel:true});throw error;}
  }
  async function restorePanel(){
    if(readOnly)return;
    if(!cfg.background){if(legacy)persist();return;}
    restoring=true;
    let file;
    try{
      if(legacy){
        file=await legacyBackground();
        cfg.backgroundAsset=await storeBackground(file);
      }else{
        const a=cfg.backgroundAsset;
        const response=await fetch(nativeData.prefix+encodeURIComponent(a.id),{credentials:'omit',cache:'no-store'});
        if(!response.ok)throw Error();
        const blob=await response.blob();
        if(blob.size!==a.size)throw Error();
        file=new File([blob],a.name,{type:a.type});
      }
    }catch{
      if(legacy){
        readOnly=true;
        storageWarning='Не удалось перенести фон Trofeo. Настройки 1.7.X сохранены. При следующем запуске Центр повторит перенос.';
        report(storageWarning);
      }else report('Не удалось открыть сохранённый фон.');
    }finally{
      restoring=false;
      if(legacy||saveWhileRestoring)persist();
    }
    if(file)await setBackground(file,false);
  }
  let gifIndex=0,gifNext=0,gifBusy=false,loadingMedia=false;
  // Includes reading a .tmd, media decoding, gaps between chunks and the final save.
  window.__trofeoForUpdate=()=>({
    busy:restoring||importingFile||loadingMedia||!!pendingChunk,revision:settingsRevision
  });
  const gifDurations=[];
  async function advanceGif(){
    const decoder=gifDecoder;
    const now=performance.now();
    if(!decoder||gifBusy||now+1<gifNext)return;
    gifBusy=true;
    try{
      // The panel rate limits presentation, not playback time. Learn individual
      // durations once, then skip expired frames without decoding them again.
      // Rebase after a long pause instead of trying to replay the backlog.
      let start=gifNext&&now-gifNext<250?gifNext:now;
      const count=decoder.tracks.selectedTrack.frameCount;
      const maxSkips=7;
      for(let skipped=0;skipped<=maxSkips;skipped++){
        const index=gifIndex;
        const known=gifDurations[index];
        if(known&&start+known<=now&&skipped<maxSkips){
          start+=known;gifIndex=(index+1)%count;continue;
        }
        const {image:f}=await decoder.decode({frameIndex:index});
        try{
          if(gifDecoder!==decoder)return;
          const duration=Math.max(10,(f.duration||80000)/1000);
          gifDurations[index]=duration;
          gifIndex=(index+1)%count;
          if(start+duration<=now&&skipped<maxSkips){start+=duration;continue;}
          if(!gifFrame)gifFrame=makeCanvas();
          const scale=Math.max(1280/f.displayWidth,480/f.displayHeight);
          const w=f.displayWidth*scale,h=f.displayHeight*scale;
          const ctx=gifFrame.getContext('2d');
          ctx.clearRect(0,0,1280,480);ctx.drawImage(f,(1280-w)/2,(480-h)/2,w,h);
          gifNext=start+duration>now?start+duration:now+duration;
          dirty=true;
          break;
        }finally{f.close();}
      }
    }catch{if(gifDecoder===decoder){motion=false;report('Не удалось декодировать GIF.');cadence();}}
    finally{gifBusy=false;}
  }
  function releaseBackground(){
    if(background?.tagName==='VIDEO'){background.pause();background.removeAttribute('src');background.load();}
    if(backgroundUrl)URL.revokeObjectURL(backgroundUrl);
    gifDecoder?.close();gifDecoder=gifFrame=background=lastImage=null;
    gifDurations.length=0;
    gifIndex=gifNext=0;backgroundUrl='';motion=false;
  }
  async function setBackground(file,store,commit=true){
    if(store&&window.__softwareUpdateClosing?.()){report('Идёт подготовка обновления.');return;}
    if(restoring||loadingMedia){report('Дождитесь загрузки фона.');return;}
    if(store&&readOnly){report(storageWarning||'Хранилище панели недоступно.');return;}
    loadingMedia=true;
    let url='',decoder=null;
    try{
      let node=null;
      if(file){
        checkFile(file);
        url=URL.createObjectURL(file);
        if(file.type.startsWith('video/')){
          node=document.createElement('video');node.muted=true;node.loop=true;node.playsInline=true;
          await new Promise((ok,fail)=>{node.onloadeddata=ok;node.onerror=()=>fail(Error('Видеоформат не поддерживается.'));node.src=url;});
        }else{
          node=new Image();node.src=url;await node.decode();
          if(file.type==='image/gif' && window.ImageDecoder){
            decoder=new ImageDecoder({type:file.type,data:await file.arrayBuffer()});await decoder.tracks.ready;
          }
        }
      }
      if(store)cfg.backgroundAsset=file?await storeBackground(file):null;
      releaseBackground();
      lastImage=file;backgroundUrl=url;url='';background=node;gifDecoder=decoder;decoder=null;
      motion=background?.tagName==='VIDEO'||!!gifDecoder;
      cfg.background=!!file;
      if(el('bgName'))el('bgName').textContent=file?.name||'Фирменный фон';
      if(store){if(commit)save();}else {invalidate();cadence();paint();}
      return true;
    }catch(e){report('Фон не изменён. '+e.message);}
    finally{loadingMedia=false;if(url)URL.revokeObjectURL(url);decoder?.close();}
  }
  async function exportDesign(){
    const items=rows();
    const data={format:items.some(it=>it.key==='stock')?'medved-panel-2':'medved-panel-1',items,accent:presetAccent(),accentAllColors:!previewPreset&&cfg.accentAllColors};
    if(lastImage && lastImage.size<3900000){
      const reader=new FileReader();
      data.background=await new Promise((ok,fail)=>{reader.onload=()=>ok(reader.result);reader.onerror=()=>fail(reader.error);reader.readAsDataURL(lastImage);});
    }else if(lastImage&&!confirm((window.medvedLanguage?.t??(s=>s))('Фон больше 3,9 МБ. Экспортировать только слои и цвета?')))return;
    send('export',{design:JSON.stringify(data)});
  }
  async function importDesign(file){
    const destination=editorMode;
    if(!file||file.size>6000000)throw Error('Файл темы слишком большой.');
    const data=JSON.parse(await file.text());
    if(!['medved-panel-1','medved-panel-2'].includes(data?.format))throw Error('Выберите тему Trofeo в формате .tmd.');
    const items=cleanLayout(data.items,destination);
    let bg=null;
    if(data.background){
      const match=/^data:(image\/(?:jpeg|png|webp|gif)|video\/(?:mp4|webm));base64,/.exec(data.background);
      if(!match)throw Error('Недопустимый формат фона.');
      const bytes=Uint8Array.from(atob(data.background.slice(match[0].length)),c=>c.charCodeAt(0));
      bg=new File([bytes],'Фон темы',{type:match[1]});
    }
    if(loadingMedia||destination!==editorMode||view!=='trofeoEditor'||
      !confirm((window.medvedLanguage?.t??(s=>s))('Заменить макет «'+layoutNames[destination]+'», общий фон и цвет акцента выбранной темой?')))return;
    if(!await setBackground(bg,true,false))return;
    layouts[destination]=items;recordLayout(destination);
    cfg.accent=color(data.accent);cfg.accentAllColors=data.accentAllColors===true;
    if(destination===editorMode){previewPreset=null;selected=items.length-1;}
    save();if(container&&view==='trofeoEditor')render(container,view);
  }
  const btn=(act,text,extra='')=>'<button type="button" class="btn" data-act="'+act+'" '+extra+'>'+text+'</button>';
  const switcher=(label,attr,on)=>'<label class="tp-row kl-enable"><span>'+label+'</span><input type="checkbox" class="switch" role="switch" '+attr+(on?' checked':'')+'></label>';
  const line=(label,html)=>'<label class="tp-row"><span>'+label+'</span>'+html+'</label>';
  const group=(name,body,open=false)=>'<details class="tp-group" '+(open?'open':'')+'><summary>'+name+'</summary>'+body+'</details>';
  const defaultAccent=()=>!cfg.accentAllColors&&cfg.accent.toLowerCase()===amber;
  function colorControl(item){
    const rainbow=item?item.allColors:cfg.accentAllColors;
    const id=item?'tp-layerColor':'tp-accent';
    const size=item&&item.key!=='analog'&&item.key!=='stock';
    const title=!item?'Цвет акцента':size?'Размер и цвет':item.key==='stock'?'Цвет элемента':'Цвет циферблата';
    return '<div class="tp-row tp-color"><div class="tp-actions"><label for="'+id+'">'+title+'</label>'+
      (size?'<input class="field" data-field="size" aria-label="Размер шрифта" type="number" min="8" max="400" value="'+item.size+'">':'')+
      '<input id="'+id+'" type="color" '+(item?'data-field="color"':'data-opt="accent"')+
      ' value="'+(item?item.color:cfg.accent)+'"'+(rainbow?' disabled':'')+'>'+
      (item?'':btn('resetAccent','Сбросить','id="tp-resetAccent" title="Вернуть стандартный цвет акцента"'+
        (defaultAccent()?' disabled':'')))+'</div>'+
      '<label class="tp-rainbow kl-enable"><span class="mode-dot all-colors" aria-hidden="true"></span>Все цвета'+
      '<input type="checkbox" class="switch" role="switch" '+(item?'data-field="allColors"':'id="tp-accentAllColors" data-opt="accentAllColors"')+
      (rainbow?' checked':'')+'></label></div>';
  }
  function economyControl(){
    return switcher('Экономичный режим','data-opt="economy"',cfg.economy);
  }
  // Front elevation of the 6.86" LCD. Case 187.2 x 72.1 mm, glass 8:3.
  // The device page has no canvas or preview subscription of its own.
  const deviceDrawing=`
    <section class="card medved-device-showcase tp-showcase" aria-labelledby="tp-device-title">
      <div class="medved-device-portrait">
        <svg viewBox="0 0 944 368.5" aria-hidden="true">
          <defs>
            <linearGradient id="tp-end" x1="0" x2="1">
              <stop stop-color="currentColor" stop-opacity=".04"/>
              <stop offset=".18" stop-color="currentColor" stop-opacity=".34"/>
              <stop offset=".46" stop-color="currentColor" stop-opacity=".11"/>
              <stop offset="1" stop-color="currentColor" stop-opacity=".02"/>
            </linearGradient>
            <linearGradient id="tp-reflection" x1="0" y1="0" x2=".8" y2="1">
              <stop stop-color="currentColor" stop-opacity=".09"/>
              <stop offset=".63" stop-color="currentColor" stop-opacity="0"/>
            </linearGradient>
          </defs>
          <g stroke="currentColor" stroke-width="1.25" stroke-linejoin="round">
            <rect class="tp-housing" x="4" y="4" width="936" height="360.5" rx="9"/>
            <g stroke="none" fill="url(#tp-end)">
              <path d="M5 13Q5 5 13 5H40V363.5H13Q5 363.5 5 355.5Z"/>
              <path transform="translate(944 0) scale(-1 1)" d="M5 13Q5 5 13 5H40V363.5H13Q5 363.5 5 355.5Z"/>
            </g>
            <path class="tp-trim" fill="none" d="M4 20Q9 15 16 15H928Q935 15 940 20M4 348.5Q9 353.5 16 353.5H928Q935 353.5 940 348.5
              M40 4V364.5M904 4V364.5M4 24Q10 19 17 19H927Q934 19 940 24M4 344.5Q10 349.5 17 349.5H927Q934 349.5 940 344.5"/>
            <rect class="tp-trim" fill="none" x="53" y="26" width="838" height="316.5" rx="1"/>
            <path class="tp-trim" fill="currentColor" fill-opacity=".09" d="M53 26L71 33.875V334.625L53 342.5ZM891 26L873 33.875V334.625L891 342.5Z"/>
            <path fill="currentColor" fill-opacity=".17" stroke="none" d="M53 342.5L71 334.625H873L891 342.5Z"/>
            <rect class="tp-glass" x="71" y="33.875" width="802" height="300.75"/>
            <path fill="url(#tp-reflection)" stroke="none" d="M72 35H872V333.5H72Z"/>
          </g>
        </svg>
      </div>
      <div class="medved-device-details">
        <h3 id="tp-device-title" class="device-showcase-title">Thermalright Trofeo Vision</h3>
        <p class="tp-spec">6,86″ &nbsp;·&nbsp; 1280 × 480 &nbsp;·&nbsp; USB HID</p>
      </div>
    </section>`;
  function displayControls(){
    return line('Поворот','<select class="field" data-opt="rotate">'+picks({0:'0°',90:'90°',180:'180°',270:'270°'},cfg.rotate)+'</select>')+
      line('Яркость изображения','<div class="tp-range"><input type="range" min="5" max="100" step="5" data-opt="brightness" value="'+cfg.brightness+'"><b id="tp-pct">'+cfg.brightness+'%</b></div>')+
      economyControl()+
      '<div class="tp-actions">'+btn('scan','Обновить статус')+'</div>'+
      '<p class="tp-sub">Для автоматического вывода закройте TRCC до запуска Центра. Поворот применяется только к изображению на дисплее.</p>';
  }
  function backgroundControls(){
    return '<div class="tp-row"><b id="tp-bgName">'+esc(lastImage?.name||'Фирменный фон')+'</b><div class="tp-actions">'+
      btn('bg','Выбрать фон')+btn('clearBg','Убрать')+'</div></div>'+
      '<input hidden type="file" id="tp-file" accept="image/png,image/jpeg,image/gif,image/webp,video/mp4,video/webm">'+
      '<p class="tp-sub">Изображение, GIF, MP4 или WebM до 128 МБ. Видео воспроизводится без звука.</p>';
  }
  // The chooser shares the line art and selected state of the music tiles.
  const modeIcons={
    home:'M3 9.5 12 2l9 7.5V20a1 1 0 0 1-1 1h-5v-8H9v8H4a1 1 0 0 1-1-1Z',
    monitor:'M4 3.5h16a2 2 0 0 1 2 2V15a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5.5a2 2 0 0 1 2-2ZM5 11h3l2-4 3 7 2-4h4M12 17v3.5M8 20.5h8',
    game:'M8 6h8c3 0 4 2 5 6l1 5c.5 2.8-2 3.8-4 2l-3.5-3h-5L6 19c-2 1.8-4.5.8-4-2l1-5c1-4 2-6 5-6ZM6 11h4m-2-2v4m7-1h.1m2.4-2h.1',
    media:'M4 4h16q2 0 2 2v12q0 2-2 2H4q-2 0-2-2V6q0-2 2-2ZM10 8l6 4-6 4Z',
    music:'M2 13v-2m4 6V7m4 14V3m4 13V8m4 11V5m4 9v-4',
    clock:'M21.5 12a9.5 9.5 0 1 1-19 0 9.5 9.5 0 1 1 19 0ZM12 6.5V12l4 2.5',
    custom:'M12 2 2 7l10 5 10-5ZM2 12l10 5 10-5M2 17l10 5 10-5',
    edit:'M15 5l4 4M4 16 17 3a2.1 2.1 0 0 1 3 0l1 1a2.1 2.1 0 0 1 0 3L8 20l-5 1ZM13 21h8'
  };
  const modeIcon=key=>'<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="'+modeIcons[key]+'"/></svg>';
  function modeCards(){
    return cfg.modeOrder.map(k=>
      '<button type="button" data-mode="'+k+'" class="btn" aria-pressed="'+(cfg.mode===k)+
      '" title="Сделать макетом по умолчанию — '+modes[k]+'">'+modeIcon(k)+'<span>'+modes[k]+'</span></button>').join('')+
      btn('editMode',modeIcon('edit')+'<span>Редактировать макет</span>');
  }
  function modeRows(){
    const move=(k,up,edge)=>{
      const label=(up?'Поднять':'Опустить')+' макет «'+modes[k]+'»';
      const icon='<svg viewBox="0 0 16 16" aria-hidden="true"><path d="'+(up?'M3 10l5-5 5 5':'M3 6l5 5 5-5')+'"/></svg>';
      return btn(up?'moveUp':'moveDown',icon,'data-layout-id="'+k+'" title="'+label+'" aria-label="'+label+'"'+(edge?' disabled':''));
    };
    return cfg.modeOrder.map((k,i)=>'<div class="tp-mode-row"><label for="tp-allow-'+k+'">'+modes[k]+'</label>'+
      '<div>'+move(k,true,!i)+move(k,false,i===cfg.modeOrder.length-1)+'</div>'+
      '<span class="kl-enable"><input class="switch" type="checkbox" role="switch" data-allow="'+k+'" id="tp-allow-'+k+
      '" aria-label="Автоматическая смена — '+modes[k]+'"'+(allowed(k)?' checked':'')+'></span></div>').join('');
  }
  function refreshTargets(){
    const target=el('ruleMode');
    if(!target)return;
    const available=cfg.modeOrder.filter(allowed),current=target.value;
    target.innerHTML=available.length?picks(Object.fromEntries(available.map(k=>[k,modes[k]])),
      allowed(current)?current:available.includes('game')?'game':available[0]):'<option value="">Нет макетов</option>';
    target.disabled=el('process').disabled=container.querySelector('[data-act="addRule"]').disabled=!available.length;
    container.querySelector('[data-opt="idle"]').disabled=!allowed('clock');
    const media=container.querySelector('[data-opt="media"]');
    for(const option of media.options)option.disabled=!!option.value&&!allowed(option.value);
    media.disabled=!allowed('media')&&!allowed('music');
    rules();
  }
  function moveMode(button){
    const order=cfg.modeOrder,k=button.dataset.layoutId;
    const i=order.indexOf(k),j=i+(button.dataset.act==='moveUp'?-1:1);
    if(i<0||!order[j])return;
    [order[i],order[j]]=[order[j],order[i]];
    el('cards').innerHTML=modeCards();
    el('modeRows').innerHTML=modeRows();
    refreshTargets();
    const arrows=el('modeRows').querySelectorAll('[data-layout-id="'+k+'"]');
    const focus=[...arrows].find(n=>n.dataset.act===button.dataset.act&&!n.disabled)||[...arrows].find(n=>!n.disabled);
    focus?.focus({preventScroll:true});
    save();
  }
  function screen(){
    const auto= switcher('Переключать автоматически','data-opt="auto"',cfg.auto)+
      '<div class="tp-mode-row tp-mode-head"><span>Макет</span><span>Порядок</span><span>Авто</span></div>'+
      '<div id="tp-modeRows">'+modeRows()+'</div>'+
      '<div id="tp-auto" '+(!cfg.auto?'hidden':'')+'>'+
      line('При бездействии','<select data-opt="idle" class="field">'+picks({0:'Не менять',60:'Часы через 1 мин',300:'Часы через 5 мин',900:'Часы через 15 мин',1800:'Часы через 30 мин'},cfg.idle)+'</select>')+
      line('При воспроизведении','<select data-opt="media" class="field">'+picks({'':'Не менять',media:modes.media,music:modes.music},cfg.media)+'</select>')+
      '<p class="tp-sub">Сначала учитывается бездействие, затем правила для программ, игры из Steam, Epic Games и GOG, затем воспроизведение.</p>'+
      '<div id="tp-rules"></div><div class="tp-rule"><input class="field" id="tp-process" placeholder="Например, game.exe" aria-label="Имя программы" maxlength="96">'+
      '<select aria-label="Режим программы" class="field" id="tp-ruleMode"></select>'+btn('addRule','Добавить')+'</div></div>';
    const events=Object.entries(alerts).map(([k,t])=>switcher(t,'data-alert="'+k+'"',cfg.alerts[k]!==false)).join('')+
      line('Порог температуры, °C','<input class="field" type="number" min="50" max="110" data-opt="heat" value="'+cfg.heat+'">');
    return '<h3 id="tp-modesTitle">Макет по умолчанию</h3><div id="tp-cards" class="tp-modes" role="group" aria-labelledby="tp-modesTitle">'+
      modeCards()+'</div>'+colorControl()+
      group('Параметры дисплея',displayControls(),true)+
      group('Фон',backgroundControls())+group('Автоматическая смена',auto)+group('Уведомления',events)+group('Погода',weatherControls());
  }
  function rules(){
    const node=el('rules');if(!node)return;
    node.innerHTML=cfg.rules.map((r,i)=>'<div class="tp-rule"><span>'+esc(r.app)+'.exe</span><b>'+modes[r.mode]+(appRule(r)?'':' · Выкл.')+'</b>'+btn('delRule','Убрать','data-index="'+i+'"')+'</div>').join('');
  }
  function music(){
    return '<h3>Визуализатор звука</h3><div class="tp-music">'+effects.map(([id,n,d],i)=>
      '<button class="btn" type="button" data-tp-effect="'+i+'" aria-pressed="'+(i===cfg.musicStyle)+'"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="'+d+'"/></svg>'+n+'</button>').join('')+
      '</div>'+colorControl()+economyControl()+
      switcher('Повторять эффект клавиатуры или мыши','data-opt="sync"',cfg.sync)+
      line('Активный эффект','<b id="tp-audioLive"></b>')+
      '<div class="tp-actions">'+btn('useMusic','Выбрать музыкальный режим')+'</div>';
  }
  function editor(){
    return '<header><h3>Макет</h3>'+btn('resetLayout','Сбросить макет')+'</header>'+
      '<select class="field" aria-label="Редактируемый макет" id="tp-layout">'+picks(layoutNames,editorMode)+'</select>'+
      '<div class="tp-tools"><select class="field" aria-label="Виджет" id="tp-key">'+picks(keys,'clock')+'</select>'+btn('add','Добавить')+'</div>'+
      '<div id="tp-inspector"></div>'+group('Общий фон',backgroundControls())+
      '<div class="tp-actions">'+btn('useLayout','Выбрать макет')+btn('export','Экспорт')+btn('import','Импорт')+'</div>'+
      '<input type="file" id="tp-import" accept=".tmd" hidden>'+
      '<dialog id="tp-resetDialog" aria-labelledby="tp-resetTitle" aria-describedby="tp-resetText">'+
      '<h3 id="tp-resetTitle">Вернуть исходный макет?</h3>'+
      '<p id="tp-resetText">Изменения слоёв в макете «'+esc(layoutNames[editorMode])+'» будут удалены. Остальные макеты сохранятся.</p>'+
      switcher('Также сбросить общий фон и цвет акцента для всех макетов','id="tp-resetShared"',false)+
      '<div class="tp-actions">'+btn('cancelReset','Отмена','autofocus')+btn('confirmReset','Сбросить')+'</div></dialog>';
  }
  function appearance(i){
    if(i.key==='stock'){
      if(i.part==='home-logo'||i.part==='media-logo')return '';
      return switcher('Использовать цвета макета','data-field="inherit"',i.inherit)+(i.inherit?'':colorControl(i));
    }
    if(i.key==='analog')return colorControl(i);
    if(i.key==='logo'||i.key==='cover')return '';
    return (i.kind==='text'?line('Текст','<input class="field" data-field="text" maxlength="200" value="'+esc(i.text)+'">'):'')+
      (!categorical.has(i.key)?line('Вид','<select class="field" data-field="kind">'+picks(styles,i.kind)+'</select>')+
      line('Красный от','<input class="field" type="number" data-field="warn" placeholder="Нет порога" value="'+(i.warn??'')+'">'):'')+
      line('Шрифт','<select data-field="font" class="field">'+picks(Object.fromEntries(fonts.map(f=>[f,f])),i.font)+'</select>')+
      colorControl(i)+(i.kind==='text'?'':switcher('Показывать название','data-field="label"',i.label));
  }
  function inspector(){
    const box=el('inspector');if(!box)return;
    const items=rows(),i=items[selected];
    const numbers=['x','y','w','h'].map((k,n)=>'<label>'+['X','Y','Ширина','Высота'][n]+'<input type="number" class="field" data-field="'+k+'" value="'+(i?.[k]||0)+'"></label>').join('');
    const list='<div class="tp-tools"><select class="field" aria-label="Выбранный слой" id="tp-layer">'+
      (i?'':'<option value="-1" selected disabled>Выберите слой</option>')+
      items.map((it,n)=>'<option value="'+n+'" '+(n===selected?'selected':'')+'>'+(n+1)+' · '+esc(layerName(it))+'</option>').reverse().join('')+'</select>'+
      (i?btn('raise','↑','title="На слой выше" aria-label="На слой выше"')+btn('lower','↓','title="На слой ниже" aria-label="На слой ниже"')+btn('remove','Удалить'):'')+'</div>';
    box.innerHTML=!items.length?'<p class="tp-sub">Добавьте первый виджет.</p>':list+(!i?'':
      '<div class="tp-coords">'+numbers+'</div>'+appearance(i)+
      line('Непрозрачность','<input type="range" data-field="opacity" min="0" max="1" step=".05" value="'+i.opacity+'">')+
      btn('resetLayer','Сбросить параметры слоя'));
  }
  function store(){
    return '<h3>Готовые темы</h3><div class="tp-gallery">'+presets.map(([n,k,c,sub],i)=>
      '<div class="tp-preset" style="--swatch:'+c+'"><button type="button" data-preset="'+i+'" aria-pressed="'+
      (!cfg.accentAllColors&&cfg.mode===k&&cfg.accent===c)+'" class="btn"><strong>'+n+'</strong><span>'+sub+'</span>'+
      (cfg.layouts[k]?'<span class="tp-edited">Изменённый макет</span>':'')+'</button>'+
      btn('editPreset','Редактировать','data-index="'+i+'" aria-label="Редактировать тему «'+n+'»"')+'</div>').join('')+'</div>';
  }

  function pointer(e){
    const rect=preview.getBoundingClientRect();
    return [Math.round((e.clientX-rect.left)*1280/rect.width),Math.round((e.clientY-rect.top)*480/rect.height)];
  }
  preview.onpointerdown=e=>{
    if(view!=='trofeoEditor'||e.button!==0)return;
    const [x,y]=pointer(e);
    const items=rows(),it=items[selected];
    const radius=18*1280/preview.getBoundingClientRect().width;
    const scale=it&&Math.abs(it.x+it.w-x)<radius&&Math.abs(it.y+it.h-y)<radius;
    if(!scale){
      for(let i=items.length-1;i>=0;i--){
        const r=items[i];
        if(x>=r.x&&y>=r.y&&x<=r.x+r.w&&y<=r.y+r.h){selected=i;break;}
        if(!i)selected=-1;
      }
    }
    inspector();paint();
    if(!items[selected])return;
    e.preventDefault();preview.focus({preventScroll:true});preview.setPointerCapture(e.pointerId);
    editDrag={x,y,scale,original:{...items[selected]}};
  };
  preview.onpointermove=e=>{
    if(!editDrag)return;
    const [x,y]=pointer(e),r=editDrag.original,dx=x-editDrag.x,dy=y-editDrag.y;
    const next=cleanItem(editDrag.scale?{...r,w:Math.min(1280-r.x,r.w+dx),h:Math.min(480-r.y,r.h+dy)}:{...r,x:r.x+dx,y:r.y+dy});
    rows()[selected]=next;
    if(editorMode!=='custom')cfg.layouts[editorMode]=rows();
    invalidate();paint();
    container.querySelectorAll('.tp-coords input').forEach(input=>input.value=next[input.dataset.field]);
  };
  preview.onlostpointercapture=()=>{if(editDrag){editDrag=null;recordLayout();save();}};
  preview.onkeydown=e=>{
    const d={ArrowLeft:[-1,0],ArrowRight:[1,0],ArrowUp:[0,-1],ArrowDown:[0,1]}[e.key];
    if(!d||view!=='trofeoEditor'||!rows()[selected])return;
    e.preventDefault();
    const item=rows()[selected],step=e.shiftKey?10:1;
    rows()[selected]=cleanItem({...item,x:item.x+d[0]*step,y:item.y+d[1]*step});recordLayout();inspector();save();
  };
  function usePreset(preset){
    const [,mode,accent]=preset;
    previewPreset=null;cfg.accent=accent;cfg.accentAllColors=false;
    if(mode==='music'){cfg.musicStyle=7;cfg.sync=false;}
    choose(mode);
  }
  function choose(mode){
    warning='';showLayoutStatus=true;
    cfg.mode=mode;save();
    container?.querySelectorAll('[data-mode]').forEach(n=>n.setAttribute('aria-pressed',String(n.dataset.mode===mode)));
  }
  function change(input){
    const name=input.dataset.opt,field=input.dataset.field,alertName=input.dataset.alert;
    const value=input.type==='checkbox'?input.checked:input.value;
    if(input.dataset.allow){
      cfg.autoModes[input.dataset.allow]=input.checked;
      refreshTargets();
    }else if(name){
      if(name==='rotate')cfg.rotate=rotation(value);
      else if(name==='heat')cfg.heat=limit(value,50,110,90);
      else if(['brightness','idle'].includes(name))cfg[name]=Number(value);
      else cfg[name]=value;
      if(name==='auto')el('auto').hidden=!value;
      // Re-evaluate the cached deadline without clearing the current forecast.
      if(name==='economy'&&!weatherPending)weatherAt=0;
      if(name==='accent'||name==='accentAllColors'){
        el('accent').disabled=cfg.accentAllColors;
        el('resetAccent').disabled=defaultAccent();
      }
      if(name==='brightness')el('pct').textContent=value+'%';
    }else if(field&&rows()[selected]){
      const old=rows()[selected];
      const next={...old,[field]:value};
      if(field==='inherit'&&!value){
        next.color=old.color===amber?presetAccent():old.color;
        if(old.inherit)next.allColors=old.allColors||(!previewPreset&&cfg.accentAllColors);
      }
      rows()[selected]=cleanItem(next);
      recordLayout();
      if(field==='allColors')el('layerColor').disabled=rows()[selected].allColors;
    }else if(alertName)cfg.alerts[alertName]=value;
    else if(input.id==='tp-layout'){
      selectLayout(value);render(container,view);return;
    }
    else if(input.id==='tp-layer'){selected=+value;inspector();paint();return;}
    else return;
    save();
  }
  async function click(e){
    const node=e.target.closest('button');
    if(!node||!container?.contains(node))return;
    const d=node.dataset;
    if(d.mode){choose(d.mode);return;}
    if(d.tpEffect!==undefined){
      cfg.musicStyle=+d.tpEffect;cfg.sync=false;save();
      container.querySelectorAll('[data-tp-effect]').forEach(n=>n.setAttribute('aria-pressed',String(n===node)));
      container.querySelector('[data-opt="sync"]').checked=false;
      return;
    }
    if(d.preset!==undefined){
      usePreset(presets[+d.preset]);
      container.querySelectorAll('[data-preset]').forEach(n=>n.setAttribute('aria-pressed',String(n===node)));return;
    }
    const items=rows();
    switch(d.act){
      case 'moveUp':case 'moveDown':moveMode(node);return;
      case 'editMode':openEditor(cfg.mode);return;
      case 'editPreset':openEditor(presets[+d.index][1],presets[+d.index]);return;
      case 'resetLayer':{
        const item=items[selected];
        if(!item)return;
        const base=item.key==='stock'?gfx.stockPart(item.part):
          (editorMode==='custom'?initial.find(it=>it.key===item.key):null)||newLayer(item.key,selected,amber);
        items[selected]=cleanItem({...base,text:item.text});
        break;
      }
      case 'resetLayout':
        el('resetShared').checked=false;
        el('resetDialog').showModal();return;
      case 'cancelReset':el('resetDialog').close();return;
      case 'confirmReset':{
        const shared=el('resetShared').checked,target=editorMode;
        el('resetDialog').close();
        if(shared){
          if(loadingMedia){report('Дождитесь загрузки фона и повторите сброс.');return;}
          if(!await setBackground(null,true,false))return;
          cfg.accent=amber;cfg.accentAllColors=false;
        }
        layouts[target]=cleanLayout(defaults(target));
        recordLayout(target);
        if(editorMode===target)selected=rows().length-1;
        inspector();save();return;
      }
      case 'resetAccent':{
        const input=el('accent');
        cfg.accentAllColors=el('accentAllColors').checked=false;
        input.value=amber;
        change(input);
        return;
      }
      case 'scan':problem='';present=null;status();send('scan');return;
      case 'useLayout':if(previewPreset)usePreset(previewPreset);else choose(editorMode);return;
      case 'useMusic':choose('music');return;
      case 'bg':el('file').click();return;
      case 'clearBg':await setBackground(null,true);return;
      case 'import':el('import').click();return;
      case 'export':await exportDesign();return;
      case 'chooseCity':selectCity(+d.index);return;
      case 'weatherLink':send('weatherLink',{link:d.link});return;
      case 'addRule':{
        const app=el('process').value.trim().split(/[\\/]/).pop().replace(/\.exe$/i,'');
        if(!app){report('Введите имя программы.');return;}
        const same=cfg.rules.findIndex(r=>r.app.toLowerCase()===app.toLowerCase());
        const item={app,mode:el('ruleMode').value};
        if(!allowed(item.mode))return;
        if(same>=0)cfg.rules[same]=item;
        else if(cfg.rules.length<30)cfg.rules.push(item);
        else{report('Можно добавить до 30 программ.');return;}
        el('process').value='';rules();break;
      }
      case 'delRule':cfg.rules.splice(+d.index,1);rules();break;
      case 'add':{
        if(items.length>=48){report('В теме может быть до 48 слоёв.');return;}
        items.push(newLayer(el('key').value,items.length,presetAccent()));
        selected=items.length-1;break;
      }
      case 'remove':if(selected>=0)items.splice(selected,1);selected=Math.min(selected,items.length-1);break;
      case 'raise':case 'lower':{
        const next=selected+(d.act==='raise'?1:-1);
        if(!items[selected]||!items[next])return;
        [items[selected],items[next]]=[items[next],items[selected]];selected=next;break;
      }
      default:return;
    }
    if(view==='trofeoEditor')recordLayout();
    inspector();save();
  }
  function render(body,v){
    if(v==='trofeoDevice'){
      leave();
      body.innerHTML=deviceDrawing;
      return;
    }
    const wasOpen=!!view;
    if(v==='trofeoEditor'&&view!==v){
      selectLayout(requestedEditor?.mode||cfg.mode,requestedEditor?.preset);
      requestedEditor=null;
    }
    container=body;view=v;
    const right={trofeoScreen:screen,trofeoEditor:editor,trofeoMusic:music,trofeoStore:store}[v];
    body.innerHTML='<section id="trofeoPage" class="tp-page">'+
      '<div class="tp-left"><section class="tp-card">'+
      '<header><h3 id="tp-previewName"></h3><span>1280 × 480</span></header>'+
      '<div id="tp-display" class="'+(v==='trofeoEditor'?'tp-editing':'')+'">'+
      (v==='trofeoEditor'?'<div id="tp-selection" hidden></div>':'')+'</div>'+
      '<div class="tp-status"><span id="tp-status" role="status"></span>'+
      '<label class="tp-power kl-enable">Вывод на дисплей<input type="checkbox" class="switch" id="tp-power" role="switch" disabled></label></div>'+
      '<div id="tp-warning" role="status" hidden></div></section>'+
      (v==='trofeoEditor'?'<p class="tp-sub">Перемещайте слой мышью или стрелками. Потяните за правый нижний угол, чтобы изменить размер.</p>':'')+
      '</div><section class="tp-card tp-options">'+right()+'</section></section>';
    const page=el('display').closest('#trofeoPage');
    preview.tabIndex=v==='trofeoEditor'?0:-1;
    preview.setAttribute('aria-label','Предпросмотр Trofeo Vision');
    el('display').prepend(preview);
    page.onclick=e=>click(e).catch(err=>report(err.message));
    page.oninput=e=>{
      if(['range','color','text'].includes(e.target.type)&&e.target.dataset.field || ['color','range'].includes(e.target.type)&&e.target.dataset.opt)change(e.target);
    };
    page.onchange=async e=>{
      const n=e.target;
      try{
        if(n.id==='tp-weatherOn'){
          cfg.weatherOn=n.checked&&!!cfg.place;weatherChanged();
        }else if(n.id==='tp-provider'){
          cfg.weatherSource=n.value;weatherChanged();
        }else if(n.id==='tp-power'){
          if(n.checked){problem='';warning='';showLayoutStatus=false;phase='starting';status();send('start');}
          else send('stop');
        }else if(n.type==='file'){
          const f=n.files?.[0];n.value='';if(!f)return;
          if(window.__softwareUpdateClosing?.()){report('Идёт подготовка обновления.');return;}
          if(importingFile||restoring||loadingMedia){report('Дождитесь загрузки фона.');return;}
          importingFile=true;
          try{if(n.id==='tp-file')await setBackground(f,true);else await importDesign(f);}
          finally{importingFile=false;}
        }else{
          change(n);
          if(n.dataset.field&&n.dataset.field!=='allColors')inspector();
          if(n.dataset.opt==='heat')n.value=cfg.heat;
        }
      }catch(err){report(err.message);}
    };
    const weatherGroup=el('weatherLive')?.closest('details');
    if(weatherGroup)weatherGroup.ontoggle=invalidate;
    wireCities();refreshTargets();inspector();paint();invalidate();cadence();status();
    if(!wasOpen)send('preview',{show:true});
  }
  function leave(){
    if(!view)return;
    if(editDrag){editDrag=null;recordLayout();save();}
    closeCities();previewPreset=null;container=null;view='';send('preview',{show:false});requested=false;invalidate();cadence();
  }
  for(const tab of document.querySelectorAll('#trofeoNav [data-view]'))
    registerModuleView(tab,render,leave);
  restorePanel().catch(()=>report('Не удалось загрузить данные Trofeo.'));
})();

