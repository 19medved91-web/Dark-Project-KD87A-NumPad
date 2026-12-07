// Pure data codec. Key map is independent of RGB; no transport or persistence here.
const medvedFnCommands=Object.freeze({profile_1:1,profile_2:2,profile_3:3,light_on_off:4,
  winlock:6,mute:7,vol_down:8,vol_up:9,play_pause:10,print_screen:11,
  scroll_lock:12,pause:13,brightness_up:15,brightness_down:16,
  effect_speed_up:17,effect_speed_down:21,media_prev:22,media_next:23,media_stop:24,
  // HID Consumer usages for Fn IDs 25–35, in order (hex):
  // 194, 192, 18A, 183, 223, 227, 226, 224, 225, 22A, 221.
  launch_computer:25,launch_calculator:26,launch_mail:27,launch_player:28,
  browser_home:29,browser_refresh:30,browser_stop:31,browser_back:32,
  browser_forward:33,browser_favorites:34,browser_search:35});
const retiredFnCommands=new Set(['light_stop_play','current_effect','effect_direction']);
const medvedFixedFnUsages=Object.freeze([0x29,0x3a,0x4c,0xe3]);
function medvedRemoveRetiredFnBindings(assignments) {
  if(!assignments||typeof assignments!=='object'||Array.isArray(assignments))throw new Error('Повреждены назначения Fn.');
  return Object.fromEntries(Object.entries(assignments).filter(([uid,command])=>{
    const key=medvedFnKey(uid);
    return !retiredFnCommands.has(command)&&!(key&&medvedKdKeyMap.lookup[key.slot]===0xe3);
  }).map(([uid,command])=>[uid,command==='stop'?'play_pause':command]));
}
function medvedFnKey(uid) {
  if(typeof uid!=='string'||!/^KD:(0|[1-9][0-9]*)$/.test(uid))return null;
  const i=Number(uid.slice(3));
  if(i>=medvedKdKeyMap.slots.length)return null;
  const slot=medvedKdKeyMap.slots[i],raw=medvedKdKeyMap.lookup[slot];
  return {slot,assignable:raw!==0xaf&&!medvedFixedFnUsages.includes(raw)};
}
function medvedFnAssignedUid(assignments,command,exceptUid) {
  if(typeof exceptUid!=='string'||!/^(KD|NUM):\d+$/.test(exceptUid))return '';
  const prefix=exceptUid.split(':')[0]+':';
  return Object.keys(assignments||{}).find(uid=>uid!==exceptUid&&uid.startsWith(prefix)&&assignments[uid]===command)||'';
}
function medvedEncodeFn(target,mapId,assignments) {
  if(target!==1||mapId!==medvedKdKeyMap.id)throw new Error('Карта Fn устройства не подтверждена.');
  if(!assignments||typeof assignments!=='object'||Array.isArray(assignments))throw new Error('Повреждены назначения Fn.');
  const b=new Uint8Array(184),view=new DataView(b.buffer),seen=new Set();
  b[0]=1;view.setUint16(2,88,true);view.setUint32(4,mapId,true);
  for(const [uid,command] of Object.entries(assignments)) {
    // The combined UI draft may contain NUM. Its independent map belongs to phase two.
    if(/^NUM:(0|[1-9][0-9]*)$/.test(uid)&&Number(uid.slice(4))<21)continue;
    const key=medvedFnKey(uid);
    if(!key||!key.assignable||typeof command!=='string'||!Object.hasOwn(medvedFnCommands,command)||seen.has(command))
      throw new Error('Недопустимое назначение Fn: '+uid);
    seen.add(command);view.setUint16(8+key.slot*2,medvedFnCommands[command],true);
  }
  return b;
}
