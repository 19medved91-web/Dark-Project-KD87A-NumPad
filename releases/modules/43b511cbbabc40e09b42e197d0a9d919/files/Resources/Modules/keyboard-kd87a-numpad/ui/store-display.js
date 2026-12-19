const displayShop=(()=>{
  const builtins=[
    {id:'animation', themeId:5, name:'Анимация', version:'0.0.1', description:'GIF или до 69 картинок. Самостоятельное воспроизведение на KD.'},
    {id:'clock', themeId:3, name:'Часы', version:'0.0.32', description:'Крупные часы с календарём, настраиваемым фоном и индикаторами клавиш.'},
    {id:'bear', themeId:1, name:'Медведь рассвет', version:'0.0.90', description:'Медведь с анимированными глазами, часы и дата.'},
    {id:'base', themeId:2, name:'Медведь вечер', version:'0.2.28', description:'Медведь, часы Times New Roman и красная линия на всю ширину панели.'},
    {id:'daisy', themeId:4, name:'Ромашка', version:'0.0.8', description:'Лесная тема с часами, индикаторами и анимациями в зелёных и светлых тонах.'}
  ];
  let designs=builtins, catalogRevision='', catalogRequest=0;
  const customLocal=new Map(), customRequests=new Map(), inspectedPages=new Map();
  const themeChannel='medved-display-theme-v1',themeOrigin='https://medved.local';
  const observedThemeIds=new Map();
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
  let catalogPreviewPending=false;
  let selected=0, profile=1, flashConnected=false, backlightLevel=5, muted=false;
  let selectedId=null, previewDesign=null, exportThemeId=null, editor=false;
  let installedTheme={state:'disconnected'}, openChosenTheme=false, followInstalled=false;
  function matchesInstalledDesign(design){
    if(!design||design.id!==installedTheme.id)return false;
    if(installedTheme.folderRevision)
      return design.source==='folder'&&design.revision===installedTheme.folderRevision;
    return design.source!=='folder';
  }
  function installedThemeText(){
    if(installedTheme.state==='installed'){
      const design=designs.find(matchesInstalledDesign);
      return installedTheme.name||design?.name||'Установлена, название неизвестно';
    }
    return ({empty:'Нет активной темы',reading:'Определение…',pending:'Клавиатура проверяет тему',
      unavailable:'Не удалось определить',disconnected:'Нет подключения к KD87A'})[installedTheme.state]||'Не удалось определить';
  }
  function paintInstalledTheme(){
    const text=installedThemeText();
    if(!body)return;
    const status=body.querySelector('[data-installed-theme]');
    if(status)status.textContent='На клавиатуре · '+text;
    if(editor&&followInstalled&&!install&&installedTheme.state==='installed'){
      const index=designs.findIndex(matchesInstalledDesign);
      if(index>=0&&selected!==index){selectedId=designs[index].id;loadPreview(index);}
    }
    body.querySelectorAll('[data-shop-design]').forEach(card=>{
      const installed=installedTheme.state==='installed'&&matchesInstalledDesign(designs[Number(card.dataset.shopDesign)]);
      const caption=card.querySelector('.shop-price');
      if(caption)caption.textContent=installed?'На клавиатуре':'Бесплатно';
    });
  }
  window.__nativeInstalledTheme=value=>{
    if(!value||typeof value.state!=='string')return;
    installedTheme=value;paintInstalledTheme();
  };
  const isClock=()=>previewDesign?.id==='clock';
  function isClockEditor(design){
    return editor&&!!design&&(design.id==='clock'||design.custom&&
      (design.id==='clock-new'||/^Часы(?:\s+2[.,]1)?$/iu.test(design.name?.trim())));
  }
  const isAnimation=()=>previewDesign?.id==='animation';
  const isCustom=()=>previewDesign?.custom===true;
  let customSession=null;

  function customRequest(action,fields,complete){
    const bridge=window.chrome?.webview,requestId=++requestSequence;
    if(!bridge){complete({ok:false,error:'Связь с приложением недоступна.'});return;}
    const timeout=setTimeout(()=>{
      if(customRequests.delete(requestId))complete({ok:false,error:'Истекло время ожидания операции с темой.'});
    },120000);
    customRequests.set(requestId,{action,complete,timeout});
    try{bridge.postMessage({command:'displayTheme',action,requestId,...fields});}
    catch{
      customRequests.delete(requestId);clearTimeout(timeout);
      complete({ok:false,error:'Не удалось передать запрос Центру управления.'});
    }
  }

  window.__nativeDisplayThemeResult=result=>{
    const pending=customRequests.get(result?.requestId);
    if(!pending||result.action!==pending.action||typeof result.ok!=='boolean')return;
    customRequests.delete(result.requestId);clearTimeout(pending.timeout);
    pending.complete(result);
  };

  function customDesign(theme){
    if(!theme||theme.custom!==true||typeof theme.id!=='string'||!/^[a-z][a-z0-9-]{0,62}$/.test(theme.id)||
       builtins.some(base=>base.id===theme.id)||!Array.isArray(theme.settings)||theme.settings.length>64)return null;
    const prefix=themeOrigin+'/display-themes/'+theme.id+'/'+theme.revision+'/';
    const installed=theme.installed===true;
    if(installed&&(!/^[a-f0-9]{64}$/.test(theme.revision)||typeof theme.previewUrl!=='string'||
                  !theme.previewUrl.startsWith(prefix+'files/')||/[?#]/.test(theme.previewUrl)))return null;
    return {...theme,installed,prefix,name:theme.title||theme.name||theme.id,
      description:theme.description||'Версия '+theme.version};
  }

  function fieldValue(field,value,design){
    switch(field.type){
      case 'boolean':return typeof value==='boolean'?value:undefined;
      case 'select':return typeof value==='string'&&field.options?.some(option=>option.value===value)?value:undefined;
      case 'color':return typeof value==='string'&&/^#[a-f0-9]{6}$/i.test(value)?value.toLowerCase():undefined;
      case 'number':{
        const multiple=(value-field.min)/field.step;
        return typeof value==='number'&&Number.isFinite(value)&&value>=field.min&&value<=field.max&&
          Math.abs(multiple-Math.round(multiple))<=1e-6?value:undefined;
      }
      case 'image':case 'font':
        if(value===null)return null;
        if(typeof value?.name!=='string'||value.name.length>260||
           typeof value.mime!=='string'||!value.mime.startsWith(field.type+'/')||
           typeof value.url!=='string'||!value.url.startsWith(design.prefix+'assets/'+field.key+'?v=')||
           !/^[a-f0-9]{64}$/.test(value.url.split('?v=')[1]))return undefined;
        const asset={name:value.name,mime:value.mime,url:value.url};
        if(field.type==='font'&&value.inactive===true)asset.inactive=true;
        return asset;
    }
  }

  function customValues(session){
    const values=Object.fromEntries([...Object.entries(session.values),...session.edits,...session.draft]);
    if(session.edits.size){
      for(const field of session.design.settings){
        if(!field.fontAssetKey||!session.edits.has(field.key))continue;
        const file=values[field.fontAssetKey];
        const useFile=session.edits.get(field.key)===null;
        if(file)values[field.fontAssetKey]={...file,inactive:!useFile};
        if(useFile)values[field.key]=session.values[field.key];
      }
    }
    return values;
  }

  function sendThemeState(){
    const session=customSession;
    if(!session?.loaded||session.exportJob||!ready||!frame||document.hidden)return;
    const connected=!!state.num;
    if(session.numpadConnected!==connected){
      session.numpadConnected=connected;
      frame.contentWindow.postMessage({channel:themeChannel,type:'numpad-presence',token:session.token,connected},'*');
    }
    const kd=window.__medvedKdLocks??{},system=window.__medvedKeyLocks??{};
    const values=customValues(session),indicators={
      win:kd.win===true,caps:(kd.caps??system.caps)===true,fn:kd.fn===true,
      insert:kd.insert===true,num:system.num===true
    };
    for(const field of session.design.settings){
      if(field.type!=='font')continue;
      const file=values[field.key];
      if(file)values[field.key]=file.inactive?null:{name:file.name,mime:file.mime,url:file.url};
    }
    const signature=JSON.stringify([values,indicators]);
    if(signature===session.lastState)return;
    session.lastState=signature;
    frame.contentWindow.postMessage({channel:themeChannel,type:'state',token:session.token,
      sequence:++session.sequence,values,indicators},'*');
  }

  function customStatus(message='',error=false){
    const status=body?.querySelector('[data-theme-settings-status]');
    if(status){status.textContent=message;status.dataset.error=String(error);}
  }

  const isPositionField=field=>field.type==='number'&&field.key.startsWith('position-');

  function toggleThemePosition(){
    const session=customSession;
    if(!session?.loaded||!session.design.positionEditing||!ready||!frame||install)return;
    session.editingPosition=!session.editingPosition;
    frame.classList.toggle('theme-position-editing',session.editingPosition);
    frame.contentWindow.postMessage({channel:themeChannel,token:session.token,type:'position-edit',
      enabled:session.editingPosition},'*');
    customStatus(session.editingPosition?'Перетащите элементы на предпросмотре.':'');
    syncThemeFields();syncInstall();
  }

  function acceptThemePositions(session,data){
    const {values}=data;
    if(!session.editingPosition||!values||typeof values!=='object'||Array.isArray(values))return;
    const entries=Object.entries(values);
    if(!entries.length||entries.length>16)return;
    for(const [key,value] of entries){
      const field=session.design.settings.find(item=>item.key===key);
      if(!field||!isPositionField(field)||!Number.isSafeInteger(value)||
         fieldValue(field,value,session.design)===undefined)return;
    }
    queueThemeRequest(session,'positions',{values});
  }

  function receiveCustomState(session,result){
    if(result.theme&&(result.theme.id!==session.design.id||result.theme.revision!==session.design.revision))return false;
    if(!result.values||typeof result.values!=='object'||Array.isArray(result.values))return false;
    const values=Object.create(null);
    for(const field of session.design.settings){
      const value=fieldValue(field,result.values[field.key],session.design);
      if(value===undefined)return false;
      values[field.key]=value;
    }
    session.values=values;session.loaded=true;
    if(Array.isArray(result.fontLibrary)){
      const entries=result.fontLibrary.filter(item=>item&&/^[a-f0-9]{64}$/.test(item.id)&&
        typeof item.name==='string'&&typeof item.extension==='string'&&Number.isSafeInteger(item.bytes)&&item.bytes>0);
      const names=new Map();
      for(const entry of entries){
        const name=entry.name.toLowerCase();
        names.set(name,(names.get(name)||0)+1);
      }
      session.fontLibrary=entries.map(entry=>({...entry,label:names.get(entry.name.toLowerCase())>1
        ?entry.name+' · '+entry.id.slice(0,8):entry.name}));
    }
    if(result.kd)session.kd=result.kd;
    sendThemeState();
    return true;
  }

  function themeFontMenu(select,field,faceKey){
    const group=document.createElement('optgroup');
    group.label='Загруженные шрифты';select.append(group);
    return {select,field,faceKey,group};
  }

  function chooseMenuFont(session,menu){
    const option=menu.select.selectedOptions[0];
    if(option?.parentNode!==menu.group)return false;
    if(option.dataset.fontId)queueThemeRequest(session,'libraryFont',{key:menu.field.key,fontId:option.dataset.fontId});
    else if(menu.faceKey)queueThemeRequest(session,'set',{key:menu.faceKey,value:null});
    return true;
  }

  function syncThemeFontMenu(session,menu,values){
    const {select,group,field,faceKey}=menu;
    const file=values[field.key],id=file?.url.split('?v=')[1];
    // Theme option values cannot contain control characters.
    const fontValue=id=>'\t'+id;
    if(menu.library!==session.fontLibrary||menu.fileId!==id||menu.fileName!==file?.name){
      const options=[];
      let found=false;
      for(const font of session.fontLibrary??[]){
        if(!field.extensions.includes(font.extension)||font.bytes>field.maxBytes)continue;
        const option=new Option(font.label,fontValue(font.id));
        option.dataset.fontId=font.id;options.push(option);
        if(font.id===id)found=true;
      }
      if(file&&!found)options.push(new Option(file.name,fontValue(id)));
      group.replaceChildren(...options);group.hidden=!options.length;
      if(!faceKey)select.hidden=!options.length;
      menu.library=session.fontLibrary;menu.fileId=id;menu.fileName=file?.name;
    }
    let selected=file&&!file.inactive?fontValue(id):faceKey?String(values[faceKey]):'';
    const forThisField=job=>job.action==='libraryFont'&&job.fields.key===field.key||
      job.action==='set'&&job.fields.key===faceKey;
    const pending=session.queue.findLast(forThisField)??session.flight;
    if(pending?.action==='libraryFont'&&pending.fields.key===field.key)selected=fontValue(pending.fields.fontId);
    if(select.value!==selected)select.value=selected;
    updateFontCaption(select);
  }

  function syncThemeFields(){
    const session=customSession;
    const panel=body?.querySelector('[data-theme-settings]');
    if(!panel)return;
    panel.parentElement.hidden=!isCustom()||!session?.design.installed;
    const disabled=!session?.loaded||session.exclusive;
    panel.disabled=disabled;
    const quick=body.querySelector('[data-clock-quick]');
    if(quick){
      quick.hidden=panel.parentElement.hidden||!isClockEditor(session?.design)||!quick.childElementCount;
      quick.disabled=disabled;
    }
    const edit=panel.querySelector('[data-theme-position-edit]');
    edit.hidden=!session?.design.positionEditing||!session.design.settings.some(isPositionField);
    edit.disabled=disabled||!ready||!!install;
    edit.textContent=session?.editingPosition?'Готово':'Настроить положение';
    edit.setAttribute('aria-pressed',String(!!session?.editingPosition));
    if(!session?.loaded)return;
    const values=customValues(session);
    for(const [key,control] of session.fields){
      const value=values[key];
      if(control.menu)syncThemeFontMenu(session,control.menu,values);
      if(control.input?.type==='checkbox')control.input.checked=value;
      else if(control.input){
        if(!control.menu&&control.input.value!==String(value))control.input.value=String(value);
      }else{
        control.file.textContent=value?.name||'';
        // In the clock matrix the select already names the font. Keep the
        // uploaded file identifiable even when a built-in face is selected.
        const clockFont=!!control.file.closest('.clock-font-pair');
        control.file.hidden=!value||clockFont;
        if(clockFont)control.remove.title=value?.name?'Убрать файл · '+value.name:'';
        control.remove.hidden=!value;
        control.remove.disabled=value===null||disabled;
      }
    }
  }

  function pumpThemeRequests(session){
    if(session.flight||!session.queue.length)return;
    const job=session.flight=session.queue.shift();
    customRequest(job.action,{id:session.design.id,revision:session.design.revision,...job.fields},result=>{
      session.flight=null;
      if(customSession!==session){pumpThemeRequests(session);return;}
      if(job.action==='set'&&session.edits.get(job.fields.key)===job.fields.value&&
         !session.queue.some(next=>next.fields.key===job.fields.key))session.edits.delete(job.fields.key);
      if(job.action==='positions'){
        for(const [key,value] of Object.entries(job.fields.values))
          if(session.edits.get(key)===value&&!session.queue.some(next=>next.action==='positions'&&Object.hasOwn(next.fields.values,key)))
            session.edits.delete(key);
      }
      if(job.action!=='set'&&job.action!=='positions'&&job.action!=='load'&&job.action!=='libraryFont')session.exclusive=false;
      if(result.ok&&!result.cancelled){
        if(receiveCustomState(session,result)){
          if(!session.fields.size)drawThemeFields(session);
          if(job.action==='reset')customStatus('Настройки темы сброшены.');
          else if(job.action!=='load')customStatus('');
        }else customStatus('Приложение вернуло неполные настройки темы.',true);
      }else if(!result.cancelled){
        const detail=result.error||result.message||'Не удалось выполнить операцию с темой.';
        customStatus(detail,true);
      }else customStatus('');
      sendThemeState();syncThemeFields();syncInstall();pumpThemeRequests(session);
    });
  }

  function queueThemeRequest(session,action,fields={}){
    if(customSession!==session)return;
    if(action==='set'){
      session.edits.set(fields.key,fields.value);
      session.queue=session.queue.filter(job=>job.action!=='set'||job.fields.key!==fields.key);
    }else if(action==='libraryFont'){
      const face=session.design.settings.find(field=>field.fontAssetKey===fields.key);
      if(face)session.edits.delete(face.key);
      session.queue=session.queue.filter(job=>job.action!=='libraryFont'||job.fields.key!==fields.key);
    }else if(action==='positions'){
      for(const [key,value] of Object.entries(fields.values))session.edits.set(key,value);
    }else if(action!=='load'){
      session.exclusive=true;
      customStatus('');
    }
    session.queue.push({action,fields});
    sendThemeState();syncThemeFields();syncInstall();pumpThemeRequests(session);
  }

  function updateFontCaption(select){
    const caption=select.parentElement?.querySelector('.clock-selected-name');
    if(caption)caption.textContent=select.selectedOptions[0]?.textContent||'';
  }

  // Keep the native menu and keyboard handling. The visible name can wrap.
  function makeClockMatrix(colors,fonts){
    const grid=document.createElement('div');grid.className='clock-matrix';
    for(const title of ['Цвета','Шрифты']){
      const heading=document.createElement('strong');heading.textContent=title;grid.append(heading);
    }
    const place=(node,index,side)=>{
      if(!node)return;
      node.classList.add('clock-'+side+'-cell');
      node.style.setProperty('--slot',index+2);
      node.style.setProperty('--wide-row',Math.floor(index/2)+2);
      node.style.setProperty('--wide-col',(side==='color'?1:3)+index%2);
      grid.append(node);
    };
    for(let i=0;i<Math.max(colors.length,fonts.length);i++){
      place(colors[i],i,'color');
      const pair=fonts[i];
      if(!pair)continue;
      const select=pair.querySelector('select');
      const wrap=document.createElement('div'),name=document.createElement('span');
      wrap.className='clock-font-select';name.className='clock-selected-name';
      name.setAttribute('aria-hidden','true');
      select.before(wrap);wrap.append(name,select);
      select.addEventListener('change',()=>updateFontCaption(select));
      updateFontCaption(select);
      place(pair,i,'font');
    }
    return grid;
  }

  function arrangeClockFields(session,fragment){
    // Keep the actual inputs, their listeners and the serialized theme keys.
    // Only the two clock editors move controls next to the live preview.
    const host=body.querySelector('[data-clock-quick]');
    if(!host||!isClockEditor(session.design))return;
    const rows=new Map(Array.from(fragment.children,row=>[row.dataset.themeFieldKey,row]));
    const colors=[],fonts=[];
    for(const field of session.design.settings){
      const row=rows.get(field.key);
      if(!row)continue;
      if(field.type==='color'){colors.push({field,row});continue;}
      if(field.type!=='select'||!field.fontAssetKey)continue;
      const upload=rows.get(field.fontAssetKey);
      if(!upload)continue;
      const pair=document.createElement('div');pair.className='clock-font-pair';
      const label=row.querySelector('label');
      label.textContent=field.group||field.label;
      label.title=field.label;
      upload.querySelector('label').hidden=true;
      upload.querySelector('button').textContent='Свой…';
      row.querySelector('select').setAttribute('aria-label',field.label);
      pair.append(label,row,upload);fonts.push({field,pair});
    }
    // The indicator text belongs with its font. Fill and colon have no partner.
    const order=(items,keys)=>items.sort((a,b)=>{
      const rank=k=>keys.includes(k)?keys.indexOf(k):keys.length;
      return rank(a.field.key)-rank(b.field.key);
    });
    order(colors,['clock-color','date-color','weekday-color','indicator-text-color','indicator-color']);
    order(fonts,['clock-face','date-face','weekday-face','indicator-face','colon-face']);
    if(colors.length||fonts.length)host.replaceChildren(makeClockMatrix(
      colors.map(c=>c.row),fonts.map(f=>f.pair)));
    else host.replaceChildren();
  }

  function drawThemeFields(session){
    const list=body?.querySelector('[data-theme-settings-fields]');
    if(!list)return;
    const fragment=document.createDocumentFragment();
    const groups=new Map();
    for(const field of session.design.settings){
      if(!field.group)continue;
      if(!groups.has(field.group))groups.set(field.group,[]);
      groups.get(field.group).push(field);
    }
    const compactRows=new Map();
    for(const field of session.design.settings){
      if(session.design.positionEditing&&isPositionField(field))continue;
      const group=groups.get(field.group);
      const compact=!isClockEditor(session.design)&&group?.length===3&&['select','color','font'].every(type=>group.some(item=>item.type===type));
      if(compact&&!compactRows.has(field.group)){
        const groupRow=document.createElement('div'),title=document.createElement('span');
        groupRow.className='shop-clock-fields display-theme-clock-row';
        title.textContent=field.group;groupRow.append(title);
        compactRows.set(field.group,groupRow);fragment.append(groupRow);
      }
      const row=document.createElement('div'),label=document.createElement('label');
      row.className='display-theme-field';
      row.dataset.themeFieldKey=field.key;
      row.dataset.themeFieldType=field.type;
      label.hidden=!!compact;
      label.textContent=field.label;row.append(label);
      if(field.type==='font'||field.type==='image'){
        const controls=document.createElement('div'),name=document.createElement('span');
        const choose=document.createElement('button'),remove=document.createElement('button');
        controls.className='choice';name.className='small';
        choose.type=remove.type='button';choose.className=remove.className='btn';
        choose.textContent=compact?'Свой…':'Выбрать файл…';
        remove.textContent='Убрать';
        choose.setAttribute('aria-label','Выбрать файл · '+field.label);
        remove.setAttribute('aria-label','Убрать файл · '+field.label);
        choose.onclick=()=>queueThemeRequest(session,'asset',{key:field.key});
        remove.onclick=()=>queueThemeRequest(session,'asset',{key:field.key,value:null});
        let menu;
        if(field.type==='font'&&!session.design.settings.some(setting=>setting.fontAssetKey===field.key)){
          const select=document.createElement('select');
          select.className='field';select.hidden=true;select.setAttribute('aria-label',field.label);
          const prompt=new Option('Выбрать шрифт','');prompt.disabled=true;select.add(prompt);
          menu=themeFontMenu(select,field,null);controls.append(select);
          select.addEventListener('change',()=>chooseMenuFont(session,menu));
        }
        controls.append(choose,remove,name);row.append(controls);
        session.fields.set(field.key,{file:name,remove,menu});
      }else{
        const input=document.createElement(field.type==='select'?'select':'input');
        input.className='field';
        input.id='display-theme-setting-'+field.key;label.htmlFor=input.id;
        if(compact)input.setAttribute('aria-label',field.label);
        if(field.type==='select')for(const option of field.options)input.add(new Option(option.label,option.value));
        else if(field.type==='boolean'){input.type='checkbox';input.className='switch';}
        else{
          input.type=field.type;
          if(field.type==='number'){
            input.min=String(field.min);input.max=String(field.max);input.step=String(field.step);
          }
        }
        const fontField=field.fontAssetKey&&session.design.settings.find(setting=>setting.key===field.fontAssetKey);
        const menu=fontField?themeFontMenu(input,fontField,field.key):null;
        const read=()=>fieldValue(field,field.type==='boolean'?input.checked:
          (field.type==='number'?input.valueAsNumber:input.value),session.design);
        if(field.type==='color'||field.type==='number')input.addEventListener('input',()=>{
          const value=read();
          if(value!==undefined){session.draft.set(field.key,value);sendThemeState();}
        });
        input.addEventListener('change',()=>{
          if(menu&&chooseMenuFont(session,menu))return;
          const value=read();
          session.draft.delete(field.key);
          if(value===undefined){
            customStatus('Укажите допустимое значение для поля «'+field.label+'».',true);
            sendThemeState();syncThemeFields();return;
          }
          queueThemeRequest(session,'set',{key:field.key,value});
        });
        row.append(input);session.fields.set(field.key,{input,menu});
      }
      if(compact)compactRows.get(field.group).append(row);
      else fragment.append(row);
    }
    arrangeClockFields(session,fragment);
    list.replaceChildren(fragment);
  }

  function rememberCustomTheme(theme){
    const design=customDesign(theme);
    if(!design?.installed)return null;
    const previous=designs.find(item=>item.id===design.id);
    design.canDownload??=previous?.canDownload;
    design.catalogRevision??=previous?.catalogRevision;
    if(design.source!=='folder')customLocal.set(design.id,design);
    const index=designs.findIndex(item=>item.id===design.id);
    if(index<0)designs=[...designs,design];
    else designs=designs.map((item,itemIndex)=>itemIndex===index?design:item);
    return design;
  }

  function applyDownloadedTheme(result,owner){
    const theme=result.ok&&!result.cancelled?rememberCustomTheme(result.theme):null;
    if(!theme||body!==owner)return false;
    followInstalled=false;
    selectedId=theme.id;
    state.storeTheme=theme.id;
    window.__desktop?.persist();
    openChosenTheme=true;
    navigate('display');
    return true;
  }

  function downloadThemePackage(){
    const session=customSession,owner=body;
    if(!session||session.design.installed&&!session.design.canDownload||session.exclusive)return;
    const {id,revision,catalogRevision:catalog}=session.design,status=owner.querySelector('#shopPreviewStatus');
    status.hidden=false;status.textContent='Загружается пакет темы…';
    session.exclusive=true;syncControls();
    customRequest('download',{id,catalogRevision:catalog??revision},result=>{
      if(customSession!==session){if(result.ok)rememberCustomTheme(result.theme);return;}
      session.exclusive=false;
      if(applyDownloadedTheme(result,owner))return;
      status.textContent=result.cancelled?'Загрузка отменена.':result.error||result.message||'Не удалось загрузить пакет темы.';
      syncControls();
    });
  }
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
    const session=customSession;
    const pending=isCustom()&&(!session?.loaded||session.exclusive||!!session.flight||
      session.queue.length>0||session.draft.size>0||session.ack!==session.sequence||session.editingPosition);
    button.disabled=!ready||(!exportReady&&session?.kd?.available!==true)||!!install||pending||clockResetting||
      (isAnimation()&&(animationBusy||!animationInfo))||
      (isClock()&&(!!backgroundRequest||fontRequests.size>0||savingAssets.size>0));
    body.querySelector('.shop-clock-settings').disabled=!ready||clockResetting||!!(install&&!install.sent);
    const animationSettings=body.querySelector('.shop-animation-settings');
    if(animationSettings)animationSettings.disabled=animationBusy||!!install;
    const reset=body.querySelector('[data-screen-reset]');
    if(reset){
      reset.hidden=!(isClock()||isAnimation()||isCustom());
      reset.disabled=!ready||!!install||animationBusy||clockResetting||!!backgroundRequest||fontRequests.size>0||savingAssets.size>0||pending;
    }
    const refresh=body.querySelector('#lcdRefresh');if(refresh)refresh.hidden=isClock()||isAnimation();
    const status=body.querySelector('#shopInstallStatus');
    status.textContent=installStatus.message||(isCustom()&&!exportReady?(session?.kd?.reason||previewDesign.kdUnavailableReason||
      (previewDesign.installed?'Совместимость экспорта с KD проверяется.':'Сначала загрузите пакет темы.')):'');
    status.dataset.error=String(installStatus.error);
  }

  function showInstall(message,error=false){
    installStatus={message,error};
    syncInstall();
  }

  function finishInstall(message,error=false){
    clearTimeout(install?.exportTimer);
    install=null;
    if(catalogPreviewPending){
      catalogPreviewPending=false;
      syncCatalogPreview();
      paintInstalledTheme();
    }
    showInstall(message,error);
  }

  function requestInstallExport(action){
    const job=install;
    job.exporting=true;
    job.exportTimer=setTimeout(()=>{
      if(install===job&&!job.sent)finishInstall('Тема не вернула оформление за отведённое время.',true);
    },120000);
    try{
      send(action);
    }catch(error){
      finishInstall(installError(error,'Не удалось начать подготовку оформления.'),true);
    }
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
    const {name}=previewDesign;
    const revision=previewDesign.storeRevision??(isCustom()?null:previewDesign.revision);
    const folderRevision=previewDesign.source==='folder'?previewDesign.revision:null;
    const preparedPackage=!exportReady&&customSession?.kd?.available===true;
    const themeId=preparedPackage?6:exportThemeId;
    const themeFormat=window.__medvedStoreThemeFormat;
    if(!themeFormat){
      showInstall('Подключите одну KD с поддержкой загрузки тем.',true);
      return;
    }
    install={requestId:++requestSequence,themeId,catalogId:previewDesign.storeCardId??previewDesign.id,name,revision,folderRevision,preparedPackage,sent:false,exporting:false,startedAt:performance.now()};
    showInstall('Проверка возможностей KD…');
    try{
      window.chrome.webview.postMessage({command:'storeThemePrepare',requestId:install.requestId,themeId});
    }catch(error){
      finishInstall(installError(error,'Не удалось проверить возможности KD.'),true);
    }
  }

  window.__nativeStoreThemePrepareResult=result=>{
    if(!install||install.sent||install.exporting||result?.requestId!==install.requestId)return;
    if(!result.ok||!Number.isInteger(result.themeFormat)||result.themeFormat<1||result.themeFormat>11){
      finishInstall(result.message||'KD не подтвердила формат темы.',true);return;
    }
    if(isAnimation()&&result.themeFormat<10){
      finishInstall('Подключённая KD пока не поддерживает загрузку анимаций.',true);return;
    }
    if(install.themeId>3&&result.themeFormat<10){
      finishInstall('Для этой темы требуется прошивка KD с поддержкой формата тем 10.',true);return;
    }
    install.connection=result.connection;
    install.themeFormat=result.themeFormat;
    if(install.preparedPackage){
      const job=install,design=customSession.design;
      job.exporting=true;
      customRequest('export',{id:design.id,revision:design.revision},response=>{
        if(install!==job)return;
        if(response.ok&&typeof response.base64==='string')sendInstall({base64:response.base64});
        else{
          finishInstall(response.error||'Не удалось подготовить оформление для KD.',true);
        }
      });
      return;
    }
    if(isAnimation()){
      if(!result.movieProfiles){sendInstall({nativeAnimation:true});return;}
      showInstall('Подготовка профилей анимации…');
      requestInstallExport({type:'exportMovieProfiles',requestId:install.requestId});return;
    }
    if(install.themeId===1&&result.themeFormat===2){sendInstall({preparedBear:true});return;}
    showInstall('Подготовка оформления «'+install.name+'»…');
    requestInstallExport({type:'exportTheme',requestId:install.requestId,themeFormat:result.themeFormat});
  };

  function finishExport(data){
    if(!install||install.sent||!install.exporting||data.requestId!==install.requestId||data.themeId!==install.themeId)return;
    if(typeof data.base64!=='string'||!data.base64){
      const message=typeof data.message==='string'?data.message.trim().slice(0,1500):'';
      finishInstall(message||'Не удалось подготовить оформление для KD.',true);
      return;
    }
    sendInstall(isAnimation()?{nativeAnimation:true,profilesBase64:data.base64}:{base64:data.base64});
  }

  function sendInstall(resource){
    const {requestId,themeId,name}=install;
    clearTimeout(install.exportTimer);
    try{
      window.chrome.webview.postMessage({command:'storeThemeInstall',requestId,themeId,catalogId:install.catalogId,catalogName:name,revision:install.revision??null,folderRevision:install.folderRevision,connection:install.connection,...resource});
      install.sent=true;
      showInstall('Установка оформления «'+name+'»…');
    }catch(error){
      finishInstall(installError(error,'Не удалось начать установку оформления.'),true);
    }
  }

  window.__nativeStoreThemeResult=result=>{
    if(!install?.sent||result?.requestId!==install.requestId)return;
    const {name,startedAt}=install;
    if(result.done){
      const message=result.message||(result.ok?'Оформление «'+name+'» установлено.':'KD не подтвердила установку оформления.');
      const seconds=((performance.now()-startedAt)/1000).toLocaleString('ru-RU',{maximumFractionDigits:1});
      finishInstall(message+(result.ok?' От нажатия '+seconds+' с.':''),!result.ok);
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
    if(themeName)themeName.textContent=previewDesign?.name??designs[selected].name;
    const choose=body.querySelector('[data-shop-select]');
    if(choose)choose.disabled=!!customSession?.exclusive;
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
    syncThemeFields();
    syncInstall();
  }

  function unloadPreview(){
    if(frame&&isAnimation())animationAction('release');
    clearTimeout(loadTimeout);
    frame?.remove();
    frame=null;
    if(customSession){
      customSession.queue=customSession.queue.filter(job=>job.action==='set'||job.action==='positions'||
        job.action==='reset'||job.action==='libraryFont');
    }
    customSession=null;
    previewDesign=null;
    exportThemeId=null;
    previewReads?.abort();
    previewReads=null;
    ready=false;
    exportReady=false;
    backgroundRequest=null;
    fontRequests.clear();
    fontFileTarget=null;
    if(install&&!install.sent){
      clearTimeout(install.exportTimer);
      install=null;
      catalogPreviewPending=false;
      showInstall('Подготовка оформления прервана.');
    }
  }

  function loadPreview(index){
    const hadCustom=isCustom();
    unloadPreview();
    selected=index;
    profile=1;
    flashConnected=false;
    backlightLevel=5;
    muted=false;
    const card=designs[index];
    const inspectKey=card.revision&&!card.custom&&!builtins.some(item=>item.id===card.id)?card.revision+'/'+card.id:null;
    const inspected=inspectKey?inspectedPages.get(inspectKey):null;
    const design=inspected?.theme?{
      ...inspected.theme,name:card.name,storeCardId:card.id,storeRevision:card.revision
    }:card;
    previewDesign=design;
    body.querySelector('.shop-preview').classList.toggle('has-theme-settings',editor&&design.custom===true);
    body.querySelector('.shop-preview').classList.toggle('clock-editor',isClockEditor(design));
    body.querySelector('[data-clock-quick]')?.replaceChildren();
    if(design.custom||hadCustom)installStatus={message:'',error:false};
    customStatus('');
    body.querySelector('#shopPreviewTitle').textContent=design.name;
    body.querySelector('#shopPreviewDescription').textContent=design.description;
    if(design.custom){
      const bytes=crypto.getRandomValues(new Uint8Array(16));
      customSession={design,token:Array.from(bytes,byte=>byte.toString(16).padStart(2,'0')).join(''),
        values:{},loaded:false,kd:null,sequence:0,ack:0,lastState:'',exclusive:false,editingPosition:false,
        queue:[],flight:null,fields:new Map(),edits:new Map(),draft:new Map()};
      body.querySelector('[data-theme-settings-fields]')?.replaceChildren();
    }
    syncControls();
    if(document.hidden)return;

    const status=body.querySelector('#shopPreviewStatus');
    status.textContent='Загружается предпросмотр…';
    status.hidden=false;
    if(inspectKey&&window.chrome?.webview){
      if(!inspected){
        const info={pending:true};
        inspectedPages.set(inspectKey,info);
        customRequest('inspect',{id:card.id,catalogRevision:card.revision},result=>{
          info.pending=false;
          info.theme=result.ok?customDesign(result.theme):null;
          if(body&&designs[selected]?.id===card.id&&designs[selected]?.revision===card.revision)loadPreview(selected);
        });
        return;
      }
      if(inspected.pending)return;
    }
    if(design.custom&&!design.installed){
      status.textContent='Загрузите пакет в разделе «Темы».';
      return;
    }
    previewReads=new AbortController();
    frame=document.createElement('iframe');
    frame.title='Предпросмотр «'+design.name+'»';
    frame.tabIndex=-1;
    frame.setAttribute('sandbox','allow-scripts');
    frame.referrerPolicy='no-referrer';
    frame.src=design.custom?design.previewUrl+'#'+customSession.token:
      storeThemeUrl(design.path??(design.id+'.html'),design.revision);
    if(!design.custom&&!builtins.some(item=>item.id===design.id)){
      const currentFrame=frame;
      frame.addEventListener('load',()=>{
        if(frame!==currentFrame||ready)return;
        clearTimeout(loadTimeout);
        ready=true;status.hidden=true;
        if(!exportReady)installStatus={message:'Для этой темы доступен только предпросмотр.',error:false,exportUnavailable:true};
        syncControls();
      },{once:true});
    }
    body.querySelector('.shop-display').append(frame);
    loadTimeout=setTimeout(()=>{
      if(design.custom){
        status.hidden=false;status.textContent='Тема не подключила предпросмотр.';
      }else{
        unloadPreview();
        status.textContent='Предпросмотр не загрузился. Выберите интерфейс ещё раз.';
      }
    },12000);
    if(design.custom)queueThemeRequest(customSession,'load');
  }

  function send(action){
    frame.contentWindow.postMessage({kind:'medved-store-action',action},'*');
  }

  function updateIndicators(){
    if(isCustom()){sendThemeState();return;}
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

  const sharedClockFonts=new Map();
  let loadingClockFonts=null;

  function syncFontControls(target){
    const pending=loadingClockFonts===frame||fontRequests.has(target)||savingAssets.has(target);
    const select=fontSelect(target),upload=body?.querySelector('#shopUploadFont-'+target);
    if(select){select.disabled=pending;updateFontCaption(select);}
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
    const select=fontSelect(target);
    if(!select)return;
    const options=new Map(Array.from(select.options,option=>[option.value,option]));
    function add(label,value){
      if(options.has(value))options.get(value).textContent=label;
      else select.add(new Option(label,value));
    }
    if(file)add('Свой · '+file.name,'custom');
    else options.get('custom')?.remove();
    const counts=new Map();
    for(const entry of sharedClockFonts.values()){
      const name=entry.name.toLowerCase();
      counts.set(name,(counts.get(name)??0)+1);
    }
    for(const [choice,entry] of sharedClockFonts){
      const suffix=counts.get(entry.name.toLowerCase())>1?' · '+entry.id.slice(0,8):'';
      add(entry.name+suffix,choice);
    }
  }

  async function changeFont(target,value,file=null,saveChoice=true){
    const shared=sharedClockFonts.get(value);
    const asset=file??shared??(value==='custom'?clockSettings.fontFiles[target]:null);
    if(value==='custom'&&!asset)return;
    const requestId=++requestSequence;
    const request={requestId,file:saveChoice&&asset instanceof File?asset:null,value,saveChoice,shared:!!shared};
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
      else{
        const choice='shared:'+asset.id;
        sharedClockFonts.set(choice,asset);
        delete clockSettings.fontFiles[slot];
        clockSettings.fonts[slot]=choice;
        appliedFonts[slot]=choice;
        if(ready&&isClock()){
          for(const [target] of clockFields)showUploadedFont(target);
          const select=fontSelect(slot);
          if(select){select.value=choice;updateFontCaption(select);}
        }
      }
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
    const selected=data.ok===false?appliedFonts[data.target]:(request.shared&&data.value==='custom'?request.value:data.value);
    appliedFonts[data.target]=selected;
    clockSettings.fonts[data.target]=selected;
    const select=fontSelect(data.target);
    if(select)select.value=selected;
    if(request.saveChoice&&selected===request.value&&data.ok!==false){
      if(request.file)void saveClockAsset(data.target,request.file);
      else saveClockValue(data.target,'font',selected);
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

  async function restoreClockSettings(data){
    setFontFileStatus('');
    const owner=frame;
    loadingClockFonts=owner;
    savingAssets.add(owner);
    for(const [target] of clockFields)syncFontControls(target);
    try{
      const catalog=await storeClockStorage.listFonts();
      if(frame!==owner)return;
      sharedClockFonts.clear();
      for(const entry of catalog.entries)sharedClockFonts.set('shared:'+entry.id,entry);
      clockSettings.fonts={...catalog.appearance.fonts};
      clockSettings.fontFiles={...catalog.appearance.assets};
    }catch(error){if(frame===owner)setFontFileStatus(error.message,true);}
    finally{
      if(loadingClockFonts===owner)loadingClockFonts=null;
      savingAssets.delete(owner);
    }
    if(frame!==owner)return;
    for(const [target] of clockFields){
      const select=fontSelect(target);
      const fonts=data.fonts[target];
      if(select)select.replaceChildren(...fonts.map(font=>new Option(font.label,font.id)));
      showUploadedFont(target);
      const defaultFont=data.selectedFonts[target];
      appliedFonts[target]=defaultFont;
      const choice=clockSettings.fonts[target];
      const available=fonts.some(font=>font.id===choice)||sharedClockFonts.has(choice)||(choice==='custom'&&clockSettings.fontFiles[target]);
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
    if(isCustom()){
      customSession.draft.clear();
      queueThemeRequest(customSession,'reset');
      return;
    }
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
      if(!Number.isInteger(index)||!designs[index])return;
      selectedId=designs[index].id;
      if(index!==selected||!frame)loadPreview(index);
    }else if(button.hasAttribute('data-shop-select')){
      if(isCustom()&&!previewDesign.storeCardId&&(!previewDesign.installed||previewDesign.canDownload)){downloadThemePackage();return;}
      openChosenTheme=true;
      state.storeTheme=designs[selected].id;
      window.__desktop?.persist();
      navigate('display');
    }else if(button.hasAttribute('data-shop-catalog')){
      navigate('shop');
    }else if(button.hasAttribute('data-theme-position-edit')){
      toggleThemePosition();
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

  function drawCards(){
    const list=body?.querySelector('.shop-catalog');
    if(!list)return;
    const fragment=document.createDocumentFragment();
    designs.forEach((design,index)=>{
      const card=document.createElement('button'),title=document.createElement('strong'),price=document.createElement('span');
      card.type='button';card.className='card shop-item';card.dataset.shopDesign=String(index);
      card.setAttribute('aria-pressed',String(index===selected));
      title.textContent=design.name;price.className='shop-price';price.textContent='Бесплатно';
      card.append(title,price);fragment.append(card);
    });
    list.replaceChildren(fragment);
    paintInstalledTheme();
  }

  function validThemeId(value){
    return Number.isInteger(value)&&value>0&&value<=2147483647;
  }

  function validThemePath(path){
    if(typeof path!=='string')return false;
    const parts=path.split('/');
    return parts.length<=2&&!parts.some(part=>!part||part==='.'||part==='..'||/[\x00-\x1f\\:?#]/.test(part))&&
      (parts.length===1?/\.html$/i.test(parts[0]):/^index\.html$/i.test(parts[1]));
  }

  function storeThemeUrl(path,revision){
    return 'https://medved.local/store/'+(revision?revision+'/':'')+path.split('/').map(encodeURIComponent).join('/');
  }

  function syncCatalogPreview(){
    if(!body)return;
    const index=designs.findIndex(design=>design.id===selectedId);
    selected=index<0?0:index;
    drawCards();
    if(install){
      catalogPreviewPending=true;
      syncControls();
      return;
    }
    const design=designs[selected];
    const sameCard=previewDesign?.storeCardId?
      previewDesign.storeCardId===design.id&&previewDesign.storeRevision===design.revision:
      previewDesign?.id===design.id&&previewDesign?.revision===design.revision&&previewDesign.installed===design.installed;
    if(!sameCard)loadPreview(selected);
    else{
      if(!previewDesign?.storeCardId){previewDesign=design;if(customSession)customSession.design=design;}
      syncControls();
    }
  }

  window.__nativeStoreCatalog=result=>{
    if(!result||result.requestId!=null&&result.requestId!==catalogRequest||
       !Array.isArray(result.themes)||result.revision!==null&&
       (typeof result.revision!=='string'||!/^[a-f0-9]{40}$/.test(result.revision)))return;
    const remote=Array.isArray(result.customThemes)?result.customThemes:[];
    if(result.revision&&result.revision===catalogRevision&&!remote.length&&!customLocal.size&&!designs.some(design=>design.source==='folder')&&
       !result.themes.some(theme=>theme?.custom))return;
    const baseEntries=result.revision?builtins:designs.filter(design=>!design.custom);
    const entries=new Map(baseEntries.map(design=>[design.id,design])),seen=new Set();
    for(const theme of result.revision?result.themes:[]){
      if(theme?.custom)continue;
      if(typeof theme?.id!=='string'||!theme.id||!validThemePath(theme.path))continue;
      if(seen.has(theme.id))continue;
      seen.add(theme.id);
      const base=entries.get(theme.id);
      const name=typeof theme.title==='string'&&theme.title.trim()?theme.title.trim():base?.name??theme.id;
      const description=typeof theme.description==='string'&&theme.description.trim()?theme.description.trim():base?.description??'';
      entries.set(theme.id,{id:theme.id,path:theme.path,name,description,
        version:theme.version||base?.version,revision:result.revision,
        themeId:base?.themeId??(validThemeId(theme.themeId)&&theme.themeId>5?theme.themeId:null)});
    }
    for(const theme of [...result.themes.filter(theme=>theme?.custom),...remote]){
      const design=customDesign(theme);
      if(!design)continue;
      entries.set(design.id,design);
      if(design.installed&&design.source!=='folder')customLocal.set(design.id,design);
    }
    for(const [id,design] of customLocal){
      const catalog=entries.get(id);
      if(!catalog?.installed)entries.set(id,{...design,
        canDownload:catalog?.canDownload??design.canDownload,catalogRevision:catalog?.catalogRevision??design.catalogRevision});
    }
    if(result.revision&&result.revision!==catalogRevision){
      catalogRevision=result.revision;
      observedThemeIds.clear();
      inspectedPages.clear();
    }
    designs=Array.from(entries.values());
    syncCatalogPreview();
    paintInstalledTheme();
  };

  function acceptExporter(id){
    if(!validThemeId(id)||!previewDesign)return false;
    if(previewDesign.themeId!=null&&previewDesign.themeId!==id)return false;
    const builtin=builtins.find(design=>design.id===previewDesign.id);
    if(builtin)return id===builtin.themeId;
    if(id<=5||designs.some(design=>design.id!==previewDesign.id&&design.themeId===id))return false;
    const owner=observedThemeIds.get(id);
    if(owner&&owner!==previewDesign.id)return false;
    observedThemeIds.set(id,previewDesign.id);
    return true;
  }

  const completedMatches=new Map();
  let activeMatch=null,crcTable=null;
  function matchesPayload(encoded,target){
    // Discard different lengths before allocating or decoding a multi-megabyte payload.
    const length=4*Math.ceil(target.bytes/3);
    if(typeof encoded!=='string'||encoded.length<length||encoded.length>4*Math.ceil(6418400/3))return false;
    if(encoded.length!==length){
      if(!/[ \r\n\t]/.test(encoded))return false;
      encoded=encoded.replace(/[ \r\n\t]/g,'');
      if(encoded.length!==length)return false;
    }
    const binary=atob(encoded);
    if(binary.length!==target.bytes||!binary.startsWith('MTH1')||binary.charCodeAt(4)<1||binary.charCodeAt(4)>11)return false;
    if(!crcTable){
      crcTable=Uint32Array.from({length:256},(_,value)=>{
        for(let bit=0;bit<8;bit++)value=(value>>>1)^((value&1)?0xedb88320:0);
        return value;
      });
    }
    let crc=0xffffffff;
    for(let i=0;i<binary.length;i++)crc=(crc>>>8)^crcTable[(crc^binary.charCodeAt(i))&255];
    return ((~crc)>>>0)===parseInt(target.crc32,16);
  }

  function matchCatalogPage(theme,target,signal){
    // The preview and the probe have distinct WindowProxy objects, message listeners and request IDs.
    return new Promise(resolve=>{
      const probe=document.createElement('iframe');
      probe.inert=true;probe.tabIndex=-1;probe.setAttribute('aria-hidden','true');
      probe.style.cssText='position:fixed;left:-10000px;top:0;width:240px;height:135px;border:0;visibility:hidden;pointer-events:none';
      probe.setAttribute('sandbox','allow-scripts');
      probe.referrerPolicy='no-referrer';
      const builtin=builtins.find(design=>design.id===theme.id);
      let exporter=0,request=0,format=0,timer=0,previewTimer=0,formats=[];
      let pageReady=false,pageLoaded=false,pageReported=false,finished=false;
      function finish(result){
        if(finished)return;
        finished=true;
        clearTimeout(timer);
        clearTimeout(previewTimer);
        window.removeEventListener('message',onMessage);
        signal.removeEventListener('abort',cancel);
        probe.removeEventListener('load',onLoad);
        probe.remove();
        resolve(result);
      }
      function cancel(){finish(null);}
      async function previewOnly(){
        if(exporter||finished)return;
        // A sandboxed iframe also fires load on a 404. A valid HTML response is required
        // before treating a passive preview without its own ready message as a noncandidate.
        let valid=pageReported;
        if(!valid)try{
          const response=await fetch(probe.src,{signal});
          valid=response.ok&&response.headers.get('Content-Type')?.startsWith('text/html');
          await response.body?.cancel();
        }catch{}
        if(!exporter)finish(valid?false:null);
      }
      function readyPage(){
        pageReady=true;
        if(exporter&&!request)nextFormat();
        else if(pageLoaded&&!exporter&&!previewTimer)previewTimer=setTimeout(previewOnly,750);
      }
      function onLoad(){
        pageLoaded=true;
        if(!builtin||pageReported)readyPage();
      }
      function nextFormat(){
        clearTimeout(timer);
        format=formats.shift();
        if(!format){finish(false);return;}
        request=++requestSequence;
        timer=setTimeout(cancel,45000);
        probe.contentWindow.postMessage({kind:'medved-store-action',action:{type:'exportTheme',requestId:request,themeFormat:format}},'*');
      }
      function onMessage(event){
        if(event.source!==probe.contentWindow||event.origin!=='null')return;
        const data=event.data;
        if(data?.kind==='medved-store-export-ready'&&!exporter){
          if(!validThemeId(data.themeId)||(builtin?data.themeId!==builtin.themeId:data.themeId<=5)||
             (theme.themeId!=null&&theme.themeId!==data.themeId)){finish(false);return;}
          exporter=data.themeId;
          formats=[...new Set([10,11,target.format])].filter(value=>value>=1&&value<=11&&
            (exporter<=3||value>=10)&&!(exporter===1&&value===2));
          if(pageReady)nextFormat();
        }else if(data?.kind==='medved-store-ready'){
          pageReported=true;
          readyPage();
        }else if(exporter&&data?.kind==='medved-store-theme-export'&&data.requestId===request&&data.themeId===exporter){
          try{if(matchesPayload(data.base64,target)){finish(true);return;}}
          catch{finish(null);return;}
          nextFormat();
        }
      }
      window.addEventListener('message',onMessage);
      signal.addEventListener('abort',cancel,{once:true});
      probe.addEventListener('load',onLoad,{once:true});
      timer=setTimeout(cancel,12000);
      probe.src=storeThemeUrl(theme.path,target.revision);
      document.body.append(probe);
    });
  }

  function cancelMatch(){
    activeMatch?.controller.abort();
    activeMatch=null;
  }

  window.__nativeThemeMatch=async target=>{
    if(!target||document.hidden){cancelMatch();return;}
    if(!Number.isInteger(target.requestId)||target.requestId<1||!/^[a-f0-9]{40}$/.test(target.revision)||
       !/^[a-fA-F0-9]{8}$/.test(target.crc32)||!Number.isInteger(target.bytes)||target.bytes<1||target.bytes>6418400||
       !Array.isArray(target.themes)){cancelMatch();return;}
    const matched=new Set(target.matchedIds??[]);
    const key=JSON.stringify([target.revision,target.bytes,target.crc32,target.format,[...matched],target.themes.map(t=>[t.id,t.path,t.themeId])]);
    if(activeMatch?.key===key){activeMatch.requestId=target.requestId;return;}
    cancelMatch();
    const job=activeMatch={key,controller:new AbortController(),requestId:target.requestId};
    let id=null,complete=true;
    try{
      if(completedMatches.has(key))id=completedMatches.get(key);
      else{
        for(const theme of target.themes){
          if(matched.size>1)break;
          if(theme.id==='animation'||matched.has(theme.id))continue;
          if(typeof theme.id!=='string'||!validThemePath(theme.path)){complete=false;break;}
          const found=await matchCatalogPage(theme,target,job.controller.signal);
          if(job!==activeMatch)return;
          if(found===null){complete=false;break;}
          if(found)matched.add(theme.id);
        }
        if(complete){
          id=matched.size===1?[...matched][0]:null;
          completedMatches.set(key,id);
          if(completedMatches.size>8)completedMatches.delete(completedMatches.keys().next().value);
        }
      }
    }finally{
      if(activeMatch===job){
        activeMatch=null;
        window.chrome?.webview?.postMessage({command:'storeThemeMatchResult',requestId:job.requestId,revision:target.revision,id});
      }
    }
  };
  document.addEventListener('visibilitychange',()=>{if(document.hidden)cancelMatch();});

  function paint(container,editing){
    close();
    body=container;
    editor=editing;
    followInstalled=editor&&!openChosenTheme;
    openChosenTheme=false;
    if(editor||selectedId===null)selectedId=typeof state.storeTheme==='string'?state.storeTheme:builtins[0].id;
    if(followInstalled&&installedTheme.state==='installed'&&designs.some(matchesInstalledDesign))selectedId=installedTheme.id;
    const index=designs.findIndex(design=>design.id===selectedId);
    selected=index<0?0:index;
    body.innerHTML=`
      ${editor?`<div class="screen-theme-choice">
        <span>Выбранная тема</span>
        <strong data-screen-theme-name></strong>
        <button type="button" class="btn" data-shop-catalog>Темы</button>
      </div>`:''}
      <section class="card shop-preview" aria-labelledby="shopPreviewTitle">
        <div class="shop-display">
          <p id="shopPreviewStatus" class="shop-loading" role="status">Загружается предпросмотр…</p>
        </div>
        <div class="shop-preview-info">
          <h3 id="shopPreviewTitle"></h3>
          <div class="small" data-installed-theme></div>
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
          <fieldset class="shop-clock-settings" aria-label="Оформление часов" hidden disabled>

            <div class="clock-fast-colors">
              ${clockFields.map(([target,label])=>`
                <label for="shopColor-${target}">${label}
                  <input id="shopColor-${target}" type="color" value="#ffffff" data-shop-color="${target}" aria-label="Цвет · ${label}">
                </label>`).join('')}
            </div>
            <div class="clock-fast-fonts">

              ${clockFields.map(([target,label])=>`
                <div class="clock-font-pair">
                <label for="shopFont-${target}">${label}</label>
                <select id="shopFont-${target}" class="field" data-shop-font="${target}" aria-label="Шрифт · ${label}"></select>
                <button id="shopUploadFont-${target}" type="button" class="btn" data-shop-upload-font="${target}" aria-label="Загрузить шрифт · ${label}">Свой…</button>
                </div>`).join('')}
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
        ${editor?`<div class="display-theme-section" hidden>
          <fieldset class="display-theme-settings" data-theme-settings disabled>
            <legend>Оформление темы</legend>
            <div class="display-theme-fields" data-theme-settings-fields></div>
            <button type="button" class="btn" data-theme-position-edit aria-pressed="false" hidden>Настроить положение</button>
            <p class="shop-clock-status" data-theme-settings-status role="status"></p>
          </fieldset>
        </div>`:''}
      </section>
      ${editor?`<section class="card screen-device-controls" aria-labelledby="screenDeviceTitle">
        <h3 id="screenDeviceTitle">Дисплей KD</h3>
        <div class="choice">
          <button id="lcdThemeReset" type="button" class="btn" data-screen-reset hidden>Сброс</button>
          <button id="lcdRefresh" type="button" class="btn">Обновить</button>
          <button id="syncTime" type="button" class="btn">Синхронизировать время</button>
        </div>
      </section>`:`<div class="shop-catalog" role="group" aria-label="Интерфейсы дисплея"></div>`}`;
    if(editor){
      const settings=body.querySelector('.shop-clock-settings');
      const quick=document.createElement('fieldset');
      const colors=settings.querySelector('.clock-fast-colors'),fonts=settings.querySelector('.clock-fast-fonts');
      settings.prepend(makeClockMatrix([...colors.children],[...fonts.children]));
      colors.remove();fonts.remove();
      quick.setAttribute('data-clock-quick','');quick.setAttribute('aria-label','Оформление часов');
      quick.hidden=quick.disabled=true;
      body.querySelector('.shop-preview-info').after(settings,quick);
    }
    body.addEventListener('click',onClick);
    body.addEventListener('change',onChange);
    body.addEventListener('input',onInput);
    drawCards();
    loadPreview(selected);
    paintInstalledTheme();
    window.chrome?.webview?.postMessage({command:'storeCatalog',requestId:++catalogRequest});
    window.chrome?.webview?.postMessage({command:'installedThemeRead'});
  }

  window.addEventListener('message',event=>{
    if(!frame||event.source!==frame.contentWindow||event.origin!=='null')return;
    const data=event.data;
    if(isCustom()&&data?.channel===themeChannel){
      const session=customSession;
      if(data.channel!==themeChannel||data.token!==session.token||!data||Array.isArray(data))return;
      const keys=Object.keys(data);
      if(data.type==='ready'&&keys.length===3&&
         keys.every(key=>key==='channel'||key==='type'||key==='token')&&!ready){
        clearTimeout(loadTimeout);ready=true;
        body.querySelector('#shopPreviewStatus').hidden=true;
        sendThemeState();syncControls();
      }else if(data.type==='applied'&&keys.length===4&&
        keys.every(key=>key==='channel'||key==='type'||key==='token'||key==='sequence')&&
        Number.isSafeInteger(data.sequence)&&data.sequence>session.ack&&data.sequence<=session.sequence){
        session.ack=data.sequence;
        syncInstall();
      }else if(data.type==='position-change'&&keys.length===4&&
        keys.every(key=>key==='channel'||key==='type'||key==='token'||key==='values')){
        acceptThemePositions(session,data);
      }
      return;
    }
    if(data?.kind==='medved-store-export-ready'&&!exportReady&&acceptExporter(data.themeId)){
      exportThemeId=data.themeId;
      exportReady=true;
      if(installStatus.exportUnavailable)installStatus={message:'',error:false};
      syncControls();
    }else if(data?.kind==='medved-store-theme-export'){
      finishExport(data);
    }else if(!isCustom()&&data?.kind==='medved-store-ready'&&!ready){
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
  function retry(){if(body&&!frame&&!document.hidden&&!customSession?.exclusive)loadPreview(selected);}
  return {open,openScreen,close,updateIndicators,retry};
})();
