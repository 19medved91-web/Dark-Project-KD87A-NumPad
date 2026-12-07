// Pure RGB brightness data. No DOM, storage, timers or hardware.
const medvedRgbBrightness=Object.freeze({
  schema:2,
  level(value,fallback=5){return typeof value==='number'&&Number.isFinite(value)?Math.max(0,Math.min(5,Math.round(value))):fallback;},
  power(value){return this.level(value)/5;},
  percent(value){return this.level(value)*20;},
  snapPercent(value){return this.percent(value/20);},
  label(value){const n=this.level(value);return n+'/5 · '+(n*20)+'%';},
  // Preserve approximate light output of old1..6 settings, not their old ordinal.
  // Migration is a copy and is marked, so repeated imports cannot darken again.
  snapshot(value){
    if(!value)return value;
    const s=JSON.parse(JSON.stringify(value));
    for(const entries of [s.previewBackgrounds,s.previewEffectLevels]){
      for(const effects of Object.values(entries||{}))for(const settings of Object.values(effects||{})){
        if(!settings||typeof settings!=='object')continue;
        if(Number.isFinite(settings.brightness))settings.brightness=this.snapPercent(settings.brightness);
        delete settings.backgroundSpeed;
      }
    }
    // In 1.0.6 a linked background used the former effect slider's brightness.
    // Materialize that visible background once, without retaining its link to brightness.
    if(s.previewEffectLevels){
      const levels=s.previewEffectLevels,old=s.previewBackgrounds||{},next={...old};
      for(const uid of new Set([...Object.keys(levels),...Object.keys(old)])){
        const device=uid.split(':')[0],group=levels[uid]||{};
        const effects=new Set([...Object.keys(group),...Object.keys(old[uid]||{})]);
        for(const effect of effects){
          const entry=group[effect]??levels[device]?.[effect];
          if(!entry)continue;
          const bg=old[uid]?.[effect]??old[device]?.[effect]??{color:'#ffffff',allColors:false,brightness:0};
          const cfg=s.keyLighting?.[uid]??(uid==='NUM'?s.keyLighting?.['NUM:0']:null)??s;
          const brightness=entry.linked?(entry.brightness??this.percent(cfg.brightness)):bg.brightness;
          next[uid]={...next[uid],[effect]:{...bg,brightness,movesWithEffect:!!entry.linked}};
        }
      }
      s.previewBackgrounds=next;
      delete s.previewEffectLevels;
    }
    if(s.brightnessSchema===2)return s;
    if(s.brightnessSchema!==undefined&&s.brightnessSchema!==1)throw new Error('Неизвестная шкала яркости');
    const convert=v=>typeof v==='number'&&Number.isFinite(v)?Math.round(Math.max(1,Math.min(6,v))*5/6):5;
    const layer=c=>{if(c&&typeof c==='object'&&!Array.isArray(c))c.brightness=convert(c.brightness);};
    layer(s);layer(s.reactiveLayer);
    for(const c of Object.values(s.keyLighting||{})){layer(c);layer(c?.reactiveLayer);}
    s.brightnessSchema=2;return s;
  },
  profile(value){const p=JSON.parse(JSON.stringify(value));p.draft=this.snapshot(p.draft);p.saved=this.snapshot(p.saved);return p;}
});
