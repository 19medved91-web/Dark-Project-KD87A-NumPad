// Windows PnP information only. This module never opens a USB/HID device handle.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MedvedControl
{
    internal sealed class PresenceDevice
    {
        public string target, instanceId;
        public uint problem;
    }
    internal sealed class PresenceSnapshot
    {
        public bool ok, kd, num;
        public string error = "", checkedUtc;
        public PresenceDevice[] devices = new PresenceDevice[0];
        public string Signature { get { return Program.Json.Serialize(new { ok, kd, num, error, devices }); } }
    }
    internal static class UsbPresence
    {
        [StructLayout(LayoutKind.Sequential)] private struct DevInfo
        { public int Size; public Guid Class; public uint DevInst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] private struct NotificationFilter
        { public int Size, DeviceType, Reserved; public Guid ClassGuid; public short Name; }
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DevInfo info);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref DevInfo info, StringBuilder id, uint length, out uint required);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr RegisterDeviceNotification(IntPtr hwnd, ref NotificationFilter filter, uint flags);
        [DllImport("user32.dll")] internal static extern bool UnregisterDeviceNotification(IntPtr notification);

        internal static readonly Guid DeviceInterfaceClass=new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");
        internal static IntPtr Subscribe(IntPtr hwnd)
        {
            var filter = new NotificationFilter { Size = Marshal.SizeOf(typeof(NotificationFilter)), DeviceType = 5, ClassGuid = DeviceInterfaceClass };
            return RegisterDeviceNotification(hwnd, ref filter, 0);
        }
        // Only complete physical USB parent nodes count; HID collections/MI children do not.
        internal static string Classify(string instance)
        {
            Match m = Regex.Match(instance ?? "", @"^USB\\VID_0C45&PID_(8009|8007|8006)(?:&REV_[0-9A-F]{4})?\\[^\\]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return !m.Success ? null : m.Groups[1].Value == "8009" ? "KD" : "NUM";
        }
        internal static PresenceSnapshot FromPresentNodes(IEnumerable<PresenceDevice> nodes)
        {
            var devices = new List<PresenceDevice>();var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PresenceDevice node in nodes)
            {
                string target = Classify(node.instanceId);
                if (target == null || !unique.Add(node.instanceId)) continue;
                devices.Add(new PresenceDevice { target = target, instanceId = node.instanceId.ToUpperInvariant(), problem = node.problem });
            }
            devices.Sort(delegate(PresenceDevice a, PresenceDevice b) { return StringComparer.Ordinal.Compare(a.instanceId, b.instanceId); });
            var snapshot = new PresenceSnapshot { ok = true, devices = devices.ToArray(), checkedUtc = DateTime.UtcNow.ToString("o") };
            foreach (PresenceDevice device in devices) { if (device.target == "KD") snapshot.kd = true; else snapshot.num = true; }
            return snapshot;
        }
        internal static PresenceSnapshot Capture()
        {
            IntPtr set = new IntPtr(-1);
            try
            {
                // DIGCF_PRESENT | DIGCF_ALLCLASSES, USB enumerator. No cached unplugged nodes.
                set = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, 0x6);
                if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
                var nodes = new List<PresenceDevice>();
                for (uint index = 0; ; index++)
                {
                    var info = new DevInfo { Size = Marshal.SizeOf(typeof(DevInfo)) };
                    if (!SetupDiEnumDeviceInfo(set, index, ref info))
                    { int error = Marshal.GetLastWin32Error();if (error == 259) break;throw new Win32Exception(error); }
                    uint required;var id = new StringBuilder(1024);
                    if (!SetupDiGetDeviceInstanceId(set, ref info, id, (uint)id.Capacity, out required))
                    { int error = Marshal.GetLastWin32Error();if (error == 433 || error == 1167) continue;throw new Win32Exception(error); }
                    string instance = id.ToString();
                    if (Classify(instance) == null) continue;
                    uint status, problem;
                    if (CM_Get_DevNode_Status(out status, out problem, info.DevInst, 0) != 0) continue;
                    nodes.Add(new PresenceDevice { instanceId = instance, problem = problem });
                }
                return FromPresentNodes(nodes);
            }
            catch (Exception ex) { return new PresenceSnapshot { ok = false, error = ex.Message, checkedUtc = DateTime.UtcNow.ToString("o") }; }
            finally { if (set != new IntPtr(-1)) SetupDiDestroyDeviceInfoList(set); }
        }
        internal static object CheckRules()
        {
            // Immutable identifiers, not a virtual keyboard or a device protocol emulator.
            var checks = new Dictionary<string, bool>();
            checks["KD parent"] = Classify(@"USB\VID_0C45&PID_8009\ONE") == "KD";
            checks["NUM parent"] = Classify(@"usb\vid_0c45&pid_8007\two") == "NUM";
            checks["HID collection ignored"] = Classify(@"HID\VID_0C45&PID_8009&MI_03&COL01\ONE") == null;
            checks["USB interface ignored"] = Classify(@"USB\VID_0C45&PID_8009&MI_03\ONE") == null;
            checks["Wrong vendor ignored"] = Classify(@"USB\VID_1234&PID_8007\ONE") == null;
            checks["Generic ROM boot not guessed"] = Classify(@"USB\VID_0C45&PID_7040\ONE") == null;
            checks["Empty input ignored"] = Classify(null) == null;
            var pair = FromPresentNodes(new[] { new PresenceDevice { instanceId = @"USB\VID_0C45&PID_8009\ONE" }, new PresenceDevice { instanceId = @"USB\VID_0C45&PID_8007\TWO" }, new PresenceDevice { instanceId = @"usb\vid_0c45&pid_8007\two" } });
            checks["Physical parents deduplicated"] = pair.kd && pair.num && pair.devices.Length == 2;
            var empty = FromPresentNodes(new PresenceDevice[0]);checks["No devices"] = !empty.kd && !empty.num;
            bool passed = true;foreach (bool value in checks.Values) passed &= value;
            return new { passed, checks };
        }
    }
}
