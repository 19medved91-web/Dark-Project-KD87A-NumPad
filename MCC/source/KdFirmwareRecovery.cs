using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Collections.Generic;

namespace MedvedControl.Firmware
{
    // Crash-persistent exclusion: a cached legacy HID descriptor may belong to
    // ROM waiting for raw program bytes. LCD commands must not reach that path.
    internal static class KdFirmwareRecovery
    {
        internal static string PendingPath(string dataRoot){return Path.Combine(dataRoot,"Firmware","ACTIVE.json");}
        internal static bool Pending(string dataRoot){return File.Exists(PendingPath(dataRoot));}
        internal static KdUsbLocation ReadSource(string dataRoot)
        {
            string path=PendingPath(dataRoot);
            if(!File.Exists(path))return null;
            if(new FileInfo(path).Length>16384)throw new InvalidDataException("Неверный журнал восстановления KD.");
            var j=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(path,Encoding.UTF8));
            object schema,rawPort,rawPath,rawHub,rawDevice;
            if(j==null||!j.TryGetValue("schema",out schema)||!(schema is int)||(int)schema!=1||
                !j.TryGetValue("Port",out rawPort)||!(rawPort is int)||(int)rawPort<1||(int)rawPort>1024||
                !j.TryGetValue("Path",out rawPath)||!(rawPath is string)||
                !j.TryGetValue("Hub",out rawHub)||!(rawHub is string)||
                !j.TryGetValue("Device",out rawDevice)||!(rawDevice is string))
                throw new InvalidDataException("Неверный журнал восстановления KD.");
            var source=new KdUsbLocation((string)rawPath,(string)rawHub,(uint)(int)rawPort,(string)rawDevice,false,false);
            if(!source.Located)throw new InvalidDataException("В журнале KD нет физического USB-порта.");
            return source;
        }
        internal static void Begin(string dataRoot,KdUsbLocation source)
        {
            if(source==null||!source.Located)throw new ArgumentException("source");
            string path=PendingPath(dataRoot),folder=Path.GetDirectoryName(path);
            foreach(string part in new[]{dataRoot,folder})
                if(Directory.Exists(part)&&(File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Папка восстановления должна находиться в Data.");
            Directory.CreateDirectory(folder);
            var data=new JavaScriptSerializer().Serialize(new{schema=1,source.Path,source.Hub,source.Port,source.Device,
                reason="KD update session: block legacy time/NUM/RGB messages until confirmed USER recovery"});
            string temporary=path+".new";
            using(var stream=new FileStream(temporary,FileMode.Create,FileAccess.Write,FileShare.None)){
                byte[] bytes=new UTF8Encoding(false).GetBytes(data);stream.Write(bytes,0,bytes.Length);stream.Flush(true);
            }
            if(File.Exists(path))File.Replace(temporary,path,null);
            else File.Move(temporary,path);
        }
        internal static void Complete(string dataRoot)
        {
            string path=PendingPath(dataRoot);
            if(File.Exists(path))File.Delete(path);
        }
    }
}
