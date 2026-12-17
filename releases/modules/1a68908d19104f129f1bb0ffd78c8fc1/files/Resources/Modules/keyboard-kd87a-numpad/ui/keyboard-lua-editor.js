// The profile owns the source. A draft is only an in-memory snapshot of the editor.
window.medvedKeyboardLuaEditor=(()=>{
  'use strict';
  const marker='-- MEDVED.KEYBOARD/1 ';
  const media=[
    ['MediaPlayPause','Воспроизведение / пауза','play_pause',0x122],
    ['MediaTrackPrevious','Предыдущий трек','media_prev',0x110],
    ['MediaTrackNext','Следующий трек','media_next',0x119],
    ['AudioVolumeMute','Отключение звука','mute',0x120]
  ];
  const picker=window.medvedKeyPicker;
  const keys=new Map(picker.keys.map(k=>[k.code,k]));
  for(const [code,label,,scan] of media)keys.set(code,{code,label,lua:scan});
  const num=new Set(picker.numCodes),kd=new Set(medvedKdKeyMap.codes);
  kd.add('MetaRight'); // Reported by Windows after a remap.
  const isInput=code=>num.has(code)||kd.has(code)&&code!=='Fn';
  const isPosition=code=>isInput(code)&&code!=='MetaRight';
  const byPosition=rule=>rule.position===true;
  const id=code=>(num.has(code)?'NUM:':'KD:')+code;
  const label=codes=>codes.map(code=>keys.get(code).label).join(' + ');
  const literal=code=>JSON.stringify(keys.get(code).lua);
  const chord=codes=>'PressAndReleaseKey('+codes.map(literal).join(', ')+')';
  const events={press:'При нажатии',release:'При отпускании'};
  const clone=value=>JSON.parse(JSON.stringify(value));
  function node(tag,cls,text){
    const n=document.createElement(tag);
    if(cls)n.className=cls;
    if(text!=null)n.textContent=text;
    return n;
  }
  function button(text,click,cls='',title=''){
    const b=node('button','btn '+cls,text);b.type='button';b.onclick=click;
    if(title){b.title=title;b.setAttribute('aria-label',title);}
    return b;
  }
  function validKeys(codes,source){
    return Array.isArray(codes)&&codes.length>0&&codes.length<=32&&new Set(codes).size===codes.length&&
      codes.every(code=>keys.has(code)&&(!source||isInput(code)));
  }
  function validate(rules){
    const seen=new Set();
    for(const [index,r] of rules.entries()){
      const fail=message=>{throw Error('Правило '+(index+1)+' — '+message);};
      if(!r||!validKeys(r.keys,true)||!['press','release'].includes(r.event))fail('выберите клавиши и событие.');
      if(byPosition(r)&&!r.keys.every(isPosition))fail('выберите клавиши на схеме устройства.');
      const signal=(byPosition(r)?'position ':'')+r.event+' '+r.keys.slice().sort().join(' ');
      if(seen.has(signal))fail('такое сочетание и событие уже есть. Добавьте действия в первое правило.');
      seen.add(signal);
      if(!Array.isArray(r.steps)||!r.steps.some(s=>s?.keys||s?.app))fail('добавьте клавиши или программу.');
      let total=0;
      for(const step of r.steps){
        if(!step||typeof step!=='object'||['app','keys','ms'].filter(k=>k in step).length!==1)fail('выберите действие.');
        if('app' in step){
          if(!window.medvedLuaApps.valid(step.app))fail('выберите программу.');
        }else if('keys' in step){
          if(!validKeys(step.keys,false))fail('выберите от 1 до 32 клавиш для действия.');
        }else{
          if(!Number.isInteger(step.ms)||step.ms<0||step.ms>1000)fail('укажите целую паузу от 0 до 1000 мс.');
          total+=step.ms;
        }
      }
      if(r.steps.filter(step=>step.app).length>16)fail('для одного события можно выбрать до 16 запусков программ.');
      if(total>=1800)fail('общая длительность пауз должна быть меньше 1800 мс.');
    }
  }
  // Keep the original handler byte-for-byte for saved scripts. Its source is
  // also the integrity check used by split() to recognise the builder's block.
  function handler(rules,position){
    if(!rules.length)return '';
    const lines=[];
    if(position){
      const codes=rules.flatMap(r=>r.keys);
      const families=[codes.some(c=>kd.has(c))?'KD':'',codes.some(c=>num.has(c))?'NUM':''];
      lines.push('-- MEDVED.POSITION/1 '+families.filter(Boolean).join(' '));
    }else lines.push('-- МЕДВЕДЬ · KD87A и NumPad');
    lines.push('do','  local previous = OnEvent','  local held, count = {}, 0');
    // The original physical press is still delivered to Windows. Avoid releasing a
    // real key (especially Ctrl/Shift) when the output chord also contains it.
    if(position&&rules.some(r=>r.steps.some(s=>s.keys)))lines.push(
      '  local function tap(...)','    local send, down = {}, {}',
      '    for _, code in pairs(held) do down[code] = true end',
      '    for _, key in ipairs({...}) do',
      '      if not down[key[1]] then send[#send + 1] = key[2] end','    end',
      '    if #send > 0 then PressAndReleaseKey(table.unpack(send)) end','  end');
    else if(rules.some(r=>r.steps.some(s=>s.keys?.some(code=>r.keys.includes(code)))))lines.push(
      '  local function tap(...)','    local send = {}',
      '    for _, key in ipairs({...}) do','      if key then send[#send + 1] = key end','    end',
      '    if #send > 0 then PressAndReleaseKey(table.unpack(send)) end','  end');
    lines.push('  function OnEvent(event, arg, family)');
    if(position)lines.push(
      '    if event == "PROFILE_ACTIVATED" or event == "PROFILE_DEACTIVATED" then',
      '      held, count = {}, 0','    end',
      '    if (event ~= "KEY_PRESSED" and event ~= "KEY_RELEASED") or arg:sub(1, 3) ~= "Pos" then',
      '      if previous then previous(event, arg, family) end',
      '      return','    end',
      '    if family ~= "KD" and family ~= "NUM" then return end',
      '    if arg == "PosReset" then',
      '      for key in pairs(held) do',
      '        if key:sub(1, #family + 1) == family .. ":" then held[key], count = nil, count - 1 end',
      '      end','      return','    end',
      // PosBlock... stays in the count but never names a selectable position.
      '    arg = arg:sub(4)',
      '    local actual, via = arg, arg:find("Via", 1, true)',
      '    if via then actual, arg = arg:sub(via + 3), arg:sub(1, via - 1) end');
    else lines.push(
      '    if previous then previous(event, arg, family) end',
      '    if event == "PROFILE_ACTIVATED" or event == "PROFILE_DEACTIVATED" then',
      '      held, count = {}, 0','      return','    end',
      '    if event ~= "KEY_PRESSED" and event ~= "KEY_RELEASED" then return end',
      '    if family ~= "KD" and family ~= "NUM" then return end');
    lines.push(
      '    local key = family .. ":" .. arg','    local pressed = event == "KEY_PRESSED"',
      '    if pressed then','      if held[key] then return end',
      '      held[key], count = '+(position?'actual':'true')+', count + 1','    elseif not held[key] then return end',
      '    local rule');
    rules.forEach((r,i)=>{
      const condition=[r.event==='press'?'pressed':'not pressed','count == '+r.keys.length,
        ...r.keys.map(code=>'held["'+id(code)+'"]')].join(' and ');
      lines.push('    '+(i?'elseif ':'if ')+condition+' then rule = '+(i+1));
    });
    lines.push('    end','    if not pressed then held[key], count = nil, count - 1 end');
    rules.forEach((r,i)=>{
      lines.push('    '+(i?'elseif':'if')+' rule == '+(i+1)+' then');
      for(const s of r.steps){
        if(s.app)lines.push('      '+window.medvedLuaApps.command(s.app));
        else if(!s.keys)lines.push('      Sleep('+s.ms+')');
        else if(position){
          const args=s.keys.map(k=>'{"'+k+'", '+literal(k)+'}');
          lines.push('      tap('+args.join(', ')+')');
        }else if(s.keys.some(k=>r.keys.includes(k))){
          const args=s.keys.map(k=>(r.keys.includes(k)?'not held["'+id(k)+'"] and ':'')+literal(k));
          lines.push('      tap('+args.join(', ')+')');
        }else lines.push('      '+chord(s.keys));
      }
    });
    lines.push('    end','  end','end');
    return lines.join('\n');
  }
  function generated(rules){
    return [handler(rules.filter(r=>!byPosition(r)),false),handler(rules.filter(byPosition),true)].filter(Boolean).join('\n');
  }
  function compose(manual,rules,metadata=true){
    return !rules.length?manual:(manual?manual+'\n\n':'')+generated(rules)+(metadata?'\n'+marker+JSON.stringify(rules):'');
  }
  function prefix(source,block){
    if(source===block)return '';
    if(source.endsWith('\n\n'+block))return source.slice(0,-block.length-2);
    return source.endsWith('\n'+block)?source.slice(0,-block.length-1):null;
  }
  function split(source){
    // A copied or hand-edited metadata comment must never replace the user's code.
    const pos=source.lastIndexOf('\n'+marker);
    if(pos>=0)try{
      const rules=JSON.parse(source.slice(pos+marker.length+1));
      if(Array.isArray(rules)&&rules.length){
        validate(rules);
        const manual=prefix(source.slice(0,pos),generated(rules));
        if(manual!==null&&compose(manual,rules)===source)return {manual,rules};
      }
    }catch{}
    return {manual:source,rules:[]};
  }
  function positionMap(data){
    const sources=new Map();
    for(const [code,target] of Object.entries(data?.kd||{})){
      if(!target||!kd.has(code)||!isPosition(code))continue;
      if(!sources.has(target))sources.set(target,[]);
      sources.get(target).push(code);
    }
    return {kd:data?.kd,sources,numPending:data?.numWanted&&!data.num};
  }
  function positionWarning(codes,map){
    const messages=[],conflicts=new Set(),unsupported=[];
    const name=code=>keys.get(code)?.label||code;
    const names=labels=>[labels.slice(0,-1).join(', '),labels[labels.length-1]].filter(Boolean).join(' и ');
    if(codes.some(c=>kd.has(c))){
      if(!map.kd)messages.push('Центр управления ещё не прочитал назначения KD87A.');
      else for(const code of codes){
        if(!kd.has(code))continue;
        const target=map.kd[code];
        if(!target)unsupported.push(name(code));
        else if(map.sources.get(target)?.length>1)conflicts.add(target);
      }
    }
    for(const target of conflicts){
      const positions=names(map.sources.get(target).map(name));
      messages.push('На KD87A клавиши '+positions+' отправляют один и тот же код '+name(target)+'.');
    }
    if(conflicts.size)messages.push('Назначьте этим клавишам разные коды.');
    if(unsupported.length)messages.push('На KD87A не удалось распознать назначение для '+names(unsupported)+'.');
    if(map.numPending&&codes.some(c=>num.has(c)))messages.push('Центр управления ждёт данные NumPad.');
    return messages.length?'Правило приостановлено. '+messages.join(' ')+' Когда клавиши можно будет различить, правило возобновится автоматически.':'';
  }
  function selectKeys(title,initial,source,done,getMap){
    const dlg=node('dialog','mkp-dialog kle-picker'),head=node('div','mkp-heading');
    const content=node('div','mkp-content'),footer=node('div','mkp-actions');
    const bar=node('div','mkp-bar'),record=button('Ввод с клавиатуры',null,'mkp-record');
    const result=node('output','mkp-result'),note=node('div','mkp-note');
    const clear=button('Очистить',()=>set([])),close=button('×',()=>dlg.close(),'fn-modal-close','Закрыть');
    const accept=button('Выбрать',()=>{if(!accept.disabled)dlg.close('ok');},'active');
    const position=source==='position',diagramOnly=position&&state.num;
    const mediaKeys=new Map(),allowed=k=>!source||(position?isPosition:isInput)(k.code);
    let selection=[],extra=[],stopped=false;
    dlg.setAttribute('aria-label',title);head.append(node('strong','',title),close);
    if(!diagramOnly)bar.append(record);
    bar.append(result,clear);content.append(bar);
    footer.append(button('Отмена',()=>dlg.close()),accept);dlg.append(head,content,footer);
    function update(list,warning=''){
      selection=list.map(k=>k.code).concat(extra);
      for(const [code,btn] of mediaKeys){
        const on=selection.includes(code);
        btn.classList.toggle('active',on);btn.setAttribute('aria-pressed',String(on));
      }
      result.textContent=selection.length?label(selection):diagramOnly?
        'Выберите клавиши на схеме':'Выберите клавиши на схеме или нажмите сочетание';
      note.textContent=warning||(selection.length>32?'В сочетании может быть до 32 клавиш.':'');
      note.hidden=!note.textContent;accept.disabled=!selection.length||!note.hidden;
      clear.disabled=!selection.length&&note.hidden;
    }
    // Use the shared board and recorder. The standard board leaves the four
    // locations above Num Lock empty and only knows ordinary keyboard usages.
    const view=picker.mount(content,{mode:'lua',multiple:true,accept:allowed,onChange:update});
    const pad=content.querySelector('.remap-pad');
    for(const [i,[code,name,command]] of media.entries()){
      const b=button('',()=>set(selection.includes(code)?selection.filter(k=>k!==code):selection.concat(code)),
        'remap-key kle-media',name);
      b.innerHTML=fnCommandIcon(command);b.style.gridColumn=String(i+1);b.style.gridRow='1';
      b.dataset.code=code;mediaKeys.set(code,b);pad.append(b);
    }
    function set(codes){
      if(codes.some(c=>!keys.has(c)||!allowed(keys.get(c)))){
        extra=[];view.select([]);update([],'Эта клавиша недоступна на KD87A и NumPad.');return;
      }
      extra=codes.filter(c=>mediaKeys.has(c));view.select(codes.filter(c=>!mediaKeys.has(c)));
    }
    const listener=picker.capture(record,(codes,released)=>{
      if(released)return;
      const select=values=>picker.choose(record,values,()=>set(values));
      if(!position){select(codes);return;}
      // The Windows recorder reports a code, without the device that sent it.
      // A remapped NumPad can emit a KD code, too. Never guess its position.
      const map=getMap();
      const candidates=codes.map(c=>map.sources.get(c));
      if(state.num||codes.some(c=>num.has(c))||candidates.some(group=>group?.length!==1)){
        set([]);
        update([],'Не удалось однозначно определить клавиши. Выберите их на схеме.');
        return;
      }
      select(candidates.map(group=>group[0]));
    });
    note.setAttribute('role','status');content.append(note);
    content.append(node('div','mkp-hint',diagramOnly?
      'KD87A и NumPad могут отправлять одинаковые коды. Выберите клавиши на схеме, чтобы различать устройства. Можно сочетать клавиши обоих устройств.':position?
      'Выберите клавиши по их положению на KD87A или NumPad. Можно сочетать клавиши обоих устройств. Fn обрабатывает сама клавиатура.':source?
      'Можно сочетать клавиши KD87A и NumPad. Tab и Esc выбирайте на схеме. Клавишу Fn обрабатывает сама клавиатура.':
      'Клавиши нажимаются вместе и отпускаются в обратном порядке. Tab и Esc выбирайте на схеме.'));
    function destroy(){
      if(stopped)return;
      stopped=true;listener.stop();view.destroy();dlg.remove();
    }
    dlg.onclose=()=>{if(stopped)return;const value=dlg.returnValue==='ok'?selection:null;destroy();done(value);};
    set(initial);document.body.append(dlg);dlg.showModal();
    if(!diagramOnly)listener.begin();
    return {destroy};
  }
  function mount(host,{source='',draft,onChange,check,positions}={}){
    const restored=draft&&clone(draft);
    let {manual,rules}=restored||split(source??'');
    let editing=false,block='',baseline='',caret=restored?.caret||null,popup=null,disposed=false;
    let map=positionMap(positions);
    const notices=new Map();
    const root=node('div','kle'),tabs=node('div','kle-tabs');
    const builderTab=button('Конструктор',()=>show(false)),codeTab=button('Редактор Lua',()=>{
      if(show(true))editor.focus({preventScroll:true});
    });
    const builder=node('div','kle-builder'),list=node('div','kle-rules');
    const hint=node('div','kle-hint'),warning=node('div','kle-warning');
    const code=node('div','kle-code'),editor=node('textarea'),numbers=node('pre','kle-lines');
    const textBox=node('div','kle-text'),tools=node('div','kle-tools'),codeHint=node('div','kle-hint');
    tabs.append(builderTab,codeTab);warning.setAttribute('role','alert');
    builder.append(node('div','kle-hint','Новые правила привязаны к положению клавиш на KD87A и NumPad. Обычные действия клавиш сохраняются.'),
      list,button('+ Добавить правило',()=>pick('Клавиши для нового правила',[],'position',keys=>{
        add({keys,position:true,event:'press',steps:[]});
      }),'kle-add'),hint);
    editor.wrap='off';editor.spellcheck=false;editor.autocapitalize='off';editor.autocomplete='off';
    editor.setAttribute('aria-label','Текст сценария Lua');numbers.setAttribute('aria-hidden','true');
    editor.placeholder='Введите код Lua или вставьте пример из справки';
    const input=node('div','kle-input'),ink=node('pre','kle-ink');
    ink.setAttribute('aria-hidden','true');input.append(ink,editor);textBox.append(numbers,input);
    tools.append(button('Вставить клавиши',()=>pick('Клавиши для вставки',[],false,codes=>insert(chord(codes)))),
      node('span','kle-hint','Ctrl + Enter — проверить синтаксис'));
    code.append(tools,textBox,codeHint);root.append(tabs,builder,code,warning);host.append(root);
    function changed(){warning.textContent='';onChange?.();}
    function pick(title,initial,isSource,commit){
      if(disposed||popup)return;
      popup=selectKeys(title,initial,isSource,result=>{
        popup=null;
        if(result&&!disposed)commit(result);
      },()=>map);
    }
    function add(rule){
      rules.push(rule);refresh();
      list.lastElementChild.querySelector('.kle-pick-action').focus();
    }
    function refresh(){draw();changed();}
    function field(caption,input){
      const wrap=node('label','kle-field');wrap.append(node('span','',caption),input);return wrap;
    }
    function updatePositions(data){
      map=positionMap(data);
      // Replacing a card would discard focus, the current selection and IME input.
      for(const [rule,notice] of notices)notice.textContent=positionWarning(rule.keys,map);
    }
    function draw(){
      notices.clear();
      list.replaceChildren();
      hint.textContent=manual.trim()?'В профиле есть ручной код. Его обработчик выполняется перед правилами.':'';
      if(!rules.length){
        const sample=node('div','kle-sample'),info=node('div');
        info.append(node('strong','','F8 → Копировать'),node('div','kle-hint','При нажатии F8 Центр отправит Ctrl + C.'));
        sample.append(info,button('Использовать пример',()=>add({
          keys:['F8'],position:true,event:'press',steps:[{keys:['ControlLeft','KeyC']}]
        })));
        list.append(sample);
      }
      rules.forEach((r,i)=>{
        const card=node('div','kle-rule'),head=node('div','kle-head'),fields=node('div','kle-fields');
        const select=node('select','field'),sourceTitle=label(r.keys);
        for(const [value,title] of Object.entries(events))select.add(new Option(title,value));
        select.value=r.event;select.onchange=()=>{r.event=select.value;changed();};
        const trigger=button(sourceTitle,()=>pick('Клавиши для правила',r.keys,byPosition(r)?'position':true,keys=>{
          r.keys=keys;refresh();
        }),'kle-chord','Изменить клавиши · '+sourceTitle);
        const device=r.keys.every(k=>num.has(k))?'NumPad':r.keys.every(k=>kd.has(k))?'KD87A':'KD87A + NumPad';
        head.append(node('strong','','Правило '+(i+1)+' · '+device),
          button('Удалить',()=>{rules.splice(i,1);refresh();},'kle-remove','Удалить правило '+(i+1)));
        fields.append(field(byPosition(r)?'Клавиша или сочетание':'Клавиша или сочетание в Windows',trigger),field('Событие',select));
        card.append(head,fields);list.append(card);
        if(byPosition(r)){
          const notice=node('div','kle-warning kle-position',positionWarning(r.keys,map));
          notice.setAttribute('role','status');notices.set(r,notice);card.append(notice);
        }
        if(r.keys.length>1)card.append(node('div','kle-hint',
          'Сочетание срабатывает при нажатии последней или отпускании первой клавиши. Держите только выбранные клавиши.'));
        if(r.keys.some(k=>/^(Control|Shift|Alt|Meta)/.test(k)))card.append(node('div','kle-hint',
          'Удерживаемые Ctrl, Shift, Alt и Win также действуют на отправленные клавиши.'));
        async function chooseApp(step){
          const app=await window.medvedLuaApps.pick(step?.app,card);
          if(!app||disposed||!card.isConnected||!window.medvedLuaApps.valid(app))return;
          if(step)step.app=app;else r.steps.push({app});
          refresh();
        }
        const sequence=node('div','kle-sequence');
        r.steps.forEach((step,index)=>{
          const row=node('div','kle-step');
          row.append(node('span','kle-index',String(index+1)));
          if(step.app){
            const app=button(step.app.name,()=>chooseApp(step),'kle-chord','Изменить программу · '+step.app.name);
            app.title=step.app.path;row.append(node('span','kle-kind','Запустить программу'),app);
          }else if(step.keys){
            const title=label(step.keys);
            row.append(node('span','kle-kind','Нажать и отпустить'),
              button(title,()=>pick('Клавиши для действия',step.keys,false,keys=>{step.keys=keys;refresh();}),
                'kle-chord','Изменить действие · '+title));
          }else{
            const delay=node('input','field'),ms=node('label','kle-delay');
            delay.type='number';delay.min='0';delay.max='1000';delay.step='1';delay.value=step.ms??'';
            delay.setAttribute('aria-label','Пауза в миллисекундах, от 0 до 1000');
            delay.oninput=()=>{step.ms=Number.isFinite(delay.valueAsNumber)?delay.valueAsNumber:null;changed();};
            ms.append(delay,node('span','','мс'));row.append(node('span','kle-kind','Пауза'),ms);
          }
          const controls=node('div','kle-controls');
          for(const direction of [-1,1]){
            const to=index+direction;
            const move=button(direction<0?'↑':'↓',()=>{
              [r.steps[to],r.steps[index]]=[step,r.steps[to]];refresh();
            },'kle-icon',direction<0?'Переместить выше':'Переместить ниже');
            move.disabled=to<0||to>=r.steps.length;controls.append(move);
          }
          controls.append(button('×',()=>{r.steps.splice(index,1);refresh();},'kle-icon kle-remove','Удалить действие '+(index+1)));
          row.append(controls);sequence.append(row);
        });
        const actions=node('div','kle-controls');
        actions.append(button('+ Клавиши',()=>pick('Клавиши для действия',[],false,keys=>{
          r.steps.push({keys});refresh();
        }),'kle-pick-action'),button('+ Запустить программу',()=>chooseApp(),'kle-pick-action'),
          button('+ Пауза',()=>{r.steps.push({ms:100});refresh();}));
        card.append(sequence,actions);
        if(!r.steps.some(s=>s.keys||s.app))card.append(node('div','kle-hint','Добавьте клавиши или программу.'));
        if(r.steps.some(s=>'ms' in s))card.append(node('div','kle-hint',
          'Одна пауза — от 0 до 1000 мс. На все действия по событию отводится 1800 мс.'));
      });
    }
    function current(){
      if(!editing||editor.value===baseline)return {manual,rules};
      const before=block?prefix(editor.value,block):null;
      return before===null?{manual:editor.value,rules:[]}:{manual:before,rules};
    }
    function position(){
      return {start:editor.selectionStart,end:editor.selectionEnd,top:editor.scrollTop,left:editor.scrollLeft};
    }
    const syncScroll=createLuaScrollSync(editor,ink,numbers);
    function paint(){
      paintLuaSource(editor.value,ink,numbers);syncScroll();
      codeHint.textContent=!block?'Сценарий выполняется в Центре управления для активного профиля.':
        prefix(editor.value,block)===null?
          'Блок правил изменён. Он станет ручным кодом. Чтобы оставить его в конструкторе, отмените правку клавишами Ctrl + Z.':
          'Добавляйте код выше блока правил. При изменении самого блока его правила перейдут в ручной код.';
    }
    function show(toCode,restore=null){
      if(toCode){
        if(!editing){
          try{validate(rules);}catch(e){warning.textContent=e.message;return false;}
          block=generated(rules);
          const text=compose(manual,rules,false);
          if(editor.value!==text)editor.value=text;
          baseline=editor.value;
          if(restore!=null&&restore!==baseline)editor.value=restore;
        }
      }else{
        if(editing){caret=position();({manual,rules}=current());}
        draw();
      }
      const entering=toCode&&!editing;
      editing=toCode;code.hidden=!toCode;builder.hidden=toCode;warning.textContent='';
      codeTab.setAttribute('aria-pressed',String(toCode));builderTab.setAttribute('aria-pressed',String(!toCode));
      if(entering){
        editor.setSelectionRange(caret?.start??manual.length,caret?.end??manual.length);
        editor.scrollTop=caret?.top||0;editor.scrollLeft=caret?.left||0;paint();
      }
      return true;
    }
    function getSource(){
      const value=current();validate(value.rules);
      const text=compose(value.manual,value.rules);
      if(text.includes('\0')||new TextEncoder().encode(text).length>256*1024)
        throw Error('Сценарий Lua должен быть текстом без нулевых символов, размером до 256 КБ.');
      return text;
    }
    function getDraft(){
      return clone({manual,rules,editing,text:editing?editor.value:null,caret:editing?position():caret});
    }
    function insert(text){
      if(disposed||!text||!show(true))return false;
      const value=current(),at=Math.min(editor.selectionEnd,value.manual.length);
      let before=value.manual.slice(0,at),after=value.manual.slice(at);
      const header=/^([ \t]*)function\s+OnEvent\s*\(/m;
      // A key condition from the guide already names its event and its physical
      // key. Inserting it inside the default F8 example would make it unreachable.
      if(/^\s*if\s+event\b/.test(text))
        text='function OnEvent(event, arg, family)\n  '+text.replace(/\n/g,'\n  ')+'\nend';
      if(!header.test(text)&&value.manual.trim()&&(!before.trim()||!after.trim())){
        // No insertion point inside the existing code. Keep commands out of the
        // module initializer, where input actions are unavailable.
        text='function OnEvent(event, arg, family)\n  if event == "KEY_PRESSED" and family == "KD" and arg == "F8" then\n    '+
          text.replace(/\n/g,'\n    ')+'\n  end\nend';
      }
      if(header.test(text)){
        // A complete example can have its own locals and early returns. Chain
        // handlers rather than letting the last global declaration win.
        before=value.manual;after='';
        if(/\bOnEvent\b/.test(before)){
          const extra=text.replace(header,'$1local function added(');
          text='do\n  local previous = OnEvent\n  '+extra.replace(/\n/g,'\n  ')+
            '\n  OnEvent = function(...)\n    if previous then previous(...) end\n    added(...)\n  end\nend';
        }
      }else if(!value.manual.trim()){
        before='function OnEvent(event, arg, family)\n  if event == "KEY_PRESSED" and family == "KD" and arg == "F8" then\n    ';
        after='\n  end\nend';
      }
      const line=before.slice(before.lastIndexOf('\n')+1),indent=line.match(/^[ \t]*/)[0];
      if(/\S/.test(line))before+='\n'+indent;
      if(/\S/.test(after.split('\n',1)[0]))after='\n'+indent+after;
      const part=text.replace(/\n/g,'\n'+indent),end=before.length+part.length;
      manual=before+part+after;rules=value.rules;caret={start:end,end};
      editing=false;show(true);editor.focus({preventScroll:true});changed();
      editor.scrollTop=Math.max(0,(before+part).split('\n').length*20-editor.clientHeight/2);
      return true;
    }
    editor.oninput=()=>{paint();changed();};
    editor.onscroll=syncScroll;
    editor.onkeydown=e=>{
      if(e.key==='Tab'&&!e.shiftKey&&!e.ctrlKey&&!e.altKey){
        e.preventDefault();editor.setRangeText('  ',editor.selectionStart,editor.selectionEnd,'end');paint();changed();
      }
    };
    root.onkeydown=e=>{
      if(e.ctrlKey&&e.key==='Enter'){e.preventDefault();e.stopPropagation();check?.();}
    };
    show(restored?.editing??(!!manual.trim()&&!rules.length),restored?.text??null);
    return {getSource,getDraft,insert,updatePositions,destroy(){
      disposed=true;popup?.destroy();popup=null;root.remove();
    }};
  }
  return Object.freeze({mount});
})();
