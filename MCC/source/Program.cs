using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("Медведь — Центр управления")]
[assembly: AssemblyDescription("Управление клавиатурой, подсветкой и экраном")]
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]

namespace MedvedControl
{
    internal static class Program
    {
        private const string WindowTitlePrefix = "Медведь — Центр управления ";
        internal const string WindowTitle = WindowTitlePrefix + "1.0.1";
        internal const string InstanceMutex = "Local\\MEDVED_ControlCenter_0_3_6";
        private const string ActivationEvent = "Local\\MEDVED_ControlCenter_Activate";
        internal static string DataRoot;
        internal static string TestDirectory;
        internal static bool TestMode;
        internal static bool OfflineUi;
        internal static bool VerifyRestart;
        internal static bool PerformanceOnly;
        internal static bool RadarOnly;
        internal static bool RenderProfile;
        internal static bool AppProfile;
        internal static bool StartupLaunch;
        internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
        // Assembly.Load(byte[]) can create a new CLR type identity for each requester.
        // The form and the host must share the same CoreWebView2 types, even on first use in parallel.
        private static readonly Lazy<Assembly> webViewCore=new Lazy<Assembly>(
            ()=>Assembly.Load(ResourceBytes("Microsoft.Web.WebView2.Core.dll")));
        private static readonly Lazy<Assembly> webViewForms=new Lazy<Assembly>(
            ()=>Assembly.Load(ResourceBytes("Microsoft.Web.WebView2.WinForms.dll")));
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string path);
        internal static bool OfflinePerformance;
        [STAThread]
        private static int Main(string[] args)
        {
            if(args.Length==2&&args[0]==SoftwareUpdateInstaller.Argument)return SoftwareUpdateInstaller.Run(args[1]);
            if(args.Length==2&&args[0]==SoftwareUpdateInstaller.ProtectedBootstrapArgument)
                return SoftwareUpdateInstaller.RunProtectedBootstrap(args[1]);
            if(args.Length==1&&args[0]==SoftwareUpdateInstaller.ProtectedWorkerArgument)
                return SoftwareUpdateInstaller.RunProtectedWorker();
            if(args.Length==3&&args[0]==SoftwareUpdateInstaller.InstallReleaseArgument)
                return SoftwareUpdateInstaller.InstallReleaseElevated(args[1],args[2]);
            if(args.Length==2&&args[0]==SoftwareUpdateInstaller.ProvisionGameDirectoryArgument)
                return SoftwareUpdateInstaller.RunLibraryDirectoryProvision(args[1],false);
            if(args.Length==2&&args[0]==SoftwareUpdateInstaller.ProvisionFirmwareDirectoryArgument)
                return SoftwareUpdateInstaller.RunLibraryDirectoryProvision(args[1],true);
            bool storageCheck=args.Length==1&&args[0]=="--storage-check";
            try
            {
                if(args.Length==3&&args[0]=="--install-drivers")return DriverSetup.RunElevated(args[1],args[2]);
                if(args.Length==0){
                    int? result=SoftwareUpdateInstaller.OfferReleaseInstallation();
                    if(result.HasValue)return result.Value;
                }
                if (args.Length == 2 && args[0] == "--detect-only")
                {
                    PresenceSnapshot snapshot = UsbPresence.Capture();
                    File.WriteAllText(Path.GetFullPath(args[1]), Json.Serialize(snapshot), new UTF8Encoding(false));
                    return snapshot.ok ? 0 : 1;
                }
                OfflinePerformance=args.Length>0&&args[0]=="--offline-perf";
                OfflineUi=OfflinePerformance||(args.Length>0&&args[0]=="--offline-ui");
                VerifyRestart = args.Length > 0 && args[0] == "--verify-restart";
                PerformanceOnly = args.Length > 0 && args[0] == "--performance-test";
                RadarOnly = args.Length > 0 && args[0] == "--radar-test";
                AppProfile=args.Length>0&&args[0]=="--app-profile";
                RenderProfile=args.Length>0&&args[0]=="--render-profile"||AppProfile;
                TestMode = OfflineUi || VerifyRestart || PerformanceOnly || RadarOnly || RenderProfile || (args.Length > 0 && args[0] == "--self-test");
                StartupLaunch = Array.IndexOf(args, "--startup") >= 0;
                TestDirectory = TestMode && args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "validation");
                if(storageCheck)
                {
                    DataRoot = LocalStorage.Initialize(AppDomain.CurrentDomain.BaseDirectory, null);
                    File.WriteAllText(Path.Combine(DataRoot,"STORAGE_CHECK.json"),Json.Serialize(LocalStorage.Describe(DataRoot)),new UTF8Encoding(false));
                    return 0;
                }
                bool activationCreated = false;
                bool reopen;
                int exitCode;
                using (var activation = TestMode ? null : new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEvent, out activationCreated))
                using (var mutex = new Mutex(false, TestMode ? "Local\\MEDVED_ControlCenter_Test_" + Process.GetCurrentProcess().Id : InstanceMutex))
                {
                    bool owned;
                    try { owned = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { owned = true; }
                    if (!owned)
                    {
                        if (activation != null && !StartupLaunch)
                        {
                            activation.Set();
                            if (activationCreated) ActivatePreviousVersion();
                        }
                        return 0;
                    }
                    try
                    {
                        DataRoot = LocalStorage.Initialize(AppDomain.CurrentDomain.BaseDirectory,TestMode?Path.GetFileName(TestDirectory):null);
                        LoadWebViewRuntime();
                        exitCode=Launch(activation,out reopen);
                    }
                    finally { mutex.ReleaseMutex(); }
                }
                // A retry must acquire its own mutex, not activate the closing window.
                if(reopen&&!TestMode)
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--reopen"){
                        UseShellExecute=false,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory}).Dispose();
                return exitCode;
            }
            catch (Exception ex)
            {
                if(storageCheck)return 1;
                if(DataRoot!=null)MainWindow.LogWindowError("Запуск приложения",ex);
                if (TestMode) { Directory.CreateDirectory(TestDirectory); File.WriteAllText(Path.Combine(TestDirectory, "FAILURE.txt"), ex.ToString()); }
                else MessageBox.Show("Не удалось запустить Медведь — Центр управления.\n\n" + ex.Message, "Медведь", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr handle, int message, IntPtr w, IntPtr l);
        private delegate bool EnumWindowCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
        private static void ActivatePreviousVersion()
        {
            var title = new StringBuilder(128);
            for (int attempt = 0; attempt < 20; attempt++)
            {
                bool posted = false;
                EnumWindows(delegate(IntPtr window, IntPtr ignored)
                {
                    if (GetWindowText(window, title, title.Capacity) == 0) return true;
                    string caption = title.ToString();
                    Version version;
                    if (caption==WindowTitle || !caption.StartsWith(WindowTitlePrefix, StringComparison.Ordinal) ||
                        !Version.TryParse(caption.Substring(WindowTitlePrefix.Length), out version)) return true;
                    posted = PostMessage(window, 0x8001, IntPtr.Zero, IntPtr.Zero);
                    return !posted;
                }, IntPtr.Zero);
                if (posted) return;
                Thread.Sleep(50);
            }
        }
        private static void LoadWebViewRuntime()
        {
            string nativeDirectory = Path.Combine(DataRoot, "runtime", "1.0.4258.31-x64");
            Directory.CreateDirectory(nativeDirectory);
            string loader = Path.Combine(nativeDirectory, "WebView2Loader.dll");
            EnsureWebViewLoader(loader,ResourceBytes("WebView2Loader.dll"));
            if (LoadLibrary(loader) == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            AppDomain.CurrentDomain.AssemblyResolve += ResolveWebViewAssembly;
        }
        private static Assembly ResolveWebViewAssembly(object sender,ResolveEventArgs request)
        {
            Assembly assembly;
            switch(new AssemblyName(request.Name).Name){
                case "Microsoft.Web.WebView2.Core":assembly=webViewCore.Value;break;
                case "Microsoft.Web.WebView2.WinForms":assembly=webViewForms.Value;break;
                default:return null;
            }
            return String.Equals(assembly.FullName,request.Name,StringComparison.OrdinalIgnoreCase)?assembly:null;
        }
        private static void EnsureWebViewLoader(string path,byte[] expected)
        {
            var file=new FileInfo(path);
            if(file.Exists&&file.Length==expected.Length&&File.ReadAllBytes(path).SequenceEqual(expected))return;
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stream.Write(expected,0,expected.Length);
                    stream.Flush(true);
                }
                if(file.Exists)File.Replace(temp,path,null);else File.Move(temp,path);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Launch(EventWaitHandle activation,out bool reopen)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (MainWindow form = new MainWindow())
            {
                RegisteredWaitHandle listener = activation == null ? null : form.ListenForActivation(activation);
                try { Application.Run(form); }
                finally { if (listener != null) listener.Unregister(null); }
                reopen=form.ReopenOnExit;
            }
            return Environment.ExitCode;
        }
        internal static byte[] ResourceBytes(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (MemoryStream b = new MemoryStream()) { if (s == null) throw new FileNotFoundException(name); s.CopyTo(b); return b.ToArray(); }
        }
        internal static string ResourceText(string name) { return Encoding.UTF8.GetString(ResourceBytes(name)); }
        internal static Icon ResourceIcon(int size)
        {
            using(var stream=new MemoryStream(ResourceBytes("medved.ico")))
            using(var icon=new Icon(stream,size,size))return (Icon)icon.Clone();
        }
    }

    internal sealed partial class MainWindow : Form
    {
        private WebView2 web = new WebView2();
        private readonly NotifyIcon trayIcon = new NotifyIcon();
        private readonly string configFile = Path.Combine(Program.DataRoot, "settings.json");
        private readonly string boundsFile = Path.Combine(Program.DataRoot, "window.json");
        private readonly ClockAppearance clockAppearance = new ClockAppearance(Program.DataRoot);
        private bool useTray = true, closing, readyToClose, recovered, explicitExit, confirmingExit;
        private bool changingVisibility, restoreRequested;
        private int activationQueued;
        private StartupStatus publishedStartup;
        private object config;
        private string lastSavedJson;
        private readonly SemaphoreSlim saveGate=new SemaphoreSlim(1,1);
        private readonly List<string> transportRequests = new List<string>();
        private readonly System.Windows.Forms.Timer presenceDebounce = new System.Windows.Forms.Timer { Interval = 250 };
        private IntPtr presenceNotification;
        private bool presenceReady, presenceBusy, presenceRefreshPending, presenceForcePending;
        private string lastPresenceSignature;
        private PresenceSnapshot lastPresence;
        private readonly PhysicalKeyboard physicalKeyboard;
        private readonly List<PhysicalKeyEvent> pendingKeys=new List<PhysicalKeyEvent>();
        private readonly System.Windows.Forms.Timer keyTimer=new System.Windows.Forms.Timer {Interval=16};
        private bool keyBusy,pendingKeyReset,pendingKeyLocks;
        private bool driverBusy;
        private string driverMessage;
        private readonly List<object> driverTestRequests=new List<object>();
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);

        internal MainWindow()
        {

            physicalKeyboard=new PhysicalKeyboard(QueuePhysicalKey);
            Text = Program.OfflinePerformance ? Program.WindowTitle+" — замер нагрузки" : Program.WindowTitle;
            FormBorderStyle = FormBorderStyle.None;
            Padding = new Padding(6);
            BackColor = Color.FromArgb(15, 16, 17);
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(1280, 800); MinimumSize = new Size(960, 600);
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Program.ResourceIcon(48);
            if (Program.TestMode&&!Program.RenderProfile) { ShowInTaskbar = false; Opacity = 0; }
            else RestoreBoundsFromDisk();
            web.Dock = DockStyle.Fill; web.DefaultBackgroundColor = BackColor; Controls.Add(web);
            PrepareInterfaceSurface();
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Открыть MEDVED", null, delegate { RestoreWindow(); });
            menu.Items.Add("Выход", null, delegate { explicitExit = true; Close(); });
            trayIcon.Text = "Медведь — Центр управления"; trayIcon.Icon = Program.ResourceIcon(16); trayIcon.ContextMenuStrip = menu;
            trayIcon.DoubleClick += delegate { RestoreWindow(); };
            VisibleChanged+=delegate{if(!Disposing&&!IsDisposed)UpdatePhysicalCapture();};
            FormWindowState previousWindowState=WindowState;
            Resize += delegate
            {
                bool wasMinimized=previousWindowState==FormWindowState.Minimized;
                bool restored=wasMinimized&&WindowState!=FormWindowState.Minimized;
                previousWindowState=WindowState;
                MaximizedBounds = Screen.FromControl(this).WorkingArea;
                if (WindowState == FormWindowState.Minimized)
                {
                    if(interfaceUsable&&useTray&&!Program.TestMode)HideToTray();
                }
                if(Visible&&wasMinimized!=(WindowState==FormWindowState.Minimized))UpdatePhysicalCapture();
                if(restored&&!changingVisibility)ReopenSoftwareUpdateNotice();
            };
            Load += OnFirstLoad;
            Activated += async delegate {
                if (interfaceUsable && !Program.TestMode && !closing) {
                    QueueKeyLockRefresh();
                    await PublishStartupStatus();
                }
            };
            presenceDebounce.Tick += async delegate { presenceDebounce.Stop(); await RefreshPresence(false); };

            keyTimer.Tick += async delegate { keyTimer.Stop();await FlushPhysicalKeys(); };
            FormClosing += OnClosing;
            FormClosed += delegate {
                if(startupAttempt!=null)startupAttempt.Ready.TrySetCanceled();
                Firmware.GmsNativeSession.Released=null;
                DisposeSoftwareUpdates();
                DisposeService();
                clockAppearance.Dispose();
                presenceDebounce.Dispose();

                keyTimer.Dispose();physicalKeyboard.Dispose();
                if (presenceNotification != IntPtr.Zero) UsbPresence.UnregisterDeviceNotification(presenceNotification);
                trayIcon.Visible = false;var trayImage=trayIcon.Icon;trayIcon.Dispose();trayImage.Dispose();Icon.Dispose();web.Dispose();
            };
        }
        private async void OnFirstLoad(object sender, EventArgs e)
        {
            Load -= OnFirstLoad;
            await Task.Yield();
            await Initialize();
        }
        internal RegisteredWaitHandle ListenForActivation(EventWaitHandle activation)
        {
            // Create the UI handle before the wait can consume an early request.
            if (Handle == IntPtr.Zero) throw new InvalidOperationException("Не удалось создать окно приложения.");
            return ThreadPool.RegisterWaitForSingleObject(activation, delegate
            {
                if (Interlocked.Exchange(ref activationQueued, 1) != 0) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        Interlocked.Exchange(ref activationQueued, 0);
                        RestoreWindow();
                    }));
                }
                catch (InvalidOperationException) { Interlocked.Exchange(ref activationQueued, 0); }
            }, null, Timeout.Infinite, false);
        }
        private async Task RefreshPresence(bool force)
        {
            if (!presenceReady || closing) return;
            presenceRefreshPending = true;
            presenceForcePending |= force;
            if (presenceBusy) return;
            presenceBusy = true;
            try
            {
                while (presenceRefreshPending && !closing)
                {
                    presenceRefreshPending = false;
                    bool publish = presenceForcePending;
                    presenceForcePending = false;
                    PresenceSnapshot snapshot = await Task.Run(delegate { return UsbPresence.Capture(); });
                    if (closing || IsDisposed) return;
                    if (presenceRefreshPending) {
                        presenceForcePending |= publish;
                        continue;
                    }
                    lastPresence = snapshot;
                    ObserveNumMacroRelay();
                    if (snapshot.ok && serviceTransport != null)
                        serviceTransport.Controller.HostNumPresence(snapshot.num);
                    string signature = snapshot.Signature;
                    if (publish || signature != lastPresenceSignature)
                    {
                        await web.ExecuteScriptAsync("window.__nativePresence(" + Program.Json.Serialize(snapshot) + ")");
                        lastPresenceSignature = signature;
                        QueueKeyLockRefresh();
                    }
                }
            }
            catch (Exception ex) { if (!closing) LogWindowError("USB",ex); }
            finally { presenceBusy = false; }
        }
        private void QueuePhysicalKey(PhysicalKeyEvent key)
        {
            if(Program.TestMode||closing||!presenceReady||!CanPaintPhysicalKeys)return;
            if(key.code=="CapsLock"||key.code=="NumLock")pendingKeyLocks=true;
            EnqueuePhysicalKey(key);
        }
        private void QueueKeyLockRefresh()
        {
            if(Program.TestMode||closing||!presenceReady||!CanPaintPhysicalKeys)return;
            pendingKeyLocks=true;
            if(!keyBusy)keyTimer.Start();
        }
        private void EnqueuePhysicalKey(PhysicalKeyEvent key)
        {
            pendingKeys.Add(key);
            if(pendingKeys.Count>4096){pendingKeys.Clear();pendingKeyReset=true;}
            if(!keyBusy)keyTimer.Start();
        }
        private bool CanPaintPhysicalKeys { get { return interfaceUsable && Visible && WindowState != FormWindowState.Minimized; } }
        private void UpdatePhysicalCapture()
        {
            if(!presenceReady||Program.OfflineUi||closing)return;
            bool visible=CanPaintPhysicalKeys;
            if(visible&&physicalKeyboard.Registered)return;
            if(!visible)ResetPhysicalPreview();
            bool ok=visible?physicalKeyboard.Start(Handle):physicalKeyboard.Stop();
            if(!ok)LogWindowError("Ввод клавиатуры",new IOException(physicalKeyboard.Error));
            else if(visible){pendingKeyReset=true;QueueKeyLockRefresh();}
        }
        private void ResetPhysicalPreview()
        {
            keyTimer.Stop();pendingKeys.Clear();pendingKeyReset=true;
        }
        private async Task FlushPhysicalKeys()
        {
            if(closing||keyBusy||!CanPaintPhysicalKeys||web.CoreWebView2==null||(pendingKeys.Count==0&&!pendingKeyReset&&!pendingKeyLocks))return;
            keyBusy=true;
            bool delivered=false;
            try
            {
                bool reset=pendingKeyReset;
                PhysicalKeyEvent[] keys=reset?physicalKeyboard.Held():pendingKeys.ToArray();
                int locks=pendingKeyLocks?((Control.IsKeyLocked(Keys.CapsLock)?1:0)|(Control.IsKeyLocked(Keys.NumLock)?2:0)):-1;
                pendingKeys.Clear();pendingKeyReset=pendingKeyLocks=false;
                await web.ExecuteScriptAsync("window.__nativeKeyBatch&&window.__nativeKeyBatch("+Program.Json.Serialize(keys)+","+(reset?"true":"false")+","+locks.ToString(System.Globalization.CultureInfo.InvariantCulture)+")");
                delivered=true;
            }
            catch(Exception){pendingKeys.Clear();pendingKeyLocks=pendingKeyReset=true;}
            finally{keyBusy=false;if(delivered&&!closing&&CanPaintPhysicalKeys&&(pendingKeys.Count>0||pendingKeyReset||pendingKeyLocks))keyTimer.Start();}
        }
        private async Task RefreshDriverStatus(string message)
        {
            DriverSetupStatus status=DriverSetup.Capture(Program.DataRoot);
            status.busy=driverBusy;if(message!=null)driverMessage=message;if(driverMessage!=null)status.message=driverMessage;
            if(!closing&&!IsDisposed)await web.ExecuteScriptAsync("window.__nativeDriverSetup("+Program.Json.Serialize(status)+")");
        }
        private async Task InstallDrivers(int selection)
        {
            if(driverBusy||FirmwareBusy||firmwareBoot!=null)return;
            if(!Program.TestMode)driverBusy=true;
            string completedMessage=null;
            try
            {
                if(!Program.TestMode)await web.ExecuteScriptAsync("window.__nativeDriverSetup({busy:true})");
                DriverSetupStatus status=DriverSetup.Capture(Program.DataRoot);
                string error=DriverSetup.CheckSelection(status,selection,lastPresence!=null&&lastPresence.ok&&lastPresence.kd);
                if(Program.TestMode)
                {
                    driverTestRequests.Add(new {selection,preflightAllowed=error==null,error,dryRun=true});
                    await RefreshDriverStatus(error??"Проверка кнопки пройдена. Установка в тестовом режиме не выполняется.");return;
                }
                if(error!=null)completedMessage=error;
                else
                {
                    await RefreshDriverStatus("Идёт установка…");
                    DriverInstallResult result=await DriverSetup.Install(Program.DataRoot,selection);
                    completedMessage=result.message+" Результат: "+Path.Combine(Program.DataRoot,"driver-setup",result.nonce,"RESULT.json");
                }
            }
            catch(System.ComponentModel.Win32Exception ex){completedMessage=ex.NativeErrorCode==1223?"Запрос прав администратора отменён. Компоненты не устанавливались.":"Не удалось запустить установку: "+ex.Message;}
            catch(Exception ex){completedMessage="Установка не завершена: "+ex.Message;}
            finally{if(!Program.TestMode){driverBusy=false;if(firmwareNumCaptureDirty)StartNumFirmwareCapture();}}
            await RefreshDriverStatus(completedMessage);
        }
        private void RestoreWindow()
        {
            if(closing||readyToClose||IsDisposed||changingVisibility)return;
            restoreRequested=true;
            changingVisibility=true;
            try
            {
                bool restoring=!Visible||WindowState==FormWindowState.Minimized;
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                if(!Visible)Show();
                web.Visible=true;
                trayIcon.Visible=false;
                if(restoring){pendingKeys.Clear();pendingKeyReset=true;QueueKeyLockRefresh();ReopenSoftwareUpdateNotice();}
                Activate();SetForegroundWindow(Handle);
            }
            finally{changingVisibility=false;}
        }
        private void HideToTray()
        {
            if(closing||changingVisibility||!Visible)return;
            changingVisibility=true;
            try
            {
                trayIcon.Visible=true;
                web.Visible=false;
                Hide();
            }
            finally{changingVisibility=false;}
        }
        private void RestoreBoundsFromDisk()
        {
            try
            {
                if (!File.Exists(boundsFile)) return;
                var b = Program.Json.Deserialize<Dictionary<string, int>>(LocalStorage.ReadSettingsText(boundsFile,4096));
                Rectangle r = new Rectangle(b["x"], b["y"], Math.Max(960, b["width"]), Math.Max(600, b["height"]));
                foreach (Screen screen in Screen.AllScreens) if (Rectangle.Intersect(screen.WorkingArea, r).Width >= 120 && Rectangle.Intersect(screen.WorkingArea, r).Height >= 120) { StartPosition = FormStartPosition.Manual; Bounds = r; break; }
            }
            catch { /* Invalid window placement falls back to centered. */ }
        }
        private StartupStatus StartupState()
        {
            return Program.TestMode ? new StartupStatus(false, null) : WindowsStartup.Read(Application.ExecutablePath);
        }
        private async Task PublishStartupStatus()
        {
            StartupStatus status=null;
            try
            {
                status=StartupState();
                if(publishedStartup!=null&&publishedStartup.Enabled==status.Enabled&&publishedStartup.Error==status.Error)return;
                publishedStartup=status;
                await web.ExecuteScriptAsync("window.__nativeSettingResult&&window.__nativeSettingResult(" +
                    (status.Enabled ? "true" : "false") + "," + Program.Json.Serialize(status.Error) + ",false)");
            }
            catch (Exception) { if(publishedStartup==status)publishedStartup=null; }
        }
        private void LoadConfig()
        {
            foreach (string path in new[] { configFile, configFile + ".bak" })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    string text=LocalStorage.ReadSettingsText(path,Program.Json.MaxJsonLength);
                    var value = Program.Json.Deserialize<Dictionary<string, object>>(text);
                    if (value == null || !value.ContainsKey("schema") || Convert.ToInt32(value["schema"]) != 1) continue;
                    config=value;
                    recovered=path!=configFile;
                    lastSavedJson=recovered?null:text;
                    return;
                }
                catch { /* Try backup without replacing the damaged original. */ }
            }
        }
        private static string StorePreviewResource(string uri)
        {
            switch (uri)
            {
                case "https://medved.local/store/bear.html": return "bear.html";
                case "https://medved.local/store/base.html": return "base.html";
                case "https://medved.local/store/clock.html": return "clock.html";
                case "https://medved.local/store/clock.html?movieProfiles=1": return "clock.html";
                case "https://medved.local/store/daisy.html": return "daisy.html";
                case "https://medved.local/store/animation.html": return "animation.html";
                case "https://medved.local/store/theme-export.js": return "theme-export.js";
                default: return null;
            }
        }
        private static readonly Regex StoreFontUrl = new Regex(
            @"\Ahttps://medved\.local/store/fonts/(clock-font-(?:(?:0[0-9]|1[0-2])\.otf|(?:1[3-9]|20)\.ttf))\z");
        private static Stream OpenStoreResource(string fileName, bool font)
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources");
            string store = Path.Combine(root, "Store");
            string directory = font ? Path.Combine(store, "Fonts") : store;
            string path = Path.Combine(directory, fileName);
            try
            {
                foreach (string part in new[] { root, store, directory, path })
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) return null;
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
        private static void ObserveStartupFailure(Task opening)
        {
            opening.ContinueWith(task=>LogWindowError("WebView",task.Exception),
                CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
        }
        private static readonly object errorLogLock=new object();
        internal static void LogWindowError(string operation,Exception error)
        {
            try{
                lock(errorLogLock){
                    string path=Path.Combine(Program.DataRoot,"errors.log");
                    if(File.Exists(path)&&new FileInfo(path).Length>=512*1024){
                        if(File.Exists(path+".1"))File.Replace(path,path+".1",null);
                        else File.Move(path,path+".1");
                    }
                    File.AppendAllText(path,DateTimeOffset.Now.ToString("O")+" "+Program.WindowTitle+" | "+operation+Environment.NewLine+error+Environment.NewLine);
                }
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
        private async Task InitializeDeviceServices()
        {
            presenceReady=true;
            try
            {
                StartService();
                presenceNotification=UsbPresence.Subscribe(Handle);
                if(presenceNotification==IntPtr.Zero)
                    LogWindowError("USB",new IOException("Device notifications unavailable; periodic polling is disabled."));
                UpdatePhysicalCapture();
                await Task.WhenAll(RefreshPresence(true),RefreshDriverStatus(null));
            }
            catch(Exception ex)
            {
                if(Program.TestMode)throw;
                if(!closing)LogWindowError("Инициализация устройств",ex);
            }
        }
        private async Task InitializeInterface(WebView2 view,StartupAttempt attempt,CancellationToken cancellation)
        {
            var options = new CoreWebView2EnvironmentOptions();
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Program.DataRoot, "browser"), options);
            cancellation.ThrowIfCancellationRequested();
            if(!IsCurrentStartup(attempt))return;
            if(!LocalStorage.SamePath(environment.UserDataFolder,Path.Combine(Program.DataRoot,"browser")))throw new IOException("Папка данных интерфейса должна находиться рядом с приложением.");
            await view.EnsureCoreWebView2Async(environment);
            cancellation.ThrowIfCancellationRequested();
            if(!IsCurrentStartup(attempt))return;
            CoreWebView2 core=view.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.PermissionRequested += delegate(object s, CoreWebView2PermissionRequestedEventArgs e) { e.State = CoreWebView2PermissionState.Deny; };
            core.NewWindowRequested += delegate(object s, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
            core.ProcessFailed += delegate(object s, CoreWebView2ProcessFailedEventArgs e) {InterfaceProcessFailed(attempt,e);};
            core.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs e) {
                if (Program.TestMode) File.AppendAllText(Path.Combine(Program.DataRoot, "navigation.log"), "Starting: " + e.Uri.Substring(0, Math.Min(80, e.Uri.Length)) + Environment.NewLine);
                if (!IsCurrentStartup(attempt)||e.Uri!=InterfaceUri) {e.Cancel=true;return;}
                attempt.Navigation=e.NavigationId;
                clockAppearance.ResetTransfers();
            };
            core.NavigationCompleted += delegate(object s, CoreWebView2NavigationCompletedEventArgs e) {
                if (Program.TestMode) File.AppendAllText(Path.Combine(Program.DataRoot, "navigation.log"), "Completed: " + e.IsSuccess + " " + e.WebErrorStatus + Environment.NewLine);
                if(!IsCurrentStartup(attempt)||attempt.Navigation!=e.NavigationId||attempt.Ready.Task.IsCompleted)return;
                if(!e.IsSuccess){attempt.Fail(new IOException("Не удалось загрузить интерфейс: "+e.WebErrorStatus));return;}
                attempt.DocumentLoaded=true;
                attempt.CompleteIfReady();
            };
            core.FrameNavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs e) {
                if (e.Uri != "about:blank" && StorePreviewResource(e.Uri) == null) e.Cancel = true;
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += async delegate(object s, CoreWebView2WebResourceRequestedEventArgs e)
            {
                if(!IsCurrentStartup(attempt))return;
                if(e.Request.Uri==InterfaceUri&&e.Request.Method=="GET"&&e.ResourceContext==CoreWebView2WebResourceContext.Document)
                {
                    e.Response=environment.CreateWebResourceResponse(new MemoryStream(interfaceHtml,false),200,"OK",
                        "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
                    return;
                }
                // Embedded artwork served in memory; this URL never accesses a network server.
                if(e.Request.Uri=="https://medved.local/brand.png")
                {
                    e.Response=environment.CreateWebResourceResponse(new MemoryStream(Program.ResourceBytes("medved-logo.png")),200,"OK","Content-Type: image/png\r\nCache-Control: max-age=31536000, immutable");
                    return;
                }
                if(e.Request.Uri.StartsWith("https://medved.local/animation/",StringComparison.Ordinal))
                {
                    var deferral=e.GetDeferral();
                    try{
                        Stream image=e.Request.Method=="GET"?await AnimationResourceAsync(e.Request.Uri):null;
                        if(closing){if(image!=null)image.Dispose();return;}
                        e.Response=image==null?environment.CreateWebResourceResponse(new MemoryStream(),404,"Not Found","Content-Type: text/plain"):
                            environment.CreateWebResourceResponse(image,200,"OK","Content-Type: image/png\r\nCache-Control: max-age=31536000, immutable\r\nX-Content-Type-Options: nosniff");
                    }catch(Exception){
                        if(!closing)e.Response=environment.CreateWebResourceResponse(new MemoryStream(),404,"Not Found","Content-Type: text/plain");
                    }finally{try{deferral.Complete();}catch(ObjectDisposedException){}}
                    return;
                }
                string previewResource = StorePreviewResource(e.Request.Uri);
                if (previewResource != null)
                {
                    Stream preview = e.Request.Method == "GET" ? OpenStoreResource(previewResource, false) : null;
                    e.Response = preview == null
                        ? environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Content-Type: text/plain")
                        : environment.CreateWebResourceResponse(preview, 200, "OK",
                            (previewResource.EndsWith(".js",StringComparison.Ordinal) ? "Content-Type: text/javascript" : "Content-Type: text/html") +
                            "; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n" +
                            "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline' https://medved.local/store/theme-export.js; style-src 'unsafe-inline'; img-src data: blob: https://medved.local/animation/; font-src data: https://medved.local; base-uri 'none'; form-action 'none'"+
                            (previewResource=="animation.html"?"; frame-src https://medved.local/store/clock.html":""));
                    return;
                }
                if (e.Request.Uri.StartsWith("https://medved.local/store/fonts/", StringComparison.Ordinal))
                {
                    Match match = StoreFontUrl.Match(e.Request.Uri);
                    string file = match.Success ? match.Groups[1].Value : null;
                    Stream font = file != null && e.Request.Method == "GET" ? OpenStoreResource(file, true) : null;
                    e.Response = font == null
                        ? environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Content-Type: text/plain")
                        : environment.CreateWebResourceResponse(font, 200, "OK",
                            "Content-Type: font/" + Path.GetExtension(file).Substring(1) +
                            "\r\nAccess-Control-Allow-Origin: null\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
                    return;
                }
                if (e.Request.Uri.StartsWith(ClockAppearance.AssetUrlPrefix, StringComparison.Ordinal))
                {
                    Stream asset = e.Request.Method == "GET" ? clockAppearance.OpenAsset(e.Request.Uri) : null;
                    e.Response = asset == null
                        ? environment.CreateWebResourceResponse(new MemoryStream(), 404, "Not Found", "Content-Type: text/plain")
                        : environment.CreateWebResourceResponse(asset, 200, "OK",
                            "Content-Type: application/octet-stream\r\nAccess-Control-Allow-Origin: null\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
                    return;
                }
                if (e.Request.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) || e.Request.Uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                { if(Program.TestMode)transportRequests.Add(e.Request.Uri); e.Response = environment.CreateWebResourceResponse(new MemoryStream(), 403, "Offline", "Content-Type: text/plain"); }
            };
            core.WebMessageReceived += delegate(object s,CoreWebView2WebMessageReceivedEventArgs e){
                if(IsCurrentStartup(attempt))OnMessage(attempt,e);
            };
            StartupStatus startup = StartupState();
            publishedStartup=startup;
            string init = "window.__nativeConfig=" + Program.Json.Serialize(config) + ";window.__nativeTestMode="+(Program.TestMode?"true":"false")+";window.__nativeStartup=" + (startup.Enabled ? "true" : "false") + ";window.__nativeStartupError=" + Program.Json.Serialize(startup.Error) + ";window.__nativeRecovery=" + (recovered ? "true" : "false") + ";window.__uiErrors=[];window.addEventListener('error',e=>window.__uiErrors.push(e.message));window.addEventListener('unhandledrejection',e=>window.__uiErrors.push(String(e.reason)));";
            init += "window.__nativeClockAppearance=" + Program.Json.Serialize(clockAppearance.Snapshot()) + ";";
            await core.AddScriptToExecuteOnDocumentCreatedAsync("if(window.top===window&&window.location.href===" +
                Program.Json.Serialize(InterfaceUri) + "){" + init + "}");
            cancellation.ThrowIfCancellationRequested();
            if(!IsCurrentStartup(attempt))return;
            attempt.Navigating.TrySetResult(true);
            core.Navigate(InterfaceUri);
            await attempt.Ready.Task;
        }
        private async Task SaveConfig(object data)
        {
            NormalizeNumModelConfig(data);NormalizeMacro20Config(data);
            string json = Program.Json.Serialize(data);
            if (json.Length > 6 * 1024 * 1024) throw new InvalidDataException("Settings exceed 6 MB");
            await saveGate.WaitAsync();
            try
            {
                if(json!=lastSavedJson||!File.Exists(configFile))
                {
                    await Task.Run(delegate {
                        string temp=configFile+".tmp";
                        File.WriteAllText(temp,json,new UTF8Encoding(false));
                        if(File.Exists(configFile))File.Replace(temp,configFile,recovered?null:configFile+".bak");
                        else File.Move(temp,configFile);
                    });
                    lastSavedJson=json;
                    recovered=false;
                }
            }
            finally{saveGate.Release();}
            config = data;
            ObserveNumMacroRelay();
        }
        private async void OnMessage(StartupAttempt attempt,CoreWebView2WebMessageReceivedEventArgs e)
        {
            string command=null;
            try
            {
                if(e.Source!=InterfaceUri)return;
                string json=e.WebMessageAsJson;
                // A file picker or confirmation may run its own message loop. Leave
                // the WebView2 callback before dispatching commands on the UI thread.
                await Task.Yield();
                if(!IsCurrentStartup(attempt))return;
                var message = Program.Json.Deserialize<Dictionary<string, object>>(json);
                command = message["command"] as string;
                if(command=="ready"){InterfaceReady(message);return;}
                if(!interfaceUsable){
                    if(command=="startupError"&&!startedSession&&startupAttempt!=null){
                        object raw;
                        string error=message.TryGetValue("error",out raw)?raw as string:null;
                        startupAttempt.Fail(new InvalidDataException(String.IsNullOrEmpty(error)?"Не удалось запустить страницу.":error));
                    }else if(command=="save"&&startupAttempt!=null&&startupAttempt.Page!=null)
                        startupAttempt.PendingSettings=message["data"];
                    return;
                }
                switch (command)
                {
                    case "save": if(!closing)await SaveConfig(message["data"]); break;
                    case "screenAnimation": AnimationFromUi(message);break;
                    case "storeThemePrepare": PrepareStoreThemeFromUi(message);break;
                    case "storeThemeInstall": InstallStoreThemeFromUi(message);break;
                    case "chooseKdGame": await ChooseKdGameFromUi(message);break;
                    case "selectCatalogGame": await SelectCatalogGameFromUi(message);break;
                    case "chooseLocalGame": await ChooseLocalGameFromUi();break;
                    case "installKdGame": await InstallKdGameFromUi();break;
                    case "storeClockValue":
                    case "storeClockBegin":
                    case "storeClockChunk":
                    case "storeClockFinish":
                    case "storeClockClear":
                    case "storeClockReset":
                        object result = clockAppearance.Handle(command, message);
                        if (result != null)
                            await web.ExecuteScriptAsync("window.__storeClockSaved&&window.__storeClockSaved(" + Program.Json.Serialize(result) + ")");
                        break;
                    case "lightingSet": SetLightingFromUi(message);break;
                    case "lightingRefresh": RefreshLightingFromUi();break;
                    case "fnSave": SaveFnFromUi(message);break;
                    case "rgbSave": SaveRgbFromUi(message);break;
                    case "rgbSelect": SelectRgbFromUi(message);break;
                    case "rgbLevels": RgbLevelsFromUi(message);break;
                    case "numModel": await SelectNumModelFromUi(message);break;
                    case "numInputRead": await NumInputFromUi(message,"read");break;
                    case "numInputWrite": await NumInputFromUi(message,"write");break;
                    case "softwareUpdates": await SoftwareUpdatesFromUi(message);break;
                    case "systemSettings": await SystemSettingsFromUi(message);break;
                    case "kdKeyRemapRead": await KdKeyRemapFromUi(message,"read");break;
                    case "kdKeyRemapWrite": await KdKeyRemapFromUi(message,"write");break;
                    case "numRgbRead": await NumRgbFromUi(message,"read");break;
                    case "numRgbSave": await NumRgbFromUi(message,"save");break;
                    case "numRgbMirror": await NumRgbFromUi(message,"mirror");break;
                    case "numRgbSelect": await NumRgbFromUi(message,"select");break;
                    case "numRgbLevels": await NumRgbFromUi(message,"levels");break;
                    case "numWindowsMode": await NumWindowsFromUi(message,"mode");break;
                    case "numWindowsBrightness": await NumWindowsFromUi(message,"brightness");break;
                    case "numWindowsRefresh": await NumWindowsFromUi(message,"read");break;
                    case "windowsBrightness": WindowsBrightnessFromUi(message);break;
                    case "windowsAppearance": WindowsAppearanceFromUi(message);break;
                    case "clockSync": RequestClockFromUi();break;
                    case "lcdMedia": MediaFromUi(message);break;
                    case "macro20": await Macro20FromUi(message);break;
                    case "firmwareChoose": await ChooseFirmwareFromUi(message);break;
                    case "firmwareCatalogSelect": await SelectCatalogFirmwareFromUi(message);break;
                    case "firmwareLocalChoose": await ChooseLocalFirmwareFromUi(message);break;
                    case "firmwareStatus": numRgbReadPending=true;await RefreshFirmwareStatus(message);break;
                    case "firmwareAction": await FirmwareActionFromUi(message);break;
                    case "kdDetect": await DetectKdFromUi();break;
                    case "kdDetectionStatus": await PublishKdDetection();break;
                    case "driverStatus": if(!Program.OfflineUi&&!driverBusy)await RefreshDriverStatus(null);break;
                    case "installDrivers": if(!Program.OfflineUi&&message.ContainsKey("selection")&&message["selection"] is int)await InstallDrivers((int)message["selection"]);break;
                    case "minimize": WindowState = FormWindowState.Minimized; break;
                    case "maximize": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
                    case "close": Close(); break;
                    case "tray":
                        useTray = Convert.ToBoolean(message["enabled"]);
                        if (!useTray && !Visible) RestoreWindow();
                        else if (useTray && WindowState == FormWindowState.Minimized && !Program.TestMode) HideToTray();
                        break;
                    case "drag": ReleaseCapture(); SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero); break;
                    case "startup":
                        StartupStatus actual = Program.TestMode ? new StartupStatus(false, "Автозапуск не изменяется в режиме проверки.") :
                            WindowsStartup.Set(Application.ExecutablePath, Convert.ToBoolean(message["enabled"]));
                        await web.ExecuteScriptAsync("window.__nativeSettingResult(" + (actual.Enabled ? "true" : "false") + "," + Program.Json.Serialize(actual.Error) + ",true)");
                        publishedStartup=actual;
                        break;
                }
            }
            catch (Exception ex)
            {
                LogWindowError("Команда интерфейса "+command,ex);
                if(IsCurrentStartup(attempt)&&interfaceUsable)ShowCommandError(command,ex);
            }
            finally{if(interfaceUsable&&IsCurrentStartup(attempt))ConsiderSoftwareUpdateInstall();}
        }
        private async void ShowCommandError(string command,Exception error)
        {
            try {
                string feedback=command=="save"?"window.__saveFailed&&window.__saveFailed()":
                    "toast("+Program.Json.Serialize("Не удалось выполнить действие. "+error.Message)+")";
                await web.ExecuteScriptAsync(feedback);
            }
            catch { /* The browser may already be closing. */ }
        }
        private async void OnClosing(object sender, FormClosingEventArgs e)
        {
            // A committed NUM stream must finish before an ordinary shutdown.
            // Otherwise wait for confirmed WM_ENDSESSION as before.
            if(e.CloseReason==CloseReason.WindowsShutDown){
                if(NumFirmwareCritical)e.Cancel=true;
                else StopSoftwareUpdates();
                return;
            }
            if (readyToClose) return;
            if(!startedSession){closing=true;return;}
            e.Cancel = true;if (closing || confirmingExit) return;
            CloseAction action = softwareUpdateRestart||!interfaceUsable||retryingSession?CloseAction.Exit:DesktopLifetime.Decide(e.CloseReason == CloseReason.UserClosing,
                useTray, explicitExit, Program.TestMode);
            explicitExit = false;
            if (action == CloseAction.HideToTray) { HideToTray(); return; }
            if(FirmwareBusy||driverBusy){
                softwareUpdateRestart=false;
                string message=FirmwareBusy?"Дождитесь завершения операции с прошивкой":"Дождитесь завершения установки компонентов";
                if(interfaceUsable)await web.ExecuteScriptAsync("toast("+Program.Json.Serialize(message)+")");
                else MessageBox.Show(this,message,"Медведь",MessageBoxButtons.OK,MessageBoxIcon.Information);
                return;
            }
            if(softwareUpdateRestart&&(softwareUpdateRecording||SoftwareUpdateDeviceBusy)){softwareUpdateRestart=false;return;}
            if (action == CloseAction.ConfirmExit)
            {
                confirmingExit = true;
                DialogResult answer;
                try { answer = MessageBox.Show(this, DesktopLifetime.ExitMessage, "Выход из Центра управления",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2); }
                finally { confirmingExit = false; }
                if (answer != DialogResult.Yes) return;
            }
            StopSoftwareUpdates();
            closing=true;
            if(!physicalKeyboard.Stop())LogWindowError("Закрытие ввода клавиатуры",new IOException(physicalKeyboard.Error));
            bool updateDrainOk=true;
            try{await PauseNumMacroRelay(true);}
            catch(Exception ex){updateDrainOk=false;LogWindowError("Закрытие сеанса NumPad",ex);}
            Task clockPending = clockAppearance.Pending;
            if (!clockPending.IsCompleted&&await Task.WhenAny(clockPending, Task.Delay(20000))!=clockPending)updateDrainOk=false;
            if(clockPending.IsFaulted||clockPending.IsCanceled)updateDrainOk=false;
            StopService();
            if(serviceTransport!=null&&await Task.WhenAny(serviceTransport.ClosedTask,Task.Delay(1500))!=serviceTransport.ClosedTask)
            {
                serviceTransport.AbortClose();updateDrainOk=false;
                try{File.AppendAllText(Path.Combine(Program.DataRoot,"errors.log"),"LCD session close: HID drain timed out."+Environment.NewLine);}catch(IOException){}
            }
            presenceDebounce.Stop();
            keyTimer.Stop();physicalKeyboard.Reset();pendingKeys.Clear();
            try
            {
                if (interfaceUsable && web.CoreWebView2 != null)
                {
                    Task<string> pending = web.ExecuteScriptAsync("window.__desktop && window.__desktop.canSaveData ? window.__desktop.exportData() : null");
                    if (await Task.WhenAny(pending, Task.Delay(2000)) == pending)
                    { string json = await pending; if (json != "null") await SaveConfig(Program.Json.DeserializeObject(json));
                        else if(softwareUpdateRestart)throw new IOException("Настройки не подтверждены; обновление не будет установлено."); }
                    else if(softwareUpdateRestart)throw new IOException("Не удалось дождаться сохранения настроек; обновление не будет установлено.");
                }
                else if(softwareUpdateRestart)throw new IOException("Интерфейс недоступен; обновление не будет установлено.");
                Rectangle r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                File.WriteAllText(boundsFile, Program.Json.Serialize(new { x = r.X, y = r.Y, width = r.Width, height = r.Height }));
                if(softwareUpdateRestart){
                    if(!updateDrainOk)throw new IOException("Закрытие текущих операций не подтверждено; обновление не будет установлено.");
                    SoftwareUpdateInstaller.Arm(softwareUpdatePlan);
                }
            }
            catch (Exception ex) {
                LogWindowError("Закрытие приложения",ex);
                if(softwareUpdateRestart)MessageBox.Show(this,"Обновление не установлено."+Environment.NewLine+ex.Message,"Обновление ПО",MessageBoxButtons.OK,MessageBoxIcon.Error);
            }
            ReopenOnExit=retryingSession&&!softwareUpdateRestart&&updateDrainOk;
            readyToClose = true;Close();
        }
        protected override void WndProc(ref Message m)
        {
            ServiceWindowMessage(ref m);
            const int hitTest = 0x84;
            if(physicalKeyboard!=null&&physicalKeyboard.Registered&&!closing&&CanPaintPhysicalKeys)
            {
                if(m.Msg==0xFF){try{physicalKeyboard.Read(m.LParam);}catch(Exception){physicalKeyboard.Reset();}}
                if(m.Msg==0xFE&&m.WParam.ToInt32()==2)physicalKeyboard.Remove(m.LParam);
                if((m.Msg==0x2B1&&(m.WParam.ToInt32()==7||m.WParam.ToInt32()==8))||
                    (m.Msg==0x218&&(m.WParam.ToInt32()==4||m.WParam.ToInt32()==7||m.WParam.ToInt32()==18)))physicalKeyboard.Reset();
            }
            if (m.Msg == 0x219 && presenceReady && !closing)
            {
                int reason = m.WParam.ToInt32();
                if (reason == 7 || reason == 0x8000 || reason == 0x8004) { presenceDebounce.Stop();presenceDebounce.Start(); }
            }
            if (m.Msg == 0x218 && presenceReady && !closing) { presenceDebounce.Stop();presenceDebounce.Start(); }
            if(m.Msg==0x218&&(m.WParam.ToInt32()==7||m.WParam.ToInt32()==18))SoftwareUpdatesResumed();
            if(m.Msg==0x1e||m.Msg==0x1a)SoftwareUpdatesResumed();
            if (m.Msg == 0x8001) { RestoreWindow(); return; }
            if (m.Msg == hitTest && WindowState == FormWindowState.Normal)
            {
                Point p = PointToClient(new Point((short)((long)m.LParam & 0xffff), (short)(((long)m.LParam >> 16) & 0xffff)));
                const int border = 6;
                bool left = p.X < border, right = p.X >= ClientSize.Width - border, top = p.Y < border, bottom = p.Y >= ClientSize.Height - border;
                int hit = top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 : left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 0;
                if (hit != 0) { m.Result = new IntPtr(hit); return; }
            }
            base.WndProc(ref m);
        }
        private async Task OfflineUiChecks()
        {
            var rows=new List<object>();
            ClientSize=new Size(1440,900);
            for(int profile=1;profile<=3;profile++)
            {
                await web.ExecuteScriptAsync("navigate('home');setProfile("+profile+")");
                await Task.Delay(150);
                object state=Program.Json.DeserializeObject(await web.ExecuteScriptAsync("({profile:state.profile,view:state.view,errors:window.__uiErrors,gpu:window.__gpuPreview.status()})"));
                var values=(Dictionary<string,object>)state;
                if(Convert.ToInt32(values["profile"])!=profile||((System.Collections.ICollection)values["errors"]).Count!=0)throw new Exception("Offline profile render failed");
                rows.Add(state);await CaptureTestPreview("OFFLINE_PROFILE_"+profile+".png");
            }
            foreach(string view in new[]{"keys","macros","display","firmware","settings","shop"})
            {
                await web.ExecuteScriptAsync("navigate("+Program.Json.Serialize(view)+")");await Task.Delay(100);
                await CaptureTestPreview("OFFLINE_"+view+".png");
            }
            await web.ExecuteScriptAsync("navigate('firmware')");
            bool firmwareButtons=Program.Json.Deserialize<bool>(await web.ExecuteScriptAsync("[['chooseFw','Выбрать образ'],['bootFw','Перейти в boot'],['cleanFw','Полностью очистить'],['flashFw','Прошить'],['checkFw','Обновить']].every(([id,label])=>document.getElementById(id)?.textContent===label)&&['bootFw','cleanFw','flashFw','checkFw'].every(id=>document.getElementById(id).disabled)"));
            string tabScript=@"(()=>{
                const check={};
                check.settingsHidden=!document.querySelector('.sidebar [data-view=""settings""]');
                document.querySelector('.sidebar [data-view=""firmware""]').click();
                check.firmware=state.view==='firmware'&&!!document.getElementById('chooseFw');
                const catalogButtons=Array.from(document.querySelectorAll('#firmwareUpdatesCard [data-update-action]'));
                const expected=[['kd-gam','KD87A GAM'],['kd-gms','KD87A GMS'],['gam','NumPad GAM'],['gms','NumPad GMS']];
                check.catalogs=catalogButtons.length===expected.length&&catalogButtons.every((button,index)=>{
                    const [target,name]=expected[index];
                    if(button.dataset.updateAction!==target||button.textContent!=='Скачать прошивку '+name)return false;
                    button.click();
                    const dialog=document.getElementById('firmwareCatalog');
                    const matches=dialog?.open&&dialog.dataset.target===target&&dialog.dataset.includeRemote==='true'&&
                        dialog.querySelector('h3').textContent==='Скачать прошивку '+name;
                    dialog?.close();dialog?.remove();
                    return !!matches;
                });
                check.noConnectedOffer=!document.querySelector('#softwareUpdateNotice [data-update-action]');
                document.querySelector('[data-fwtab=""num""]').click();
                check.num=state.fwTab==='num'&&!!document.getElementById('numModelSelect')&&!!document.getElementById('flashFw');
                document.querySelector('[data-fwtab=""kd""]').click();
                check.kd=state.fwTab==='kd'&&!!document.getElementById('checkFw');
                const model=document.getElementById('kdDetectionModel');
                if(model){
                    model.value='GMS';
                    model.dispatchEvent(new Event('change'));
                    window.__nativeKdDetection({checking:false,model:'GAM',memory:'',message:''});
                    check.manualRetained=model.value==='GMS'&&window.__kdSelectedCatalogTarget()==='kd-gms';
                    document.getElementById('kdDetect').click();
                    check.detectRestoresAuto=model.value==='Auto'&&model.options[0].textContent==='Авто · GAM'&&
                        window.__kdCleanupModel()==='Auto'&&window.__kdSelectedCatalogTarget()==='kd-gam';
                    window.__nativeFirmwareStatus({target:'kd',installedVersion:'stable 1.3',busy:false});
                    window.__nativeKdDetection({checking:false,model:'GAM',memory:'JEDEC недоступен',
                        message:'Определена ревизия KD87A GAM. Версия прошивки: stable 1.3.'});
                    const versionRow=[...document.querySelectorAll('#viewBody .setting')].find(row=>row.querySelector('span')?.textContent==='Текущая версия');
                    check.gamVersionWithoutJedec=versionRow?.querySelector('b')?.textContent==='stable 1.3'&&
                        document.getElementById('kdDetectionMessage')?.textContent.includes('stable 1.3. JEDEC недоступен');
                    model.value='GAM';
                    model.dispatchEvent(new Event('change'));
                    window.__nativeFirmwareStatus({target:'kd',installedVersion:'beta_0.0.155',busy:false});
                    window.__nativeKdDetection({checking:false,model:'GMS',memory:'PUYA PY25Q128HA · JEDEC 85 20 18 · 16 МиБ',
                        message:'Определена ревизия KD87A GMS. Версия прошивки: stable 1.3.'});
                    document.getElementById('kdDetect').click();
                    window.__nativeFirmwareStatus({target:'kd',installedVersion:'stable 1.3',busy:false});
                    check.gmsVersionWithJedec=model.value==='Auto'&&model.options[0].textContent==='Авто · GMS'&&
                        window.__kdSelectedCatalogTarget()==='kd-gms'&&versionRow?.querySelector('b')?.textContent==='stable 1.3'&&
                        document.getElementById('kdDetectionMessage')?.textContent.includes('JEDEC 85 20 18');
                    check.externalFlashRowRemoved=!document.getElementById('kdDetectionMemory')&&
                        !document.getElementById('viewBody').innerText.includes('Внешняя Flash');
                    window.__nativeFirmwareStatus({target:'kd',installedVersion:'',busy:false});
                    window.__nativeKdDetection({checking:false,model:'',memory:'',message:''});
                }else check.detectRestoresAuto=false;
                document.querySelector('.top-actions [data-nav=""settings""]').click();
                check.gear=state.view==='settings'&&document.getElementById('viewTitle').textContent==='Настройки';
                check.settings=!!document.getElementById('winLock')&&!!document.getElementById('tray')&&!!document.getElementById('appUpdatesCard')&&!document.getElementById('chooseFw')&&!document.getElementById('firmwareUpdatesCard');
                return check;
            })()";
            var tabChecks=Program.Json.Deserialize<Dictionary<string,bool>>(await web.ExecuteScriptAsync(tabScript));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"FIRMWARE_TAB_CHECKS.json"),Program.Json.Serialize(tabChecks));
            if(tabChecks.ContainsValue(false))throw new Exception("Firmware/settings navigation checks failed");
            await VerifyOfflineCatalogDescriptions();
            bool embeddedCleanAbsent=!Array.Exists(typeof(MainWindow).Assembly.GetManifestResourceNames(),delegate(string name){return name=="medved.kd.clean.md";});
            var errors=Program.Json.Deserialize<object[]>(await web.ExecuteScriptAsync("window.__uiErrors"));
            object storage=LocalStorage.Check(Program.DataRoot,web.CoreWebView2.Environment.UserDataFolder);
            bool isolated=serviceTransport==null&&legacyLcd==null&&!physicalKeyboard.Registered&&!presenceReady;
            bool passed=isolated&&firmwareButtons&&embeddedCleanAbsent&&errors.Length==0&&Convert.ToBoolean(((Dictionary<string,object>)Program.Json.DeserializeObject(Program.Json.Serialize(storage)))["passed"]);
            File.WriteAllText(Path.Combine(Program.TestDirectory,"OFFLINE_UI_CHECKS.json"),Program.Json.Serialize(new{passed,profiles=rows,errors,storage,firmwareButtons,embeddedCleanAbsent,hardwareAccess=false,serviceNotStarted=isolated,physicalInputInjected=false,performanceQualified=false}));
            if(!passed)throw new Exception("Offline UI isolation/render checks failed");
        }
        private async Task VerifyOfflineCatalogDescriptions()
        {
            string fixture=Path.Combine(Program.TestDirectory,"FIRMWARE_CATALOG_FIXTURE.json");
            if(!File.Exists(fixture))return;
            var catalogs=Program.Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(fixture,Encoding.UTF8));
            var checks=new Dictionary<string,bool>();
            await web.ExecuteScriptAsync("window.__offlineCatalogRenderer=window.__nativeFirmwareCatalog;window.__nativeFirmwareCatalog=()=>{};");
            foreach(var catalog in catalogs){
                string script=@"(test=>{
                    navigate('firmware');
                    window.__nativeKdDetection({checking:false,model:test.target==='kd-gam'?'GAM':'GMS',memory:'',message:''});
                    document.getElementById('chooseFw').click();
                    const dialog=document.getElementById('firmwareCatalog');
                    if(!dialog?.open||dialog.dataset.target!==test.target||dialog.dataset.includeRemote!=='false'||
                        !dialog.querySelector('[data-firmware-local]'))return false;
                    window.__offlineCatalogRenderer({target:test.target,request:Number(dialog.dataset.request),files:test.files});
                    const expected=test.files.find(entry=>entry.name===test.name);
                    const row=[...dialog.querySelectorAll('.fn-command')].find(row=>row.firstElementChild?.firstChild?.nodeValue===test.name);
                    const summary=row?.querySelector('.firmware-file-description');
                    if(!summary||!expected?.description||summary.textContent!==expected.description||
                        row.querySelector('.cmd-code')?.textContent!=='Скачать и выбрать')return false;
                    const style=getComputedStyle(summary), textRange=document.createRange();
                    textRange.selectNode(row.firstElementChild.firstChild);
                    const name=textRange.getBoundingClientRect(), desc=summary.getBoundingClientRect(), bounds=row.getBoundingClientRect();
                    return style.display!=='none'&&style.visibility==='visible'&&desc.height>0&&
                        desc.top>=name.bottom&&desc.bottom<=bounds.bottom;
                })("+Program.Json.Serialize(catalog.Value)+")";
                bool visible=Program.Json.Deserialize<bool>(await web.ExecuteScriptAsync(script));
                checks.Add(catalog.Key,visible);
                if(visible)await CaptureTestPreview("CHOOSE_"+catalog.Key+".png");
                await web.ExecuteScriptAsync("(()=>{const dialog=document.getElementById('firmwareCatalog');dialog?.close();dialog?.remove();})()");
            }
            await web.ExecuteScriptAsync("window.__nativeFirmwareCatalog=window.__offlineCatalogRenderer;delete window.__offlineCatalogRenderer;");
            File.WriteAllText(Path.Combine(Program.TestDirectory,"FIRMWARE_CATALOG_DESCRIPTIONS.json"),Program.Json.Serialize(checks));
            if(checks.Count!=2||checks.ContainsValue(false))throw new Exception("Stable 1.3 catalogue descriptions not shown");
        }
        private async Task SelfTest()
        {
            Directory.CreateDirectory(Program.TestDirectory);
            if(Program.OfflineUi){if(Program.OfflinePerformance)await OfflinePerformanceChecks();else await OfflineUiChecks();Close();return;}
            if(Program.RenderProfile){await RunRenderProfile();return;}
            if(!Program.VerifyRestart)await GpuPreviewChecks();
            // Reference regression suite uses original CSS; GPU readback is checked above.
            await web.ExecuteScriptAsync("window.__gpuPreview.setEnabled(false)");
            var storageReport=LocalStorage.Check(Program.DataRoot,web.CoreWebView2.Environment.UserDataFolder);
            File.WriteAllText(Path.Combine(Program.TestDirectory,"LOCAL_STORAGE_CHECKS.json"),Program.Json.Serialize(storageReport));
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(Program.Json.Serialize(storageReport))["passed"]))throw new Exception("Local storage checks failed");
            if (Program.RadarOnly) { await RadarMixChecks(); Close(); return; }
            if (!Program.VerifyRestart)
            {
                await PerformanceChecks();
                if (Program.PerformanceOnly) { Close(); return; }
            }
            File.WriteAllText(Path.Combine(Program.TestDirectory, "PRESENCE_RULES.json"), Program.Json.Serialize(UsbPresence.CheckRules()));
            File.WriteAllText(Path.Combine(Program.TestDirectory, "WINDOWS_PRESENCE.json"), Program.Json.Serialize(lastPresence));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"RAW_INPUT_DEVICES.json"),Program.Json.Serialize(new {registered=physicalKeyboard.Registered,error=physicalKeyboard.Error,devices=physicalKeyboard.Describe()}));
            if (Program.VerifyRestart)
            {
                string restoredState = await web.ExecuteScriptAsync("JSON.stringify({view:state.view,effect:state.effect,brightness:state.brightness,speed:state.speed,direction:state.direction,tray:state.tray,windowsLightSync:state.windowsLightSync,fn:state.fnAssignments,errors:window.__uiErrors})");
                string decodedState = Program.Json.Deserialize<string>(restoredState);
                var values = Program.Json.Deserialize<Dictionary<string, object>>(decodedState);
                bool passed = Convert.ToString(values["view"]) == "home" && Convert.ToString(values["effect"]) == "Радуга" && Convert.ToInt32(values["brightness"]) == 2 && Convert.ToInt32(values["speed"]) == 3 && Convert.ToString(values["direction"]) == "down" && !Convert.ToBoolean(values["tray"]) && Convert.ToBoolean(values["windowsLightSync"]) && ((System.Collections.ICollection)values["errors"]).Count == 0;
                File.WriteAllText(Path.Combine(Program.TestDirectory, "RESTART_CHECK.json"), Program.Json.Serialize(new { passed, state = values, nativeDiskLoad = config != null }));
                Environment.ExitCode = passed && config != null ? 0 : 1;
                await web.ExecuteScriptAsync("document.querySelector('#closeBtn').click()");
                return;
            }
            string result = await web.ExecuteScriptAsync(Program.ResourceText("selftest.js"));
            string decoded = Program.Json.Deserialize<string>(result);
            File.WriteAllText(Path.Combine(Program.TestDirectory, "UI_CHECKS.json"), decoded, new UTF8Encoding(false));
            var report = Program.Json.Deserialize<Dictionary<string, object>>(decoded);
            await PointerSelectionChecks();
            await RadarMixChecks();
            string windowsSwitchJson=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("windows-switch-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"WINDOWS_SWITCH_CHECKS.json"),windowsSwitchJson);
            if(!Convert.ToBoolean(Program.Json.Deserialize<Dictionary<string,object>>(windowsSwitchJson)["passed"]))throw new Exception("Windows switch checks failed");
            object driverChecks=DriverSetupChecks.Check(Program.TestDirectory);
            File.WriteAllText(Path.Combine(Program.TestDirectory,"DRIVER_BUNDLE_CHECKS.json"),Program.Json.Serialize(driverChecks));
            var driverCheckValues=Program.Json.Deserialize<Dictionary<string,object>>(Program.Json.Serialize(driverChecks));
            if(!Convert.ToBoolean(driverCheckValues["passed"]))throw new Exception("Driver bundle checks failed");
            string driverUiJson=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("driver-setup-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"DRIVER_UI_CHECKS.json"),driverUiJson);
            var driverUi=Program.Json.Deserialize<Dictionary<string,object>>(driverUiJson);
            for(int attempt=0;attempt<60&&driverTestRequests.Count<3;attempt++)await Task.Delay(50);
            File.WriteAllText(Path.Combine(Program.TestDirectory,"DRIVER_BUTTON_REQUESTS.json"),Program.Json.Serialize(new {requests=driverTestRequests,systemInstallPerformed=false}));
            if(!Convert.ToBoolean(driverUi["passed"])||driverTestRequests.Count!=3)throw new Exception("Driver Settings checks failed");
            await RefreshDriverStatus(null);
            await web.ExecuteScriptAsync("navigate('home')");
            string brightnessResult = await web.ExecuteScriptAsync(Program.ResourceText("brightness-tests.js"));
            string brightnessJson = Program.Json.Deserialize<string>(brightnessResult);
            File.WriteAllText(Path.Combine(Program.TestDirectory, "BRIGHTNESS_CHECKS.json"), brightnessJson, new UTF8Encoding(false));
            var brightnessReport = Program.Json.Deserialize<Dictionary<string, object>>(brightnessJson);
            var nativeKeys=Program.Json.Deserialize<Dictionary<string,object>>(Program.Json.Serialize(PhysicalKeyboard.Check()));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"PHYSICAL_INPUT_NATIVE_CHECKS.json"),Program.Json.Serialize(nativeKeys));
            if(!Convert.ToBoolean(nativeKeys["passed"])||!physicalKeyboard.Registered)throw new Exception("Raw Input mapping or registration failed: "+physicalKeyboard.Error);
            await web.ExecuteScriptAsync("window.__physicalKeyFixtures="+Program.Json.Serialize(PhysicalKeyboard.Fixtures()));
            string keyChecks=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync(Program.ResourceText("physical-key-tests.js")));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"PHYSICAL_INPUT_UI_INITIAL.json"),keyChecks);
            using(var stream=File.Create(Path.Combine(Program.TestDirectory,"KEY_PRESS_FIXTURE.png")))await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
            await web.ExecuteScriptAsync("window.__releasePhysicalKeyFixtures()");
            await Task.Delay(180);
            string keyReportJson=Program.Json.Deserialize<string>(await web.ExecuteScriptAsync("window.__finishPhysicalKeyChecks()"));
            File.WriteAllText(Path.Combine(Program.TestDirectory,"PHYSICAL_INPUT_UI_CHECKS.json"),keyReportJson);
            var keyReport=Program.Json.Deserialize<Dictionary<string,object>>(keyReportJson);
            if(!Convert.ToBoolean(keyReport["passed"]))throw new Exception("Physical input rendering checks failed");
            // Capture the actual embedded browser at the normal application window size.
            await RefreshPresence(true);
            await web.ExecuteScriptAsync("navigate('home');state.scope='all';mutateActiveConfigs(c=>{c.effect='Статичный';c.color='#ffb400'});applyLighting();document.querySelector('#toast').classList.remove('show');");
            await Task.Delay(350);
            using (var stream = File.Create(Path.Combine(Program.TestDirectory, "HOME.png"))) await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            foreach (int level in new[] { 1, 6 })
            {
                await web.ExecuteScriptAsync("document.querySelector('#bright').value='" + level + "';document.querySelector('#bright').dispatchEvent(new Event('input',{bubbles:true}));");
                await Task.Delay(200);
                using (var stream = File.Create(Path.Combine(Program.TestDirectory, "BRIGHTNESS_" + level + ".png"))) await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            }
            await web.ExecuteScriptAsync("navigate('settings')");
            using (var stream = File.Create(Path.Combine(Program.TestDirectory, "SETTINGS.png"))) await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            await web.ExecuteScriptAsync("navigate('shop')");
            await CaptureTestPreview("SHOP_1.0.1.png");
            await web.ExecuteScriptAsync("navigate('home');state.scope='all';setProfile(1);mutateActiveConfigs(c=>{c.effect='Радуга';c.brightness=2;c.speed=3;c.direction='down'});state.tray=false;window.__desktop.setWindowsMode(true);saveLightingToKeyboard();");
            await Task.Delay(300);
            if (!File.Exists(configFile)) throw new Exception("Native settings were not written");
            var persisted = Program.Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(configFile));
            if (persisted == null || !persisted.ContainsKey("profiles")) throw new Exception("Native settings are invalid");
            // Reproduce legacy settings that requested the Settings start page.
            ((Dictionary<string, object>)persisted["general"])["view"] = "settings";
            File.WriteAllText(configFile, Program.Json.Serialize(persisted));
            // Reload the entire embedded page to prove native disk persistence.
            await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("if(window.top===window){window.__nativeConfig=" + File.ReadAllText(configFile) + ";}");
            web.CoreWebView2.Navigate(InterfaceUri);
            for(int attempt=0;attempt<100;attempt++)
            {
                await Task.Delay(50);
                if(await web.ExecuteScriptAsync("typeof state!=='undefined'&&!!window.__desktop&&!!window.__gpuPreview")=="true")break;
            }
            string restored = await web.ExecuteScriptAsync("JSON.stringify({view:state.view,effect:state.effect,brightness:state.brightness,speed:state.speed,direction:state.direction,tray:state.tray,windowsLightSync:state.windowsLightSync,errors:window.__uiErrors})");
            string restoredJson = Program.Json.Deserialize<string>(restored);
            File.WriteAllText(Path.Combine(Program.TestDirectory, "PERSISTENCE.json"), restoredJson);
            var check = Program.Json.Deserialize<Dictionary<string, object>>(restoredJson);
            bool persistence = Convert.ToString(check["view"]) == "home" && Convert.ToString(check["effect"]) == "Радуга" && Convert.ToInt32(check["brightness"]) == 2 && Convert.ToInt32(check["speed"]) == 3 && Convert.ToString(check["direction"]) == "down" && !Convert.ToBoolean(check["tray"]) && Convert.ToBoolean(check["windowsLightSync"]);
            // Exercise real native maximize and minimize without touching hardware or autorun.
            await web.ExecuteScriptAsync("document.querySelector('#maxBtn').click()"); await Task.Delay(200);
            bool maximize = WindowState == FormWindowState.Maximized;
            await web.ExecuteScriptAsync("document.querySelector('#maxBtn').click()"); await Task.Delay(200);
            bool restore = WindowState == FormWindowState.Normal;
            await web.ExecuteScriptAsync("document.querySelector('#minBtn').click()"); await Task.Delay(200);
            bool minimize = WindowState == FormWindowState.Minimized;
            WindowState = FormWindowState.Normal;
            // A real Windows notification must refresh the real OS snapshot, not the last UI fixture.
            lastPresenceSignature = null;
            await web.ExecuteScriptAsync("window.__nativePresence({ok:true,kd:false,num:false,devices:[],error:'test sentinel'})");
            SendMessage(Handle, 0x219, new IntPtr(7), IntPtr.Zero);
            await Task.Delay(650);
            string nativeState = await web.ExecuteScriptAsync("window.__desktop.presence");
            var nativeSnapshot = Program.Json.Deserialize<Dictionary<string, object>>(nativeState);
            File.WriteAllText(Path.Combine(Program.TestDirectory,"NOTIFICATION_STATE.json"),nativeState);
            if(nativeSnapshot==null)throw new Exception("Presence object unavailable after window restore: "+nativeState);
            bool notificationRefresh = lastPresence != null && Convert.ToBoolean(nativeSnapshot["ok"]) == lastPresence.ok && Convert.ToString(nativeSnapshot["checkedUtc"]) == lastPresence.checkedUtc;
            var presenceRules = Program.Json.Deserialize<Dictionary<string, object>>(Program.Json.Serialize(UsbPresence.CheckRules()));
            bool presenceRulesPassed = Convert.ToBoolean(presenceRules["passed"]);
            File.WriteAllText(Path.Combine(Program.TestDirectory, "HOST_CHECKS.json"), Program.Json.Serialize(new { persistence, maximize, restore, minimize, notificationRefresh, presenceRulesPassed, windowsEnumerationOk = lastPresence != null && lastPresence.ok, usbNotificationsRegistered = presenceNotification != IntPtr.Zero, networkRequests = transportRequests.ToArray(), runtime = web.CoreWebView2.Environment.BrowserVersionString, processArchitecture = "x64", isolatedData = Program.DataRoot }));
            Environment.ExitCode = Convert.ToBoolean(report["passed"]) && Convert.ToBoolean(brightnessReport["passed"]) && persistence && maximize && restore && minimize && notificationRefresh && presenceRulesPassed && lastPresence != null && lastPresence.ok && transportRequests.Count == 0 ? 0 : 1;
            await web.ExecuteScriptAsync("navigate('settings')");
            await web.ExecuteScriptAsync("document.querySelector('#closeBtn').click()");
        }
    }
}
