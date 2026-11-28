// Pure RGB brightness data. No DOM, storage, timers or hardware.
const medvedRgbBrightness=Object.freeze({
  schema:2,
  level(value,fallback=5){return typeof value==='number'&&Number.isFinite(value)?Math.max(0,Math.min(5,Math.round(value))):fallback;},
  power(value){return this.level(value)/5;},
  percent(value){return this.level(value)*20;},
  label(value){const n=this.level(value);return n+'/5 · '+(n*20)+'%';},
  // Preserve approximate light output of old1..6 settings, not their old ordinal.
  // Migration is a copy and is marked, so repeated imports cannot darken again.
  snapshot(value){
    if(!value)return value;
    const s=JSON.parse(JSON.stringify(value));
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
