using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private bool profileWithLayers;
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct AppProcessEntry
        {public uint size,usage,pid;public IntPtr heap;public uint module,threads,parent;public int priority;public uint flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string name;}
        [DllImport("kernel32.dll",SetLastError=true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint process);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="Process32FirstW")] private static extern bool AppProcessFirst(IntPtr snapshot,ref AppProcessEntry entry);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="Process32NextW")] private static extern bool AppProcessNext(IntPtr snapshot,ref AppProcessEntry entry);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        private static HashSet<int> AppProcessIds()
        {
            var rows=new List<AppProcessEntry>();IntPtr snapshot=CreateToolhelp32Snapshot(2,0);
            if(snapshot==new IntPtr(-1))throw new Exception("Cannot enumerate profile processes");
            try{var entry=new AppProcessEntry{size=(uint)Marshal.SizeOf(typeof(AppProcessEntry))};if(AppProcessFirst(snapshot,ref entry))do{rows.Add(entry);}while(AppProcessNext(snapshot,ref entry));}finally{CloseHandle(snapshot);}
            var ids=new HashSet<int>{Process.GetCurrentProcess().Id};bool changed;
            do{changed=false;foreach(var row in rows)if(ids.Contains((int)row.parent)&&ids.Add((int)row.pid))changed=true;}while(changed);
            return ids;
        }
        private static Dictionary<int,double> AppCpu(HashSet<int> ids)
        {
            var values=new Dictionary<int,double>();foreach(int id in ids)try{using(var process=Process.GetProcessById(id))values[id]=process.TotalProcessorTime.TotalSeconds;}catch(ArgumentException){}
            return values;
        }
        private static double AppCpuDelta(Dictionary<int,double> before,Dictionary<int,double> after)
        {double total=0;foreach(var pair in after)if(before.ContainsKey(pair.Key))total+=Math.Max(0.0,pair.Value-before[pair.Key]);return total;}
        private async Task<object> AppProfileState()
        {return Program.Json.DeserializeObject(await web.ExecuteScriptAsync("({hidden:document.hidden,view:state.view,profile:state.profile,gpu:window.__gpuPreview.status(),errors:window.__uiErrors,enginesStopped:radarTimer===null&&starBatchTimer===null&&starTimers.length===0&&rippleTimer===null&&snakeTimer===null})"));}
        private async Task<Dictionary<string,object>> MeasureAppCase(string label,string phase,bool minimized,int retry=0)
        {
            await Task.Delay(1000);var startState=await AppProfileState();var startWindow=WindowState;bool foreground=GetForegroundWindow()==Handle;int width=ClientSize.Width,height=ClientSize.Height;
            int sampleMs=minimized?15000:2500;
            var ids=AppProcessIds();var before=AppCpu(ids);var timer=Stopwatch.StartNew();await Task.Delay(sampleMs);var mid=AppCpu(ids);double first=timer.Elapsed.TotalSeconds;
            var midWindow=WindowState;foreground&=GetForegroundWindow()==Handle;var midState=await AppProfileState();await Task.Delay(sampleMs);var after=AppCpu(ids);double elapsed=timer.Elapsed.TotalSeconds;
            var endState=await AppProfileState();var endIds=AppProcessIds();double cpu=AppCpuDelta(before,after),memory=0;var processes=new List<object>();
            foreach(int id in ids)try{using(var p=Process.GetProcessById(id)){memory+=p.PrivateMemorySize64;processes.Add(new{id=id,name=p.ProcessName,privateBytes=p.PrivateMemorySize64});}}catch(ArgumentException){}
            var expected=minimized?FormWindowState.Minimized:FormWindowState.Maximized;bool valid=startWindow==expected&&midWindow==expected&&WindowState==expected&&width==ClientSize.Width&&height==ClientSize.Height&&ids.SetEquals(endIds);
            var ss=(Dictionary<string,object>)startState;var ms=(Dictionary<string,object>)midState;var es=(Dictionary<string,object>)endState;
            valid&=Convert.ToBoolean(ss["hidden"])==minimized&&Convert.ToBoolean(ms["hidden"])==minimized&&Convert.ToBoolean(es["hidden"])==minimized&&((System.Collections.ICollection)es["errors"]).Count==0;
            if(!minimized)valid&=foreground&&GetForegroundWindow()==Handle;
            double measuredFps=0;
            if(phase=="optimized")
            {
                var sg=(Dictionary<string,object>)ss["gpu"];var eg=(Dictionary<string,object>)es["gpu"];
                if(label.StartsWith("view:",StringComparison.Ordinal)||minimized)valid&=Convert.ToBoolean(es["enginesStopped"])&&!Convert.ToBoolean(eg["running"]);
                else if(label!="Статичный"&&label!="Интерактивный")valid&=Convert.ToInt32(eg["draws"])>Convert.ToInt32(sg["draws"]);
                measuredFps=(Convert.ToDouble(eg["animationFrames"])-Convert.ToDouble(sg["animationFrames"]))/elapsed;
                // Stars/snake/ripple can finish transitions and correctly sleep between them.
                if(label=="Волна"||label=="Радуга"||label=="Пульсация"||label=="Радар"||label.StartsWith("Интерактивный —",StringComparison.Ordinal))valid&=measuredFps>=55;
            }
            var record=new Dictionary<string,object>{{"label",label},{"phase",phase},{"validWindowAndProcesses",valid},{"processCount",ids.Count},{"logicalProcessors",Environment.ProcessorCount},{"elapsedSeconds",elapsed},{"averageTotalCpuPercent",100*cpu/elapsed/Environment.ProcessorCount},{"firstSamplePercent",100*AppCpuDelta(before,mid)/first/Environment.ProcessorCount},{"secondSamplePercent",100*AppCpuDelta(mid,after)/(elapsed-first)/Environment.ProcessorCount},{"privateCommitMiB",memory/1048576},{"processes",processes},{"cpuSecondsBefore",before},{"cpuSecondsAfter",after},{"startState",startState},{"midState",midState},{"endState",endState},{"width",width},{"height",height}};
            // JavaScriptSerializer does not support integer dictionary keys.
            record["cpuSecondsBefore"]=CpuRows(before);record["cpuSecondsAfter"]=CpuRows(after);
            record["cpuGuardEnabled"]=false;
            record["profile"]=ss["profile"];
            record["foregroundThroughout"]=foreground&&GetForegroundWindow()==Handle;
            record["measuredFramesPerSecond"]=measuredFps;
            if(!valid)File.AppendAllText(Path.Combine(Program.TestDirectory,"INVALID_LAYOUT_SAMPLES.jsonl"),Program.Json.Serialize(record)+Environment.NewLine);
            File.AppendAllText(Path.Combine(Program.TestDirectory,"APP_CPU_ROWS.jsonl"),Program.Json.Serialize(record)+Environment.NewLine);return record;
        }
        private static object CpuRows(Dictionary<int,double> values){var rows=new List<object>();foreach(var pair in values)rows.Add(new{pid=pair.Key,seconds=pair.Value});return rows;}
        private async Task SetAppCase(string effect,bool gpu,bool clicks)
        {
            string script="clearInterval(window.__profileClickTimer);window.__gpuPreview.setEnabled(false);__lightingLayers.select(0);navigate('home');state.scope='all';state.selectedUids=[];state.light=true;mutateActiveConfigs(c=>{c.effect="+Program.Json.Serialize(effect)+";c.brightness=5;c.speed=6;c.direction='right';c.color='#ff2638';c.effectColors=['#ff2638','#32d8e7','#ffb400'];c.allColors={};c.reactiveLayer={enabled:"+(profileWithLayers?"true":"false")+",color:'#32d8e7',allColors:true,brightness:5}});if(!window.__profileOriginalRandom)window.__profileOriginalRandom=Math.random;{let seed=123456;Math.random=()=>{seed=(Math.imul(seed,1664525)+1013904223)>>>0;return seed/4294967296}};applyLighting();window.__gpuPreview.setEnabled("+(gpu?"true":"false")+");window.__gpuPreview.resume();";
            if(clicks)script+="{let i=0;const keys=['KD:48','KD:49','KD:50'];window.__profileClickTimer=setInterval(()=>{document.querySelector('#keyboard [data-uid=\"'+keys[(i++)%keys.length]+'\"]')?.click()},160)};";
            await web.ExecuteScriptAsync(script);
        }
        private async Task RunAppProfile()
        {
            Opacity=1;ShowInTaskbar=true;TopMost=false;Show();var rows=new List<Dictionary<string,object>>();
            var options=new Dictionary<string,object>();string optionsPath=Path.Combine(Program.TestDirectory,"PROFILE_OPTIONS.json");if(File.Exists(optionsPath))options=Program.Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(optionsPath));
            bool both=options.ContainsKey("bothPreviews")&&Convert.ToBoolean(options["bothPreviews"]),skipViews=options.ContainsKey("skipViews")&&Convert.ToBoolean(options["skipViews"]);
            profileWithLayers=options.ContainsKey("withReactionLayer")&&Convert.ToBoolean(options["withReactionLayer"]);
            if(options.ContainsKey("maximizeAtStart")&&Convert.ToBoolean(options["maximizeAtStart"])){WindowState=FormWindowState.Maximized;Activate();}
            if(both)await web.ExecuteScriptAsync("window.__nativePresence({ok:true,kd:true,num:true,devices:[]})");
            await SetAppCase("Статичный",true,false);await Task.Delay(3000);
            var only=new HashSet<string>();if(options.ContainsKey("onlyEffects"))foreach(object item in (System.Collections.IEnumerable)options["onlyEffects"])only.Add(Convert.ToString(item));
            int profileIndex=0;foreach(string effect in new[]{"Статичный","Волна","Радар","Интерактивный","Радуга","Пульсация","Звёзды","Рябь","Змейка"}){if(only.Count>0&&!only.Contains(effect))continue;await web.ExecuteScriptAsync("setProfile("+(1+(profileIndex++%3))+")");await SetAppCase(effect,true,profileWithLayers);rows.Add(await MeasureAppCase(effect,"optimized",false));}
            await SetAppCase("Интерактивный",true,true);rows.Add(await MeasureAppCase("Интерактивный — нажатия на схеме","optimized",false));
            await web.ExecuteScriptAsync("clearInterval(window.__profileClickTimer)");await SetAppCase("Радар",true,false);
            if(!skipViews){foreach(string view in new[]{"keys","macros","display","settings","shop"}){await web.ExecuteScriptAsync("navigate("+Program.Json.Serialize(view)+")");rows.Add(await MeasureAppCase("view:"+view,"optimized",false));}await web.ExecuteScriptAsync("navigate('home')");WindowState=FormWindowState.Minimized;trayIcon.Visible=true;Hide();rows.Add(await MeasureAppCase("minimized","optimized",true));}
            bool passed=true,cpuBudgetPassed=true;foreach(var row in rows){passed&=(bool)row["validWindowAndProcesses"];cpuBudgetPassed&=Math.Max(Convert.ToDouble(row["firstSamplePercent"]),Convert.ToDouble(row["secondSamplePercent"]))<=((string)row["label"]=="minimized"?.3:4.0);}
            string exeHash;using(var algorithm=System.Security.Cryptography.SHA256.Create())exeHash=BitConverter.ToString(algorithm.ComputeHash(File.ReadAllBytes(Application.ExecutablePath))).Replace("-","").ToLowerInvariant();
            File.WriteAllText(Path.Combine(Program.TestDirectory,"APP_CPU_MATRIX.json"),Program.Json.Serialize(new{version="0.3.110",reactionLayerEnabled=profileWithLayers,passed=passed,cpuBudgetPassed=cpuBudgetPassed,expandedCpuMaximumPercent=4.0,minimizedCpuMaximumPercent=.3,previewFramesPerSecond=60,cpuGuardEnabled=false,bothSchemaPreviewsFixture=both,exeSha256=exeHash,allDescendantsIncluded=true,fractionalCpuDeltas=true,softwareOnly=true,realHardwareValidation=false,presence=new{kd=lastPresence.kd,num=lastPresence.num},rows=rows,method="Sum CPU time of all app descendants divided by wall time and logical CPUs. Two 2.5-second samples per expanded case; two 15-second samples in tray; one-second warmup. Optional two-board presence fixture affects only the application schema, never USB or firmware. GUI clicks are software fixtures. Check each sample against 4% expanded / 0.3% minimized. Target 60 FPS, continuous modes require measured >=55 FPS; finite transitions sleep when complete."}));
            Environment.ExitCode=passed?0:1;Close();
        }
    }
}
