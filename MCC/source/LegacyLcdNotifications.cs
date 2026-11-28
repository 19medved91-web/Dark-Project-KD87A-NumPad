// Host compatibility source adapted from MEDVED_NUM_PRESENCE_EVENT_FIX1; not firmware code.
using System;
using System.Runtime.InteropServices;
namespace MedvedControl.LegacyLcd {
 public sealed class UsbNotifications:IDisposable {
  [StructLayout(LayoutKind.Explicit,Size=416)]
  struct Filter {
   [FieldOffset(0)] public uint Size;
   [FieldOffset(8)] public uint Type;
   [FieldOffset(16)] public Guid ClassGuid;
  }
  [UnmanagedFunctionPointer(CallingConvention.Winapi)]
  delegate uint Callback(IntPtr handle,IntPtr context,uint action,IntPtr data,uint bytes);
  [DllImport("cfgmgr32.dll",ExactSpelling=true)]
  static extern uint CM_Register_Notification(ref Filter filter,IntPtr context,Callback callback,out IntPtr handle);
  [DllImport("cfgmgr32.dll",ExactSpelling=true)]
  static extern uint CM_Unregister_Notification(IntPtr handle);
  static readonly Guid UsbDeviceGuid=new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");
  static readonly Guid HidGuid=new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
  readonly Callback callback;
  readonly Action<bool,string> receive;
  readonly Action ready;
  IntPtr handle,hidHandle;
  public UsbNotifications(Action<bool,string> receive,Action ready) {
   this.receive=receive;this.ready=ready;callback=OnNotify;
   try{Register(UsbDeviceGuid,out handle);Register(HidGuid,out hidHandle);}catch{Dispose();throw;}
  }
  void Register(Guid kind,out IntPtr registration) {
   Filter f=new Filter();f.Size=(uint)Marshal.SizeOf(typeof(Filter));f.ClassGuid=kind;
   uint code=CM_Register_Notification(ref f,IntPtr.Zero,callback,out registration);
   if(code!=0)throw new InvalidOperationException("CM_Register_Notification: CR=0x"+code.ToString("X8"));
  }
  public static string NodeFromLink(string link) {
   if(String.IsNullOrEmpty(link))return null;
   string[] parts=link.ToUpperInvariant().Split('#');
   if(parts.Length!=4 || parts[0]!=@"\\?\USB" || parts[1].IndexOf("&MI_",StringComparison.Ordinal)>=0)return null;
   if(parts[1]!="VID_0C45&PID_8007" && parts[1]!="VID_0C45&PID_8006" && parts[1]!="VID_0C45&PID_8009")return null;
   if(parts[2].Length==0)return null;
   return "USB\\"+parts[1]+"\\"+parts[2];
  }
  uint OnNotify(IntPtr registration,IntPtr context,uint action,IntPtr data,uint bytes) {
   // CM callback only copies the action/address; no enumeration, HID or waits.
   try {
    if(data==IntPtr.Zero || action>1 || bytes<26 || bytes>65536 || (bytes&1)!=0 || Marshal.ReadInt32(data)!=0)return 0;
    Guid kind=(Guid)Marshal.PtrToStructure(IntPtr.Add(data,8),typeof(Guid));
    if(kind!=UsbDeviceGuid && kind!=HidGuid)return 0;
    string link=Marshal.PtrToStringUni(IntPtr.Add(data,24),(int)(bytes-24)/2);
    int end=link.IndexOf('\0');if(end<0)return 0;link=link.Substring(0,end);
    if(kind==HidGuid) {
     if(action==0 && (link.StartsWith(@"\\?\HID#VID_0C45&PID_8007",StringComparison.OrdinalIgnoreCase) ||link.StartsWith(@"\\?\HID#VID_0C45&PID_8006",StringComparison.OrdinalIgnoreCase) ||
                     link.StartsWith(@"\\?\HID#VID_0C45&PID_8009",StringComparison.OrdinalIgnoreCase)))ready();
    } else {string node=NodeFromLink(link);if(node!=null)receive(action==0,node);}
   }catch { /* A native PnP callback always returns ERROR_SUCCESS. */ }
   return 0;
  }
  public void Dispose() {
   IntPtr h=handle;handle=IntPtr.Zero;
   if(h!=IntPtr.Zero)CM_Unregister_Notification(h);
   h=hidHandle;hidHandle=IntPtr.Zero;
   if(h!=IntPtr.Zero)CM_Unregister_Notification(h);
   GC.KeepAlive(callback);
  }
 }
}
