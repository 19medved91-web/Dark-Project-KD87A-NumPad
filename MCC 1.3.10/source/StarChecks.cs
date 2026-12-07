using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private async Task ScatteredStarChecks()
        {
            string json=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("stars-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"STARS_CHECKS.json"),json);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(json)["passed"]))throw new Exception("Scattered stars checks failed");
            string before=await web.ExecuteScriptAsync("lightingSnapshot()");
            await web.ExecuteScriptAsync("__lightingLayers.select(0);__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');state.scope='all';state.keyLighting={};state.effect='Звёзды';state.light=true;state.speed=6;state.brightness=5;state.reactiveLayer=__lightingLayers.normalize(null);applyLighting();__gpuPreview.setEnabled(true);__gpuPreview.resume();window.__starsInitial=__starsScatter.snapshot().active.length");
            await Task.Delay(1150);
            bool moving=await web.ExecuteScriptAsync("(()=>{const s=__starsScatter.snapshot();return s.swaps>=1&&s.active.length===window.__starsInitial-(s.pending?1:0)&&s.hasTimer&&s.extraTimers===0})()")=="true";
            await CaptureTestPreview("STARS_0.3.110.png");
            await web.ExecuteScriptAsync("navigate('settings')");
            bool stopped=await web.ExecuteScriptAsync("starBatchTimer===null&&starTimers.length===0&&__starsScatter.snapshot().active.length===0")=="true";
            File.WriteAllText(Path.Combine(Program.TestDirectory,"STARS_LIFECYCLE_CHECKS.json"),Program.Json.Serialize(new{passed=moving&&stopped,timerRelocatesOneStar=moving,otherViewsStopAllTimers=stopped,softwareOnly=true}));
            await web.ExecuteScriptAsync("__gpuPreview.setEnabled(false);restoreLightingSnapshot("+before+");navigate('home')");
            if(!moving||!stopped)throw new Exception("Star scheduler lifecycle checks failed");
        }
    }
}
