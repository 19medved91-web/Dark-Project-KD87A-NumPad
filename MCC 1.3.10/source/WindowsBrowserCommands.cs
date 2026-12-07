using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl
{
    internal static class WindowsBrowserCommands
    {
        private sealed class BrowserWindow
        {
            public IntPtr Handle;
            public uint ProcessId;
            public bool BookmarkShortcut;
        }

        internal static async Task<bool> ExecuteAsync(int command, IntPtr center, Func<bool> canAct)
        {
            if (command < 1 || command > 7 || center == IntPtr.Zero || !canAct()) return false;
            string path = DefaultBrowser();
            var target = FindBrowser(center, path, false);
            if (target == null) {
                if (command < 5) return false; // No page or navigation history.
                if (path == null || (!KnownBrowser(path) && !RegisteredInternetClient()) || !canAct()) return false;
                try {
                    // Pass no URL: the chosen browser owns its startup, home and search preferences.
                    using (Process.Start(new ProcessStartInfo(path) {
                        UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)
                    })) { }
                } catch (Win32Exception) { return false; }

                var elapsed = Stopwatch.StartNew();
                while (target == null && elapsed.ElapsedMilliseconds < 8000) {
                    target = FindBrowser(center, path, true);
                    if (target != null && target.Handle == GetForegroundWindow()) break;
                    if (!canAct()) {
                        // The launched browser can acquire foreground while its first frame is
                        // appearing, between enumeration and this callback.
                        if (target == null) target = FindBrowser(center, path, true);
                        if (target == null || GetForegroundWindow() != target.Handle) return false;
                    }
                    if (target == null) await Task.Delay(100);
                }
                if (target == null) return false;
            } else if (!canAct()) return false;

            if (command < 5)
                return canAct() && SameWindow(target) && SendBrowserCommand(target.Handle, command);

            // Search and favorites require a usable browser UI. Home should show the resulting page.
            if (GetForegroundWindow() != target.Handle) {
                if (!canAct() || !SameWindow(target)) return false;
                if (IsIconic(target.Handle)) ShowWindowAsync(target.Handle, 9); // SW_RESTORE
                if (GetForegroundWindow() != target.Handle) {
                    if (!canAct() && GetForegroundWindow() != target.Handle) return false;
                    if (GetForegroundWindow() != target.Handle) SetForegroundWindow(target.Handle);
                }
                var elapsed = Stopwatch.StartNew();
                while (GetForegroundWindow() != target.Handle && elapsed.ElapsedMilliseconds < 600) {
                    if (!canAct() && GetForegroundWindow() != target.Handle) return false;
                    await Task.Delay(20);
                }
            }
            if (!SameWindow(target) || GetForegroundWindow() != target.Handle) return false;
            if (command == 6 && target.BookmarkShortcut) return OpenBookmarks(target.Handle);
            return SendBrowserCommand(target.Handle, command);
        }

        private static bool SendBrowserCommand(IntPtr window, int command)
        {
            IntPtr handled;
            // Deliver to the specific browser HWND, including when MEDVED retains the keyboard.
            return SendMessageTimeout(window, 0x0319, window, new IntPtr(command << 16),
                0x0002 | 0x0020, 350, out handled) != IntPtr.Zero && handled != IntPtr.Zero;
        }

        private static bool SameWindow(BrowserWindow target)
        {
            uint id;
            return GetWindowThreadProcessId(target.Handle, out id) != 0 && id == target.ProcessId;
        }

        private static BrowserWindow FindBrowser(IntPtr center, string defaultPath, bool defaultOnly)
        {
            BrowserWindow found = null;
            // Top-level windows on this desktop in Z order; stop at the first browser frame.
            EnumWindows(delegate(IntPtr window, IntPtr unused) {
                if (window == center || !IsWindowVisible(window) || !IsWindowEnabled(window) ||
                    GetWindow(window, 4) != IntPtr.Zero || (GetWindowLong(window, -20) & 0x80) != 0)
                    return true; // GW_OWNER, GWL_EXSTYLE / WS_EX_TOOLWINDOW
                var name = new StringBuilder(80);
                GetClassName(window, name, name.Capacity);
                bool firefox = name.ToString() == "MozillaWindowClass";
                if (!firefox && name.ToString() != "Chrome_WidgetWin_1") return true;
                int cloaked;
                if (DwmGetWindowAttribute(window, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                uint id;
                if (GetWindowThreadProcessId(window, out id) == 0) return true;
                string path = ProcessImage(id);
                bool isDefault = path != null && string.Equals(path, defaultPath, StringComparison.OrdinalIgnoreCase);
                if (defaultOnly && !isDefault) return true;
                bool known = KnownBrowser(path);
                if (!known && !isDefault) return true;
                if (known && firefox != string.Equals(Path.GetFileName(path), "firefox.exe",
                    StringComparison.OrdinalIgnoreCase)) return true;
                found = new BrowserWindow { Handle = window, ProcessId = id, BookmarkShortcut = known };
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private static string ProcessImage(uint id)
        {
            using (var process = OpenProcess(0x1000, false, id)) {
                if (process.IsInvalid) return null;
                var path = new StringBuilder(32768);
                int size = path.Capacity;
                return QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : null;
            }
        }

        private static bool KnownBrowser(string path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return false;
            string exe = Path.GetFileName(path).ToLowerInvariant();
            if (exe != "chrome.exe" && exe != "msedge.exe" && exe != "firefox.exe" && exe != "brave.exe" && exe != "browser.exe")
                return false;
            try {
                string product = FileVersionInfo.GetVersionInfo(path).ProductName ?? "";
                switch (exe) {
                    case "chrome.exe": return product == "Google Chrome" || product == "Chromium";
                    case "msedge.exe": return product == "Microsoft Edge";
                    case "firefox.exe": return product == "Firefox" || product == "Firefox Developer Edition" ||
                        product == "Firefox Nightly";
                    case "browser.exe": return product == "Yandex" || product == "Yandex Browser" ||
                        product == "YandexBrowser" || product == "Яндекс Браузер";
                    default: return product == "Brave Browser" || product == "Brave";
                }
            } catch (IOException) { return false; }
              catch (UnauthorizedAccessException) { return false; }
              catch (Win32Exception) { return false; }
        }

        private static string DefaultBrowser()
        {
            var path = new StringBuilder(32768);
            int size = path.Capacity;
            // ASSOCF_IS_PROTOCOL / ASSOCSTR_EXECUTABLE respects the current user's HTTPS handler.
            if (AssocQueryString(0x1000, 2, "https", "open", path, ref size) != 0) return null;
            string exe = path.ToString();
            return Path.IsPathRooted(exe) && File.Exists(exe) ? exe : null;
        }

        private static bool RegisteredInternetClient()
        {
            // A protocol handler can be a launcher or an interpreter. For an unfamiliar executable
            // with no existing browser window, require a matching registered Internet client.
            var id = new StringBuilder(512);
            int size = id.Capacity;
            if (AssocQueryString(0x1000, 20, "https", null, id, ref size) != 0) return false;
            try {
                foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) {
                    using (var registry = RegistryKey.OpenBaseKey(hive, view))
                    using (var clients = registry.OpenSubKey(@"Software\Clients\StartMenuInternet")) {
                        if (clients == null) continue;
                        foreach (string name in clients.GetSubKeyNames())
                            using (var urls = clients.OpenSubKey(name + @"\Capabilities\URLAssociations"))
                                if (urls != null && string.Equals(urls.GetValue("https") as string,
                                    id.ToString(), StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
            } catch (System.Security.SecurityException) { return false; }
              catch (UnauthorizedAccessException) { return false; }
              catch (IOException) { return false; }
            return false;
        }

        private static bool OpenBookmarks(IntPtr browser)
        {
            // Chromium doesn't implement APPCOMMAND_BROWSER_FAVORITES. Ctrl+Shift+O opens
            // favorites in Edge and the bookmark manager/library in Chrome, Brave and Firefox.
            int receivesInput, bytes;
            if (browser == IntPtr.Zero || browser != GetForegroundWindow() ||
                !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 6, out receivesInput, 4, out bytes) ||
                receivesInput == 0) return false; // UOI_IO: only the current input desktop.
            foreach (int key in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x4F })
                if (GetAsyncKeyState(key) < 0) return false;
            var chord = BookmarkChord();
            return GetForegroundWindow() == browser && SendInput((uint)chord.Length, chord,
                Marshal.SizeOf(typeof(Input))) == chord.Length;
        }

        private static Input[] BookmarkChord()
        {
            return new[] { Key(0x11, false), Key(0x10, false), Key(0x4F, false),
                Key(0x4F, true), Key(0x10, true), Key(0x11, true) };
        }

        // INPUT's native union is sized by MOUSEINPUT (larger than KEYBDINPUT).
        [StructLayout(LayoutKind.Sequential)] private struct MouseInput {
            public int X, Y, Data, Flags, Time;
            public UIntPtr Extra;
        }
        [StructLayout(LayoutKind.Sequential)] private struct KeyInput {
            public ushort Key, Scan;
            public uint Flags, Time;
            public UIntPtr Extra;
        }
        [StructLayout(LayoutKind.Explicit)] private struct InputUnion {
            [FieldOffset(0)] public MouseInput Mouse;
            [FieldOffset(0)] public KeyInput Keyboard;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Input {
            public int Type;
            public InputUnion Data;
        }
        private static Input Key(ushort code, bool up)
        {
            return new Input { Type = 1, Data = new InputUnion {
                Keyboard = new KeyInput { Key = code, Flags = up ? 2u : 0u }
            } };
        }

        private delegate bool EnumWindow(IntPtr window, IntPtr unused);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr unused);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, int command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint id);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] private static extern SafeFileHandle OpenProcess(uint access, bool inherit, uint id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder image, ref int size);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int AssocQueryString(uint flags, uint kind, string assoc, string verb, StringBuilder result, ref int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wparam, IntPtr lparam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle, int index, out int result, int length, out int needed);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] input, int size);
    }
}
