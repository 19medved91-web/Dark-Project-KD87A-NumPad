using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        // Product preview only: no HID discovery, physical input, protocol peer,
        // registry writes or simulated firmware. Data uses the isolated test root.
        private Dictionary<int,double> OfflineCpu()
        {
            var result=new Dictionary<int,double>();
            var ids=new HashSet<int>{Process.GetCurrentProcess().Id};
            foreach(var info in web.CoreWebView2.Environment.GetProcessInfos())ids.Add(info.ProcessId);
            foreach(int id in ids)using(var process=Process.GetProcessById(id))
                result.Add(id,process.TotalProcessorTime.TotalSeconds);
            return result;
        }
        private async Task<Dictionary<string,object>> OfflinePreviewState()
        {
            return Program.Json.Deserialize<Dictionary<string,object>>(await web.ExecuteScriptAsync(
                "({profile:state.profile,hidden:document.hidden,gpu:window.__gpuPreview.status(),errors:window.__uiErrors})"));
        }
        private async Task OfflinePerformanceChecks()
        {
            Environment.ExitCode=1;
            if(serviceTransport!=null||legacyLcd!=null||physicalKeyboard.Registered||presenceReady)
                throw new InvalidOperationException("Offline performance isolation failed");
            // Measure a genuinely visible expanded window after hidden test startup.
            Opacity=1;ShowInTaskbar=true;
            var rows=new List<object>();bool passed=true;
            ClientSize=new System.Drawing.Size(1440,900);
            // Render the product's KD/NUM preview; this does not synthesize USB
            // endpoints or exercise physical keyboard events.
            await web.ExecuteScriptAsync("window.__nativePresence({ok:true,kd:true,num:true,devices:[]});navigate('home');");
            for(int profile=1;profile<=3;profile++){
                RestoreWindow();
                await web.ExecuteScriptAsync("setProfile("+profile+");state.scope='all';state.light=true;state.keyLighting={};mutateActiveConfigs(c=>{c.effect='Радуга';c.brightness=5;c.speed="+(profile+2)+";c.direction='right';});applyLighting();");
                foreach(bool tray in new[]{false,true}){
                    if(tray)HideToTray();
                    await Task.Delay(1500);
                    var a=await OfflinePreviewState();
                    bool beganInMode=Visible!=tray&&trayIcon.Visible==tray&&Convert.ToBoolean(a["hidden"])==tray;
                    var cpuA=OfflineCpu();var clock=Stopwatch.StartNew();
                    // A minute gives sub-0.05% idle samples enough CPU accounting ticks.
                    await Task.Delay(tray?60000:10000);
                    var cpuB=OfflineCpu();double seconds=clock.Elapsed.TotalSeconds;
                    var b=await OfflinePreviewState();
                    bool same=cpuA.Keys.OrderBy(x=>x).SequenceEqual(cpuB.Keys.OrderBy(x=>x));
                    double cpu=0;foreach(var pair in cpuB)if(cpuA.ContainsKey(pair.Key))cpu+=Math.Max(0,pair.Value-cpuA[pair.Key]);
                    cpu=cpu/seconds/Environment.ProcessorCount*100;
                    var ga=(Dictionary<string,object>)a["gpu"];var gb=(Dictionary<string,object>)b["gpu"];
                    double frames=Convert.ToDouble(gb["animationFrames"])-Convert.ToDouble(ga["animationFrames"]);
                    double fps=frames/seconds;
                    bool ok=beganInMode&&same&&Opacity==1&&cpu<=(tray?0.05:4.0)&&Convert.ToInt32(b["profile"])==profile&&
                        Convert.ToBoolean(b["hidden"])==tray&&trayIcon.Visible==tray&&Visible!=tray&&
                        Convert.ToInt32(gb["previewFramesPerSecond"])==60&&
                        ((System.Collections.ICollection)b["errors"]).Count==0&&
                        (tray?frames==0:fps>=57&&Convert.ToInt32(gb["keyCount"])>0);
                    passed &= ok;
                    rows.Add(new{profile,tray,seconds,totalCpuPercent=cpu,framesPerSecond=fps,renderedFrames=frames,
                        sameProcessSet=same,processCount=cpuB.Count,logicalProcessors=Environment.ProcessorCount,opacity=Opacity,showInTaskbar=ShowInTaskbar,nativeVisible=Visible,passed=ok,state=b});
                    File.WriteAllText(Path.Combine(Program.TestDirectory,"OFFLINE_PERFORMANCE.json"),
                        Program.Json.Serialize(new{passed,rows,hardwareAccess=false,physicalInputInjected=false,scope="Product preview and actual app/WebView CPU; physical HID overhead not measured"}));
                }
            }
            RestoreWindow();
            if(!passed)throw new Exception("Offline CPU/FPS target not met; inspect OFFLINE_PERFORMANCE.json");
            Environment.ExitCode=0;
        }
    }
}

