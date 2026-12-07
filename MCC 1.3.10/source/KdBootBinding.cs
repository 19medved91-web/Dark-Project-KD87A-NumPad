using System;
using System.Collections.Generic;
using System.IO;

namespace MedvedControl.Firmware
{
    // Metadata only. Neither a VID/PID nor a BOOT receipt grants a write handle.
    internal sealed class KdUsbLocation
    {
        internal readonly string Path,Hub,Device;
        internal readonly uint Port;
        internal readonly ushort Revision;
        internal readonly string Product;
        internal readonly bool Service,Rom,Legacy;
        internal KdUsbLocation(string path,string hub,uint port,string device,bool service,bool rom,bool legacy=false,ushort revision=0,string product=null)
        {Path=path;Hub=hub;Port=port;Device=device;Service=service;Rom=rom;Legacy=legacy;Revision=revision;Product=product;}
        internal bool Located {get{return !String.IsNullOrEmpty(Path)&&!String.IsNullOrEmpty(Hub)&&Port>0&&!String.IsNullOrEmpty(Device);}}
        internal bool SamePort(KdUsbLocation other)
        {return other!=null&&Located&&other.Located&&Port==other.Port&&String.Equals(Hub,other.Hub,StringComparison.OrdinalIgnoreCase);}
    }
    internal sealed class KdBootBinding
    {
        internal const long TimeoutMilliseconds=20000;
        internal static readonly string SharedRevisionLabel="USB0x"+KdFirmwarePlan.CleanupRevision.ToString("X4");
        internal readonly KdUsbLocation Source;
        internal readonly uint Connection;
        private readonly long started;
        internal KdUsbLocation Rom {get;private set;}
        internal string Error {get;private set;}
        internal bool Waiting {get{return Error==null&&Rom==null;}}
        private KdBootBinding(KdUsbLocation source,uint connection,long now)
        {Source=source;Connection=connection;started=now;}

        private static void Validate(IList<KdUsbLocation> rows)
        {
            if(rows==null)throw new InvalidDataException("Нет снимка USB.");
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in rows)
                if(row==null||!row.Located||!paths.Add(row.Path)||(row.Service&&row.Rom))
                    throw new InvalidDataException("Неоднозначные сведения о USB-подключении.");
        }
        // The current UI has no selector for several physical KD devices.
        // A service plus keyboard siblings is one device; another USER/ROM
        // on a different port makes automatic selection ambiguous.
        internal static string SingleUserEndpoint(IList<KdUsbLocation> rows)
        {
            Validate(rows);KdUsbLocation source=null;bool serviceSeen=false,legacySeen=false;
            foreach(var row in rows)if(row.Service||row.Legacy){
                if((row.Service&&serviceSeen)||(row.Legacy&&legacySeen))return null;
                serviceSeen|=row.Service;legacySeen|=row.Legacy;
                if(source!=null){
                    if(!source.SamePort(row)||!String.Equals(source.Device,row.Device,StringComparison.OrdinalIgnoreCase))return null;
                    if(row.Service)source=row;
                }else source=row;
            }
            if(source==null)return null;
            foreach(var row in rows)if(!source.SamePort(row)||row.Rom||
                !String.Equals(source.Device,row.Device,StringComparison.OrdinalIgnoreCase))return null;
            return source.Path;
        }
        // A directly connected ROM still needs the worker's exclusive identity,
        // fresh receipt and VERSION checks before it grants a write transaction.
        internal static string UserVersion(IList<KdUsbLocation> rows)
        {
            string path=SingleUserEndpoint(rows);if(path==null)return "";
            foreach(var row in rows)if(String.Equals(row.Path,path,StringComparison.OrdinalIgnoreCase)){
                ushort v=row.Revision;
                if(row.Legacy&&v==KdFirmwarePlan.CleanupRevision)return SharedRevisionLabel;
                if(row.Legacy&&v==KdFirmwarePlan.GmsCleanupRevision)return "USB0x"+v.ToString("X4");
                // New KD revisions encode0.2.xx as BCD0280,0282,... .
                if(!row.Legacy&&(v>>8)==2&&((v>>4)&15)<10&&(v&15)<10)
                    return "0.2."+(((v>>4)&15)*10+(v&15)).ToString("D2");
                // 0102 is shared with the factory firmware. Early stable 1.3
                // releases kept their 0128/0155 beta-base USB descriptors.
                string beta=row.Legacy&&v!=0x0102&&v!=0x0128&&v!=0x0155?KdFirmwareImage.StockBetaVersion(v):"";
                if(beta.Length!=0)return beta;
                return v==0?"":"USB0x"+v.ToString("X4");
            }
            return "";
        }
        internal static KdUsbLocation SingleRomEndpoint(IList<KdUsbLocation> rows)
        {
            Validate(rows);KdUsbLocation found=null;
            foreach(var row in rows){
                if(!row.Rom||row.Legacy||found!=null)return null;
                found=row;
            }
            return found;
        }
        internal static bool IsSingleUserDevice(IList<KdUsbLocation> rows,KdUsbLocation source)
        {
            if(source==null)return false;
            string path=SingleUserEndpoint(rows);if(path==null)return false;
            foreach(var row in rows)if(String.Equals(row.Path,path,StringComparison.OrdinalIgnoreCase))
                return source.SamePort(row)&&String.Equals(source.Device,row.Device,StringComparison.OrdinalIgnoreCase);
            return false;
        }
        internal static string ReturnedStockBeta(IList<KdUsbLocation> rows,KdUsbLocation source,ushort revision,ISet<string> arrivals)
        {
            string path=ReturnedStockBetaCandidate(rows,source,revision);
            if(path==null||!arrivals.Contains(path))return null;
            return path;
        }
        // A descriptor is only a candidate. The caller must close the completed
        // ROM worker and establish a fresh live USER protocol connection before
        // accepting a same-path return without an OS arrival notification.
        // A stale bcdDevice is allowed only when the caller verifies either the
        // selected image's live resource revision/CRC/size or the exact live
        // capability shape of its SHA-pinned cleanup image after verified ROM write.
        internal static string ReturnedStockBetaCandidate(IList<KdUsbLocation> rows,KdUsbLocation source,ushort revision,bool verifyLiveIdentity=false)
        {
            string path=SingleUserEndpoint(rows);
            if(path==null||source==null)return null;
            foreach(var row in rows)
                if(String.Equals(row.Path,path,StringComparison.OrdinalIgnoreCase)&&row.Legacy&&!row.Service&&
                    (row.Revision==revision||verifyLiveIdentity)&&source.SamePort(row))return row.Path;
            return null;
        }
        internal static KdBootBinding Begin(IList<KdUsbLocation> rows,string path,uint connection,long now)
        {
            Validate(rows);
            if(connection==0||now<0)throw new ArgumentException("connection/time");
            KdUsbLocation source=null;
            foreach(var row in rows)if(String.Equals(row.Path,path,StringComparison.OrdinalIgnoreCase)&&(row.Service||row.Legacy))source=row;
            if(source==null)throw new InvalidDataException("Сервис KD больше не подключён.");
            foreach(var row in rows)if(source.SamePort(row)&&
                (row.Rom||!String.Equals(row.Device,source.Device,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Исходный USB-порт неоднозначен.");
            return new KdBootBinding(source,connection,now);
        }
        internal void Fail(string error)
        {if(Error==null)Error=error??"Переход KD в boot не подтверждён.";Rom=null;}
        // Called only after an explicit legacy handoff and the captured ROM
        // VERSION signature. Windows may retain the old USER collection.
        internal void ConfirmLegacy()
        {
            if(!Waiting||!Source.Legacy)throw new InvalidOperationException("Legacy handoff cannot bind");
            Rom=new KdUsbLocation(Source.Path,Source.Hub,Source.Port,Source.Device,false,true,true);
        }
        // Only the handoff worker calls this AFTER an exclusive handle and
        // fresh ROM VERSION have verified the endpoint on the captured port.
        internal void ConfirmHandoff(KdUsbLocation endpoint)
        {
            if(!Waiting||!Source.Legacy||endpoint==null||!endpoint.Rom||!Source.SamePort(endpoint))
                throw new InvalidOperationException("Handoff endpoint not confirmed");
            Rom=endpoint;
        }
        internal static KdUsbLocation HandoffEndpoint(IList<KdUsbLocation> rows,KdUsbLocation source)
        {
            Validate(rows);if(source==null||!source.Legacy)return null;
            KdUsbLocation found=null,legacy=null;
            foreach(var row in rows){
                if(!source.SamePort(row))continue;
                if(row.Rom&&!row.Legacy){if(found!=null)return null;found=row;continue;}
                // Windows may retain the old collections during7140 arrival.
                // Only siblings of the captured USER device are tolerated.
                if(!String.Equals(row.Device,source.Device,StringComparison.OrdinalIgnoreCase))return null;
                if(row.Legacy){if(legacy!=null||!String.Equals(row.Path,source.Path,StringComparison.OrdinalIgnoreCase))return null;legacy=row;}
            }
            if(found!=null)return found;
            return legacy==null?null:new KdUsbLocation(legacy.Path,legacy.Hub,legacy.Port,legacy.Device,false,true,true);
        }
        internal static bool SameEndpoint(KdUsbLocation a,KdUsbLocation b)
        {
            return a!=null&&b!=null&&a.SamePort(b)&&a.Legacy==b.Legacy&&
                String.Equals(a.Path,b.Path,StringComparison.OrdinalIgnoreCase)&&
                String.Equals(a.Device,b.Device,StringComparison.OrdinalIgnoreCase);
        }
        internal static KdBootBinding Recover(KdUsbLocation source,KdUsbLocation rom,long now)
        {
            if(source==null||rom==null||!rom.Rom||rom.Legacy||!source.SamePort(rom)||now<0)
                throw new InvalidDataException("Неверная привязка восстановления KD.");
            var result=new KdBootBinding(source,0,now);result.Rom=rom;return result;
        }
        internal static bool EndpointPresent(IList<KdUsbLocation> rows,KdUsbLocation endpoint)
        {
            Validate(rows);int matches=0;
            foreach(var row in rows)if(endpoint.SamePort(row)){
                if(endpoint.Legacy){
                    if(!String.Equals(row.Device,endpoint.Device,StringComparison.OrdinalIgnoreCase)||row.Rom)return false;
                    if(row.Legacy&&String.Equals(row.Path,endpoint.Path,StringComparison.OrdinalIgnoreCase))matches++;
                }else{
                    if(!row.Rom||!String.Equals(row.Path,endpoint.Path,StringComparison.OrdinalIgnoreCase)||
                        !String.Equals(row.Device,endpoint.Device,StringComparison.OrdinalIgnoreCase))return false;
                    matches++;
                }
            }
            return matches==1;
        }
        internal void Expire(long now)
        {if(Waiting&&(now<started||now-started>=TimeoutMilliseconds))Fail("Истекло ожидание KD в boot. Стирание и запись не выполнялись.");}
        internal void Observe(IList<KdUsbLocation> rows,long now)
        {
            if(Error!=null)return;
            Expire(now);if(Error!=null)return;
            try{Validate(rows);}catch(InvalidDataException ex){Fail(ex.Message);return;}
            if(Rom!=null&&Source.Legacy&&!Rom.Legacy){
                if(!SameEndpoint(HandoffEndpoint(rows,Source),Rom))Fail("Подключение подтверждённого ROM изменилось.");
                return;
            }
            if(Rom!=null&&Rom.Legacy){
                if(!EndpointPresent(rows,Rom))Fail("Подключение KD после перехода в ROM изменилось.");
                return;
            }
            bool sourcePresent=false;KdUsbLocation rom=null;int count=0;
            foreach(var row in rows){
                if(!Source.SamePort(row))continue;
                if(row.Rom){rom=row;count++;}
                else{
                    sourcePresent=true;
                    if(!String.Equals(row.Device,Source.Device,StringComparison.OrdinalIgnoreCase))
                    {Fail("На выбранном USB-порту появилось другое устройство.");return;}
                }
            }
            if(count>1||(count>0&&sourcePresent)){Fail("На выбранном USB-порту неоднозначное подключение boot.");return;}
            if(Rom!=null){
                if(count!=1||!String.Equals(Rom.Path,rom.Path,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(Rom.Device,rom.Device,StringComparison.OrdinalIgnoreCase))
                    Fail("Подключение KD в boot изменилось.");
            }else if(count==1&&!sourcePresent)Rom=rom;
        }
    }
}
