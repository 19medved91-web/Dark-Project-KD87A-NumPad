// Pure UI data -> RGB schema 2. No map registration, device access or persistence.
// A layout is an explicit logical RGB order; its physical provenance belongs to the caller.
const medvedRgbEffects=Object.freeze(['Статичный','Волна','Радар','Интерактивный','Радуга','Пульсация','Звёзды','Рябь','Змейка']);
// Describe the installed scene from its wire records, independently of editor drafts.
function medvedInstalledEffects(scene,slots){
  if(!Array.isArray(scene)||scene.length!==8+24*slots||![2,3].includes(scene[0])||scene[1]!==slots)return null;
  const base=new Set(),layer=new Set(),extended=scene[0]===3;
  for(let offset=8;offset<scene.length;offset+=24){
    const effect=medvedRgbEffects[scene[offset]],flags=scene[offset+4];
    if(!effect||!Number.isInteger(flags)||flags<0||flags>(extended?191:95))return null;
    if(!(flags&1))continue;
    base.add(effect);
    if(flags&8){
      const reaction=medvedLayerNames[flags>>5];
      if(!reaction)return null;
      layer.add(reaction);
    }
  }
  if(!base.size)return null;
  return [...base].join(', ')+(layer.size?' + '+[...layer].join(', '):'');
}
function medvedRgbBytesEqual(first,second){
  return first===second||!!first&&!!second&&first.length===second.length&&first.every((value,index)=>value===second[index]);
}
function medvedEncodeRgbProfile(layout,snapshot,seed){
  return medvedEncodeRgbProfiles(layout,[snapshot],0,[seed]).profiles[0];
}
function medvedEncodeRgbScene(layout,snapshots,selected,seeds){
  if(!Array.isArray(snapshots)||snapshots.length!==3||!Array.isArray(seeds)||seeds.length!==3)
    throw new Error('Недопустимые данные RGB: three profiles');
  return medvedEncodeRgbProfiles(layout,snapshots,selected,seeds);
}
function medvedEncodeRgbProfiles(layout,snapshots,selected,seeds) {
  const fail=field=>{throw new Error('Недопустимые данные RGB: '+field)};
  const record=(v,field)=>{if(!v||typeof v!=='object'||Array.isArray(v))fail(field);return v};
  const integer=(v,lo,hi,field)=>{if(!Number.isInteger(v)||v<lo||v>hi)fail(field);return v};
  const boolean=(v,field)=>{if(typeof v!=='boolean')fail(field);return v};
  const color=(v,field)=>{if(typeof v!=='string'||!/^#[0-9a-f]{6}$/i.test(v))fail(field);return [1,3,5].map(i=>parseInt(v.slice(i,i+2),16))};
  const uid=v=>typeof v==='string'&&/^(KD|NUM):(0|[1-9][0-9]*)$/.test(v)&&Number(v.split(':')[1])<(v.startsWith('KD:')?85:21);
  record(layout,'layout');integer(layout.target,1,2,'target');integer(layout.mapId,1,0xffffffff,'mapId');
  integer(layout.effects,0,0x1ff,'effects');
  // A confirmed input-matrix identifier is never an RGB layout identifier.
  if(layout.mapId===0x4b440001)fail('key map is not RGB map');
  if(!Array.isArray(layout.slots)||layout.slots.length<1||layout.slots.length>102)fail('slots');
  const prefix=layout.target===1?'KD:':'NUM:',seen=new Set();
  for(const key of layout.slots){
    // null explicitly denotes a dark position, never a guessed physical key.
    if(key===null){if(!(layout.effects&1))fail('dark slot requires Static');continue}
    if(key==='global')continue; // Explicit physical key without an individual UI editor.
    if(!uid(key)||!key.startsWith(prefix)||seen.has(key))fail('slot UID');seen.add(key);
  }
  if(!seen.size)fail('empty layout');
  integer(selected,0,snapshots.length-1,'selected');
  for(let i=0;i<snapshots.length;i++)if(!Object.hasOwn(snapshots,i)||!Object.hasOwn(seeds,i))fail('missing profile');
  const directions=['right','down','left','up'];
  const layer=value=>{
    if(value===undefined)return {enabled:false,color:'#32d8e7',allColors:false,brightness:5};
    record(value,'layer');boolean(value.enabled,'layer.enabled');color(value.color,'layer.color');
    boolean(value.allColors,'layer.allColors');integer(value.brightness,0,5,'layer.brightness');
    const mode=value.mode??'tap';if(!['tap','cross','ripple'].includes(mode))fail('layer.mode');return {...value,mode};
  };
  const paletteFlags=value=>{
    if(value===undefined)return {};
    record(value,'allColors');
    for(const key of Object.keys(value)){
      if((!medvedRgbEffects.includes(key)&&key!=='Интерактивный:base')||key==='Радуга')fail('allColors effect');
      boolean(value[key],'allColors value');
    }
    return value;
  };
  const preferences=[];
  const profiles=snapshots.map((snapshot,profile)=>{
    record(snapshot,'profile');boolean(snapshot.light,'light');
    const sync=snapshot.sync===undefined?false:boolean(snapshot.sync,'sync');
    const windows=snapshot.windowsLightSync===undefined?false:boolean(snapshot.windowsLightSync,'windowsLightSync');
    preferences.push({sync,windowsLightSync:windows});
    integer(snapshot.speed,1,6,'master speed');integer(seeds[profile],0,0xffffffff,'seed');
    const overrides=record(snapshot.keyLighting===undefined?{}:snapshot.keyLighting,'keyLighting');
    const legacy=record(snapshot.keyColors===undefined?{}:snapshot.keyColors,'keyColors');
    for(const dict of [overrides,legacy])for(const key of Object.keys(dict)){
      // Label aliases (e.g. two Ctrl keys) require an explicit migration, not guessing.
      if(!uid(key)||key.startsWith(prefix)&&!seen.has(key))fail('unmapped UID '+key);
    }
    const baseLayer=layer(snapshot.reactiveLayer);
    const reactionKey=value=>JSON.stringify([value.enabled,value.allColors,value.brightness,value.mode??'tap',...color(value.color,'layer.color')]);
    const targetLayers=layout.slots.filter(key=>typeof key==='string'&&key.startsWith(prefix)).map(key=>{
      const value=overrides[key]?.reactiveLayer;
      return value==null?baseLayer:layer(value);
    });
    const firstReaction=layout.target===2&&targetLayers.length?reactionKey(targetLayers[0]):null;
    let deviceReaction=firstReaction!==null&&targetLayers.every(value=>reactionKey(value)===firstReaction)?targetLayers[0]:baseLayer;
    if(!deviceReaction.enabled)deviceReaction=targetLayers.find(value=>value.enabled)||deviceReaction;
    const bytes=new Uint8Array(8+24*layout.slots.length),view=new DataView(bytes.buffer);
    let activeReactionMode=null,defaultOffset=-1;
    integer(snapshot.brightness,0,5,'base brightness');
    bytes[0]=2;bytes[1]=layout.slots.length;bytes[2]=snapshot.speed;bytes[3]=snapshot.brightness;view.setUint32(4,seeds[profile],true);
    layout.slots.forEach((key,index)=>{
      const at=8+24*index;
      if(key===null){bytes.set([0,0,1,0,0,0],at);return}
      const cfg=record(key!=='global'&&Object.hasOwn(overrides,key)?overrides[key]:snapshot,'key config');
      const usesDefault=cfg===snapshot&&!Object.hasOwn(legacy,key);
      if(usesDefault&&defaultOffset>=0){
        bytes.copyWithin(at,defaultOffset,defaultOffset+24);
        return;
      }
      const effect=medvedRgbEffects.indexOf(cfg.effect),direction=directions.indexOf(cfg.direction);
      if(effect<0||!(layout.effects&(1<<effect)))fail('unsupported effect');
      if(direction<0||effect===2&&(direction===1||direction===3))fail('direction');
      integer(cfg.brightness,0,5,'brightness');integer(cfg.speed,1,6,'speed');
      const single=color(cfg.color,'color');
      if(!Array.isArray(cfg.effectColors)||cfg.effectColors.length!==3)fail('palette');
      let colors=[0,1,2].map(i=>color(cfg.effectColors[i],'palette color'));
      if(effect===0)colors=[single,single,single];
      if(effect===3&&Object.hasOwn(legacy,key))colors[0]=color(legacy[key],'legacy base');
      const flags=paletteFlags(cfg.allColors);
      if(cfg.starAllColors!==undefined)boolean(cfg.starAllColors,'starAllColors');
      const spectrum=effect===3?!!flags['Интерактивный:base']:
        effect===6&&!Object.hasOwn(flags,'Звёзды')?!!cfg.starAllColors:!!flags[cfg.effect];
      // Layer2 covers the whole device; per-key base fields above stay intact.
      const reaction=deviceReaction;
      const options=1|(spectrum?2:0)|(effect===3&&flags['Интерактивный']?4:0)|
        (reaction.enabled?8:0)|(reaction.allColors?16:0)|(['tap','cross','ripple'].indexOf(reaction.mode??'tap')<<5);
      if(reaction.enabled){const mode=options&96;if(activeReactionMode!==null&&activeReactionMode!==mode)fail('слой 2 использует несколько режимов');activeReactionMode=mode;}
      bytes.set([effect,cfg.brightness,cfg.speed,direction,options,reaction.brightness],at);
      colors.forEach((c,i)=>bytes.set(c,at+6+3*i));
      bytes.set(color(cfg.effectColors[1],'reaction'),at+15);
      bytes.set(color(reaction.color,'overlay'),at+18);
      if(usesDefault)defaultOffset=at;
    });
    if(layout.schema===3)medvedWriteLayers3(layout,bytes,snapshot);
    return bytes;
  });
  // These preferences are metadata, not wire fields or a claim of cross-device clock sync.
  return {target:layout.target,mapId:layout.mapId,selected,enabled:snapshots[selected].light,profiles,preferences};
}

// Decode only the representable schema-2 form used by the editor. Unknown
// fields are rejected, never silently dropped when a device profile is edited.
function medvedRgbHex(bytes,at){
  const rgb=(bytes[at]<<16)|(bytes[at+1]<<8)|bytes[at+2];
  return '#'+rgb.toString(16).padStart(6,'0');
}
function medvedDecodeRgbProfile(layout,object,template){
  if(object?.[0]===3)return medvedReadLayers3(layout,object,template,(bytes,base)=>medvedDecodeRgbProfile(layout,bytes,base));
  const fail=()=>{throw Error('KD: сохранённый RGB-профиль имеет неподдерживаемый формат.');};
  if(!layout||layout.target!==1||layout.mapId!==0x4b520001||layout.slots.length!==85||!Array.isArray(object)||object.length!==2048||object.some(v=>!Number.isInteger(v)||v<0||v>255))fail();
  const bytes=Uint8Array.from(object),view=new DataView(bytes.buffer),directions=['right','down','left','up'];
  if(bytes[0]!==2||bytes[1]!==85||bytes[2]<1||bytes[2]>6||bytes[3]>5)fail();
  const color=at=>medvedRgbHex(bytes,at);
  const snapshot=JSON.parse(JSON.stringify(template));
  const original={...snapshot};
  snapshot.keyLighting={...snapshot.keyLighting};snapshot.keyColors={...snapshot.keyColors};
  // Updating the global KD editor fields must not recolor the NUM preview.
  const foreign={effect:original.effect,brightness:original.brightness,speed:original.speed,direction:original.direction,color:original.color,effectColors:[...original.effectColors],allColors:{...(original.allColors||{})},starAllColors:!!original.starAllColors};
  foreign.reactiveLayer=original.reactiveLayer?{...JSON.parse(JSON.stringify(original.reactiveLayer)),mode:original.reactiveLayer.mode||'tap'}:{enabled:false,color:'#32d8e7',allColors:false,brightness:5,mode:'tap'};
  for(let i=0;i<21;i++){const uid='NUM:'+i;if(!snapshot.keyLighting[uid])snapshot.keyLighting[uid]=JSON.parse(JSON.stringify(foreign));}
  let first=null,firstActiveLayer=null,activeReactionMode=null;const originalLayers=[];
  layout.slots.forEach((uid,index)=>{
    if(typeof uid!=='string'||!/^KD:(0|[1-9][0-9]*)$/.test(uid))fail();
    const at=8+24*index,effect=bytes[at],options=bytes[at+4];
    if(effect>=medvedRgbEffects.length||bytes[at+1]>5||bytes[at+2]<1||bytes[at+2]>6||bytes[at+3]>3||effect===2&&(bytes[at+3]&1)||options>127||(options&96)===96||!(options&1)||bytes[at+5]>5||bytes[at+21]||bytes[at+22]||bytes[at+23])fail();
    const palette=[color(at+6),color(at+9),color(at+12)],reaction=color(at+15);
    if((effect===0?palette.some(c=>c!==palette[0]):reaction!==palette[1])||effect===4&&(options&2)||effect!==3&&(options&4))fail();
    // Static writes three copies of color but still serializes effectColors[1]
    // as the reaction color. Restore it independently from the base palette.
    if(effect===0)palette[1]=reaction;
    const name=medvedRgbEffects[effect],allColors={};
    if(options&2)allColors[effect===3?'Интерактивный:base':name]=true;
    if(options&4)allColors['Интерактивный']=true;
    const mode=(options>>5)&3;
    if((options&9)===9){if(activeReactionMode!==null&&activeReactionMode!==mode)fail();activeReactionMode=mode;}
    const config={effect:name,brightness:bytes[at+1],speed:bytes[at+2],direction:directions[bytes[at+3]],color:palette[0],effectColors:palette,allColors,starAllColors:effect===6&&!!(options&2),reactiveLayer:{enabled:!!(options&8),allColors:!!(options&16),brightness:bytes[at+5],color:color(at+18),...(mode?{mode:['tap','cross','ripple'][mode]}:{})}};
    originalLayers.push(config.reactiveLayer);if((options&9)===9&&!firstActiveLayer)firstActiveLayer=config.reactiveLayer;
    snapshot.keyLighting[uid]=config;delete snapshot.keyColors[uid];if(!first)first=config;
  });
  const commonMode=activeReactionMode??(['tap','cross','ripple'].indexOf(first.reactiveLayer.mode||'tap'));
  const canonical={...(firstActiveLayer||first.reactiveLayer)};delete canonical.mode;if(commonMode)canonical.mode=['tap','cross','ripple'][commonMode];
  const overlayCanonicalized=originalLayers.some(layer=>layer.enabled!==canonical.enabled||
    layer.allColors!==canonical.allColors||layer.brightness!==canonical.brightness||
    layer.color!==canonical.color||(layer.mode||'tap')!==(canonical.mode||'tap'));
  first={...first,reactiveLayer:{...canonical}};
  for(const uid of layout.slots)snapshot.keyLighting[uid].reactiveLayer={...canonical};
  Object.assign(snapshot,JSON.parse(JSON.stringify(first)),{brightnessSchema:2,brightness:bytes[3],speed:bytes[2]});
  // The reaction layer is uniform now. Compare the decoded base effect
  // directly, including its two independent palette flags.
  const paletteOption=snapshot.effect==='Интерактивный'?'Интерактивный:base':snapshot.effect;
  for(const uid of layout.slots){
    const cfg=snapshot.keyLighting[uid];
    if(cfg&&cfg.effect===snapshot.effect&&cfg.brightness===snapshot.brightness&&cfg.speed===snapshot.speed&&
      cfg.direction===snapshot.direction&&cfg.color===snapshot.color&&
      cfg.allColors[paletteOption]===snapshot.allColors[paletteOption]&&
      cfg.allColors['Интерактивный']===snapshot.allColors['Интерактивный']&&
      cfg.effectColors.every((color,index)=>color===snapshot.effectColors[index]))
      delete snapshot.keyLighting[uid];
  }
  return {snapshot,seed:view.getUint32(4,true),overlayCanonicalized};
}
