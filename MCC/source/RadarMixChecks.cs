using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private async Task RadarMixChecks()
        {
            string json=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("radar-mix-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"RADAR_MIX_CHECKS.json"),json);
            var report=Program.Json.Deserialize<Dictionary<string,object>>(json);
            if(!Convert.ToBoolean(report["passed"]))throw new Exception("Mixed Radar rendering checks failed");
            await web.ExecuteScriptAsync("window.__showRadarMixFixture()");
            await Task.Delay(100);
            bool running=await web.ExecuteScriptAsync("radarTimer!==null&&radarAngle!==window.__radarInitialAngle")=="true";
            File.WriteAllText(Path.Combine(Program.TestDirectory,"RADAR_TIMER_CHECK.json"),Program.Json.Serialize(new{passed=running,realScheduledTimer=true}));
            using(var stream=File.Create(Path.Combine(Program.TestDirectory,"RADAR_MIX.png")))await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
            await web.ExecuteScriptAsync("window.__restoreRadarMixFixture()");
            if(!running)throw new Exception("Mixed Radar timer stopped");
        }
    }
}
