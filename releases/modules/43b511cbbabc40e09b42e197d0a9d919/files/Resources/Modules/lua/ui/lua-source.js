// Both Lua editors keep the actual input in a native textarea.
function createLuaScrollSync(editor,ink,numbers){
  return function(){
    ink.scrollTop=numbers.scrollTop=editor.scrollTop;
    ink.scrollLeft=editor.scrollLeft;
  };
}
function paintLuaSource(text,ink,numbers){
  let count=1;
  for(let pos=text.indexOf('\n');pos>=0;pos=text.indexOf('\n',pos+1))count++;
  if(numbers.dataset.count!==String(count)){
    numbers.dataset.count=String(count);
    numbers.textContent=Array.from({length:count},(_,i)=>i+1).join('\n');
  }
  // Skip the duplicate text layer on large scripts. Retain normal editing and selection.
  if(text.length>48000){
    if(!ink.hidden){ink.hidden=true;ink.replaceChildren();}
    return;
  }
  const tokens=/--[^\n]*|"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|\b(?:function|local|if|then|else|elseif|for|do|end|return|while|nil|true|false|and|or|not|in|break|repeat|until)\b|\b[A-Za-z_]\w*(?=\s*\()|\b\d+\b/g;
  const parts=document.createDocumentFragment();
  let index=0;
  for(const match of text.matchAll(tokens)){
    const value=match[0],span=document.createElement('span');
    span.className=value.startsWith('--')?'lua-comment':/^["']/.test(value)?'lua-string':
      /^[A-Z0-9]/.test(value)?'lua-api':'lua-keyword';
    span.textContent=value;
    parts.append(text.slice(index,match.index),span);
    index=match.index+value.length;
  }
  parts.append(text.slice(index)+'\n');
  ink.replaceChildren(parts);
  ink.hidden=false;
}
