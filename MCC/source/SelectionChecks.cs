using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private sealed class MousePoint {public double x,y;}
        private async Task<MousePoint> ElementPoint(string selector)
        {
            string script="(()=>{const r=document.querySelector("+Program.Json.Serialize(selector)+").getBoundingClientRect();return {x:r.left+r.width/2,y:r.top+r.height/2}})()";
            return Program.Json.Deserialize<MousePoint>(await web.ExecuteScriptAsync(script));
        }
        private async Task BrowserMouse(string type,MousePoint point,bool down)
        {
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",Program.Json.Serialize(new {type,x=point.x,y=point.y,button=type=="mouseMoved"&&!down?"none":"left",buttons=down?1:0,clickCount=type=="mouseMoved"?0:1}));
        }
        private async Task BrowserClick(string selector,bool jitter)
        {
            MousePoint point=await ElementPoint(selector);
            await BrowserMouse("mouseMoved",point,false);await BrowserMouse("mousePressed",point,true);
            if(jitter){point.x+=1;point.y+=1;await BrowserMouse("mouseMoved",point,true);}
            await BrowserMouse("mouseReleased",point,false);
        }
        private async Task BrowserDrag(MousePoint start,MousePoint end)
        {
            await BrowserMouse("mouseMoved",start,false);await BrowserMouse("mousePressed",start,true);
            await BrowserMouse("mouseMoved",end,true);await BrowserMouse("mouseReleased",end,false);
        }
        private async Task PointerSelectionChecks()
        {
            var checks=new List<object>();bool passed=true;
            string before=await web.ExecuteScriptAsync("({lighting:lightingSnapshot(),scope:state.scope,uid:state.selectedUid,label:state.selectedKey,selection:[...state.selectedUids],presence:window.__desktop.presence})");
            await web.ExecuteScriptAsync("window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');state.scope='all';state.selectedUid='KD:0';state.selectedKey='Esc';state.selectedUids=[];mutateActiveConfigs(c=>{c.effect='Статичный';c.brightness=5});applyLighting();syncScopeUi();window.__selectionPointerTrace=[];for(const type of ['pointerdown','gotpointercapture','pointerup','click'])document.addEventListener(type,e=>{if(window.__selectionPointerTrace.length<100)window.__selectionPointerTrace.push({type,trusted:e.isTrusted,target:e.target.id,uid:e.target.closest?.('.key')?.dataset.uid||''})},true)");
            var cases=new[]{
                new[]{"Switch to individual-key mode","#scopeKey","state.scope==='key'"},
                new[]{"Native pointer click selects KD A","#keyboard [data-uid='KD:48']","state.scope==='key'&&state.selectedUid==='KD:48'&&document.querySelector('#keyboard [data-uid=\"KD:48\"]').classList.contains('scope-selected-key')"},
                new[]{"Next click selects a different KD key","#keyboard [data-uid='KD:71']","state.scope==='key'&&state.selectedUid==='KD:71'"},
                new[]{"Native pointer click selects NUM Enter","#numpad [data-uid='NUM:18']","state.scope==='key'&&state.selectedUid==='NUM:18'"}
            };
            foreach(string[] item in cases)
            {
                await BrowserClick(item[1],false);
                bool ok=await web.ExecuteScriptAsync(item[2])=="true";passed &= ok;
                checks.Add(new {name=item[0],passed=ok,actual=Program.Json.DeserializeObject(await web.ExecuteScriptAsync("({scope:state.scope,uid:state.selectedUid})"))});
            }
            await web.ExecuteScriptAsync("document.querySelector('#bright').value=4;document.querySelector('#bright').dispatchEvent(new Event('input',{bubbles:true}))");
            bool brightness=await web.ExecuteScriptAsync("state.keyLighting['NUM:18']?.brightness===4&&state.brightness===5&&!state.keyLighting['KD:48']") == "true";
            passed &= brightness;checks.Add(new{name="Controls apply only to clicked key",passed=brightness});
            await BrowserClick("#keyboard [data-uid='KD:48']",true);
            bool jitter=await web.ExecuteScriptAsync("state.scope==='key'&&state.selectedUid==='KD:48'&&!document.querySelector('.marquee-box')") == "true";
            passed &= jitter;checks.Add(new{name="Small pointer movement remains a click",passed=jitter});
            MousePoint start=Program.Json.Deserialize<MousePoint>(await web.ExecuteScriptAsync("(()=>{const r=document.querySelector('#keyboard [data-uid=\"KD:48\"]').getBoundingClientRect();return {x:r.left-1,y:r.top-1}})()"));
            MousePoint end=Program.Json.Deserialize<MousePoint>(await web.ExecuteScriptAsync("(()=>{const r=document.querySelector('#keyboard [data-uid=\"KD:50\"]').getBoundingClientRect();return {x:r.right+1,y:r.bottom+1}})()"));
            await BrowserDrag(start,end);
            bool drag=await web.ExecuteScriptAsync("state.scope==='selection'&&[...state.selectedUids].sort().join(',')==='KD:48,KD:49,KD:50'&&!document.querySelector('.marquee-box')") == "true";
            passed &= drag;checks.Add(new{name="Marquee still selects exactly A S D",passed=drag,actual=Program.Json.DeserializeObject(await web.ExecuteScriptAsync("({scope:state.scope,uids:state.selectedUids})"))});
            await BrowserClick("#keyboard [data-uid='KD:1']",false);
            bool afterDrag=await web.ExecuteScriptAsync("state.scope==='key'&&state.selectedUid==='KD:1'&&state.selectedUids.length===0") == "true";
            passed &= afterDrag;checks.Add(new{name="Click after marquee selects one key",passed=afterDrag});
            await BrowserDrag(await ElementPoint("#keyboard [data-uid='KD:48']"),await ElementPoint("#keyboard [data-uid='KD:50']"));
            bool keyDrag=await web.ExecuteScriptAsync("state.scope==='selection'&&[...state.selectedUids].sort().join(',')==='KD:48,KD:49,KD:50'") == "true";
            passed &= keyDrag;checks.Add(new{name="Drag beginning on key still selects group",passed=keyDrag});
            await BrowserClick("#numpad [data-uid='NUM:8']",false);
            bool nextNum=await web.ExecuteScriptAsync("state.scope==='key'&&state.selectedUid==='NUM:8'") == "true";
            passed &= nextNum;checks.Add(new{name="NUM click works immediately after key-started marquee",passed=nextNum});
            bool trusted=await web.ExecuteScriptAsync("window.__selectionPointerTrace.some(e=>e.type==='click'&&e.trusted)&&window.__selectionPointerTrace.some(e=>e.type==='gotpointercapture'&&e.uid==='KD:48')") == "true";
            passed &= trusted;checks.Add(new{name="Browser pointer capture exercised by trusted input events",passed=trusted});
            bool errors=await web.ExecuteScriptAsync("window.__uiErrors.length===0") == "true";
            passed &= errors;checks.Add(new{name="No JavaScript errors",passed=errors});
            File.WriteAllText(Path.Combine(Program.TestDirectory,"SELECTION_POINTER_TRACE.json"),await web.ExecuteScriptAsync("window.__selectionPointerTrace"));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"KEY_SELECTION_CHECKS.json"),Program.Json.Serialize(new{passed,checks,provenance="BROWSER_POINTER_INPUT_NOT_DOM_CLICK_SHORTCUT"}));
            await web.ExecuteScriptAsync("(()=>{const previous="+before+";restoreLightingSnapshot(previous.lighting);state.scope=previous.scope;state.selectedUid=previous.uid;state.selectedKey=previous.label;state.selectedUids=previous.selection;window.__nativePresence(previous.presence);syncScopeUi()})()");
            if(!passed)throw new Exception("Pointer selection regression checks failed");
        }
    }
}
