// Keyboard event arguments use PhysicalKeyboard.Code / ConsumerCode, not the
// short key names used by the shared Lua input commands.
window.medvedKeyboardLuaHelp=(()=>{
  'use strict';
  const topics=[['keys','Клавиши'],['events','События'],['commands','Команды'],['examples','Примеры']];
  const supported=new Set(('PressKey ReleaseKey PressAndReleaseKey IsModifierPressed IsKeyLockOn '+
    'IsMouseButtonPressed PressMouseButton ReleaseMouseButton PressAndReleaseMouseButton GetMousePosition '+
    'MoveMouseRelative MoveMouseTo MoveMouseToVirtual MoveMouseWheel Sleep GetRunningTime OutputLogMessage LaunchProgram').split(' '));
  const intro='Включите сценарий в нужном профиле клавиатуры (I, II или III). Пока Центр управления запущен, сценарий активного профиля работает и в трее. Клавиши сохраняют обычные действия.';
  const bindings='Новые правила конструктора привязаны к положению клавиш на схеме. Если две клавиши KD87A отправляют один код, правила для обеих приостанавливаются. Когда их назначения снова можно различить, правила возобновятся автоматически. Старые правила и ручной код по-прежнему используют коды Windows.';
  const args='OnEvent(event, arg, family) получает название события. Для клавиш arg — строка с кодом, например "KeyA" или "Numpad1". family указывает устройство, "KD" для KD87A и "NUM" для NumPad. При смене профиля arg и family равны nil.';
  const limits='На одно событие отводится до 1800 мс и менее 2 млн инструкций. Размер сценария до 256 КБ, память Lua до 16 МБ. Доступны string, table, math и utf8. Загрузка файлов и внешних библиотек отключена.';
  const handlerHint='В каждом примере свой OnEvent. Если в редакторе уже есть такой обработчик, перенесите в него только нужное условие.';
  const handler=body=>'function OnEvent(event, arg, family)\n  '+body.replace(/\n/g,'\n  ')+'\nend';
  const branch=(condition,body)=>'if '+condition+' then\n  '+body+'\nend';
  const events=[
    ['KEY_PRESSED','Клавиша нажата.','OutputLogMessage("Нажата %s на %s", arg, family)'],
    ['KEY_RELEASED','Клавиша отпущена.','OutputLogMessage("Отпущена %s на %s", arg, family)'],
    ['PROFILE_ACTIVATED','Сценарий профиля начал работу.','OutputLogMessage("Профиль включён")'],
    ['PROFILE_DEACTIVATED','Сценарий профиля завершает работу.','OutputLogMessage("Профиль отключён")']
  ].map(([name,description,body])=>[name,description,'',handler(branch('event == "'+name+'"',body))]);
  const examples=[
    ['Клавиша A на KD87A','Запишите в журнал нажатие A на основной клавиатуре.','',
      handler(branch('event == "KEY_PRESSED" and family == "KD" and arg == "KeyA"','OutputLogMessage("Нажата A")'))],
    ['Единица на NumPad','Отличайте цифровой блок от верхнего ряда клавиатуры. Для цифры 1 в верхнем ряду код будет "Digit1".','',
      handler(branch('event == "KEY_RELEASED" and family == "NUM" and arg == "Numpad1"','OutputLogMessage("Отпущена 1 на NumPad")'))],
    ['Shift и F8','Проверьте, удерживается ли Shift при нажатии F8.','',
      handler(branch('event == "KEY_PRESSED" and family == "KD" and arg == "F8"\n    and IsModifierPressed("shift")','OutputLogMessage("Shift + F8")'))],
    ['Время удержания пробела','Измерьте интервал между нажатием и отпусканием клавиши в миллисекундах.','',
      'local started\n'+handler('if family ~= "KD" or arg ~= "Space" then return end\nif event == "KEY_PRESSED" then\n  started = GetRunningTime()\nelseif event == "KEY_RELEASED" and started then\n  OutputLogMessage("Пробел удерживался %d мс", GetRunningTime() - started)\n  started = nil\nend')]
  ];
  function element(tag,cls,text){
    const el=document.createElement(tag);
    if(cls)el.className=cls;
    if(text!=null)el.textContent=text;
    return el;
  }
  function button(label,action){
    const b=element('button','btn',label);b.type='button';b.onclick=action;return b;
  }
  const note=text=>element('p','klh-note',text);
  const normalize=value=>String(value).toLowerCase().replace(/ё/g,'е');
  function mount(host,{insert}){
    const picker=window.medvedKeyPicker;
    const num=new Set(picker.numCodes),kd=new Set(medvedKdKeyMap.codes);
    kd.delete('Fn');
    // Windows can also report a remapped right Win key. Pause, Scroll Lock,
    // ISO and F13–F24 in the command picker have no physical input event here.
    kd.add('MetaRight');
    const allowed=k=>kd.has(k.code)||num.has(k.code);
    const media=picker.numCodes.slice(0,4).map((code,i)=>{
      const id=['play_pause','media_prev','media_next','mute'][i];
      return {code,id,label:fnCommandById(id)[1]};
    });
    const keys=[...picker.keys.filter(allowed),...media];
    const byCode=new Map(keys.map(key=>[key.code,key]));
    const commands=window.medvedG502LuaHelp.commands.filter(row=>supported.has(row[0].split('(')[0])).map(row=>{
      if(row[0].startsWith('IsMouseButtonPressed('))return [row[0],row[1],'Один номер кнопки Windows от 1 до 5. События OnEvent относятся к клавиатуре и NumPad.',row[3]];
      return row;
    });
    const shell=element('div','klh'),top=element('div','klh-top'),tabs=element('div','klh-tabs');
    const search=element('input','field klh-search'),status=element('span','klh-status'),page=element('div','klh-page');
    search.type='search';search.placeholder='Найти клавишу, событие, команду или пример';
    search.setAttribute('aria-label','Поиск по всей справке Lua');status.setAttribute('role','status');
    top.append(search,status,tabs);shell.append(top,page);host.append(shell);
    let active='keys',board=null,copyTimer=null,closed=false;
    function notify(text){
      if(closed)return;
      clearTimeout(copyTimer);status.textContent=text;
      copyTimer=setTimeout(()=>{status.textContent='';},2400);
    }
    async function copy(text,code){
      try{
        await navigator.clipboard.writeText(text);
        notify('Скопировано');
      }catch{
        if(closed||!code.isConnected)return;
        const range=document.createRange(),selection=window.getSelection();
        range.selectNodeContents(code);selection.removeAllRanges();selection.addRange(range);
        let ok=false;
        try{ok=document.execCommand('copy');}catch{}
        if(ok)selection.removeAllRanges();
        notify(ok?'Скопировано':'Нажмите Ctrl + C');
      }
    }
    function snippet(text){
      const box=element('div','klh-snippet'),code=element('pre','',text),actions=element('div','klh-actions');
      const send=line=>{board?.pause();insert(line);};
      if(text.startsWith('LaunchProgram('))window.medvedLuaApps.guide(box,code,actions,button,copy,send);
      else actions.append(button('Копировать',()=>copy(text,code)),button('Вставить в редактор',()=>send(text)));
      box.append(code,actions);return box;
    }
    function group(title){
      const section=element('section','klh-group');section.append(element('h3','',title));page.append(section);return section;
    }
    function showKeys(initial){
      const panel=element('div','klh-board'),result=element('div','klh-result'),caps=new Map();
      page.append(panel,result,note('На схеме показаны стандартные назначения. Для ручного кода выбирайте клавишу, которую получает Windows после переназначения. У Fn нет отдельного события.'),note(bindings));
      function render(key,warning){
        result.replaceChildren();
        for(const [k,cap] of caps){
          cap.classList.toggle('active',k===key);cap.setAttribute('aria-pressed',String(k===key));
        }
        if(warning){result.append(note(warning));return;}
        if(!key){result.append(note('Выберите клавишу, чтобы увидеть её код и условие для вставки в OnEvent.'));return;}
        const family=num.has(key.code)?'NUM':'KD';
        const line=(family==='NUM'?'NumPad':'KD87A')+' · '+key.label+' · arg = "'+key.code+'" · family = "'+family+'"';
        const code=branch('event == "KEY_PRESSED" and family == "'+family+'" and arg == "'+key.code+'"','OutputLogMessage("Нажата %s на %s", arg, family)');
        result.append(element('strong','',line));
        if(key.lua)result.append(note('Для команд PressKey и ReleaseKey используйте "'+key.lua+'".'));
        if(key.code==='MetaRight')result.append(note('Правый Win доступен при переназначении клавиши.'));
        result.append(snippet(code));
      }
      board=picker.mount(panel,{accept:allowed,onChange:([key],warning)=>render(key,warning)});
      const pad=panel.querySelector('.remap-pad'),bar=panel.querySelector('.mkp-bar');
      function choose(key){
        if(key&&!key.id){board.select([key.code]);return;}
        board.select([]);
        if(!key){render(null,'Для этой клавиши нет события. Выберите клавишу на схеме.');return;}
        bar.querySelector('.mkp-result').textContent=key.label;
        bar.querySelector('button:last-child').disabled=false;
        render(key);
      }
      // The shared picker lists keyboard HID usages only. Add the four NumPad
      // consumer controls in its empty first row and accept the same codes by input.
      for(const [i,key] of media.entries()){
        const cap=element('button','remap-key klh-media');cap.type='button';cap.title=key.label+' · '+key.code;
        cap.setAttribute('aria-label',key.label);cap.setAttribute('aria-pressed','false');
        cap.style.gridColumn=String(i+1);cap.style.gridRow='1';cap.innerHTML=fnCommandIcon(key.id);
        cap.onclick=()=>choose(key);caps.set(key,cap);pad.append(cap);
      }
      const record=bar.querySelector('.mkp-record');
      picker.capture(record,(codes,released)=>{
        const code=codes[codes.length-1];
        if(!released)picker.choose(record,[code],()=>choose(byCode.get(code)));
      });
      if(initial)choose(initial);
    }
    function show(id=active,key){
      active=id;board?.destroy();board=null;page.replaceChildren();page.scrollTop=0;
      const words=normalize(search.value.trim()).split(/\s+/).filter(Boolean),finding=!!words.length;
      const matches=text=>words.every(word=>normalize(text).includes(word));
      for(const b of tabs.children)b.setAttribute('aria-pressed',String(!finding&&b.dataset.topic===active));
      if(!finding&&active==='keys'){showKeys(key);return;}
      if(finding){
        const hits=keys.filter(k=>matches(['клавиши',k.label,k.lua,k.code,num.has(k.code)?'NUM NumPad цифровой блок':'KD KD87A',
          /^Meta/.test(k.code)?'Win Windows':'',/^Arrow/.test(k.code)?'стрелка':''].join(' ')));
        if(hits.length){
          const section=group('Клавиши'),chips=element('div','klh-hits');
          for(const k of hits){
            const chip=button(k.label+' · '+k.code,()=>picker.choose(chip,[k.code],()=>{search.value='';show('keys',k);}));
            chips.append(chip);
          }
          section.append(chips);
        }
      }
      for(const [name,title,items,notes] of [
        ['events','События',events,[intro,bindings,args,limits,handlerHint]],
        ['commands','Команды',commands,['Вставляйте команды внутрь условия в OnEvent. Команды ввода отправляют нажатия и движения мыши в Windows. В разделе «Клавиши» указаны имена для PressKey и коды для arg.']],
        ['examples','Примеры',examples,[handlerHint]]
      ]){
        if(!finding&&active!==name)continue;
        const rows=items.filter(row=>matches(title+' '+row.join(' ')));
        if(!rows.length&&!notes.some(matches))continue;
        const section=group(title);
        for(const text of notes)section.append(note(text));
        for(const [i,[label,description,params,code]] of rows.entries()){
          const card=element('details','klh-card'),summary=element('summary');
          summary.append(element('strong','',label),element('span','',description));card.append(summary);
          if(params)card.append(note(params));
          card.append(snippet(code));card.open=rows.length===1||(!finding&&name==='examples'&&i===0);
          section.append(card);
        }
      }
      if(!page.children.length)page.append(note('Ничего не найдено. Попробуйте название клавиши, события или команды.'));
    }
    for(const [id,label] of topics){
      const tab=button(label,()=>{search.value='';show(id);});tab.dataset.topic=id;tabs.append(tab);
    }
    search.oninput=()=>show();show();
    return {pause(){board?.pause();},destroy(){closed=true;clearTimeout(copyTimer);board?.destroy();board=null;shell.remove();}};
  }
  return {mount};
})();
