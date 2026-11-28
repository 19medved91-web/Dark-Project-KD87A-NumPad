using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Collections.Generic;
internal sealed class IdentityEntry {public string instanceId,friendlyName;}
internal sealed class IdentityMessage {public string nonce,kind,error;public bool success;public IdentityEntry[] entries;}
internal static class IdentityWire
{
    internal const string Prefix=@"USB\VID_0C45&PID_8009\",Name="MeDVeD_keyboard";
    internal static bool Allowed(string id){return id!=null&&id.Length<=1024&&id.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)&&id.IndexOf('\0')<0;}
    internal static byte[] Encode(IdentityMessage message){
        byte[] data=new UTF8Encoding(false,true).GetBytes(new JavaScriptSerializer().Serialize(message));
        if(data.Length>65536)throw new InvalidDataException("Ответ имени KD слишком велик.");return data;
    }
    internal static IdentityMessage Decode(byte[] data,string nonce){
        if(data==null||data.Length==0||data.Length>65536)throw new InvalidDataException("Неверный ответ имени KD.");
        var value=new JavaScriptSerializer().Deserialize<IdentityMessage>(new UTF8Encoding(false,true).GetString(data));
        if(value==null||value.nonce!=nonce||(value.kind!="backup"&&value.kind!="apply"&&value.kind!="result"))
            throw new InvalidDataException("Ответ имени KD не соответствует запросу.");
        if(value.kind=="backup"){
            if(value.entries==null||value.entries.Length==0||value.entries.Length>16)throw new InvalidDataException("Нет подтверждённого KD.");
            var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in value.entries)if(entry==null||!Allowed(entry.instanceId)||!ids.Add(entry.instanceId)||
                (entry.friendlyName!=null&&entry.friendlyName.Length>4096))throw new InvalidDataException("Неверная запись имени KD.");
        }
        return value;
    }
    private static async Task ReadExactly(Stream stream,byte[] bytes,CancellationToken token){
        int offset=0;while(offset<bytes.Length){int n=await stream.ReadAsync(bytes,offset,bytes.Length-offset,token);if(n==0)throw new EndOfStreamException();offset+=n;}
    }
    internal static async Task<IdentityMessage> Read(Stream stream,string nonce,CancellationToken token){
        var header=new byte[4];await ReadExactly(stream,header,token);int size=BitConverter.ToInt32(header,0);
        if(size<1||size>65536)throw new InvalidDataException("Неверная длина ответа имени KD.");
        var bytes=new byte[size];await ReadExactly(stream,bytes,token);return Decode(bytes,nonce);
    }
    internal static async Task Write(Stream stream,IdentityMessage message,CancellationToken token){
        byte[] bytes=Encode(message),header=BitConverter.GetBytes(bytes.Length);
        await stream.WriteAsync(header,0,4,token);await stream.WriteAsync(bytes,0,bytes.Length,token);await stream.FlushAsync(token);
    }
}
