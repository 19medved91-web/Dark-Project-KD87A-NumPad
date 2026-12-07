// Native enumeration is invoked only by the application, never software-only tests.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
namespace MedvedControl.EventProtocol
{
    internal static class WindowsHidDiscovery
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct InterfaceData { internal uint Size;internal Guid Class;internal uint Flags;internal IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Filter { internal uint Size,Type,Reserved;internal Guid Class;internal short Name; }
        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceData {internal uint Size;internal Guid Class;internal uint DevInst;internal IntPtr Reserved;}
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey {internal Guid Format;internal uint Id;}
        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid guid,IntPtr enumerator,IntPtr window,uint flags);
        [DllImport("setupapi.dll",SetLastError=true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set,IntPtr info,ref Guid guid,uint index,ref InterfaceData value);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,ref InterfaceData value,IntPtr detail,uint size,out uint needed,IntPtr info);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,ref InterfaceData value,IntPtr detail,uint size,out uint needed,ref DeviceData info);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set,ref DeviceData info,ref PropertyKey key,out uint type,byte[] data,uint size,out uint needed,uint flags);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr RegisterDeviceNotification(IntPtr window,ref Filter filter,uint flags);
        [DllImport("user32.dll")] internal static extern bool UnregisterDeviceNotification(IntPtr handle);
        internal static IntPtr Subscribe(IntPtr window,out Guid hidClass)
        {
            HidD_GetHidGuid(out hidClass);
            var filter=new Filter{Size=(uint)Marshal.SizeOf(typeof(Filter)),Type=5,Class=hidClass};
            return RegisterDeviceNotification(window,ref filter,0);
        }
        internal static string NotificationPath(IntPtr native,Guid hidClass)
        {
            if(native==IntPtr.Zero)return null;
            int size=Marshal.ReadInt32(native);
            if(size<30||size>HidNotificationData.MaxBytes||(size&1)!=0)return null;
            byte[] data=new byte[size];Marshal.Copy(native,data,0,size);
            return HidNotificationData.ReadPath(data,hidClass);
        }
        private static Exception Error(string operation)
        { int code=Marshal.GetLastWin32Error();return new Win32Exception(code,operation+" (Win32 "+code+")"); }
        private static Guid ContainerId(IntPtr set,ref DeviceData info)
        {
            var key=new PropertyKey{Format=new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"),Id=2};
            uint type,size;var data=new byte[16];
            return SetupDiGetDevicePropertyW(set,ref info,ref key,out type,data,16,out size,0)&&type==13&&size==16?new Guid(data):Guid.Empty;
        }
        internal static HidDiscoverySnapshot Capture()
        {
            IntPtr set=new IntPtr(-1);var entries=new List<HidPresenceEntry>();var lamps=new List<HidLampEntry>();var uncertain=new List<string>();
            var numControls=new List<string>();
            try
            {
                Guid guid;HidD_GetHidGuid(out guid);
                set=SetupDiGetClassDevs(ref guid,IntPtr.Zero,IntPtr.Zero,0x12);
                if(set==new IntPtr(-1))throw Error("Enumerate HID interfaces");
                for(uint index=0;;index++)
                {
                    var value=new InterfaceData{Size=(uint)Marshal.SizeOf(typeof(InterfaceData))};
                    if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,index,ref value))
                    { if(Marshal.GetLastWin32Error()==259)break;throw Error("Read HID interface"); }
                    uint needed;
                    bool probe=SetupDiGetDeviceInterfaceDetail(set,ref value,IntPtr.Zero,0,out needed,IntPtr.Zero);
                    int probeError=Marshal.GetLastWin32Error();
                    if(probe||probeError!=122||needed<6||needed>HidNotificationData.MaxBytes||(needed&1)!=0)
                        throw new InvalidOperationException("Invalid HID interface detail size");
                    IntPtr buffer=Marshal.AllocHGlobal((int)needed);
                    try
                    {
                        Marshal.Copy(new byte[needed],0,buffer,(int)needed);
                        Marshal.WriteInt32(buffer,IntPtr.Size==8?8:6);
                        uint returned;
                        var info=new DeviceData{Size=(uint)Marshal.SizeOf(typeof(DeviceData))};
                        if(!SetupDiGetDeviceInterfaceDetail(set,ref value,buffer,needed,out returned,ref info))throw Error("Read HID collection path");
                        if(returned<6||returned>needed||(returned&1)!=0)throw new InvalidOperationException("Invalid returned HID path size");
                        byte[] data=new byte[returned];Marshal.Copy(buffer,data,0,data.Length);
                        string path=HidNotificationData.ReadUtf16(data,4);
                        if(string.IsNullOrEmpty(path))throw new InvalidOperationException("Missing terminated HID collection path");
                        try
                        {
                            byte lamp;ushort vendor,product;bool numControl;
                            byte target=WindowsHidFeatureEndpoint.InspectCollection(path,out lamp,out vendor,out product,out numControl);
                            if(numControl)numControls.Add(path);
                            if(target!=0||lamp!=0){
                                Guid container=ContainerId(set,ref info);
                                if(target!=0)entries.Add(new HidPresenceEntry(path,target,container,info.DevInst));
                                if(lamp!=0)lamps.Add(new HidLampEntry(path,lamp,vendor,product,container));
                            }
                        }
                        catch(Exception) { uncertain.Add(path); } // An unreadable path is not evidence of removal.
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
                return new HidDiscoverySnapshot(true,uncertain.Count==0?null:"Some HID collection metadata could not be read",entries.ToArray(),uncertain.ToArray(),lamps.ToArray(),numControls.ToArray());
            }
            catch(Exception ex) { return new HidDiscoverySnapshot(false,ex.Message,new HidPresenceEntry[0],new string[0]); }
            finally { if(set!=new IntPtr(-1))SetupDiDestroyDeviceInfoList(set); }
        }
    }
}
