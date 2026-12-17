// Reference for the restricted API in native/g502-lua.c. All snippets are local text.
window.medvedG502LuaHelp=(()=>{
  'use strict';
  const keyArgs='От 1 до 32 клавиш. Используйте имена со схемы или скан-коды 1–511, кроме 256. У расширенных клавиш установлен бит 0x100.';
  const mouseArgs='От 1 до 32 номеров кнопок Windows. 1 — левая, 2 — средняя, 3 — правая, 4 — назад, 5 — вперёд.';
  const coords='x и y — целые числа от 0 до 65535. Начало в левом верхнем углу, конец в правом нижнем.';
  const commands=[
    ['PressKey(клавиша, …)','Нажимает клавиши и удерживает их до ReleaseKey.',keyArgs,'PressKey("lctrl")\nPressAndReleaseKey("c")\nReleaseKey("lctrl")'],
    ['ReleaseKey(клавиша, …)','Отпускает клавиши, нажатые сценарием.',keyArgs,'ReleaseKey("lctrl")'],
    ['PressAndReleaseKey(клавиша, …)','Нажимает клавиши в указанном порядке и отпускает в обратном.',keyArgs,'PressAndReleaseKey("lgui", "lshift", "s")'],
    ['IsModifierPressed(имя)','Возвращает true, если модификатор зажат.','Для любой стороны используйте shift, ctrl, alt. Для конкретной стороны — lshift, rshift, lctrl, rctrl, lalt, ralt, lgui или rgui. Последние два обозначают Win.','if IsModifierPressed("ctrl") then\n  OutputLogMessage("Ctrl нажат")\nend'],
    ['IsKeyLockOn(имя)','Проверяет состояние клавиши с фиксацией и возвращает true или false.','Принимает capslock, numlock или scrolllock.','local caps = IsKeyLockOn("capslock")'],
    ['EnablePrimaryMouseButtonEvents(включить)','Разрешает или отключает события левой кнопки мыши.','true или 1 — получать события, false или 0 — отключить. По умолчанию выключено. Для получения первого нажатия вызовите до определения OnEvent либо при активации профиля.','EnablePrimaryMouseButtonEvents(true)'],
    ['IsMouseButtonPressed(номер)','Возвращает true, пока кнопка мыши нажата.','Один номер кнопки Windows от 1 до 5. Для дополнительных G-кнопок проверяйте arg в OnEvent.','local held = IsMouseButtonPressed(2)'],
    ['PressMouseButton(номер, …)','Нажимает и удерживает кнопки мыши.',mouseArgs,'PressMouseButton(2)\nSleep(50)\nReleaseMouseButton(2)'],
    ['ReleaseMouseButton(номер, …)','Отпускает кнопки мыши, нажатые сценарием.',mouseArgs,'ReleaseMouseButton(2)'],
    ['PressAndReleaseMouseButton(номер, …)','Нажимает кнопки мыши и отпускает в обратном порядке.',mouseArgs,'PressAndReleaseMouseButton(2)'],
    ['GetMousePosition()','Возвращает две координаты курсора относительно основного экрана.','Без параметров. Значения x и y от 0 до 65535. За пределами основного экрана координаты ограничиваются его границами.','local x, y = GetMousePosition()\nOutputLogMessage("x = %d, y = %d", x, y)'],
    ['MoveMouseRelative(dx, dy)','Сдвигает курсор относительно текущего положения.','dx и dy от −65535 до 65535. Положительные значения сдвигают курсор вправо и вниз. Длина перемещения зависит от настроек Windows.','MoveMouseRelative(20, -10)'],
    ['MoveMouseTo(x, y)','Перемещает курсор в заданную точку основного экрана.',coords,'MoveMouseTo(32768, 32768)'],
    ['MoveMouseToVirtual(x, y)','Перемещает курсор по общему рабочему столу всех мониторов.',coords,'MoveMouseToVirtual(32768, 32768)'],
    ['MoveMouseWheel(шаги)','Прокручивает колесо мыши.','Целое число от −32767 до 32767. Положительное — вверх, отрицательное — вниз.','MoveMouseWheel(-1)'],
    ['LaunchProgram(идентификатор)','Запускает выбранную программу по нажатию или отпусканию клавиши либо кнопки мыши.','Выберите программу из списка или укажите EXE. Центр подставит её идентификатор. После переноса сценария на другой компьютер выберите программу заново.','LaunchProgram("идентификатор")'],
    ['PlayMacro(имя)','Запускает макрос из библиотеки Центра.','Укажите уникальное имя в кавычках, от 1 до 256 байт UTF-8. Замените «Мой макрос» на имя из своей библиотеки. Для однократного нажатия используйте режим «Без повтора» или «Переключатель».','PlayMacro("Мой макрос")'],
    ['AbortMacro()','Останавливает макросы, запущенные этим сценарием.','Без параметров. Сам сценарий продолжает работу.','AbortMacro()'],
    ['Sleep(мс)','Приостанавливает сценарий на заданное время.','Целое число от 0 до 1000 миллисекунд. Все паузы входят в общий лимит обработки события 1800 мс.','Sleep(100)'],
    ['GetRunningTime()','Возвращает время с запуска текущего экземпляра сценария.','Без параметров. Результат в миллисекундах.','local ms = GetRunningTime()\nOutputLogMessage("Прошло %d мс", ms)'],
    ['OutputLogMessage(формат, …)','Записывает сообщение в журнал Центра.','Строка формата и значения для подстановки. %s — строка, %d — целое число, %% — знак процента. Не более 8192 байт на сообщение.','OutputLogMessage("Событие %s", event)']
  ];
  const events=[
    ['PROFILE_ACTIVATED','Профиль стал активным.','EnablePrimaryMouseButtonEvents(true)'],
    ['PROFILE_DEACTIVATED','Центр завершает работу с профилем.','OutputLogMessage("Профиль отключён")'],
    ['MOUSE_BUTTON_PRESSED','Пользователь нажал кнопку мыши.','OutputLogMessage("Нажата кнопка %d", arg)'],
    ['MOUSE_BUTTON_RELEASED','Пользователь отпустил кнопку мыши.','OutputLogMessage("Отпущена кнопка %d", arg)']
  ];
  function example(event,code,condition=''){
    return 'function OnEvent(event, arg, family)\n  if event == "'+event+'"'+condition+' then\n    '+code.replace(/\n/g,'\n    ')+'\n  end\nend';
  }
  function mount(root,{buttons,sample,insert,create}){
    const ref=buttons.find(b=>b.index===3)||sample;
    const refName=ref?.label.split(' · ')[0]||'кнопка 4',refArg=ref?.arg||4;
    const examples=[
      ['Снимок области экрана','Удерживайте Shift и нажмите '+refName+'. Shift уже нажат, поэтому остаётся отправить Win и S.',
        example('MOUSE_BUTTON_PRESSED','PressAndReleaseKey("lgui", "s")',' and arg == '+refArg+' and IsModifierPressed("shift")')],
      ['Номер нажатой кнопки','Записать в журнал номера кнопок мыши, включая левую.',
        'EnablePrimaryMouseButtonEvents(true)\n'+example('MOUSE_BUTTON_PRESSED','OutputLogMessage("Кнопка %d", arg)')],
      ['Копирование при отпускании','Отправить Ctrl + C, когда пользователь отпускает '+refName+'.',
        example('MOUSE_BUTTON_RELEASED','PressAndReleaseKey("lctrl", "c")',' and arg == '+refArg)],
      ['Время удержания','Измерить время между нажатием и отпусканием '+refName+' в миллисекундах.',
        'local started\nfunction OnEvent(event, arg, family)\n  if arg ~= '+refArg+' then return end\n  if event == "MOUSE_BUTTON_PRESSED" then\n    started = GetRunningTime()\n  elseif event == "MOUSE_BUTTON_RELEASED" and started then\n    OutputLogMessage("%d мс", GetRunningTime() - started)\n    started = nil\n  end\nend']
    ];
    const categories=[['mouse','Кнопки мыши'],['keyboard','Клавиатура'],['commands','Команды'],['events','События'],['examples','Примеры']];
    const nav=create('div','ml-topics'),search=create('input','field ml-search'),tray=create('div','ml-guide-top'),
      page=create('div','ml-guide-page'),feedback=create('div','ml-guide-feedback');
    search.type='search';search.placeholder='Найти команду, кнопку или пример';search.setAttribute('aria-label','Поиск по всей справке Lua');
    feedback.setAttribute('role','status');tray.append(search,feedback,nav);root.append(tray,page);
    let active='mouse',current=buttons[0],keyboard=null,copyTimer=null;
    const toText=s=>String(s).toLowerCase().replace(/ё/g,'е');
    const one=(s,query)=>query.every(word=>toText(s).includes(word));
    function button(label,fn,cls=''){
      const b=create('button','btn '+cls,label);b.type='button';b.onclick=fn;return b;
    }
    function notify(text){
      clearTimeout(copyTimer);feedback.textContent=text;
      copyTimer=setTimeout(()=>{feedback.textContent='';},2400);
    }
    async function copy(text,node){
      try{
        if(navigator.clipboard?.writeText)await navigator.clipboard.writeText(text);
        else throw new Error();
        notify('Скопировано');
      }catch{
        const range=document.createRange();range.selectNodeContents(node);
        const sel=window.getSelection();sel.removeAllRanges();sel.addRange(range);
        let ok=false;
        try{ok=document.execCommand('copy');}catch{}
        if(ok)sel.removeAllRanges();
        notify(ok?'Скопировано':'Нажмите Ctrl + C');
      }
    }
    function snippet(text,canInsert=false,arg){
      const box=create('div','ml-snippet'),code=create('pre',null,text),actions=create('div','ml-snippet-actions');
      if(text.startsWith('LaunchProgram('))window.medvedLuaApps.guide(box,code,actions,button,copy,line=>insert(line,arg));
      else{
        actions.append(button('Копировать',()=>copy(text,code)));
        if(canInsert)actions.append(button('Вставить в редактор',()=>insert(text,arg)));
      }
      box.append(code,actions);return box;
    }
    function note(text){return create('p','ml-guide-note',text);}
    function group(label){const node=create('section','ml-block');node.append(create('h3',null,label));page.append(node);return node;}
    function card(title,description,params,code,insertable,expanded){
      const node=create('details','ml-doc'),head=create('summary');
      head.append(create('strong',null,title),create('span',null,description));node.append(head);
      if(params)node.append(note(params));node.append(snippet(code,insertable));node.open=expanded;return node;
    }
    function mouseName(b){
      const alt=['Наклон вправо','Наклон влево','Прокрутка вверх','Прокрутка вниз'];
      return b.index>=9?(alt[b.index-9]||b.label):b.label;
    }
    function mouseKey(b){return (b.index>=9?['→','←','↑','↓'][b.index-9]:'G'+(b.index+1))+' · '+b.arg;}
    function mouse(){
      if(!buttons.length){page.append(note('Чтобы увидеть схему, подключите мышь и обновите состояние устройства.'));return;}
      const maps=create('div','ml-mouse'),canvas=create('div','g502-map'),info=create('div','ml-current'),sideBar=create('div','ml-views');
      const svg=(tag,attrs)=>{
        const n=document.createElementNS('http://www.w3.org/2000/svg',tag);
        for(const [k,v] of Object.entries(attrs))n.setAttribute(k,v);
        return n;
      };
      const onSide=b=>b.index>=3&&b.index<=5;
      function draw(){
        const side=onSide(current);
        const {points,tags,matrix,shell}=window.medvedG502Bindings.luaDiagram(side);
        const diagram=svg('svg',{viewBox:'0 0 440 320','aria-hidden':true});
        diagram.append(shell);canvas.replaceChildren(diagram);info.replaceChildren();
        for(const b of buttons){
          if(!points[b.index])continue;
          const [a,c,d,e,x,y]=matrix,[sx,sy]=points[b.index],[tx,ty]=tags[b.index];
          const px=a*sx+d*sy+x,py=c*sx+e*sy+y,elbow=tx<220?tx+42:tx-42;
          const choose=()=>{current=b;draw();canvas.querySelector('[aria-pressed=true]')?.focus({preventScroll:true});};
          const wire=svg('g',{class:'g502-map-wire'+(current===b?' active':'')});
          const hit=svg('circle',{cx:px,cy:py,r:7,class:'g502-map-hit'});hit.addEventListener('click',choose);
          wire.append(svg('path',{d:'M'+px+' '+py+' L'+elbow+' '+ty+' H'+tx}),svg('circle',{cx:px,cy:py,r:3}),hit);
          diagram.append(wire);
          const chip=button(mouseKey(b),choose,'ml-pin');
          chip.style.left=tx/440*100+'%';chip.style.top=ty/320*100+'%';chip.title=mouseName(b)+' · arg = '+b.arg;
          chip.setAttribute('aria-label',chip.title);chip.setAttribute('aria-pressed',String(current===b));canvas.append(chip);
        }
        const n=current.arg;
        info.append(create('strong',null,mouseName(current)),create('div','ml-arg','Lua · arg = '+n),
          note('Справа от обозначения кнопки указан её номер в Lua. '+(n===1?'Для левой кнопки включите события до объявления OnEvent.':
            (n>5?'Этот номер доступен в OnEvent. Команды нажатия кнопок Windows принимают только 1–5.':'Номер можно проверить в OnEvent по параметру arg.'))),
          snippet((n===1?'EnablePrimaryMouseButtonEvents(true)\n':'')+example('MOUSE_BUTTON_PRESSED','OutputLogMessage("Кнопка %d", arg)',' and arg == '+n)));
        for(const item of sideBar.children)item.setAttribute('aria-pressed',String(item.dataset.side===String(side)));
      }
      for(const [label,side] of [['Сверху',false],['Сбоку',true]]){
        const b=buttons.find(b=>onSide(b)===side);
        if(!b)continue;
        const view=button(label,()=>{current=b;draw();});view.dataset.side=side;sideBar.append(view);
      }
      maps.append(canvas,info);page.append(sideBar,maps);draw();
    }
    function keyboardView(key){
      const host=create('div','ml-board'),result=create('div','ml-key-result');
      page.append(host,result);
      keyboard=window.medvedKeyPicker.mount(host,{
        mode:'lua',multiple:true,initial:key?[key.code]:[],
        validate:keys=>keys.length>32?'Выберите до 32 клавиш.':'',
        onChange:(keys,warning)=>{
          result.replaceChildren();
          if(warning)return;
          if(!keys.length){
            result.append(note('Выберите клавишу или сочетание. Здесь появятся обозначения Lua и пример для редактора.'));return;
          }
          const labels=keys.map(k=>k.label+' — '+k.lua).join('  ·  ');
          const code='PressAndReleaseKey('+keys.map(k=>JSON.stringify(k.lua)).join(', ')+')';
          result.append(create('strong',null,labels),note('Нажать и отпустить '+keys.map(k=>k.label).join(' + ')+'.'),snippet(code,true));
        }
      });
      if(key)for(const selected of host.querySelectorAll('details .remap-key.active'))selected.closest('details').open=true;
    }
    function hits(matches,getLabel,pick,heading){
      if(!matches.length)return;
      const block=group(heading),box=create('div','ml-matches');
      for(const value of matches){
        const chip=button(getLabel(value),()=>pick(value,chip));
        box.append(chip);
      }
      block.append(box);
    }
    function show(category=active,key){
      if(category!==active || key)search.value='';
      active=category;
      keyboard?.destroy();keyboard=null;
      const query=toText(search.value.trim()).split(/\s+/).filter(Boolean);
      for(const el of nav.children)el.setAttribute('aria-pressed',String(!query.length&&el.dataset.page===active));
      page.replaceChildren();page.scrollTop=0;
      if(!query.length){
        if(category==='mouse'){mouse();return;}
        if(category==='keyboard'){keyboardView(key);return;}
      }else{
        hits(buttons.filter(b=>one(mouseName(b)+' '+mouseKey(b)+' кнопка мыши arg '+b.arg,query)),b=>mouseName(b)+' · arg '+b.arg,
          b=>{current=b;search.value='';show('mouse');},'Кнопки мыши');
        const keys=window.medvedKeyPicker.keys.filter(k=>k.lua && one([k.lua,k.label,k.code.replace(/^(Key|Digit)/,''),
          /^Numpad|^NumLock/.test(k.code)?'NumPad цифровая':'',/^Meta/.test(k.code)?'Win Windows':'',
          /^Control/.test(k.code)?'Ctrl':''].join(' '),query));
        keys.sort((a,b)=>Number(b.lua===query.join(' '))-Number(a.lua===query.join(' ')));
        hits(keys,k=>k.label+' · '+k.lua,(k,chip)=>window.medvedKeyPicker.choose(chip,[k.code],()=>show('keyboard',k)),'Клавиатура');
      }
      if(query.length || category==='commands'){
        const rows=commands.filter(row=>one('команды '+row.join(' '),query));
        if(rows.length){
          const block=group('Команды · '+rows.length);
          block.append(note('Вставка добавляет пример в позицию курсора. В пустом сценарии Центр создаст обработчик нажатия '+refName+'. Команды ввода выполняются в активном профиле.'));
          for(const row of rows)block.append(card(...row,true,rows.length===1));
        }
      }
      if(query.length || category==='events'){
        const intro='OnEvent(event, arg, family) получает название события. При нажатии и отпускании arg содержит номер кнопки, family — строку "mouse". Для событий профиля оба значения равны nil. Правила выполняются вместе с назначением кнопки. Shift на клавиатуре и G-Shift на мыши — разные функции.';
        const limits='Одно событие может занять до 1800 мс и менее 2 млн инструкций. Размер сценария — до 256 КБ, память Lua — до 16 МБ. Доступны базовые операции, string, table, math и utf8. Загрузка файлов и внешних библиотек отключена.';
        const rows=events.filter(row=>one(row.join(' ')+' OnEvent(event, arg, family)',query));
        if(rows.length || one(intro+' '+limits,query)){
          const block=group('События');block.append(note(intro),note(limits));
          for(const [name,description,code] of rows)block.append(card(name,description,'',example(name,code),false,rows.length===1));
        }
      }
      if(query.length || category==='examples'){
        const rows=examples.filter(row=>one('примеры '+row.join(' '),query));
        if(rows.length){
          const block=group('Примеры');
          block.append(note('Каждый пример содержит обработчик OnEvent. В действующем сценарии добавляйте нужное условие в свой обработчик, чтобы сохранить логику остальных действий.'));
          for(const [name,info,code] of rows)block.append(card(name,info,'',code,false,rows.length===1 || (!query.length && name===rows[0][0])));
        }
      }
      if(!page.children.length)page.append(note('Ничего не найдено. Попробуйте название клавиши, команды или действия.'));
    }
    for(const [id,title] of categories){
      const tab=button(title,()=>{search.value='';show(id);});tab.dataset.page=id;nav.append(tab);
    }
    search.oninput=()=>show();
    return {show(){if(!page.children.length)show();},pause(){keyboard?.pause();},
      destroy(){keyboard?.destroy();clearTimeout(copyTimer);}};
  }
  // Share only the reference data. Each device supplies its own event contract.
  return {mount,commands:Object.freeze(commands.map(row=>Object.freeze(row.slice())))};
})();
