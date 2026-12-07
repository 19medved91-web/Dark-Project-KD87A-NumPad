using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MedvedControl
{
    internal static class WindowsLaunchCommands
    {
        private const uint Executable = 2, ProgId = 20, AppId = 21;
        private const uint IgnoreUnknown = 0x400, IsProtocol = 0x1000;
        private static readonly Guid ComputerFolder = new Guid("0AC0837C-BBF8-452A-850D-79D08E667CA7");
        private const string WindowsMail = "microsoft.windowscommunicationsapps_8wekyb3d8bbwe!microsoft.windowslive.mail";

        [ComImport, Guid("973810AE-9599-4B88-9E4D-6EE98C9552DA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumAssocHandlers
        {
            [PreserveSig] int Next(uint count, out IntPtr handler, out uint fetched);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHAssocEnumHandlersForProtocolByApplication(string protocol, ref Guid iid, out IEnumAssocHandlers handlers);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int AssocQueryStringW(uint flags, uint kind, string association, string extra,
                                                     StringBuilder value, ref uint length);
        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderIDList([In] ref Guid folder, uint flags, IntPtr token, out IntPtr pidl);
        [DllImport("shell32.dll")]
        private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item, out IntPtr pidl);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShellRequest
        {
            public int Size;
            public uint Mask;
            public IntPtr Window;
            public string Verb, File, Parameters, Directory;
            public int Show;
            public IntPtr Instance, Item, Class, ClassKey;
            public uint HotKey;
            public IntPtr Icon, Process;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool ShellExecuteExW(ref ShellRequest request);

        private static string Association(uint kind, string name, uint flags)
        {
            uint length = 0;
            AssocQueryStringW(flags | IgnoreUnknown, kind, name, null, null, ref length);
            if (length < 2 || length > 32768) return null;
            var value = new StringBuilder((int)length);
            return AssocQueryStringW(flags | IgnoreUnknown, kind, name, null, value, ref length) == 0 ? value.ToString() : null;
        }

        private static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }

        private static bool EqualIdentity(string wanted, string candidate)
        {
            return !string.IsNullOrEmpty(wanted) && string.Equals(wanted, candidate, StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasDefault(string value)
        {
            return !string.IsNullOrEmpty(value) && !EqualIdentity("Undecided", value) && !EqualIdentity("Unknown", value);
        }

        private static bool EmptyClassRegistration(string progId)
        {
            // Removing a package can leave both its UserChoice and an empty HKCR key.
            // Inspect the presence of registration data without interpreting any values.
            try {
                using (var registration = Registry.ClassesRoot.OpenSubKey(progId))
                    return registration == null || registration.ValueCount == 0 && registration.SubKeyCount == 0;
            } catch (System.Security.SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static bool HasProtocolHandler(string protocol)
        {
            Guid iid = typeof(IEnumAssocHandlers).GUID;
            IEnumAssocHandlers handlers;
            if (SHAssocEnumHandlersForProtocolByApplication(protocol, ref iid, out handlers) != 0 || handlers == null) return false;
            IntPtr handler = IntPtr.Zero;
            try {
                uint fetched;
                return handlers.Next(1, out handler, out fetched) == 0 && fetched == 1;
            } finally {
                if (handler != IntPtr.Zero) Marshal.Release(handler);
                Release(handlers);
            }
        }

        private static string LegacyPlayer()
        {
            foreach (var location in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }) {
                string root = Environment.GetFolderPath(location);
                if (string.IsNullOrEmpty(root)) continue;
                string player = Path.Combine(root, "Windows Media Player", "wmplayer.exe");
                if (File.Exists(player)) return player;
            }
            return null;
        }

        // The association's executable is only an identity for matching an installed app.
        // A matched application is invoked through the shell item itself.
        internal static IntPtr FindInstalledApplication(string id, string executable)
        {
            if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(executable)) return IntPtr.Zero;
            dynamic shell = null, folder = null, items = null;
            IntPtr fallback = IntPtr.Zero;
            try {
                shell = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("13709620-C279-11CE-A49E-444553540000"), true));
                folder = shell.NameSpace("shell:AppsFolder");
                if (folder == null) return IntPtr.Zero;
                // AppsFolder accepts a registered AppUserModelID as a relative parsing name.
                // Path-shaped IDs (possible for classic shortcuts) are matched by enumeration.
                if (!string.IsNullOrEmpty(id) && id.Length <= 128 && id != "." && id != ".." &&
                    id.IndexOfAny(new[] {'\\', '/', ':', '\0'}) < 0) {
                    dynamic exact = folder.ParseName(id);
                    try {
                        IntPtr match;
                        if ((object)exact != null && EqualIdentity(id, (string)exact.ExtendedProperty("System.AppUserModel.ID")) &&
                            SHGetIDListFromObject((object)exact, out match) == 0) return match;
                    } finally { Release((object)exact); }
                    if (id.IndexOf('!') >= 0 && string.IsNullOrEmpty(executable)) return IntPtr.Zero;
                }
                items = folder.Items();
                int count = items.Count;
                for (int i = 0; i < count; i++) {
                    dynamic item = items.Item(i);
                    if (item == null) continue;
                    try {
                        if (EqualIdentity(id, (string)item.ExtendedProperty("System.AppUserModel.ID"))) {
                            IntPtr match;
                            if (SHGetIDListFromObject((object)item, out match) == 0) return match;
                        }
                        if (fallback == IntPtr.Zero && EqualIdentity(executable, (string)item.ExtendedProperty("System.Link.TargetParsingPath")) &&
                            string.IsNullOrEmpty((string)item.ExtendedProperty("System.Link.Arguments")))
                            SHGetIDListFromObject((object)item, out fallback);
                    } finally { Release((object)item); }
                }
                IntPtr result = fallback;
                fallback = IntPtr.Zero;
                return result;
            } finally {
                Marshal.FreeCoTaskMem(fallback);
                Release((object)items);
                Release((object)folder);
                Release((object)shell);
            }
        }

        internal static bool Execute(int command) { return Dispatch(command, Open); }

        internal static bool Dispatch(int command, Func<string, IntPtr, bool> open, Func<uint, string, uint, string> association = null)
        {
            if (association == null) association = Association;
            IntPtr item = IntPtr.Zero;
            try {
                switch (command) {
                    case 15:
                        if (HasDefault(association(ProgId, "mailto", IsProtocol))) return open("mailto:", IntPtr.Zero);
                        item = FindInstalledApplication(WindowsMail, null);
                        if (item == IntPtr.Zero) return HasProtocolHandler("mailto") && open("mailto:", IntPtr.Zero);
                        break;
                    case 16:
                        string playerClass = association(ProgId, ".mp3", 0);
                        if (HasDefault(playerClass)) {
                            string id = association(AppId, ".mp3", 0), exe = association(Executable, ".mp3", 0);
                            if (!string.IsNullOrEmpty(id) || !string.IsNullOrEmpty(exe)) {
                                item = FindInstalledApplication(id, exe);
                                break;
                            }
                            if (!EmptyClassRegistration(playerClass)) return false;
                        }
                        if ((HasDefault(association(ProgId, "mswindowsmusic", IsProtocol)) || HasProtocolHandler("mswindowsmusic")) &&
                            open("mswindowsmusic:", IntPtr.Zero)) return true;
                        string player = LegacyPlayer();
                        return player != null && open(player, IntPtr.Zero);
                    case 17:
                        Guid folder = ComputerFolder;
                        if (SHGetKnownFolderIDList(ref folder, 0, IntPtr.Zero, out item) != 0) return false;
                        break;
                    default: return false;
                }
                return item != IntPtr.Zero && open(null, item);
            } catch (COMException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally { Marshal.FreeCoTaskMem(item); }
        }

        private static bool Open(string target, IntPtr item)
        {
            // Mail permits Windows to display its client picker. INVOKEIDLIST uses the shell item's own verb.
            var request = new ShellRequest {
                Size = Marshal.SizeOf(typeof(ShellRequest)), Mask = (target == "mailto:" ? 0u : 0x400u) | (item == IntPtr.Zero ? 0u : 0x0cu),
                File = target, Item = item, Show = 1
            };
            return ShellExecuteExW(ref request);
        }
    }
}
