// GMS GL3 keeps the schema-2 object size and LED order.
const medvedLayerModes=['tap','cross','ripple','glow','launch','wavefront'];
const medvedLayerNames=['Интерактивный','Крест','Капля','Сияние','Запуск','Рябь'];
const medvedExtendedDrafts=new WeakMap();
function medvedNeedsLayers3(snapshot,device){
  if(!snapshot)return false;
  const cached=medvedExtendedDrafts.get(snapshot)||{};
  if(device in cached)return cached[device];
  const prefs=snapshot.previewReactions||{};
  const relevant=key=>key===device||key.startsWith(device+':');
  const levels=Object.entries(prefs.layer||{}).some(([key,value])=>relevant(key)&&value?.linked===false);
  const bg=Object.entries(snapshot.previewBackgrounds||{}).some(([key,effects])=>relevant(key)&&
    Object.values(effects).some(value=>value.brightness>0));
  const needed=medvedLayerModes.indexOf(prefs.modes?.[device])>=3||levels||bg||!!prefs.preserved?.[device]?.length;
  cached[device]=needed;medvedExtendedDrafts.set(snapshot,cached);return needed;
}
function medvedWriteLayers3(layout,bytes,snapshot){
  const device=layout.target===1?'KD':'NUM',prefs=snapshot.previewReactions||{};
  const chosen=prefs.modes?.[device];
  if(chosen&&!medvedLayerModes.includes(chosen))throw Error('Неизвестный режим второго слоя.');
  bytes[0]=3;
  layout.slots.forEach((uid,index)=>{
    const at=8+24*index,name=medvedRgbEffects[bytes[at]],level=bytes[at+5];
    const bg=snapshot.previewBackgrounds?.[uid]?.[name]??snapshot.previewBackgrounds?.[device]?.[name];
    const settings=prefs.layer?.[uid]??prefs.layer?.[device];
    const brightness=settings?.brightness??level,speed=settings?.speed??bytes[2],bgLevel=(bg?.brightness??0)/20;
    if(!Number.isInteger(brightness)||brightness<0||brightness>5||!Number.isInteger(speed)||speed<1||speed>6||
       !Number.isInteger(bgLevel)||bgLevel<0||bgLevel>5)throw Error('Неверные уровни подсветки в профиле.');
    const linked=settings?settings.linked!==false:level===5;
    bytes[at+3]|=(bgLevel<<2)|(bg?.allColors?32:0)|(bg?.movesWithEffect?64:0)|(linked?0:128);
    if(chosen)bytes[at+4]=(bytes[at+4]&31)|(medvedLayerModes.indexOf(chosen)<<5);
    bytes[at+5]=128|(speed<<3)|brightness;
    const color=bg?.color??'#ffffff';
    if(!/^#[\da-f]{6}$/i.test(color))throw Error('Неверный цвет фона в профиле.');
    for(let i=0;i<3;i++)bytes[at+21+i]=parseInt(color.slice(1+i*2,3+i*2),16);
  });
  // Keep valid device fields that have no separate editor control (for example
  // an inactive LED or a base reaction colour independent of the palette).
  for(const [at,expected,original] of prefs.preserved?.[device]||[]){
    if(Number.isInteger(at)&&at>=8&&Array.isArray(expected)&&Array.isArray(original)&&
       expected.length===original.length&&at+expected.length<=bytes.length&&
       expected.every((value,i)=>bytes[at+i]===value))bytes.set(original,at);
  }
}

function medvedReadLayers3(layout,object,template,decodeBase){
  const device=layout.target===1?'KD':'NUM',n=layout.slots.length;
  const fail=()=>{throw Error(device+': неверный профиль RGB схемы 3.');};
  if(!Array.isArray(object)||object.length!==8+24*n||object[0]!==3||object[1]!==n||
     object.some(b=>!Number.isInteger(b)||b<0||b>255))fail();
  const base=object.slice();base[0]=2;
  let activeMode=null,representative=8;
  for(let at=8;at<object.length;at+=24){
    const mode=object[at+4]>>5,speed=(object[at+5]>>3)&7;
    if(mode>5||((object[at+3]>>2)&7)>5||(object[at+5]&0xc0)!==0x80||
       speed<1||speed>6||(object[at+5]&7)>5)fail();
    if((object[at+4]&9)===9){
      if(activeMode!==null&&mode!==activeMode)fail();
      if(activeMode===null)representative=at;
      activeMode=mode;
    }
  }
  const mode=activeMode??(object[representative+4]>>5);
  for(let at=8;at<object.length;at+=24){
    base[at+3]&=3;
    base[at+4]=(object[at+4]&6)|1|(object[representative+4]&24)|((mode<3?mode:0)<<5);
    if(object[at]===4)base[at+4]&=~2;
    if(object[at]!==3)base[at+4]&=~4;
    base[at+5]=5;
    if(object[at]===0){
      for(let i=0;i<6;i++)base[at+9+i]=object[at+6+(i%3)];
    }else{
      for(let i=0;i<3;i++)base[at+15+i]=object[at+9+i];
    }
    for(let i=0;i<3;i++)base[at+18+i]=object[representative+18+i];
    base.fill(0,at+21,at+24);
  }
  const result=decodeBase(base,template),snapshot=result.snapshot;
  const prefs=snapshot.previewReactions||={};
  const modes=prefs.modes||={};
  if(mode>=3)modes[device]=medvedLayerModes[mode];else delete modes[device];
  if(prefs.preserved)delete prefs.preserved[device];
  const reactions=prefs.layer||={},backgrounds=snapshot.previewBackgrounds||={};
  const deviceBackgrounds=backgrounds[device]||={};
  const firstBg=new Set();
  for(let i=0;i<n;i++){
    const at=8+24*i,uid=layout.slots[i],name=medvedRgbEffects[object[at]];
    const bg={color:medvedRgbHex(object,at+21),brightness:((object[at+3]>>2)&7)*20,
      allColors:!!(object[at+3]&32),movesWithEffect:!!(object[at+3]&64)};
    const levels={linked:!(object[at+3]&128),brightness:object[at+5]&7,speed:(object[at+5]>>3)&7};
    if(!i)reactions[device]=levels;
    if(!firstBg.has(name)){deviceBackgrounds[name]=bg;firstBg.add(name);}
    if(JSON.stringify(bg)!==JSON.stringify(deviceBackgrounds[name]))(backgrounds[uid]||={})[name]=bg;
    else if(backgrounds[uid])delete backgrounds[uid][name];
    if(JSON.stringify(levels)!==JSON.stringify(reactions[device]))reactions[uid]=levels;
    else delete reactions[uid];
  }
  const nominal=medvedEncodeRgbProfile({...layout,schema:3},device==='NUM'?{...snapshot,...result.defaults}:snapshot,result.seed);
  const retained=[];
  for(let at=8;at<object.length;at+=24){
    for(let offset=0;offset<24;){
      const length=offset<6?1:3,pos=at+offset,raw=object.slice(pos,pos+length);
      if(!raw.every((v,i)=>nominal[pos+i]===v))retained.push([pos,Array.from(nominal.slice(pos,pos+length)),raw]);
      offset+=length;
    }
  }
  if(retained.length)(prefs.preserved||={})[device]=retained;
  return result;
}
