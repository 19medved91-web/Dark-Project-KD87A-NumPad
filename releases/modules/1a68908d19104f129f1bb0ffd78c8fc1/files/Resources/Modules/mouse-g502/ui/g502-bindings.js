// Shared by the button and profile editors.
function createG502Element(tag,text,className){
  const node=document.createElement(tag);
  if(text!=null)node.textContent=text;
  if(className)node.className=className;
  return node;
}
window.medvedG502Bindings = (() => {
  'use strict';
  const names = ['Левая кнопка', 'Правая кнопка', 'Нажатие колеса', 'Назад', 'Вперёд', 'Кнопка большого пальца', 'G7', 'G8', 'G9', 'Наклон колеса вправо', 'Наклон колеса влево'];
  // The G502 X guide counts the two wheel directions as controls in addition to
  // its eleven buttons. These labels describe the mouse, not offsets in its memory.
  const xControls = ['G1 · Левая кнопка','G2 · Правая кнопка','G3 · Нажатие колеса','G4 · Назад','G5 · Вперёд',
    'G6 · DPI Shift','G7 · Уменьшить DPI','G8 · Увеличить DPI','G9 · Смена профиля',
    'Наклон колеса вправо','Наклон колеса влево','Прокрутка колеса вверх','Прокрутка колеса вниз'];
  const specials = {1:'Прокрутка влево',2:'Прокрутка вправо',3:'Следующая ступень DPI',4:'Предыдущая ступень DPI',5:'Смена ступени DPI',6:'Основная ступень DPI',7:'DPI Shift',8:'Следующий профиль',9:'Предыдущий профиль',10:'Смена профиля',11:'G-Shift',12:'Индикация батареи',16:'Прокрутка вниз',17:'Прокрутка вверх'};
  const media = {181:'Следующая композиция',182:'Предыдущая композиция',183:'Стоп',205:'Воспроизведение / пауза',226:'Выключение звука',233:'Громче',234:'Тише',402:'Калькулятор',548:'Назад в браузере',549:'Вперёд в браузере'};
  const obs = {1:'Начать или остановить трансляцию',2:'Начать или остановить запись',3:'Приостановить или продолжить запись',
    4:'Запустить буфер повтора',5:'Сохранить повтор',6:'Включить или выключить звук источника',7:'Переключить сцену'};
  const shortcuts = [
    ['Копировать',1,6],['Вставить',1,25],['Вырезать',1,27],['Отменить',1,29],
    ['Повторить',1,28],['Выделить всё',1,4],['Сохранить',1,22],['Поиск',1,9],
    ['Снимок области экрана',10,22],['Снимок экрана',0,70],['Проводник',8,8],
    ['Показать рабочий стол',8,7],['Блокировка Windows',8,15],['Переключение окон',4,43],
    ['Область уведомлений',8,5],['Быстрые настройки / центр уведомлений',8,4],
    ['Перейти на рабочий стол справа',9,79],['Игровая панель Xbox',8,10],
    ['Параметры Windows',8,12],['Выполнить',8,21],['Приложения на панели задач',8,23],
    ['Представление задач',8,43],['Диспетчер задач',3,41],['Экранный диктор',9,40],
    ['Экранная лупа',8,87],['Поиск Windows',8,22],['Подключить беспроводной дисплей',8,14],
    ['Свернуть все окна',8,16]
  ];
  const codes = {Enter:40,Escape:41,Backspace:42,Tab:43,Space:44,Minus:45,Equal:46,BracketLeft:47,BracketRight:48,Backslash:49,IntlBackslash:100,Semicolon:51,Quote:52,Backquote:53,Comma:54,Period:55,Slash:56,CapsLock:57,PrintScreen:70,ScrollLock:71,Pause:72,Insert:73,Home:74,PageUp:75,Delete:76,End:77,PageDown:78,ArrowRight:79,ArrowLeft:80,ArrowDown:81,ArrowUp:82,NumLock:83,NumpadDivide:84,NumpadMultiply:85,NumpadSubtract:86,NumpadAdd:87,NumpadEnter:88,Numpad0:98,NumpadDecimal:99,ContextMenu:101};
  for(let i=0;i<26;i++) codes['Key'+String.fromCharCode(65+i)]=4+i;
  for(let i=1;i<=10;i++) codes['Digit'+i%10]=29+i;
  for(let i=1;i<=9;i++) codes['Numpad'+i]=88+i;
  for(let i=1;i<=24;i++) codes['F'+i]=i<=12?57+i:104+i-13;
  const keylist = Object.entries(codes).map(([name,value])=>[name.replace(/^Key|^Digit/,''),value]);
  const modNames=['Ctrl','Shift','Alt','Win','R Ctrl','R Shift','R Alt','R Win'];
  const softwareKeys=keylist.concat(modNames.map((name,i)=>[name,224+i]));
  function chord(mod,key) {
    const parts=modNames.filter((_,i)=>mod & 1<<i);
    parts.push(softwareKeys.find(item=>item[1]===key)?.[0] || 'HID '+key); return parts.join(' + ');
  }
  const {startKeyCapture,stopKeyCapture,stopKeyCaptureIn}=window.medvedKeyPicker;
  function captureNotice(state,error){
    if(state==='starting')return 'Подключение записи…';
    if(state==='fallback')return 'Запись в окне. Системные сочетания недоступны.'+(error?' '+error:'');
    return 'Запись включена.';
  }
  function specialName(id) {
    if((id===16||id===17) && profile?.wheelUpAction) return id===profile.wheelUpAction?'Прокрутка вверх':'Прокрутка вниз';
    return specials[id];
  }
  function batteryModel(){return /\bG502 LIGHTSPEED\b/i.test(device?.model||'');}
  // Use the host's confirmed map, not a guess based on a saved memory slot.
  function defaultAction(i){
    if(!softProfile || softProfile.hardwareSlot!=null || !batteryModel() ||
       profile?.buttonIndices?.[i]!==i)return 0;
    return device.apps?.defaultButtonActions?.[i]||0;
  }
  function editorAssignment(i){
    const assignments=softProfile?.assignments;
    const assigned=(bank && assignments?.['1:'+i]) || assignments?.['0:'+i];
    if(assigned)return assigned;
    const value=defaultAction(i);
    if(!value)return null;
    return {kind:'special',value,implicit:true};
  }
  function softwareSpecialName(id) {
    return id===10?'Смена профиля приложения':specials[id];
  }
  function describe(word) {
    const bytes=Number(word)>>>0, family=bytes>>>24, type=(bytes>>>16)&255, data=bytes&65535;
    if(bytes===0xffffffff) return 'Не назначено';
    if(family===128) {
      if(type===0) return 'Отключена';
      if(type===1) return names[Math.log2(data)] || 'Кнопка мыши '+data;
      if(type===2) return chord(data>>>8,data&255);
      if(type===3) return media[data] || 'Мультимедиа '+data;
    }
    if(family===144 && specials[type]) return specialName(type);
    if(family===0){
      const hostMode=profile?.hostMacros?.[word]?.mode;
      return macroModes.find(([,value])=>value===hostMode)?.[0]||'Макрос в памяти мыши';
    }
    return 'Назначение устройства · '+bytes.toString(16).padStart(8,'0').toUpperCase();
  }
  const tabs=[['assign','Назначения'],['library-tab','Библиотека макросов'],['lua','Сценарии Lua'],['help','Справка']];
  const html = '<div class="kl-workspace" data-b-tabs hidden><div class="kl-tabs" role="group" aria-label="Назначения и макросы">'+
    tabs.map(([key,label])=>'<button type="button" class="btn" data-b-'+key+'>'+label+'</button>').join('')+'</div></div>'+
    '<section class="card g502-bind-card" data-b-card><h3 data-b-title>Назначения и макросы</h3>'+
    '<div class="g502-bind-tools" data-b-slot-tools><label>Слот <select data-b-slot class="field"></select></label>'+
    '<button data-b-read class="btn">Прочитать профиль</button></div>'+
    '<p role="status" data-b-note></p><button class="btn" data-b-host-mode hidden>Выбрать режим управления</button><label data-b-list-row hidden>Кнопка <select class="field" data-b-list></select></label><p data-b-selection hidden></p><div data-b-editor hidden>'+
    '<div class="g502-bind-tools" data-b-memory-tools><button class="btn" data-b-mode></button><button class="btn" data-b-enable></button><button class="btn" data-b-active>Сделать активным</button></div>'+
    '<div class="g502-bind-columns"><div><div class="g502-bind-tools"><button class="btn" data-b-top>Сверху</button><button class="btn" data-b-side>Сбоку</button>'+
    '<label><input type="checkbox" data-b-shift> G-Shift</label></div><div class="g502-map" data-b-map role="group" aria-label="Кнопки мыши"></div></div>'+
    '<div><h4 data-b-label></h4><p data-b-current></p>'+
    '<label class="g502-bind-line">Назначение <select data-b-kind class="field"></select></label><div data-b-fields></div>'+
    '<div class="g502-bind-tools"><button class="btn active" data-b-save>Записать в мышь</button><button class="btn" data-b-reset>Сбросить кнопку</button></div></div></div>'+
    '<div class="g502-bind-tools" data-b-memory-reset><button class="btn" data-b-reset-slot>Сбросить назначения слота</button><button class="btn" data-b-reset-all>Сбросить назначения всех слотов</button></div></div>'+
    '<dialog data-b-dialog aria-labelledby="g502ConfirmTitle"><form method="dialog"><h3 id="g502ConfirmTitle">Подтверждение</h3><p data-b-question></p><div class="g502-bind-tools"><button value="cancel" class="btn" autofocus>Отмена</button><button value="accept" class="btn">Подтвердить</button></div></form></dialog></section>'+
    '<section class="card g502-bind-card" data-b-library hidden></section>'+
    '<section id="g502LuaPanel" class="card kl-workspace kl-content" data-b-lua-panel hidden></section>';
  let host,device,profile,pending,send,identity,slot,button,bank,side,kind,args,steps,repeats;
  let softProfile=null,section='assign',refreshPicker;
  const luaSelected=()=>section==='lua'||section==='help';
  let macroMode,phase,stages,standaloneSteps;
  const macroModes=[['Из памяти мыши','fixed'],['Пока удерживается','hold'],['Переключатель','toggle'],['Последовательность','sequence']];
  const stageNames=[['При нажатии','press'],['Пока удерживается','hold'],['При отпускании','release']];
  const canObserve=()=>{
    const index=profile.buttonIndices?.[button]??button;
    return Number.isInteger(index)&&index>=0&&index<(profile.spyButtons||0);
  };
  const el=name=>host.querySelector('[data-b-'+name+']');
  const opt=(name,v)=>new Option(name,String(v));
  const options=(select,items,value)=>{select.replaceChildren(...items.map(([t,v])=>opt(t,v)));select.value=String(value);};
  function message(action,extra={}) {
    if(pending || !device?.connected || !device.deviceKey) return;
    send(action,{deviceKey:device.deviceKey,slot,revision:profile?.revision,...extra});
  }
  function confirmAction(question,action,extra) {
    const dialog=el('dialog'), target=identity, selected=slot, rev=profile?.revision;
    el('question').textContent=question;dialog.returnValue='';
    dialog.onclose=()=>{
      if(dialog.returnValue==='accept' && target===identity && selected===slot && profile?.revision===rev)
        message(action,{...extra,confirmed:true});
    };
    dialog.showModal();
  }
  function writeButton(action,data) {
    if(softProfile){
      if(pending||softProfile.hardwareSlot!=null||!softAllowed(button))return;
      const {bank:b,button:i,kind:k}=data;
      send(action==='bindingsReset'?'appsSoftwareBindingReset':'appsSoftwareBinding',{
        deviceKey:device.deviceKey,profileId:softProfile.id,bank:b,button:i,
        ...(action==='bindingsReset'?{}:k==='macroRef'?{kind:k,macroId:data.macroId}:{kind:k,value:data.value,modifier:data.modifier||0,target:data.target})
      });return;
    }
    const removesPrimary=!bank && profile.buttons[button]===0x80010001 &&
      !(data.kind==='mouse' && data.value===1);
    if(!removesPrimary){message(action,data);return;}
    if(action==='bindingsSet' && !profile.buttons.some((word,i)=>i!==button && word===0x80010001)){
      el('note').textContent='Сначала назначьте левый щелчок другой кнопке.';return;
    }
    confirmAction('Проверить и заменить назначение левого щелчка в слоте '+slot+'?',action,data);
  }
  function btn(label,fn) {
    const b=document.createElement('button');b.type='button';b.className='btn';b.textContent=label;b.onclick=fn;return b;
  }
  function selectField(parent,label,items,value,change) {
    const wrap=document.createElement('label'),select=document.createElement('select');
    wrap.className='g502-bind-line';wrap.append(label,select);select.className='field';
    options(select,items,value);select.setAttribute('aria-label',label);select.onchange=()=>change(Number(select.value));parent.append(wrap);return select;
  }
  function keyEditor(parent,state,allowModifierKey=false) {
    const row=element('div','Клавиши','g502-bind-line');
    const value=element('span',null,'g502-binding-chord');
    const accept=key=>softwareKeys.some(([,usage])=>usage===key.usage);
    function validate(keys){
      if(!keys.length)return 'Выберите клавишу.';
      if(!keys.every(accept))return 'Эта клавиша недоступна для G502.';
      const ordinary=keys.filter(k=>k.usage<224).length;
      if(ordinary>1)return 'Для нескольких обычных клавиш используйте отдельные шаги макроса.';
      if(!ordinary&&!allowModifierKey)return 'Добавьте к модификаторам обычную клавишу для записи в память мыши.';
      return '';
    }
    const choose=btn('',async()=>{
      const initial=modNames.flatMap((_,i)=>state.modifier&(1<<i)?[224+i]:[]);
      if(state.key&&!initial.includes(state.key))initial.push(state.key);
      const keys=await window.medvedKeyPicker.pick({title:'Клавиша или сочетание',mode:'hid',
        multiple:true,initial,accept,validate});
      // Reconnection and a profile change may replace the editor while the dialog is open.
      if(!keys||validate(keys)||!choose.isConnected||choose.closest('[hidden],[inert]'))return;
      const usages=keys.map(k=>k.usage);
      const key=usages.find(n=>n<224)??usages[usages.length-1];
      const mask=usages.reduce((bits,n)=>n===key?bits:bits|(1<<(n-224)),0);
      if(state.key===key&&state.modifier===mask)return;
      state.key=key;state.modifier=mask;refresh();
      choose.dispatchEvent(new Event('input',{bubbles:true}));
    });
    choose.classList.add('g502-binding-choose');
    choose.setAttribute('aria-haspopup','dialog');
    choose.append(value,element('span','Изменить'));
    function refresh(){
      value.textContent=chord(state.modifier||0,state.key);
      choose.setAttribute('aria-label','Изменить клавиши · '+value.textContent);
    }
    refresh();row.append(choose);parent.append(row);
  }
  function recordChords(parent) {
    const dialog=document.createElement('dialog'),title=document.createElement('h3');
    title.textContent='Запись сочетаний';dialog.setAttribute('aria-label',title.textContent);
    const capture=document.createElement('p');capture.tabIndex=0;
    const status=document.createElement('p');status.setAttribute('role','status');
    const recorded=[];
    let previousTime=0;
    const done=btn('Готово',()=>{
      const accept=()=>dialog.close('accept');
      if(recorded.some(step=>step.key===codes.PrintScreen))chooseKdTop(done,accept);
      else accept();
    });
    done.disabled=true;
    dialog.append(title,capture,status,done,btn('Отмена',()=>dialog.close('cancel')));
    capture.textContent='Нажимайте сочетания по порядку. Tab переходит к кнопкам, Esc отменяет запись.';
    const downKeys=new Set();
    function onKey(e) {
      if(e.mi>=0){
        const held=modNames.filter((_,i)=>e.modifier&(1<<i));if(held.length)status.textContent='Нажато · '+held.join(' + ');
        return;
      }
      const key=codes[e.code];
      if(!key||e.repeat||recorded.length>=25)return;
      if(!e.down){if(downKeys.delete(e.code)||e.code!=='PrintScreen')return;}
      else if(downKeys.has(e.code))return;else downKeys.add(e.code);
      const now=e.time;
      if(recorded.length)recorded[recorded.length-1].delay=Math.min(30000,Math.max(0,Math.round(now-previousTime)));
      const modifier=e.modifier;
      recorded.push({key,modifier,delay:0});previousTime=now;done.disabled=false;
      status.textContent=recorded.length+' / 25 · '+chord(modifier,key);
    }
    capture.onfocus=()=>startKeyCapture(capture,onKey,(state,error)=>{status.textContent=captureNotice(state,error);},()=>downKeys.clear());
    dialog.onclose=()=>{
      const accept=dialog.returnValue==='accept'&&recorded.length&&parent.contains(dialog);
      stopKeyCapture(capture);dialog.remove();
      if(accept){
        steps=recorded;
        if(macroMode==='fixed'){standaloneSteps=steps;repeats=1;}else stages[phase]=steps;
        fields();
      }
    };
    parent.append(dialog);dialog.showModal();capture.focus();
  }
  function fields() {
    const pane=el('fields');pane.replaceChildren();
    const preset=(label,obj)=>{const items=Object.entries(obj).map(([v,n])=>[n,Number(v)]);if(!items.some(x=>x[1]===args.value))args.value=items[0][1];return selectField(pane,label,items,args.value,v=>args.value=v);};
    if(kind==='mouse') preset('Кнопка',{1:names[0],2:names[1],3:names[2],4:names[3],5:names[4]});
    if(kind==='command'){
      args.command=args.command??0;
      const filter=document.createElement('input');filter.type='search';filter.className='field';
      filter.placeholder='Поиск команд';filter.setAttribute('aria-label','Поиск команд');pane.append(filter);
      const commands=shortcuts.map(([name],i)=>[name,i]);
      const list=selectField(pane,'Команда',commands,args.command,v=>{
        if(shortcuts[v]?.[2]!==codes.PrintScreen){args.command=v;return;}
        list.value=args.command==null?'':String(args.command);
        chooseKdTop(list,()=>{list.value=String(v);args.command=v;});
      });
      filter.oninput=()=>{
        const query=filter.value.trim().toLocaleLowerCase('ru').replace(/\s/g,'');
        const found=commands.filter(([name,i])=>(name+' '+chord(shortcuts[i][1],shortcuts[i][2])).toLocaleLowerCase('ru').replace(/\s/g,'').includes(query));
        if(!found.some(([,i])=>i===args.command)){
          const first=found[0]?.[1];
          args.command=shortcuts[first]?.[2]===codes.PrintScreen?null:first??null;
        }
        options(list,found,args.command);list.disabled=!found.length;
        if(found.length&&args.command==null){
          const prompt=new Option('Выберите команду','');prompt.disabled=true;list.add(prompt,0);list.value='';
        }
        if(!found.length)list.add(new Option('Команд не найдено',''));
      };
    }
    if(kind==='special'){
      const field=preset('Действие',Object.fromEntries(Object.keys(specials).map(Number).filter(id=>softProfile?
        ([1,2,3,4,5,6,7,10,11,16,17].includes(id)||id===12&&batteryModel())&&(bank===0||id!==11):id<=(profile.maxSpecialAction || 17)).map(id=>[id,softProfile?softwareSpecialName(id):specialName(id)])));
      if(softProfile){
        const note=document.createElement('p');note.className='small';
        note.textContent='Действие добавляется во все профили приложения, которыми управляет Центр.';
        const update=()=>{note.hidden=Number(field.value)!==10;};
        field.addEventListener('change',update);pane.append(note);update();
      }
    }
    if(kind==='media') preset('Команда',media);
    if(kind==='obs'){
      const field=preset('Действие OBS',obs);
      const label=document.createElement('label'),target=document.createElement('input'),caption=document.createTextNode('');
      target.className='field';target.maxLength=160;target.value=args.target||'';
      label.className='g502-bind-line';label.append(caption,target);pane.append(label);
      function update(){
        label.hidden=args.value<6;caption.textContent=args.value===6?'Имя источника':'Имя сцены';softwareAvailability();
      }
      field.addEventListener('change',update);target.oninput=()=>{args.target=target.value;softwareAvailability();};
      const settings=document.createElement('details'),title=document.createElement('summary'),form=document.createElement('form');
      title.textContent='Подключение OBS WebSocket';settings.append(title,form);pane.append(settings);
      const port=document.createElement('input'),password=document.createElement('input');
      port.type='number';port.min=1;port.max=65535;port.required=true;port.className='field';port.value=device.apps.obsPort||4455;
      password.type='password';password.maxLength=256;password.autocomplete='off';password.className='field';
      const clear=document.createElement('input');clear.type='checkbox';
      function control(text,input){const row=document.createElement('label');row.className='g502-bind-line';row.append(text,input);form.append(row);}
      control('Порт',port);control('Пароль OBS',password);control('Удалить сохранённый пароль',clear);
      const note=document.createElement('p');note.textContent='В OBS откройте «Инструменты → Настройки сервера WebSocket» и включите сервер.';form.append(note);
      const save=btn('Сохранить подключение',()=>{});save.type='submit';form.append(save);
      form.onsubmit=e=>{
        e.preventDefault();if(pending)return;
        const secret=password.value;password.value='';
        send('appsSoftwareObsSettings',{deviceKey:device.deviceKey,port:Number(port.value),password:secret,enabled:clear.checked});
      };
      update();
    }
    if(kind==='key') keyEditor(pane,args,!!softProfile);
    if(kind==='macroRef'){
      const library=device.apps?.macros||[],field=document.createElement('select'),label=document.createElement('label');
      label.className='g502-bind-line';field.className='field';field.setAttribute('aria-label','Макрос');
      if(!library.some(m=>m.id===args.macroId))args.macroId=library[0]?.id;
      options(field,library.map(m=>[m.name,m.id]),args.macroId);
      if(!library.length){field.add(new Option('Макросов пока нет',''));field.disabled=true;}
      field.onchange=()=>{args.macroId=field.value;};label.append('Макрос',field);pane.append(label);
      pane.append(btn('Открыть библиотеку',()=>switchTab('library-tab')));
    }
    if(kind==='macro'){
      const choose=(title,items,value,change)=>{
        const label=document.createElement('label'),select=document.createElement('select');
        label.className='g502-bind-line';label.append(title,select);select.className='field';
        options(select,items,value);select.onchange=()=>change(select.value);pane.append(label);return select;
      };
      const mode=choose('Воспроизведение',macroModes,macroMode,value=>{
        macroMode=value;phase=value==='sequence'?'press':'hold';
        steps=value==='fixed'?standaloneSteps:stages[phase];fields();
      });
      for(const option of mode.options)option.disabled=option.value!=='fixed'&&!canObserve();
      if(macroMode==='sequence'){
        choose('Этап',stageNames,phase,value=>{phase=value;steps=stages[value];fields();});
      }
      if(macroMode==='fixed'){
        const length=Math.floor(25/Math.max(1,steps.length));
        const label=document.createElement('label'),count=document.createElement('input');
        label.className='g502-bind-line';label.textContent='Число повторов';count.type='number';count.className='field';
        count.min=1;count.max=length;count.value=String(repeats);
        count.oninput=()=>{repeats=count.valueAsNumber;};
        label.append(count);pane.append(label);
      }else{
        const description=document.createElement('p');
        description.textContent='Работает, пока Центр открыт или находится в трее и включена встроенная память мыши.';
        pane.append(description);
      }
      pane.append(btn('Записать сочетания',()=>recordChords(pane)));
      const list=document.createElement('div');list.className='g502-macro-steps';pane.append(list);
      steps.forEach((s,i)=>{
        const row=document.createElement('div');row.className='g502-macro-step';
        const label=document.createElement('strong');label.textContent='Шаг '+(i+1);row.append(label);
        if(macroMode!=='fixed'){
          const wrap=document.createElement('label'),action=document.createElement('select');action.className='field';
          action.setAttribute('aria-label','Действие · шаг '+(i+1));
          options(action,[['Нажать и отпустить','tap'],['Зажать','down'],['Отпустить','up']],s.action||'tap');
          action.onchange=()=>s.action=action.value;wrap.append('Действие ',action);row.append(wrap);
        }
        keyEditor(row,s);
        const delay=document.createElement('label'),n=document.createElement('input');n.type='number';n.className='field';n.min='0';n.max='30000';n.value=String(s.delay);
        delay.append('Пауза после, мс ',n);n.oninput=()=>{s.delay=n.valueAsNumber;};row.append(delay);
        row.append(btn('Убрать',()=>{steps.splice(i,1);fields();}));list.append(row);
      });
      if(steps.length<25) pane.append(btn('Добавить шаг',()=>{steps.push({key:4,modifier:0,delay:0});fields();}));
    }
  }
  function initEditor() {
    const word=(bank?profile.shiftButtons:profile.buttons)[button]>>>0;
    args={key:4,modifier:0};steps=(profile.macros?.[word]||[{key:70,modifier:0,delay:0}]).map(s=>({...s}));
    repeats=profile.macroRepeats?.[word]||1;
    standaloneSteps=steps;
    const hostRecipe=profile.hostMacros?.[word];
    macroMode=hostRecipe?.mode||'fixed';phase=macroMode==='sequence'?'press':'hold';
    stages={press:[],hold:standaloneSteps.map(s=>({...s})),release:[]};
    if(hostRecipe){
      for(const id of ['press','hold','release'])stages[id]=(hostRecipe[id]||[]).map(s=>({...s}));
      steps=stages[phase];
    }
    const family=word>>>24, type=(word>>>16)&255, data=word&65535;
    kind='command';
    if(family===128 && type===1 && [1,2,4,8,16].includes(data)) { kind='mouse';args.value=Math.log2(data)+1; }
    if(family===128 && type===2){kind='key';args.key=data&255;args.modifier=data>>>8;}
    if(family===128 && type===3 && media[data]){kind='media';args.value=data;}
    if(family===144 && specials[type]){kind='special';args.value=type;}
    if(family===0 && (profile.macros?.[word]||hostRecipe))kind='macro';
    if(family===128 && type===0)kind='off';
    const assigned=editorAssignment(button);
    if(softProfile){
      kind=assigned?.kind||'command';args.key=assigned?.value??4;args.value=assigned?.value;
      args.modifier=assigned?.modifier??0;args.macroId=assigned?.macroId;args.target=assigned?.target;
      // The G-Shift modifier itself cannot be assigned on the shifted layer.
      if(bank && kind==='special' && args.value===11){kind='command';delete args.value;}
    }
    options(el('kind'),[['Команды','command'],['Клавиши','key'],['Кнопки мыши','mouse'],['Действия мыши','special'],
      ['Макрос',softProfile?'macroRef':'macro'],['Система и мультимедиа','media'],...(softProfile?[['OBS Studio','obs']]:[]),['Отключить кнопку','off']],kind);
    el('kind').onchange=()=>{kind=el('kind').value;delete args.value;fields();if(softProfile)softwareAvailability();};
    map();fields();el('list').value=String(button);el('current').textContent=softProfile?assignmentName(button):'В памяти мыши: '+describe(word);
    el('label').textContent=controlName(button);
    if(softProfile)softwareAvailability();
  }
  function softAllowed(i){
    const index=profile?.buttonIndices?.[i];
    return Number.isInteger(index)&&index>=0&&index<(profile.spyButtons||0);
  }
  function assignmentName(i){
    const a=editorAssignment(i);
    if(a?.implicit)return 'По умолчанию · '+specials[a.value];
    if(!a)return 'Назначение мыши · '+describe((bank?profile.shiftButtons:profile.buttons)[i]);
    if(a.kind==='macroRef')return 'Макрос · '+((device.apps.macros||[]).find(m=>m.id===a.macroId)?.name||'Недоступен');
    if(a.kind==='obs')return 'OBS · '+(obs[a.value]||'Действие')+(a.target?' · '+a.target:'');
    return ({key:chord(a.modifier||0,a.value),mouse:names[a.value-1],special:softwareSpecialName(a.value),media:media[a.value],off:'Отключена'})[a.kind]||'Назначение Центра';
  }
  function softwareAvailability(){
    const linked=softProfile.hardwareSlot!=null;
    const allowed=!linked && softAllowed(button);
    el('save').disabled=!!pending||!allowed||kind==='macroRef'&&!args.macroId||kind==='obs'&&args.value>=6&&!args.target?.trim();
    el('reset').disabled=!!pending||!allowed||!softProfile.assignments?.[bank+':'+button];
    el('reset').textContent=bank && softProfile.assignments?.['0:'+button]?'Как в основном слое':
      defaultAction(button)?'Вернуть по умолчанию':'Сбросить кнопку';
    el('kind').disabled=!allowed;el('fields').inert=!allowed;
    const hasBackup=profile.buttons.some((word,i)=>{
      if(i===0 || !softAllowed(i))return false;
      const base=softProfile.assignments?.['0:'+i],shift=softProfile.assignments?.['1:'+i];
      return (base?base.kind==='mouse' && base.value===1:word===0x80010001) &&
        (!shift || shift.kind==='mouse' && shift.value===1);
    });
    const info=linked?'Для программных назначений снимите привязку к слоту в профиле приложения.':
      !allowed?'Мышь не сообщает Центру нажатия этой кнопки.':
      button===0 && !hasBackup?'Чтобы заменить левый щелчок на G1, сначала назначьте его другой кнопке в основном слое.':'';
    el('note').textContent=device.operationError||[info,profile.onboardMode?'Для выполнения программных назначений включите управление из Центра.':''].filter(Boolean).join(' ');
    el('host-mode').hidden=!profile.onboardMode||!profile.revision;el('host-mode').disabled=!!pending;
  }
  function isX(){return /\bG502\s*X\b/i.test(device?.model||'');}
  function controlName(i) {
    if(isX() && xControls[i])return xControls[i];
    const key='G'+(i+1);
    return names[i] && names[i]!==key ? key+' · '+names[i] : key;
  }
  // LIGHTSPEED contours and contact points follow Logitech's two G HUB product views.
  // The X family has a different shell. Its two projections follow the G502 X setup guide, pp. 3–4.
  const drawings={
    classicTop:{
      matrix:[.62,0,0,.62,128,-24],
      body:'M22 365 Q19 331 25 291 Q27 273 45 259 L44 231 49 222 49 208 56 203 48 186 75 102 145 66 144 101 184 102 180 59 Q216 78 244 101 Q265 125 269 174 L274 325 278 371 269 394 Q276 409 270 428 Q254 473 212 499 Q193 509 178 509 Q166 498 155 510 Q111 500 96 483 L51 400 Q36 378 22 370 Z',
      panels:[
        'M84 99 145 67 Q139 163 151 285 L86 317 78 253 Z',
        'M182 61 Q225 83 243 102 Q257 166 257 288 L193 270 189 133 Z',
        'M76 102 83 100 79 174 55 169 Z M56 183 78 178 77 251 69 258 Z',
        'M144 102 184 103 193 289 153 307 Q143 241 144 102 Z',
        'M152 146 Q152 132 163 131 L174 132 Q183 135 183 146 L184 194 Q183 208 175 209 L162 209 Q152 208 152 198 Z',
        'M154 220 184 220 183 247 156 247 Z M157 255 185 255 185 281 161 290 Z',
        'M69 331 149 291 153 310 193 294 248 305 245 364 271 393 M63 338 Q68 387 105 410 Q137 429 156 432 Q171 435 172 451 L177 503',
        'M47 227 52 222 61 298 55 302 Z M55 311 60 308 71 372 65 367 Z'
      ],
      texture:'M158 138h18m-18 8h18m-18 8h18m-18 8h18m-18 8h18m-18 8h18m-18 8h18m-18 8h18 M167 236h6',
      points:{0:[120,124],1:[226,124],2:[168,171],6:[75,193],7:[76,151],8:[171,271],9:[187,171],10:[150,171]}
    },
    classicSide:{
      matrix:[0,-.7,.7,0,23.4,497],
      body:'M468 59 Q472 52 479 65 L484 65 529 141 Q553 147 559 174 L558 194 564 226 570 247 573 307 Q573 355 559 394 Q541 455 500 489 Q473 508 451 509 Q441 508 438 494 Q422 488 422 474 L428 450 Q435 436 424 424 L405 397 Q399 385 400 359 L402 286 Q404 266 417 248 L417 236 409 230 409 180 424 130 455 98 461 72 464 87 470 79 Z',
      panels:[
        'M411 179 Q440 167 479 106 L493 183 471 201 416 254 410 230 Z',
        'M471 72 Q507 137 529 188 L507 210 496 184 Z M529 189 Q549 228 557 279 L540 325 510 215 Z',
        'M428 237 468 193 473 231 432 273 Q427 278 428 267 Z',
        'M478 245 498 226 507 304 491 311 Q486 310 485 300 Z M494 320 512 312 518 377 506 384 Q502 380 500 369 Z',
        'M414 276 422 263 417 377 Q419 405 447 428 Q470 448 456 474 L445 494 M518 324 557 302 551 323 520 340 M521 350 Q523 390 546 419'
      ],
      texture:'M526 256l6-9 m-4 23 7-11 m-4 22 7-10 M435 311l25-27m-25 43 33-36m-32 52 37-41m-34 55 35-39m-27 49 29-34',
      points:{3:[507,343],4:[493,269],5:[450,241]}
    },
    xTop:{
      matrix:[.81,0,0,.81,-394,-88],
      body:'M655 347 665 280 Q665 273 680 265 L678 247 681 231 685 228 686 216 699 161 Q701 152 714 148 L754 135 788 126 829 149 Q843 174 850 247 L851 292 Q852 316 859 348 Q864 377 847 416 Q838 439 831 431 L826 440 Q826 448 817 454 Q788 477 750 466 Q715 462 702 429 L688 393 Q683 380 663 365 Q652 359 655 347 Z',
      panels:[
        'M714 150 754 136 754 293 695 313 Q701 274 705 223 Z',
        'M789 127 827 149 Q840 183 844 261 L788 282 Z',
        'M755 135 787 127 788 300 Q788 306 760 313 Q754 314 754 308 Z',
        'M701 162 712 151 706 208 687 215 Z M688 219 706 213 695 307 684 265 Z',
        'M759 190 Q759 184 770 185 Q784 185 784 191 L784 238 Q783 244 773 244 Q759 243 759 238 Z',
        'M763 253 Q763 249 776 249 Q780 249 780 253 L780 275 763 277 Z M763 278 779 275 779 290 766 297 Q763 297 763 293 Z',
        'M695 315 707 363 Q716 385 786 387 L805 387 Q814 387 818 376 Q838 318 844 265 M699 364 Q712 393 788 396 L804 396 Q812 396 815 405 L827 439 M845 270 Q840 338 822 385 Q819 393 823 404 L832 431',
        'M680 270 690 314 686 311 M672 288 683 278 691 309 685 312 Z'
      ],
      texture:'M764 191h15m-15 5h15m-15 5h15m-15 5h15m-15 5h15m-15 5h15m-15 5h15m-15 5h15m-15 5h15 M762 163h19',
      points:{0:[736,165],1:[809,166],2:[772,216],6:[697,244],7:[701,182],8:[771,285],9:[784,214],10:[758,214],11:[772,188],12:[772,241]}
    },
    xSide:{
      matrix:[.70,0,0,.70,43,29],
      body:'M19 266 Q44 192 99 132 Q179 66 255 43 Q320 23 377 58 Q437 86 457 134 Q460 139 453 150 Q438 187 449 216 L457 239 Q462 252 446 261 L376 301 Q365 310 350 310 L281 309 255 324 Q248 329 232 328 L151 320 116 313 59 317 Q51 318 43 309 L23 286 Q15 277 19 266 Z',
      panels:[
        'M59 314 Q78 267 126 189 Q167 125 197 99 Q142 107 109 122 M115 311 Q153 236 210 167 L265 103 Q320 111 352 131 L250 220 Z',
        'M177 300 246 230 275 227 Q245 259 207 294 Q192 305 180 304 Z M248 221 Q300 168 354 135 Q321 177 277 215 Z',
        'M193 139 Q199 119 213 104 L228 86 Q237 85 245 94 L228 118 211 140 Z',
        'M120 210 Q134 171 158 151 Q169 140 189 148 L196 151 Q168 178 151 216 Q141 221 123 216 Z',
        'M353 132 Q374 117 360 148 L326 198 317 217 M366 157 387 105 Q398 104 401 119 L369 172 Z',
        'M336 199 361 161 Q370 163 366 178 L337 214 329 219 Z M368 158 392 111 Q404 109 399 126 L367 170 Z',
        'M284 260 308 239 322 244 332 237 343 259 329 281 303 291 286 279 Z',
        'M306 268 322 257 334 244 M305 268 312 288 M407 104 Q439 102 450 158 M347 304 Q360 306 374 297 L449 251'
      ],
      texture:'M134 201l22 4m-19-11 22 4m-18-11 23 4m-17-11 23 4m-17-11 23 4m-17-11 22 4',
      points:{3:[382,143],4:[347,188],5:[313,265]}
    }
  };
  const topTags={0:[46,32],1:[394,32],2:[394,115],6:[46,176],7:[46,77],8:[394,212],9:[394,164],10:[46,125],11:[394,74],12:[46,225]};
  const sideTags={3:[388,61],4:[65,70],5:[62,258]};
  const xSideTags={3:[386,60],4:[390,209],5:[76,266]};
  function svgNode(name,attributes){
    const node=document.createElementNS('http://www.w3.org/2000/svg',name);
    for(const [key,value] of Object.entries(attributes))node.setAttribute(key,value);
    return node;
  }
  function shellArt(drawing,compact=false){
    const shell=svgNode('g',{transform:'matrix('+drawing.matrix.join(' ')+')'});
    shell.append(svgNode('path',{d:drawing.body,class:'g502-map-shell'}));
    for(const d of drawing.panels.slice(0,compact?5:undefined))shell.append(svgNode('path',{d,class:'g502-map-panel'}));
    if(!compact)shell.append(svgNode('path',{d:drawing.texture,class:'g502-map-texture'}));
    return shell;
  }
  function portrait(model,compact=false){
    const drawing=/\bG502\s*X\b/i.test(model||'')?drawings.xTop:drawings.classicTop;
    const diagram=svgNode('svg',{viewBox:'129 4 185 298','aria-hidden':'true',focusable:'false'});
    diagram.append(shellArt(drawing,compact));
    return diagram;
  }
  function luaDiagram(side){
    const x=isX(),drawing=drawings[(x?'x':'classic')+(side?'Side':'Top')];
    return {shell:shellArt(drawing),points:drawing.points,matrix:drawing.matrix,tags:side?(x?xSideTags:sideTags):topTags};
  }
  function map(){
    const drawing=luaDiagram(side),tags=drawing.tags;
    const container=el('map');container.className='g502-map';container.replaceChildren();
    const diagram=svgNode('svg',{viewBox:'0 0 440 320','aria-hidden':'true',focusable:'false'});
    diagram.append(drawing.shell);container.append(diagram);
    el('side').classList.toggle('active',side);el('top').classList.toggle('active',!side);
    for(const [index,point] of Object.entries(drawing.points)){
      const i=Number(index);if(i>=profile.buttons.length)continue;
      const select=()=>{button=i;initEditor();el('map').querySelector('[data-key="'+(i+1)+'"]').focus({preventScroll:true});};
      const [a,b,c,d,e,f]=drawing.matrix,[sx,sy]=point,[tx,ty]=tags[i];
      const px=a*sx+c*sy+e,py=b*sx+d*sy+f,elbow=tx<220?tx+42:tx-42;
      const wire=svgNode('g',{class:'g502-map-wire'+(button===i?' active':'')});
      wire.append(svgNode('path',{d:'M'+px+' '+py+' L'+elbow+' '+ty+' H'+tx}),svgNode('circle',{cx:px,cy:py,r:3}));
      const target=svgNode('circle',{cx:px,cy:py,r:7,class:'g502-map-hit'});target.addEventListener('click',select);
      wire.append(target);diagram.append(wire);
      const short=i>=9?['→','←','↑','↓'][i-9]:'G'+(i+1);
      const chip=btn(short,select);chip.dataset.key=i+1;
      chip.style.left=tx/440*100+'%';chip.style.top=ty/320*100+'%';
      chip.title=controlName(i)+' · '+(softProfile?assignmentName(i):describe((bank?profile.shiftButtons:profile.buttons)[i]));
      chip.setAttribute('aria-label',chip.title);chip.setAttribute('aria-pressed',String(button===i));
      chip.classList.toggle('active',button===i);container.append(chip);
    }
  }
  function save() {
    if(pending || (softProfile?!softAllowed(button):!profile?.writable)) return;
    const base={button,bank,kind};
    if(kind==='macroRef'){if(args.macroId)writeButton('bindingsSet',{...base,macroId:args.macroId});return;}
    if(kind==='obs'){
      if(args.value<6 || args.target?.trim())writeButton('bindingsSet',{...base,value:args.value,target:args.value>=6?args.target.trim():null});
      return;
    }
    if(kind==='macro'){
      if(macroMode!=='fixed'){
        if(!canObserve()){el('note').textContent='Мышь не сообщает нажатия этой кнопки Центру.';return;}
        const recipe=macroMode==='sequence'?stages:{press:[],hold:stages.hold,release:[]};
        const all=[...recipe.press,...recipe.hold,...recipe.release];
        if(!all.length||all.length>47||all.some(s=>!Number.isInteger(s.delay)||s.delay<0||s.delay>30000)){
          el('note').textContent='Задайте до 25 шагов на этап и до 47 шагов в сумме. Пауза между шагами — до 30 000 мс.';return;
        }
        writeButton('bindingsSet',{...base,kind:'hostMacro',mode:macroMode,...recipe});return;
      }
      if(!steps.length || steps.some(s=>!Number.isInteger(s.delay)||s.delay<0||s.delay>30000)){el('note').textContent='Задайте от 1 до 25 шагов и паузы от 0 до 30 000 мс.';return;}
      if(!Number.isInteger(repeats)||repeats<1||repeats*steps.length>25){
        el('note').textContent='С учётом повторов допускается до 25 шагов.';return;
      }
      writeButton('bindingsSet',{...base,steps,repeats});return;
    }
    if(kind==='command'){
      const selected=shortcuts[args.command];
      if(!selected){el('note').textContent='Выберите команду.';return;}
      const [,mod,key]=selected;writeButton('bindingsSet',{...base,kind:'key',modifier:mod,value:key});return;
    }
    writeButton('bindingsSet',{...base,value:kind==='key'?args.key:args.value,modifier:args.modifier});
  }
  function detach(){
    if(!host)return;
    stopKeyCaptureIn(host);
    window.medvedG502Lua.detach();
    // Release the former page and its library. Unfinished Lua drafts contain data only.
    host=device=profile=softProfile=send=refreshPicker=identity=null;
    args=steps=stages=standaloneSteps=null;
  }
  function mount(node) {
    host=node;host.innerHTML=html;identity='';profile=null;
    for(const [key] of tabs)el(key).onclick=()=>switchTab(key);
    el('list').onchange=()=>{
      button=Number(el('list').value);
      if(profile.capabilitiesOnly){el('selection').textContent=el('list').selectedOptions[0].text+' · назначение в памяти не прочитано.';return;}
      side=button>=3 && button<=5;initEditor();
    };
    el('read').onclick=()=>message('bindingsRead');
    el('slot').onchange=()=>{slot=Number(el('slot').value);profile=null;el('editor').hidden=el('list-row').hidden=el('selection').hidden=true;message('bindingsRead');};
    el('mode').onclick=el('host-mode').onclick=()=>navigate('mouseDevice');
    el('enable').onclick=()=>message('bindingsEnable',{value:profile.enabledSlots.includes(slot)?0:1});
    el('active').onclick=()=>message('bindingsSelect');
    el('save').onclick=save;el('reset').onclick=()=>writeButton('bindingsReset',{bank,button});
    el('reset-slot').onclick=()=>confirmAction('Вернуть заводские назначения кнопок и G-Shift в слоте '+slot+'?', 'bindingsResetSlot',{});
    el('reset-all').onclick=()=>confirmAction('Вернуть заводские назначения кнопок и G-Shift во всех '+profile.slots.length+' слотах?', 'bindingsResetAll',{});
    el('top').onclick=()=>{side=false;button=0;initEditor();};el('side').onclick=()=>{side=true;button=3;initEditor();};
    el('shift').onchange=()=>{bank=el('shift').checked?1:0;initEditor();};
  }
  function switchTab(value){
    if(section===value || pending==='appsSoftwareLua' || !host?.isConnected)return;
    section=value;render(host,device,pending,send,refreshPicker);
    refreshPicker?.(device);
    const page=document.getElementById('viewPage');
    if(page)page.scrollTop=0;
  }
  function luaButtons(){
    const view=device.bindings,buttons=[];
    const count=view?.luaButtonCount || view?.spyButtons || 0;
    if(view?.deviceKey===device.deviceKey && !view.capabilitiesOnly){
      (view.buttonIndices||[]).forEach((physical,i)=>{
        if(!Number.isInteger(physical)||physical<0||physical>=count)return;
        // Keep the same mapping as G502SoftwareInput.LuaButton, including the X layout.
        buttons.push({index:i,arg:i===1?3:i===2?2:physical+1,label:controlName(i)});
      });
    }
    return buttons;
  }
  const libraryModes=[['Без повтора','once'],['Пока удерживается','hold'],['Переключатель','toggle'],['Последовательность','sequence']];
  const eventTypes=[['Нажать и отпустить клавишу','tap'],['Нажать клавишу','down'],['Отпустить клавишу','up'],
    ['Щелчок мышью','mouseTap'],['Нажать кнопку мыши','mouseDown'],['Отпустить кнопку мыши','mouseUp'],
    ['Вертикальная прокрутка','wheel'],['Горизонтальная прокрутка','wheelHorizontal'],['Ввести текст','text'],['Запустить приложение','launch'],['Пауза','delay']];
  const newRecipe=()=>({mode:'once',press:[],hold:[],release:[]});
  const newStep=(action='tap')=>({action,key:['delay','text','launch'].includes(action)?0:action.startsWith('mouse')||action.startsWith('wheel')?1:4,modifier:0,delay:action==='delay'?100:0});
  const objectCopy=value=>JSON.parse(JSON.stringify(value));
  const element=createG502Element;
  function recordLibrary(parent,room,accept){
    const dialog=element('dialog'),capture=element('div','Нажимайте клавиши и кнопки мыши или прокручивайте колесо в этой области. Tab переходит к кнопкам, Esc отменяет запись.','g502-macro-capture');
    dialog.setAttribute('aria-label','Запись действий');capture.tabIndex=0;
    const tally=element('p','Записано действий · 0'),done=btn('Готово',()=>{
      const finish=()=>dialog.close('accept');
      if(input.some(step=>step.key===codes.PrintScreen&&['down','up','tap'].includes(step.action)))chooseKdTop(done,finish);
      else finish();
    });
    const input=[],held=new Map();
    let last=0;
    function append(action,key,modifier,time){
      if(input.length>=room)return false;
      if(input.length)input[input.length-1].delay=Math.max(0,Math.min(30000,Math.round(time-last)));
      last=time;input.push({action,key,modifier,delay:0});
      done.disabled=false;tally.textContent='Записано действий · '+input.length+
        (action==='down'?' · Нажать '+chord(modifier,key):action==='up'?' · Отпустить '+chord(modifier,key):'');
      return true;
    }
    function onKey(e){
      const key=e.mi>=0?224+e.mi:codes[e.code];
      if(!key||e.repeat)return;
      if(e.down){
        if(held.has(key))return;
        const modifier=e.mi>=0?0:e.inherited;
        if(append('down',key,modifier,e.time))held.set(key,modifier);
      }else if(held.has(key)){
        append('up',key,held.get(key),e.time);held.delete(key);
      }else if(e.code==='PrintScreen')append('tap',key,e.inherited,e.time);
    }
    capture.onfocus=()=>startKeyCapture(capture,onKey,(state,error)=>{tally.textContent=captureNotice(state,error);},()=>held.clear());
    capture.onpointerdown=capture.onpointerup=e=>{
      if(e.pointerType!=='mouse'||e.button<0||e.button>4)return;
      e.preventDefault();capture.focus();
      const down=e.type==='pointerdown';if(down)capture.setPointerCapture(e.pointerId);
      append(down?'mouseDown':'mouseUp',[1,3,2,4,5][e.button],0,e.timeStamp);
    };
    capture.oncontextmenu=e=>e.preventDefault();
    capture.addEventListener('wheel',e=>{
      e.preventDefault();
      const horizontal=Math.abs(e.deltaX)>Math.abs(e.deltaY),delta=horizontal?e.deltaX:-e.deltaY;
      if(delta)append(horizontal?'wheelHorizontal':'wheel',Math.sign(delta),0,e.timeStamp);
    },{passive:false});
    done.disabled=true;dialog.append(element('h3','Запись действий'),capture,tally,done,btn('Отмена',()=>dialog.close('cancel')));
    dialog.onclose=()=>{const valid=parent.contains(dialog)&&dialog.returnValue==='accept';stopKeyCapture(capture);dialog.remove();if(valid&&input.length)accept(input);};
    parent.append(dialog);dialog.showModal();capture.focus();
  }
  function renderMacroLibrary(box){
    const macros=device.apps?.macros||[],dataKey=device.profileKey||device.deviceKey||'';
    const stamp=JSON.stringify(macros.map(m=>[m.id,m.revision]));
    let state=box.macroState;
    if(!state || (dataKey && state.dataKey && dataKey!==state.dataKey)){
      state=box.macroState={id:null,dataKey,stamp:null,phase:'press',index:0,dirty:false};
    }
    box.inert=!!pending;const currentError=device.operationError||device.error||'';
    const incoming=macros.find(m=>m.id===state.id);
    function load(m){
      state.id=m?.id??null;state.name=m?.name||'';state.revision=m?.revision??null;
      state.recipe=m?objectCopy(m.macro):newRecipe();state.phase=state.recipe.mode==='sequence'||state.recipe.mode==='once'?'press':'hold';
      state.index=0;state.dirty=false;state.conflict=false;
    }
    const waiting=state.waiting,settled=waiting && !pending && (state.wasBusy||stamp!==state.stamp||currentError);
    const picked=state.pick && !pending && state.wasBusy;
    if(picked){if(device.apps?.pickedMacroExe&&!currentError){state.pick.text=device.apps.pickedMacroExe;state.dirty=true;}state.pick=null;}
    state.wasBusy=!!pending;
    if(state.stamp===stamp && !settled && !picked && state.error===currentError && state.ready)return;
    state.error=currentError;
    if(settled){
      if(!currentError){
        if(waiting.newId){const created=macros.find(m=>!waiting.known.has(m.id));if(created)load(created);}
        else load(waiting.deleted?macros[0]:incoming);
      }
      state.waiting=null;
    }else if(!state.ready)load(macros[0]);
    else if(state.id&&incoming?.revision!==state.revision){
      if(state.dirty)state.conflict=true;else load(incoming||macros[0]);
    }
    state.stamp=stamp;state.ready=true;draw();
    function run(action,data,flags={}){
      if(pending)return;
      state.waiting={known:new Set(macros.map(m=>m.id)),...flags};
      send(action,{...(device.deviceKey?{deviceKey:device.deviceKey}:{}),...data});
    }
    function draw(){
      const recipe=state.recipe,mode=recipe.mode;
      const phases=mode==='sequence'?['press','hold','release']:[mode==='once'?'press':'hold'];
      if(!phases.includes(state.phase))state.phase=phases[0];
      const steps=recipe[state.phase],total=phases.reduce((n,id)=>n+recipe[id].length,0);
      state.index=Math.min(Math.max(0,state.index),Math.max(0,steps.length-1));
      box.replaceChildren(element('h3','Библиотека макросов'));
      const bar=element('div',null,'g502-bind-tools');box.append(bar);
      function confirmChange(text,fn){
        const dialog=element('dialog');dialog.setAttribute('aria-label',text);
        dialog.append(element('p',text),btn('Подтвердить',()=>dialog.close('accept')),btn('Отмена',()=>dialog.close('cancel')));
        dialog.onclose=()=>{const ok=box.contains(dialog)&&dialog.returnValue==='accept';dialog.remove();if(ok)fn();};
        box.append(dialog);dialog.showModal();
      }
      const picker=element('select',null,'field');picker.setAttribute('aria-label','Сохранённые макросы');
      options(picker,macros.map(m=>[m.name,m.id]),state.id);if(!state.id){picker.add(new Option('Новый макрос',''),0);picker.value='';}
      picker.onchange=()=>{const next=macros.find(m=>m.id===picker.value);picker.value=state.id||'';
        const change=()=>{load(next);draw();};if(state.dirty)confirmChange('Оставить несохранённые изменения?',change);else change();};
      bar.append(picker,btn('Новый макрос',()=>{
        const change=()=>{load(null);draw();box.querySelector('[data-m-name]').focus();};
        if(state.dirty)confirmChange('Оставить несохранённые изменения?',change);else change();
      }));
      const name=element('input',null,'field');name.dataset.mName='';name.maxLength=64;name.value=state.name;
      const label=element('label','Название макроса','g502-bind-line');label.append(name);box.append(label);
      const selectMode=element('select',null,'field');selectMode.setAttribute('aria-label','Воспроизведение');options(selectMode,libraryModes,mode);
      const modeLabel=element('label','Воспроизведение','g502-bind-line');modeLabel.append(selectMode);box.append(modeLabel);
      const feedback=element('p',state.conflict?'Макрос изменён. Перечитайте его перед сохранением.':state.error,'g502-macro-feedback');
      feedback.setAttribute('role','status');
      const save=btn('Сохранить макрос',()=>{
        const title=state.name.trim();
        if(!title){name.setCustomValidity('Введите название макроса.');name.reportValidity();return;}
        if(!total || total>1024){feedback.textContent='Задайте от 1 до 1024 действий.';return;}
        const output={mode,press:[],hold:[],release:[]};for(const id of phases)output[id]=recipe[id];
        if(phases.some(id=>output[id].some(s=>!Number.isInteger(s.delay)||s.delay<0||s.delay>30000||
          (s.action==='delay'&&s.delay===0)||(['text','launch'].includes(s.action)&&!s.text)||
          (s.action.startsWith('wheel')&&(!Number.isInteger(s.key)||!s.key||Math.abs(s.key)>120))))){
          feedback.textContent='Проверьте длительности пауз, текст и значения прокрутки.';return;
        }
        const old=macros.find(m=>m.id===state.id);
        const rename=old && JSON.stringify(old.macro)===JSON.stringify(output) && title!==old.name;
        run(rename?'appsMacroRename':'appsMacroSave',{macroId:state.id,name:title,expectedRevision:state.revision,...(rename?{}:{macro:output})},{newId:!state.id});
      });
      save.disabled=!state.dirty||state.conflict;
      const change=()=>{state.dirty=true;save.disabled=!!state.conflict;};
      name.oninput=()=>{state.name=name.value;name.setCustomValidity('');change();};
      selectMode.onchange=()=>{
        const next=selectMode.value,section=next==='once'||next==='sequence'?'press':'hold';
        if(!recipe[section].length && steps.length)recipe[section]=objectCopy(steps);
        recipe.mode=next;state.phase=section;state.index=0;change();draw();
      };
      if(mode==='sequence'){
        const stages=element('div',null,'g502-bind-tools');
        for(const [text,id] of stageNames){const b=btn(text,()=>{state.phase=id;state.index=0;draw();});
          b.setAttribute('aria-pressed',String(state.phase===id));stages.append(b);}
        box.append(stages);
      }
      const layout=element('div',null,'g502-macro-layout'),list=element('select',null,'field g502-macro-list'),edit=element('div');
      list.size=7;list.setAttribute('aria-label','Действия макроса');layout.append(list,edit);box.append(layout);
      function describeStep(step,index){
        const type=step.action||'tap';
        const value=type==='text'?(step.text||''):type==='launch'?(step.text||'').split(/[\\/]/).pop():type==='delay'?'':type.startsWith('mouse')?names[step.key-1]||'':
          type.startsWith('wheel')?step.key:chord(step.modifier||0,step.key);
        return (index+1)+'. '+(eventTypes.find(([,id])=>id===type)?.[0]||type)+(value?' · '+value:'')+(step.delay?' · '+step.delay+' мс':'');
      }
      steps.forEach((s,i)=>list.add(opt(describeStep(s,i),i)));list.selectedIndex=steps.length?state.index:-1;
      list.onchange=()=>{state.index=list.selectedIndex;draw();};
      const step=steps[state.index],i=state.index;
      if(step){
        const type=element('select',null,'field');type.setAttribute('aria-label','Действие');options(type,eventTypes,step.action||'tap');
        const actionLabel=element('label','Действие','g502-bind-line');actionLabel.append(type);edit.append(actionLabel);
        type.onchange=()=>{const replacement=newStep(type.value);replacement.delay=Math.max(replacement.delay,step.delay||0);steps[i]=replacement;change();draw();};
        if(type.value==='text'){
          const field=element('textarea',null,'field');field.maxLength=4096;field.value=step.text||'';field.setAttribute('aria-label','Текст для ввода');
          field.oninput=()=>step.text=field.value;edit.append(field);
        }else if(type.value==='launch'){
          const field=element('input',null,'field');field.readOnly=true;field.value=step.text||'';field.setAttribute('aria-label','Путь к приложению');
          edit.append(field,btn('Выбрать приложение…',()=>{state.pick=step;send('appsMacroPickExe',{});}));
        }else if(type.value.startsWith('mouse')){
          selectField(edit,'Кнопка мыши',names.slice(0,5).map((text,j)=>[text,j+1]),step.key,v=>step.key=v);
        }else if(type.value.startsWith('wheel')){
          const field=element('input',null,'field');field.type='number';field.min='-120';field.max='120';field.value=step.key;
          const scale=element('label','Шагов прокрутки','g502-bind-line');scale.append(field);edit.append(scale);field.oninput=()=>step.key=field.valueAsNumber;
        }else if(type.value!=='delay')keyEditor(edit,step,true);
        const delay=element('input',null,'field');delay.type='number';delay.min=type.value==='delay'?1:0;delay.max=30000;delay.value=step.delay;
        const dLabel=element('label',type.value==='delay'?'Длительность, мс':'Пауза после, мс','g502-bind-line');
        dLabel.append(delay);edit.append(dLabel);delay.oninput=()=>step.delay=delay.valueAsNumber;
        const update=()=>{list.options[i].text=describeStep(step,i);change();};
        edit.addEventListener('input',update);edit.addEventListener('change',update);
      }else edit.append(element('p','В этом этапе пока нет действий.'));
      const actions=element('div',null,'g502-bind-tools');
      const add=btn('Добавить действие',()=>{steps.splice(steps.length?i+1:0,0,newStep());state.index=steps.length===1?0:i+1;change();draw();});
      const capture=btn('Записать действия',()=>recordLibrary(box,1024-total,added=>{steps.push(...added);state.index=steps.length-added.length;change();draw();}));
      add.disabled=capture.disabled=total>=1024;actions.append(add,capture);
      const move=delta=>{[steps[i],steps[i+delta]]=[steps[i+delta],steps[i]];state.index+=delta;change();draw();};
      const up=btn('Выше',()=>move(-1)),down=btn('Ниже',()=>move(1)),del=btn('Убрать действие',()=>{steps.splice(i,1);change();draw();});
      up.disabled=!step||i===0;down.disabled=!step||i>=steps.length-1;del.disabled=!step;actions.append(up,down,del);box.append(actions);
      const footer=element('div',null,'g502-bind-tools');footer.append(save);
      if(state.id){
        const duplicate=btn('Создать копию',()=>run('appsMacroClone',{macroId:state.id,expectedRevision:state.revision,name:state.name.trim().slice(0,56)+' — копия'},{newId:true}));
        duplicate.disabled=state.dirty||state.conflict;
        const remove=btn('Удалить макрос…',()=>confirmChange('Удалить сохранённый макрос «'+state.name+'»?',()=>run('appsMacroDelete',{macroId:state.id,expectedRevision:state.revision},{deleted:true})));
        remove.disabled=state.conflict;footer.append(duplicate,remove);
      }
      if(state.dirty||state.conflict)footer.append(btn('Отменить правки',()=>{load(macros.find(m=>m.id===state.id));draw();}));
      box.append(footer,feedback);
    }
  }
  function render(node,snapshot,busy,request,updatePicker) {
    if(!node)return;
    if(host!==node || !node.firstChild)mount(node);
    device=snapshot||{};pending=busy;send=request;refreshPicker=updatePicker;
    const canLibrary=!!device.apps?.software||Array.isArray(device.apps?.macros);
    const online=!!(device.connected&&device.profileCount);
    const lua=window.medvedG502Lua,canLua=online&&!!lua.target(device);
    if(!canLibrary || (!canLua && luaSelected()))section='assign';
    if(canLibrary && !online)section='library-tab';
    el('tabs').hidden=!canLibrary;
    for(const [name] of tabs){
      const tab=el(name),script=name==='lua'||name==='help';
      tab.hidden=script&&!canLua;
      tab.disabled=pending==='appsSoftwareLua'||(name==='assign'&&!online);
      tab.setAttribute('aria-pressed',String(name===section));
    }
    node.hidden=!canLibrary&&!online;
    el('card').hidden=section!=='assign';
    el('library').hidden=section!=='library-tab';
    const container=el('lua-panel');
    container.hidden=!luaSelected();
    if(luaSelected()){
      lua.render(container,device,luaButtons(),pending,send,section==='help',()=>switchTab('lua'));
      return;
    }
    lua.detach();
    if(section==='library-tab'){renderMacroLibrary(el('library'));return;}
    const selected=device.apps?.softwareEditing;
    const nextSoft=device.onboardMode===false ? selected||null : null;
    const stale=softProfile?.id!==nextSoft?.id || softProfile!==nextSoft;
    softProfile=nextSoft;
    el('slot-tools').hidden=el('memory-tools').hidden=el('memory-reset').hidden=!!softProfile;
    el('title').textContent=softProfile?'Назначения · '+softProfile.name:'Назначения и макросы';
    el('save').textContent=softProfile?'Сохранить назначение':'Записать в мышь';
    el('reset').textContent='Сбросить кнопку';
    el('kind').disabled=false;el('fields').inert=false;el('host-mode').hidden=true;
    if(node.hidden){identity='';profile=null;el('editor').hidden=el('list-row').hidden=el('selection').hidden=true;return;}
    if(identity!==device.deviceKey){
      identity=device.deviceKey;profile=null;slot=1;button=0;bank=0;side=false;
      options(el('slot'),Array.from({length:device.profileCount},(_,i)=>[String(i+1),i+1]),slot);
      el('shift').checked=false;
    }
    const fresh=device.bindings;
    if(fresh && fresh.deviceKey===identity && (fresh!==profile||stale)){
      profile=fresh;slot=fresh.slot;
      options(el('slot'),profile.slots.map(x=>{const name=profile.slotNames?.[x-1]||device.apps?.config?.names?.[x-1];return [name?'Слот '+x+' · '+name:String(x),x];}),slot);
      const xModel=isX();
      const count=xModel&&profile.capabilitiesOnly?Math.max(xControls.length,profile.buttonCount || 0):profile.buttonCount??profile.buttons.length;
      if(button>=count)button=0;
      const showList=count>0 && (count>names.length || profile.capabilitiesOnly);
      el('list-row').hidden=!showList;
      if(showList)options(el('list'),Array.from({length:count},(_,i)=>[xModel && xControls[i] || 'G'+(i+1),i]),button);
      el('selection').hidden=!profile.capabilitiesOnly||!count;
      if (!profile.hasGShift) bank=0;
      el('shift').checked=!!bank;
      if(profile.capabilitiesOnly)el('list').onchange();else initEditor();
    }
    el('note').textContent=device.operationError || profile?.message ||
      (profile ? (profile.onboardMode ? 'Встроенная память включена'+(profile.activeProfile?' · активен слот '+profile.activeProfile:'')+'.' : 'Управление из ПО. Для работы встроенных назначений включите память мыши.') : '');
    el('slot').disabled=el('list').disabled=el('read').disabled=!!pending;
    el('editor').hidden=!profile||!!profile.capabilitiesOnly || (!softProfile && device.onboardMode!==true);
    if(!profile){el('list-row').hidden=el('selection').hidden=true;return;}
    if(profile.capabilitiesOnly)return;
    el('mode').textContent='Выбрать режим управления';
    el('enable').textContent=profile.enabledSlots.includes(slot)?'Отключить слот':'Включить слот';
    el('active').disabled=!!pending||!profile.onboardMode||!profile.enabledSlots.includes(slot)||profile.activeProfile===slot;
    el('mode').disabled=!!pending;
    el('enable').disabled=!!pending || !profile.writable ||
      (profile.enabledSlots.includes(slot) && (profile.activeProfile===slot || profile.enabledSlots.length===1));
    el('save').disabled=!!pending||!profile.writable;el('reset').disabled=!!pending||!profile.canReset;
    el('reset-slot').disabled=el('reset-all').disabled=!!pending||!profile.canReset;
    el('shift').disabled=!!pending||!profile.hasGShift;
    el('editor').inert=!!pending;
    if(softProfile)softwareAvailability();
  }
  document.querySelector('[data-device-target="mouse"] .device-selector-icon')?.replaceChildren(portrait('',true));
  return {render,detach,portrait,luaDiagram,luaSelected,startKeyCapture,stopKeyCapture};
})();
