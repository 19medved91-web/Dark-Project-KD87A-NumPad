// Data-only recorder; caller supplies real event data and a monotonic local timestamp.
function medvedMacroRecordingTarget(selected,id) {
  if(selected && Array.isArray(selected.steps) && selected.steps.length===0&&selected.id>=1&&selected.id<=20)return selected;
  if(!Number.isSafeInteger(id)||id<1||id>20)throw new Error('Invalid macro identity');
  return {id,name:'M'+id+' — Новый макрос',steps:[]};
}
function medvedMacroSession(start) {
  if (!Number.isFinite(start)) throw new Error('Invalid recording start');
  const steps=[],held=new Map();let last=0,closed=false;
  function append(type,event,now,synthetic=false) {
    if(closed||!['down','up','wheel'].includes(type)||!Number.isFinite(now)||now<start)return false;
    const atMs=Math.max(last,Math.min(10000,Math.round(now-start)));
    const code=typeof event.code==='string'?event.code:'',key=typeof event.key==='string'?event.key:'';
    const identity=code||key;
    // A key held before recording has neither a captured press nor ownership.
    if((type==='up'||type==='down'&&event.repeat)&&!held.has(identity))return false;
    steps.push({type,code,key,repeat:type==='down'&&!!event.repeat,synthetic,atMs,delay:atMs-last});
    last=atMs;
    if(type==='down')held.set(identity,{code,key});else if(type==='up')held.delete(identity);
    return true;
  }
  return {
    steps,
    append(type,event,now){if(now-start>=10000){this.finish(now);return false;}return append(type,event,now);},
    finish(now){
      if(closed)return last;
      if(!Number.isFinite(now)||now<start)throw new Error('Invalid recording stop');
      const end=Math.max(last,Math.min(10000,Math.round(now-start)));
      for(const event of [...held.values()])append('up',event,start+end,true);
      closed=true;held.clear();last=end;return end;
    },
    get closed(){return closed;}
  };
}
