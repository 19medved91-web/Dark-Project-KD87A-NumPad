const storeClockStorage=(()=>{
  const saved=window.__nativeClockAppearance??{};
  const native=window.chrome?.webview;
  const pending=new Map();
  const chunkSize=256*1024;
  let sequence=0;

  function send(command,data){
    if(!native)throw new Error('Связь с приложением недоступна.');
    native.postMessage({command,...data});
  }

  function base64(bytes){
    let binary='';
    for(let offset=0;offset<bytes.length;offset+=8192){
      binary+=String.fromCharCode(...bytes.subarray(offset,offset+8192));
    }
    return btoa(binary);
  }

  function request(slot,write){
    const id=++sequence;
    return new Promise((resolve,reject)=>{
      const timer=setTimeout(()=>{
        pending.delete(id);
        reject(new Error('Приложение не подтвердило сохранение оформления.'));
      },20000);
      pending.set(id,{slot,resolve,reject,timer});
      Promise.resolve().then(()=>write(id)).catch(error=>{
        if(!pending.has(id))return;
        clearTimeout(timer);
        pending.delete(id);
        reject(error);
      });
    });
  }

  window.__storeClockSaved=reply=>{
    const operation=pending.get(reply?.id);
    if(!operation||operation.slot!==reply.slot)return;
    pending.delete(reply.id);
    clearTimeout(operation.timer);
    if(reply.ok)operation.resolve(reply.asset);
    else operation.reject(new Error(reply.message||'Не удалось сохранить оформление.'));
  };

  function saveValue(target,field,value){
    return request(target,id=>send('storeClockValue',{target,id,field,value}));
  }

  function saveAsset(slot,file){
    return request(slot,async id=>{
      if(!file){
        send('storeClockClear',{slot,id});
        return;
      }
      send('storeClockBegin',{slot,id,name:file.name,mime:file.type,size:file.size});
      try{
        for(let offset=0;offset<file.size;offset+=chunkSize){
          const bytes=new Uint8Array(await file.slice(offset,offset+chunkSize).arrayBuffer());
          if(!pending.has(id))return;
          send('storeClockChunk',{slot,id,offset,base64:base64(bytes)});
        }
      }finally{
        send('storeClockFinish',{slot,id});
      }
    });
  }

  async function readAsset(asset,signal){
    if(asset instanceof File)return asset;
    const response=await fetch(asset.url,{credentials:'omit',cache:'no-store',signal});
    if(!response.ok)throw new Error('Сохранённый файл недоступен.');
    const data=await response.blob();
    if(data.size!==asset.size)throw new Error('Сохранённый файл повреждён.');
    return new File([data],asset.name,{type:asset.mime});
  }

  const reset=()=>request('background',id=>send('storeClockReset',{slot:'background',id}));
  const listFonts=()=>request('clock',id=>send('storeClockListFonts',{slot:'clock',id}));
  return {saved,saveValue,saveAsset,readAsset,reset,listFonts};
})();
