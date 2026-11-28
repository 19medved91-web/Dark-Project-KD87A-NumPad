// Inspects volume metadata at startup and on native arrival events.
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace MedvedControl.EventProtocol
{
    internal static class WindowsUsbFlash
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern uint GetDriveType(string root);
        [DllImport("kernel32.dll")] internal static extern uint GetLogicalDrives();
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string path,uint access,uint sharing,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle,uint code,byte[] input,uint inputBytes,byte[] output,uint outputBytes,out uint returned,IntPtr overlapped);
        internal static bool VolumeMask(IntPtr data,out uint mask)
        {
            mask=0;if(data==IntPtr.Zero)return false;int size=Marshal.ReadInt32(data);
            if(size<18||size>64)return false;byte[] bytes=new byte[size];Marshal.Copy(data,bytes,0,size);
            return UsbFlashData.VolumeMask(bytes,out mask);
        }
        internal static uint? Inspect(int letter)
        {
            if(letter<0||letter>=26)return null;string drive=((char)('A'+letter)).ToString();uint type=GetDriveType(drive+":\\");
            if(type!=2)return null;
            using(SafeFileHandle handle=CreateFile("\\\\.\\"+drive+":",0,7,IntPtr.Zero,3,0,IntPtr.Zero))
            {
                if(handle.IsInvalid)return null;byte[] query=new byte[12],header=new byte[8];uint returned;
                if(!DeviceIoControl(handle,0x2d1400,query,12,header,8,out returned,IntPtr.Zero)||returned!=8)return null;
                uint size=Wire.U32(header,4);if(size<36||size>65536)return null;byte[] descriptor=new byte[size];
                if(!DeviceIoControl(handle,0x2d1400,query,12,descriptor,size,out returned,IntPtr.Zero)||returned<36||returned>size)return null;
                Array.Resize(ref descriptor,(int)returned);byte[] number=new byte[12];
                if(!DeviceIoControl(handle,0x2d1080,null,0,number,12,out returned,IntPtr.Zero)||returned!=12)return null;
                uint device;return UsbFlashData.UsbRemovableDisk(type,descriptor,number,out device)?(uint?)device:null;
            }
        }
    }
}
