// Snapshot and notification data only. No device access, scheduling or MCU model.
using System;
using System.Collections.Generic;
using System.Text;
namespace MedvedControl.EventProtocol
{
    internal sealed class HidPresenceEntry
    {
        internal readonly string Path;
        internal readonly byte Target;
        internal readonly Guid ContainerId;
        internal HidPresenceEntry(string path,byte target)
            :this(path,target,Guid.Empty){}
        internal HidPresenceEntry(string path,byte target,Guid container)
        { if(string.IsNullOrEmpty(path)||(target!=1&&target!=2))throw new ArgumentException("Verified collection identity required");Path=path;Target=target;ContainerId=container; }
    }
    internal sealed class HidLampEntry
    {
        internal readonly string Path;
        internal readonly byte Target;
        internal readonly ushort Vendor,Product;
        internal readonly Guid ContainerId;
        internal HidLampEntry(string path,byte target,ushort vendor,ushort product,Guid container)
        {Path=path;Target=target;Vendor=vendor;Product=product;ContainerId=container;}
    }
    internal sealed class HidDiscoverySnapshot
    {
        internal readonly bool Ok;
        internal readonly string Error;
        internal readonly HidPresenceEntry[] Entries;
        internal readonly string[] UncertainPaths;
        internal readonly HidLampEntry[] Lamps;
        internal HidDiscoverySnapshot(bool ok,string error,HidPresenceEntry[] entries,string[] uncertain)
            :this(ok,error,entries,uncertain,new HidLampEntry[0]){}
        internal HidDiscoverySnapshot(bool ok,string error,HidPresenceEntry[] entries,string[] uncertain,HidLampEntry[] lamps)
        { Ok=ok;Error=error;Entries=(HidPresenceEntry[])entries.Clone();UncertainPaths=(string[])uncertain.Clone();Lamps=(HidLampEntry[])lamps.Clone(); }
    }
    internal sealed class HidDiscoveryState
    {
        private Dictionary<string,HidPresenceEntry> known=new Dictionary<string,HidPresenceEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Action<HidPresenceEntry> added;
        private readonly Action<string> removed;
        private bool stopped;
        internal ulong Revision { get; private set; }
        internal HidDiscoveryState(Action<HidPresenceEntry> onAdded,Action<string> onRemoved)
        { if(onAdded==null||onRemoved==null)throw new ArgumentNullException();added=onAdded;removed=onRemoved; }
        internal HidPresenceEntry[] Entries { get { var a=new List<HidPresenceEntry>(known.Values);a.Sort((x,y)=>StringComparer.OrdinalIgnoreCase.Compare(x.Path,y.Path));return a.ToArray(); } }
        internal void Invalidate()
        { if(stopped)return;if(Revision==ulong.MaxValue)throw new InvalidOperationException("Discovery generation exhausted");Revision++; }
        internal void Remove(string path)
        { if(stopped)return;Invalidate();if(path!=null&&known.Remove(path))removed(path); }
        internal void Reset()
        {
            if(stopped)return;Invalidate();HidPresenceEntry[] old=Entries;known.Clear();
            foreach(HidPresenceEntry entry in old)removed(entry.Path);
        }
        internal void Stop() { if(stopped)return;Reset();stopped=true; }
        internal bool Apply(ulong revision,HidDiscoverySnapshot snapshot)
        {
            if(stopped||revision!=Revision||snapshot==null||!snapshot.Ok)return false;
            var next=new Dictionary<string,HidPresenceEntry>(StringComparer.OrdinalIgnoreCase);
            foreach(HidPresenceEntry entry in snapshot.Entries)
            {
                if(entry==null)return false;
                HidPresenceEntry duplicate;
                if(next.TryGetValue(entry.Path,out duplicate)&&duplicate.Target!=entry.Target)return false;
                next[entry.Path]=entry;
            }
            foreach(string path in snapshot.UncertainPaths)
            {
                HidPresenceEntry old;
                if(path!=null&&!next.ContainsKey(path)&&known.TryGetValue(path,out old))next[path]=old;
            }
            var gone=new List<string>();var arrived=new List<HidPresenceEntry>();
            foreach(HidPresenceEntry old in known.Values)
            { HidPresenceEntry value;if(!next.TryGetValue(old.Path,out value)||value.Target!=old.Target)gone.Add(old.Path); }
            foreach(HidPresenceEntry value in next.Values)
            { HidPresenceEntry old;if(!known.TryGetValue(value.Path,out old)||value.Target!=old.Target)arrived.Add(value); }
            gone.Sort(StringComparer.OrdinalIgnoreCase);arrived.Sort((x,y)=>StringComparer.OrdinalIgnoreCase.Compare(x.Path,y.Path));
            known=next;
            foreach(string path in gone)removed(path);
            foreach(HidPresenceEntry entry in arrived)added(entry);
            return true;
        }
    }
    internal static class HidNotificationData
    {
        internal const int MaxBytes=65536;
        internal static string ReadPath(byte[] data,Guid hidClass)
        {
            if(data==null||data.Length<30||data.Length>MaxBytes||(data.Length&1)!=0||Wire.U32(data,0)!=data.Length||Wire.U32(data,4)!=5)return null;
            byte[] guid=new byte[16];Array.Copy(data,12,guid,0,16);if(new Guid(guid)!=hidClass)return null;
            return ReadUtf16(data,28);
        }
        internal static string ReadUtf16(byte[] data,int offset)
        {
            if(data==null||offset<0||offset>data.Length-2||((data.Length-offset)&1)!=0)return null;
            for(int end=offset;end<data.Length;end+=2)
            {
                if(data[end]!=0||data[end+1]!=0)continue;
                if(end==offset)return null;
                try { return new UnicodeEncoding(false,false,true).GetString(data,offset,end-offset); }
                catch(DecoderFallbackException) { return null; }
            }
            return null;
        }
    }
    internal sealed class HidReconnectRequest
    {
        internal readonly byte Target;
        internal readonly SettingsPlan Rgb;
        internal HidReconnectRequest(byte target,SettingsPlan rgb)
        { if((target!=1&&target!=2)||(rgb!=null&&rgb.Target!=target))throw new ArgumentException("Reconnect target mismatch");Target=target;Rgb=rgb; }
    }
    internal sealed class HidReconnectState
    {
        internal bool Retiring { get; private set; }
        private bool closed;
        private HidReconnectRequest pending;
        internal void Remove() { Retiring=true;pending=null; }
        internal bool Request(byte target,SettingsPlan rgb)
        { if(!Retiring||closed)return false;pending=new HidReconnectRequest(target,rgb);return true; }
        internal HidReconnectRequest Closed()
        { if(closed)return null;closed=true;var result=pending;pending=null;return result; }
    }
}
