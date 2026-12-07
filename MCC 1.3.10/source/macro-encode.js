// Stock eight-byte header/events; native key codes and post-event delays.
const medvedMacroConsumer=Object.freeze([0xb5,0xb6,0xb7,0xcd,0xe0,0xe2,0xe3,0xe4,0xe5,0xe9,0xea,0x152,0x153,0x154,0x155,0x18a,0x221,0x223,0x224,0x225,0x226,0x227,0x22a,0x192,0x194,0x183,0x202,0x203,0x2a0,0x218,0x6f,0x70]);
const medvedMacroCommands=Object.freeze([
  ...medvedMacroConsumer.map((usage,i)=>({code:'Consumer'+i,key:['Следующий трек','Предыдущий трек','Стоп','Воспроизведение / пауза','Громкость','Без звука','Бас','Высокие частоты','Усиление баса','Громче','Тише','Бас +','Бас −','Высокие частоты +','Высокие частоты −','Почта','Поиск','Домой','Назад','Вперёд','Остановить браузер','Обновить','Закладки','Калькулятор','Мой компьютер','Медиаплеер','Новый документ','Открыть','Consumer 0x02A0','Consumer 0x0218','Яркость +','Яркость −'][i]})),
  {code:'SystemPower',key:'Питание'},{code:'SystemSleep',key:'Сон'},{code:'SystemWake',key:'Пробуждение'},
  {code:'MouseLeft',key:'Левая кнопка мыши'},{code:'MouseRight',key:'Правая кнопка мыши'},{code:'MouseMiddle',key:'Средняя кнопка мыши'},{code:'MouseBack',key:'Кнопка мыши 4'},{code:'MouseForward',key:'Кнопка мыши 5'},
  {code:'WheelUp',key:'Колесо вверх'},{code:'WheelDown',key:'Колесо вниз'}
].map(Object.freeze));
const medvedMacroUsage=(()=>{
 const keys={Enter:0x28,Escape:0x29,Backspace:0x2a,Tab:0x2b,Space:0x2c,Minus:0x2d,Equal:0x2e,BracketLeft:0x2f,BracketRight:0x30,Backslash:0x31,Semicolon:0x33,Quote:0x34,Backquote:0x35,Comma:0x36,Period:0x37,Slash:0x38,CapsLock:0x39,PrintScreen:0x46,ScrollLock:0x47,Pause:0x48,Insert:0x49,Home:0x4a,PageUp:0x4b,Delete:0x4c,End:0x4d,PageDown:0x4e,ArrowRight:0x4f,ArrowLeft:0x50,ArrowDown:0x51,ArrowUp:0x52,NumLock:0x53,NumpadDivide:0x54,NumpadMultiply:0x55,NumpadSubtract:0x56,NumpadAdd:0x57,NumpadEnter:0x58,NumpadDecimal:0x63,IntlBackslash:0x64,ContextMenu:0x65,NumpadEqual:0x67,NumpadComma:0x85,IntlRo:0x87,KanaMode:0x88,IntlYen:0x89,Convert:0x8a,NonConvert:0x8b,Lang1:0x90,Lang2:0x91,Lang3:0x92,Lang4:0x93,Lang5:0x94,ControlLeft:0xe0,ShiftLeft:0xe1,AltLeft:0xe2,MetaLeft:0xe3,ControlRight:0xe4,ShiftRight:0xe5,AltRight:0xe6,MetaRight:0xe7,SystemPower:0xa8,SystemSleep:0xa9,SystemWake:0xaa};
 const media={AudioVolumeMute:5,AudioVolumeDown:10,AudioVolumeUp:9,MediaStop:2,MediaTrackNext:0,MediaTrackPrevious:1,MediaPlayPause:3};
 const mouse={MouseLeft:1,MouseRight:2,MouseMiddle:4,MouseBack:8,MouseForward:16};
 return code=>{
  if(typeof code!=='string')return null;
  if(Object.hasOwn(mouse,code))return {kind:0x10,code:mouse[code]};
  if(code==='WheelUp'||code==='WheelDown')return {kind:0x20,code:code==='WheelUp'?1:255};
  if(/^Consumer([0-9]|[12][0-9]|3[01])$/.test(code))return {kind:0x30,code:0xb0+Number(code.slice(8))};
  if(Object.hasOwn(media,code))return {kind:0x30,code:0xb0+media[code]};
  let usage=keys[code];
  if(/^Key[A-Z]$/.test(code))usage=code.charCodeAt(3)-65+4;
  else if(/^Digit[0-9]$/.test(code))usage=code[5]==='0'?0x27:0x1e+Number(code[5])-1;
  else if(/^Numpad[0-9]$/.test(code))usage=code[6]==='0'?0x62:0x59+Number(code[6])-1;
  else if(/^F([1-9]|1[0-9]|2[0-4])$/.test(code)){const n=Number(code.slice(1));usage=n<=12?0x3a+n-1:0x68+n-13;}
  const supported=usage>=4&&usage<=0x77||usage>=0xa8&&usage<=0xaa||usage>=0xb0&&usage<=0xcf||usage>=0xe0&&usage<=0xe7;
  return supported?{kind:0x30,code:usage}:null;
 };
})();
function medvedMacroError(reason,index=0,code=''){
 const descriptions={legacy:'В старой записи нет точных кодов. Сохраните её и запишите новый макрос.',format:'Повреждены данные записи.',time:'Длительность записи — не более 10 секунд.',unsupported:'Код отсутствует в схеме макросов стока.',transition:'Нажатие и отпускание не согласованы.',device:'Требуется KD с библиотекой макросов нового формата.',capacity:'Недостаточно общей памяти библиотеки макросов.'};
 return {ok:false,error:reason,index,code,message:(index?'Действие '+index+': ':'')+descriptions[reason]};
}
function medvedMacroAnalyze(macro){
 if(!macro||macro.captureSchema!==2)return medvedMacroError('legacy');
 if(!Array.isArray(macro.steps))return medvedMacroError('format');
 const time=n=>Number.isSafeInteger(n)&&n>=0&&n<=10000;
 if(!time(macro.durationMs))return medvedMacroError('time');
 const held=new Set(),events=[];let elapsed=0;
 for(let i=0;i<macro.steps.length;i++){
  const s=macro.steps[i],index=i+1;
  if(!s||!['down','up','wheel','delay'].includes(s.type))return medvedMacroError('format',index);
  if(!time(s.delay)||!time(s.atMs)||elapsed+s.delay!==s.atMs||s.atMs>macro.durationMs)return medvedMacroError('time',index);
  const previous=elapsed;elapsed=s.atMs;
  if(s.type==='delay'){
   if(!events.length)events.push({atMs:previous,kind:0,code:0,down:false});
   events.push({atMs:s.atMs,kind:0,code:0,down:false});continue;
  }
  const mapped=medvedMacroUsage(s.code);if(!mapped)return medvedMacroError('unsupported',index,s.code);
  if(s.type==='wheel'){
   if(mapped.kind!==0x20)return medvedMacroError('format',index);
  }else{
   if(mapped.kind===0x20||typeof s.repeat!=='boolean'||typeof s.synthetic!=='boolean')return medvedMacroError('format',index);
   const id=mapped.kind+':'+mapped.code,down=s.type==='down';
   if(s.repeat?(!down||!held.has(id)):held.has(id)===down)return medvedMacroError('transition',index,s.code);
   if(!s.repeat){if(down)held.add(id);else held.delete(id);}
  }
  events.push({atMs:s.atMs,...mapped,down:s.type==='down'});
 }
 if(held.size)return medvedMacroError('transition');
 if(events.length?events[0].atMs>0:macro.durationMs>0)events.unshift({atMs:0,kind:0,code:0,down:false});
 return {ok:true,events,durationMs:macro.durationMs,byteLength:8+8*events.length};
}
function medvedEncodeMacro(macro,maximum){
 const plan=medvedMacroAnalyze(macro);if(!plan.ok)return plan;
 if(!Number.isInteger(maximum)||maximum<8)return medvedMacroError('device');
 if(plan.byteLength>maximum||plan.events.length>0x7fff)return medvedMacroError('capacity');
 const bytes=new Uint8Array(plan.byteLength),view=new DataView(bytes.buffer);
 view.setUint16(0,plan.events.length*2,true);
 plan.events.forEach((e,i)=>{
  const at=8+8*i;bytes[at+2]=e.code;bytes[at+3]=e.kind|(e.down?128:0);
  view.setUint32(at+4,i+1<plan.events.length?plan.events[i+1].atMs-e.atMs:plan.durationMs-e.atMs,true);
 });
 return {ok:true,bytes:Array.from(bytes)};
}
