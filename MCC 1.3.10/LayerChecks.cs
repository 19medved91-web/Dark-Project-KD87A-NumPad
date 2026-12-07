using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private async Task LightingLayerChecks()
        {
            string json=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("layer-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"LIGHTING_LAYER_CHECKS.json"),json);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(json)["passed"]))throw new Exception("Lighting-layer checks failed");
            string before=await web.ExecuteScriptAsync("lightingSnapshot()");
            await web.ExecuteScriptAsync("__lightingLayers.select(0);__nativePresence({ok:true,kd:true,num:true,devices:[]});state.scope='all';state.keyLighting={};state.effect='Радуга';state.light=true;state.reactiveLayer={enabled:true,color:'#32d8e7',brightness:5,allColors:false};applyLighting();__gpuPreview.setEnabled(true);__gpuPreview.resume();document.querySelector('#keyboard [data-uid=\"KD:48\"]').click();window.__layerDraws=__gpuPreview.status().draws");
            await Task.Delay(1100);
            bool moving=await web.ExecuteScriptAsync("__gpuPreview.status().running&&__gpuPreview.status().draws>window.__layerDraws")=="true";
            await web.ExecuteScriptAsync("state.effect='Статичный';applyLighting();__gpuPreview.resume();document.querySelector('#keyboard [data-uid=\"KD:48\"]').click()");
            await Task.Delay(1100);
            bool idle=await web.ExecuteScriptAsync("!__gpuPreview.status().running")=="true";
            await web.ExecuteScriptAsync("navigate('settings')");
            bool hidden=await web.ExecuteScriptAsync("!__gpuPreview.status().running")=="true";
            await web.ExecuteScriptAsync("navigate('home');state.effect='Радуга';applyLighting();__gpuPreview.freeze(0);document.querySelector('#keyboard [data-uid=\"KD:48\"]').click();__gpuPreview.read('KD:48',.252)");
            await Task.Delay(100);await CaptureTestPreview("LAYERS_0.3.110.png");
            File.WriteAllText(Path.Combine(Program.TestDirectory,"LAYER_LIFECYCLE_CHECKS.json"),Program.Json.Serialize(new{passed=moving&&idle&&hidden,rainbowContinuesAfterHit=moving,staticSleepsAfterHit=idle,otherViewsSleep=hidden,softwareOnly=true}));
            await web.ExecuteScriptAsync("__lightingLayers.select(0);__gpuPreview.setEnabled(false);restoreLightingSnapshot("+before+")");
            if(!moving||!idle||!hidden)throw new Exception("Layer lifecycle checks failed");
        }
    }
}
