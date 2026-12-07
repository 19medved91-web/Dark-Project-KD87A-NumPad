using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private async Task CaptureTestPreview(string name)
        {
            using(var stream=File.Create(Path.Combine(Program.TestDirectory,name)))
            {
                Task capture=web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
                if(await Task.WhenAny(capture,Task.Delay(8000))!=capture)throw new TimeoutException("Interface snapshot timed out: "+name);
                await capture;
            }
        }
        private async Task GpuPreviewChecks()
        {
            string json=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("gpu-preview-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"GPU_PREVIEW_CHECKS.json"),json);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(json)["passed"]))throw new Exception("GPU preview comparison failed");
            string allJson=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("gpu-all-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"GPU_ALL_EFFECTS_CHECKS.json"),allJson);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(allJson)["passed"]))throw new Exception("All-effect GPU checks failed");
            await GpuLifecycleChecks();
            string profilesJson=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("profile-render-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"PROFILE_RENDER_CHECKS.json"),profilesJson);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(profilesJson)["passed"]))throw new Exception("All-profile render checks failed");
            string colorsJson=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("all-colors-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"ALL_COLORS_CHECKS.json"),colorsJson);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(colorsJson)["passed"]))throw new Exception("Static/wave spectrum checks failed");
            string interactiveJson=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("interactive-colors-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"INTERACTIVE_COLORS_CHECKS.json"),interactiveJson);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(interactiveJson)["passed"]))throw new Exception("Interactive spectrum checks failed");
            string layersJson=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("interactive-layers-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"INTERACTIVE_LAYERS_CHECKS.json"),layersJson);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(layersJson)["passed"]))throw new Exception("Independent interactive layers checks failed");
            await LightingLayerChecks();
            await ScatteredStarChecks();
            string before=await web.ExecuteScriptAsync("lightingSnapshot()");
            await web.ExecuteScriptAsync("state.scope='all';state.keyLighting={};state.light=true;state.effect='Интерактивный';setAllColorsEnabled(state,'Интерактивный',true);setAllColorsEnabled(state,'Интерактивный:base',true);applyLighting();window.__gpuPreview.setEnabled(true);window.__gpuPreview.resume();document.querySelector('#keyboard [data-uid=\"KD:48\"]').click()");
            await Task.Delay(1100);
            if(await web.ExecuteScriptAsync("!window.__gpuPreview.status().running")!="true")throw new Exception("Interactive spectrum must sleep after hit");
            await web.ExecuteScriptAsync("window.__nativePresence({ok:true,kd:true,num:true,devices:[]});state.scope='all';state.keyLighting={};state.light=true;mutateActiveConfigs(c=>{c.effect='Статичный';setAllColorsEnabled(c,'Статичный',true)});applyLighting();window.__gpuPreview.setEnabled(true);window.__gpuPreview.resume()");
            await Task.Delay(350);
            if(await web.ExecuteScriptAsync("!window.__gpuPreview.status().running&&new Set($$('#keyboard .key,#numpad .key').map(k=>k.style.getPropertyValue('--keyColor'))).size>80")!="true")throw new Exception("Static spectrum must sleep after transition");
            await web.ExecuteScriptAsync("restoreLightingSnapshot("+before+")");
            await web.ExecuteScriptAsync("window.__snapshotPose=effect=>{clearRadar();clearStarTimers();clearRippleTimers();clearSnake();$$('#keyboard .key,#numpad .key').forEach((k,i)=>{if(effect==='Радар'&&i%8<3)k.classList.add(['radar-head','radar-trail-1','radar-trail-2'][i%8]);if(effect==='Звёзды'&&i%5===0)k.classList.add('star-hit');if(effect==='Змейка'&&i%20<7)k.classList.add(i%20<3?'snake-hit':'snake-fade-'+(i%20-2))})}");
            foreach(string effect in new[]{"Радуга","Волна","Пульсация","Статичный","Радар","Звёзды","Рябь","Змейка","Интерактивный"})
            {
                await web.ExecuteScriptAsync("window.__gpuPreview.setEnabled(false);window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');state.scope='all';mutateActiveConfigs(c=>{c.effect="+Program.Json.Serialize(effect)+";c.brightness=5;c.speed=6});state.light=true;applyLighting();window.__snapshotPose("+Program.Json.Serialize(effect)+");window.__gpuPreview.setEnabled(true);window.__gpuPreview.freeze(1.1)");
                await Task.Delay(100);
                await CaptureTestPreview("GPU_"+effect+".png");
                await web.ExecuteScriptAsync("window.__gpuPreview.setEnabled(false);applyLighting();window.__snapshotPose("+Program.Json.Serialize(effect)+");for(const key of $$('#keyboard .key,#numpad .key'))for(const animation of key.getAnimations()){animation.pause();animation.currentTime=1100}");
                await Task.Delay(100);
                await CaptureTestPreview("REFERENCE_"+effect+".png");
            }
            await web.ExecuteScriptAsync("window.__gpuPreview.setEnabled(false);restoreLightingSnapshot("+before+")");
        }
        private async Task GpuLifecycleChecks()
        {
            var checks=new Dictionary<string,bool>();
            await web.ExecuteScriptAsync("navigate('home');state.scope='all';state.light=true;mutateActiveConfigs(c=>{c.effect='Интерактивный';c.brightness=5;c.effectColors=['#ff2638','#32d8e7','#ffb400']});applyLighting();window.__gpuPreview.setEnabled(true);window.__gpuPreview.resume();document.querySelector('#keyboard [data-uid=\"KD:48\"]').click()");
            await Task.Delay(60);
            string first=await web.ExecuteScriptAsync("window.__gpuPreview.inspect('KD:48').start");
            checks["reactive_hit_uses_shared_renderer"]=await web.ExecuteScriptAsync("window.__gpuPreview.inspect('KD:48').mode===5")=="true";
            checks["resize_during_hit_preserves_key_geometry_and_phase"]=await web.ExecuteScriptAsync("(()=>{const before=window.__gpuPreview.inspect('KD:48');dispatchEvent(new Event('resize'));const after=window.__gpuPreview.inspect('KD:48');return Math.abs(before.width-after.width)<.02&&Math.abs(before.height-after.height)<.02&&before.start===after.start})()")=="true";
            string pixels=await web.ExecuteScriptAsync("(()=>{const g=window.__gpuPreview,e=g.inspect('KD:48');return [0,.252,.8].map(t=>g.read('KD:48',e.start+t))})()");
            File.WriteAllText(Path.Combine(Program.TestDirectory,"REACTIVE_GPU_PIXELS.json"),pixels);
            checks["reactive_hit_white_color_return"]=await web.ExecuteScriptAsync("(()=>{const g=window.__gpuPreview,e=g.inspect('KD:48'),rgb=t=>{const p=g.read('KD:48',e.start+t);return p.slice(0,3).map(v=>Math.min(255,Math.round(v*255/p[3])))};return [[0,[255,255,255]],[.252,[50,216,231]],[.8,[255,38,56]]].every(([t,w])=>rgb(t).every((v,i)=>Math.abs(v-w[i])<=5))})()")=="true";
            await web.ExecuteScriptAsync("document.querySelector('#keyboard [data-uid=\"KD:48\"]').click()");await Task.Delay(60);
            string second=await web.ExecuteScriptAsync("window.__gpuPreview.inspect('KD:48').start");
            checks["repeat_click_restarts_reactive_animation"]=Double.Parse(second,System.Globalization.CultureInfo.InvariantCulture)>Double.Parse(first,System.Globalization.CultureInfo.InvariantCulture);
            await Task.Delay(1050);checks["reactive_renderer_sleeps_after_animation"]=await web.ExecuteScriptAsync("!window.__gpuPreview.status().running")=="true";
            await web.ExecuteScriptAsync("mutateActiveConfigs(c=>c.effect='Статичный');applyLighting();window.__gpuPreview.resume();window.__idleDraws=window.__gpuPreview.status().draws");await Task.Delay(250);
            checks["static_has_no_repeating_frames"]=await web.ExecuteScriptAsync("!window.__gpuPreview.status().running&&window.__gpuPreview.status().draws===window.__idleDraws")=="true";
            checks["pnp_event_registration"]=presenceNotification!=IntPtr.Zero;
            checks["slider_changes_reuse_geometry_and_buffers"]=await web.ExecuteScriptAsync("(()=>{const a=window.__gpuPreview.status();for(let i=0;i<6;i++){state.brightness=i+1;applyLighting()}const b=window.__gpuPreview.status();return a.geometryReads===b.geometryReads&&a.drawingBufferAllocations===b.drawingBufferAllocations})()")=="true";
            bool passed=true;foreach(bool value in checks.Values)passed&=value;File.WriteAllText(Path.Combine(Program.TestDirectory,"GPU_LIFECYCLE_CHECKS.json"),Program.Json.Serialize(new{passed,checks,softwareOnly=true}));
            if(!passed)throw new Exception("GPU lifecycle checks failed");await web.ExecuteScriptAsync("window.__gpuPreview.setEnabled(false)");
        }
        private async Task RunRenderProfile()
        {
            if(Program.AppProfile){await RunAppProfile();return;}
            Opacity=1;ShowInTaskbar=true;TopMost=false;Show();
            await web.ExecuteScriptAsync("navigate('home');state.scope='all';state.selectedUids=[];state.light=true;mutateActiveConfigs(c=>{c.effect='Радуга';c.brightness=5;c.speed=6;c.direction='right'});applyLighting();window.__gpuPreview.setEnabled(false)");
            await Task.Delay(2000);
            await RecordRenderPhase("legacy");
            await WatchRenderPhase("legacy");
            await RecordRenderPhase("legacy_end");
            await web.ExecuteScriptAsync("window.__gpuPreview.setEnabled(true);window.__gpuPreview.resume()");
            await Task.Delay(2000);
            await RecordRenderPhase("gpu");
            await WatchRenderPhase("gpu");
            await RecordRenderPhase("gpu_end");
            File.WriteAllText(Path.Combine(Program.TestDirectory,"PROFILE_PHASE.json"),Program.Json.Serialize(new{phase="done"}));Close();
        }
        private async Task WatchRenderPhase(string phase)
        {
            for(int i=0;i<20;i++)
            {
                await Task.Delay(1000);
                File.AppendAllText(Path.Combine(Program.TestDirectory,"PROFILE_HEALTH.jsonl"),Program.Json.Serialize(new{phase=phase,visible=Visible,windowState=WindowState.ToString(),width=ClientSize.Width,height=ClientSize.Height,status=Program.Json.DeserializeObject(await web.ExecuteScriptAsync("Object.assign(window.__gpuPreview.status(),{hidden:document.hidden})"))})+Environment.NewLine);
            }
        }
        private async Task RecordRenderPhase(string phase)
        {
            var record=new{phase=phase,pid=System.Diagnostics.Process.GetCurrentProcess().Id,visible=Visible,windowState=WindowState.ToString(),width=ClientSize.Width,height=ClientSize.Height,status=Program.Json.DeserializeObject(await web.ExecuteScriptAsync("Object.assign(window.__gpuPreview.status(),{hidden:document.hidden,presence:window.__desktop.presence,devicePixelRatio:devicePixelRatio})"))};
            string json=Program.Json.Serialize(record);
            File.WriteAllText(Path.Combine(Program.TestDirectory,"PROFILE_"+phase+".json"),json);
            File.WriteAllText(Path.Combine(Program.TestDirectory,"PROFILE_PHASE.json"),json);
        }
    }
}
