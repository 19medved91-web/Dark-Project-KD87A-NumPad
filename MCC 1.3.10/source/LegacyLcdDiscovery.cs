// Host compatibility source adapted from MEDVED_NUM_PRESENCE_EVENT_FIX1; not firmware code.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl.LegacyLcd
{
    public sealed class ReportValue
    {
        public string Kind { get; set; }
        public string UsagePage { get; set; }
        public byte ReportId { get; set; }
        public ushort BitSize { get; set; }
        public ushort ReportCount { get; set; }
    }

    public sealed class HidCollection
    {
        public string Path { get; set; }
        public string VendorId { get; set; }
        public string ProductId { get; set; }
        public string BcdDevice { get; set; }
        public string Manufacturer { get; set; }
        public string Product { get; set; }
        public string UsagePage { get; set; }
        public string Usage { get; set; }
        public ushort InputReportBytes { get; set; }
        public ushort OutputReportBytes { get; set; }
        public ushort FeatureReportBytes { get; set; }
        public List<ReportValue> Values { get; set; }
        public List<string> Warnings { get; set; }
        public string Error { get; set; }
        internal int MetadataOpenError { get; set; }
        public string UsbHub { get; set; }
        public uint UsbPort { get; set; }
        public string UsbDevice { get; set; }
    }

    public static class ReadOnlyHid
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct InterfaceData
        {
            public uint Size;
            public Guid ClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid Format;
            public uint Id;
        }

        private static readonly Guid HidInterfacePropertyFormat=new Guid("CBF38310-4A17-4310-A1EB-247F0B67593B");

        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes
        {
            public uint Size;
            public ushort VendorId;
            public ushort ProductId;
            public ushort VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Caps
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [DllImport("hid.dll", ExactSpelling = true)]
        private static extern void HidD_GetHidGuid(out Guid guid);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid guid, IntPtr enumerator, IntPtr parent, uint flags);

        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid, uint index, ref InterfaceData data);

        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref InterfaceData data, IntPtr detail, uint detailSize, out uint required, IntPtr device);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInterfacePropertyW(IntPtr set, ref InterfaceData data,
            ref PropertyKey key, out uint type, [Out] byte[] value, uint capacity, out uint size, uint flags);

        [DllImport("setupapi.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetAttributes(SafeFileHandle handle, ref Attributes attributes);

        [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr data);

        [DllImport("hid.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_FreePreparsedData(IntPtr data);

        [DllImport("hid.dll", ExactSpelling = true)]
        private static extern int HidP_GetCaps(IntPtr data, out Caps caps);

        [DllImport("hid.dll", ExactSpelling = true)]
        private static extern int HidP_GetValueCaps(int reportType, IntPtr values, ref ushort count, IntPtr data);

        [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetProductString(SafeFileHandle handle, IntPtr buffer, uint size);

        [DllImport("hid.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_GetManufacturerString(SafeFileHandle handle, IntPtr buffer, uint size);

        private const int HidSuccess = 0x00110000;

        private static string Hex(ushort value)
        {
            return "0x" + value.ToString("X4");
        }

        private static ushort ReadHidUsageProperty(IntPtr set, ref InterfaceData info, uint propertyId)
        {
            const uint uint16PropertyType=5;
            var key=new PropertyKey { Format=HidInterfacePropertyFormat, Id=propertyId };
            var value=new byte[2];
            uint type,size;
            if(!SetupDiGetDeviceInterfacePropertyW(set,ref info,ref key,out type,value,(uint)value.Length,out size,0)||
                type!=uint16PropertyType||size!=value.Length)
                return 0;
            return BitConverter.ToUInt16(value,0);
        }

        internal static string KdModelFromProduct(string product)
        {
            switch((product??"").ToUpperInvariant()){
                case "DP-KD-87A-000101-GAM":
                case "DP-KD-87A-000102-GAM":return "GAM";
                case "KD-87A-000101-GMS":
                case "DP-KD-87A-000102-GMS":return "GMS";
                // The common MEDVED descriptor DP-KD-87A-000101-GMS is shared.
                default:return "";
            }
        }

        internal static string GetString(SafeFileHandle handle, bool product)
        {
            const uint length = 256;
            IntPtr buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                Marshal.Copy(new byte[length], 0, buffer, (int)length);
                bool ok = product ? HidD_GetProductString(handle, buffer, length) : HidD_GetManufacturerString(handle, buffer, length);
                return ok ? Marshal.PtrToStringUni(buffer) : null;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevInfo { public uint Size; public Guid Class; public uint DevInst; public IntPtr Reserved; }
        [DllImport("setupapi.dll",EntryPoint="SetupDiGetDeviceInterfaceDetailW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool DetailWithNode(IntPtr set,ref InterfaceData info,IntPtr detail,uint size,out uint need,ref DevInfo node);
        [DllImport("cfgmgr32.dll",ExactSpelling=true)] private static extern uint CM_Get_Parent(out uint parent,uint dev,uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint CM_Get_Device_IDW(uint dev,System.Text.StringBuilder text,int size,uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern uint CM_Get_DevNode_Registry_PropertyW(uint dev,uint prop,out uint type,byte[] data,ref uint size,uint flags);
        private static void AttachTopology(HidCollection row,uint node) {
            for(int depth=0;depth<16;depth++) {
                var id=new System.Text.StringBuilder(1024);
                if(CM_Get_Device_IDW(node,id,id.Capacity,0)!=0) return;
                string text=id.ToString().ToUpperInvariant();
                if(text.StartsWith("USB\\VID_0C45&PID_") && text.IndexOf("&MI_")<0) {
                    row.UsbDevice=text;
                    uint type,size=4;byte[] address=new byte[4];
                    if(CM_Get_DevNode_Registry_PropertyW(node,0x1d,out type,address,ref size,0)==0 && type==4 && size==4)
                        row.UsbPort=BitConverter.ToUInt32(address,0);
                    uint parent;if(CM_Get_Parent(out parent,node,0)!=0)return;
                    var hub=new System.Text.StringBuilder(1024);
                    if(CM_Get_Device_IDW(parent,hub,hub.Capacity,0)==0)row.UsbHub=hub.ToString();
                    return;
                }
                uint next;if(CM_Get_Parent(out next,node,0)!=0)return;node=next;
            }
        }

        private static void ReadValues(IntPtr preparsed, int kind, ushort expected, HidCollection row)
        {
            if (expected == 0) return;
            if (expected > 8192) throw new InvalidOperationException("Unexpected HID value capability count.");
            // HIDP_VALUE_CAPS has a fixed ABI size of 72 bytes on x86 and x64.
            const int stride = 72;
            IntPtr buffer = Marshal.AllocHGlobal(expected * stride);
            try
            {
                ushort count = expected;
                int status = HidP_GetValueCaps(kind, buffer, ref count, preparsed);
                if (status != HidSuccess)
                {
                    row.Warnings.Add("HidP_GetValueCaps(" + kind + "): 0x" + status.ToString("X8"));
                    return;
                }
                if (count > expected) throw new InvalidOperationException("Invalid HID capability buffer count.");
                string name = kind == 0 ? "input" : kind == 1 ? "output" : "feature";
                for (int i = 0; i < count; i++)
                {
                    IntPtr value = IntPtr.Add(buffer, i * stride);
                    row.Values.Add(new ReportValue {
                        Kind = name,
                        UsagePage = Hex(unchecked((ushort)Marshal.ReadInt16(value, 0))),
                        ReportId = Marshal.ReadByte(value, 2),
                        BitSize = unchecked((ushort)Marshal.ReadInt16(value, 18)),
                        ReportCount = unchecked((ushort)Marshal.ReadInt16(value, 20))
                    });
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public static List<HidCollection> Scan()
        {return Scan(false,null,null);}
        // Separate caller: these ROM rows must never enter the LCD relay.
        internal static List<HidCollection> ScanFirmware(string ownedPath,SafeFileHandle ownedHandle,bool readKdProduct)
        {return Scan(true,ownedPath,ownedHandle,readKdProduct);}
        private static List<HidCollection> Scan(bool firmware,string ownedPath,SafeFileHandle ownedHandle,bool readKdProduct=false)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new PlatformNotSupportedException("Run this check on Windows with the KD87A attached.");
            if (Marshal.SizeOf(typeof(Caps)) != 64 || Marshal.SizeOf(typeof(Attributes)) != 12)
                throw new InvalidOperationException("Unexpected native HID structure layout.");
            List<HidCollection> rows = new List<HidCollection>();
            Guid guid;
            HidD_GetHidGuid(out guid);
            IntPtr set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12);
            if (set == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                for (uint index = 0; ; index++)
                {
                    InterfaceData info = new InterfaceData();
                    info.Size = (uint)Marshal.SizeOf(typeof(InterfaceData));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref info))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == 259) break;
                        throw new Win32Exception(error);
                    }
                    uint needed;
                    DevInfo node=new DevInfo();node.Size=(uint)Marshal.SizeOf(typeof(DevInfo));
                    DetailWithNode(set,ref info,IntPtr.Zero,0,out needed,ref node);
                    if (needed < 8 || needed > 65536) throw new InvalidOperationException("Unexpected HID path buffer size.");
                    IntPtr detail = Marshal.AllocHGlobal((int)needed);
                    string path;
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!DetailWithNode(set, ref info, detail, needed, out needed, ref node))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                    if (String.IsNullOrEmpty(path)) throw new InvalidOperationException("Invalid HID collection path.");

                    // Only an error on the target's observed path is retained.
                    // Successful handles are identified by HidD_GetAttributes.
                    bool targetHint = path.IndexOf("vid_0c45&pid_8009", StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf(firmware?"vid_0c45&pid_7140":Firmware.NumRomWorker.SelectedModel==Firmware.NumPadModel.GMS?"vid_0c45&pid_8006":"vid_0c45&pid_8007", StringComparison.OrdinalIgnoreCase) >= 0;
                    if(firmware&&!targetHint)continue;
                    // The firmware caller serializes this borrow with open/close.
                    // Reopening an exclusively held HID collection fails even
                    // when the second request asks only for metadata.
                    bool borrowed=ownedHandle!=null&&String.Equals(path,ownedPath,StringComparison.OrdinalIgnoreCase);
                    using (var metadata=borrowed?null:HidMetadataAccess.Inspect(path))
                    {
                        SafeFileHandle handle=borrowed?ownedHandle:metadata.Handle;
                        if (handle.IsInvalid)
                        {
                            int error = metadata.Error;
                            if (targetHint)
                            {
                                var failed=new HidCollection { Path=path, MetadataOpenError=error,
                                    Error="Open for metadata failed: " + new Win32Exception(error).Message };
                                if(firmware&&Firmware.KdFirmwareDiscovery.IsLockedStockLightingInterface(path,error))
                                {
                                    // Read UsagePage and UsageId from the enumerated interface
                                    // without opening the locked HID collection again.
                                    ushort page=ReadHidUsageProperty(set,ref info,2);
                                    ushort usage=page==0x0059?ReadHidUsageProperty(set,ref info,3):(ushort)0;
                                    if(usage==1)
                                    {
                                        failed.VendorId=Hex(0x0C45);
                                        failed.ProductId=Hex(0x8009);
                                        failed.UsagePage=Hex(page);
                                        failed.Usage=Hex(usage);
                                        AttachTopology(failed,node.DevInst);
                                    }
                                }
                                rows.Add(failed);
                            }
                            continue;
                        }
                        Attributes attributes = new Attributes();
                        attributes.Size = (uint)Marshal.SizeOf(typeof(Attributes));
                        if (!HidD_GetAttributes(handle, ref attributes))
                        {
                            int error = Marshal.GetLastWin32Error();
                            if (targetHint) rows.Add(new HidCollection { Path = path, Error = "GetAttributes failed: " + new Win32Exception(error).Message });
                            continue;
                        }
                        if (attributes.VendorId != 0x0C45 || (attributes.ProductId != 0x8009 && attributes.ProductId != (firmware?0x7140:Firmware.NumRomWorker.SelectedModel==Firmware.NumPadModel.GMS?0x8006:0x8007))) continue;
                        HidCollection row = new HidCollection {
                            Path = path,
                            VendorId = Hex(attributes.VendorId),
                            ProductId = Hex(attributes.ProductId),
                            BcdDevice = Hex(attributes.VersionNumber),
                            Product = firmware?null:GetString(handle, true),
                            Manufacturer = firmware?null:GetString(handle, false),
                            Values = new List<ReportValue>(),
                            Warnings = new List<string>()
                        };
                        rows.Add(row);
                        AttachTopology(row,node.DevInst);
                        IntPtr preparsed;
                        if (!HidD_GetPreparsedData(handle, out preparsed))
                        {
                            row.Error = "GetPreparsedData failed: " + new Win32Exception(Marshal.GetLastWin32Error()).Message;
                            continue;
                        }
                        try
                        {
                            Caps caps;
                            int status = HidP_GetCaps(preparsed, out caps);
                            if (status != HidSuccess)
                            {
                                row.Error = "HidP_GetCaps: 0x" + status.ToString("X8");
                                continue;
                            }
                            row.UsagePage = Hex(caps.UsagePage);
                            row.Usage = Hex(caps.Usage);
                            row.InputReportBytes = caps.InputReportByteLength;
                            row.OutputReportBytes = caps.OutputReportByteLength;
                            row.FeatureReportBytes = caps.FeatureReportByteLength;
                            if(firmware&&readKdProduct&&
                                Firmware.KdRomProtocol.MatchesLegacyCollection(path,attributes.VendorId,attributes.ProductId,
                                    caps.UsagePage,caps.Usage,caps.FeatureReportByteLength))
                                row.Product=GetString(handle,true);
                            if(!firmware){
                                ReadValues(preparsed, 0, caps.NumberInputValueCaps, row);
                                ReadValues(preparsed, 1, caps.NumberOutputValueCaps, row);
                                ReadValues(preparsed, 2, caps.NumberFeatureValueCaps, row);
                            }
                        }
                        catch (Exception ex) { row.Error = ex.Message; }
                        finally { HidD_FreePreparsedData(preparsed); }
                    }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return rows;
        }
    }
}
