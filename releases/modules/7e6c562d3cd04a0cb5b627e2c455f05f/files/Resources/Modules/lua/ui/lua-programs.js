// Both builders use the same catalog. A selection never creates a mouse profile.
window.medvedLuaApps=(()=>{
  'use strict';
  let serial=0,busy=false;
  function valid(app){
    return !!app && typeof app.id==='string' && /^[0-9a-f]{32}$/.test(app.id) &&
      typeof app.name==='string' && !!app.name.trim() && typeof app.path==='string' && !!app.path &&
      !/[\x00-\x1f\x7f]/.test(app.name+app.path);
  }
  function command(app){
    if(!valid(app))throw Error('Выберите программу для запуска.');
    return 'LaunchProgram("'+app.id+'")';
  }
  const fileLabel=path=>String(path||'').split(/[\\/]/).pop().replace(/\.exe$/i,'');
  function appIdentity(item,fallback){
    const el=(tag,text,className)=>{
      const node=document.createElement(tag);
      if(text!=null)node.textContent=text;
      if(className)node.className=className;
      return node;
    };
    const text=item?.name||fallback||fileLabel(item?.path),wrap=el('span',null,'g502-app-identity');
    let icon;
    if(typeof item?.icon==='string' && item.icon.startsWith('data:image/png;base64,')){
      icon=el('img');icon.src=item.icon;icon.alt='';icon.loading='lazy';icon.decoding='async';
    }else{
      icon=el('span',text.slice(0,1).toUpperCase(),'g502-app-fallback');icon.setAttribute('aria-hidden','true');
    }
    wrap.append(icon,el('span',text));return wrap;
  }
  function pick(initial,owner){
    if(busy||!owner?.isConnected)return Promise.resolve(null);
    const bridge=window.chrome?.webview;
    const requestId=serial=serial>=2147483647?1:serial+1;
    const dialog=document.createElement('dialog');
    dialog.className='g502-app-picker lua-app-picker';
    dialog.setAttribute('aria-labelledby','luaAppTitle');
    dialog.innerHTML=
      '<h3 id="luaAppTitle">Запустить программу</h3>'+
      '<input type="search" class="field" placeholder="Поиск по названию или пути" aria-label="Поиск по названию или пути">'+
      '<p class="g502-app-picker-status" role="status"></p>'+
      '<div class="g502-app-picker-list" role="radiogroup" aria-label="Установленные приложения"></div>'+
      '<div class="g502-app-picker-foot"><button type="button" class="btn lua-exe">Выбрать EXE</button>'+
      '<div class="g502-app-picker-tools"><button type="button" class="btn lua-cancel">Отмена</button>'+
      '<button type="button" class="btn active lua-accept" disabled>Выбрать</button></div></div>';
    const q=s=>dialog.querySelector(s),search=q('input'),list=q('.g502-app-picker-list'),note=q('p'),
      browse=q('.lua-exe'),cancel=q('.lua-cancel'),accept=q('.lua-accept');
    const rows=[],byPath=String(initial?.path||'').toLowerCase();
    let loading=true,saving=false,closed=false,selected=-1,visible=[],listError='';
    return new Promise(resolve=>{
      busy=true;
      function post(action,index){
        bridge.postMessage({command:'luaPrograms',requestId,action,index});
      }
      function close(app=null){
        if(closed)return;
        closed=true;busy=false;observer.disconnect();
        bridge?.removeEventListener('message',receive);
        if(dialog.open)dialog.close();
        dialog.remove();
        try{post('close');}catch{}
        resolve(app);
      }
      const observer=new MutationObserver(()=>{
        if(!owner.isConnected||!owner.getClientRects().length)close();
      });
      function update(){
        search.disabled=browse.disabled=list.inert=saving;
        accept.disabled=saving||!visible.includes(selected);
        note.textContent=saving?'Выбор программы…':loading?'Поиск установленных приложений…':
          listError||(visible.length?'':search.value.trim()?'Совпадений нет.':'Установленные приложения не найдены.');
      }
      function render(){
        const term=search.value.trim().toLowerCase(),content=document.createDocumentFragment();
        visible=[];
        rows.forEach((app,index)=>{
          const matches=!term||app.search.includes(term);
          if(matches)visible.push(index);
          if(app.row){
            if(app.row.hidden===matches)app.row.hidden=!matches;
            return;
          }
          const label=document.createElement('label'),check=document.createElement('input');
          check.type='radio';check.name='lua-program';check.checked=selected===index;
          check.setAttribute('aria-label',app.name);label.title=app.path;
          const entry=document.createElement('span'),path=document.createElement('small');
          entry.className='g502-app-picker-entry';path.textContent=app.path;
          entry.append(appIdentity(app),path);
          app.row=label;label.hidden=!matches;label.append(check,entry);content.append(label);
          check.onchange=()=>{selected=index;update();};
          label.ondblclick=()=>choose('choose',index);
        });
        if(content.childElementCount)list.append(content);
        list.scrollTop=0;update();
        if(!term&&selected>=0)rows[selected]?.row?.scrollIntoView({block:'nearest'});
      }
      function choose(action,index){
        if(saving||closed||action==='choose'&&!visible.includes(index))return;
        saving=true;update();
        try{post(action,index);}catch{saving=false;update();note.textContent='Нет связи с Центром управления.';}
      }
      function receive(event){
        const msg=event.data;
        if(closed||msg?.command!=='luaPrograms'||msg.requestId!==requestId)return;
        const data=msg.data;
        if(msg.action==='list'){
          if(data.rows){
            for(const app of data.rows){
              if(byPath&&app.path.toLowerCase()===byPath)selected=rows.length;
              rows.push({...app,search:(app.name+' '+app.path).toLowerCase()});
            }
            return;
          }
          loading=false;listError=data.error||'';render();return;
        }
        if(data.program&&valid(data.program)){close(data.program);return;}
        saving=false;update();
        if(!data.cancelled)note.textContent=data.error||'Не удалось выбрать программу.';
      }
      search.oninput=render;
      dialog.onkeydown=e=>{
        if(e.key!=='Enter'||e.isComposing||e.target.closest('button'))return;
        e.preventDefault();choose('choose',visible.includes(selected)?selected:visible[0]);
      };
      accept.onclick=()=>choose('choose',selected);
      browse.onclick=()=>choose('browse');
      cancel.onclick=()=>close();
      dialog.oncancel=e=>{e.preventDefault();close();};
      dialog.onclose=()=>close();
      document.body.append(dialog);
      for(let n=owner;n;n=n.parentElement)observer.observe(n,{childList:true,attributes:true,attributeFilter:['open','hidden']});
      dialog.showModal();search.focus();update();
      try{bridge.addEventListener('message',receive);post('list');}
      catch{loading=false;listError='Нет связи с Центром управления.';update();}
    });
  }

  // A reference example becomes runnable only after the user chooses a local target.
  function guide(box,code,actions,button,copy,insert){
    let app=null;
    const select=button('Выбрать программу',async()=>{
      const next=await pick(app,box);
      if(!next||!box.isConnected)return;
      app=next;code.textContent=command(app);select.textContent=app.name;select.title=app.path;
      copyButton.disabled=insertButton.disabled=false;
    });
    const copyButton=button('Копировать',()=>copy(code.textContent,code));
    const insertButton=button('Вставить в редактор',()=>insert(code.textContent));
    copyButton.disabled=insertButton.disabled=true;
    actions.append(select,copyButton,insertButton);
  }
  return Object.freeze({valid,command,pick,guide,fileLabel,appIdentity});
})();
