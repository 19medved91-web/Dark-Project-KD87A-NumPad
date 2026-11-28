// Host SetupAPI wrapper adapted from the approved identity helper. Never linked into firmware.
using System;
using System.Text;
using System.Runtime.InteropServices;
using System.Collections.Generic;

internal static class KeyboardIdentityNative {
    const uint DIGCF_PRESENT = 0x00000002;
    const uint DIGCF_ALLCLASSES = 0x00000004;
    const uint DEVPROP_TYPE_STRING = 0x00000012;
    static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public UIntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DEVPROPKEY {
        public Guid fmtid;
        public uint pid;
        public DEVPROPKEY(Guid f, uint p) { fmtid = f; pid = p; }
    }

    [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr SetupDiGetClassDevsW(IntPtr ClassGuid, string Enumerator, IntPtr hwndParent, uint Flags);

    [DllImport("setupapi.dll", SetLastError=true)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

    [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool SetupDiGetDeviceInstanceIdW(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, StringBuilder DeviceInstanceId, uint DeviceInstanceIdSize, out uint RequiredSize);

    [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool SetupDiGetDevicePropertyW(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, ref DEVPROPKEY PropertyKey, out uint PropertyType, byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize, uint Flags);

    [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool SetupDiSetDevicePropertyW(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, ref DEVPROPKEY PropertyKey, uint PropertyType, byte[] PropertyBuffer, uint PropertyBufferSize, uint Flags);

    [DllImport("setupapi.dll", SetLastError=true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    static DEVPROPKEY FriendlyNameKey() {
        return new DEVPROPKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    }

    public static string[] FindPresent(string prefix) {
        var list = new List<string>();
        IntPtr h = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (h == INVALID_HANDLE_VALUE) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try {
            uint i = 0;
            while (true) {
                SP_DEVINFO_DATA d = new SP_DEVINFO_DATA();
                d.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                if (!SetupDiEnumDeviceInfo(h, i++, ref d)) {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 259) break; // ERROR_NO_MORE_ITEMS
                    throw new System.ComponentModel.Win32Exception(err);
                }
                uint required;
                var sb = new StringBuilder(1024);
                if (SetupDiGetDeviceInstanceIdW(h, ref d, sb, (uint)sb.Capacity, out required)) {
                    string id = sb.ToString();
                    if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) list.Add(id);
                }
            }
        } finally { SetupDiDestroyDeviceInfoList(h); }
        return list.ToArray();
    }

    public static string GetFriendlyName(string instanceId) {
        if(!IdentityWire.Allowed(instanceId)) throw new ArgumentException("KD parent required");
        IntPtr h = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (h == INVALID_HANDLE_VALUE) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try {
            uint i = 0;
            while (true) {
                SP_DEVINFO_DATA d = new SP_DEVINFO_DATA();
                d.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                if (!SetupDiEnumDeviceInfo(h, i++, ref d)) {
                    if (Marshal.GetLastWin32Error() == 259) break;
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }
                uint required;
                var sb = new StringBuilder(1024);
                if (!SetupDiGetDeviceInstanceIdW(h, ref d, sb, (uint)sb.Capacity, out required)) continue;
                if (!sb.ToString().Equals(instanceId, StringComparison.OrdinalIgnoreCase)) continue;
                var key = FriendlyNameKey();
                uint type;
                byte[] buf = new byte[4096];
                if (!SetupDiGetDevicePropertyW(h, ref d, ref key, out type, buf, (uint)buf.Length, out required, 0)) {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 1168) return null; // Property genuinely absent.
                    throw new System.ComponentModel.Win32Exception(error);
                }
                if(type != DEVPROP_TYPE_STRING || required < 2 || required > buf.Length || (required & 1) != 0) throw new InvalidOperationException("Invalid friendly name property");
                return Encoding.Unicode.GetString(buf, 0, (int)Math.Min(required, (uint)buf.Length)).TrimEnd('\0');
            }
        } finally { SetupDiDestroyDeviceInfoList(h); }
        return null;
    }

    public static void SetFriendlyName(string instanceId, string name) {
        if(!IdentityWire.Allowed(instanceId)) throw new ArgumentException("KD parent required");
        IntPtr h = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (h == INVALID_HANDLE_VALUE) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try {
            uint i = 0;
            while (true) {
                SP_DEVINFO_DATA d = new SP_DEVINFO_DATA();
                d.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                if (!SetupDiEnumDeviceInfo(h, i++, ref d)) {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 259) break;
                    throw new System.ComponentModel.Win32Exception(err);
                }
                uint required;
                var sb = new StringBuilder(1024);
                if (!SetupDiGetDeviceInstanceIdW(h, ref d, sb, (uint)sb.Capacity, out required)) continue;
                if (!sb.ToString().Equals(instanceId, StringComparison.OrdinalIgnoreCase)) continue;
                var key = FriendlyNameKey();
                byte[] bytes = Encoding.Unicode.GetBytes(name + "\0");
                if (!SetupDiSetDevicePropertyW(h, ref d, ref key, DEVPROP_TYPE_STRING, bytes, (uint)bytes.Length, 0))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return;
            }
            throw new InvalidOperationException("Device instance not found: " + instanceId);
        } finally { SetupDiDestroyDeviceInfoList(h); }
    }
}
