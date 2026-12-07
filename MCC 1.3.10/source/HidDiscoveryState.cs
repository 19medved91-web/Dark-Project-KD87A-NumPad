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
        internal readonly uint DeviceInstance;
        internal HidPresenceEntry(string path,byte target)
            :this(path,target,Guid.Empty){}
        internal HidPresenceEntry(string path,byte target,Guid container)
            :this(path,target,container,0){}
        internal HidPresenceEntry(string path,byte target,Guid container,uint instance)
        { if(string.IsNullOrEmpty(path)||(target!=1&&target!=2))throw new ArgumentException("Verified collection identity required");Path=path;Target=target;ContainerId=container;DeviceInstance=instance; }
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
        internal readonly string[] NumControls;
        internal HidDiscoverySnapshot(bool ok,string error,HidPresenceEntry[] entries,string[] uncertain)
            :this(ok,error,entries,uncertain,new HidLampEntry[0]){}
        internal HidDiscoverySnapshot(bool ok,string error,HidPresenceEntry[] entries,string[] uncertain,HidLampEntry[] lamps,string[] numControls=null)
        { Ok=ok;Error=error;Entries=(HidPresenceEntry[])entries.Clone();UncertainPaths=(string[])uncertain.Clone();Lamps=(HidLampEntry[])lamps.Clone();
          NumControls=numControls==null?new string[0]:(string[])numControls.Clone(); }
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
        internal bool Contains(string path) { return path!=null&&known.ContainsKey(path); }
        private static bool Replaced(HidPresenceEntry old,HidPresenceEntry current)
        {
            return old.Target!=current.Target ||
                old.ContainerId!=Guid.Empty&&current.ContainerId!=Guid.Empty&&old.ContainerId!=current.ContainerId ||
                old.DeviceInstance!=0&&current.DeviceInstance!=0&&old.DeviceInstance!=current.DeviceInstance;
        }
        private static HidPresenceEntry CarryIdentity(HidPresenceEntry current,HidPresenceEntry old)
        {
            if(old==null||Replaced(old,current))return current;
            Guid container=current.ContainerId==Guid.Empty?old.ContainerId:current.ContainerId;
            uint instance=current.DeviceInstance==0?old.DeviceInstance:current.DeviceInstance;
            return container==current.ContainerId&&instance==current.DeviceInstance?current:
                new HidPresenceEntry(current.Path,current.Target,container,instance);
        }
        internal HidPresenceEntry SingleTarget(byte target)
        {
            HidPresenceEntry match=null;
            foreach(var entry in known.Values)if(entry.Target==target){
                if(match!=null)return null;
                match=entry;
            }
            return match;
        }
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
        { return Apply(revision,snapshot,null); }
        internal bool Apply(ulong revision,HidDiscoverySnapshot snapshot,Func<string,bool> needsEndpoint)
        {
            if(stopped||revision!=Revision||snapshot==null||!snapshot.Ok)return false;
            var next=new Dictionary<string,HidPresenceEntry>(StringComparer.OrdinalIgnoreCase);
            foreach(HidPresenceEntry entry in snapshot.Entries)
            {
                if(entry==null)return false;
                HidPresenceEntry duplicate;
                if(next.TryGetValue(entry.Path,out duplicate)&&Replaced(duplicate,entry))return false;
                next[entry.Path]=CarryIdentity(entry,duplicate);
            }
            var gone=new List<string>();var arrived=new List<HidPresenceEntry>();
            foreach(HidPresenceEntry value in next.Values)
            {
                HidPresenceEntry old;
                if(!known.TryGetValue(value.Path,out old)||Replaced(old,value)||
                    needsEndpoint!=null&&needsEndpoint(value.Path))arrived.Add(value);
            }
            // Losing one optional property during enumeration does not erase the
            // last verified identity. A later real replacement still retires its Link.
            foreach(HidPresenceEntry old in known.Values){
                HidPresenceEntry current;
                if(next.TryGetValue(old.Path,out current))next[old.Path]=CarryIdentity(current,old);
            }
            foreach(string path in snapshot.UncertainPaths)
            {
                HidPresenceEntry old;
                if(path!=null&&!next.ContainsKey(path)&&known.TryGetValue(path,out old))next[path]=old;
            }
            foreach(HidPresenceEntry old in known.Values)
            { HidPresenceEntry value;if(!next.TryGetValue(old.Path,out value)||Replaced(old,value))gone.Add(old.Path); }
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
        internal bool NeedsReplacement { get { return Retiring&&!closed&&pending==null; } }
        private bool closed;
        private HidReconnectRequest pending;
        internal void Remove() { Retiring=true;pending=null; }
        internal bool Request(byte target,SettingsPlan rgb)
        { if(!Retiring||closed)return false;pending=new HidReconnectRequest(target,rgb);return true; }
        internal HidReconnectRequest Closed()
        { if(closed)return null;closed=true;var result=pending;pending=null;return result; }
    }
}
