using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace MedvedControl
{
    internal sealed class StoreCatalog
    {
        private const string Prefix="releases/Store/";
        private const int IndexLimit=2*1024*1024;
        internal const int MaximumFileBytes=16*1024*1024;
        private static readonly Regex Id=new Regex(@"\A[0-9a-f]{40}\z",RegexOptions.CultureInvariant);
        private static readonly string[] Types={".html",".css",".js",".mjs",".png",".jpg",".jpeg",".gif",".webp",".avif",".svg",".otf",".ttf",".woff",".woff2",".theme",".json",".medved-theme"};
        private readonly Dictionary<string,UpdateRemoteFile> files=new Dictionary<string,UpdateRemoteFile>(StringComparer.Ordinal);
        private readonly GithubReleaseCatalog github;
        internal readonly bool Online;
        internal readonly string Revision;
        internal sealed class Theme
        {
            public string id {get;set;} public string path {get;set;}
            public string title {get;set;} public int? themeId {get;set;}
        }
        internal readonly Theme[] Themes;
        internal sealed class DisplayPackage
        {
            public string Id, Path;
        }
        internal readonly DisplayPackage[] DisplayPackages;
        // The default exports for these exact inputs are already indexed in KnownStoreThemes.
        // A changed page, exporter, or clock font makes the live page a candidate again.
        internal bool HasIndexedDefaults(Theme theme)
        {
            UpdateRemoteFile page,exporter;
            if(!TryGetFile(theme.path,out page)||!TryGetFile("theme-export.js",out exporter)||
                exporter.GitBlobSha!="988192f385f5ac0d40b19526e2badb94f7494bf9")return false;
            switch(theme.id){
                case "bear":return page.GitBlobSha=="c5b26a4b6797941a7341f87964a66f66acd78bdc";
                case "base":return page.GitBlobSha=="b3148d4f8af3de0f6f4d0d2120e52c28c224a12a";
                case "daisy":return page.GitBlobSha=="9777839630d486eadab67636475499bbc942795b";
                case "clock":
                    if(page.GitBlobSha!="17b94e04d2f6b8df5d6770e04a66bd526bc15264")return false;
                    var fonts=files.Where(p=>p.Key.StartsWith("Fonts/",StringComparison.Ordinal)||p.Key.StartsWith("fonts/",StringComparison.Ordinal))
                        .Select(p=>p.Key.Substring(6)+":"+p.Value.GitBlobSha+"\n").OrderBy(p=>p,StringComparer.Ordinal);
                    return String.Equals(SoftwareUpdates.HashBytes(Encoding.UTF8.GetBytes(String.Concat(fonts))),
                        "29889c80a3102fbaa2962ca28024b9c20cc4596e54a5ea341d4ff4c4971988bd",StringComparison.OrdinalIgnoreCase);
                default:return false;
            }
        }
        private sealed class Item
        {
            public Item(){}
            public string path {get;set;} public long bytes {get;set;} public string blob {get;set;}
        }
        private sealed class Index
        {
            public Index(){}
            public string revision {get;set;} public List<Item> files {get;set;}
        }

        // Git trees provide the same immutable object IDs when GitHub's REST quota is exhausted.
        // Fetching one explicitly requested object with tree:0 excludes history, blobs and deltas.
        private static class GitStore
        {
            private const string Repo="19medved91-web/Dark-Project-KD87A-NumPad";
            private const string Service="https://github.com/"+Repo+".git/";
            private const int TreeLimit=2*1024*1024;
            private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
            private static readonly Regex MainRef=new Regex(@"[0-9a-f]{4}([0-9a-f]{40}) refs/heads/main(?:\x00|\n)",RegexOptions.CultureInvariant);
            private static readonly Regex RootTree=new Regex(@"\Atree ([0-9a-f]{40})\n",RegexOptions.CultureInvariant);
            private static Index previous;
            private static DateTime checkAfter;
            private static readonly object CacheLock=new object();

            private static void CheckUrl(Uri uri)
            {
                if(uri.Scheme!=Uri.UriSchemeHttps||!uri.IsDefaultPort||uri.UserInfo.Length!=0||
                    (uri.DnsSafeHost!="github.com"&&uri.DnsSafeHost!="raw.githubusercontent.com"))
                    throw new InvalidDataException("Недопустимый адрес магазина GitHub.");
            }

            internal static byte[] Download(string revision,UpdateRemoteFile file,CancellationToken token)
            {
                var uri=new Uri("https://raw.githubusercontent.com/"+Repo+"/"+revision+"/"+
                    String.Join("/",Array.ConvertAll(file.Path.Split('/'),Uri.EscapeDataString)));
                byte[] data=UpdateHttp.Get(uri,MaximumFileBytes,null,false,token,CheckUrl);
                if(!GithubReleaseCatalog.MatchesBlob(data,file.GitBlobSha))
                    throw new InvalidDataException("Контрольная сумма файла магазина не совпадает.");
                return data;
            }

            private static string Packet(string line)
            {
                return (line.Length+4).ToString("x4",CultureInfo.InvariantCulture)+line;
            }

            private static byte[] ReadLimited(Stream stream,int maximum,CancellationToken token)
            {
                using(var output=new MemoryStream()){
                    var buffer=new byte[8192];int count;
                    while((count=stream.Read(buffer,0,buffer.Length))>0){
                        token.ThrowIfCancellationRequested();
                        if(output.Length+count>maximum)throw new InvalidDataException("Слишком большой объект каталога Git.");
                        output.Write(buffer,0,count);
                    }
                    return output.ToArray();
                }
            }

            private static byte[] ReadObject(string sha,bool commit,CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                byte[] body=Encoding.ASCII.GetBytes(Packet("want "+sha+" no-progress filter\n")+
                    (commit?Packet("deepen 1\n"):"")+Packet("filter tree:0\n")+"0000"+Packet("done\n"));
                var req=(HttpWebRequest)WebRequest.Create(Service+"git-upload-pack");
                req.Method="POST";req.AllowAutoRedirect=false;req.Timeout=15000;req.ReadWriteTimeout=30000;
                req.UserAgent="MEDVED-Control-Center/"+SoftwareUpdates.CurrentVersion;
                req.ContentType="application/x-git-upload-pack-request";req.Accept="application/x-git-upload-pack-result";
                req.ContentLength=body.Length;
                byte[] packet;
                using(token.Register(req.Abort)){
                    try{
                        using(var output=req.GetRequestStream())output.Write(body,0,body.Length);
                        using(var reply=(HttpWebResponse)req.GetResponse())
                        using(var input=reply.GetResponseStream()){
                            if(reply.StatusCode!=HttpStatusCode.OK)throw new IOException("Сервер отклонил запрос каталога Git.");
                            packet=ReadLimited(input,TreeLimit+65536,token);
                        }
                    }catch(WebException e){
                        token.ThrowIfCancellationRequested();
                        if(e.Response!=null)e.Response.Dispose();
                        throw new IOException("Каталог GitHub недоступен.",e);
                    }
                }
                // pkt-lines (shallow, flush, NAK), then one ordinary PACK v2 object.
                int at=0;
                while(at+4<=packet.Length&&Encoding.ASCII.GetString(packet,at,4)!="PACK"){
                    int length;
                    if(!Int32.TryParse(Encoding.ASCII.GetString(packet,at,4),NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,out length)||length!=0&&length<4||length>packet.Length-at)
                        throw new InvalidDataException("Неверный ответ Git.");
                    at+=length==0?4:length;
                }
                if(packet.Length-at<40||packet[at+4]!=0||packet[at+5]!=0||packet[at+6]!=0||packet[at+7]!=2||
                    packet[at+8]!=0||packet[at+9]!=0||packet[at+10]!=0||packet[at+11]!=1)
                    throw new InvalidDataException("Неверный пакет каталога Git.");
                at+=12;
                byte entry=packet[at++];
                if(((entry>>4)&7)!=(commit?1:2))throw new InvalidDataException("Неожиданный тип объекта Git.");
                int size=entry&15;
                for(int shift=4;(entry&128)!=0;shift+=7){
                    if(shift>18||at>=packet.Length-26)throw new InvalidDataException("Неверный размер объекта Git.");
                    entry=packet[at++];size|=(entry&127)<<shift;
                }
                if(size>TreeLimit||packet.Length-at<=26||(packet[at]&15)!=8||(packet[at+1]&32)!=0)
                    throw new InvalidDataException("Неверные данные объекта Git.");
                byte[] bytes;
                using(var compressed=new MemoryStream(packet,at+2,packet.Length-at-26,false))
                using(var inflater=new DeflateStream(compressed,CompressionMode.Decompress))
                    bytes=ReadLimited(inflater,size,token);
                byte[] prefix=Encoding.ASCII.GetBytes((commit?"commit ":"tree ")+size.ToString(CultureInfo.InvariantCulture)+"\0");
                using(var hash=SHA1.Create()){
                    hash.TransformBlock(prefix,0,prefix.Length,prefix,0);
                    hash.TransformFinalBlock(bytes,0,bytes.Length);
                    if(bytes.Length!=size||BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant()!=sha)
                        throw new InvalidDataException("Контрольная сумма объекта Git не совпадает.");
                }
                return bytes;
            }

            private sealed class TreeEntry
            {
                internal string Name,Mode,Sha;
            }

            private static IEnumerable<TreeEntry> Tree(string sha,CancellationToken token)
            {
                byte[] data=ReadObject(sha,false,token);
                for(int at=0;at<data.Length;){
                    int space=Array.IndexOf(data,(byte)' ',at);
                    int zero=space<0?-1:Array.IndexOf(data,(byte)0,space+1);
                    if(space<=at||space-at>6||zero<=space+1||zero+21>data.Length)
                        throw new InvalidDataException("Повреждено дерево Git.");
                    string name;
                    try{name=Utf8.GetString(data,space+1,zero-space-1);}
                    catch(DecoderFallbackException){name=null;}
                    if(name!=null&&name!="."&&name!=".."&&name.IndexOfAny(new[]{'/','\\'})<0){
                        yield return new TreeEntry{Name=name,Mode=Encoding.ASCII.GetString(data,at,space-at),
                            Sha=BitConverter.ToString(data,zero+1,20).Replace("-","").ToLowerInvariant()};
                    }
                    at=zero+21;
                }
            }

            internal static Index Open(CancellationToken token)
            {
                lock(CacheLock){if(previous!=null&&DateTime.UtcNow<checkAfter)return previous;}
                string refs=Encoding.ASCII.GetString(UpdateHttp.Get(new Uri(Service+"info/refs?service=git-upload-pack"),
                    2*1024*1024,null,false,token,CheckUrl));
                var head=MainRef.Match(refs);
                if(!head.Success)throw new InvalidDataException("Ветка main не найдена в каталоге GitHub.");
                string revision=head.Groups[1].Value;
                lock(CacheLock){if(previous!=null&&previous.revision==revision){checkAfter=DateTime.UtcNow.AddSeconds(30);return previous;}}
                var tree=RootTree.Match(Encoding.ASCII.GetString(ReadObject(revision,true,token)));
                if(!tree.Success)throw new InvalidDataException("Не найдено дерево коммита GitHub.");
                string sha=tree.Groups[1].Value;
                foreach(string part in Prefix.TrimEnd('/').Split('/')){
                    var directory=Tree(sha,token).FirstOrDefault(f=>f.Mode=="40000"&&f.Name==part);
                    if(directory==null)throw new InvalidDataException("Магазин не найден в репозитории GitHub.");
                    sha=directory.Sha;
                }
                var files=new List<Item>();
                var pending=new Queue<KeyValuePair<string,string>>();
                pending.Enqueue(new KeyValuePair<string,string>("",sha));
                int total=0;
                while(pending.Count>0){
                    var dir=pending.Dequeue();
                    foreach(var entry in Tree(dir.Value,token)){
                        if(++total>4096)throw new InvalidDataException("Слишком много элементов в каталоге магазина.");
                        string path=dir.Key+entry.Name;
                        if(entry.Mode=="40000"&&ValidPath(path+"/index.html"))pending.Enqueue(new KeyValuePair<string,string>(path+"/",entry.Sha));
                        else if((entry.Mode=="100644"||entry.Mode=="100755")&&ValidPath(path))
                            files.Add(new Item{path=path,blob=entry.Sha,bytes=-1});
                    }
                }
                var result=new Index{revision=revision,files=files};
                lock(CacheLock){previous=result;checkAfter=DateTime.UtcNow.AddSeconds(30);}
                return result;
            }
        }

        private static bool ValidPath(string path)
        {
            if(String.IsNullOrEmpty(path)||path.Length>350||path.IndexOfAny(new[]{'%','#'})>=0)return false;
            try{SoftwareUpdates.ValidateRelative(path);}catch(InvalidDataException){return false;}
            return Types.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
        }
        private StoreCatalog(Index index,GithubReleaseCatalog github,bool online=false)
        {
            if(index==null||index.revision==null||!Id.IsMatch(index.revision)||index.files==null||index.files.Count>4096)
                throw new InvalidDataException("Неверный каталог магазина.");
            this.github=github;Online=online||github!=null;Revision=index.revision;
            var themes=new List<Theme>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var packages=new Dictionary<string,DisplayPackage>(StringComparer.Ordinal);
            foreach(Item item in index.files.OrderBy(x=>x==null?"":x.path,StringComparer.Ordinal)){
                if(item==null||!ValidPath(item.path)||item.blob==null||!Id.IsMatch(item.blob)||item.bytes< -1||item.bytes>MaximumFileBytes||files.ContainsKey(item.path))
                    throw new InvalidDataException("Неверный файл в каталоге магазина.");
                string path=item.path;
                files.Add(path,new UpdateRemoteFile{Name=Path.GetFileName(path),Path=Prefix+path,Bytes=item.bytes,GitBlobSha=item.blob});
                string[] parts=path.Split('/');string name;
                if(path.EndsWith(".medved-theme",StringComparison.Ordinal)){
                    string id=parts.Length==1?Path.GetFileNameWithoutExtension(path):
                        parts.Length==2&&parts[1]=="theme.medved-theme"?parts[0]:null;
                    if(id!=null&&MainWindow.IsDisplayThemeId(id)&&!packages.ContainsKey(id))
                        packages.Add(id,new DisplayPackage{Id=id,Path=path});
                    continue;
                }
                if(parts.Length==1&&path.EndsWith(".html",StringComparison.OrdinalIgnoreCase))name=Path.GetFileNameWithoutExtension(path);
                else if(parts.Length==2&&parts[1]=="index.html")name=parts[0];
                else continue;
                if(name.Length==0||!seen.Add(name))continue;
                int n=Array.IndexOf(new[]{"bear","base","clock","daisy","animation"},name);
                themes.Add(new Theme{id=name,path=path,title=n<0?name:null,themeId=n<0?(int?)null:n+1});
            }
            Themes=themes.ToArray();
            DisplayPackages=packages.Values.OrderBy(p=>p.Id,StringComparer.Ordinal).ToArray();
        }
        internal byte[] Download(UpdateRemoteFile file,CancellationToken token)
        {
            return github!=null?github.DownloadBytes(file.Path,(int)file.Bytes,token):GitStore.Download(Revision,file,token);
        }

        internal IEnumerable<KeyValuePair<string,UpdateRemoteFile>> ThemePackages(uint bytes)
        {
            foreach(var pair in files){
                string path=pair.Key;
                if((pair.Value.Bytes>=0&&pair.Value.Bytes!=bytes)||!path.EndsWith(".theme",StringComparison.OrdinalIgnoreCase))continue;
                int slash=path.IndexOf('/');
                string id=slash<0?Path.GetFileNameWithoutExtension(path):path.Substring(0,slash);
                if(slash<0&&id.EndsWith(".md",StringComparison.OrdinalIgnoreCase))id=Path.GetFileNameWithoutExtension(id);
                if(path=="bear-kd.md.theme")id="bear";
                if(Themes.Any(t=>t.id==id))yield return new KeyValuePair<string,UpdateRemoteFile>(id,pair.Value);
            }
        }
        internal bool TryGetFile(string relative,out UpdateRemoteFile file)
        {
            file=null;if(!ValidPath(relative))return false;
            if(files.TryGetValue(relative,out file))return true;
            return relative.StartsWith("fonts/",StringComparison.Ordinal)&&files.TryGetValue("Fonts/"+relative.Substring(6),out file);
        }
        private static void CheckLocal(string path)
        {
            if((File.Exists(path)||Directory.Exists(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Недопустимый путь к кэшу магазина.");
        }
        private static string IndexPath(string dataRoot)
        {
            CheckLocal(dataRoot);
            string dir=Path.Combine(dataRoot,"Store");CheckLocal(dir);
            string path=Path.Combine(dir,"catalog.json");CheckLocal(path);
            return path;
        }
        private static void Save(string root,Index index,JavaScriptSerializer json)
        {
            string path=IndexPath(root),dir=Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);CheckLocal(dir);
            string content=json.Serialize(index);
            if(content.Length>IndexLimit)return;
            if(File.Exists(path)&&new FileInfo(path).Length<=IndexLimit&&LocalStorage.ReadSettingsText(path,IndexLimit)==content)return;
            string temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
            try{
                File.WriteAllText(temp,content,new UTF8Encoding(false));
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal static StoreCatalog Load(string dataRoot,bool offline,CancellationToken token)
        {
            var json=new JavaScriptSerializer{MaxJsonLength=IndexLimit};
            token.ThrowIfCancellationRequested();
            if(!offline){
                try{
                    GithubReleaseCatalog github=null;
                    Index index;
                    try{
                        github=GithubReleaseCatalog.Open(token);
                        var list=github.FilesBelow("releases/Store").Select(f=>new Item{path=f.Path.Substring(Prefix.Length),bytes=f.Bytes,blob=f.GitBlobSha})
                            .Where(f=>ValidPath(f.path)&&f.bytes<=MaximumFileBytes).ToList();
                        index=new Index{revision=github.Commit,files=list};
                    }catch(IOException error){
                        token.ThrowIfCancellationRequested();
                        var web=error.GetBaseException() as WebException;
                        if(web==null||web.Status!=WebExceptionStatus.ProtocolError)throw;
                        github=null;index=GitStore.Open(token);
                    }
                    var online=new StoreCatalog(index,github,true);
                    if(online.Themes.Length==0&&online.DisplayPackages.Length==0)throw new InvalidDataException("Магазин на GitHub пуст.");
                    token.ThrowIfCancellationRequested();
                    try{Save(dataRoot,index,json);}catch(IOException){}catch(UnauthorizedAccessException){}
                    return online;
                }catch(IOException){}catch(InvalidDataException){}
            }
            token.ThrowIfCancellationRequested();
            try{
                string path=IndexPath(dataRoot);
                if(File.Exists(path))return new StoreCatalog(json.Deserialize<Index>(LocalStorage.ReadSettingsText(path,IndexLimit)),null);
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}catch(ArgumentException){}catch(InvalidOperationException){}
            return null;
        }
    }
}
