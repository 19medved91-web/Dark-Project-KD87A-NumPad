const storeThemeExport=(()=>{
  const width=240,height=135,headerBytes=32,maxBytes=130816;
  const digits=Array.from('0123456789');
  const weekdays=['Воскресенье','Понедельник','Вторник','Среда','Четверг','Пятница','Суббота'];
  const days=Array.from({length:31},(_,index)=>String(index+1));
  const months=['января','февраля','марта','апреля','мая','июня','июля','августа','сентября','октября','ноября','декабря'];
  const indicatorLabels=['WIN','CAPS','FN','INS'];
  const eventCount=15,eventEntryBytes=8,trackEntryBytes=12,trackRecordBytes=8;
  const legacyExpandedBytes=4714464,expandedBytes=6418400,expandedStart=131040;
  const dictionaryBlockBytes=512,dictionaryFooterBytes=16,dictionaryMagic=0x3144424d;
  const unit=value=>Math.max(0,Math.min(1,value));
  const mix=(a,b,t)=>a+(b-a)*unit(t);
  const fade=(age,duration,enter,exit)=>unit(Math.min(enter?age/enter:1,(duration-age)/exit));

  function capacityError(required,available){
    const size=bytes=>bytes.toLocaleString('ru-RU')+' Б ('+
      (bytes/1048576).toLocaleString('ru-RU',{maximumFractionDigits:2})+' МиБ)';
    const error=new Error('Оформление занимает '+size(required)+', доступно '+size(available)+'.');
    error.code='theme-capacity';
    error.requiredBytes=required;
    error.capacityBytes=available;
    return error;
  }

  function bezier(t,x1,y1,x2,y2){
    t=unit(t);
    const value=(u,a,b)=>3*(1-u)**2*u*a+3*(1-u)*u*u*b+u**3;
    let lo=0,hi=1;
    for(let i=0;i<14;i++){
      const mid=(lo+hi)/2;
      if(value(mid,x1,x2)<t)lo=mid;else hi=mid;
    }
    return t===0||t===1?t:value((lo+hi)/2,y1,y2);
  }

  function rgb565(red,green,blue){
    return (red>>3)<<11|(green>>2)<<5|(blue>>3);
  }

  function ink(color){
    return rgb565(...color.match(/[0-9a-f]{2}/gi).map(component=>parseInt(component,16)));
  }

  function pixelColor(pixels,index){
    return rgb565(pixels[index],pixels[index+1],pixels[index+2]);
  }

  async function eyePatches(context,open,theme,format){
    const paints=format>=3&&theme.eyeFrames?await theme.eyeFrames(context):
      theme.closedEyes?[theme.closedEyes]:[];
    if(!paints.length)return null;
    if(paints.length!==(format>=3?8:1))throw new Error('Неверный набор кадров глаз KD.');
    const images=[];
    let left=width,top=height,right=-1,bottom=-1;
    for(const paint of paints){
      context.putImageData(open,0,0);
      paint(context);
      const image=context.getImageData(0,0,width,height);
      images.push(image);
      for(let y=0;y<height;y++)for(let x=0;x<width;x++){
        const index=(y*width+x)*4;
        if(pixelColor(open.data,index)===pixelColor(image.data,index))continue;
        left=Math.min(left,x);
        top=Math.min(top,y);
        right=Math.max(right,x);
        bottom=Math.max(bottom,y);
      }
    }
    if(right<0)return null;
    const w=right-left+1,h=bottom-top+1;
    if(w*h*2>8192)throw new Error('Область анимации превышает размер пакета для KD.');
    return {x:left,y:top,w,h,images};
  }

  function surface(w,h){
    const canvas=document.createElement('canvas');
    canvas.width=w;
    canvas.height=h;
    return canvas.getContext('2d',{willReadFrequently:true});
  }

  function measure(context,labels){
    return labels.reduce((bounds,label)=>{
      const metrics=context.measureText(label);
      bounds.width=Math.max(bounds.width,metrics.actualBoundingBoxLeft+metrics.actualBoundingBoxRight);
      bounds.ascent=Math.max(bounds.ascent,metrics.actualBoundingBoxAscent);
      bounds.descent=Math.max(bounds.descent,metrics.actualBoundingBoxDescent);
      return bounds;
    },{width:0,ascent:0,descent:0});
  }

  function masks(bytes,offset,rect,font,labels,draw,dividerRow){
    const context=surface(rect.w,rect.h);
    context.font=font;
    const stride=Math.ceil(rect.w/8);
    for(const [index,label] of labels.entries()){
      context.clearRect(0,0,rect.w,rect.h);
      draw(context,label,index);
      const pixels=context.getImageData(0,0,rect.w,rect.h).data;
      let left=rect.w,right=-1;
      for(let y=0;y<rect.h;y++)for(let x=0;x<rect.w;x++){
        if(pixels[(y*rect.w+x)*4+3]<96)continue;
        bytes[offset+y*stride+(x>>3)]|=1<<(x&7);
        if(dividerRow!==undefined){
          left=Math.min(left,x);
          right=Math.max(right,x);
        }
      }
      if(dividerRow!==undefined){
        const rowOffset=offset+dividerRow*stride;
        for(let x=left;x<=right;x++)bytes[rowOffset+(x>>3)]|=1<<(x&7);
      }
      offset+=stride*rect.h;
    }
    return offset;
  }

  function paintText(context,label,anchor,align,baseline,scaleX,scaleY){
    const metrics=context.measureText(label);
    const width=metrics.actualBoundingBoxLeft+metrics.actualBoundingBoxRight;
    const left=anchor-width*scaleX*align;
    context.save();
    context.translate(left,baseline);
    context.scale(scaleX,scaleY);
    context.fillText(label,metrics.actualBoundingBoxLeft,0);
    context.restore();
  }

  function clockMasks(bytes,offset,rect){
    let bounds,scaleX,scaleY,baseline;
    return masks(bytes,offset,rect,rect.font,[...digits,':'],(context,label,index)=>{
      if(index===0){
        bounds=measure(context,digits);
        scaleX=(rect.w-2)/bounds.width;
        scaleY=(rect.h-2)/(bounds.ascent+bounds.descent);
        baseline=1+bounds.ascent*scaleY;
      }
      if(index<digits.length)paintText(context,label,rect.w/2,.5,baseline,scaleX,scaleY);
      else{
        if(rect.colonFont)context.font=rect.colonFont;
        const colon=measure(context,[label]);
        if(!colon.width)return;
        const colonScaleX=Math.min(scaleX,(rect.colon-2)/colon.width);
        const colonScaleY=rect.colonFont ? Math.min(scaleY,(rect.h-2)/(colon.ascent+colon.descent)) : scaleY;
        const centeredBaseline=rect.h/2+(colon.ascent-colon.descent)*colonScaleY/2;
        paintText(context,label,rect.colon/2,.5,centeredBaseline,colonScaleX,colonScaleY);
      }
    });
  }

  function calendarMasks(bytes,offset,rect,labels,date){
    let baseline,scale,anchor;
    const dividerRows=rect.dividerRows??0;
    const textHeight=rect.h-dividerRows;
    return masks(bytes,offset,rect,rect.font,labels,(context,label,index)=>{
      if(index===0){
        const bounds=measure(context,labels);
        const dayWidth=date?measure(context,days).width:0;
        const monthWidth=date?measure(context,labels.slice(days.length)).width:0;
        const gap=date?context.measureText(' ').width:0;
        const textWidth=date?dayWidth+gap+monthWidth:bounds.width;
        scale=Math.min((rect.w-2)/textWidth,(textHeight-2)/(bounds.ascent+bounds.descent));
        baseline=(textHeight+(bounds.ascent-bounds.descent)*scale)/2;
        anchor=date?(rect.w-textWidth*scale)/2+(dayWidth+gap/2)*scale:rect.w/2;
        if(date)anchor=[anchor-gap*scale/2,anchor+gap*scale/2];
      }
      const part=date&&index>=days.length?1:0;
      paintText(context,label,date?anchor[part]:anchor,date?1-part:.5,baseline,scale,scale);
    },dividerRows?rect.h-1:undefined);
  }

  function paintIndicators(context,indicators){
    context.save();
    context.font=indicators.font;
    context.textAlign='left';
    context.textBaseline='alphabetic';
    const inkMetrics=new Map();
    const inset=indicators.inset??2;
    const inner=inset-1;
    for(const [index,{x,y,w,h,font}] of indicators.rects.entries()){
      context.font=font??indicators.font;
      context.fillStyle=indicators.border;
      context.fillRect(x-inset,y-inset,w+2*inset,h+2*inset);
      context.fillStyle=indicators.lamp;
      context.fillRect(x-inner,y-inner,w+2*inner,h+2*inner);
      context.fillStyle=indicators.label;
      let bounds=inkMetrics.get(context.font);
      if(!bounds){
        bounds=context.measureText('WINCAPSFNINSNUM');
        inkMetrics.set(context.font,bounds);
      }
      const label=indicatorLabels[index]??'NUM';
      const bearing=context.measureText(label).actualBoundingBoxLeft;
      // Align visible uppercase ink with the lamp, on the native LCD pixel
      // grid. Canvas "middle" aligns the font em box, which differs by font.
      const baseline=Math.round(y+h/2+(bounds.actualBoundingBoxAscent-bounds.actualBoundingBoxDescent)/2);
      context.fillText(label,Math.round(x+w+2+inset+bearing),baseline);
    }
    context.restore();
  }

  function writeIndicators(bytes,header,offset,indicators){
    for(const {x,y,w,h} of indicators.rects){
      if(![x,y,w,h].every(Number.isInteger)||x<0||y<0||w<1||w>16||h<1||h>16||
        x+w>width||y+h>height)throw new Error('Неверная область индикатора KD.');
      bytes.set([x,y,w,h],offset);
      header.setUint16(offset+4,ink(indicators.active),true);
      offset+=6;
    }
    return offset;
  }

  function eventPalette(colors,withAlpha){
    const axes=withAlpha?4:3;
    const channels=color=>[(color>>11)&31,((color>>5)&63)/2,color&31,(color>>16)*2];
    const points=[...colors].map(([color,count])=>({color,count,channels:channels(color)}));
    if(points.length<=15)return points.map(point=>point.color);
    const boxes=[points];
    while(boxes.length<15){
      let best=-1,axis=0,score=-1;
      for(const [index,box] of boxes.entries()){
        if(box.length<2)continue;
        const ranges=Array.from({length:axes},(_,channel)=>{
          let min=31.5,max=0;
          for(const point of box){
            min=Math.min(min,point.channels[channel]);
            max=Math.max(max,point.channels[channel]);
          }
          return max-min;
        });
        const spread=Math.max(...ranges);
        const rank=spread*box.reduce((sum,point)=>sum+point.count,0);
        if(rank>score){best=index;axis=ranges.indexOf(spread);score=rank;}
      }
      if(best<0)break;
      const box=boxes[best].sort((a,b)=>a.channels[axis]-b.channels[axis]);
      const half=box.reduce((sum,point)=>sum+point.count,0)/2;
      let split=1,total=box[0].count;
      while(total<half&&split<box.length-1)total+=box[split++].count;
      boxes.splice(best,1,box.slice(0,split),box.slice(split));
    }
    return boxes.map(box=>{
      const totals=[0,0,0,0];
      let count=0;
      for(const point of box){
        count+=point.count;
        for(let axis=0;axis<axes;axis++)totals[axis]+=point.channels[axis]*point.count;
      }
      return Math.round(totals[0]/count)<<11|Math.round(2*totals[1]/count)<<5|
        Math.round(totals[2]/count)|Math.round(totals[3]/(2*count))<<16;
    });
  }

  function eventSprite({canvas,x,y},withAlpha=false){
    const w=canvas.width,h=canvas.height;
    if(![x,y,w,h].every(Number.isInteger)||x<0||y<0||w<1||h<1||x+w>width||y+h>height)
      throw new Error('Неверная область анимации KD.');
    const pixels=canvas.getContext('2d').getImageData(0,0,w,h).data;
    const paletteBytes=withAlpha?38:30;
    const keyAt=i=>{
      const alpha=withAlpha?Math.round(pixels[i+3]/17):Number(pixels[i+3]>=112);
      return alpha?(pixelColor(pixels,i)|(withAlpha?alpha<<16:0)):-1;
    };
    const colors=new Map();
    for(let i=0;i<pixels.length;i+=4){
      const color=keyAt(i);
      if(color<0)continue;
      colors.set(color,(colors.get(color)??0)+1);
    }
    const palette=eventPalette(colors,withAlpha);
    const codes=new Map();
    for(const color of colors.keys()){
      let best=0,distance=Infinity;
      for(const [index,ink] of palette.entries()){
        const dr=((color>>11)&31)-((ink>>11)&31),dg=((color>>5)&63)-((ink>>5)&63),db=(color&31)-(ink&31);
        const da=(color>>16)-(ink>>16);
        const delta=4*dr*dr+dg*dg+4*db*db+24*da*da;
        if(delta<distance){best=index;distance=delta;}
      }
      codes.set(color,best+1);
    }
    const runs=[],rows=[];
    function emit(code,count){
      if(code===0&&count>=16)runs.push(0xf0,count-16);
      else if(count)runs.push((count-1)<<4|code);
    }
    for(let row=0;row<h;row++){
      rows.push(runs.length);
      let previous=-1,count=0;
      for(let column=0;column<w;column++){
        const at=(row*w+column)*4;
        const code=codes.get(keyAt(at))??0;
        if(code===previous&&(code===0||count<16)){count++;continue;}
        emit(previous,count);
        previous=code;count=1;
      }
      if(previous!==0||count!==w)emit(previous,count);
    }
    rows.push(runs.length);
    const bytes=new Uint8Array(paletteBytes+2*rows.length+runs.length);
    const header=new DataView(bytes.buffer);
    palette.forEach((ink,index)=>{
      header.setUint16(index*2,ink,true);
      if(withAlpha)bytes[30+(index>>1)]|=(ink>>16)<<((index&1)*4);
    });
    rows.forEach((start,index)=>header.setUint16(paletteBytes+index*2,start,true));
    bytes.set(runs,paletteBytes+rows.length*2);
    return {x,y,w,h,bytes};
  }

  async function eventAtlas(theme){
    const events=[];
    for(let index=0;index<eventCount;index++)events.push(eventSprite(await theme.events(index)));
    const total=events.reduce((sum,event)=>sum+event.bytes.length,0);
    if(total>65535)throw new Error('Анимации превышают размер атласа KD.');
    const tableBytes=eventCount*eventEntryBytes;
    const bytes=new Uint8Array(tableBytes+total);
    const header=new DataView(bytes.buffer);
    let offset=0;
    for(const [index,event] of events.entries()){
      const {x,y,w,h,bytes:payload}=event;
      const entry=index*eventEntryBytes;
      bytes.set([x,y,w,h],entry);
      header.setUint16(entry+4,offset,true);
      header.setUint16(entry+6,payload.length,true);
      bytes.set(payload,tableBytes+offset);
      offset+=payload.length;
    }
    return bytes;
  }

  function rawProfilePainter(panel,background,littleEndian){
    let context;
    return (sprite,{x,y,w,h})=>{
      if(!context||context.canvas.width!==w||context.canvas.height!==h)context=surface(w,h);
      if(panel){
        context.fillStyle='#000';
        context.fillRect(0,0,w,h);
      }else context.putImageData(background,-x,-y);
      if(sprite)context.drawImage(sprite.canvas,sprite.x-x,sprite.y-y);
      const pixels=context.getImageData(0,0,w,h).data;
      const bytes=new Uint8Array(w*h*2);
      const view=new DataView(bytes.buffer);
      for(let i=0;i<pixels.length;i+=4)view.setUint16(i/2,pixelColor(pixels,i),littleEndian);
      return {x,y,w,h,bytes};
    };
  }

  function trimProfile(render,times,cover){
    let left=width,top=height,right=-1,bottom=-1;
    const sprites=times.map(time=>{
      const sprite=render(time);
      const {canvas,x,y}=sprite,w=canvas.width,h=canvas.height;
      if(![x,y,w,h].every(Number.isInteger)||x<0||y<0||w<1||h<1||x+w>width||y+h>height)
        throw new Error('Неверная область профиля KD.');
      const pixels=canvas.getContext('2d').getImageData(0,0,w,h).data;
      for(let row=0;row<h;row++)for(let col=0;col<w;col++){
        if(!pixels[(row*w+col)*4+3])continue;
        left=Math.min(left,x+col);
        right=Math.max(right,x+col);
        top=Math.min(top,y+row);
        bottom=Math.max(bottom,y+row);
      }
      return sprite;
    });
    if(right<left)throw new Error('Анимация профиля KD пуста.');
    if(cover){
      left=Math.min(left,cover.x);
      top=Math.min(top,cover.y);
      right=Math.max(right,cover.x+cover.w-1);
      bottom=Math.max(bottom,cover.y+cover.h-1);
    }
    return {sprites,rect:{x:left,y:top,w:right-left+1,h:bottom-top+1}};
  }

  function pixelBlockPool(zeroSource){
    const blocks=[],buckets=new Map();
    const equal=(a,b)=>a.every((value,index)=>value===b[index]);
    const add=(pixels,offset)=>{
      const block=new Uint8Array(dictionaryBlockBytes);
      block.set(pixels.subarray(offset,offset+dictionaryBlockBytes));
      let hash=2166136261,nonzero=false;
      for(const value of block){
        nonzero ||=value!==0;
        hash=Math.imul(hash^value,16777619)>>>0;
      }
      if(zeroSource&&!nonzero)return 65535;
      const candidates=buckets.get(hash)??[];
      // Hashes only narrow the search. Reuse requires all512 exact bytes.
      for(const index of candidates)if(equal(block,blocks[index]))return index;
      if(blocks.length>=65535)throw new Error('Слишком много блоков оформления KD.');
      const index=blocks.length;
      blocks.push(block);candidates.push(index);buckets.set(hash,candidates);
      return index;
    };
    return {blocks,zeroSource,
      frame(pixels){
        const bytes=new Uint8Array(2*Math.ceil(pixels.length/dictionaryBlockBytes));
        const view=new DataView(bytes.buffer);
        for(let offset=0;offset<pixels.length;offset+=dictionaryBlockBytes)
          view.setUint16(2*(offset/dictionaryBlockBytes),add(pixels,offset),true);
        return bytes;
      }
    };
  }

  async function eventTrack(theme,index,painter,step,cover,blockPool){
    const {duration,repeatAt,render}=await theme.motion(index);
    const times=[];
    for(let time=0;time<duration;time+=step)times.push(time);
    if(repeatAt!==undefined&&!times.includes(repeatAt))times.push(repeatAt);
    times.sort((a,b)=>a-b);
    const profile=painter?trimProfile(render,times,cover):null;
    const frames=[];
    let repeat=255,rect;
    for(const [sample,time] of times.entries()){
      const frame=profile?painter(profile.sprites[sample],profile.rect):eventSprite(render(time),true);
      if(!rect)rect=frame;
      else if(['x','y','w','h'].some(axis=>frame[axis]!==rect[axis]))throw new Error('Размер кадра KD изменился.');
      const previous=frames.at(-1)?.bytes;
      if(!previous||frame.bytes.length!==previous.length||frame.bytes.some((value,i)=>value!==previous[i]))
        frames.push({time,bytes:frame.bytes});
      if(time===repeatAt)repeat=frames.length-1;
    }
    if(profile){
      const end={time:duration-1,bytes:painter(null,profile.rect).bytes};
      if(frames.at(-1).time===end.time)frames[frames.length-1]=end;
      else frames.push(end);
    }
    if(blockPool)for(const frame of frames)frame.bytes=blockPool.frame(frame.bytes);
    const tableSize=(frames.length+1)*trackRecordBytes;
    const track=new Uint8Array(tableSize+frames.reduce((sum,frame)=>sum+frame.bytes.length,0));
    const view=new DataView(track.buffer);
    let offset=tableSize;
    frames.forEach((frame,i)=>{
      view.setUint16(i*trackRecordBytes,frame.time,true);
      view.setUint16(i*trackRecordBytes+2,blockPool?1:0,true);
      view.setUint32(i*trackRecordBytes+4,offset,true);
      track.set(frame.bytes,offset);
      offset+=frame.bytes.length;
    });
    view.setUint16(frames.length*trackRecordBytes,duration,true);
    view.setUint16(frames.length*trackRecordBytes+2,blockPool?1:0,true);
    view.setUint32(frames.length*trackRecordBytes+4,offset,true);
    return {rect,track,count:frames.length,repeat,duration};
  }

  async function sharedProfileCover(theme){
    let left=width,top=height,right=0,bottom=0;
    for(let index=0;index<3;index++){
      const {duration,render}=await theme.motion(index);
      const times=[];
      for(let time=0;time<duration;time+=33)times.push(time);
      const {rect}=trimProfile(render,times);
      left=Math.min(left,rect.x);top=Math.min(top,rect.y);
      right=Math.max(right,rect.x+rect.w);bottom=Math.max(bottom,rect.y+rect.h);
    }
    return {x:left,y:top,w:right-left,h:bottom-top};
  }

  function clockDateSplit(bytes,offset,rect){
    const stride=Math.ceil(rect.w/8),size=stride*rect.h;
    let dayRight=-1,monthLeft=rect.w;
    for(let glyph=0;glyph<43;glyph++)for(let y=0;y<rect.h;y++)for(let x=0;x<rect.w;x++){
      if(!(bytes[offset+glyph*size+y*stride+(x>>3)]&(1<<(x&7))))continue;
      if(glyph<31)dayRight=Math.max(dayRight,x);
      else monthLeft=Math.min(monthLeft,x);
    }
    if(dayRight<0||monthLeft>=rect.w||dayRight>=monthLeft)
      throw new Error('Области дня и месяца KD пересекаются.');
    return Math.floor((dayRight+monthLeft+1)/2);
  }

  function clockAtlasBytes({clock,weekday,date},split,format=7){
    if(format>=9){
      const refs=(w,h)=>2*Math.ceil(w*h*2/dictionaryBlockBytes);
      return 2+29*refs(clock.w,clock.h)+2*refs(clock.colon,clock.h)+7*refs(weekday.w,weekday.h)+
        31*refs(split,date.h)+12*refs(date.w-split,date.h);
    }
    return 2+80*clock.w*clock.h+4*clock.colon*clock.h+14*weekday.w*weekday.h+
      62*split*date.h+24*(date.w-split)*date.h;
  }

  function writeClockAtlas(bytes,offset,split,flags,blockPool=null){
    const view=new DataView(bytes.buffer);
    const rect=at=>({x:bytes[at],y:bytes[at+1],w:bytes[at+2],h:bytes[at+3]});
    const clock=rect(6),weekday=rect(16),date=rect(22);
    const clockStride=Math.ceil(clock.w/8),clockPlane=clockStride*clock.h;
    const weekdayStride=Math.ceil(weekday.w/8),weekdayPlane=weekdayStride*weekday.h;
    const dateStride=Math.ceil(date.w/8),datePlane=dateStride*date.h;
    const hour=view.getUint16(12,true),minute=view.getUint16(14,true);
    const weekdayInk=view.getUint16(20,true),dateInk=view.getUint16(26,true);
    let mask=headerBytes+width*height*2;
    bytes.set([split,0],offset);offset+=2;
    const patch=(area,maskAt,stride,maskX,color,lastRowColor)=>{
      const pixels=blockPool?new Uint8Array(area.w*area.h*2):null;
      const target=blockPool?new DataView(pixels.buffer):view;
      let at=blockPool?0:offset;
      for(let y=0;y<area.h;y++)for(let x=0;x<area.w;x++){
        let pixel=view.getUint16(headerBytes+((area.y+y)*width+area.x+x)*2);
        const bit=x+maskX;
        if(maskAt>=0&&(bytes[maskAt+y*stride+(bit>>3)]&(1<<(bit&7))))
          pixel=y===area.h-1&&lastRowColor!==undefined?lastRowColor:color;
        target.setUint16(at,pixel,true);at+=2;
      }
      if(blockPool){
        const refs=blockPool.frame(pixels);bytes.set(refs,offset);offset+=refs.length;
      }else offset=at;
    };
    for(let slot=0;slot<4;slot++){
      const x=clock.x+slot*(clock.w+bytes[10])+(slot>=2?bytes[11]+bytes[10]:0);
      const count=blockPool?[3,10,6,10][slot]:10;
      for(let digit=0;digit<count;digit++)patch({...clock,x},mask+digit*clockPlane,clockStride,0,slot<2?hour:minute);
    }
    const colon={...clock,x:clock.x+2*(clock.w+bytes[10]),w:bytes[11]};
    patch(colon,mask+10*clockPlane,clockStride,0,hour);
    patch(colon,(flags&2)?mask+10*clockPlane:-1,clockStride,0,minute);
    mask+=11*clockPlane;
    for(let day=0;day<7;day++)patch(weekday,mask+day*weekdayPlane,weekdayStride,0,weekdayInk,
      (flags&4)&&(bytes[4]>=10||weekday.h===28)?dateInk:undefined);
    mask+=7*weekdayPlane;
    for(let day=0;day<31;day++)patch({...date,w:split},mask+day*datePlane,dateStride,0,dateInk);
    for(let month=0;month<12;month++)patch({...date,x:date.x+split,w:date.w-split},
      mask+(31+month)*datePlane,dateStride,split,dateInk);
    return offset;
  }

  async function eventTracks(theme,painter,budget,cover,eventPainter,storageOffset=0,blockPool=null,wholeEvents=false){
    const tableSize=eventCount*trackEntryBytes;
    const events=[];
    for(let index=0;index<eventCount;index++){
      const paint=index<3||(wholeEvents&&index<5)?painter:index>=5?eventPainter:null;
      events.push(await eventTrack(theme,index,paint,33,index<3?cover:null,paint?blockPool:null));
    }
    const size=()=>tableSize+events.reduce((sum,event)=>sum+event.track.length,0);
    if(painter&&!eventPainter)for(const step of [40,50]){
      if(size()<=budget)break;
      for(let index=0;index<3;index++)events[index]=await eventTrack(theme,index,painter,step,cover);
    }
    // Check before joining frame buffers. This common budget also covers
    // custom fonts and future theme templates without changing their motion.
    if(size()>budget)throw capacityError(storageOffset+size(),storageOffset+budget);
    const bytes=new Uint8Array(size());
    const view=new DataView(bytes.buffer);
    let offset=tableSize;
    events.forEach(({rect,track,count,repeat,duration},i)=>{
      const at=i*trackEntryBytes;
      bytes.set([rect.x,rect.y,rect.w,rect.h,count,repeat],at);
      view.setUint16(at+6,duration,true);
      view.setUint32(at+8,offset-tableSize,true);
      bytes.set(track,offset);
      offset+=track.length;
    });
    return bytes;
  }

  async function pack(themeId,theme,themeFormat){
    const {clock,weekday,date,indicators}=theme;
    if(indicators?.rects.length!==indicatorLabels.length)throw new Error('Отсутствуют индикаторы KD.');
    const format=themeFormat>=10?10:themeFormat>=9?9:themeFormat>=8?8:themeFormat>=7?7:themeFormat>=6?6:themeFormat>=5?5:themeFormat>=4?4:themeFormat>=3?3:themeFormat>=2?2:1;
    // Catalog identity stays in the PC. Firmware receives only stable behavior flags.
    const flags=theme.flags??(themeId===3?21:themeId===2?10:0);
    if(!Number.isInteger(flags)||flags<0||(flags&~31))throw new Error('Неверные свойства темы KD.');
    if(themeId>3&&format<10)throw new Error('Для дополнительных тем нужна поддержка общего формата тем KD.');
    const panel=!!(flags&1),legacyKind=panel?3:(flags&2)?2:1;
    const expandedLimit=format>=7?expandedBytes:legacyExpandedBytes;
    const plane=rect=>Math.ceil(rect.w/8)*rect.h;
    const context=surface(width,height);
    context.fillStyle='#000';
    context.fillRect(0,0,width,height);
    await theme.background(context);
    await document.fonts.ready;
    const background=context.getImageData(0,0,width,height);
    const eyes=await eyePatches(context,background,theme,format);
    if(format>=3&&format<10&&Boolean(eyes)===panel)throw new Error('Отсутствуют кадры глаз KD.');
    let strip,numStrip,defaultStrip;
    if(format>=4){
      context.putImageData(background,0,0);
      if(panel&&format<7)paintIndicators(context,theme.indicatorsNum);
      strip=context.getImageData(0,100,width,35).data;
      if(format>=7){
        if(theme.indicatorsNum?.rects.length!==5)throw new Error('Отсутствуют индикаторы NUM KD.');
        paintIndicators(context,theme.indicatorsNum);
        numStrip=context.getImageData(0,100,width,35).data;
      }
    }
    context.putImageData(background,0,0);
    if(format>=2)paintIndicators(context,indicators);
    const base=context.getImageData(0,0,width,height);
    if(format>=7)defaultStrip=context.getImageData(0,100,width,35).data;
    const pixels=base.data;
    const glyphMasks=new Uint8Array(11*plane(clock)+7*plane(weekday)+43*plane(date));
    let glyphOffset=clockMasks(glyphMasks,0,clock);
    glyphOffset=calendarMasks(glyphMasks,glyphOffset,weekday,theme.weekdays??weekdays,false);
    glyphOffset=calendarMasks(glyphMasks,glyphOffset,date,[...days,...(theme.months??months)],true);
    if(glyphOffset!==glyphMasks.length)throw new Error('Неверные маски часов KD.');
    const dateSplit=format>=7?clockDateSplit(glyphMasks,11*plane(clock)+7*plane(weekday),date):0;
    const cpuPrefix=headerBytes+width*height*2+glyphMasks.length+
      (eyes?eyes.w*eyes.h*2*eyes.images.length:0)+(format>=2?indicatorLabels.length*6:0)+
      (strip?strip.length/2+(format>=7?numStrip.length/2+30:panel?30:0):0);
    // The legacy span and expansion are physically separate NOR ranges.
    const firstLeStrip=format>=7?Math.max(cpuPrefix,expandedStart):cpuPrefix;
    const prefix=firstLeStrip+(format>=7?3*strip.length/2:0);
    const profileDma=format>=5,pixelBytes=width*height*2;
    const profileStorage=profileDma?Math.max(prefix,expandedStart):prefix;
    const clockPanels=profileDma&&panel?(format>=6?2:1):0;
    const clockAtlasOffset=profileStorage+clockPanels*pixelBytes;
    const atlasOffset=clockAtlasOffset+(format>=7?clockAtlasBytes(theme,dateSplit,format):0);
    const payloadLimit=format>=4?expandedLimit:maxBytes;
    if(atlasOffset>payloadLimit)throw capacityError(atlasOffset,payloadLimit);
    // Base replaces its whole live clock during a profile card.
    const cover=profileDma&&(flags&8)?{x:clock.x,y:clock.y,w:4*(clock.w+clock.gap)+clock.colon,h:clock.h}:
      format>=7&&panel?await sharedProfileCover(theme):
      format>=6&&panel?{x:43,y:7,w:154,h:121}:null;
    const blockPool=format>=8?pixelBlockPool(panel?profileStorage:0):null;
    function writePrefix(bytes){
      const header=new DataView(bytes.buffer);
      bytes.set([77,84,72,49,format,format>=10?flags:legacyKind,clock.x,clock.y,clock.w,clock.h,clock.gap,clock.colon]);
      header.setUint16(12,ink(clock.hour),true);
      header.setUint16(14,ink(clock.minute),true);
      bytes.set([weekday.x,weekday.y,weekday.w,weekday.h],16);
      header.setUint16(20,ink(weekday.color),true);
      bytes.set([date.x,date.y,date.w,date.h],22);
      header.setUint16(26,ink(date.color),true);
      if(eyes)bytes.set([eyes.x,eyes.y,eyes.w,eyes.h],28);
      let offset=headerBytes;
      for(let i=0;i<pixels.length;i+=4,offset+=2){
        header.setUint16(offset,pixelColor(pixels,i));
      }
      bytes.set(glyphMasks,offset);offset+=glyphMasks.length;
      for(const image of eyes?.images??[]){
        context.putImageData(image,0,0);
        if(format>=2)paintIndicators(context,indicators);
        const alternate=context.getImageData(0,0,width,height).data;
        for(let y=eyes.y;y<eyes.y+eyes.h;y++)for(let x=eyes.x;x<eyes.x+eyes.w;x++){
          header.setUint16(offset,pixelColor(alternate,(y*width+x)*4));
          offset+=2;
        }
      }
      if(format>=2)offset=writeIndicators(bytes,header,offset,indicators);
      if(strip){
        for(let i=0;i<strip.length;i+=4,offset+=2)header.setUint16(offset,pixelColor(strip,i));
        if(format>=7){
          for(let i=0;i<numStrip.length;i+=4,offset+=2)header.setUint16(offset,pixelColor(numStrip,i));
          offset=writeIndicators(bytes,header,offset,theme.indicatorsNum);
          offset=firstLeStrip;
          for(const image of [strip,defaultStrip,numStrip])
            for(let i=0;i<image.length;i+=4,offset+=2)header.setUint16(offset,pixelColor(image,i),true);
        }else if(panel)offset=writeIndicators(bytes,header,offset,theme.indicatorsNum);
      }
      if(offset!==prefix)throw new Error('Неверное начало кадров KD.');
      if(clockPanels===2){
        // The CPU base remains BE. The native DL16 DMA restores this LE copy.
        let target=profileStorage+pixelBytes;
        for(let i=0;i<pixels.length;i+=4,target+=2)header.setUint16(target,pixelColor(pixels,i),true);
      }
      if(format>=7&&writeClockAtlas(bytes,clockAtlasOffset,dateSplit,flags,format>=9?blockPool:null)!==atlasOffset)
        throw new Error('Неверная длина кадров часов KD.');
    }
    let preparedPrefix=null;
    const atlas=format>=4?await eventTracks(theme,profileDma?rawProfilePainter(panel,base,format>=6):null,
      expandedLimit-atlasOffset,cover,format>=7?rawProfilePainter(panel,background,true):null,atlasOffset,blockPool,format>=10):
      format===3?await eventAtlas(theme):null;
    // Event blocks retain format8 insertion order and existing DMA coalescing.
    // Append the selected81 clock patches only after all event blocks exist.
    if(format>=9){
      preparedPrefix=new Uint8Array(atlasOffset);
      writePrefix(preparedPrefix);
    }
    const tracksEnd=atlasOffset+(atlas?.length??0);
    // Even an entirely black Clock theme keeps one mandatory zero block;
    // frames still use FFFF to stream the existing full black panel.
    if(blockPool&&!blockPool.blocks.length)blockPool.blocks.push(new Uint8Array(dictionaryBlockBytes));
    const poolStart=blockPool?expandedStart+Math.ceil((Math.max(tracksEnd,expandedStart)-expandedStart)/dictionaryBlockBytes)*dictionaryBlockBytes:0;
    const poolBytes=blockPool?blockPool.blocks.length*dictionaryBlockBytes:0;
    const total=blockPool?poolStart+poolBytes+dictionaryFooterBytes:tracksEnd;
    if(total>payloadLimit)throw capacityError(total,payloadLimit);

    const bytes=new Uint8Array(total);
    const header=new DataView(bytes.buffer);
    if(preparedPrefix)bytes.set(preparedPrefix);else writePrefix(bytes);
    if(atlas)bytes.set(atlas,atlasOffset);
    if(blockPool){
      blockPool.blocks.forEach((block,index)=>bytes.set(block,poolStart+index*dictionaryBlockBytes));
      const footer=total-dictionaryFooterBytes;
      header.setUint32(footer,dictionaryMagic,true);
      header.setUint32(footer+4,poolStart,true);
      header.setUint32(footer+8,poolBytes,true);
      header.setUint32(footer+12,blockPool.zeroSource,true);
    }

    let binary='';
    for(let i=0;i<bytes.length;i+=8192)binary+=String.fromCharCode(...bytes.subarray(i,i+8192));
    return btoa(binary);
  }

  async function movieProfiles(render){
    // Reuse the Clock's exact prepared-motion encoder. Only these three
    // tracks and their shared lossless dictionary cross the PC bridge.
    const pool=pixelBlockPool(0),events=[];
    const cover={x:0,y:0,w:width,h:height};
    const theme={motion:index=>({duration:2000,render:age=>render(index,age)})};
    const painter=rawProfilePainter(true,null,true);
    for(let index=0;index<3;index++)events.push(await eventTrack(theme,index,painter,33,cover,pool));
    const end=16+3*trackEntryBytes+events.reduce((sum,event)=>sum+event.track.length,0);
    const dictionary=Math.ceil(end/dictionaryBlockBytes)*dictionaryBlockBytes;
    const total=dictionary+pool.blocks.length*dictionaryBlockBytes;
    if(total>expandedBytes)throw capacityError(total,expandedBytes);
    const bytes=new Uint8Array(total),view=new DataView(bytes.buffer);
    bytes.set([77,80,80,49]);view.setUint32(4,dictionary,true);
    view.setUint32(8,pool.blocks.length*dictionaryBlockBytes,true);
    let at=16+3*trackEntryBytes;
    for(const [index,event] of events.entries()){
      const entry=16+index*trackEntryBytes;
      bytes.set([0,0,width,height,event.count,255],entry);
      view.setUint16(entry+6,2000,true);view.setUint32(entry+8,at-52,true);
      bytes.set(event.track,at);at+=event.track.length;
    }
    pool.blocks.forEach((block,index)=>bytes.set(block,dictionary+index*dictionaryBlockBytes));
    let binary='';for(let i=0;i<bytes.length;i+=8192)binary+=String.fromCharCode(...bytes.subarray(i,i+8192));
    return btoa(binary);
  }

  function register(themeId,theme){
    if(window.parent===window)return;
    const report=payload=>window.parent.postMessage(payload,'*');
    window.addEventListener('message',async event=>{
      if(event.source!==window.parent||event.data?.kind!=='medved-store-action')return;
      const action=event.data.action;
      if(action?.type!=='exportTheme'||!Number.isSafeInteger(action.requestId)||action.requestId<1)return;
      const response={kind:'medved-store-theme-export',themeId,requestId:action.requestId};
      try{
        const themeFormat=Number.isInteger(action.themeFormat)?action.themeFormat:2;
        report({...response,base64:await pack(themeId,theme(),themeFormat)});
      }catch(error){
        const detail=typeof error?.message==='string'?error.message.trim().slice(0,1000):'';
        const message='Не удалось подготовить оформление для KD.'+(detail?' '+detail:'');
        report({...response,message,code:error?.code??'theme-export',
          requiredBytes:error?.requiredBytes,capacityBytes:error?.capacityBytes});
      }
    });
    report({kind:'medved-store-export-ready',themeId});
  }

  function drawCover(context,image){
    const scale=Math.max(width/image.naturalWidth,height/image.naturalHeight);
    const w=image.naturalWidth*scale,h=image.naturalHeight*scale;
    context.drawImage(image,(width-w)/2,(height-h)/2,w,h);
  }

  return {register,drawCover,unit,mix,fade,bezier,movieProfiles};
})();
