// Profile data only. Seeds belong to each profile and target, not to an upload.
const medvedRgbProfileData=Object.freeze({
  withSeeds(profile,nextSeed){
    const p=JSON.parse(JSON.stringify(profile));
    const uint=v=>Number.isInteger(v)&&v>=0&&v<=0xffffffff;
    if(p.rgbSeeds===undefined){
      if(typeof nextSeed!=='function')throw new Error('Нет источника параметров RGB');
      p.rgbSeeds={schema:1,kd:nextSeed(),num:nextSeed()};
    }
    const s=p.rgbSeeds;
    if(!s||Array.isArray(s)||s.schema!==1||!uint(s.kd)||!uint(s.num))
      throw new Error('Повреждены сохранённые параметры RGB-профиля');
    if(p.savedRgbSeeds===undefined)p.savedRgbSeeds={...s};
    const saved=p.savedRgbSeeds;
    if(!saved||Array.isArray(saved)||saved.schema!==1||!uint(saved.kd)||!uint(saved.num))throw new Error('Повреждены параметры сохранённого RGB-профиля');
    return p;
  },
  withControls(profile,legacy={}){
    const p=JSON.parse(JSON.stringify(profile));
    const valid=(v,lo,hi)=>Number.isInteger(v)&&v>=lo&&v<=hi;
    const fallback={brightness:valid(legacy.masterBrightness,0,5)?legacy.masterBrightness:5,speed:valid(legacy.masterSpeed,1,6)?legacy.masterSpeed:4};
    const controls=value=>{
      if(value===undefined)return {...fallback};
      if(!value||!valid(value.brightness,0,5)||!valid(value.speed,1,6))throw new Error('Повреждены параметры RGB-профиля');
      return {brightness:value.brightness,speed:value.speed};
    };
    p.controls=controls(p.controls);p.savedControls=p.savedControls===undefined?{...p.controls}:controls(p.savedControls);
    return p;
  },
  controls(profiles){
    const values=[1,2,3].map(i=>this.withControls(profiles[i]));
    return {brightness:values.map(p=>p.controls.brightness),speed:values.map(p=>p.controls.speed),enabled:values.map(p=>!!p.draft.light)};
  },
  dirty(profile){return !!profile.overlayMigrationRequired||JSON.stringify(profile.draft)!==JSON.stringify(profile.saved)||JSON.stringify(profile.controls)!==JSON.stringify(profile.savedControls)||JSON.stringify(profile.rgbSeeds)!==JSON.stringify(profile.savedRgbSeeds);},
  scene(layout,profiles,selected){
    if(!layout||![1,2].includes(layout.target))throw new Error('Неизвестное устройство RGB');
    const snapshots=[],seeds=[],target=layout.target===1?'kd':'num';
    for(const index of [1,2,3]){
      // Missing seeds must be migrated and saved with the profile, never on send.
      const p=this.withSeeds(profiles[index]);
      snapshots.push(p.draft);seeds.push(p.rgbSeeds[target]);
    }
    return medvedEncodeRgbScene(layout,snapshots,selected,seeds);
  }
});
