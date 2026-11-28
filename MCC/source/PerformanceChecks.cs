using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private async Task PerformanceChecks()
        {
            string json=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("performance-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"PERFORMANCE_CHECKS.json"),json);
            var report=Program.Json.Deserialize<Dictionary<string,object>>(json);
            if(!Convert.ToBoolean(report["passed"]))throw new Exception("Performance regression checks failed");
            await NativeOptimizationChecks();
        }
        private async Task NativeOptimizationChecks()
        {
            var checks=new Dictionary<string,bool>();
            await Task.Delay(250); // Let the UI's save debounce settle before checking the disk.
            object original=Program.Json.DeserializeObject(await web.ExecuteScriptAsync("window.__desktop.exportData()"));
            await SaveConfig(original);
            string text=File.ReadAllText(configFile),backup=File.Exists(configFile+".bak")?File.ReadAllText(configFile+".bak"):null;
            DateTime written=File.GetLastWriteTimeUtc(configFile);
            for(int i=0;i<5;i++)await SaveConfig(original);
            checks["identical_settings_do_not_rewrite_disk"]=text==File.ReadAllText(configFile)&&written==File.GetLastWriteTimeUtc(configFile)&&(backup==null?!File.Exists(configFile+".bak"):backup==File.ReadAllText(configFile+".bak"));
            var first=new Dictionary<string,object>{{"schema",1},{"testSequence",1}};
            var second=new Dictionary<string,object>{{"schema",1},{"testSequence",2}};
            var latest=new Dictionary<string,object>{{"schema",1},{"testSequence",3},{"payload",new string('x',1024*1024)}};
            await Task.WhenAll(SaveConfig(first),SaveConfig(second),SaveConfig(latest));
            var final=Program.Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(configFile));
            var previous=Program.Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(configFile+".bak"));
            checks["concurrent_saves_keep_latest_valid_json"]=Convert.ToInt32(final["testSequence"])==3&&Convert.ToInt32(previous["testSequence"])==2;
            checks["large_settings_roundtrip"]=Convert.ToString(final["payload"]).Length==1024*1024;
            checks["atomic_save_leaves_no_temp_file"]=!File.Exists(configFile+".tmp");
            await SaveConfig(original);
            checks["key_timer_idle_before_input"]=!keyTimer.Enabled;
            string presence=await web.ExecuteScriptAsync("window.__desktop.presence");
            await web.ExecuteScriptAsync("window.__nativePresence({ok:true,kd:true,num:true,devices:[]})");
            EnqueuePhysicalKey(new PhysicalKeyEvent{target="KD",code="KeyA",down=true});
            EnqueuePhysicalKey(new PhysicalKeyEvent{target="NUM",code="NumpadEnter",down=true});
            checks["key_timer_starts_on_input"]=keyTimer.Enabled;
            for(int i=0;i<40&&(keyTimer.Enabled||keyBusy||pendingKeys.Count>0);i++)await Task.Delay(10);
            checks["queued_keys_reach_both_schemas"]=await web.ExecuteScriptAsync("document.querySelector('[data-uid=\"KD:48\"]').classList.contains('physical-pressed')&&document.querySelector('[data-uid=\"NUM:18\"]').classList.contains('physical-pressed')")=="true";
            EnqueuePhysicalKey(new PhysicalKeyEvent{target="KD",code="KeyA",down=false});
            EnqueuePhysicalKey(new PhysicalKeyEvent{target="NUM",code="NumpadEnter",down=false});
            await Task.Delay(180);
            checks["key_release_reaches_schema"]=await web.ExecuteScriptAsync("document.querySelectorAll('.physical-pressed').length===0")=="true";
            checks["key_timer_stops_after_delivery"]=!keyTimer.Enabled&&!keyBusy&&pendingKeys.Count==0;
            await web.ExecuteScriptAsync("window.__nativePresence("+presence+")");
            bool passed=true;foreach(bool value in checks.Values)passed &= value;
            File.WriteAllText(Path.Combine(Program.TestDirectory,"OPTIMIZATION_NATIVE_CHECKS.json"),Program.Json.Serialize(new{passed,checks}));
            if(!passed)throw new Exception("Native optimization checks failed");
        }
    }
}
