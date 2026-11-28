using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using MedvedControl.EventProtocol;
using MedvedControl.LegacyLcd;

namespace MedvedControl.Firmware
{
    internal sealed class KdMetadataBusyException : IOException
    {
        internal readonly string HidPath;
        internal readonly int Win32Error;
        internal KdMetadataBusyException(string path,int error)
            : base("Windows не предоставила доступ к HID-интерфейсу KD (Win32 "+error+"). Подключение KD пока не подтверждено.")
        {HidPath=path;Win32Error=error;}
    }

    internal static class KdFirmwareDiscovery
    {
        internal static bool IsLockedStockLightingInterface(string path,int error)
        {
            return (error==HidMetadataAccess.SharingViolation||error==HidMetadataAccess.LockViolation)&&
                path!=null&&path.StartsWith(@"\\?\hid#vid_0c45&pid_8009&mi_04#",StringComparison.OrdinalIgnoreCase);
        }

        private static ushort Hex(string text)
        {
            ushort value;
            if(text==null||!text.StartsWith("0x",StringComparison.OrdinalIgnoreCase)||
                !UInt16.TryParse(text.Substring(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out value))
                throw new InvalidDataException("Неверные метаданные HID.");
            return value;
        }
        internal static List<KdUsbLocation> Capture(HidHandleOwner owner,bool readKdProduct=false)
        {
            if(owner==null)throw new ArgumentNullException("owner");
            // One event-triggered capture may retry a brief outside lock.
            // Each attempt verifies the entire topology again.
            const int attempts=3;
            for(int attempt=1;;attempt++)
            {
                try
                {
                    return owner.Inspect(delegate(string path,Microsoft.Win32.SafeHandles.SafeFileHandle handle){
                        return Convert(ReadOnlyHid.ScanFirmware(path,handle,readKdProduct));
                    });
                }
                catch(KdMetadataBusyException)
                {
                    if(attempt==attempts)throw;
                    Thread.Sleep(80*attempt);
                }
            }
        }
        private static List<KdUsbLocation> Convert(List<HidCollection> rows)
        {
            var result=new List<KdUsbLocation>();
            var lockedLighting=new List<HidCollection>();
            foreach(var row in rows){
                if(row.MetadataOpenError==HidMetadataAccess.SharingViolation||row.MetadataOpenError==HidMetadataAccess.LockViolation){
                    if(IsLockedStockLightingInterface(row.Path,row.MetadataOpenError)&&
                        String.Equals(row.VendorId,"0x0C45",StringComparison.OrdinalIgnoreCase)&&
                        String.Equals(row.ProductId,"0x8009",StringComparison.OrdinalIgnoreCase)&&
                        String.Equals(row.UsagePage,"0x0059",StringComparison.OrdinalIgnoreCase)&&
                        String.Equals(row.Usage,"0x0001",StringComparison.OrdinalIgnoreCase)){
                        lockedLighting.Add(row);
                        continue;
                    }
                    throw new KdMetadataBusyException(row.Path,row.MetadataOpenError);
                }
                if(!String.IsNullOrEmpty(row.Error))throw new InvalidDataException(row.Error);
                ushort vid=Hex(row.VendorId),pid=Hex(row.ProductId),page=Hex(row.UsagePage),usage=Hex(row.Usage);
                bool service=HidServiceContract.MatchesCollection(1,vid,pid,page,usage,
                    row.FeatureReportBytes,row.InputReportBytes,row.OutputReportBytes);
                bool rom=KdRomProtocol.MatchesBootCollection(vid,pid,page,usage,
                    row.InputReportBytes,row.OutputReportBytes,row.FeatureReportBytes);
                bool legacy=KdRomProtocol.MatchesLegacyCollection(row.Path,vid,pid,page,usage,row.FeatureReportBytes);
                result.Add(new KdUsbLocation(row.Path,row.UsbHub,row.UsbPort,row.UsbDevice,service,rom,legacy,Hex(row.BcdDevice),row.Product));
            }
            foreach(var row in lockedLighting){
                // Keep topology visible to the endpoint checks. A locked LampArray
                // can never be selected as a control endpoint.
                var sibling=new KdUsbLocation(row.Path,row.UsbHub,row.UsbPort,row.UsbDevice,false,false);
                if(!result.Exists(control=>control.Legacy&&!control.Service&&!control.Rom&&sibling.SamePort(control)&&
                    String.Equals(control.Device,sibling.Device,StringComparison.OrdinalIgnoreCase)))
                    throw new KdMetadataBusyException(row.Path,row.MetadataOpenError);
                result.Add(sibling);
            }
            return result;
        }
    }
}
