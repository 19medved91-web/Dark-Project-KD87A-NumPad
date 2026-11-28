// Host compatibility source adapted from MEDVED_NUM_PRESENCE_EVENT_FIX1; not firmware code.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

using System.Threading;
using Microsoft.Win32.SafeHandles;


namespace MedvedControl.LegacyLcd {
 public static class PresenceWire {
  public static byte[] TimePacket(DateTime time) {
   if(time.Year<2000 || time.Year>2099)throw new ArgumentOutOfRangeException("time");
   byte[] p=new byte[65];p[1]=4;p[2]=0x28;p[3]=0x5a;p[4]=(byte)(time.Year-2000);
   p[5]=(byte)time.Month;p[6]=(byte)time.Day;p[7]=(byte)time.Hour;p[8]=(byte)time.Minute;p[9]=(byte)time.Second;return p;
  }
  // Existing direct time packet. OS acceptance is not a firmware time readback.
  public static void SendTime(string path,bool stockClock) {
   using(var lease=HidMetadataAccess.OpenRuntime(path,0,250)) {
    if(lease.Error!=0)throw new Win32Exception(lease.Error,"KD is busy/unavailable");
    var h=lease.Handle;
    if(stockClock) {
     // A cold or recently used collection can return empty data or another
     // command's reply. Prove the opened handle from its HID descriptor.
     if(!EventProtocol.WindowsHidFeatureEndpoint.IsStockClockTarget(h,path))
      throw new InvalidOperationException("KD clock HID collection changed");
     SendStockTime(h);
     return;
    }
    byte[] before=new byte[65];
    if(!HidD_GetFeature(h,before,65) || !Runtime(before))throw new InvalidOperationException("No positive MEDVED runtime identity");
    for(int i=0;i<2;i++) {
     TimeZoneInfo.ClearCachedData();byte[] packet=TimePacket(DateTime.Now);
     if(!HidD_SetFeature(h,packet,65))throw new Win32Exception(Marshal.GetLastWin32Error(),"Time SET_FEATURE");
     if(i==0)Thread.Sleep(80);
    }
   }
  }
  static byte[] StockClockCommand(byte subcommand) {
   var packet=new byte[65];packet[1]=4;packet[2]=subcommand;return packet;
  }
  static void StockClockSet(SafeFileHandle h,byte[] packet) {
   if(!HidD_SetFeature(h,packet,65))throw new Win32Exception(Marshal.GetLastWin32Error(),"KD clock SET_FEATURE");
  }
  static void StockClockAck(SafeFileHandle h,byte subcommand) {
   var reply=new byte[65];
   for(int attempt=0;attempt<12;attempt++) {
    Array.Clear(reply,0,reply.Length);
    if(HidD_GetFeature(h,reply,65)&&reply[0]==0&&reply[1]==4&&reply[2]==subcommand) {
     if(reply[4]==1)return;
     if(reply[4]==0xff)throw new InvalidOperationException("KD rejected clock command 04/"+subcommand.ToString("X2"));
    }
    Thread.Sleep(10);
   }
   throw new TimeoutException("KD clock acknowledgement timed out for 04/"+subcommand.ToString("X2"));
  }
  static void CloseStockClock(SafeFileHandle h) {
   StockClockSet(h,StockClockCommand(2));
   StockClockAck(h,2);
   // Stock consumes GET in foreground before releasing vendor state.
   Thread.Sleep(20);
  }
  static void SendStockTime(SafeFileHandle h) {
   // Stock 04/28 first arms a transfer. GET advances it to state 6.
   // One data report then takes the native state machine to completion.
   byte[] begin=StockClockCommand(0x28);
   begin[9]=1;
   StockClockSet(h,begin);
   bool closed=false;
   try {
    StockClockAck(h,0x28);
    Thread.Sleep(20);
    TimeZoneInfo.ClearCachedData();
    StockClockSet(h,TimePacket(DateTime.Now));
    Thread.Sleep(80);
    CloseStockClock(h);
    closed=true;
   } finally {
    // If the data was never accepted, a first close can drain its slot.
    // A second close can then clear state 3. Keep the original failure.
    if(!closed)for(int attempt=0;attempt<2;attempt++) {
     try {CloseStockClock(h);break;}
     catch(Win32Exception) {}
     catch(InvalidOperationException) {}
     catch(TimeoutException) {}
    }
   }
  }
  [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
  static extern bool HidD_GetFeature(SafeFileHandle h,[In,Out]byte[] b,uint n);
  [DllImport("hid.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.U1)]
  static extern bool HidD_SetFeature(SafeFileHandle h,byte[] b,uint n);
  public static byte[] Packet(bool present,ushort seq) {
   byte[] p=new byte[65];p[1]=4;p[2]=0x7c;p[3]=4;p[4]=1;
   p[5]=(byte)'M';p[6]=(byte)'R';p[7]=(byte)'G';p[8]=(byte)'3';
   p[9]=(byte)(present?1:0);p[10]=0x50;p[13]=(byte)seq;p[14]=(byte)(seq>>8);return p;
  }
  static bool Magic(byte[] p,string s) {
   for(int i=0;i<4;i++)if(p[5+i]!=(byte)s[i])return false;return true;
  }
  public static bool Runtime(byte[] p) {
   if(p==null || p.Length!=65 || p[1]!=4)return false;
   if(p[4]==1 && ((p[2]==0x7c && Magic(p,"MRG3")) || (p[2]==0x7d && Magic(p,"MVD2"))))return true;
   // Existing acknowledged-format TIME channel, not an ISP command header.
   return p[2]==0x28 && p[3]==0x5a && p[4]<100 && p[5]>=1 && p[5]<=12 &&
          p[6]>=1 && p[6]<=31 && p[7]<24 && p[8]<60 && p[9]<60;
  }
  public static bool Accepted(byte[] p,bool present,ushort seq) {
   return Runtime(p) && p[2]==0x7c && p[3]==4 && p[9]==1 && p[10]==(present?1:0) &&
          p[12]==0x50 && p[13]==(byte)seq && p[14]==(byte)(seq>>8);
  }
  public static void Send(string path,bool present,ushort seq) {
   using(var lease=HidMetadataAccess.OpenRuntime(path,0)) {
    if(lease.Error!=0)throw new Win32Exception(lease.Error,"KD is busy/unavailable; presence deferred");
    var h=lease.Handle;
    byte[] before=new byte[65];
    if(!HidD_GetFeature(h,before,65) || !Runtime(before))
     throw new InvalidOperationException("No positive MEDVED runtime identity; RX="+BitConverter.ToString(before,0,16));
    byte[] request=Packet(present,seq);
    if(!HidD_SetFeature(h,request,65))throw new Win32Exception(Marshal.GetLastWin32Error(),"Presence SET_FEATURE");
    for(int i=0;i<10;i++) {
     byte[] reply=new byte[65];
     if(HidD_GetFeature(h,reply,65) && Accepted(reply,present,seq))return;
     Thread.Sleep(5);
    }
    throw new InvalidOperationException("No correlated presence ACK; state not marked delivered");
   }
  }
  public static bool SameSidePort(HidCollection kd,HidCollection num) {
   return kd!=null && num!=null && kd.UsbPort==4 && num.UsbPort==2 &&
     !String.IsNullOrEmpty(kd.UsbHub) && kd.UsbHub.StartsWith(@"USB\VID_05E3&PID_0608",StringComparison.OrdinalIgnoreCase) &&
     String.Equals(kd.UsbHub,num.UsbHub,StringComparison.OrdinalIgnoreCase) && num.VendorId=="0x0C45" && num.ProductId==(Firmware.NumRomWorker.SelectedModel==Firmware.NumPadModel.GMS?"0x8006":"0x8007");
  }
 }
}
