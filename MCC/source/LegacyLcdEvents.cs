using System;
using System.Collections.Generic;
using System.Globalization;
namespace MedvedControl.LegacyLcd
{
    // Event data only. No thread, device, timer or periodic refresh.
    internal sealed class LcdEvents
    {
        internal sealed class Pending
        {
            internal ulong Revision=1;
            internal int Attempts;
            internal long? Due;
            internal void Changed(long now){checked{++Revision;}Attempts=0;Due=now;}
        }
        internal sealed class Route
        {
            internal HidCollection Keyboard;
            internal bool Present;internal byte Presence;
            internal readonly Pending Time=new Pending(),Num=new Pending();
        }
        internal sealed class Delivery
        {
            internal string Node;internal Route Route;internal Pending Action;
            internal ulong Revision;internal long Due;internal bool Time,Present;internal byte Presence;
        }
        private readonly Dictionary<string,Route> routes=new Dictionary<string,Route>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,HidCollection> nums=new Dictionary<string,HidCollection>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> removed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly int[] RetryMs={100,250,750,1500};
        internal static bool IsNewKeyboard(HidCollection d)
        {
            if(d==null||d.VendorId!="0x0C45"||d.ProductId!="0x8009"||d.Usage!="0x0001"||
                String.IsNullOrEmpty(d.Path)||String.IsNullOrEmpty(d.UsbDevice)||!String.IsNullOrEmpty(d.Error))
                return false;
            return (d.UsagePage=="0xFF4D"&&d.FeatureReportBytes==64&&d.InputReportBytes==64&&d.OutputReportBytes==0)||
                IsStockPresenceKeyboard(d);
        }
        private static bool IsStockPresenceKeyboard(HidCollection d)
        {
            ushort revision;
            return IsStockClockKeyboard(d)&&d.BcdDevice!=null&&d.BcdDevice.Length==6&&
                d.BcdDevice.StartsWith("0x",StringComparison.OrdinalIgnoreCase)&&
                UInt16.TryParse(d.BcdDevice.Substring(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out revision)&&
                revision>=0x0016&&revision!=0x0102&&
                // A readable version label alone cannot enable the legacy NumPad presence command.
                (revision<0x1000||((revision&255)==0&&revision<=0x1500))&&
                Firmware.KdFirmwareImage.StockBetaVersion(revision).Length!=0;
        }
        internal static bool IsStockClockKeyboard(HidCollection d)
        {
            return d!=null&&d.VendorId=="0x0C45"&&d.ProductId=="0x8009"&&d.Usage=="0x0001"&&
                d.UsagePage=="0xFF13"&&d.FeatureReportBytes==65&&d.InputReportBytes==65&&d.OutputReportBytes==65&&
                !String.IsNullOrEmpty(d.Path)&&!String.IsNullOrEmpty(d.UsbDevice)&&String.IsNullOrEmpty(d.Error)&&
                d.Path.IndexOf("&mi_03",StringComparison.OrdinalIgnoreCase)>=0;
        }
        internal static bool IsKeyboard(HidCollection d){return IsLegacyKeyboard(d)||IsNewKeyboard(d)||IsStockClockKeyboard(d);}
        internal static bool IsLegacyKeyboard(HidCollection d)
        {
            return d!=null&&d.VendorId=="0x0C45"&&d.ProductId=="0x8009"&&d.BcdDevice=="0x0102"&&
                d.UsagePage=="0xFF13"&&d.Usage=="0x0001"&&d.FeatureReportBytes==65&&
                !String.IsNullOrEmpty(d.Path)&&!String.IsNullOrEmpty(d.UsbDevice)&&String.IsNullOrEmpty(d.Error)&&
                d.Product!=null&&d.Product.IndexOf("DP-KD-87A",StringComparison.OrdinalIgnoreCase)>=0;
        }
        internal static bool IsSideKeyboard(HidCollection d)
        {return (IsLegacyKeyboard(d)||IsNewKeyboard(d))&&d.UsbPort==4&&!String.IsNullOrEmpty(d.UsbHub)&&d.UsbHub.StartsWith(@"USB\VID_05E3&PID_0608",StringComparison.OrdinalIgnoreCase);}
        internal void Reset(){routes.Clear();nums.Clear();removed.Clear();}
        internal void Arrival(string node,long now)
        {
            if(String.IsNullOrEmpty(node))return;removed.Remove(node);routes.Remove(node);
            // A real USB action may reopen a previously exhausted delivery.
            foreach(Route r in routes.Values){if(r.Time.Attempts>0)r.Time.Changed(now);if(r.Num.Attempts>0)r.Num.Changed(now);}
        }
        internal void Removal(string node,long now)
        {
            if(String.IsNullOrEmpty(node))return;
            removed.Add(node);routes.Remove(node);nums.Remove(node);RefreshNum(now);
        }
        internal void Snapshot(List<HidCollection> rows,long now)
        {
            var present=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var uncertain=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(HidCollection row in rows)if(!String.IsNullOrEmpty(row.Error)&&row.Path!=null)uncertain.Add(row.Path);
            var nextNums=new Dictionary<string,HidCollection>(StringComparer.OrdinalIgnoreCase);
            foreach(HidCollection d in rows)
            {
                if(String.IsNullOrEmpty(d.UsbDevice)||removed.Contains(d.UsbDevice))continue;
                if(IsKeyboard(d))
                {
                    present.Add(d.UsbDevice);Route r;
                    if(!routes.TryGetValue(d.UsbDevice,out r)||!String.Equals(r.Keyboard.Path,d.Path,StringComparison.OrdinalIgnoreCase))
                    {r=new Route{Keyboard=d};routes[d.UsbDevice]=r;r.Time.Changed(now);if(IsSideKeyboard(d)||IsNewKeyboard(d))r.Num.Changed(now);}
                    else r.Keyboard=d;
                }
                else if(d.VendorId=="0x0C45"&&d.ProductId==(Firmware.NumRomWorker.SelectedModel==Firmware.NumPadModel.GMS?"0x8006":"0x8007")&&String.IsNullOrEmpty(d.Error))nextNums[d.UsbDevice]=d;
            }
            foreach(var pair in new List<KeyValuePair<string,Route>>(routes))
                if(!present.Contains(pair.Key)&&!uncertain.Contains(pair.Value.Keyboard.Path))routes.Remove(pair.Key);
            foreach(var pair in nums)if(uncertain.Contains(pair.Value.Path)&&!removed.Contains(pair.Key))nextNums[pair.Key]=pair.Value;
            nums.Clear();foreach(var pair in nextNums)nums.Add(pair.Key,pair.Value);
            RefreshNum(now);
        }
        private void RefreshNum(long now)
        {
            foreach(Route r in routes.Values)
            {
                if(!IsSideKeyboard(r.Keyboard)&&!IsNewKeyboard(r.Keyboard)){r.Num.Due=null;continue;}
                bool present=false;foreach(HidCollection n in nums.Values)if(PresenceWire.SameSidePort(r.Keyboard,n)){present=true;break;}
                byte presence=(byte)(IsSideKeyboard(r.Keyboard)?(present?2:1):0);
                if(r.Presence!=presence){r.Presence=presence;r.Present=present;r.Num.Changed(now);}
            }
        }
        internal void ClockChanged(long now){foreach(Route r in routes.Values)r.Time.Changed(now);}
        internal List<Delivery> Due(long now)
        {
            var result=new List<Delivery>();
            foreach(var pair in routes)foreach(bool time in new[]{true,false})
            {
                Pending p=time?pair.Value.Time:pair.Value.Num;
                if(p.Due.HasValue&&p.Due.Value<=now)result.Add(new Delivery{Node=pair.Key,Route=pair.Value,Action=p,Revision=p.Revision,Due=p.Due.Value,Time=time,Present=pair.Value.Present,Presence=pair.Value.Presence});
            }
            return result;
        }
        internal bool Observed(Delivery d)
        {Route r;return d!=null&&routes.TryGetValue(d.Node,out r)&&Object.ReferenceEquals(r,d.Route)&&d.Action.Revision==d.Revision;}
        internal bool Current(Delivery d)
        {Route r;return d!=null&&routes.TryGetValue(d.Node,out r)&&Object.ReferenceEquals(r,d.Route)&&d.Action.Revision==d.Revision&&d.Action.Due.HasValue&&d.Action.Due.Value==d.Due;}
        internal bool Complete(Delivery d,bool success,long now)
        {
            if(!Current(d))return false;
            if(success){d.Action.Due=null;d.Action.Attempts=0;}
            else {int attempt=d.Action.Attempts++;d.Action.Due=attempt<RetryMs.Length?(long?)(now+RetryMs[attempt]):null;}
            return true;
        }
        internal long? NextDue()
        {
            long? next=null;foreach(Route r in routes.Values)foreach(Pending p in new[]{r.Time,r.Num})
                if(p.Due.HasValue&&(!next.HasValue||p.Due.Value<next.Value))next=p.Due;
            return next;
        }
    }
}
