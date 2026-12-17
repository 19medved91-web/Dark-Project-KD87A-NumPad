window.medvedG502Lights = (() => {
  'use strict';
  const labels={off:'Выкл.',fixed:'Постоянный цвет',cycle:'Смена цветов',breathing:'Пульсация',screen:'Цвет экрана',music:'Музыкальные эффекты'};
  const defaultMusic={mode:'equalizer',rainbow:true,sensitivity:50,speed:4,background:'#2582ff',backgroundRainbow:false,backgroundBrightness:0};
  const paths={
    off:'M12 2v10M6.5 5a9 9 0 1 0 11 0',
    fixed:'M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0z M12 2v3m0 14v3M2 12h3m14 0h3m-17-7 2 2m10 10 2 2m0-14-2 2M7 17l-2 2',
    breathing:'M2 12h5l3-7 4 14 3-7h5',
    cycle:'M2 18a10 10 0 0 1 20 0M6 18a6 6 0 0 1 12 0m-8 0a2 2 0 0 1 4 0',
    screen:'M4 4h16q2 0 2 2v9q0 2-2 2H4q-2 0-2-2V6q0-2 2-2ZM12 17v4m-5 0h10',
    wave:'M2 12c3.4-9 6.6-9 10 0s6.6 9 10 0',
    wheel:'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M12 3v9l8 4.5M12 12l-8 4.5',
    gradient:'M3 5h18v14H3ZM7 5v14m3-14v14m3-14v14m2-14v14m2-14v14m1.5-14v14'
  };
  // Preserve focus on readbacks unless the device reports a different set of modes.
  function paintEffectCards(grid,items,current,disabled,choose){
    const signature=items.map(([id])=>id).join('|');
    if(grid.dataset.modes!==signature){
      grid.dataset.modes=signature;
      grid.dataset.columns=items.length===4?2:Math.min(3,items.length);
      grid.hidden=!items.length;
      grid.innerHTML=items.map(([id,title,icon])=>
        `<button class="effect" type="button" data-g502-mode="${id}">
          <svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round"><path d="${paths[icon]||icon}"/></svg>
          <span>${title}</span></button>`).join('');
      grid.onkeydown=e=>{
        const buttons=[...grid.children],at=buttons.indexOf(e.target),cols=Number(grid.dataset.columns);
        const next={ArrowLeft:at-1,ArrowRight:at+1,ArrowUp:at-cols,ArrowDown:at+cols,Home:0,End:buttons.length-1}[e.key];
        if(at<0||!Number.isInteger(next))return;
        e.preventDefault();buttons[next]?.focus();
      };
    }
    items.forEach(([id],index)=>{
      const button=grid.children[index],on=id===current;
      button.disabled=disabled;
      button.classList.toggle('active',on);button.setAttribute('aria-pressed',String(on));
      button.onclick=()=>{if(!button.disabled)choose(id);};
    });
  }
  const palette=['#ff2638','#ffb400','#8fe71f','#32d8e7','#2387ff','#7330ff','#ea2eb8','#ffffff'];
  const hex=value=>/^#[0-9a-f]{6}$/i.test(value)?value.toLowerCase():'#ffffff';
  const colorField=(name,attrs)=>`<div class="g502-color-setting"><span>${name}</span><div class="g502-color-field">
    <button type="button" class="g502-color-open" aria-label="Выбрать цвет · ${name}"></button>
    <input class="field" type="text" size="7" maxlength="7" spellcheck="false" pattern="#[0-9A-Fa-f]{6}" required aria-label="${name}" ${attrs}></div></div>`;
  const musicRange=(key,title,min=0,max=100)=>`<label class="g502-effect-range"><span>${title}</span>
    <input type="range" min="${min}" max="${max}" step="1" data-g502-range="${key}"><output></output></label>`;
  const musicColor=(key,title,rainbow)=>`<div class="g502-effect-color">
    ${colorField(title,'data-g502-color="'+key+'"')}
    <label><span>Все цвета</span><input type="checkbox" data-g502-rainbow="${rainbow}"></label></div>`;
  const powerRow=(id,title)=>`<div class="g502-effect-head"><strong id="${id}Label">${title}</strong>
    <button type="button" class="switch" id="${id}Toggle" role="switch" aria-checked="false" aria-labelledby="${id}Label"></button>
  </div>`;
  const template=`<div data-zone-settings><div class="g502-zone-buttons" role="group" aria-label="Зона подсветки"></div>
    <label class="g502-link-zones g502-system-policy">Синхронизировать зоны<input type="checkbox" role="switch" data-link></label>
    <section class="g502-music g502-effect-panel" hidden>
      ${powerRow('g502Music','Включить музыкальные эффекты')}
      <div class="effect-grid g502-effect-grid" id="g502MusicModes" role="group" aria-label="Музыкальный эффект"></div>
      ${musicColor('color','Цвет эффекта','rainbow')}
      ${musicRange('brightness','Яркость')}${musicRange('sensitivity','Чувствительность')}${musicRange('speed','Скорость',1,6)}
      ${musicColor('background','Цвет фона','backgroundRainbow')}
      ${musicRange('backgroundBrightness','Яркость фона')}
    </section>
    <form class="g502-light-form g502-effect-panel" novalidate>
    ${powerRow('g502Normal','Включить подсветку')}
    <div class="effect-grid g502-effect-grid" id="g502NormalModes" role="group" aria-label="Эффект подсветки"></div>
    <div class="g502-effect-color" data-color-row>${colorField('Цвет эффекта','data-color')}<div class="g502-color-palette" aria-label="Готовые цвета"></div></div>
    <label class="g502-effect-range" data-brightness-row hidden><span>Яркость</span><input type="range" min="0" max="100" step="1" data-brightness><output></output></label>
    <label data-period-row>Период, мс<input class="field" type="number" data-period required></label>
    <div data-screen-row hidden><div class="g502-screen-select"><label>Монитор<select class="field" data-monitor></select></label>
      <label>Область экрана<select class="field" data-area-mode><option value="all">Весь экран</option><option value="custom">Выбрать область</option></select></label></div>
      <div data-crop hidden><div class="g502-crop-map" aria-hidden="true"><i></i></div>
      <div class="g502-crop-values">
      <label>Слева, %<input class="field" type="number" min="0" max="99" data-crop-n="x"></label>
      <label>Сверху, %<input class="field" type="number" min="0" max="99" data-crop-n="y"></label>
      <label>Ширина, %<input class="field" type="number" min="1" max="100" data-crop-n="width"></label>
      <label>Высота, %<input class="field" type="number" min="1" max="100" data-crop-n="height"></label></div></div></div>
    </form><div class="g502-slot-light-actions" data-slot-actions hidden>
      <button type="button" class="btn active" data-slot-save>Сохранить в слот</button>
      <button type="button" class="btn" data-slot-cancel>Отменить изменения</button>
    </div><p class="hint" data-saved-note hidden></p><div data-write-error role="status" hidden><span></span> <button class="btn" type="button">Повторить</button></div></div>`;
  let bound=null, device='', zone=0, linked=false, draft=null, active=null, action=null, busy=false;
  let liveEdits=[], inFlight=null, timer=0, zoneLocked=false, submitZone=null, dragging=false;
  let profileId=null,colorEdit=null;
  let preview=null,writingSlot=false,musicLinked=false;
  function hasSlotDraft(){return !!active?.slot && latest.size>0;}
  const remembered=new Map(), latest=new Map(), writeErrors=new Map();
  function reset(){
    closeColor();
    clearTimeout(timer); timer=0; liveEdits=[]; inFlight=null; submitZone=null; dragging=false;
    bound=null;active=null;device='';draft=null;busy=false;profileId=null;zoneLocked=false;
    if(preview?.diagram){preview.diagram.replaceChildren();delete preview.diagram.dataset.topology;}
    preview=null;writingSlot=false;musicLinked=false;
    latest.clear();remembered.clear();writeErrors.clear();
  }
  // Coordinates use the same top-view artwork as the button editor.
  const markings={
    primary:{d:'M165 146l4 -6 m-3 15 4 -6 m-3 15 4 -6',pin:[168,153],label:[112,132],side:-1},
    logo:{d:'M206 190a15 15 0 1 0 0 30v-7a8 8 0 1 1 0-16z M207 201h10q2 0 2 2v13h-7v-8h-5z',pin:[215,206],label:[327,198],side:1,solid:true},
    strip:{d:'M176 208 Q184 223 218 227 Q240 231 255 228 Q267 226 277 184',pin:[254,228],label:[327,210],side:1}
  };
  function marking(mouse,z,zones){
    const model=mouse.model||'';
    if(/\bG502\s*X\b/i.test(model)){
      if(/\bPLUS\b/i.test(model)&&zones.length===1)return markings.strip;
      return null;
    }
    if(zones.filter(other=>other.location===z.location).length!==1)return null;
    if(z.location===1)return markings.primary;
    if(z.location===2)return markings.logo;
    return null;
  }
  function diagramState(z){
    if(preview.windowsActive||preview.windowsKnown===false){
      return {color:preview.windowsActive?preview.windowsColor:null,effect:''};
    }
    const edit=writeErrors.has(z.index)?null:latest.get(z.index);
    const saved=active?.savedZones?.[z.index];
    const running=edit?.effect||now(z);
    // Older LIGHTSPEED reports the current RGB triplet independently of the effect.
    if(!running&&/^#[a-f0-9]{6}$/i.test(z.color))return {color:z.color,effect:''};
    const effect=running||saved?.effect;
    const settings=edit||livePreset(z,effect,saved?.effect===effect?saved:null);
    const color=effect==='music'&&settings.music?
      (settings.brightness===0?dimColor(settings.music.background,settings.music.backgroundBrightness):dimColor(settings.color,settings.brightness)):
      effect==='off'||settings.brightness===0?'#000000':['fixed','breathing'].includes(effect)&&settings.color?
      dimColor(settings.color,settings.brightness):null;
    return {color,effect};
  }
  function chooseZone(index,fromDiagram){
    if(!active?.zones.some(z=>z.index===index))return;
    zone=index;draft=null;
    if(fromDiagram)preview?.onSelect?.();
    if(bound&&active)redraw();
  }
  function drawDiagram(){
    const container=preview?.diagram,mouse=preview?.mouse;
    if(!container||!mouse?.connected)return;
    const zones=active?.zones||[],model=mouse.model||'';
    const signature=JSON.stringify([mouse.deviceKey,model,zones.map(z=>[z.index,z.location,z.name])]);
    if(container.dataset.topology!==signature){
      const heading=document.createElement('h3');
      heading.textContent='Предпросмотр';
      const svg=window.medvedG502Bindings.portrait(model);
      svg.setAttribute('viewBox','5 0 435 306');
      svg.setAttribute('role','group');svg.setAttribute('aria-label','Зоны подсветки мыши');
      svg.removeAttribute('aria-hidden');svg.classList.add('g502-light-diagram');
      const additional=document.createElement('div');additional.className='g502-other-zones';
      const make=(tag,attrs,text)=>{
        const el=document.createElementNS(svg.namespaceURI,tag);
        for(const [key,value] of Object.entries(attrs))el.setAttribute(key,value);
        if(text!=null)el.textContent=text;
        return el;
      };
      for(const z of zones){
        const shape=marking(mouse,z,zones);
        if(!shape){
          const button=document.createElement('button');button.type='button';button.className='btn';
          button.dataset.diagramZone=z.index;button.textContent=z.name;
          button.onclick=()=>chooseZone(z.index,true);additional.append(button);continue;
        }
        const [x,y]=shape.pin,[tx,ty]=shape.label,side=shape.side;
        const g=make('g',{'data-diagram-zone':z.index,role:'button',tabindex:'0','aria-label':z.name});
        g.append(make('title',{},z.name));
        g.append(make('path',{d:shape.d,class:'g502-lit'+(shape.solid?' solid':'')}));
        g.append(make('path',{d:'M'+(x+side*7)+' '+y+' L'+(tx-side*14)+' '+ty+'H'+tx,class:'g502-zone-leader'}));
        g.append(make('path',{d:shape.d,class:'g502-zone-hit'}));
        g.append(make('rect',{x:side<0?tx-91:tx+1,y:ty-16,width:90,height:32,rx:4,class:'g502-zone-label-hit'}));
        g.append(make('text',{x:tx+side*6,y:ty+1,'text-anchor':side<0?'end':'start','dominant-baseline':'middle',class:'g502-zone-label'},z.name));
        const pick=()=>{if(g.getAttribute('aria-disabled')!=='true')chooseZone(z.index,true);};
        g.onclick=pick;
        g.onkeydown=e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();pick();}};
        svg.append(g);
      }
      const note=document.createElement('p');note.className='hint';note.dataset.noZones='';
      additional.hidden=!additional.childElementCount;
      container.replaceChildren(heading,svg,additional,note);
      container.dataset.topology=signature;
    }
    for(const g of container.querySelectorAll('[data-diagram-zone]')){
      const z=zones.find(z=>z.index===Number(g.dataset.diagramZone));
      const {color,effect}=diagramState(z);
      const known=typeof color==='string'&&/^#[a-f0-9]{6}$/i.test(color);
      g.style.setProperty('--zone-light',known?color:'var(--app-text-tertiary,var(--muted))');
      g.classList.toggle('emitting',known&&color.toLowerCase()!=='#000000');
      g.setAttribute('aria-pressed',String(z.index===zone));
      const locked=busy||mouse.onboardMode!==false && !active?.slot;
      g.setAttribute('aria-disabled',String(locked));
      g.setAttribute('tabindex',locked?'-1':'0');
      const description=[z.name,labels[effect],known?color.toUpperCase():null].filter(Boolean).join(' · ');
      if(g.tagName==='BUTTON'){g.disabled=locked;g.title=description;}
      else g.querySelector('title').textContent=description;
    }
    const note=container.querySelector('[data-no-zones]');
    note.textContent=zones.length?'':/\bG502\s*X\b/i.test(model)&&!/\bPLUS\b/i.test(model)?'У этой модели нет настраиваемой RGB-подсветки.':
      mouse.onboardMode===true?'Подсветкой управляет сохранённый слот мыши.':'Данные о зонах подсветки недоступны.';
    note.hidden=!note.textContent;
  }
  function closeColor(){
    if(!colorEdit)return;
    const dialog=colorEdit;
    colorEdit=null;
    dialog.close();
    dialog.remove();
  }
  function rgbToHsv(rgb){
    const [r,g,b]=rgb.map(c=>c/255),max=Math.max(r,g,b),delta=max-Math.min(r,g,b);
    let h=0;
    if(delta)h=60*(max===r?(g-b)/delta:max===g?2+(b-r)/delta:4+(r-g)/delta);
    return [(h+360)%360,max?delta/max:0,max];
  }
  function hsvToRgb([h,s,v]){
    const channel=n=>{
      const k=(n+h/60)%6;
      return Math.round(255*v*(1-s*Math.max(0,Math.min(k,4-k,1))));
    };
    return [channel(5),channel(3),channel(1)];
  }
  const rgbParts=value=>hex(value).slice(1).match(/../g).map(channel=>parseInt(channel,16));
  const rgbHex=rgb=>'#'+rgb.map(value=>value.toString(16).padStart(2,'0')).join('');
  const dimColor=(color,brightness)=>rgbHex(rgbParts(color).map(channel=>Math.round(channel*(brightness??100)/100)));
  function openColor(button,input,update){
    const dialog=document.createElement('dialog');
    dialog.className='g502-color-dialog';dialog.setAttribute('aria-label','Выбор цвета');
    dialog.innerHTML=`<div class="g502-color-top"><strong>Цвет</strong><span class="g502-color-preview"></span></div>
      <div class="g502-color-square" aria-hidden="true"><i></i></div>
      <label class="g502-color-hue">Тон<input type="range" min="0" max="359" aria-label="Тон"></label>
      <div class="g502-color-channels">${['R','G','B'].map(channel=>`<label>${channel}<input class="field" type="number" min="0" max="255" required></label>`).join('')}</div>
      <div class="g502-color-bottom"><button class="btn" type="button" data-eyedropper hidden>Пипетка</button><button class="btn active" type="button" data-done>Готово</button></div>`;
    const square=dialog.querySelector('.g502-color-square'),marker=square.firstElementChild;
    const hue=dialog.querySelector('input[type=range]'),fields=[...dialog.querySelectorAll('input[type=number]')];
    let rgb=rgbParts(input.value),hsv=rgbToHsv(rgb);
    const render=()=>{
      const value=rgbHex(rgb);
      square.style.setProperty('--color-hue',String(hsv[0]));
      marker.style.left=hsv[1]*100+'%';marker.style.top=(1-hsv[2])*100+'%';
      hue.value=Math.floor(hsv[0]);
      fields.forEach((field,index)=>{if(field.valueAsNumber!==rgb[index])field.value=rgb[index];});
      dialog.querySelector('.g502-color-preview').style.backgroundColor=value;
      return value;
    };
    const send=()=>{
      const value=render();
      input.value=value;button.style.setProperty('--g502-picked-color',value);update(value);
    };
    const pointer=e=>{
      const rect=square.getBoundingClientRect(), clamp=n=>Math.max(0,Math.min(1,n));
      hsv[1]=clamp((e.clientX-rect.left)/rect.width);hsv[2]=1-clamp((e.clientY-rect.top)/rect.height);
      rgb=hsvToRgb(hsv);send();
    };
    square.onpointerdown=e=>{if(e.button!==0)return;square.setPointerCapture(e.pointerId);pointer(e);};
    square.onpointermove=e=>{if(square.hasPointerCapture(e.pointerId))pointer(e);};
    hue.oninput=()=>{hsv[0]=hue.valueAsNumber;rgb=hsvToRgb(hsv);send();};
    for(const field of fields)field.oninput=()=>{
      if(fields.some(channel=>!channel.checkValidity()))return;
      rgb=fields.map(channel=>channel.valueAsNumber);
      const previousHue=hsv[0];hsv=rgbToHsv(rgb);if(!hsv[1])hsv[0]=previousHue;
      send();
    };
    const dropper=dialog.querySelector('[data-eyedropper]');
    if(typeof window.EyeDropper==='function'){
      dropper.hidden=false;
      dropper.onclick=async()=>{
        let picked;
        try{picked=await new window.EyeDropper().open();}catch{return;}
        if(colorEdit!==dialog)return;
        rgb=rgbParts(picked.sRGBHex);hsv=rgbToHsv(rgb);send();
      };
    }
    const done=()=>{closeColor();if(bound&&active)redraw();};
    dialog.oncancel=e=>{e.preventDefault();done();};
    dialog.querySelector('[data-done]').onclick=done;
    bound.append(dialog);colorEdit=dialog;render();dialog.showModal();
  }
  function bindColor(input,value,update){
    const button=input.previousElementSibling;
    button.disabled=input.disabled=zoneLocked;
    if(input.value!==value && (document.activeElement!==input || input.checkValidity()))input.value=value;
    button.style.setProperty('--g502-picked-color',value);
    button.onclick=()=>openColor(button,input,update);
    input.oninput=()=>{
      if(!input.checkValidity())return;
      const selected=hex(input.value);
      button.style.setProperty('--g502-picked-color',selected);
      update(selected);
    };
    input.onblur=()=>{if(!input.checkValidity())input.value=button.style.getPropertyValue('--g502-picked-color');};
  }
  function sendNext(){
    timer=0;
    if(busy||zoneLocked||inFlight||!liveEdits.length||!bound?.isConnected||bound.hidden)return;
    const next=liveEdits.shift();
    if(next.deviceKey!==device)return;
    inFlight=next;
    action('setLight',next);
  }
  function schedule(delay){
    if(!liveEdits.length||busy||inFlight)return;
    if(timer&&delay>0)return;
    clearTimeout(timer);timer=setTimeout(sendNext,delay);
  }
  function queue(request,delay){
    if(zoneLocked||!request)return;
    if(request.zone===-1)liveEdits=[];
    else liveEdits=liveEdits.filter(edit=>edit.zone!==request.zone);
    if(!liveEdits.length&&inFlight&&JSON.stringify(request)===JSON.stringify(inFlight))request=inFlight;
    for(const z of active.zones)if(request.zone===-1||z.index===request.zone){
      latest.set(z.index,request);
      remembered.set(z.index+':'+request.effect,request);
      writeErrors.delete(z.index);
    }
    drawDiagram();
    // Memory writes are explicit, never one flash erase per colour/slider event.
    if(active.slot){paintSlotActions();return;}
    // A linked edit supersedes all earlier unsent zones. Per-zone edits following
    // it must run afterwards so that each zone ends in its last selected state.
    if(request===inFlight)return;
    liveEdits.push(request);
    schedule(delay);
  }
  function makeDraft(name,data,color,period){
    return {name,color:hex(data?.color||color),brightness:data?.brightness??100,period:data?.periodMs??data?.period??period??0,userPeriod:false,
      area:{monitor:'',x:0,y:0,width:100,height:100,...data?.screenArea}};
  }
  function numbers(z,name){return z.effects.find(e=>e.name===name);}
  function available(z){
    const names=z.effects.map(e=>e.name);
    if(!active.slot && names.includes('fixed'))names.push('screen');
    return names;
  }
  function now(z){
    const running=active.frameModes?.[String(z.index)];
    const saved=active.savedZones?.[z.index];
    if(running)return running;
    if(!active.slot && saved?.effect==='music')return 'music';
    if(saved?.effect==='cycle'&&saved.brightness===0&&(z.effect==='off'||z.effect==='fixed'&&z.color==='#000000'))return 'cycle';
    return z.effect || saved?.effect || '';
  }
  function livePreset(z,name,preset){
    if(z.effect!==name || active.frameModes?.[z.index])return preset||{};
    const read=z.color?.toLowerCase(), base=preset?.color?.toLowerCase();
    const sameColor=!read || read===base || (base && read===dimColor(base,preset.brightness));
    const brightness=preset?.brightness===0 && sameColor?0:z.brightness??(sameColor?preset?.brightness:100)??100;
    return {...preset,brightness,color:(sameColor&&base)||read||base,periodMs:z.periodMs??preset?.period};
  }
  function gcd(a,b){while(b){const t=a%b;a=b;b=t;}return a;}
  function paintSlotActions(){
    const row=bound.querySelector('[data-slot-actions]');
    row.hidden=!active.slot;
    if(row.hidden)return;
    const save=row.querySelector('[data-slot-save]'), cancel=row.querySelector('[data-slot-cancel]');
    save.textContent=writingSlot?'Сохранение…':'Сохранить в слот '+active.slot;
    save.disabled=cancel.disabled=zoneLocked || latest.size===0;
    save.onclick=()=>{
      if(save.disabled || busy || !active.slotWritable || writingSlot)return;
      const zones={};
      for(const [index,edit] of latest){
        const {effect,color,periodMs,brightness}=edit;
        zones[index]={effect,color,periodMs,brightness};
      }
      writingSlot=true;
      action('bindingsSlotLights',{deviceKey:device,slot:active.slot,revision:active.slotRevision,zones});
    };
    cancel.onclick=()=>{
      if(busy)return;
      latest.clear();remembered.clear();draft=null;linked=false;redraw();
    };
  }
  function redraw(){
    const $=s=>bound.querySelector(s), selected=active.zones.find(z=>z.index===zone)||active.zones[0];
    $('[data-zone-settings]').hidden=!selected;
    if(selected)redrawZones($,selected);
    paintSlotActions();
    drawDiagram();
  }
  function redrawZones($,selected){
    zone=selected.index;
    const controls=$('.g502-zone-buttons');
    const topology=JSON.stringify(active.zones.map(z=>[z.index,z.name]));
    if(controls.dataset.topology!==topology){
      controls.replaceChildren(...active.zones.map(z=>{
        const b=document.createElement('button');b.type='button';b.className='btn';b.dataset.zone=z.index;b.textContent=z.name;
        b.onclick=()=>chooseZone(z.index,false);return b;
      }));
      controls.dataset.topology=topology;
    }
    for(const button of controls.children){
      const selected=Number(button.dataset.zone)===zone;
      button.classList.toggle('active',selected);button.setAttribute('aria-pressed',String(selected));button.disabled=zoneLocked;
    }
    const isMusic=!!preview?.music && !active.slot;
    $('.g502-music').hidden=!isMusic;
    $('.g502-light-form').hidden=isMusic;
    const link=$('[data-link]');
    link.checked=isMusic?musicLinked:linked;link.disabled=zoneLocked;link.parentElement.hidden=active.zones.length<2;
    const errorEl=$('[data-write-error]'),failed=writeErrors.get(zone);
    errorEl.hidden=!failed;errorEl.querySelector('span').textContent=failed||'';
    errorEl.querySelector('button').onclick=()=>{
      const retry=latest.get(zone);
      if(retry)queue(retry,0);
      errorEl.hidden=!writeErrors.has(zone);
    };
    if(isMusic){
      $('[data-saved-note]').hidden=true;
      musicControls($,selected,link);
      return;
    }
    const targets=linked?active.zones:[selected], names=available(selected).filter(n=>targets.every(z=>available(z).includes(n)));
    const saved=active.savedZones?.[zone];
    const note=$('[data-saved-note]');
    note.hidden=!saved || !!selected.effect || !!active.frameModes?.[zone];
    note.textContent=note.hidden?'':'Показаны настройки, сохранённые в Центре.';
    if(!draft){
      const local=latest.get(zone),name=local?.effect||now(selected);
      const preset=saved?.effectPresets?.[name]||(saved?.effect===name?saved:null);
      draft=makeDraft(name,local||livePreset(selected,name,preset),saved?.color||selected.color);
    }
    const effect=names.includes(draft.name)?draft.name:'';
    const normal=names.filter(name=>name!=='off');
    const on=!!effect && effect!=='off';
    const power=$('#g502NormalToggle');
    // Unknown device modes must remain untouched until the user picks a card.
    const canToggle=names.includes('off') && normal.length>0 && (!!effect || draft.name==='music');
    power.parentElement.hidden=!canToggle;
    power.disabled=zoneLocked || !canToggle;
    power.classList.toggle('on',on);power.setAttribute('aria-checked',String(on));
    const choose=name=>{
      if(zoneLocked||!names.includes(name)||name===effect)return;
      if(on){
        remembered.set(zone+':'+effect,{color:draft.color,brightness:draft.brightness,period:draft.period,screenArea:{...draft.area}});
        if(name==='off')for(const z of targets)remembered.set(z.index+':lastNormal',effect);
      }
      const preset=remembered.get(zone+':'+name)||saved?.effectPresets?.[name]||(saved?.effect===name?saved:null);
      draft=makeDraft(name,preset,!on && name==='fixed'?'#ffb400':draft.color);
      redraw();submitZone(0);
    };
    power.onclick=()=>{
      const resume=remembered.get(zone+':lastNormal')||saved?.normalEffect;
      choose(on?'off':normal.includes(resume)?resume:normal.includes('fixed')?'fixed':normal[0]);
    };
    const cards=canToggle?normal:names;
    paintEffectCards($('#g502NormalModes'),cards.map(name=>[name,labels[name],name]),effect,zoneLocked,choose);
    const color=$('[data-color]');
    const bright=$('[data-brightness]'),brightValue=$('[data-brightness-row] output');
    const usesBrightness=!!effect&&effect!=='off';
    $('[data-brightness-row]').hidden=!usesBrightness;
    bright.disabled=zoneLocked||!usesBrightness||effect==='cycle'&&targets.some(z=>!numbers(z,'cycle')?.nativeIntensity&&(active.slot||!numbers(z,'fixed')));
    bright.value=draft.brightness;brightValue.value=bright.value+' %';
    bright.title=usesBrightness&&bright.disabled&&!zoneLocked?'Мышь не поддерживает регулировку яркости этой зоны.':'';
    const usesColor=['fixed','breathing'].includes(effect);
    $('[data-color-row]').hidden=!usesColor;
    const period=$('[data-period]');
    const steps=targets.map(z=>numbers(z,effect)?.periodStep||
      (effect==='cycle'&&draft.brightness>0&&draft.brightness<100&&!numbers(z,'cycle')?.nativeIntensity&&numbers(z,'fixed')?1:0));
    const usesPeriod=['cycle','breathing'].includes(effect)&&steps.every(s=>s>0);
    const step=usesPeriod?steps.reduce((a,b)=>a/gcd(a,b)*b,1):1;
    const min=effect==='cycle'?Math.ceil(256/step)*step:step;
    let ms=draft.period;
    if(!draft.userPeriod)ms=Math.min(Math.floor(65535/step)*step,Math.max(min,Math.round((ms||3000)/step)*step));
    period.min=min;period.max=65535;period.step=step;period.value=ms;
    period.disabled=zoneLocked||!usesPeriod;$('[data-period-row]').hidden=!usesPeriod;
    const usesScreen=effect==='screen';
    const area=draft.area, cropValues=[...bound.querySelectorAll('[data-crop-n]')];
    const validCrop=()=>Number.isInteger(area.x)&&Number.isInteger(area.y)&&Number.isInteger(area.width)&&Number.isInteger(area.height)&&
      area.x>=0&&area.y>=0&&area.width>0&&area.height>0&&area.x+area.width<=100&&area.y+area.height<=100;
    const validMonitor=()=>!area.monitor||active.monitors?.some(m=>m.id===area.monitor);
    submitZone=delay=>{
      if(!effect||(usesPeriod&&!period.checkValidity())||(usesScreen&&(!validCrop()||!validMonitor())))return;
      const request={deviceKey:device,profileId,zone:linked?-1:zone,effect,color:hex(draft.color),brightness:draft.brightness,periodMs:usesPeriod?Number(period.value):0};
      if(usesScreen)request.screenArea={...area};
      musicLinked=false;
      queue(request,delay);
    };
    const swatches=$('.g502-color-palette');
    if(!swatches.childElementCount)for(const value of palette){
      const button=document.createElement('button');button.type='button';button.title=value.toUpperCase();button.style.backgroundColor=value;
      button.dataset.rgb=value;button.setAttribute('aria-label','Цвет '+button.title);swatches.append(button);
    }
    const markSwatches=()=>{for(const button of swatches.children){
      button.disabled=zoneLocked;button.setAttribute('aria-pressed',String(button.dataset.rgb===draft.color));}};
    markSwatches();
    const updateColor=value=>{draft.color=value;markSwatches();submitZone(75);};
    bindColor(color,hex(draft.color),updateColor);
    swatches.onclick=e=>{const value=e.target.closest('button')?.dataset.rgb;if(!value||zoneLocked)return;
      draft.color=value;bindColor(color,value,updateColor);markSwatches();submitZone(0);};
    $('[data-screen-row]').hidden=!usesScreen;
    if(usesScreen)screenControls($,area,cropValues,()=>submitZone(90));
    else for(const field of cropValues)field.disabled=true;
    link.onchange=()=>{linked=link.checked;redraw();if(linked)submitZone(0);};
    bright.oninput=()=>{draft.brightness=bright.valueAsNumber;brightValue.value=bright.value+' %';redraw();submitZone(75);};
    period.oninput=()=>{draft.userPeriod=true;draft.period=period.value;submitZone(120);};
    $('.g502-light-form').onsubmit=e=>e.preventDefault();
  }
  // A music edit is either a staged choice or a live update. Navigating here
  // or picking a zone on the diagram never starts a capture or writes a colour.
  function musicEnabled(z){
    const pending=writeErrors.has(z.index)?null:latest.get(z.index);
    return (pending?.effect||now(z))==='music';
  }
  function musicEdit(z){
    const saved=active.savedZones?.[z.index];
    const original=remembered.get(z.index+':music') || (saved?.effect==='music'?saved:saved?.effectPresets?.music);
    const settings={...defaultMusic};
    for(const key of Object.keys(settings))if(original?.music?.[key]!=null)settings[key]=original.music[key];
    return {color:hex(original?.color||'#ffb400'),brightness:original?.brightness??100,music:settings};
  }
  function musicControls($,selected,link){
    const enabled=musicEnabled(selected),edit=musicEdit(selected),settings=edit.music;
    const targets=musicLinked?active.zones:[selected];
    const canPlay=z=>!!numbers(z,'fixed');
    const unavailable=zoneLocked||!targets.every(canPlay);
    const power=$('#g502MusicToggle');
    power.disabled=unavailable;
    power.classList.toggle('on',enabled);
    power.setAttribute('aria-checked',String(enabled));
    const apply=(delay,turnOn=false,source=edit)=>{
      if(unavailable)return;
      const request={deviceKey:device,profileId,zone:musicLinked?-1:zone,effect:'music',
        color:source.color,brightness:source.brightness,periodMs:0,music:{...source.music}};
      for(const z of musicLinked?active.zones:[selected])remembered.set(z.index+':music',request);
      if(!enabled&&!turnOn)return;
      draft=null;linked=false;
      // Collapse a continuous slider or colour gesture before reopening capture.
      if(delay&&timer){clearTimeout(timer);timer=0;}
      queue(request,delay);
    };
    power.onclick=()=>{
      if(unavailable)return;
      if(enabled){
        // A linked pair may have used two different normal effects before music.
        for(const z of targets)restoreOrdinary(z);
        draft=null;
      }else apply(0,true);
      redraw();
    };
    link.disabled=zoneLocked||!active.zones.every(canPlay);
    link.onchange=()=>{
      musicLinked=link.checked;
      // When linking from an unlit zone, continue the music already playing on the other one.
      const playing=musicLinked && !enabled && active.zones.find(musicEnabled);
      if(playing)apply(0,true,musicEdit(playing));
      else apply(0);
      redraw();
    };
    paintEffectCards($('#g502MusicModes'),window.medvedMusicModes,settings.mode,unavailable,
      mode=>{settings.mode=mode;apply(0);redraw();});
    for(const [key,rainbow] of [['color','rainbow'],['background','backgroundRainbow']]){
      const source=key==='color'?edit:settings;
      const input=$('[data-g502-color="'+key+'"]'),all=$('[data-g502-rainbow="'+rainbow+'"]');
      all.checked=settings[rainbow];all.disabled=unavailable;
      all.onchange=()=>{settings[rainbow]=all.checked;apply(0);};
      bindColor(input,source[key],value=>{
        source[key]=value;settings[rainbow]=all.checked=false;apply(90);
      });
      input.disabled=input.previousElementSibling.disabled=unavailable;
    }
    for(const input of bound.querySelectorAll('[data-g502-range]')){
      const key=input.dataset.g502Range,source=key==='brightness'?edit:settings;
      input.disabled=unavailable;input.value=source[key];
      const show=()=>{input.nextElementSibling.value=input.value+(key==='speed'?'/6':' %');};
      show();
      input.oninput=()=>{source[key]=input.valueAsNumber;show();apply(100);};
      input.onchange=()=>{if(timer)schedule(0);};
    }
  }
  function restoreOrdinary(z){
    const saved=active.savedZones?.[z.index];
    const normal=saved?.effect==='music'?saved.normalEffect:saved?.effect;
    const effect=available(z).includes(normal)?normal:'fixed';
    const preset=remembered.get(z.index+':'+effect) || (saved?.effect===effect?saved:saved?.effectPresets?.[effect]);
    const request={deviceKey:device,profileId,zone:z.index,effect,
      color:hex(preset?.color||'#ffb400'),brightness:preset?.brightness??100,periodMs:preset?.periodMs??preset?.period??0};
    if(effect==='screen')request.screenArea=preset?.screenArea||null;
    queue(request,0);
  }
  function screenControls($,area,fields,validate){
    const monitors=active.monitors||[], display=$('[data-monitor]'), mode=$('[data-area-mode]'), map=$('.g502-crop-map');
    display.replaceChildren(new Option('Основной монитор',''),...monitors.map(m=>new Option(m.name+' · '+m.width+' × '+m.height,m.id)));
    if(area.monitor&&!monitors.some(m=>m.id===area.monitor))display.add(new Option('Монитор отключён',area.monitor));
    display.value=area.monitor;display.disabled=zoneLocked;mode.disabled=zoneLocked;
    const footprint=()=>{
      const selected=monitors.find(m=>area.monitor?m.id===area.monitor:m.primary);
      map.style.aspectRatio=selected&&selected.width>0&&selected.height>0?selected.width+'/'+selected.height:'16/9';
      const highlight=map.firstElementChild;
      highlight.style.left=area.x+'%';highlight.style.top=area.y+'%';highlight.style.width=area.width+'%';highlight.style.height=area.height+'%';
    };
    const changeRect=(x,y,width,height)=>{
      Object.assign(area,{x,y,width,height});
      for(const field of fields)field.value=area[field.dataset.cropN];
      footprint();validate();
    };
    mode.value=area.x===0&&area.y===0&&area.width===100&&area.height===100?'all':'custom';
    const showRect=()=>{
      const custom=mode.value==='custom';$('[data-crop]').hidden=!custom;
      for(const field of fields){field.disabled=zoneLocked||!custom;field.value=area[field.dataset.cropN];}
      footprint();
    };
    showRect();
    display.onchange=()=>{area.monitor=display.value;footprint();validate();};
    mode.onchange=()=>{if(mode.value==='all')changeRect(0,0,100,100);else changeRect(40,40,20,20);showRect();};
    for(const field of fields)field.oninput=()=>{area[field.dataset.cropN]=field.valueAsNumber;footprint();validate();};
    const point=e=>{
      const rect=map.getBoundingClientRect();
      const pct=(n,total)=>Math.max(0,Math.min(100,Math.round(100*n/total)));
      return [pct(e.clientX-rect.left,rect.width),pct(e.clientY-rect.top,rect.height)];
    };
    let start=null;
    map.onpointerdown=e=>{if(zoneLocked||e.button!==0||start)return;e.preventDefault();start=point(e);map.setPointerCapture(e.pointerId);dragging=true;};
    map.onpointermove=e=>{
      if(!start||!map.hasPointerCapture(e.pointerId))return;
      const [x,y]=point(e),left=Math.min(99,start[0],x),top=Math.min(99,start[1],y);
      changeRect(left,top,Math.max(1,Math.max(start[0],x)-left),Math.max(1,Math.max(start[1],y)-top));
    };
    map.onpointerup=e=>{if(start&&map.hasPointerCapture(e.pointerId)){map.onpointermove(e);map.releasePointerCapture(e.pointerId);}start=null;dragging=false;};
    map.onlostpointercapture=map.onpointercancel=()=>{start=null;dragging=false;};
  }
  function paint(container,state,pending,send,error,options){
    if(!container)return;
    if(!state?.deviceKey||!state.zones?.length){
      container.hidden=true;
      if(bound||device||preview?.mouse?.deviceKey!==options?.mouse?.deviceKey||!options?.mouse?.connected)reset();
      preview=options;drawDiagram();return;
    }
    container.hidden=false;
    if(bound!==container||device!==state.deviceKey||profileId!==(state.profileId||null)||
        active?.slot!==state.slot || (state.slot && active?.slotRevision!==state.slotRevision)){
      reset();bound=container;device=state.deviceKey;profileId=state.profileId||null;zone=state.zones[0]?.index??0;linked=false;
      musicLinked=!state.slot && state.zones.length>1 && state.zones.every(z=>{
        const scene=state.savedZones?.[z.index];
        return scene?.effect==='music' && scene.music?.sync;
      });
      container.innerHTML=template;container.classList.add('g502-light-panel');
    }
    if(writingSlot && !pending){
      writingSlot=false;
      if(!error){latest.clear();remembered.clear();draft=null;}
    }
    const tabChanged=preview?.music!==options?.music;
    preview=options;
    const externallyOwned=preview?.windowsActive||preview?.windowsKnown===false;
    if(externallyOwned){
      clearTimeout(timer);timer=0;liveEdits=[];latest.clear();draft=null;
      closeColor();
    }
    const sameState=active===state, completed=!!inFlight&&!pending;
    if(completed){
      for(const z of state.zones)if(latest.get(z.index)===inFlight){
        if(error)writeErrors.set(z.index,error);else writeErrors.delete(z.index);
      }
      inFlight=null;
    }
    if(!state.slot && pending==='read'&&!colorEdit&&!liveEdits.length&&!inFlight){latest.clear();remembered.clear();writeErrors.clear();draft=null;}
    const focused=document.activeElement,editingInvalid=completed && !error && bound.contains(focused) &&
      focused.matches('input[type=number],.g502-color-field input') && !focused.checkValidity();
    if(!pending && !liveEdits.length && !dragging && !colorEdit && !editingInvalid && (!sameState || error))draft=null;
    active=state;action=send;busy=!!pending;zoneLocked=externallyOwned||(busy&&pending!=='setLight')||!!(state.slot&&!state.slotWritable);
    // Keep active pointer gestures and color inputs in place across readbacks.
    if((tabChanged || !(sameState && pending==='setLight')) && !dragging && !colorEdit)redraw();
    else drawDiagram();
    if(completed||!busy)schedule(0);
  }
  return {paint,reset,hasSlotDraft,paintEffectCards};
})();
