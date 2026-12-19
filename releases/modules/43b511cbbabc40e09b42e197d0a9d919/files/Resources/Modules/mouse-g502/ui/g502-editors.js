const medvedG502Editors=(()=>{
  'use strict';
  const el=createG502Element;
  function select(ids,value,names){
    const input=el('select',null,'field');
    ids.forEach((v,i)=>input.add(new Option(names?names[i]:String(v),String(v))));
    input.value=String(value);return input;
  }
  function row(box,title,input){
    const label=el('label',null,'setting');label.append(el('span',title),input);box.append(label);
  }
  function button(text,run){
    const b=el('button',text,'btn');b.type='button';b.onclick=run;return b;
  }
  function slotName(config,id){
    const name=config?.names?.[id-1];
    return name?'Слот '+id+' · '+name:'Слот '+id;
  }
  function memory(box,mouse,pending,send){
    box.hidden=!mouse;
    if(!mouse){box.replaceChildren();delete box.dataset.identity;return;}
    const b=mouse.bindings,library=mouse.apps?.software,aliases=mouse.apps?.config?.names||[];
    const profiles=library?.profiles||[],groups=library?.groups||[];
    box.inert=!!pending;
    const identity=JSON.stringify([mouse.deviceKey,b?.slot,b?.revision,b?.activeProfile,b?.enabledSlots,b?.slotNames,b?.writable,b?.canRename,aliases,
      groups.map(g=>[g.id,g.name]),profiles.map(p=>[p.id,p.groupId,p.name,p.hardwareSlot])]);
    if(box.dataset.identity===identity)return;
    box.dataset.identity=identity;
    box.replaceChildren(el('h3','Профили в памяти мыши'));
    if(!b?.slots?.length || b.capabilitiesOnly){
      box.append(el('p',b?.message||'Не удалось прочитать слоты мыши.'));return;
    }
    const selected=b.slot,enabled=b.enabledSlots||[],isEnabled=enabled.includes(selected);
    const nameOf=id=>(!b.canRename && aliases[id-1])||b.slotNames?.[id-1]||aliases[id-1]||('Профиль '+id);
    const run=(action,data={})=>send(action,{deviceKey:mouse.deviceKey,slot:selected,revision:b.revision,...data});
    const grid=el('div',null,'g502-slots-grid'),list=el('div',null,'g502-slot-list');
    list.setAttribute('role','group');list.setAttribute('aria-label','Слоты мыши');
    for(const id of b.slots){
      const item=button('',()=>{if(id!==selected)run('bindingsRead',{slot:id});});
      item.classList.add('g502-slot-choice');item.setAttribute('aria-pressed',String(id===selected));
      item.append(el('small','Слот '+id),el('strong',nameOf(id)));
      const state=id===b.activeProfile?'Активен':enabled.includes(id)?'Включён':'Отключён';
      item.append(el('small',state));list.append(item);
    }
    const detail=el('div',null,'g502-slot-detail'),tools=el('div',null,'g502-editor-actions');
    detail.append(el('h4','Слот '+selected+' · '+nameOf(selected)),tools);
    const activate=button('Сделать активным',()=>run('bindingsSelect'));
    activate.disabled=!isEnabled || selected===b.activeProfile;
    const toggle=button(isEnabled?'Отключить слот':'Включить слот',()=>run('bindingsEnable',{value:isEnabled?0:1}));
    toggle.disabled=!b.writable || isEnabled&&(selected===b.activeProfile||enabled.length<=1);
    tools.append(activate,toggle);
    {
      const form=el('form'),input=el('input',null,'field'),save=el('button','Сохранить имя','btn');
      input.value=nameOf(selected);input.maxLength=b.canRename?24:48;input.required=true;
      input.setAttribute('aria-label','Название слота '+selected);save.type='submit';save.disabled=true;
      input.oninput=()=>{save.disabled=!input.value.trim()||input.value.trim()===nameOf(selected);};
      form.onsubmit=e=>{e.preventDefault();if(!save.disabled)run(b.canRename?'bindingsRename':'appsRename',{name:input.value.trim()});};
      const edit=el('details');edit.append(el('summary',b.canRename?'Переименовать':'Переименовать в Центре'),form);form.append(input,save);detail.append(edit);
    }
    const selectProfile=el('select',null,'field');
    selectProfile.add(new Option('Выберите профиль приложения',''));
    for(const group of groups){
      const opt=el('optgroup');opt.label=group.name;
      for(const profile of profiles.filter(p=>p.groupId===group.id && p.hardwareSlot==null))
        opt.append(new Option(profile.name,profile.id));
      if(opt.children.length)selectProfile.append(opt);
    }
    selectProfile.setAttribute('aria-label','Профиль приложения для записи в слот '+selected);
    const replace=button('Записать в слот',()=>{
      const id=selectProfile.value,option=selectProfile.selectedOptions[0];
      if(!id||!option)return;
      const dialog=el('dialog',null,'g502-slot-confirm'),caption=el('h3','Заменить настройки слота '+selected+'?');
      dialog.setAttribute('aria-label',caption.textContent);
      const targetName=el('input',null,'field');targetName.maxLength=24;targetName.required=true;
      targetName.value=option.text.length<=24?option.text:nameOf(selected);
      const label=el('label','Название в памяти мыши');label.append(targetName);
      const accept=button('Записать',()=>{
        const name=targetName.value.trim();
        if(b.canRename && (!name||name.length>24)){targetName.focus();return;}
        dialog.close();run('bindingsImportProfile',{profileId:id,...(b.canRename?{slotName:name}:{}),confirmed:true});
      });
      const cancel=button('Отмена',()=>dialog.close());
      const footer=el('div',null,'g502-editor-actions');
      footer.append(cancel,accept);dialog.append(caption,el('p',option.parentElement.label+' / '+option.text+' → '+nameOf(selected)));
      if(b.canRename)dialog.append(label);
      dialog.append(footer);
      dialog.onclose=()=>dialog.remove();detail.append(dialog);dialog.showModal();cancel.focus();
    });
    replace.disabled=true;selectProfile.disabled=!b.writable || selectProfile.options.length<2;
    selectProfile.onchange=()=>{replace.disabled=!selectProfile.value;};
    const transfer=el('div',null,'g502-editor-actions');transfer.append(selectProfile,replace);
    detail.append(transfer);grid.append(list,detail);box.append(grid);
  }
  // The host supplies the selection even when no receiver is currently connected.
  // Only a missing file (null) authorizes a one-time read of the legacy browser keys.
  const dpiEditChoices=new Map(Object.entries(window.__nativeDpiEditor||{}));
  let dpiStorageReady=window.__nativeDpiEditor!=null;
  function persistDpiChoices(choices,importing=false){
    window.chrome?.webview?.postMessage({command:'dpiEditorSelection',choices,importing});
  }
  if(window.__nativeDpiEditor===null){
    try{
      for(const key of Object.keys(localStorage)){
        if(!key.startsWith('g502.dpiEditor.'))continue;
        const value=Number(localStorage.getItem(key));
        if(Number.isInteger(value)&&value>0&&value<=65535)dpiEditChoices.set(key,value);
      }
      persistDpiChoices(Object.fromEntries(dpiEditChoices),true);
      dpiStorageReady=true;
    }catch(error){window.__recordUiError?.(error);}
  }
  function dpi(box,mouse,pending,send){
    const software=mouse.onboardMode===false?mouse.apps?.softwareEditing:null;
    const profileId=software?.id;
    const modelDpi=mouse.dpi;
    if(software){
      const current=software.dpi??modelDpi;
      const source=mouse.bindings;
      const stages=software.dpiStages??(source?.dpiStages?.some(Boolean)?source.dpiStages:null);
      const initial=stages||[current||mouse.dpiValues?.[0]||0,0,0,0,0];
      const primary=software.dpiStages?software.primaryDpi:source?.primaryDpi;
      const shift=software.dpiStages?software.shiftDpi:source?.shiftDpi;
      const dpiShiftEnabled=software.dpiShiftEnabled!==false;
      mouse={...mouse,bindings:{writable:true,canReset:!!source && !source.capabilitiesOnly,dpiStages:initial,
        primaryDpi:primary??0,shiftDpi:shift??0,dpiShiftEnabled,revision:JSON.stringify([initial,primary,shift,dpiShiftEnabled])}};
    }
    let profile=mouse.bindings;
    box.hidden=!mouse.connected||!profile||(!software && mouse.onboardMode!==true);
    box.inert=!!pending;
    if(box.hidden || profile.capabilitiesOnly){
      delete box.dataset.identity;delete box.dpiSession;delete box.showLiveDpi;
      box.dpiObserver?.disconnect();
      if(!box.hidden)box.replaceChildren(el('p',profile.message));
      return;
    }
    const identity=JSON.stringify([mouse.deviceKey,profileId,software?.name,profile.slot,profile.writable,profile.canReset,profile.slotNames,mouse.apps?.config?.names,mouse.dpiValues]);
    if(box.dataset.identity===identity){box.dpiSession(mouse,pending);return;}
    box.dataset.identity=identity;
    box.replaceChildren();
    const values=[...new Set(mouse.dpiValues||[])].filter(v=>v>0).sort((a,b)=>a-b);
    const allowed=new Set(values);
    const first=values[0],last=values[values.length-1];
    const canEdit=profile.writable && values.length>0;
    const points=profile.dpiStages.filter(Boolean).map(v=>({v}));
    const showSegments=/\bG502\b/i.test(mouse.model||'') && !/\bG502\s*X\b/i.test(mouse.model||'');
    const segmentNames=['нижний','нижний и средний','все три','средний и верхний','верхний'];
    // A unit's profile key survives re-enumeration on a different USB path.
    // This preference belongs to the editor and never requests a sensor write.
    const choiceKey='g502.dpiEditor.'+JSON.stringify([mouse.profileKey||mouse.deviceKey,software?'software':'slot',profileId??profile.slot]);
    let remembered=dpiEditChoices.get(choiceKey);
    let main=points[profile.primaryDpi],shift=points[profile.shiftDpi];
    let chosen=points.find(p=>p.v===remembered)||main||points[0],drag=null,live=mouse.dpi;
    function rememberChoice(){
      if(!chosen || chosen.v===remembered)return;
      remembered=chosen.v;dpiEditChoices.set(choiceKey,remembered);
      if(dpiStorageReady)try{persistDpiChoices({[choiceKey]:remembered});}catch(error){window.__recordUiError?.(error);}
    }
    const actions=software?{bindingsDpi:'appsSoftwareDpi',bindingsDpiReset:'appsSoftwareDpiReset',bindingsRead:'read'}:{};
    const action=(a,f={})=>send(actions[a]||a,{deviceKey:mouse.deviceKey,slot:profile.slot,revision:profile.revision,profileId,...f});
    const header=el('div',null,'g502-dpi-header');
    header.append(el('h3',software?'Ступени DPI · '+software.name:'Ступени DPI'));
    const slotIds=profile.slots||[];
    const slots=select(slotIds,profile.slot,slotIds.map(id=>profile.slotNames?.[id-1]?'Слот '+id+' · '+profile.slotNames[id-1]:slotName(mouse.apps?.config,id)));
    slots.setAttribute('aria-label','Профиль чувствительности');
    slots.onchange=()=>action('bindingsRead',{slot:Number(slots.value)});
    if(!software)header.append(slots);box.append(header);
    const track=el('div',null,'g502-dpi-track');
    track.setAttribute('role','group');track.setAttribute('aria-label','Шкала чувствительности DPI');
    const rail=el('div',null,'g502-dpi-rail');track.append(rail);
    const indicator=el('span',null,'g502-live-dpi');indicator.setAttribute('aria-hidden','true');rail.append(indicator);
    const axis=el('div',null,'g502-dpi-axis'),lo=el('span',first||'—'),hi=el('span',last||'—');
    axis.append(lo,hi);box.append(track,axis);
    // A logarithmic scale leaves room to edit the densely spaced low-DPI values.
    const pos=v=>first<last?Math.max(0,Math.min(1,Math.log(v/first)/Math.log(last/first))):0.5;
    function snap(v,point){
      if(!Number.isFinite(v) || !values.length)return null;
      const stepLo=values[1]-first||1,stepHi=last-values[values.length-2]||1;
      if(v<first-stepLo/2 || v>=last+stepHi/2)return null;
      let low=0,high=values.length-1;
      while(low<high){const i=Math.floor((low+high)/2);if(values[i]<v)low=i+1;else high=i;}
      const index=low>0 && v-values[low-1]<values[low]-v?low-1:low;
      const occupied=new Set(points.filter(p=>p!==point).map(p=>p.v));
      const target=values[index];
      if(!occupied.has(target))return target;
      let left=index-1,right=index+1;
      while(left>=0 && occupied.has(values[left]))left--;
      while(right<values.length && occupied.has(values[right]))right++;
      if(left<0)return values[right]??null;
      if(right>=values.length || target-values[left]<=values[right]-target)return values[left];
      return values[right];
    }
    function near(x,point){
      const bounds=rail.getBoundingClientRect();
      const f=Math.max(0,Math.min(1,(x-bounds.left)/Math.max(1,bounds.width)));
      return snap(first*Math.pow(last/first,f),point);
    }
    const hint=el('p',null,'g502-dpi-hint');hint.setAttribute('role','status');
    const bar=el('div',null,'g502-editor-actions');
    const shiftBtn=button('Назначить ступень DPI Shift',()=>{shift=chosen;refresh();saveStages();});
    const shiftToggle=software?button('DPI Shift',()=>enqueue('appsSoftwareDpiShift',{enabled:!profile.dpiShiftEnabled})):null;
    if(shiftToggle)shiftToggle.title='Включить или отключить DPI Shift для всех ступеней профиля';
    const liveBtn=button('Применить DPI',commitExact);
    const removeBtn=button('Удалить ступень',()=>remove(chosen));
    const exact=el('input',null,'field');exact.type='number';exact.inputMode='numeric';
    exact.min=first||1;exact.max=last||65535;exact.step='1';exact.setAttribute('aria-label','Точное значение выбранной ступени DPI');
    const exactLabel=el('label','Выбранная ступень, DPI','g502-dpi-exact');exactLabel.append(exact);
    bar.append(exactLabel,liveBtn);
    if(shiftToggle)bar.append(shiftToggle);
    bar.append(shiftBtn,removeBtn);box.append(hint,bar);
    const footer=el('div',null,'g502-editor-actions');
    const reset=button('Сбросить',()=>{
      clearTimeout(timer);timer=0;queue=[];retryNeeded=null;retry.hidden=true;
      enqueue('bindingsDpiReset',{});
    });
    reset.title='Восстановить заводские ступени чувствительности, основную ступень и DPI Shift';
    const state=el('span');state.setAttribute('role','status');
    let flight=null,retryNeeded=null,queue=[],timer=0,keysChanged=false,keyStart;
    const retry=button('Повторить',()=>{
      if(!retryNeeded)return;
      const desired=retryNeeded;retryNeeded=null;retry.hidden=true;
      // Re-read the slot before retrying against an old revision.
      queue.unshift(desired);start({kind:'bindingsRead',fields:{}});
    });
    retry.hidden=true;
    footer.append(reset,state,retry);box.append(footer);
    function stages(){const result=points.map(p=>p.v);while(result.length<5)result.push(0);return result;}
    function draft(){return {dpiStages:stages(),primaryDpi:points.indexOf(main),shiftDpi:points.indexOf(shift)};}
    function matches(fields,read){return !!read?.dpiStages && fields.primaryDpi===read.primaryDpi && fields.shiftDpi===read.shiftDpi &&
      fields.dpiStages.length===read.dpiStages.length && fields.dpiStages.every((v,i)=>v===read.dpiStages[i]);}
    function controlsSensor(){return !!software || profile.slot===profile.activeProfile;}
    function stagesConfirmed(fields,device,sensor,checkSensor){
      const saved=software?device.apps?.softwareEditing:profile;
      if(software && saved?.id!==profileId || !matches(fields,saved))return false;
      if(fields.applyPrimary){
        const target=fields.dpiStages[fields.primaryDpi];
        return (!software || saved.dpi===target) && (!checkSensor || sensor===target);
      }
      if(!fields.previousStage)return true;
      const active=software?(device.apps.selectedDpiId??device.apps.activeDpiId)===profileId:checkSensor;
      return (!software || saved.dpi!==fields.previousStage) && (!active || sensor!==fields.previousStage);
    }
    function start(command){
      command.checkSensor=controlsSensor();
      flight=command;state.textContent=command.kind==='bindingsRead'?'Читаем настройки…':
        command.kind==='appsSoftwareDpiShift'?'Сохраняем DPI Shift…':'Сохраняем ступени…';
      updateShiftToggle();
      slots.disabled=true;action(command.kind,command.fields);
    }
    function pump(){
      if(pending||flight||timer||retryNeeded||!box.isConnected||box.hidden||box.dpiSession!==reconcile)return;
      while(queue.length){
        const command=queue.shift();
        if(command.kind==='bindingsDpi' && stagesConfirmed(command.fields,mouse,live,controlsSensor()))continue;
        start(command);return;
      }
      slots.disabled=false;
      updateShiftToggle();
    }
    function enqueue(kind,fields,delay=0){
      if(retryNeeded){
        retryNeeded=null;retry.hidden=true;queue=[];
      }
      const previous=queue[queue.length-1];
      if(previous?.kind===kind){
        if(fields.previousStage && previous.fields.replacementStage===fields.previousStage){
          fields.previousStage=previous.fields.previousStage;queue.pop();
        }else if(!previous.fields.previousStage && !previous.fields.applyPrimary)queue.pop();
      }
      queue.push({kind,fields});slots.disabled=true;
      updateShiftToggle();
      clearTimeout(timer);timer=0;
      if(delay)timer=setTimeout(()=>{timer=0;pump();},delay);else pump();
    }
    function saveStages(delay=0,applyPrimary=false,oldValue,newValue){
      rememberChoice();
      if(canEdit && main && shift && points.every(p=>allowed.has(p.v))){
        const fields=draft();
        if(applyPrimary)fields.applyPrimary=true;
        if(oldValue && newValue && oldValue!==newValue){
          fields.previousStage=oldValue;fields.replacementStage=newValue;
        }
        enqueue('bindingsDpi',fields,delay);
      }
    }
    function activate(p,oldValue,delay=0){
      if(!canEdit)return;
      chosen=main=p;refresh();saveStages(delay,true,oldValue,p.v);
    }
    function setValue(p,v){
      if(!allowed.has(v))return false;
      if(points.some(other=>other!==p && other.v===v))return false;
      p.v=v;points.sort((a,b)=>a.v-b.v);return true;
    }
    function keyboardTarget(point,current,direction,fine){
      const target=current+direction*(fine?10:50);
      if(!Number.isFinite(current)){state.textContent='Введите исходное значение DPI.';return null;}
      if(target<first||target>last){state.textContent='Диапазон сенсора · '+first+'–'+last+' DPI.';return null;}
      if(!allowed.has(target)){
        const above=values.findIndex(v=>v>target);
        state.textContent='Сенсор не поддерживает '+target+' DPI. Ближайшие значения · '+values[above-1]+' и '+values[above]+' DPI.';
        return null;
      }
      if(points.some(p=>p!==point && p.v===target)){state.textContent='Ступень '+target+' DPI уже есть.';return null;}
      state.textContent='';
      return target;
    }
    function commitExact(){
      if(!chosen)return false;
      const v=snap(exact.valueAsNumber,chosen);
      const old=chosen.v,changed=v!==old;
      if(changed && !setValue(chosen,v)){
        exact.setCustomValidity('Введите значение в диапазоне чувствительности мыши.');exact.reportValidity();return false;
      }
      exact.setCustomValidity('');activate(chosen,old);return true;
    }
    exact.oninput=()=>{exact.setCustomValidity('');validity();};
    function cancelExact(){exact.value=chosen?.v??'';exact.setCustomValidity('');validity();}
    exact.onblur=e=>{if(e.relatedTarget!==liveBtn)cancelExact();};
    liveBtn.onblur=cancelExact;
    exact.onkeydown=e=>{
      if(e.key==='Enter'){e.preventDefault();commitExact();return;}
      if(e.key==='Escape'){e.preventDefault();cancelExact();return;}
      if(e.ctrlKey||e.altKey||e.metaKey||!['ArrowUp','ArrowDown'].includes(e.key))return;
      e.preventDefault();
      const target=keyboardTarget(chosen,exact.valueAsNumber,e.key==='ArrowUp'?1:-1,e.shiftKey);
      if(target!==null){exact.value=target;exact.setCustomValidity('');validity();}
    };
    function remove(p,old=p?.v){
      if(!canEdit||p===shift||points.length<2||!points.includes(p))return;
      const i=points.indexOf(p);points.splice(i,1);
      chosen=points[Math.max(0,i-1)];
      if(main===p)main=chosen;
      p.marker.remove();refresh();chosen.marker.focus();saveStages(0,false,old,chosen.v);
    }
    function add(x){
      if(!canEdit||points.length>=5)return;
      const v=near(x);if(v==null)return;
      const p={v};points.push(p);setValue(p,v);if(!shift)shift=p;if(!main)main=p;
      chosen=p;createMarker(p);refresh();saveStages();p.marker.focus();
    }
    track.onclick=e=>{if(!e.target.closest('button'))add(e.clientX);};
    function createMarker(p){
      const handle=el('button',null,'g502-dpi-point');handle.type='button';handle.setAttribute('role','slider');
      handle.setAttribute('aria-valuemin',first||1);handle.setAttribute('aria-valuemax',last||65535);
      if(canEdit)handle.setAttribute('aria-keyshortcuts','Enter Space');
      const number=el('span',null,'g502-dpi-number');handle.append(number);rail.append(handle);p.marker=handle;p.number=number;
      let pointerDragged=false,previousClickDragged=false,blockDoubleClick=false;
      handle.onpointerdown=e=>{
        if(!canEdit||!e.isPrimary||e.button!==0)return;
        pointerDragged=false;
        chosen=p;rememberChoice();drag={p,id:e.pointerId,x:e.clientX,y:e.clientY,old:p.v,moved:false};refresh();
        handle.setPointerCapture(e.pointerId);
      };
      handle.onpointermove=e=>{
        if(!drag||drag.p!==p||drag.id!==e.pointerId)return;
        if(!drag.moved && Math.hypot(e.clientX-drag.x,e.clientY-drag.y)<4)return;
        drag.moved=true;
        const outside=outsideTrack(e);handle.classList.toggle('remove',outside && p!==shift && points.length>1);
        if(!outside && setValue(p,near(e.clientX,p)))refresh();
      };
      function outsideTrack(e){
        const r=track.getBoundingClientRect();
        return e.clientY<r.top-8||e.clientY>r.bottom+8||e.clientX<r.left-14||e.clientX>r.right+14;
      }
      handle.onpointerup=e=>{
        if(!drag||drag.id!==e.pointerId)return;
        const moved=drag.moved,old=drag.old;drag=null;handle.classList.remove('remove');
        pointerDragged=moved;
        if(moved && outsideTrack(e)){
          if(p===shift || points.length<2){setValue(p,old);refresh();}else remove(p,old);
          return;
        }
        if(moved&&p.v!==old)saveStages(0,false,old,p.v);
      };
      handle.onlostpointercapture=()=>{if(drag?.p===p){setValue(p,drag.old);drag=null;handle.classList.remove('remove');refresh();}};
      handle.onkeydown=e=>{
        if(!canEdit)return;
        chosen=p;rememberChoice();
        if(e.key==='Delete'||e.key==='Backspace'){e.preventDefault();remove(p);return;}
        if(e.key==='Enter'||e.key===' '){e.preventDefault();activate(p);exact.focus();exact.select();return;}
        const dir=({ArrowLeft:-1,ArrowDown:-1,ArrowRight:1,ArrowUp:1})[e.key];
        if(!dir||e.ctrlKey||e.altKey||e.metaKey)return;
        e.preventDefault();
        const target=keyboardTarget(p,p.v,dir,e.shiftKey);
        if(target===null)return;
        if(!keysChanged)keyStart=p.v;
        setValue(p,target);keysChanged=true;refresh();
      };
      function finishKeys(delay){if(keysChanged){keysChanged=false;saveStages(delay,false,keyStart,p.v);}}
      handle.onkeyup=e=>{if(e.key.startsWith('Arrow'))finishKeys(180);};
      handle.onblur=()=>finishKeys(0);
      handle.onfocus=()=>{chosen=p;rememberChoice();refresh();};
      handle.onclick=e=>{
        e.stopPropagation();
        if(!canEdit)return;
        if(e.detail===0){activate(p);return;}
        blockDoubleClick=pointerDragged||(e.detail>1&&previousClickDragged);
        previousClickDragged=pointerDragged;
        if(pointerDragged)return;
        chosen=p;rememberChoice();refresh();exact.focus();exact.select();
      };
      handle.ondblclick=e=>{
        e.stopPropagation();
        if(!blockDoubleClick)activate(p);
      };
    }
    function validity(){
      const v=snap(exact.valueAsNumber,chosen);
      const checkSensor=controlsSensor();
      liveBtn.textContent=checkSensor?'Применить DPI':'Сохранить в слоте';
      liveBtn.disabled=!canEdit || checkSensor && !mouse.canSetDpi || !chosen || v==null ||
        v===chosen.v && chosen===main && stagesConfirmed({...draft(),applyPrimary:true},mouse,live,checkSensor);
    }
    function updateHandles(){
      indicator.hidden=!(live>0 && first>0);
      if(!indicator.hidden){indicator.style.left=(pos(live)*100)+'%';indicator.title='Сейчас · '+live+' DPI';}
      // Use separate label lanes when two nearby values would cover each other.
      const lastEnd=[],width=rail.clientWidth||480;
      let lanes=1;
      for(const p of [...points].sort((a,b)=>a.v-b.v)){
        const location=pos(p.v)*width,half=String(p.v).length*4+7;
        let lane=0;while(lastEnd[lane]!=null && location-half<=lastEnd[lane]+4)lane++;
        lastEnd[lane]=location+half;lanes=Math.max(lanes,lane+1);
        const h=p.marker;
        h.style.left=(pos(p.v)*100)+'%';h.style.setProperty('--lane',lane);h.classList.toggle('chosen',p===chosen);
        h.classList.toggle('primary',p===main);h.classList.toggle('shift',p===shift && profile.dpiShiftEnabled!==false);h.classList.toggle('live',p.v===live);
        const flags=[p===main?'основная':'',p===shift?'DPI Shift':'',p.v===live?'текущая':''].filter(Boolean).join(', ');
        const step=points.indexOf(p);
        h.title=p.v+' DPI'+(flags?' · '+flags:'')+(showSegments?' · Индикаторы: '+segmentNames[step]:'');h.setAttribute('aria-label','Ступень '+p.v+' DPI');
        h.setAttribute('aria-valuenow',p.v);h.setAttribute('aria-valuetext',h.title);p.number.textContent=p.v;
      }
      track.style.setProperty('--lanes',lanes);
    }
    function refresh(){
      updateHandles();exact.value=chosen?.v??'';exact.setCustomValidity('');exact.disabled=!canEdit;
      shiftBtn.disabled=!canEdit||!chosen;
      shiftBtn.setAttribute('aria-pressed',String(shift===chosen));
      removeBtn.disabled=!canEdit||points.length<=1||chosen===shift;
      showRoles();validity();
    }
    function updateShiftToggle(){
      if(!shiftToggle)return;
      shiftToggle.disabled=!canEdit||!!pending||!!flight||queue.length>0;
      shiftToggle.setAttribute('aria-pressed',String(profile.dpiShiftEnabled));
    }
    function showRoles(){
      const shiftText=profile.dpiShiftEnabled===false?'DPI Shift выключен':shift?'DPI Shift · '+shift.v:'';
      hint.textContent=[main?'Основная · '+main.v:'',shiftText,live?'Сейчас · '+live:''].filter(Boolean).join('     /     ');
    }
    function reconcile(next,operation){
      pending=operation;mouse=next;
      box.inert=!!operation && !flight;
      if(operation){updateShiftToggle();return;}
      const old=profile;profile=next.bindings;live=next.dpi;
      const done=flight;flight=null;
      const failed=done && (next.operationError || next.error ||
        done.kind==='appsSoftwareDpiShift' && profile.dpiShiftEnabled!==done.fields.enabled ||
        done.kind==='bindingsDpi' && !stagesConfirmed(done.fields,next,next.confirmedDpi,done.checkSensor));
      if(failed){
        retryNeeded=queue.pop()||(done.kind==='bindingsRead'?null:done);
        queue.length=0;clearTimeout(timer);timer=0;
        drag=null;keysChanged=false;
        retry.hidden=!retryNeeded;slots.disabled=false;
        state.textContent=next.operationError||next.error||'Мышь не подтвердила изменение.';
      }else if(done){
        state.textContent=done.kind==='bindingsRead'?'Настройки прочитаны.':done.kind==='bindingsDpiReset'?'Заводская чувствительность восстановлена.':
          done.kind==='appsSoftwareDpiShift'?(profile.dpiShiftEnabled?'DPI Shift включён.':'DPI Shift выключен.'):
          done.fields.applyPrimary && done.checkSensor?'Установлено · '+done.fields.dpiStages[done.fields.primaryDpi]+' DPI':
          software?'Ступени сохранены в профиле Центра.':'Ступени сохранены в слоте '+profile.slot+'.';
      }
      const restore=failed || (!matches(draft(),profile) && (done?.kind==='bindingsDpiReset' || done?.kind==='bindingsDpi' ||
        (!done && old.revision!==profile.revision)) && !drag && !keysChanged &&
        !queue.some(c=>c.kind==='bindingsDpi') && !retryNeeded);
      if(restore){
        const value=chosen?.v;points.forEach(p=>p.marker.remove());
        points.splice(0,points.length,...profile.dpiStages.filter(Boolean).map(v=>({v})));
        main=points[profile.primaryDpi];shift=points[profile.shiftDpi];
        const applied=!failed && done?.fields.applyPrimary?done.fields.dpiStages[done.fields.primaryDpi]:null;
        chosen=points.find(p=>p.v===applied)||points.find(p=>p.v===remembered)||
          points.find(p=>p.v===value)||main||points[0];
        points.forEach(createMarker);refresh();
      }else{updateHandles();showRoles();validity();}
      updateShiftToggle();queueMicrotask(pump);
    }
    reset.disabled=!canEdit||!profile.canReset;
    box.dpiSession=reconcile;
    box.showLiveDpi=value=>{live=value;updateHandles();showRoles();validity();};
    points.forEach(createMarker);refresh();updateShiftToggle();
    if(box.dpiObserver)box.dpiObserver.disconnect();
    box.dpiObserver=new ResizeObserver(()=>{if(track.isConnected)updateHandles();});
    box.dpiObserver.observe(rail);
  }
  const appPathKey=path=>String(path||'').replace(/\\/g,'/').toLowerCase();
  const {fileLabel,appIdentity}=window.medvedLuaApps;
  function installedPicker(box,profileId,existing,run,onAdded,otherProfiles=new Map()){
    box.g502Installed?.close();
    const dialog=el('dialog',null,'g502-app-picker');
    dialog.setAttribute('aria-label','Установленные приложения');
    const title=el('h3','Установленные приложения'),search=el('input',null,'field');
    search.type='search';search.placeholder='Поиск по названию или пути';search.setAttribute('aria-label',search.placeholder);
    const note=el('p',null,'g502-app-picker-status'),list=el('div',null,'g502-app-picker-list');
    note.setAttribute('role','status');
    const selected=new Set(),known=new Set(existing.map(appPathKey));
    const secondary=el('div',null,'g502-app-picker-tools'),actions=el('div',null,'g502-app-picker-tools');
    let rows=[],phase='',seen=false;
    const exe=button('Выбрать EXE',()=>{
      if(phase)return;
      close();if(!profileId)onAdded();run(profileId?'appsSoftwareLinkApps':'appsSoftwareAdd',profileId?{profileId}:{});
    });
    const retry=button('Обновить список',load),cancel=button('Отмена',close);
    const submit=button(profileId?'Добавить к профилю':'Добавить выбранные',()=>{
      if(phase||!selected.size)return;
      phase='save';seen=false;refresh();
      if(!profileId)onAdded();
      run(profileId?'appsSoftwareLinkInstalled':'appsSoftwareAddInstalled',profileId?{profileId,paths:[...selected]}:{paths:[...selected]});
    });
    secondary.append(exe,retry);actions.append(cancel,submit);
    const footer=el('div',null,'g502-app-picker-foot');footer.append(secondary,actions);
    dialog.append(title,search,note,list,footer);document.body.append(dialog);
    function close(){
      if(box.g502Installed?.dialog!==dialog)return;
      observer.disconnect();box.g502Installed=null;if(dialog.open)dialog.close();dialog.remove();
    }
    function refresh(){
      submit.disabled=!!phase||!selected.size;exe.disabled=retry.disabled=!!phase;search.disabled=phase==='save';list.inert=!!phase;
    }
    function show(){
      list.replaceChildren();let visible=0;const term=search.value.trim().toLocaleLowerCase();
      for(const row of rows){
        if(!(row.name+' '+row.path).toLocaleLowerCase().includes(term))continue;
        visible++;
        const key=appPathKey(row.path),other=otherProfiles.get(key);
        const label=el('label'),check=el('input');check.type='checkbox';check.disabled=known.has(key)||!!other;check.checked=known.has(key)||selected.has(row.path);
        check.setAttribute('aria-label',row.name||fileLabel(row.path));label.title=other?'Добавлено к профилю «'+other+'»':row.path;
        check.onchange=()=>{if(check.checked)selected.add(row.path);else selected.delete(row.path);refresh();};
        const identity=appIdentity(row),path=el('small',row.path,'g502-library-path');
        const info=el('span',null,'g502-app-picker-entry');info.append(identity,path);label.append(check,info);list.append(label);
      }
      note.textContent=phase==='load'?'Чтение списка приложений…':phase==='save'?'Сохранение…':!visible?(term?'Совпадений нет.':'Установленные приложения не найдены.'):'';
      refresh();
    }
    function load(){phase='load';seen=false;show();run('appsSoftwareListInstalled',profileId?{profileId}:{});}
    const observer=new MutationObserver(()=>{if(!box.isConnected||box.hidden||!box.getClientRects().length)close();});
    for(let n=box;n;n=n.parentElement)observer.observe(n,{childList:true,attributes:true,attributeFilter:['hidden','class']});
    box.g502Installed={dialog,close,update(mouse,pending){
      if(!phase)return;
      if(pending){if(pending===(phase==='load'?'appsSoftwareListInstalled':profileId?'appsSoftwareLinkInstalled':'appsSoftwareAddInstalled'))seen=true;return;}
      if(!seen)return;
      const completed=phase;phase='';
      const error=mouse.operationError||mouse.apps.installedApplicationsError;
      if(completed==='save'&&!error){close();return;}
      if(completed==='load'&&!error){
        const byPath=new Map();for(const item of mouse.apps.installedApplications||[])if(item?.path)byPath.set(appPathKey(item.path),item);
        rows=[...byPath.values()].sort((a,b)=>(a.name||fileLabel(a.path)).localeCompare(b.name||fileLabel(b.path),'ru'));
      }
      show();if(error)note.textContent=error;
    }};
    dialog.oncancel=e=>{e.preventDefault();close();};search.oninput=show;dialog.showModal();search.focus();load();
  }
  function apps(box,mouse,pending,send){
    const library=mouse.apps?.software;
    const owner=mouse.profileKey||mouse.apps?.profileKey||mouse.deviceKey||'';
    box.hidden=!(library || (mouse.connected && mouse.apps));
    if(box.hidden||box.g502DetailsOwner!==owner)box.g502Installed?.close();else box.g502Installed?.update(mouse,pending);
    if(pending==='read'&&!box.inert&&box.contains(document.activeElement))box.g502ReadFocus=document.activeElement;
    if(pending&&pending!=='read')delete box.g502ReadFocus;
    box.inert=!!pending;
    if(box.hidden){
      delete box.dataset.identity;delete box.g502ReadFocus;delete box.g502AppDetails;delete box.g502DetailsOwner;return;
    }
    const bindings=mouse.connected?mouse.bindings:null,m=mouse.apps.config||{};
    const libraryView=library && [library.configured,library.automatic,library.fixedId,library.fixedDpiId,library.fixedLightId,library.fixedBindingsId,library.manualId,library.editingId,library.groups,
      library.profiles.map(p=>[p.id,p.groupId,p.name,p.hardwareSlot,p.applications])];
    const running=box.g502Library?.running;
    if(running && pending==='appsSoftwareListRunning')running.waiting=true;
    if(running?.waiting&&!pending){
      running.waiting=false;running.rows=mouse.apps.runningApplications||[];
      running.error=mouse.operationError||'';
    }
    const identity=JSON.stringify([mouse.deviceKey,mouse.connected,m,libraryView,mouse.apps.selectedId,mouse.apps.activeId,mouse.apps.softwareMessage,bindings?.slot,bindings?.revision,bindings?.activeProfile,
      bindings?.onboardMode,bindings?.enabledSlots,bindings?.message,mouse.apps.message,running?.profileId,running?.rows,running?.error]);
    const details=new Map();
    for(const [path,value] of Object.entries(mouse.apps.appDetails||{})){
      if(value)details.set(appPathKey(path),{name:value.name||'',icon:value.icon||''});
    }
    const prior=box.g502AppDetails;
    let unchanged=box.g502DetailsOwner===owner && prior?.size===details.size;
    if(unchanged)for(const [path,data] of details){
      const old=prior.get(path);
      if(!old||old.name!==data.name||old.icon!==data.icon){unchanged=false;break;}
    }
    if(box.dataset.identity===identity && unchanged){
      if(!pending && box.g502Library?.sent)box.g502Library.awaiting=null;
      if(box.g502Library)box.g502Library.sent=!!pending;
      if(!pending && box.g502ReadFocus){
        if(box.contains(box.g502ReadFocus)&&document.activeElement===document.body)box.g502ReadFocus.focus({preventScroll:true});
        delete box.g502ReadFocus;
      }
      return;
    }
    delete box.g502ReadFocus;box.dataset.identity=identity;box.g502AppDetails=details;box.g502DetailsOwner=owner;
    const run=(action,data={})=>send(action,mouse.deviceKey?{deviceKey:mouse.deviceKey,...data}:data);
    box.replaceChildren();
    if(library){renderLibrary();return;}
    if(!mouse.connected)return;
    const card=el('section',null,'card g502-profiles');
    box.append(card);
    card.append(el('h3','Профили'));
    if(!bindings?.slots?.length||bindings.capabilitiesOnly){
      card.append(el('p',bindings?.message||'Мышь не сообщила слоты встроенной памяти.'));return;
    }
    const ids=bindings.slots,enabled=bindings.enabledSlots||[],selected=bindings.slot;
    const selector=el('div',null,'g502-profile-slots');
    selector.setAttribute('role','group');selector.setAttribute('aria-label','Выбор профиля');
    for(const id of ids){
      const b=button(slotName(m,id),()=>{if(id!==selected)run('bindingsRead',{slot:id});});
      b.setAttribute('aria-pressed',String(id===selected));
      if(bindings.onboardMode && bindings.activeProfile===id){
        const note=el('small','Активный');b.append(note);
      }
      selector.append(b);
    }
    card.append(selector);
    const editor=el('form',null,'g502-profile-name');
    const label=el('label','Название профиля'),name=el('input',null,'field');
    name.type='text';name.maxLength=48;name.value=m.names?.[selected-1]||'';name.placeholder='Слот '+selected;
    label.append(name);const save=el('button','Сохранить имя','btn');save.type='submit';save.disabled=true;
    name.oninput=()=>{save.disabled=name.value.trim()===(m.names?.[selected-1]||'');};
    editor.onsubmit=e=>{e.preventDefault();if(!save.disabled)run('appsRename',{slot:selected,name:name.value.trim()});};
    const activate=button('Сделать активным',()=>run('bindingsSelect',{slot:selected,revision:bindings.revision}));
    activate.disabled=!bindings.onboardMode || !enabled.includes(selected) || selected===bindings.activeProfile || !!(library?library.fixedId:m.fixedSlot);
    editor.append(label,save,activate);card.append(editor);
    const auto=el('input');auto.type='checkbox';auto.checked=m.automatic;
    auto.onchange=()=>run('appsAuto',{enabled:auto.checked});row(card,'Переключать профиль при смене приложения',auto);
    function slotSelect(value,none){
      const options=none?[0,...ids]:ids;
      const result=select(options,value,options.map(v=>v?slotName(m,v):'Нет'));
      for(const opt of result.options)if(+opt.value&&!enabled.includes(+opt.value))opt.disabled=true;
      return result;
    }
    const desktop=slotSelect(m.desktop,false),fixed=slotSelect(m.fixedSlot,true);
    desktop.onchange=()=>run('appsDesktop',{slot:Number(desktop.value)});fixed.onchange=()=>run('appsFixed',{slot:Number(fixed.value)});
    row(card,'Профиль рабочего стола',desktop);row(card,'Постоянный профиль',fixed);
    const note=mouse.apps.message||(!bindings.onboardMode?'Для переключения профилей включите встроенную память мыши.':
      m.fixedSlot?'Постоянный профиль действует во всех приложениях.':'');
    if(note)card.append(el('p',note));
    card.append(el('h4','Игры и приложения'));
    for(const [game,slot] of Object.entries(m.games||{}).sort(([a],[b])=>a.localeCompare(b))){
      const entry=el('div',null,'g502-profile-app'),name=el('span',game.split(/[\\/]/).pop());name.title=game;
      const s=slotSelect(slot,false);s.setAttribute('aria-label','Профиль для '+name.textContent);s.onchange=()=>run('appsSlot',{game,slot:Number(s.value)});
      entry.append(name,s,button('Удалить',()=>run('appsRemove',{game})));card.append(entry);
    }
    const add=button('Добавить приложение',()=>run('appsAdd',{slot:enabled.includes(selected)?selected:enabled.includes(m.desktop)?m.desktop:enabled[0]}));
    add.disabled=!enabled.length;card.append(add);

    function renderLibrary(){
      const groups=library.groups||[],profiles=library.profiles||[];
      const groupById=new Map(groups.map(g=>[g.id,g])),profileById=new Map(profiles.map(p=>[p.id,p]));
      const nameOf=group=>details.get(appPathKey(group?.exe))?.name||group?.name||'Рабочий стол';
      const byGroup=new Map(groups.map(g=>[g.id,[]]));
      for(const p of profiles)byGroup.get(p.groupId)?.push(p);
      const links=new Map();
      for(const p of profiles)for(const path of p.applications||[])links.set(appPathKey(path),{profile:p,path});
      const groupsByPath=new Map(groups.filter(g=>g.exe).map(g=>[appPathKey(g.exe),g]));
      const knownPaths=[...groupsByPath.keys(),...links.keys()];
      const device=mouse.profileKey||mouse.apps.profileKey||mouse.deviceKey||'';
      if(!box.g502Library || (device && box.g502Library.device && device!==box.g502Library.device)){
        box.g502Library={device,selected:new Map(),search:''};
      }
      const ui=box.g502Library;
      ui.sent=!!pending;
      if(device)ui.device=device;
      const initial=profileById.get(library.editingId||mouse.apps.selectedId||mouse.apps.activeId||library.manualId);
      if(initial && (ui.editor!==initial.id || ui.explicitEditor!==library.editingId)){
        ui.groupId=initial.groupId;ui.selected.set(initial.groupId,initial.id);
        ui.form=null;ui.running=null;ui.editor=initial.id;ui.explicitEditor=library.editingId;
      }
      if(!groupById.has(ui.groupId))ui.groupId=initial?.groupId||(groupById.has('desktop')?'desktop':groups[0]?.id);
      if(ui.awaiting){
        const {target,prior}=ui.awaiting;
        const added=target==='groups'?groups.find(g=>!prior.has(g.id)):profiles.find(p=>!prior.has(p.id));
        if(added){
          ui.groupId=target==='groups'?added.id:added.groupId;
          ui.search='';
          if(target!=='groups')ui.selected.set(added.groupId,added.id);
        }else if(target==='groups' && initial && initial.id!==ui.awaiting.priorEditing){
          ui.groupId=initial.groupId;ui.selected.set(initial.groupId,initial.id);ui.search='';
        }
        ui.awaiting=null;
      }
      const section=el('section',null,'card g502-profiles g502-library');box.append(section);
      const head=el('div',null,'g502-library-head'),options=el('div',null,'g502-library-options');
      head.append(el('h3','Профили Центра'));
      const noteAdd=()=>{ui.awaiting={target:'groups',prior:new Set(groupById.keys()),priorEditing:library.editingId};};
      const addApp=button('Добавить приложение',()=>installedPicker(box,null,knownPaths,run,noteAdd));
      section.append(head,options);
      const auto=el('input');auto.type='checkbox';auto.checked=!!library.automatic;
      auto.onchange=()=>run('appsSoftwareAuto',{enabled:auto.checked});
      const autoLabel=el('label');autoLabel.append(auto,el('span','Переключать профиль при запуске или при переходе в окно приложения'));options.append(autoLabel);
      const fixed=el('select',null,'field');fixed.add(new Option('Нет',''));
      for(const group of groups){
        const optgroup=el('optgroup');optgroup.label=nameOf(group);
        for(const prof of byGroup.get(group.id))optgroup.append(new Option(prof.name,prof.id));
        if(optgroup.children.length)fixed.append(optgroup);
      }
      fixed.value=library.automatic?'':library.fixedId||'';fixed.onchange=()=>run('appsSoftwareFixed',{profileId:fixed.value||null});
      const lockLabel=el('label','Постоянный профиль');lockLabel.append(fixed);options.append(lockLabel);
      const locks=el('fieldset',null,'g502-section-locks');locks.append(el('legend','Закрепить профиль для раздела'));section.append(locks);
      for(const [key,field,title] of [['dpi','fixedDpiId','DPI'],['lights','fixedLightId','Подсветка'],['bindings','fixedBindingsId','Назначения']]){
        const selector=fixed.cloneNode(true),label=el('label',title);
        selector.setAttribute('aria-label',title);selector.options[0].text='Не закреплено';selector.value=library[field]||'';
        selector.onchange=()=>{
          const profileId=selector.value||null;
          selector.value=library[field]||'';run('appsSoftwareLockSection',{section:key,profileId});
        };
        label.append(selector);locks.append(label);
      }
      const active=profileById.get(mouse.apps.activeId),messages=[mouse.apps.softwareMessage];
      if(active)messages.unshift('Сейчас используется · '+nameOf(groupById.get(active.groupId))+' / '+active.name);
      if(!mouse.connected)messages.unshift('Мышь отключена. Профили доступны на этом ПК.');
      if(messages.filter(Boolean).length){
        const status=el('p',messages.filter(Boolean).join('   ·   '),'g502-library-status');status.setAttribute('role','status');section.append(status);
      }
      const grid=el('div',null,'g502-library-grid'),list=el('div',null,'g502-library-list'),detail=el('div',null,'g502-library-detail');
      grid.append(list,detail);section.append(grid);
      const filter=el('input',null,'field');filter.type='search';filter.placeholder='Найти приложение';filter.setAttribute('aria-label',filter.placeholder);
      filter.value=ui.search;list.append(filter,addApp);
      const entries=el('div',null,'g502-library-entries');entries.setAttribute('role','group');entries.setAttribute('aria-label','Игры и приложения');list.append(entries);
      const appButtons=[];
      function chooseProfile(profile){
        if(profile && profile.id!==library.editingId){
          run('appsSoftwareEdit',{profileId:profile.id});
          return;
        }
        showGroup();
      }
      function addEntry(group,path,caption,linked){
        const b=button(caption,()=>{
          const items=byGroup.get(group.id);
          const profile=linked||items.find(p=>p.id===ui.selected.get(group.id))||items.find(p=>p.id===group.selectedId)||items[0];
          ui.listPath=appPathKey(path);
          if(!profile || profile.id===library.editingId)ui.groupId=profile?.groupId||group.id;
          ui.form=null;ui.running=null;chooseProfile(profile);
        });
        if(path)b.replaceChildren(appIdentity(details.get(appPathKey(path)),caption));
        if(linked)b.append(el('small',' · '+linked.name));
        b.className='g502-library-entry';b.title=path||caption;entries.append(b);
        const profileNames=[linked?.name,...byGroup.get(group.id).map(p=>p.name)].join(' ');
        appButtons.push({button:b,group,path:appPathKey(path),linked,search:appPathKey(caption+' '+(path||'')+' '+profileNames)});
      }
      for(const group of groups){
        const linked=links.get(appPathKey(group.exe))?.profile;
        addEntry(group,group.exe,nameOf(group),linked);
      }
      for(const [key,{profile,path}] of links){
        const group=groupById.get(profile.groupId);
        if(!group || groupsByPath.has(key))continue;
        const caption=details.get(key)?.name||fileLabel(path);
        addEntry(group,path,caption,profile);
      }
      function filterList(){
        const term=appPathKey(filter.value.trim());ui.search=filter.value;
        for(const entry of appButtons)entry.button.hidden=!entry.search.includes(term);
      }
      filter.oninput=filterList;filterList();
      function showGroup(){
        detail.replaceChildren();
        const group=groupById.get(ui.groupId);if(!group)return;
        const selectedApp=appButtons.find(entry=>entry.path===ui.listPath && (entry.linked?.id===library.editingId || entry.group===group)) ||
          appButtons.find(entry=>entry.group===group && entry.path===appPathKey(group.exe));
        for(const entry of appButtons)entry.button.setAttribute('aria-pressed',String(entry===selectedApp));
        const title=el('div',null,'g502-library-title');title.append(el('h4',nameOf(group)));detail.append(title);
        if(group.exe){
          const enabled=el('input');enabled.type='checkbox';enabled.checked=group.enabled!==false;
          enabled.onchange=()=>run('appsSoftwareGroupEnabled',{groupId:group.id,enabled:enabled.checked});
          const label=el('label');label.append(enabled,el('span',' Учитывать при переключении'));title.append(label);
          detail.append(el('p',group.exe,'g502-library-path'));
        }
        const items=byGroup.get(group.id);
        const chosen=items.find(p=>p.id===ui.selected.get(group.id))||items.find(p=>p.id===library.editingId)||
          items.find(p=>p.id===group.selectedId)||items[0];
        const profileActions=el('div',null,'g502-library-actions');
        if(chosen){
          ui.selected.set(group.id,chosen.id);
          const picker=select(items.map(p=>p.id),chosen.id,items.map(p=>p.name+(p.id===group.selectedId?' · по умолчанию':'')));
          if(selectedApp?.linked && selectedApp.group.id!==selectedApp.linked.groupId){
            const otherGroup=selectedApp.group===group?groupById.get(selectedApp.linked.groupId):selectedApp.group;
            const more=el('optgroup');more.label=nameOf(otherGroup);
            for(const profile of byGroup.get(otherGroup.id))more.append(new Option(profile.name,profile.id));
            picker.append(more);
          }
          if(picker.options.length>1)picker.size=Math.min(5,picker.options.length+(picker.querySelector('optgroup')?1:0));
          picker.classList.add('g502-library-option');picker.setAttribute('aria-label','Профиль приложения');
          picker.onchange=()=>{const next=profileById.get(picker.value);picker.value=chosen.id;chooseProfile(next);};profileActions.append(picker);
        }
        const open=(mode,value='')=>{
          ui.form={mode,value,groupId:group.id,profileId:chosen?.id,destination:group.id};
          showGroup();const input=detail.querySelector('form input');if(input){input.focus();input.select();}
        };
        profileActions.append(button('Новый профиль',()=>open('create')));
        if(chosen)profileActions.append(button('Копировать…',()=>open('clone',chosen.name.slice(0,40)+' — копия')),button('Переименовать…',()=>open('rename',chosen.name)));
        detail.append(profileActions);
        if(chosen){
          const actions=el('div',null,'g502-library-actions');
          const isDefault=chosen.id===group.selectedId;
          const selected=isDefault && library.manualId===chosen.id && library.configured;
          const setDefault=button(selected?'Выбран для приложения':isDefault?'Использовать профиль':'Выбрать для приложения',()=>run('appsSoftwareSelect',{profileId:chosen.id}));
          setDefault.disabled=selected;
          actions.append(setDefault);
          if(!mouse.connected){
            const settings=[];
            if(chosen.dpi)settings.push(chosen.dpi+' DPI');
            if(chosen.reportRate)settings.push(chosen.reportRate+' Гц');
            const stages=(chosen.dpiStages||[]).filter(Boolean);
            if(stages.length)settings.push('Ступени DPI · '+stages.join(' / '));
            const zones=Object.keys(chosen.lights||{}).length,assigned=Object.keys(chosen.assignments||{}).length;
            if(zones)settings.push('Зон подсветки · '+zones);
            if(assigned)settings.push('Назначений · '+assigned);
            if(settings.length)detail.append(el('p',settings.join('   ·   '),'g502-library-status'));
          }else if(chosen.id===library.editingId){
            for(const [caption,view] of [['Чувствительность','mouse'],['Назначения','mouseBindings'],['Подсветка','mouseLights']]){
              actions.append(button(caption,()=>navigate(view)));
            }
            actions.append(button('Завершить редактирование',()=>run('appsSoftwareEdit',{profileId:null})));
          }else actions.append(button('Редактировать настройки',()=>run('appsSoftwareEdit',{profileId:chosen.id})));
          detail.append(actions);
          const apps=el('div',null,'g502-profile-links'),linkTools=el('div',null,'g502-library-actions');
          apps.append(el('h4','Приложения профиля'),linkTools);
          linkTools.append(button('Добавить к этому профилю…',()=>{
            const others=new Map();
            for(const [key,link] of links)if(link.profile.id!==chosen.id)others.set(key,link.profile.name);
            installedPicker(box,chosen.id,chosen.applications||[],run,noteAdd,others);
          }),
            button('Выбрать из запущенных…',()=>{
              ui.running={profileId:chosen.id,rows:null,waiting:true,selected:new Set()};showGroup();
              run('appsSoftwareListRunning',{profileId:chosen.id});
            }),
            button('Сохранить копию…',()=>run('appsSoftwareBackup',{unitKey:device})),
            button('Восстановить из файла…',()=>run('appsSoftwareRestore',{unitKey:device})));
          const paths=chosen.applications||[];
          for(const exe of paths){
            const item=el('div',null,'g502-profile-link');
            const resolved=details.get(appPathKey(exe)),fallback=groups.find(g=>appPathKey(g.exe)===appPathKey(exe))?.name||fileLabel(exe);
            const identity=appIdentity(resolved,fallback);identity.title=exe;
            item.append(identity,button('Убрать из профиля',()=>run('appsSoftwareUnlinkApp',{profileId:chosen.id,exe})));
            apps.append(item);
          }
          if(ui.running?.profileId===chosen.id){
            const model=ui.running,form=el('fieldset',null,'g502-running-apps'),list=el('div',null,'g502-running-list');
            form.append(el('legend','Запущенные приложения'),list);
            const linked=new Set(paths.map(p=>p.toLowerCase()));
            const submit=button('Добавить к профилю',()=>{
              if(model.selected.size)run('appsSoftwareLinkRunning',{profileId:chosen.id,paths:[...model.selected]});
            });
            let available=0;
            for(const app of model.rows||[]){
              if(!app?.path)continue;
              const label=el('label'),check=el('input');check.type='checkbox';
              const already=linked.has(app.path.toLowerCase());
              if(already)model.selected.delete(app.path);else available++;
              check.disabled=already;check.checked=already||model.selected.has(app.path);
              check.onchange=()=>{if(check.checked)model.selected.add(app.path);else model.selected.delete(app.path);submit.disabled=!model.selected.size;};
              const info=el('span');info.append(appIdentity(details.get(appPathKey(app.path))||app,fileLabel(app.path)),el('small',app.path,'g502-library-path'));
              label.append(check,info);list.append(label);
            }
            if(!available&&!list.children.length)list.append(el('p',model.error||(model.rows?'Список запущенных приложений пуст.':'Чтение списка приложений…')));
            submit.disabled=!model.selected.size;
            const actions=el('div',null,'g502-library-actions');
            actions.append(submit,button('Закрыть список',()=>{ui.running=null;showGroup();}));form.append(actions);apps.append(form);
          }
          detail.append(apps);
          if(bindings?.slots?.length && !bindings.capabilitiesOnly){
            const ids=bindings.slots,s=select(['',...ids],chosen.hardwareSlot??'',['Нет',...ids.map(n=>slotName(m,n))]);
            s.onchange=()=>run('appsSoftwareHardware',{profileId:chosen.id,slot:s.value?Number(s.value):null});
            row(detail,'Слот при переходе в приложение',s);
          }else if(chosen.hardwareSlot)detail.append(el('p','Слот при переходе в приложение · '+chosen.hardwareSlot,'g502-library-status'));
        }
        const tools=el('div',null,'g502-library-actions');
        if(chosen)tools.append(button('Удалить профиль…',()=>open('delete')));
        if(chosen?.hardwareSlot && bindings?.slots?.length && !bindings.capabilitiesOnly)
          tools.append(el('span','Автовыбор переключает готовый слот в режиме памяти. Для программных назначений выберите «Нет».','g502-auto-slot-note'));
        if(group.exe)tools.append(button('Удалить приложение…',()=>open('removeGroup')));
        if(tools.children.length)detail.append(tools);
        const editing=ui.form;
        if(!editing||editing.groupId!==group.id||editing.profileId!==chosen?.id)return;
        const {mode}=editing,isNew=mode==='create'||mode==='clone';
        const form=el('form',null,'g502-library-name');
        let input=null;
        if(mode==='delete'||mode==='removeGroup'){
          const prompt=mode==='delete'?'Удалить профиль «'+chosen.name+'»?':'Удалить «'+nameOf(group)+'» вместе с его профилями?';
          form.append(el('span',mode==='delete' && group.id==='desktop' && items.length===1?
            prompt+' Для рабочего стола будет создан профиль по умолчанию.':prompt));
        }else{
          const label=el('label','Название профиля');input=el('input',null,'field');input.type='text';input.required=true;input.maxLength=48;
          input.value=editing.value;input.oninput=()=>{editing.value=input.value;input.setCustomValidity('');};label.append(input);form.append(label);
          if(mode==='clone'){
            const destination=select(groups.map(g=>g.id),editing.destination,groups.map(nameOf));
            destination.onchange=()=>{editing.destination=destination.value;};const target=el('label','В приложение');target.append(destination);form.append(target);
          }
        }
        const submit=el('button',({create:'Создать',clone:'Создать копию',rename:'Сохранить имя',delete:'Удалить',removeGroup:'Удалить'})[mode],'btn');
        submit.type='submit';form.append(submit,button('Отмена',()=>{ui.form=null;showGroup();}));detail.append(form);
        form.onsubmit=e=>{
          e.preventDefault();const name=input?.value.trim();
          if(input && !name){input.setCustomValidity('Введите название профиля.');input.reportValidity();return;}
          const action=({create:'Create',clone:'Clone',rename:'Rename',delete:'Delete',removeGroup:'RemoveGroup'})[mode];
          const data=mode==='removeGroup'?{groupId:group.id}:mode==='delete'?{profileId:chosen.id}:mode==='rename'?{profileId:chosen.id,name}:
            mode==='create'?{groupId:group.id,name}:{profileId:chosen.id,groupId:editing.destination,name};
          if(isNew)ui.awaiting={target:'profiles',prior:new Set(profileById.keys())};
          ui.form=null;showGroup();run('appsSoftware'+action,data);
        };
      }
      showGroup();
    }
  }
  return {dpi,apps,memory,appIdentity};
})();
