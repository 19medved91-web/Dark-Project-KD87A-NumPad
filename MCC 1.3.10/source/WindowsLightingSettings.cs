using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed class WindowsLightingDeviceState
    {
        public string target,error,brightnessError;
        public bool known,enabled,brightnessKnown;
        public int? brightness;
        public bool appearanceKnown,usesAccent;
        public int? effect;
        public string color,color2,appearanceError;
        public int? speed,mode;
        public bool speedKnown;
        public string speedError;
        public string accentColor,accentError;
        internal HidLampEntry Device;
        internal Dictionary<string,uint?> RawAppearance;
    }

    // Windows per-device policy is separate from the firmware ownership receipt.
    // Only existing keys for currently enumerated, verified LampArray collections are writable.
    // This Windows 11 registry integration requires qualification on the target OS.
    // Registry readback confirms policy storage; firmware receipts report device ownership separately.
    internal sealed class WindowsLightingSettings : IDisposable
    {
        private const string Root=@"Software\Microsoft\Lighting";
        private const string Value="AmbientLightingEnabled";
        private const string BrightnessValue="Brightness";
        private const string SpeedValue="Speed";
        private static readonly string[] AppearanceNames={"EffectType","EffectMode","Color","Color2","UseSystemAccentColor"};
        private readonly SynchronizationContext context;
        private readonly Action<bool> changed;
        private readonly ManualResetEvent stopped=new ManualResetEvent(false);
        private HidLampEntry[] devices=new HidLampEntry[0];
        private WindowsLightingDeviceState[] states=new WindowsLightingDeviceState[0];
        private Thread watcher;
        private volatile bool disposed;
        private uint notificationSequence;
        private int refreshQueued;
        private bool policyChanged;
        private string signature,policySignature,watchError,notificationError;
        private bool accentDirty=true;
        private object accentSettings,accentType;
        private System.Reflection.MethodInfo accentGetter;
        private string currentAccent,currentAccentError;
        internal bool SupportsSystemLighting {get;private set;}
        internal uint Revision {get;private set;}
        internal bool? GlobalEnabled {get;private set;}
        internal bool Unconfigured {get;private set;}
        internal string Error {get;private set;}
        internal WindowsLightingDeviceState[] States {get{return (WindowsLightingDeviceState[])states.Clone();}}

        [DllImport("advapi32.dll",SetLastError=true)]
        private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key,bool subtree,uint filter,SafeWaitHandle signal,bool asynchronous);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window,uint message,UIntPtr value,string text,uint flags,uint timeout,out UIntPtr result);

        internal WindowsLightingSettings(SynchronizationContext owner,Action<bool> notify)
            :this(owner,notify,Environment.OSVersion.Version){}

        internal WindowsLightingSettings(SynchronizationContext owner,Action<bool> notify,Version osVersion)
        {
            if(owner==null||notify==null||osVersion==null)throw new ArgumentNullException();
            context=owner;changed=notify;
            // The executable declares Windows 10/11 compatibility. On Windows 11
            // the actual policy still comes from Settings. Windows 10 supports
            // foreground LampArray apps but has no system Dynamic Lighting policy.
            SupportsSystemLighting=osVersion.Major>10 || osVersion.Major==10 && osVersion.Build>=22000;
            if(!SupportsSystemLighting){GlobalEnabled=false;Revision=1;policyChanged=true;}
        }
        private static string DeviceKey(HidLampEntry device)
        {
            if(device==null||device.Vendor!=0x0c45||!(device.Target==1&&device.Product==0x8009||device.Target==2&&(device.Product==0x8007||device.Product==0x8006))||
                device.ContainerId==Guid.Empty||string.IsNullOrEmpty(device.Path)||!device.Path.StartsWith(@"\\?\hid#",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("LampArray KD/NUM не подтверждён");
            string key=device.Path.Substring(4);
            if(key.IndexOf('\\')>=0||key.IndexOf('/')>=0)throw new InvalidOperationException("Некорректный путь LampArray");
            return Root+@"\Devices\"+key;
        }
        private static bool ReadValue(RegistryKey key)
        {
            if(key==null||key.GetValueKind(Value)!=RegistryValueKind.DWord)throw new InvalidOperationException("Настройка Windows для устройства отсутствует");
            object value=key.GetValue(Value,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if(!(value is int)||((int)value!=0&&(int)value!=1))throw new InvalidOperationException("Неизвестное значение синхронизации Windows");
            return (int)value==1;
        }
        private static int ReadBrightness(RegistryKey key)
        {
            if(key==null)throw new InvalidOperationException("Настройка яркости Windows для устройства отсутствует");
            object value=key.GetValue(BrightnessValue,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            // The installed Windows per-device Settings getter defaults to 100.
            if(value==null)return 100;
            if(key.GetValueKind(BrightnessValue)!=RegistryValueKind.DWord||!(value is int)||
                (int)value<0||(int)value>100)
                throw new InvalidOperationException("Неизвестное значение яркости Windows для устройства");
            return (int)value;
        }
        private static uint? ReadDword(RegistryKey key,string name)
        {
            object value=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if(value==null)return null;
            if(key.GetValueKind(name)!=RegistryValueKind.DWord||!(value is int))
                throw new InvalidOperationException("Неизвестный формат параметра Windows: "+name);
            return unchecked((uint)(int)value);
        }
        private static bool WindowsEffect(int value){return value==0||value==1||value==2||value==4||value==5||value==6;}
        private static int EffectiveSpeed(uint? raw)
        {
            // The installed Windows configuration reader clamps to 1..10;
            // its missing-value buffer starts at zero, which becomes 1.
            uint value=raw??0u;return value<1u?1:value>10u?10:(int)value;
        }
        private static string ColorHex(uint value)
        {
            return "#"+(value&255u).ToString("x2")+((value>>8)&255u).ToString("x2")+((value>>16)&255u).ToString("x2");
        }
        private static uint ColorDword(string value)
        {
            if(value==null||value.Length!=7||value[0]!='#')throw new InvalidOperationException("Некорректный цвет Windows");
            for(int i=1;i<7;i++)if(!Uri.IsHexDigit(value[i]))throw new InvalidOperationException("Некорректный цвет Windows");
            uint rgb=uint.Parse(value.Substring(1),System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture);
            return 0xff000000u|(rgb>>16)|(rgb&0xff00u)|((rgb&255u)<<16);
        }
        private static void ReadAppearance(RegistryKey key,WindowsLightingDeviceState state)
        {
            var raw=new Dictionary<string,uint?>();
            foreach(string name in AppearanceNames)raw[name]=ReadDword(key,name);
            uint type=raw["EffectType"]??0u;if(type==3)type=2;
            if(type>6||!WindowsEffect((int)type))throw new InvalidOperationException("Эффект Windows не поддерживается");
            uint accent=raw["UseSystemAccentColor"]??1u;
            if(accent>1||!raw["Color"].HasValue||!raw["Color2"].HasValue)
                throw new InvalidOperationException("Windows не подтвердила цвета устройства");
            state.effect=(int)type;state.usesAccent=accent!=0;
            state.color=ColorHex(raw["Color"].Value);state.color2=ColorHex(raw["Color2"].Value);
            state.RawAppearance=raw;state.appearanceKnown=true;
        }
        private static bool PreviewMode(int effect,uint mode)
        {
            return effect==2?mode<=1:effect==4?mode<=7:effect==5?mode<=1:effect==6?mode<=3:mode==0;
        }
        private static Type WindowsUiType(string name)
        {
            foreach(string assembly in new[]{"Windows.UI.ViewManagement","Windows.UI","Windows"}){
                try{Type type=Type.GetType(name+", "+assembly+", ContentType=WindowsRuntime",false);if(type!=null)return type;}
                catch(Exception){ /* Try another Windows metadata assembly name. */ }
            }
            return null;
        }
        private static byte ColorMember(object color,string name)
        {
            Type type=color.GetType();var property=type.GetProperty(name);
            if(property!=null)return Convert.ToByte(property.GetValue(color,null));
            var field=type.GetField(name);
            if(field!=null)return Convert.ToByte(field.GetValue(color));
            throw new InvalidOperationException("Windows не предоставила компонент цвета акцента");
        }
        private void RefreshAccent()
        {
            if(!accentDirty)return;
            accentDirty=false;currentAccent=null;currentAccentError=null;
            try{
                if(accentSettings==null){
                    Type settings=WindowsUiType("Windows.UI.ViewManagement.UISettings"),colors=WindowsUiType("Windows.UI.ViewManagement.UIColorType");
                    if(settings==null||colors==null)throw new InvalidOperationException("Цвет акцента Windows не подтверждён");
                    var getter=settings.GetMethod("GetColorValue",new[]{colors});
                    if(getter==null)throw new InvalidOperationException("Чтение акцента Windows недоступно");
                    object instance=Activator.CreateInstance(settings);
                    accentType=Enum.ToObject(colors,5);accentGetter=getter;accentSettings=instance;
                }
                object color=accentGetter.Invoke(accentSettings,new[]{accentType});
                currentAccent="#"+ColorMember(color,"R").ToString("x2")+ColorMember(color,"G").ToString("x2")+ColorMember(color,"B").ToString("x2");
            }catch(Exception ex){currentAccentError=ex.InnerException==null?ex.Message:ex.InnerException.Message;}
        }
        internal bool ThemeChanged()
        {
            if(disposed)return false;
            accentDirty=true;return Refresh();
        }
        internal void ApplyDiscovery(HidDiscoverySnapshot snapshot)
        {
            if(disposed||!SupportsSystemLighting)return;
            // Both verified LampArray devices have independent Windows settings.
            devices=snapshot!=null&&snapshot.Ok?Array.FindAll(snapshot.Lamps,device=>device.Target==1||device.Target==2):new HidLampEntry[0];
            Refresh();
            lock(stopped){
                if(disposed||watcher!=null)return;
                watcher=new Thread(Watch){IsBackground=true,Name="MEDVED Windows lighting settings"};
                try{watcher.Start();}
                catch{watcher=null;throw;}
            }
        }
        internal bool Refresh()
        {
            if(disposed||!SupportsSystemLighting)return false;
            RefreshAccent();
            var next=new List<WindowsLightingDeviceState>();
            GlobalEnabled=null;Unconfigured=false;Error=watchError??notificationError;
            try{using(var global=Registry.CurrentUser.OpenSubKey(Root,false)){
                Unconfigured=global==null||global.GetValue(Value,null)==null;
                if(!Unconfigured)GlobalEnabled=ReadValue(global);
            }}
            catch(Exception ex){Error=ex.Message;}
            foreach(HidLampEntry device in devices){
                var state=new WindowsLightingDeviceState{Device=device,target=device.Target==1?"KD":"NUM"};
                try{
                    using(var key=Registry.CurrentUser.OpenSubKey(DeviceKey(device),false)){
                        state.enabled=ReadValue(key);state.known=true;
                        try{state.brightness=ReadBrightness(key);state.brightnessKnown=true;}
                        catch(Exception ex){state.brightnessError=ex.Message;}
                        try{
                            ReadAppearance(key,state);
                            uint? mode=state.RawAppearance["EffectMode"];
                            if(mode.HasValue&&PreviewMode(state.effect.Value,mode.Value))state.mode=(int)mode.Value;
                        }catch(Exception ex){state.appearanceError=ex.Message;}
                        try{
                            uint? speed=ReadDword(key,SpeedValue);
                            state.speed=EffectiveSpeed(speed);state.speedKnown=true;
                            if(state.RawAppearance!=null)state.RawAppearance[SpeedValue]=speed;
                        }catch(Exception ex){state.speedError=ex.Message;}
                        state.accentColor=currentAccent;state.accentError=currentAccentError;
                    }
                }catch(Exception ex){state.error=ex.Message;}
                next.Add(state);
            }
            next.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Device.Path,b.Device.Path));
            string policy=(GlobalEnabled.HasValue?GlobalEnabled.Value.ToString():"unknown")+"|"+Error;
            foreach(var state in next)policy+="|"+state.Device.Path+"|"+state.Device.ContainerId+"|"+state.known+"|"+state.enabled+"|"+state.error;
            if(policy!=policySignature){policySignature=policy;policyChanged=true;}
            string current=policy;
            foreach(var state in next){
                string details="|"+state.target+"|"+state.Device.Path+"|"+state.Device.ContainerId+"|"+state.known+"|"+state.enabled+"|"+state.error+
                    "|"+state.brightnessKnown+"|"+state.brightness+"|"+state.brightnessError+
                    "|"+state.appearanceKnown+"|"+state.effect+"|"+state.color+"|"+state.color2+"|"+state.usesAccent+"|"+state.appearanceError+
                    "|"+state.speedKnown+"|"+state.speed+"|"+state.speedError+"|"+state.mode+"|"+state.accentColor+"|"+state.accentError;
                if(state.RawAppearance!=null){
                    foreach(string name in AppearanceNames)details+="|"+state.RawAppearance[name];
                    uint? rawSpeed;details+="|"+(state.RawAppearance.TryGetValue(SpeedValue,out rawSpeed)?rawSpeed.ToString():"unknown");
                }
                current+=details;
            }
            states=next.ToArray();
            if(current==signature)return false;
            // Both writable devices participate in the preflight revision.
            if(Revision==uint.MaxValue)throw new InvalidOperationException("Обновите подключение Windows lighting");
            signature=current;Revision++;
            return true;
        }
        internal WindowsLightingTransaction Prepare(byte[] targets,bool enabled,uint expectedRevision)
        {
            Refresh();
            if(disposed||targets==null||targets.Length!=1||(targets[0]!=1&&targets[0]!=2)||expectedRevision!=Revision)
                throw new InvalidOperationException("Состояние Windows изменилось. Обновите его перед переключением.");
            if(enabled&&GlobalEnabled!=true)throw new InvalidOperationException("Включите динамическое освещение в настройках Windows");
            var selected=new List<WindowsLightingDeviceState>();
            foreach(byte target in targets){
                WindowsLightingDeviceState match=null;
                foreach(var state in states)if(state.Device.Target==target){
                    if(match!=null)throw new InvalidOperationException("Подключено несколько LampArray одного типа");match=state;
                }
                if(match==null||!match.known||!GlobalEnabled.HasValue)throw new InvalidOperationException("Настройка Windows для KD/NUM не подтверждена");
                if(selected.Exists(state=>state.Device.Target==target))throw new InvalidOperationException("Устройство повторено");
                selected.Add(match);
            }
            var transaction=new WindowsLightingTransaction(this,enabled,expectedRevision);
            foreach(var state in selected)transaction.Prepare(state.Device,state.enabled);
            return transaction;
        }
        internal WindowsLightingTransaction Begin(byte[] targets,bool enabled,uint expectedRevision)
        {
            var transaction=Prepare(targets,enabled,expectedRevision);
            try{
                transaction.Apply();return transaction;
            }catch{transaction.Complete(false);throw;}
        }
        internal WindowsLightingDeviceState SingleDeviceState(byte target,Guid container)
        {
            if(container==Guid.Empty)return null;
            WindowsLightingDeviceState match=null;
            foreach(var row in states)if(row.Device.Target==target){
                if(match!=null)return null;
                match=row;
            }
            return match!=null && match.Device.ContainerId==container && match.known?match:null;
        }
        internal HidLampEntry Find(byte target,Guid container)
        {
            HidLampEntry match=null;
            foreach(var state in states)if(state.Device.Target==target&&state.Device.ContainerId==container){
                if(match!=null)return null;match=state.Device;
            }
            return match;
        }
        internal int SetDeviceBrightness(HidPresenceEntry service,int value,uint expectedRevision)
        {
            if(disposed||service==null||(service.Target!=1&&service.Target!=2)||value<0||value>100)
                throw new InvalidOperationException("Некорректный запрос яркости устройства");
            Refresh();
            if(expectedRevision!=Revision||GlobalEnabled!=true)
                throw new InvalidOperationException("Состояние Windows изменилось. Обновите яркость перед регулировкой.");
            HidLampEntry device=Find(service.Target,service.ContainerId);
            WindowsLightingDeviceState selected=null;
            foreach(var candidate in states)if(candidate.Device==device)selected=candidate;
            if(device==null||selected==null||!selected.known||!selected.enabled||!selected.brightnessKnown)
                throw new InvalidOperationException("Яркость подключённого устройства в Windows не подтверждена");
            // DeviceKey uses the exact enumerated LampArray interface path.
            // Never fall back to the global Lighting key or enumerate targets to write.
            string path=DeviceKey(device);
            int actual;
            using(var key=Registry.CurrentUser.OpenSubKey(path,true)){
                if(!ReadValue(key)||ReadBrightness(key)!=selected.brightness.Value)
                    throw new InvalidOperationException("Яркость Windows изменилась во время регулировки");
                if(selected.brightness.Value!=value)key.SetValue(BrightnessValue,value,RegistryValueKind.DWord);
                actual=ReadBrightness(key);
                if(actual!=value)throw new InvalidOperationException("Windows не подтвердила яркость устройства");
            }
            // Windows Settings' per-device setter writes this value directly.
            // Existing registry notifications carry the change; no global
            // broadcast or all-device update belongs to a device brightness edit.
            Refresh();
            return actual;
        }
        internal void SetDeviceAppearance(HidPresenceEntry service,int fields,int effect,string color,string color2,uint expectedRevision)
        {
            SetDeviceAppearance(service,fields,effect,color,color2,null,expectedRevision);
        }
        internal void SetDeviceAppearance(HidPresenceEntry service,int fields,int effect,string color,string color2,int? speed,uint expectedRevision)
        {
            bool hasSpeed=(fields&8)!=0;
            if(disposed||service==null||(service.Target!=1&&service.Target!=2)||fields<1||fields>15||((fields&1)!=0&&!WindowsEffect(effect))||
                (hasSpeed?(!speed.HasValue||speed.Value<1||speed.Value>10):speed.HasValue))
                throw new InvalidOperationException("Некорректный запрос эффекта Windows");
            uint primary=(fields&2)!=0?ColorDword(color):0u,secondary=(fields&4)!=0?ColorDword(color2):0u;
            Refresh();
            if(expectedRevision!=Revision||GlobalEnabled!=true)throw new InvalidOperationException("Состояние Windows изменилось. Повторите выбор.");
            WindowsLightingDeviceState selected=SingleDeviceState(service.Target,service.ContainerId);
            if(selected==null||!selected.enabled||!selected.appearanceKnown||!selected.speedKnown)
                throw new InvalidOperationException("Эффект подключённого устройства в Windows не подтверждён");
            int nextEffect=(fields&1)!=0?effect:selected.effect.Value;
            if(hasSpeed&&(nextEffect==0||nextEffect==6))throw new InvalidOperationException("Для этого эффекта Windows скорость не используется");
            if(nextEffect==2&&(fields&6)!=0)throw new InvalidOperationException("Радуга Windows использует собственные цвета");
            if((fields&4)!=0&&nextEffect!=4&&nextEffect!=5&&nextEffect!=6)
                throw new InvalidOperationException("Для этого эффекта Windows доступен один цвет");
            var desired=new List<KeyValuePair<string,uint>>();
            if((fields&1)!=0&&selected.RawAppearance["EffectType"]!=(uint)effect){
                desired.Add(new KeyValuePair<string,uint>("EffectType",(uint)effect));
                desired.Add(new KeyValuePair<string,uint>("EffectMode",0));
            }
            if((fields&2)!=0)desired.Add(new KeyValuePair<string,uint>("Color",primary));
            if((fields&4)!=0)desired.Add(new KeyValuePair<string,uint>("Color2",secondary));
            if((fields&6)!=0)desired.Add(new KeyValuePair<string,uint>("UseSystemAccentColor",0));
            if(hasSpeed)desired.Add(new KeyValuePair<string,uint>(SpeedValue,(uint)speed.Value));
            try{using(var key=Registry.CurrentUser.OpenSubKey(DeviceKey(selected.Device),true)){
                if(!ReadValue(key))throw new InvalidOperationException("Синхронизация устройства с Windows выключена");
                foreach(var before in selected.RawAppearance)if(ReadDword(key,before.Key)!=before.Value)
                    throw new InvalidOperationException("Параметры Windows изменились во время выбора");
                var written=new List<KeyValuePair<string,uint>>();
                try{
                    foreach(var item in desired){
                        if(selected.RawAppearance[item.Key]==item.Value)continue;
                        if(ReadDword(key,item.Key)!=selected.RawAppearance[item.Key])
                            throw new InvalidOperationException("Параметры Windows изменились во время выбора");
                        key.SetValue(item.Key,unchecked((int)item.Value),RegistryValueKind.DWord);written.Add(item);
                        if(ReadDword(key,item.Key)!=item.Value)throw new InvalidOperationException("Windows не подтвердила параметры эффекта устройства");
                    }
                }catch{
                    for(int i=written.Count-1;i>=0;i--){
                        var item=written[i];
                        try{
                            if(ReadDword(key,item.Key)!=item.Value)continue;
                            uint? before=selected.RawAppearance[item.Key];
                            if(before.HasValue)key.SetValue(item.Key,unchecked((int)before.Value),RegistryValueKind.DWord);
                            else key.DeleteValue(item.Key,false);
                        }catch(Exception){ /* Refresh exposes any value whose rollback could not be confirmed. */ }
                    }
                    throw;
                }
            }}finally{Refresh();}
            var actual=SingleDeviceState(service.Target,service.ContainerId);
            if(GlobalEnabled!=true||actual==null||!actual.enabled||!actual.appearanceKnown||!actual.speedKnown)
                throw new InvalidOperationException("Windows не подтвердила настройки устройства после записи");
            foreach(var item in desired)if(actual.RawAppearance[item.Key]!=item.Value)
                throw new InvalidOperationException("Параметры Windows изменились после записи");
            // Same per-device registry path as Windows Settings. No global
            // broadcast, app LampArray ownership or MEDVED RGB transfer.
        }
        internal WindowsLightingTransaction BeginRgb(HidPresenceEntry service)
        {
            if(service==null||(service.Target!=1&&service.Target!=2)||Find(service.Target,service.ContainerId)==null)
                throw new InvalidOperationException("LampArray устройства для загрузки RGB не подтверждён");
            return Begin(new byte[]{service.Target},false,Revision);
        }
        private void Watch()
        {
            try{
                using(var root=Registry.CurrentUser.OpenSubKey(Root,RegistryKeyPermissionCheck.ReadSubTree,RegistryRights.Notify))
                using(var signal=new AutoResetEvent(false)){
                    if(root==null)throw new InvalidOperationException("Раздел Windows Dynamic Lighting отсутствует");
                    watchError=null;
                    var waits=new WaitHandle[]{stopped,signal};
                    int error=RegNotifyChangeKeyValue(root.Handle,true,5,signal.SafeWaitHandle,true);
                    if(error!=0)throw new Win32Exception(error,"Наблюдение Windows lighting");
                    while(!disposed){
                        if(WaitHandle.WaitAny(waits)==0||disposed)break;
                        // Arm the next notification before the UI can read the
                        // snapshot, so a concurrent write remains observable.
                        error=RegNotifyChangeKeyValue(root.Handle,true,5,signal.SafeWaitHandle,true);
                        if(error!=0)throw new Win32Exception(error,"Наблюдение Windows lighting");
                        PostRefresh();
                    }
                }
            }catch(Exception ex){
                watchError=ex.Message;
                if(!disposed)PostRefresh();
            }
            finally{
                lock(stopped){
                    watcher=null;
                    if(disposed)stopped.Dispose();
                }
            }
        }
        private void PostRefresh()
        {
            if(disposed||Interlocked.Exchange(ref refreshQueued,1)!=0)return;
            try{context.Post(delegate{
                // Rearm before reading, so a change during Refresh queues a follow-up.
                Interlocked.Exchange(ref refreshQueued,0);
                NotifyRefreshed();
            },null);}
            catch(Exception){Interlocked.Exchange(ref refreshQueued,0); /* The owning window has ended its message loop. */ }
        }
        private void NotifyRefreshed()
        {
            if(disposed)return;
            bool refreshed=Refresh();
            if(!refreshed&&!policyChanged)return;
            // Manual preflights may already have observed a policy change.
            // Keep that fact until its source query has actually been requested.
            bool policy=policyChanged;policyChanged=false;
            changed(policy);
        }
        internal bool AcknowledgePolicyRefresh(){bool pending=policyChanged;policyChanged=false;return pending;}
        private static bool NotifyWindows()
        {
            UIntPtr result;
            return SendMessageTimeout(new IntPtr(0xffff),0x1a,UIntPtr.Zero,Root,2,250,out result)!=IntPtr.Zero;
        }
        internal void NotifyWindowsAsync()
        {
            if(disposed||!SupportsSystemLighting)return;
            uint sequence=++notificationSequence;
            ThreadPool.QueueUserWorkItem(delegate{
                bool notified=NotifyWindows();
                try{context.Post(delegate{
                    if(disposed||sequence!=notificationSequence)return;
                    notificationError=notified?null:"Windows не подтвердила уведомление об изменении настройки";
                    NotifyRefreshed();
                },null);}catch(Exception){ /* The owning window may already have closed. */ }
            });
        }
        public void Dispose()
        {
            lock(stopped){
                if(disposed)return;
                disposed=true;
                if(watcher==null)stopped.Dispose();
                else stopped.Set(); // The worker releases the signal after its final wait.
            }
            accentSettings=null;accentGetter=null;accentType=null;
        }

        internal sealed class WindowsLightingTransaction
        {
            private sealed class Change {internal string Key;internal HidLampEntry Device;internal bool Before,Written;}
            private readonly WindowsLightingSettings owner;
            private readonly bool enabled;
            private readonly uint expectedRevision;
            private readonly List<Change> changes=new List<Change>();
            private bool applied,completed;
            internal WindowsLightingTransaction(WindowsLightingSettings owner,bool enabled,uint revision){this.owner=owner;this.enabled=enabled;expectedRevision=revision;}
            internal void Prepare(HidLampEntry device,bool before)
            {
                if(device==null||(device.Target!=1&&device.Target!=2))throw new InvalidOperationException("LampArray устройства не подтверждён");
                string path=DeviceKey(device);
                using(var read=Registry.CurrentUser.OpenSubKey(path,false))
                    if(ReadValue(read)!=before)throw new InvalidOperationException("Настройка Windows изменилась во время подготовки");
                changes.Add(new Change{Key=path,Device=device,Before=before});
            }
            internal void Apply(bool notify=true)
            {
                if(completed)throw new InvalidOperationException("Переключение Windows уже завершено");
                if(applied)return;
                owner.Refresh();
                if(owner.disposed||owner.Revision!=expectedRevision||!owner.GlobalEnabled.HasValue||
                    (enabled&&owner.GlobalEnabled!=true))
                    throw new InvalidOperationException("Состояние Windows изменилось во время переключения");
                // Validate every prepared target before writing any of them.
                foreach(Change change in changes){
                    HidLampEntry current=owner.Find(change.Device.Target,change.Device.ContainerId);
                    if(current==null||!String.Equals(DeviceKey(current),change.Key,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Подключение LampArray изменилось во время переключения");
                    using(var read=Registry.CurrentUser.OpenSubKey(change.Key,false))
                        if(ReadValue(read)!=change.Before)throw new InvalidOperationException("Настройка Windows изменилась во время переключения");
                }
                foreach(Change change in changes)Write(change);
                applied=true;
                if(notify)owner.NotifyWindowsAsync();
                owner.Refresh();
            }
            private void Write(Change change)
            {
                if(change.Before==enabled)return;
                using(var key=Registry.CurrentUser.OpenSubKey(change.Key,true)){
                    if(ReadValue(key)!=change.Before)throw new InvalidOperationException("Настройка Windows изменилась во время операции");
                    key.SetValue(Value,enabled?1:0,RegistryValueKind.DWord);
                    change.Written=true;
                    if(ReadValue(key)!=enabled)throw new InvalidOperationException("Windows не подтвердила сохранение настройки устройства");
                }
            }
            internal string Complete(bool success)
            {
                if(completed)return null;
                if(success&&!applied){string rollback=Complete(false);return rollback??"Настройка Windows не была применена";}
                string error=null;
                bool written=false;
                foreach(Change change in changes){
                    written|=change.Written;
                    if(!success&&!change.Written)continue;
                    try{
                        using(var key=Registry.CurrentUser.OpenSubKey(change.Key,false)){
                            bool current=ReadValue(key);
                            if(success){if(current!=enabled)throw new InvalidOperationException("Настройка Windows изменилась во время операции");}
                            else if(current==enabled&&change.Before!=enabled){
                                using(var writable=Registry.CurrentUser.OpenSubKey(change.Key,true)){
                                    if(ReadValue(writable)!=enabled)continue;
                                    writable.SetValue(Value,change.Before?1:0,RegistryValueKind.DWord);
                                    if(ReadValue(writable)!=change.Before)throw new InvalidOperationException("Возврат настройки Windows не подтверждён");
                                }
                            }
                        }
                    }catch(Exception ex){error=ex.Message;}
                }
                if(success&&error!=null){string rollback=Complete(false);return rollback??error;}
                completed=true;
                if(!success&&written)owner.NotifyWindowsAsync();owner.Refresh();return error;
            }
        }
    }
}
