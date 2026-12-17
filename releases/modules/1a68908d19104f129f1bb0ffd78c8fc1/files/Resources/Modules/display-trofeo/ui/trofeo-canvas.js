// The editor stays in landscape. A vertical display uses the same readings and
// widgets on a 480 × 1280 logical surface inside a 1280 × 480 JPEG.
window.trofeoCanvas = (() => {
  'use strict';
  if(window.medvedModules?.display===false)return;
  const W = 1280, H = 480, TAU = Math.PI * 2;
  const ink = '#fff6e8', muted = '#d1c4b5', danger = '#ff886d', line = '#f9d5a333';
  const font = '"Segoe UI", sans-serif';
  const widgets = Object.freeze({
    clock:'Время', analog:'Аналоговые часы', date:'Дата', weekday:'День недели', weather:'Погода',
    cpu:'Загрузка CPU', cpuTemp:'Температура CPU', cpuMHz:'Частота CPU', cpuPower:'Мощность CPU',
    gpu:'Загрузка GPU', gpuTemp:'Температура GPU', gpuMHz:'Частота GPU', gpuPower:'Мощность GPU',
    ram:'Оперативная память', ramUsed:'Занято ОЗУ', ramTotal:'Объём ОЗУ',
    vramUsed:'Занято видеопамяти', vramTotal:'Объём видеопамяти',
    disk:'Системный диск', diskRead:'Чтение диска', diskWrite:'Запись на диск',
    up:'Отправка', down:'Получение', fan:'Вентилятор', pump:'Помпа',
    fps:'FPS', frameMs:'Время кадра', uptime:'Время работы',
    battery:'Заряд мыши', dpi:'DPI', mouseProfile:'Профиль мыши', kdProfile:'Профиль клавиатуры',
    mic:'Микрофон', volume:'Громкость', track:'Композиция', artist:'Исполнитель',
    logo:'Логотип', cover:'Обложка'
  });
  const units = {
    cpu:'%', ram:'%', gpu:'%', disk:'%', volume:'%', battery:'%',
    cpuTemp:'°C', gpuTemp:'°C', cpuPower:'Вт', gpuPower:'Вт', cpuMHz:'МГц', gpuMHz:'МГц',
    ramUsed:'ГБ', ramTotal:'ГБ', vramUsed:'ГБ', vramTotal:'ГБ',
    fan:'об/мин', pump:'об/мин', frameMs:'мс', down:'Мбит/с', up:'Мбит/с',
    diskRead:'МБ/с', diskWrite:'МБ/с'
  };
  const fractional = new Set(['frameMs','ramUsed','ramTotal','vramUsed','vramTotal','diskRead','diskWrite','down','up']);
  const scales = {cpuMHz:6000,gpuMHz:4000,cpuPower:250,gpuPower:500,fan:3000,pump:5000,
    fps:240,frameMs:50,dpi:25600,up:1000,down:1000,diskRead:4000,diskWrite:4000};
  const dayFormat = new Intl.DateTimeFormat('ru-RU',{weekday:'long'});
  const dateFormat = new Intl.DateTimeFormat('ru-RU',{day:'numeric', month:'long'});
  const histories = new WeakMap();
  const clamp = (x,lo=0,hi=1) => Math.min(hi,Math.max(lo,x));
  const colour = (s,fallback) => /^#[0-9a-f]{6}$/i.test(s) ? s : fallback;
  // One 12-second HSV cycle, with a bright floor for legible text on a dark panel.
  // Keep the #rrggbb form so translucent fills can append their own alpha byte.
  function rainbowAt(ms) {
    const hue=(ms%12000)/2000;
    const channel=offset=>{
      const k=(hue+offset)%6;
      return Math.round(255-153*clamp(Math.min(k,4-k))).toString(16);
    };
    return '#'+channel(5)+channel(3)+channel(1);
  }
  const pad = x => String(x).padStart(2,'0');
  const time = d => pad(d.getHours()) + ':' + pad(d.getMinutes());
  const temperature = key => key === 'cpuTemp' || key === 'gpuTemp';
  const plain = (s, fallback='—') => typeof s === 'string' && s.trim() ? s.trim() : fallback;
  function value(key, v, now) {
    if(key === 'clock') return time(now);
    if(key === 'date') return dateFormat.format(now);
    if(key === 'weekday') {
      const s = dayFormat.format(now);
      return s[0].toUpperCase()+s.slice(1);
    }
    if(key === 'volume' && v.muted === true) return 'Без звука';
    const n = v[key];
    if(!Number.isFinite(n)) return plain(n);
    if(key === 'uptime') return Math.floor(n/3600)+' ч '+pad(Math.floor(n/60)%60)+' мин';
    const digits = fractional.has(key) && n < 100 ? 1 : 0;
    return n.toFixed(digits).replace('.',',') + (units[key] ? ' '+units[key] : '');
  }
  function scale(key, v) {
    if(key === 'ramUsed' && v.ramTotal > 0) return v.ramTotal;
    if(key === 'vramUsed' && v.vramTotal > 0) return v.vramTotal;
    return scales[key] || 100;
  }
  function sample(canvas, v, t) {
    let s = histories.get(canvas);
    if(!s) {
      s = {last:-Infinity, series:Object.create(null), pulses:[], bass:0, prev:0, flash:0, onset:-Infinity};
      histories.set(canvas,s);
    }
    // At most one sample per second. Missing readings leave gaps in the graph.
    if(t-s.last >= 1000) {
      if(t-s.last > 8000) s.series = Object.create(null);
      s.last=t;
      for(const key of Object.keys(widgets)) {
        const n=v[key], valid=Number.isFinite(n);
        if(!valid && !s.series[key]) continue;
        const points=s.series[key] || (s.series[key]=[]);
        points.push(valid ? n : null);
        if(points.length > 60) points.shift();
      }
    }
    return s;
  }
  function rect(c,x,y,w,h,r,fill,border) {
    if(w <= 0 || h <= 0) return;
    r = Math.min(r,w/2,h/2);
    c.beginPath(); c.moveTo(x+r,y);
    c.arcTo(x+w,y,x+w,y+h,r); c.arcTo(x+w,y+h,x,y+h,r);
    c.arcTo(x,y+h,x,y,r); c.arcTo(x,y,x+w,y,r); c.closePath();
    if(fill) { c.fillStyle=fill; c.fill(); }
    if(border) { c.strokeStyle=border; c.lineWidth=1.5; c.stroke(); }
  }
  function rule(c,x,y,x2,y2,color=line,width=1.5) {
    c.beginPath(); c.moveTo(x,y); c.lineTo(x2,y2);
    c.lineWidth=width; c.strokeStyle=color; c.stroke();
  }
  function arc(c,x,y,r,color,width,s=-Math.PI/2,amount=1) {
    if(r<=0 || amount<=0) return;
    c.beginPath(); c.arc(x,y,r,s,s+TAU*amount);
    c.strokeStyle=color; c.lineWidth=width; c.stroke();
  }
  function glow(c,x,y,r,tint) {
    const g=c.createRadialGradient(x,y,0,x,y,r);
    g.addColorStop(0,tint); g.addColorStop(1,tint.slice(0,7)+'00');
    c.fillStyle=g; c.fillRect(x-r,y-r,2*r,2*r);
  }
  function text(c,s,x,y,size,color=ink,weight=600,align='left',width=0,family=font) {
    s = String(s).replace(/[\r\n]+/g,' ').slice(0,320);
    c.font=weight+' '+size+'px '+family;
    if(width>0) {
      const pixels=c.measureText(s).width;
      if(pixels > width) {
        size = Math.max(size*.66, size*width/pixels);
        c.font=weight+' '+size+'px '+family;
        if(c.measureText(s).width > width) {
          let lo=0, hi=s.length;
          while(lo<hi) {
            const m=Math.ceil((lo+hi)/2);
            if(c.measureText(s.slice(0,m)+'…').width <= width) lo=m;
            else hi=m-1;
          }
          s=s.slice(0,lo)+'…';
        }
      }
    }
    c.textAlign=align; c.textBaseline='middle'; c.fillStyle=color;
    c.fillText(s,x,y);
  }
  function image(c,img,x,y,w,h,crop=false) {
    if(!img || img.complete===false || img.readyState<2) return false;
    const iw=img.videoWidth || img.naturalWidth || img.width;
    const ih=img.videoHeight || img.naturalHeight || img.height;
    if(!(iw>0 && ih>0 && w>0 && h>0)) return false;
    const k=(crop ? Math.max : Math.min)(w/iw,h/ih);
    const dw=iw*k, dh=ih*k;
    c.save();
    if(crop) { c.beginPath(); c.rect(x,y,w,h); c.clip(); }
    try { c.drawImage(img,x+(w-dw)/2,y+(h-dh)/2,dw,dh); }
    catch { return false; }
    finally { c.restore(); }
    return true;
  }
  function meter(c,x,y,w,h,n,a,max=100) {
    rect(c,x,y,w,h,h/2,'#fae3c82b');
    if(Number.isFinite(n) && n>0) rect(c,x,y,w*clamp(n/max),h,h/2,a);
  }
  function graph(c,points,x,y,w,h,a,max) {
    rule(c,x,y+h,x+w,y+h,line);
    if(!points || points.length < 2) return;
    c.beginPath();
    let stroke=false;
    for(let i=0;i<points.length;i++) {
      const n=points[i];
      if(n===null) { stroke=false; continue; }
      const px=x+w-w*(points.length-1-i)/59, py=y+h-h*clamp(n/max);
      if(stroke) c.lineTo(px,py);
      else c.moveTo(px,py);
      stroke=true;
    }
    c.lineWidth=3; c.strokeStyle=a; c.stroke();
  }
  const paths = {
    charging:'M14 2 4 14H11L9 22 20 9H13Z',
    mouse:'M12 2C7 2 5 5 5 10V14C5 19 8 22 12 22S19 19 19 14V10C19 5 17 2 12 2ZM12 6V10',
    keyboard:'M4 5H20Q22 5 22 7V17Q22 19 20 19H4Q2 19 2 17V7Q2 5 4 5ZM6 9h.1M10 9h.1M14 9h.1M18 9h.1M6 12h.1M10 12h.1M14 12h.1M18 12h.1M8 15H16',
    mic:'M9 5a3 3 0 0 1 6 0v6a3 3 0 0 1-6 0ZM5 10v1a7 7 0 0 0 14 0v-1M12 18v4M9 22h6',
    volume:'M3 9H7L12 5V19L7 15H3ZM16 9Q19 12 16 15M19 6Q25 12 19 18',
    note:'M9 17V6L21 3V14M9 17a3.5 2.8 0 1 0-7 0a3.5 2.8 0 1 0 7 0M21 14a3.5 2.8 0 1 0-7 0a3.5 2.8 0 1 0 7 0'
  };
  const icons = new Map();
  function icon(c,id,x,y,size,a) {
    if(!icons.has(id)) icons.set(id,new Path2D(paths[id]));
    c.save(); c.translate(x-size/2,y-size/2); c.scale(size/24,size/24);
    c.lineWidth=1.6; c.strokeStyle=a; c.stroke(icons.get(id)); c.restore();
  }
  // Fit the bolt and percentage together, including compact user-made gauges.
  function chargingValue(c,label,x,y,size,color,accent,width,align='center',family=font) {
    const bolt=Math.min(size*1.08,width*.22), gap=bolt*.14;
    c.font='600 '+size+'px '+family;
    const measured=c.measureText(label).width;
    const factor=Math.min(1,(width-bolt-gap)/Math.max(1,measured));
    const pixels=measured*factor;
    const left=x-(pixels+bolt+gap)*(align==='right'?1:.5);
    icon(c,'charging',left+bolt/2,y,bolt,accent);
    text(c,label,left+bolt+gap,y,size*factor,color,600,'left',0,family);
  }
  const portrait=o=>o.rotation===90 || o.rotation===270;
  // The default backdrop is opaque and independent of the live gauges. Rasterise
  // the two radial gradients once per orientation and fixed accent, never a video.
  const backdrops=new Map();
  function background(c,mode,o,a,w=W,h=H) {
    if(!o.background&&!o.accentAllColors) {
      let entry=backdrops.get(w);
      if(!entry) {
        const surface=document.createElement('canvas');
        surface.width=w; surface.height=h;
        entry={surface,colour:null};
        backdrops.set(w,entry);
      }
      const cached=entry.surface.getContext('2d',{alpha:false});
      if(!cached||cached.isContextLost?.()){
        backdrops.delete(w);
        paintBackground(c,mode,o,a,w,h);
        return;
      }
      if(entry.colour!==a) {
        paintBackground(cached,mode,o,a,w,h);
        entry.colour=a;
      }
      c.drawImage(entry.surface,0,0);
      return;
    }
    paintBackground(c,mode,o,a,w,h);
  }
  function paintBackground(c,mode,o,a,w,h) {
    const bg=c.createLinearGradient(0,0,w,h);
    bg.addColorStop(0,'#241f1b'); bg.addColorStop(.52,'#151311'); bg.addColorStop(1,'#211b16');
    c.fillStyle=bg; c.fillRect(0,0,w,h);
    if(image(c,o.background,0,0,w,h,w===W)) {
      if(mode!=='custom') { c.fillStyle='#0d0a08b5'; c.fillRect(0,0,w,h); }
    } else {
      glow(c,w/2,-50,560,a+'19');
      glow(c,w/2-30,h+50,350,a+'0d');
    }
  }
  // Factory layouts and edited layers use the same live painters. Only the geometry
  // and a stable ID go to the editor. Each orientation has its own native positions.
  const layouts={home:[],monitor:[],game:[],media:[],music:[],clock:[]};
  const parts=new Map();
  function defineLayouts(vertical) {
    function add(mode,id,name,[x,y,w,h],needs,paint,legacy=false) {
      const part=mode+'-'+id;
      if(vertical) {
        parts.get(part).vertical={x,y,w,h,paint};
        return;
      }
      const base=Object.freeze({key:'stock',part,name,x,y,w,h,needs:Object.freeze(needs)});
      if(!legacy)layouts[mode].push(base);
      parts.set(part,{base,paint});
    }
    function divider(mode,id,name,x,y,x2,y2,legacy=false) {
      const box=x===x2?[x-8,y,16,y2-y]:[x,y-8,x2-x,16];
      add(mode,id,name,box,[],(c,v,now,a,o,s,t,tint)=>rule(c,x,y,x2,y2,tint||line),legacy);
    }
    for(const mode of ['home','game']) {
      const left=vertical?34:0;
      ['cpu','gpu','ram'].forEach((key,i)=>{
        const x=42+left,y=77+139*i+(vertical?400:0);
        add(mode,key,key.toUpperCase()+' · график',[x-6,y-30,340,130],key==='ram'?[key,'history']:[key,key+'Temp','history'],(c,v,now,a,o,s)=>{
          const temp=v[key+'Temp'];
          text(c,key.toUpperCase(),x,y,30,muted);
          if(Number.isFinite(temp))text(c,Math.round(temp)+' °C',x+104,y,25,temp>=90?danger:a);
          text(c,value(key,v,now),x+328,y,42,ink,650,'right',122);
          meter(c,x,y+39,328,8,v[key],a);
          graph(c,s.series[key],x,y+65,328,29,a,100);
        });
      });
      const x=vertical?76:910;
      if(mode==='home') {
        [['mouse','Мышь','battery'],['keyboard','Клавиатура','kdProfile'],['weather','Погода','weather'],['mic','Микрофон','mic']].forEach(([id,label,key],i)=>{
          // Retain the former microphone slot for imported templates only.
          const y=65+Math.min(i,2)*137+(vertical?855:0);
          add(mode,id,label,[x-7,y-23,340,110],i===0?['battery','dpi']:[key],(c,v,now,a)=>{
            if(id==='weather'){
              homeWeather(c,v,a,x,y);
              return;
            }
            icon(c,id,x+15,y,35,a);
            text(c,label,x+47,y,24,muted);
            if(i===0) {
              const percent=value('battery',v,now);
              if(v.mouseCharging)chargingValue(c,percent,x+326,y,31,ink,a,158,'right');
              else text(c,percent,x+326,y,31,Number.isFinite(v.battery)&&v.battery<=10?danger:ink,600,'right',118);
              text(c,value('dpi',v,now)+' DPI',x,y+57,41,ink,650,'left',326);
            } else {
              const state=value(key,v,now);
              text(c,i===1&&/^[IV1-3]+$/.test(state)?'Профиль '+state:state,x,y+57,37,ink,600,'left',326);
            }
          },id==='mic');
          if(i<2)divider(mode,'row'+i,'Линия под «'+label+'»',x,y+101,x+326,y+101);
        });
      } else {
        [['Чувствительность','dpi'],['Профиль мыши','mouseProfile'],['Профиль клавиатуры','kdProfile']].forEach(([name,key],i)=>{
          const y=64+i*136+(vertical?855:0);
          add(mode,key,name,[x-6,y-23,344,112],[key],(c,v,now,a,o,s,t,tint)=>{
            text(c,name,x,y,25,muted);
            text(c,value(key,v,now)+(i===0?' DPI':''),x,y+59,40,tint||(i===0?a:ink),650,'left',332);
          });
          if(i<2)divider(mode,'row'+i,'Линия под «'+name+'»',x,y+104,x+326,y+104);
        });
      }
      for(let j=0;j<2;j++) {
        const x=j?870:410,y=j?871:439;
        divider(mode,'column'+j,j?'Правая линия':'Левая линия',...(vertical?[40,y,440,y]:[x,40,x,440]));
      }
    }
    const cx=vertical?240:640;
    add('home','logo','Логотип',[cx-104,45,208,69],[],(c,v,now,a,o)=>image(c,o.logo,cx-104,45,208,69));
    add('home','time','Время',[cx-204,126,408,154],['clock'],(c,v,now,a,o,s,t,tint)=>text(c,time(now),cx,207,135,tint||ink,600,'center',407));
    add('home','progress','Ход часа',[cx-130,289,260,16],['second'],(c,v,now,a)=>
      meter(c,cx-130,295,260,4,(now.getSeconds()+now.getMinutes()*60)/3600,a,1));
    add('home','weekday','День недели',[cx-195,323,390,50],['weekday'],(c,v,now,a)=>text(c,value('weekday',v,now),cx,348,35,a,600,'center',390));
    add('home','date','Дата и год',[cx-206,381,412,42],['date'],(c,v,now,a,o,s,t,tint)=>
      text(c,dateFormat.format(now)+' '+now.getFullYear(),cx,402,30,tint||muted,400,'center'));
    add('game','fps','FPS',[cx-207,42,414,240],['fps'],(c,v,now,a)=>{
      text(c,'FPS',cx,65,33,a,700,'center');
      text(c,value('fps',v,now),cx,185,167,ink,700,'center',409);
    });
    add('game','graph','График FPS',[cx-180,288,360,64],['fps','history'],(c,v,now,a,o,s)=>
      graph(c,s.series.fps,cx-175,292,350,55,a,Math.max(120,...(s.series.fps||[]))));
    add('game','frame','Время кадра',[cx-190,385,380,44],['frameMs'],(c,v,now,a,o,s,t,tint)=>{
      text(c,'Время кадра',cx-184,407,25,muted);
      text(c,value('frameMs',v,now),cx+185,407,30,tint||ink,600,'right',164);
    });
    // The bottom row is shared equally by disk and network. Keep the old
    // anchors out of the default preset, but resolve them for edited themes.
    function monitorSection(id,title,key,details,index,legacy=false) {
      const top=index<3, wide=!top&&!legacy;
      const width=wide&&!vertical?580:370;
      const x=vertical?55:35+(index%3)*(wide?629:419);
      const tall=vertical&&wide;
      const portraitY=top?15+index*240:wide?765+(index-3)*265:735+(index-3)*180;
      const y=vertical?portraitY:top?25:294;
      const needs=[...new Set([key,...details.map(row=>row[1])])];
      if(top)needs.push('history');
      add('monitor',id,title,[x-6,y-5,width+12,top?236:tall?218:160],needs,(c,v,now,a,o,s)=>{
        text(c,title,x,y+20,29,a,600,'left',210);
        if(top||key==='disk')text(c,value(key,v,now),x+width,y+20,36,ink,650,'right',145);
        if(top)graph(c,s.series[key],x,y+54,width,38,a,100);
        else if(key==='disk')meter(c,x,y+51,width,6,v.disk,a);
        else rule(c,x,y+55,x+width,y+55);
        details.forEach(([name,k],j)=>{
          const baseline=y+(top||tall?126:92)+(tall?64:41)*j;
          text(c,name,x,baseline,24,muted,400);
          text(c,value(k,v,now),x+width,baseline,26,temperature(k)&&v[k]>=90?danger:ink,600,'right',205);
        });
      },legacy);
    }
    const diskRows=[['Чтение','diskRead'],['Запись','diskWrite']];
    const networkRows=[['Получение','down'],['Отправка','up']];
    monitorSection('cpu','Процессор','cpu',[['Нагрев','cpuTemp'],['Частота','cpuMHz'],['Мощность','cpuPower']],0);
    monitorSection('gpu','Видеокарта','gpu',[['Нагрев','gpuTemp'],['Частота','gpuMHz'],['Мощность','gpuPower']],1);
    monitorSection('ram','Память','ram',[['Занято','ramUsed'],['Всего','ramTotal'],['Видео','vramUsed']],2);
    monitorSection('drive','Диск','disk',diskRows,3);
    monitorSection('network','Сеть','down',networkRows,4);
    if(!vertical) {
      divider('monitor','row','Горизонтальная линия',34,270,1244,270);
      divider('monitor','topLeft','Левая линия',430,30,430,270);
      divider('monitor','topRight','Правая линия',849,30,849,270);
      divider('monitor','middle','Линия между диском и сетью',640,270,640,444);
    }

    // Legacy parts must remain loadable even in custom layouts and imports.
    monitorSection('disk','Диск','disk',diskRows,3,true);
    monitorSection('down','Сеть','down',networkRows,4,true);
    monitorSection('fan','Охлаждение','fan',[['Вентилятор','fan'],['Помпа','pump']],5,true);
    if(!vertical) {
      divider('monitor','left','Левая линия',430,30,430,444,true);
      divider('monitor','right','Правая линия',849,30,849,444,true);
    }

    add('media','cover','Обложка',[40,40,400,400],['cover'],(c,v,now,a,o)=>{
      c.save();
      rect(c,40,40,400,400,24,'#171310',line); c.clip();
      if(!image(c,o.cover,40,40,400,400,true)) {
        glow(c,240,240,195,a+'32');
        for(let r=125;r<=193;r+=10)arc(c,240,240,r,a+'44',2);
        arc(c,240,240,90,a,4); icon(c,'note',240,240,96,a);
      }
      c.restore();
    });
    const logoBox=vertical?[140,536,200,67]:[501,46,171,58];
    add('media','logo','Логотип',logoBox,[],(c,v,now,a,o)=>image(c,o.logo,...logoBox));
    add('media','time','Время',vertical?[40,650,400,74]:[1078,51,150,50],['clock'],(c,v,now,a,o,s,t,tint)=>
      text(c,time(now),vertical?240:1228,vertical?687:76,vertical?52:36,tint||muted,500,vertical?'center':'right'));
    add('media','track','Композиция',vertical?[27,790,426,54]:[500,149,726,80],['track'],(c,v,now,a,o,s,t,tint)=>
      text(c,value('track',v,now),vertical?240:500,vertical?817:189,vertical?36:62,tint||ink,650,vertical?'center':'left',vertical?426:726));
    add('media','artist','Исполнитель',vertical?[27,866,426,42]:[500,236,726,52],['artist'],(c,v,now,a)=>
      text(c,value('artist',v,now),vertical?240:500,vertical?887:262,vertical?25:37,a,500,vertical?'center':'left',vertical?426:726));
    const progress=vertical?[40,975,400,9]:[500,329,724,9];
    add('media','progress','Ход воспроизведения',[progress[0],progress[1]-8,progress[2],25],['position','duration'],(c,v,now,a,o)=>{
      if(Number.isFinite(o.progress))meter(c,...progress,o.progress,a,1);
    });
    add('media','volume','Громкость',vertical?[40,1087,400,110]:[496,381,735,48],['volume'],(c,v,now,a,o,s,t,tint)=>{
      if(vertical) {
        icon(c,'volume',64,1110,38,a);
        text(c,value('volume',v,now),105,1110,30,ink,600,'left',330);
        meter(c,40,1178,400,10,v.muted?0:v.volume,a);
      } else {
        icon(c,'volume',518,405,34,tint||muted);
        text(c,value('volume',v,now),553,405,26,ink);
        meter(c,740,401,485,8,v.muted?0:v.volume,a);
      }
    });
    add('clock','analog','Аналоговые часы',vertical?[15,53,450,450]:[27,15,450,450],['analog'],(c,v,now,a)=>
      dial(c,now,a,vertical?240:252,vertical?278:240,450));
    add('clock','time','Цифровые часы',vertical?[25,569,430,174]:[507,47,710,236],['clock'],(c,v,now,a,o,s,t,tint)=>
      text(c,time(now),vertical?240:862,vertical?656:167,vertical?123:199,tint||ink,600,'center',vertical?430:710));
    add('clock','date','День недели и дата',vertical?[29,783,422,132]:[507,287,710,58],['weekday','date'],(c,v,now,a)=>{
      if(vertical) {
        text(c,value('weekday',v,now),240,817,44,a,600,'center',422);
        text(c,dateFormat.format(now),240,888,40,a,600,'center',422);
      } else text(c,value('weekday',v,now)+', '+dateFormat.format(now),862,316,43,a,600,'center',710);
    });
    add('clock','weather','Погода или логотип',vertical?[25,956,430,280]:[507,363,710,75],['weather'],clockWeather);
    add('music','spectrum','Визуализатор звука',vertical?[0,0,H,W]:[0,0,W,H],['music'],music);
  }
  defineLayouts(false);
  defineLayouts(true);
  for(const list of Object.values(layouts))Object.freeze(list);
  Object.freeze(layouts);
  const hourMarks=new Path2D(), minuteMarks=new Path2D();
  for(let i=0;i<60;i++) {
    const angle=TAU*i/60, dx=Math.sin(angle), dy=-Math.cos(angle), major=i%5===0;
    const r=major?174:187, marks=major?hourMarks:minuteMarks;
    marks.moveTo(dx*r,dy*r); marks.lineTo(dx*195,dy*195);
  }
  function dial(c,now,a,cx,cy,diameter) {
    c.save();
    c.translate(cx,cy); c.scale(diameter/450,diameter/450);
    glow(c,0,0,225,a+'15');
    c.strokeStyle=line; c.lineWidth=3; c.stroke(minuteMarks);
    c.strokeStyle=a; c.lineWidth=5; c.stroke(hourMarks);
    const second=now.getSeconds()/60, minute=(now.getMinutes()+second)/60;
    const hand=(fraction,len,w,col) => rule(c,0,0,Math.sin(fraction*TAU)*len,-Math.cos(fraction*TAU)*len,col,w);
    hand((now.getHours()+minute)/12,100,12,ink); hand(minute,149,8,ink); hand(second,161,3,a);
    arc(c,0,0,6,a,10);
    c.restore();
  }
  function skyIcon(c,sky,x,y,size,color) {
    c.save();c.translate(x,y);c.scale(size/32,size/32);
    c.lineWidth=2;c.strokeStyle=color;c.lineCap='round';c.lineJoin='round';
    const stroke=(x0,y0,x1,y1)=>rule(c,x0,y0,x1,y1,color,2);
    if(sky==='night'){
      c.beginPath();c.moveTo(-2,-12);c.bezierCurveTo(-17,-9,-14,14,2,12);
      c.quadraticCurveTo(10,11,13,3);c.bezierCurveTo(3,8,-6,-2,-2,-12);c.closePath();c.stroke();
    }else if(sky==='fog'){
      for(let i=-1;i<=1;i++)stroke(i===0?-14:-10,i*6,i===0?10:14,i*6);
    }else{
      if(sky==='clear'||sky==='partly'){
        c.save();if(sky==='partly'){c.translate(6,-6);c.scale(.65,.65);}
        arc(c,0,0,6,color,2);
        for(let i=0;i<8;i++){c.rotate(TAU/8);stroke(0,-10,0,-13);}
        c.restore();
      }
      if(sky!=='clear'){
        if(sky==='partly')c.translate(-2,6);
        else if(sky==='cloud')c.translate(0,3);
        c.beginPath();c.moveTo(-8,3);c.bezierCurveTo(-16,3,-16,-7,-9,-8);
        c.bezierCurveTo(-7,-17,6,-16,8,-7);c.bezierCurveTo(15,-7,16,3,9,3);c.closePath();c.stroke();
        if(sky==='storm'){stroke(1,4,-3,9);stroke(-3,9,2,9);stroke(2,9,-2,15);}
        if(['rain','sleet','snow'].includes(sky))for(let i=-1;i<=1;i++){
          if(sky==='snow'||(sky==='sleet'&&!i)){
            stroke(i*8-2,10,i*8+2,10);stroke(i*8,8,i*8,12);
          }else stroke(i*7+1,7,i*7-1,12);
        }
      }
    }
    c.restore();
  }
  function homeWeather(c,v,a,x,y) {
    const f=v.forecast;
    skyIcon(c,f?.sky||'cloud',x+15,y,35,a);
    text(c,v.weatherCity?'Погода · '+v.weatherCity:'Погода',x+47,y,24,muted,400,'left',279);
    if(!Number.isFinite(f?.temp)) {
      text(c,v.weatherState||'—',x,y+57,34,ink,600,'left',326);
      return;
    }
    text(c,f.temp+' °C',x,y+57,41,ink,650,'left',145);
    const caption=f.shortLabel||'';
    if(caption.length>15&&caption.includes(' ')){
      const split=caption.indexOf(' ');
      text(c,caption.slice(0,split),x+326,y+43,22,muted,500,'right',170);
      text(c,caption.slice(split+1),x+326,y+69,22,muted,500,'right',170);
    }else if(caption)text(c,caption,x+326,y+57,25,muted,500,'right',170);
  }
  function clockWeather(c,v,now,a,o,s,t,tint) {
    if(portrait(o)) {
      if(plain(v.weather,'')) {
        if(v.forecast?.sky)skyIcon(c,v.forecast.sky,240,1000,64,a);
        v.weather.split(' · ').slice(0,3).forEach((part,i)=>
          text(c,part,240,1084+i*58,31,tint||muted,500,'center',430));
      } else image(c,o.logo,120,1056,240,80);
      return;
    }
    if(v.forecast){
      const f=v.forecast,left=f.sky?30:0;
      if(f.sky){
        c.font='500 34px '+font;
        const span=Math.min(644,c.measureText(v.weather).width);
        skyIcon(c,f.sky,854-span/2,400,44,a);
      }
      text(c,v.weather,862+left,403,34,tint||muted,500,'center',704-2*left);
    }
    else if(plain(v.weather,'')) text(c,v.weather,862,403,34,tint||muted,500,'center',704);
    else image(c,o.logo,772,369,180,60);
  }
  function music(c,v,now,a,o,s,t) {
    const bins=v.spectrum,opacity=c.globalAlpha;
    if(!bins?.length) {
      const cx=portrait(o)?240:640, cy=portrait(o)?640:240;
      image(c,o.logo,cx-120,cy-99,240,80);
      text(c,'Нет данных о звуке',cx,cy+50,36,muted,500,'center');
      return;
    }
    // Place frequency along the long axis without stretching circular effects.
    if(portrait(o)) { c.save(); c.translate(H,0); c.rotate(Math.PI/2); }
    const count=bins.length, style=Number(o.musicStyle) || 0;
    const energy=i=>Number.isFinite(bins[i]) ? clamp(bins[i]) : 0;
    const band=u=>{
      const p=clamp(u)*(count-1), i=Math.floor(p), f=p-i;
      return energy(i)*(1-f)+energy(Math.min(i+1,count-1))*f;
    };
    const dt=t-s.prev; s.prev=t;
    if(dt>600) { s.pulses.length=0; s.flash=s.bass=s.volume=0; }
    let bass=0, level=0;
    for(let i=0;i<count;i++) {
      const n=energy(i);
      if(i<count*.21) bass=Math.max(bass,n);
      level+=n;
    }
    level/=count;
    const peak=.55*bass+.45*level;
    const onset=peak>(s.volume || 0)+.07 && t-s.onset>155;
    s.flash*=Math.exp(-dt/154);
    if(onset) {
      s.flash=peak; s.onset=t;
    }
    if(onset || (level>.04 && t-(s.pulses.at(-1)?.time ?? -Infinity)>850))
      s.pulses.push({time:t,peak});
    while(s.pulses.length && t-s.pulses[0].time>1100) s.pulses.shift();
    s.volume=peak;
    s.bass=Math.max(bass,s.bass*Math.exp(-dt/130));
    const cx=640, cy=240;
    const g=c.createLinearGradient(36,0,1244,0);
    g.addColorStop(0,'#e56b40'); g.addColorStop(.33,a);
    g.addColorStop(.52,'#fff0c8'); g.addColorStop(.74,a); g.addColorStop(1,'#e56b40');
    const vertical=c.createLinearGradient(0,40,0,440);
    vertical.addColorStop(0,'#fff0c8'); vertical.addColorStop(.5,a); vertical.addColorStop(1,a+'55');
    glow(c,cx,cy,230+level*390,a+'20');
    if(style===0) {
      // Equalizer, with a bright tip and graduated fill.
      for(let i=0;i<60;i++) {
        const x=42+i*20, h=4+band(i/59)*379;
        rect(c,x,438-h,13,h,5,vertical); rect(c,x,427-h,13,5,2,a);
      }
    } else if(style===1) {
      // Travel through the live frequency envelope without inventing PCM samples.
      for(let layer=0;layer<3;layer++) {
        c.beginPath();
        for(let i=0;i<=300;i++) {
          const u=i/300;
          const amp=band(u)*Math.sin(u*Math.PI)*(204-layer*32);
          const y=cy+amp*Math.sin(u*TAU*(3+layer)-t*.003+layer);
          c.lineTo(32+1216*u,y);
        }
        c.lineWidth=7-layer*2; c.strokeStyle=layer===0 ? g : a+(layer===1?'a0':'70'); c.stroke();
      }
    } else if(style===2 || style===3) {
      // Bass follows the envelope; beat uses positive transients only.
      const n=style===2 ? s.bass : s.flash;
      const r=64+n*97;
      glow(c,cx,cy,90+500*n,a+'65');
      if(style===2) {
        arc(c,cx,cy,r,a,10); arc(c,cx,cy,r*1.16,a+'99',5); arc(c,cx,cy,r*1.29,a+'50',2);
      } else {
        for(let i=0;i<44;i++) {
          const dx=Math.cos(i*TAU/44), dy=Math.sin(i*TAU/44);
          const len=107+n*(68+band(i/43)*45);
          rule(c,cx+dx*90,cy+dy*90,cx+dx*len,cy+dy*len,g,7);
        }
      }
      c.save(); c.translate(cx,cy);
      if(portrait(o))c.rotate(-Math.PI/2);
      icon(c,'note',0,0,52+38*n,ink);
      c.restore();
    } else if(style===4) {
      for(let j=0;j<3;j++) {
        c.beginPath(); c.moveTo(20,442);
        for(let i=0;i<=220;i++) {
          const u=i/220;
          c.lineTo(20+u*1240,425-band(u)*(370-98*j)-j*3);
        }
        c.lineTo(1260,442); c.closePath();
        c.fillStyle=a+'2a'; c.fill(); c.lineWidth=3; c.strokeStyle=g; c.stroke();
      }
    } else if(style===5) {
      for(const pulse of s.pulses) {
        const age=(t-pulse.time)/1100;
        c.globalAlpha=opacity*clamp((1-age)*pulse.peak*2);
        arc(c,cx,cy,18+age*681,a,10);
        arc(c,cx,cy,12+age*638,ink,3);
      }
      c.globalAlpha=opacity;
      glow(c,cx,cy,40+s.flash*200,a+'c9');
      arc(c,cx,cy,8+level*28,ink,5);
    } else if(style===6 || style===7) {
      // A circular, bass-controlled lens displaces the central mirrored spectrum.
      const lens=style===6, r=68+s.bass*148;
      for(let i=-60;i<=60;i++) {
        const x=i*10, distance=Math.abs(x)/r;
        const k=lens && distance<1 ? 1-distance*distance : 0;
        const freq=.5+x*(1-.64*k)/1200;
        const h=3+Math.min(210,band(freq)*(lens?114:204)*(1+1.4*k));
        rect(c,cx+x-3,cy-h,6,2*h,3,g);
      }
      rule(c,28,cy,1252,cy,ink,3);
      if(lens) {
        glow(c,cx,cy,r,a+'44'); arc(c,cx,cy,r,a,5); arc(c,cx,cy,r+9,a+'66',2);
      }
    } else if(style===8) {
      for(const pulse of s.pulses) {
        const age=(t-pulse.time)/1100, distance=1-(1-age)**3;
        c.globalAlpha=opacity*clamp((1-age)*pulse.peak*2);
        arc(c,cx,cy,200*distance,a+'77',5);
        for(let i=0;i<76;i++) {
          const angle=i*2.39996+pulse.time*.002, dx=Math.cos(angle), dy=Math.sin(angle);
          const r=distance*(130+((i*73)%157))*Math.min(2.4,1/(Math.abs(dy)+.09));
          const tail=Math.max(0,r-38*(1-age));
          rule(c,cx+dx*tail,cy+dy*tail,cx+dx*r,cy+dy*r, i%3 ? a : ink,2+i%4);
        }
      }
      c.globalAlpha=opacity;
      glow(c,cx,cy,35+s.flash*350,a+'f0');
    }
    if(portrait(o))c.restore();
  }
  // Scale a layer relative to its own native anchor. In portrait, offsets from
  // the saved landscape arrangement are projected into the visible display.
  function stockLayer(c,item,v,now,a,o,s,t,rainbow,vertical) {
    const def=parts.get(item.part);
    if(!def)return;
    const base=def.base, box=vertical?def.vertical:def.base;
    // The single-column portrait monitor has no grid separators.
    if(!box)return;
    const paint=vertical?box.paint:def.paint;
    const tint=item.inherit!==false?null:item.allColors?rainbow:colour(item.color,a);
    const alpha=Number.isFinite(item.opacity)?clamp(item.opacity):1;
    if(!alpha)return;
    const same=item.x===base.x&&item.y===base.y&&item.w===base.w&&item.h===base.h;
    if(same&&alpha===1) {
      paint(c,v,now,tint||a,o,s,t,tint);
      return;
    }
    c.save();
    c.globalAlpha=alpha;
    if(!same) {
      const w=vertical?Math.min(H,box.w*item.w/base.w):item.w;
      const h=vertical?Math.min(W,box.h*item.h/base.h):item.h;
      const x=vertical?clamp(box.x+(item.x-base.x)*H/W,0,H-w):item.x;
      const y=vertical?clamp(box.y+(item.y-base.y)*W/H,0,W-h):item.y;
      let sx=w/box.w,sy=h/box.h;
      // Preserve round dials, images and lettering. Rules and the equalizer
      // occupy exactly the width and height chosen by the user.
      if(item.part==='music-spectrum') {
        c.beginPath(); c.rect(x,y,w,h); c.clip();
      } else if(box.w>16&&box.h>16&&!item.part.endsWith('-progress'))sx=sy=Math.min(sx,sy);
      c.translate(x+(w-sx*box.w)/2,y+(h-sy*box.h)/2);
      c.scale(sx,sy);
      c.translate(-box.x,-box.y);
    }
    paint(c,v,now,tint||a,o,s,t,tint);
    c.restore();
  }
  function custom(c,v,now,a,o,s,t,items=o.items,vertical=false) {
    let rainbow=o.accentAllColors?a:null;
    for(const item of items || []) {
      if(!item||item.opacity===0)continue;
      let {x,y,w,h,key,kind}=item;
      if(![x,y,w,h].every(Number.isFinite) || w<=0 || h<=0) continue;
      if(item.allColors && !rainbow) rainbow=rainbowAt(t);
      if(key==='stock') {
        stockLayer(c,item,v,now,a,o,s,t,rainbow,vertical);
        continue;
      }
      if(vertical) {
        const k=Math.min(1,H/w);
        x=clamp((x+w/2)*H/W-w*k/2,0,H-w*k);
        y=clamp((y+h/2)*W/H-h*k/2,0,W-h*k);
        w*=k; h*=k;
      }
      c.save();
      c.beginPath(); c.rect(x,y,w,h); c.clip();
      c.globalAlpha=Number.isFinite(item.opacity) ? clamp(item.opacity) : 1;
      const n=v[key], max=Number.isFinite(item.max) && item.max>0 ? item.max : scale(key,v);
      const warning=Number.isFinite(item.warn) && Number.isFinite(n) && n>=item.warn;
      const color=warning ? danger : item.allColors ? rainbow : colour(item.color,a);
      const family=typeof item.font==='string' && /^[\p{L}\p{N} _.-]{1,70}$/u.test(item.font) ?
        '"'+item.font+'", '+font : font;
      const size=clamp(Number(item.size) || 46,8,480);
      if(key==='analog') {
        dial(c,now,color,x+w/2,y+h/2,Math.min(w,h));
      } else if(kind==='text') {
        text(c,plain(item.text,''),x+w/2,y+h/2,Math.min(size,h*.92),color,600,'center',w,family);
      } else if(key==='logo' || key==='cover') {
        if(!image(c,o[key],x,y,w,h)) text(c,'—',x+w/2,y+h/2,Math.min(size,h*.92),muted,600,'center');
      } else {
        const caption=item.label===false ? '' : plain(item.label,widgets[key] || '');
        const top=caption ? Math.min(h*.28,42) : 0;
        if(caption) text(c,caption,x+w/2,y+top*.55,Math.min(26,top*.81),muted,500,'center',w);
        const height=h-top, label=value(key,v,now);
        let mid=x+w/2, cy=y+top+height/2, width=w, cap=.87;
        if(kind==='ring') {
          const r=Math.min(w,height)*.444;
          arc(c,mid,cy,r,line,r*.14);
          if(Number.isFinite(n)) arc(c,mid,cy,r,color,r*.14,-Math.PI/2,clamp(n/max));
          width=r*1.62; cap=.4;
        } else if(kind==='bar') {
          meter(c,x,y+top+height*.8,w,Math.min(16,height*.14),n,color,max);
          cy=y+top+height*.38; cap=.65;
        } else if(kind==='graph') {
          graph(c,s.series[key],x,y+top+height*.59,w,height*.37,color,max);
          cy=y+top+height*.27; cap=.45;
        }
        if(key==='weather'&&v.forecast?.sky&&width>=128){
          const icon=Math.min(size,height*.74,width*.17);
          skyIcon(c,v.forecast.sky,x+icon*.55,cy,icon,color);
          mid+=icon*.65;width-=icon*1.3;
        }
        if(key==='battery'&&v.mouseCharging)
          chargingValue(c,label,mid,cy,Math.min(size,height*cap),color,a,width,'center',family);
        else text(c,label,mid,cy,Math.min(size,height*cap),color,600,'center',width,family);
      }
      c.restore();
    }
  }
  function verticalTheme(c,v,now,a,o,s,t) {
    const items=o.items || [];
    if(!items.length) { background(c,'custom',o,a,H,W); return; }
    // A user image can be aligned to arbitrary layers. Fit that entire design
    // as one unit, including its original crop, rather than moving its labels.
    background(c,'custom',{accentAllColors:o.accentAllColors},a,H,W);
    if(o.background) {
      const k=H/W;
      c.save(); c.translate(0,(W-H*k)/2); c.scale(k,k);
      c.beginPath(); c.rect(0,0,W,H); c.clip();
      background(c,'custom',o,a);
      custom(c,v,now,a,o,s,t);
      c.restore();
      return;
    }
    // Split only at empty vertical gutters. Keep each stack's layer order,
    // coordinates and aspect ratio intact without modifying the saved design.
    const groups=[];
    for(const item of [...items].sort((a,b)=>a.x-b.x)) {
      const last=groups.at(-1), end=item.x+item.w;
      if(last && (item.x<last.right || end-last.left<=H))
        last.right=Math.max(last.right,end);
      else groups.push({left:item.x,right:end});
    }
    const slot=W/groups.length;
    groups.forEach(({left,right},i)=>{
      const layers=items.filter(item=>item.x>=left && item.x<right);
      const k=Math.min(1,H/(right-left),(slot-12)/H);
      c.save(); c.translate((H-k*(left+right))/2,slot*(i+.5)-k*H/2); c.scale(k,k);
      custom(c,v,now,a,{...o,items:layers},s,t);
      c.restore();
    });
  }
  function draw(canvas,mode,values={},options={}) {
    if(canvas.width!==W) canvas.width=W;
    if(canvas.height!==H) canvas.height=H;
    const c=canvas.getContext('2d');
    if(!c||c.isContextLost?.())return;
    const t=options.timestamp??performance.now(), now=new Date();
    const a=options.accentAllColors ? rainbowAt(t) : colour(options.accent,'#eabe84');
    // The visible preview and the off-screen canvas can take turns feeding one display.
    const s=sample(options.historyKey||canvas,values,t);
    c.save();
    try {
      c.setTransform(1,0,0,1,0,0); c.globalAlpha=1; c.globalCompositeOperation='source-over';
      c.imageSmoothingEnabled=true; c.imageSmoothingQuality='high';
      c.lineCap=c.lineJoin='round';
      const vertical=portrait(options);
      if(options.rotation===90)c.setTransform(0,1,-1,0,W,0);
      if(options.rotation===270)c.setTransform(0,-1,1,0,0,H);
      const items=mode==='custom'||options.edited?options.items:
        Object.hasOwn(layouts,mode)?layouts[mode]:layouts.home;
      if(vertical&&mode==='custom'&&!items?.some(item=>item.key==='stock'))
        verticalTheme(c,values,now,a,options,s,t);
      else {
        background(c,mode,options,a,vertical?H:W,vertical?W:H);
        custom(c,values,now,a,options,s,t,items,vertical);
      }
      const notice=plain(options.notice,'').slice(0,320);
      if(s.notice!==notice) { s.notice=notice; s.appeared=t; }
      if(notice) {
        // Even a single frame shows the entire message. Subsequent frames ease
        // the panel up into position without requiring an animation timer.
        c.translate(0,18*(1-clamp((t-s.appeared)/230))**3);
        c.font='600 35px '+font;
        const w=clamp(c.measureText(notice).width+100,280,1190), x=(W-w)/2;
        if(vertical) {
          const k=Math.min(1,(H-36)/w);
          c.translate((H-k*W)/2,W-k*H-14); c.scale(k,k);
        }
        rect(c,x,365,w,91,21,'#191613fa',a);
        rect(c,x+22,389,6,43,3,a);
        text(c,notice,650,410,35,ink,600,'center',w-76);
      }
    } finally { c.restore(); }
  }
  return Object.freeze({draw,widgets,layouts,stockPart:id=>parts.get(id)?.base,releaseBackgrounds:()=>backdrops.clear()});
})();
