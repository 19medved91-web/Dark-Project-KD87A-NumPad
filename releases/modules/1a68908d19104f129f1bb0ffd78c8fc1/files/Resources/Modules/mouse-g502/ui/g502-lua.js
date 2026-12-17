window.medvedG502Lua = (() => {
  'use strict';
  let active=null,serial=0;
  // Retain only unfinished edits. DOM nodes, guide listeners and timers belong
  // to the visible profile and are released on leaving the workspace.
  const drafts=new Map();
  const marker='-- MEDVED.G502/1 ';
  const modifiers=[['','Без модификатора'],['shift','Shift'],['ctrl','Ctrl'],['alt','Alt']];
  const events=[['press','При нажатии'],['release','При отпускании']];
  const keys=[
    ['snip','Снимок области экрана','lgui lshift s'],
    ['print','Снимок всего экрана','printscreen'],
    ['window','Снимок активного окна','lalt printscreen'],
    ['copy','Копировать','lctrl c'],['paste','Вставить','lctrl v'],
    ['cut','Вырезать','lctrl x'],['undo','Отменить действие','lctrl z'],
    ['select','Выделить всё','lctrl a'],['find','Найти','lctrl f'],
    ['save','Сохранить','lctrl s'],['tab','Новая вкладка','lctrl t'],
    ['switch','Сменить окно','lalt tab'],['back','Назад','lalt left'],['forward','Вперёд','lalt right'],
    ['desktop','Показать рабочий стол','lgui d'],['files','Проводник','lgui e'],
    ['clipboard','История буфера обмена','lgui v'],['emoji','Панель эмодзи','lgui period'],
    ['task','Диспетчер задач','lctrl lshift escape'],['restore','Открыть закрытую вкладку','lctrl lshift t']
  ];
  function target(d){
    if(d?.onboardMode!==false)return null;
    const a=d.apps, map=a?.software, id=map?.editingId||a?.selectedId;
    return id ? map?.profiles?.find(p=>p.id===id) || (a?.softwareEditing?.id===id?a.softwareEditing:null) : a?.softwareEditing;
  }
  function allowed(key,mod){return !mod || key[2].split(' ').includes('l'+mod);}
  function isMacro(action){return action.startsWith('macro:');}
  function chordNames(action){return action.startsWith('keys:')?action.slice(5).split(' '):null;}
  function chordLabel(names){
    return names.map(name=>window.medvedKeyPicker.keys.find(k=>k.lua===name)?.label||name).join(' + ');
  }
  function usableChord(names,mod){
    const codes=new Set(window.medvedKeyPicker.keys.map(k=>k.lua).filter(Boolean));
    return names.length>0 && names.length<=32 && new Set(names).size===names.length &&
      names.every(name=>codes.has(name)) && (!mod || names.some(name=>name==='l'+mod || name==='r'+mod) &&
      names.some(name=>name!=='l'+mod && name!=='r'+mod));
  }
  function validRule(r){
    if(!r || !Number.isInteger(r.arg) || r.arg<1 || r.arg>16 ||
       !events.some(e=>e[0]===r.event) || !modifiers.some(m=>m[0]===r.mod) || typeof r.action!=='string')return false;
    if(r.action==='program')return window.medvedLuaApps.valid(r.app);
    if(isMacro(r.action))return r.action.length>6 && !/[\x00-\x1f\x7f]/.test(r.action) &&
      new TextEncoder().encode(r.action.slice(6)).length<=256;
    const chord=chordNames(r.action);
    return chord?usableChord(chord,r.mod):keys.some(k=>k[0]===r.action && allowed(k,r.mod));
  }
  function actionLua(r){
    if(r.action==='program')return window.medvedLuaApps.command(r.app);
    if(isMacro(r.action))return 'PlayMacro('+JSON.stringify(r.action.slice(6))+')';
    // The physical modifier is already down. Sending it again would release it on key-up.
    const chord=(chordNames(r.action)||keys.find(k=>k[0]===r.action)[2].split(' '))
      .filter(key=>!r.mod || (key!=='l'+r.mod && key!=='r'+r.mod));
    return 'PressAndReleaseKey('+chord.map(key=>JSON.stringify(key)).join(', ')+')';
  }
  function generated(rules){
    if(!rules.length)return '';
    const lines=['-- МЕДВЕДЬ · Правила профиля','do','  local previous = OnEvent'];
    if(rules.some(r=>r.arg===1))lines.push('  EnablePrimaryMouseButtonEvents(true)');
    lines.push('  function OnEvent(event, arg, family)',
      '    if previous then previous(event, arg, family) end',
      '    if event ~= "MOUSE_BUTTON_PRESSED" and event ~= "MOUSE_BUTTON_RELEASED" then return end',
      '    if IsModifierPressed("lgui") or IsModifierPressed("rgui") then return end',
      '    local shift = IsModifierPressed("shift")',
      '    local ctrl = IsModifierPressed("ctrl")',
      '    local alt = IsModifierPressed("alt")');
    for(const rule of rules){
      const event=rule.event==='press'?'MOUSE_BUTTON_PRESSED':'MOUSE_BUTTON_RELEASED';
      const condition=['shift','ctrl','alt'].map(key=>key===rule.mod?key:'not '+key).join(' and ');
      lines.push('    if event == "'+event+'" and arg == '+rule.arg+' and '+condition+' then',
        '      '+actionLua(rule),'      return','    end');
    }
    lines.push('  end','end');
    return lines.join('\n');
  }
  function compose(manual,rules,withData){
    if(!rules.length)return manual;
    return (manual?manual+'\n\n':'')+generated(rules)+(withData?'\n'+marker+JSON.stringify(rules):'');
  }
  function prefix(text,block){
    if(text===block)return '';
    return text.endsWith('\n\n'+block)?text.slice(0,-block.length-2):null;
  }
  function split(text){
    // Metadata travels in the Lua comment through backups. Never discard hand-edited source.
    const pos=text.lastIndexOf('\n'+marker);
    if(pos>=0){
      try{
        const rules=JSON.parse(text.slice(pos+marker.length+1));
        if(Array.isArray(rules) && rules.length && rules.every(validRule)){
          const manual=prefix(text.slice(0,pos),generated(rules));
          if(manual!==null && compose(manual,rules,true)===text)return {manual,rules};
        }
      }catch{}
    }
    return {manual:text,rules:[]};
  }
  function create(tag,cls,label){
    const node=document.createElement(tag);
    if(cls)node.className=cls;
    if(label!=null)node.textContent=label;
    return node;
  }
  function detach(){
    active?.destroy();
    active=null;
  }
  function render(panel,device,buttons,pending,send,help,showScript){
    const profile=target(device);
    if(!profile){detach();return;}
    const owner=JSON.stringify([device.profileKey||device.apps?.profileKey||device.deviceKey,profile.id]);
    const library=device.apps?.macros||[];
    const signature=JSON.stringify([owner,device.deviceKey,buttons,library.map(m=>[m.name,m.macro?.mode])]);
    if(!active||active.panel!==panel||active.signature!==signature){
      detach();
      active=mount(panel,profile,owner,device.deviceKey,buttons,library,send,showScript,signature);
    }
    active.sync(profile,pending,device.operationError||device.error,device.apps?.selectedId,help);
  }
  function mount(panel,profile,owner,key,buttons,library,send,showScript,signature){
    const id=profile.id,snapshot=drafts.get(owner);
    drafts.delete(owner);
    let original=snapshot?.original??profile.luaScript??'',savedEnabled=snapshot?.savedEnabled??!!profile.luaEnabled;
    let latest=profile,dirty=!!snapshot,disposed=false,reading=false,selectedId=null;
    const names=new Map();
    for(const m of library)names.set(m.name,(names.get(m.name)||0)+1);
    const macroChoices=library.filter(m=>m.name && ['once','toggle'].includes(m.macro?.mode) &&
      names.get(m.name)===1 && validRule({arg:1,event:'press',mod:'',action:'macro:'+m.name}))
      .map(m=>['macro:'+m.name,'Макрос · '+m.name]);
    let {manual,rules}=snapshot||split(original);
    let editing=false,baseline='',converted=false,checkId=0,saveRequest=null,busy=false,conflict=false;
    let tabBlock='',checkTimer,guide=null,caret=snapshot?.caret||null;
    const live=()=>!disposed&&panel.isConnected;
    panel.innerHTML=
      '<div class="kl-controls"><label class="kl-enable"><input type="checkbox" class="switch" role="switch">Включить сценарий Lua</label>'+
      '<span class="kl-status"></span><div class="kl-actions">'+
      '<button type="button" class="btn ml-revert" hidden>Отменить изменения</button>'+
      '<button type="button" class="btn ml-check">Проверить</button>'+
      '<button type="button" class="btn active ml-save">Сохранить</button></div></div>'+
      '<div class="kl-footer"><div class="ml-status kl-feedback" role="status" aria-live="polite"></div></div>'+
      '<section class="ml-body"><div class="kl-tabs ml-tabs" role="group" aria-label="Режим редактирования Lua">'+
      '<button type="button" class="btn ml-builder">Конструктор</button>'+
      '<button type="button" class="btn ml-code">Редактор Lua</button></div><div class="ml-visual">'+
      '<div class="ml-help">Выберите кнопку мыши, клавишу на клавиатуре и действие. Правило срабатывает вместе с обычным назначением кнопки.</div>'+
      '<div class="ml-rules"></div><div class="ml-add-row"><button type="button" class="btn ml-add">+ Добавить правило</button></div>'+
      '<div class="ml-note"></div></div><div class="ml-source" hidden>'+
      '<div class="ml-code-note"></div><div class="ml-editor"><pre class="ml-lines" aria-hidden="true"></pre>'+
      '<div class="ml-input"><pre class="ml-ink" aria-hidden="true"></pre>'+
      '<textarea wrap="off" spellcheck="false" autocapitalize="off" autocomplete="off" aria-label="Текст сценария Lua"></textarea></div></div>'+
      '<button type="button" class="btn ml-input-keys">Вставить клавиши</button></div>'+
      '<div class="ml-guide" hidden></div></section>';
    const q=s=>panel.querySelector(s),editor=q('textarea'),ink=q('.ml-ink'),numbers=q('.ml-lines'),
      enabled=q('.kl-enable input'),list=q('.ml-rules'),body=q('.ml-body'),status=q('.ml-status'),
      stateLabel=q('.kl-status'),saveButton=q('.ml-save'),revert=q('.ml-revert'),checkButton=q('.ml-check');
    enabled.checked=snapshot?.enabled??(original.trim()?savedEnabled:true);
    const sample=buttons.find(b=>b.label.startsWith('G4 ')) || buttons.find(b=>b.arg===4) || buttons[0];
    const example={arg:sample?.arg||4,event:'press',mod:'shift',action:'snip'};
    const sampleLabel=sample?.label.split(' · ')[0]||'кнопка 4';
    function report(message='',kind=''){status.textContent=message;status.dataset.kind=kind;}
    function lock(){
      const saving=!!saveRequest;
      saveButton.disabled=saving||busy||conflict||!!checkId||!dirty;
      checkButton.disabled=saving||!!checkId;
      revert.hidden=!dirty&&!conflict;
      revert.disabled=saving||busy;
      body.inert=enabled.disabled=saving;
      const switching=dirty&&enabled.checked!==savedEnabled;
      if(dirty&&!switching&&!status.textContent)report('Есть несохранённые изменения.','draft');
      else if(switching&&status.dataset.kind==='draft')report();
      stateLabel.textContent=switching?(enabled.checked?'Сохраните, чтобы включить':'Сохраните, чтобы выключить'):
        !original.trim()?'':!savedEnabled?'Сценарий выключен':
        selectedId&&selectedId!==id?'Запустится с профилем «'+latest.name+'»':'Сценарий включён';
      stateLabel.dataset.active=String(!switching&&savedEnabled&&selectedId===id);
    }
    function changed(toggle=false){
      if(!toggle&&dirty&&!checkId&&(!status.textContent||status.dataset.kind==='draft'))return;
      dirty=true;checkId=0;clearTimeout(checkTimer);
      if(!conflict)report();
      lock();
    }
    function choices(rule){
      const names=chordNames(rule.action);
      return [['program','Запустить программу'],...keys.filter(k=>allowed(k,rule.mod)).map(k=>[k[0],k[1]])]
        .concat(names && usableChord(names,rule.mod)?[[rule.action,chordLabel(names)]]:[])
        .concat(macroChoices);
    }
    function pick(parent,title,values,value,change){
      const field=create('label','ml-field'),select=create('select','field');
      field.append(create('span',null,title),select);
      if(!values.some(v=>v[0]===value)){
        const names=typeof value==='string'?chordNames(value):null;
        const title=names?chordLabel(names):keys.find(k=>k[0]===value)?.[1]||String(value).replace(/^macro:/,'');
        select.add(new Option('Недоступно · '+title,String(value)));
      }
      for(const v of values)select.add(new Option(v[1],String(v[0])));
      select.value=String(value);select.title=select.selectedOptions[0]?.text||'';
      select.onchange=()=>{select.title=select.selectedOptions[0].text;if(change(select.value)!==false)changed();};
      parent.append(field);return select;
    }
    function add(rule){
      if(!sample)return;
      if(!rule){
        const free=[sample,...buttons].find(b=>!rules.some(r=>r.arg===b.arg && r.mod==='' && r.event==='press'));
        rule={arg:(free||sample).arg,event:'press',mod:'',action:'snip'};
      }
      rules.push({...rule});draw();changed();
      list.lastElementChild.querySelector('select').focus();
    }
    function draw(){
      list.replaceChildren();
      const tips=[];
      if(manual.trim())tips.push('В профиле есть ручной код. Он сохранится в редакторе Lua и выполнится перед правилами.');
      if(!buttons.length)tips.push('Нет данных о кнопках мыши. Обновите состояние устройства. Ручной код доступен в редакторе.');
      if(macroChoices.length)tips.push('Из библиотеки доступны макросы с уникальным именем в режимах «Без повтора» и «Переключатель».');
      q('.ml-note').textContent=tips.join(' ');
      q('.ml-add').disabled=!buttons.length;
      if(!rules.length && sample){
        const box=create('div','ml-example'),desc=create('div');
        desc.append(create('strong',null,'Shift + '+sampleLabel+' → Снимок области экрана'),
          create('div',null,'Удерживайте Shift на клавиатуре и нажмите '+sampleLabel+' на мыши.'));
        const use=create('button','btn','Использовать пример');use.type='button';use.onclick=()=>add(example);
        box.append(desc,use);list.append(box);
      }
      rules.forEach((r,i)=>{
        const row=create('div','ml-rule'),head=create('div','ml-row'),fields=create('div','ml-fields');
        const label=create('strong'),del=create('button','btn ml-remove','Удалить');
        del.type='button';del.setAttribute('aria-label','Удалить правило '+(i+1));
        del.onclick=()=>{rules.splice(i,1);draw();changed();};
        function describe(){
          const name=buttons.find(b=>b.arg===r.arg)?.label.split(' · ')[0]||'Кнопка '+r.arg;
          const mod=modifiers.find(m=>m[0]===r.mod)[1];
          label.textContent=(r.mod?mod+' + ':'')+name+' → '+(choices(r).find(c=>c[0]===r.action)?.[1]||'Действие недоступно');
        }
        head.append(label,del);row.append(head,fields);list.append(row);
        pick(fields,'Кнопка мыши',buttons.map(b=>[b.arg,b.label]),r.arg,v=>{r.arg=Number(v);describe();});
        const modField=create('div','ml-field'),modRow=create('div','ml-mod');
        const modButton=create('button','btn',modifiers.find(m=>m[0]===r.mod)[1]);
        const clear=create('button','btn ml-clear-mod','×');
        modButton.type=clear.type='button';clear.hidden=!r.mod;
        clear.title='Убрать модификатор';clear.setAttribute('aria-label',clear.title);
        modButton.title='Выбрать Shift, Ctrl или Alt на клавиатуре';
        modField.append(create('span',null,'Удерживать'),modRow);modRow.append(modButton,clear);fields.append(modField);
        function setMod(mod){
          if(!live() || !rules.includes(r) || r.mod===mod)return;
          r.mod=mod;
          draw();changed();
          if(!choices(r).some(c=>c[0]===r.action) && !conflict)
            report('Удерживаемая клавиша меняет действие. Выберите подходящую команду или своё сочетание.','error');
        }
        clear.onclick=()=>setMod('');
        modButton.onclick=async()=>{
          const choice=await window.medvedKeyPicker.pick({mode:'lua',title:'Удерживать Shift, Ctrl или Alt',
            multiple:false,accept:k=>/^[lr](shift|ctrl|alt)$/.test(k.lua)});
          if(choice?.length)setMod(choice[0].lua.slice(1));
        };
        pick(fields,'Событие',events,r.event,v=>{r.event=v;});
        async function chooseApp(){
          const app=await window.medvedLuaApps.pick(r.app,row);
          if(!app || !live() || !row.isConnected || !rules.includes(r) || !window.medvedLuaApps.valid(app))return;
          r.app=app;r.action='program';draw();changed();
        }
        const actions=pick(fields,'Действие',choices(r),r.action,v=>{
          if(v==='print'||v==='window'){
            actions.value=r.action;actions.title=actions.selectedOptions[0].text;
            chooseKdTop(actions,()=>{
              if(!live()||!rules.includes(r))return;
              delete r.app;r.action=v;draw();changed();
            });
            return false;
          }
          if(v==='program'){
            // Keep the current rule and dropdown intact until the picker confirms a program.
            actions.value=r.action;actions.title=actions.selectedOptions[0].text;
            chooseApp();return false;
          }
          const hadProgram=r.action==='program';
          delete r.app;r.action=v;
          if(hadProgram)draw();else describe();
        });
        if(r.action==='program'){
          const app=create('button','btn ml-program',r.app.name);
          app.type='button';app.title=r.app.path;app.setAttribute('aria-label','Изменить программу · '+r.app.name);
          app.onclick=chooseApp;fields.append(app);
        }
        const custom=create('button','btn ml-chord','Своё сочетание');
        custom.type='button';custom.title='Выбрать клавиши для действия';
        custom.onclick=async()=>{
          const initial=chordNames(r.action)||[];
          const choice=await window.medvedKeyPicker.pick({mode:'lua',title:'Клавиши для действия',multiple:true,
            initial:initial.map(name=>window.medvedKeyPicker.keys.find(k=>k.lua===name)?.code).filter(Boolean),
            note:r.mod?'Включите в сочетание удерживаемую клавишу '+modifiers.find(m=>m[0]===r.mod)[1]+'.':'',
            validate:items=>usableChord(items.map(item=>item.lua),r.mod)?'':
              (r.mod?'Включите в сочетание удерживаемую клавишу и клавишу действия.':'Выберите от 1 до 32 клавиш.')});
          if(!live() || !rules.includes(r) || !choice?.length)return;
          const names=choice.map(item=>item.lua);
          if(!usableChord(names,r.mod))return;
          delete r.app;r.action='keys:'+names.join(' ');draw();changed();
        };
        fields.append(custom);
        describe();
      });
    }
    const syncScroll=createLuaScrollSync(editor,ink,numbers);
    function codeChanged(){
      paintLuaSource(editor.value,ink,numbers);
      syncScroll();
      q('.ml-code-note').textContent=tabBlock?(prefix(editor.value,tabBlock)===null?
        'Вы изменили текст правил. При сохранении они станут ручным кодом. Отмените правку, чтобы оставить их в конструкторе.':
        'Добавляйте свой код выше блока «МЕДВЕДЬ». Если изменить сам блок, его правила перейдут в ручной код.'):
        'Сценарий запускается в Центре при активации этого профиля. Проверка синтаксиса не запускает сценарий.';
    }
    function readEditor(){
      if(!editing || editor.value===baseline)return;
      const before=tabBlock?prefix(editor.value,tabBlock):null;
      if(before===null){
        if(rules.length)converted=true;
        manual=editor.value;rules=[];tabBlock='';
      }else manual=before;
      baseline=editor.value;
    }
    function rememberCaret(){
      caret={pos:editor.selectionEnd,top:editor.scrollTop,left:editor.scrollLeft};
    }
    function showGuide(help){
      if(help===reading)return;
      reading=help;
      q('.kl-controls').hidden=q('.kl-footer').hidden=q('.ml-tabs').hidden=help;
      q('.ml-guide').hidden=!help;
      q('.ml-visual').hidden=help||editing;
      q('.ml-source').hidden=help||!editing;
      if(help){
        if(editing)rememberCaret();
        if(!guide)guide=window.medvedG502LuaHelp.mount(q('.ml-guide'),{buttons,sample,insert,create});
        guide.show();
      }else guide?.pause();
    }
    function tab(code){
      if(editing){rememberCaret();readEditor();}
      editing=code;
      q('.ml-builder').setAttribute('aria-pressed',String(!code));
      q('.ml-code').setAttribute('aria-pressed',String(code));
      q('.ml-source').hidden=reading||!code;q('.ml-visual').hidden=reading||code;
      if(code){
        tabBlock=generated(rules);
        const source=compose(manual,rules,false);
        if(editor.value!==source)editor.value=source;
        baseline=editor.value;
        const pos=caret?.pos??manual.length;
        editor.setSelectionRange(pos,pos);
        editor.scrollTop=caret?.top||0;editor.scrollLeft=caret?.left||0;codeChanged();
      }else{
        draw();
        if(converted && !conflict)report('Изменённые правила сохранены в черновике как ручной код.');
      }
    }
    function insert(source,button=example.arg){
      if(!live() || saveRequest)return;
      if(reading)showScript();
      if(!live() || reading)return;
      if(editing){rememberCaret();readEditor();}
      // Never replace a selection or split the machine-generated rule block.
      const pos=Math.min(caret?.pos??manual.length,manual.length);
      let before=manual.slice(0,pos),after=manual.slice(pos);
      if(!manual.trim()){
        before=(button===1?'EnablePrimaryMouseButtonEvents(true)\n':'')+
          'function OnEvent(event, arg, family)\n  if event == "MOUSE_BUTTON_PRESSED" and arg == '+button+' then\n    ';
        after='\n  end\nend';
      }
      const indent=before.slice(before.lastIndexOf('\n')+1).match(/^[ \t]*/)[0];
      if(/\S/.test(before.slice(before.lastIndexOf('\n')+1)))before+='\n'+indent;
      if(/\S/.test(after.split('\n',1)[0]))after='\n'+indent+after;
      const part=source.replace(/\n/g,'\n'+indent);
      if(new TextEncoder().encode(compose(before+part+after,rules,true)).length>262144){
        report('Вставка превысит размер сценария 256 КБ.','error');return;
      }
      manual=before+part+after;
      caret={pos:before.length+part.length,top:0,left:0};
      editing=false;tab(true);changed();editor.focus({preventScroll:true});
      editor.scrollTop=Math.max(0,(before+part).split('\n').length*20-editor.clientHeight/2);
      syncScroll();
    }
    function getDraft(){
      if(editing && editor.value!==baseline){
        const before=tabBlock?prefix(editor.value,tabBlock):null;
        if(before===null)return {manual:editor.value,rules:[]};
        return {manual:before,rules};
      }
      return {manual,rules};
    }
    function draft(forSave){
      const current=getDraft(),seen=new Set();
      const text=compose(current.manual,current.rules,true);
      if(!text.trim()){
        if(forSave && original.trim())return '';
        report('Добавьте правило или введите код в редакторе Lua.','error');return null;
      }
      const unchanged=original===text && (!enabled.checked||savedEnabled);
      for(const [i,r] of current.rules.entries()){
        const code=[r.arg,r.mod,r.event].join('/');
        let problem='';
        if(seen.has(code))problem='эта кнопка, клавиша и событие уже выбраны в другом правиле.';
        else if(!unchanged && enabled.checked && !buttons.some(b=>b.arg===r.arg))problem='кнопка недоступна для этой мыши.';
        else if(!validRule(r))problem='удерживаемая клавиша должна входить в сочетание для действия.';
        else if(!unchanged && enabled.checked && !choices(r).some(c=>c[0]===r.action))problem='выберите доступный макрос из библиотеки.';
        if(problem){report('Правило '+(i+1)+' — '+problem,'error');return null;}
        seen.add(code);
      }
      if(new TextEncoder().encode(text).length>262144){
        report('Размер сценария превышает 256 КБ.','error');return null;
      }
      return text;
    }
    function check(){
      if(checkId||saveRequest)return;
      const text=draft(false);if(text===null)return;
      serial=serial>=2147483647?1:serial+1;
      checkId=serial;report('Проверяю синтаксис…');lock();
      try{
        window.chrome.webview.postMessage({command:'g502LuaCheck',requestId:checkId,script:text});
        if(checkId)checkTimer=setTimeout(()=>checked(checkId,'Нет ответа от проверки Lua. Попробуйте ещё раз.'),9000);
      }catch{checked(checkId,'Нет связи с Центром управления.');}
    }
    function checked(requestId,error){
      if(!checkId||checkId!==requestId)return;
      clearTimeout(checkTimer);checkId=0;lock();
      if(!conflict)report(error || 'Синтаксис проверен. Ошибок нет.',error?'error':'ok');
    }
    function save(){
      if(saveButton.disabled||reading)return;
      const script=draft(true);
      if(script===null)return;
      const run=!!script && enabled.checked;
      if(script===original && run===savedEnabled){
        dirty=false;enabled.checked=run;report();lock();return;
      }
      saveRequest={script,enabled:run};
      report('Проверяю и сохраняю…');lock();
      send('appsSoftwareLua',{deviceKey:key,profileId:id,...saveRequest});
      if(saveRequest && !busy){saveRequest=null;lock();report('Завершите выбор профиля и повторите сохранение.','error');}
    }
    function reload(){
      checkId=0;clearTimeout(checkTimer);
      original=latest.luaScript||'';savedEnabled=!!latest.luaEnabled;
      ({manual,rules}=split(original));
      dirty=conflict=converted=editing=false;
      caret=null;tabBlock=baseline=editor.value='';
      enabled.checked=original.trim()?savedEnabled:true;
      report();tab(!!manual.trim()&&!rules.length);lock();
    }
    function sync(current,pending,error,selected,help){
      latest=current;busy=!!pending;selectedId=selected;
      const text=current.luaScript||'',run=!!current.luaEnabled;
      if(saveRequest && !busy){
        const request=saveRequest;saveRequest=null;
        if(error)report(error,'error');
        else if(text===request.script && run===request.enabled){
          original=text;savedEnabled=run;dirty=false;enabled.checked=run;
          report('Сценарий сохранён.','ok');
        }else report('Сохранение профиля не подтверждено. Черновик сохранён в редакторе.','error');
      }
      const stale=original!==text||savedEnabled!==run;
      if(stale&&!dirty)reload();
      else if(stale!==conflict){
        conflict=stale;
        if(conflict)report('Сценарий профиля изменился. Скопируйте нужные правки и нажмите «Отменить изменения», чтобы загрузить сохранённый сценарий.','error');
        else report();
      }
      showGuide(help);lock();
    }
    q('.ml-builder').onclick=()=>{if(q('.ml-visual').hidden)tab(false);};
    q('.ml-code').onclick=()=>{if(!editing){tab(true);editor.focus();}};
    q('.ml-input-keys').onclick=async()=>{
      rememberCaret();
      const picked=await window.medvedKeyPicker.pick({mode:'lua',title:'Вставить клавиши',multiple:true,
        validate:items=>usableChord(items.map(item=>item.lua),'')?'':'Выберите от 1 до 32 клавиш.'});
      if(picked?.length)insert('PressAndReleaseKey('+picked.map(k=>JSON.stringify(k.lua)).join(', ')+')');
    };
    revert.onclick=reload;
    q('.ml-add').onclick=()=>add();checkButton.onclick=check;saveButton.onclick=save;
    enabled.onchange=()=>changed(true);
    editor.oninput=()=>{changed();codeChanged();};
    editor.onscroll=syncScroll;
    editor.onkeydown=e=>{
      if(e.key==='Tab'&&!e.shiftKey&&!e.ctrlKey&&!e.altKey){
        e.preventDefault();editor.setRangeText('  ',editor.selectionStart,editor.selectionEnd,'end');
        changed();codeChanged();
      }
    };
    panel.onkeydown=e=>{
      if(reading)return;
      if(e.ctrlKey && e.code==='KeyS'){e.preventDefault();save();}
      if(e.ctrlKey && e.code==='Enter'){e.preventDefault();check();}
      e.stopPropagation();
    };
    function destroy(){
      if(dirty){
        if(editing)rememberCaret();
        drafts.set(owner,{...getDraft(),original,savedEnabled,enabled:enabled.checked,editing,caret});
      }
      disposed=true;clearTimeout(checkTimer);guide?.destroy();
      panel.onkeydown=null;panel.replaceChildren();
    }
    tab(snapshot?.editing??(!!manual.trim()&&!rules.length));
    return {panel,signature,sync,checked,destroy};
  }
  window.__g502LuaChecked=(id,error)=>active?.checked(id,error);
  return {render,target,detach};
})();
