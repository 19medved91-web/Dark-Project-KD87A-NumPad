using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MedvedControl
{
    internal sealed class SoftwareUpdateFile
    {
        public SoftwareUpdateFile(){}
        public string path {get;set;}
        public long bytes {get;set;}
        public string sha256 {get;set;}
    }
    internal sealed class SoftwareUpdateManifest
    {
        public SoftwareUpdateManifest(){}
        public int schema {get;set;}
        public string product {get;set;}
        public string version {get;set;}
        public string executable {get;set;}
        public List<SoftwareUpdateFile> files {get;set;}
    }
    internal sealed class SoftwareUpdateOffer
    {
        internal readonly SoftwareUpdateManifest Manifest;
        internal readonly GithubReleaseCatalog Github;
        internal SoftwareUpdateOffer(SoftwareUpdateManifest manifest,GithubReleaseCatalog github)
        {Manifest=manifest;Github=github;}
    }
    internal sealed partial class SoftwareUpdatePlan
    {
        public SoftwareUpdatePlan(){}
        public SoftwareUpdateManifest Manifest {get;set;}
        public string StageRoot {get;set;}
    }
    internal sealed class UpdateRemoteFile
    {
        internal string GitBlobSha {get;set;}
        public string Name {get;set;}
        public string Path {get;set;}
        public long Bytes {get;set;}
        public string Hash {get;set;}
        public bool IsDirectory {get;set;}
        public bool IsSharedFileRoot {get;set;}
    }

    // Only metadata is read by CheckAsync. Payload access has a separate entry
    // point, called solely after the user chooses automatic installation.
    internal static class SoftwareUpdates
    {
        internal const string Feed="https://disk.yandex.ru/d/sRBJJBI50U4edg";
        private const string GithubFolder="releases/soft";
        private const int ManifestLimit=1024*1024;
        private static readonly Regex VersionPattern=new Regex(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$",RegexOptions.CultureInvariant);
        private static readonly Regex HashPattern=new Regex("^[0-9a-fA-F]{64}$",RegexOptions.CultureInvariant);
        internal static Version CurrentVersion
        {get{Version v=Assembly.GetExecutingAssembly().GetName().Version;return new Version(v.Major,v.Minor,v.Build);}}
        internal static Version ParseVersion(string text)
        {
            Version v;
            if(text==null||!VersionPattern.IsMatch(text)||!Version.TryParse(text,out v)||v.Major>65535||v.Minor>65535||v.Build>65535)
                throw new InvalidDataException("Неверный номер обновления ПО.");
            return v;
        }
        internal static string HashFile(string path)
        {using(var stream=File.OpenRead(path))using(var hash=SHA256.Create())return Hex(hash.ComputeHash(stream));}
        private static string Hex(byte[] value){return BitConverter.ToString(value).Replace("-","").ToLowerInvariant();}
        internal static string HashBytes(byte[] value){using(var hash=SHA256.Create())return Hex(hash.ComputeHash(value));}
        internal static void ValidateManifest(SoftwareUpdateManifest manifest)
        {
            if(manifest==null||manifest.schema!=1||manifest.product!="MEDVED_CONTROL_CENTER")
                throw new InvalidDataException("Неизвестный формат обновления ПО.");
            ParseVersion(manifest.version);
            if(manifest.executable!="MEDVED_CONTROL_CENTER_"+manifest.version+".exe"||manifest.files==null||manifest.files.Count<1||manifest.files.Count>256)
                throw new InvalidDataException("Неверный состав обновления ПО.");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;bool executable=false;
            foreach(SoftwareUpdateFile file in manifest.files){
                if(file==null||file.path==null||file.bytes<0||file.bytes>256L*1024*1024||file.sha256==null||!HashPattern.IsMatch(file.sha256))
                    throw new InvalidDataException("Неверное описание файла обновления.");
                ValidateRelative(file.path);
                if(!names.Add(file.path)||!(file.path==manifest.executable||file.path=="WEBVIEW2_LICENSE.txt"||file.path.StartsWith("Resources/",StringComparison.Ordinal)))
                    throw new InvalidDataException("Лишний или повторяющийся файл обновления.");
                if(file.path==manifest.executable)executable=true;
                total+=file.bytes;if(total>512L*1024*1024)throw new InvalidDataException("Пакет обновления слишком большой.");
            }
            if(!executable)throw new InvalidDataException("В обновлении нет программы.");
        }
        internal static void ValidateRelative(string value)
        {
            if(String.IsNullOrEmpty(value)||value.Length>220||value.IndexOf('\\')>=0||value.StartsWith("/",StringComparison.Ordinal))
                throw new InvalidDataException("Неверный путь файла обновления.");
            foreach(string part in value.Split('/')){
                if(part.Length==0||part=="."||part==".."||part.EndsWith(".",StringComparison.Ordinal)||part.EndsWith(" ",StringComparison.Ordinal)||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                    throw new InvalidDataException("Неверный путь файла обновления.");
                string stem=part.Split('.')[0].ToUpperInvariant();
                if(stem=="CON"||stem=="PRN"||stem=="AUX"||stem=="NUL"||Regex.IsMatch(stem,@"^(COM|LPT)[1-9]$"))
                    throw new InvalidDataException("Зарезервированное имя файла обновления.");
            }
        }
        internal static string FilePath(string root,string relative)
        {
            ValidateRelative(relative);
            string fullRoot=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),full=Path.GetFullPath(Path.Combine(fullRoot,relative.Replace('/',Path.DirectorySeparatorChar)));
            if(!full.StartsWith(fullRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Файл обновления вышел за пределы папки.");
            for(string p=full;p!=null;p=Path.GetDirectoryName(p)){
                if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Обновление не поддерживает перенаправленные папки.");
                if(String.Equals(p,fullRoot,StringComparison.OrdinalIgnoreCase))break;
            }
            return full;
        }
        internal static void VerifyPayload(string root,SoftwareUpdateManifest manifest,CancellationToken token)
        {
            ValidateManifest(manifest);
            foreach(SoftwareUpdateFile file in manifest.files){
                token.ThrowIfCancellationRequested();
                VerifyFile(FilePath(root,file.path),file);
            }
            string executable=FilePath(root,manifest.executable);AssemblyName assembly=AssemblyName.GetAssemblyName(executable);
            Version expected=ParseVersion(manifest.version),actual=assembly.Version;
            if(assembly.Name!=Path.GetFileNameWithoutExtension(manifest.executable)||actual.Major!=expected.Major||actual.Minor!=expected.Minor||actual.Build!=expected.Build||actual.Revision!=0)
                throw new InvalidDataException("Версия программы не совпала с опубликованным обновлением.");
            FileVersionInfo info=FileVersionInfo.GetVersionInfo(executable);
            if(info.FileMajorPart!=expected.Major||info.FileMinorPart!=expected.Minor||info.FileBuildPart!=expected.Build||info.FilePrivatePart!=0)
                throw new InvalidDataException("Неверная файловая версия обновления.");
        }
        internal static Task<SoftwareUpdateOffer> CheckAsync(Version current,CancellationToken token,bool forceRefresh=false)
        {return Task.Run(delegate{return Check(current,token,forceRefresh);},token);}

        private static bool SourceFailure(Exception error)
        {
            return error is IOException||error is InvalidDataException||error is WebException;
        }

        private static SoftwareUpdateOffer Check(Version current,CancellationToken token,bool forceRefresh)
        {
            Exception githubError=null;
            try{
                GithubReleaseCatalog github=GithubReleaseCatalog.Open(token,forceRefresh);
                SoftwareUpdateOffer found=FindGithubOffer(github,current,token);
                if(found!=null)return found;
            }catch(Exception error){
                token.ThrowIfCancellationRequested();
                if(!SourceFailure(error))throw;
                githubError=error;
            }
            try{
                SoftwareUpdateOffer backup=ReadYandexOffer(token);
                if(backup!=null&&ParseVersion(backup.Manifest.version)>current)return backup;
            }catch(Exception error){
                token.ThrowIfCancellationRequested();
                if(!SourceFailure(error))throw;
                if(githubError!=null)
                    throw new IOException("Не удалось проверить обновления на GitHub и Яндекс.Диске.",new AggregateException(githubError,error));
            }
            if(githubError!=null)
                throw new IOException("GitHub недоступен. На Яндекс.Диске нет более новой версии.",githubError);
            return null;
        }

        private static SoftwareUpdateOffer ParseOffer(byte[] json,GithubReleaseCatalog github)
        {
            SoftwareUpdateManifest manifest;
            try{
                var serializer=new JavaScriptSerializer{MaxJsonLength=ManifestLimit};
                manifest=serializer.Deserialize<SoftwareUpdateManifest>(Encoding.UTF8.GetString(json).TrimStart('\ufeff'));
            }catch(Exception error){
                if(!(error is ArgumentException||error is InvalidOperationException||error is FormatException||error is OverflowException))throw;
                throw new InvalidDataException("Неверное описание обновления ПО.",error);
            }
            ValidateManifest(manifest);
            return new SoftwareUpdateOffer(manifest,github);
        }

        private static SoftwareUpdateOffer FindGithubOffer(GithubReleaseCatalog github,Version current,CancellationToken token)
        {
            var versions=new List<Version>();
            foreach(UpdateRemoteFile entry in github.List(GithubFolder)){
                Version version;
                if(entry.IsDirectory&&entry.Name!=null&&VersionPattern.IsMatch(entry.Name)&&Version.TryParse(entry.Name,out version)&&
                    version.ToString(3)==entry.Name&&version.Major<=65535&&version.Minor<=65535&&version.Build<=65535&&version>current)
                    versions.Add(version);
            }
            foreach(Version version in versions.OrderByDescending(item=>item)){
                token.ThrowIfCancellationRequested();
                string path=GithubFolder+"/"+version.ToString(3)+"/update.json";
                UpdateRemoteFile meta;
                if(!github.TryGetFile(path,out meta)||meta.Bytes<1||meta.Bytes>ManifestLimit)continue;
                try{
                    byte[] json=github.DownloadBytes(path,(int)meta.Bytes,token);
                    if(json.LongLength!=meta.Bytes)continue;
                    SoftwareUpdateOffer offer=ParseOffer(json,github);
                    if(offer.Manifest.version==version.ToString(3)&&
                        offer.Manifest.files.All(file=>GithubFilePaths(offer,file).Any()))return offer;
                }catch(InvalidDataException){token.ThrowIfCancellationRequested();}
            }
            return null;
        }

        private static IEnumerable<string> GithubFilePaths(SoftwareUpdateOffer offer,SoftwareUpdateFile file)
        {
            string versionPath=GithubFolder+"/"+offer.Manifest.version+"/"+file.path;
            UpdateRemoteFile remote;
            if(offer.Github.TryGetFile(versionPath,out remote)&&remote.Bytes==file.bytes)yield return versionPath;
            const string storePrefix="Resources/Store/";
            if(file.path.StartsWith(storePrefix,StringComparison.Ordinal)){
                string sharedPath="releases/Store/"+file.path.Substring(storePrefix.Length);
                if(offer.Github.TryGetFile(sharedPath,out remote)&&remote.Bytes==file.bytes)yield return sharedPath;
            }
        }

        private static SoftwareUpdateOffer ReadYandexOffer(CancellationToken token)
        {
            UpdateRemoteFile meta=YandexUpdates.Metadata(Feed,"/update.json",true,token);
            if(meta==null)return null;
            if(meta.IsDirectory||meta.Bytes<1||meta.Bytes>ManifestLimit||meta.Hash==null||!HashPattern.IsMatch(meta.Hash))
                throw new InvalidDataException("Не удалось прочитать описание обновления ПО.");
            byte[] json=YandexUpdates.DownloadBytes(Feed,"/update.json",ManifestLimit,token);
            if(json.LongLength!=meta.Bytes||!String.Equals(HashBytes(json),meta.Hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Описание обновления изменилось во время проверки.");
            return ParseOffer(json,null);
        }

        private static void VerifyFile(string path,SoftwareUpdateFile file)
        {
            if(!File.Exists(path)||new FileInfo(path).Length!=file.bytes||
                !String.Equals(HashFile(path),file.sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Не совпала контрольная сумма обновления: "+file.path);
        }

        private static void DownloadVerified(SoftwareUpdateOffer offer,SoftwareUpdateFile file,string output,CancellationToken token)
        {
            if(offer.Github!=null){
                Exception lastError=null;
                foreach(string path in GithubFilePaths(offer,file)){
                    try{
                        offer.Github.DownloadFile(path,output,file.bytes,token);
                        VerifyFile(output,file);
                        return;
                    }catch(Exception error){
                        token.ThrowIfCancellationRequested();
                        if(!SourceFailure(error))throw;
                        lastError=error;
                        File.Delete(output);
                    }
                }
                throw new IOException("Не удалось загрузить файл обновления с GitHub: "+file.path+".",lastError);
            }
            YandexUpdates.DownloadFile(Feed,"/"+file.path,output,file.bytes,token);
            VerifyFile(output,file);
        }
        internal static Task<SoftwareUpdatePlan> StageAsync(SoftwareUpdateOffer offer,string dataRoot,Action<string> status,CancellationToken token)
        {return Task.Run(delegate{return Stage(offer,dataRoot,status,token);},token);}
        private static SoftwareUpdatePlan Stage(SoftwareUpdateOffer offer,string dataRoot,Action<string> status,CancellationToken token)
        {
            if(offer==null)throw new ArgumentNullException("offer");
            token.ThrowIfCancellationRequested();
            var manifest=offer.Manifest;
            ValidateManifest(manifest);
            if(ParseVersion(manifest.version)<=CurrentVersion)
                throw new IOException("Эта версия программы уже установлена.");
            // Use the selected source throughout. A GitHub offer is pinned
            // to its commit, and every copied/downloaded file is hash-checked.
            string stage=FilePath(dataRoot,"Updates/Staging/"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
            try{
                string localRoot=Path.GetDirectoryName(Path.GetFullPath(dataRoot));int done=0;
                foreach(SoftwareUpdateFile file in manifest.files){
                    token.ThrowIfCancellationRequested();
                    if(status!=null)status("Загрузка обновления: "+done+"/"+manifest.files.Count);
                    string output=FilePath(stage,file.path),local=FilePath(localRoot,file.path);Directory.CreateDirectory(Path.GetDirectoryName(output));
                    if(File.Exists(local)&&new FileInfo(local).Length==file.bytes&&String.Equals(HashFile(local),file.sha256,StringComparison.OrdinalIgnoreCase))File.Copy(local,output,false);
                    else DownloadVerified(offer,file,output,token);
                    done++;
                }
                VerifyPayload(stage,manifest,token);
                File.WriteAllText(FilePath(stage,"update.json"),
                    new JavaScriptSerializer{MaxJsonLength=ManifestLimit}.Serialize(manifest),new UTF8Encoding(false));
                if(status!=null)status("Обновление загружено. Подготовка установки…");
                return new SoftwareUpdatePlan{Manifest=manifest,StageRoot=stage};
            }catch{
                // Delete only this newly-created staging directory; Data itself is retained.
                try{FilePath(dataRoot,"Updates/Staging/"+Path.GetFileName(stage));Directory.Delete(stage,true);}catch(IOException){}catch(UnauthorizedAccessException){}
                throw;
            }
        }
    }

    internal static class YandexUpdates
    {
        private const string Api="https://cloud-api.yandex.net/v1/disk/public/resources";
        private sealed class Resource
        {
            public Resource(){}
            public string name {get;set;} public string path {get;set;} public string type {get;set;}
            public long size {get;set;} public string sha256 {get;set;} public Embedded _embedded {get;set;}
        }
        private sealed class Embedded {public Embedded(){} public List<Resource> items {get;set;} public int total {get;set;}}
        private sealed class Link {public Link(){} public string href {get;set;} public string method {get;set;}}
        private static UpdateRemoteFile Convert(Resource r)
        {return new UpdateRemoteFile{Name=r.name,Path=r.path,Bytes=r.size,Hash=r.sha256,IsDirectory=r.type=="dir"};}
        private static string Query(string key,string path)
        {return "?public_key="+Uri.EscapeDataString(key)+(String.IsNullOrEmpty(path)?"":"&path="+Uri.EscapeDataString(path));}
        internal static UpdateRemoteFile Metadata(string key,string path,bool missing,CancellationToken token)
        {Resource r=Read<Resource>(Api+Query(key,path),missing,token);return r==null?null:Convert(r);}
        internal static List<UpdateRemoteFile> List(string key,CancellationToken token){return List(key,null,token);}
        internal static List<UpdateRemoteFile> List(string key,string path,CancellationToken token)
        {
            var result=new List<UpdateRemoteFile>();
            for(int offset=0;offset<512;offset+=100){
                Resource r=Read<Resource>(Api+Query(key,path)+"&limit=100&offset="+offset,false,token);
                if(r.type=="file"){
                    UpdateRemoteFile sharedFile=Convert(r);
                    sharedFile.IsSharedFileRoot=true;
                    result.Add(sharedFile);
                    return result;
                }
                if(r._embedded==null||r._embedded.items==null)throw new InvalidDataException("Не удалось прочитать каталог обновлений.");
                if(r._embedded.total>512||result.Count+r._embedded.items.Count>512)throw new InvalidDataException("В каталоге обновлений слишком много файлов.");
                foreach(Resource item in r._embedded.items)result.Add(Convert(item));
                if(result.Count>=r._embedded.total)return result;
            }
            throw new InvalidDataException("В каталоге обновлений слишком много файлов.");
        }
        private static T Read<T>(string url,bool missing,CancellationToken token) where T:class
        {
            byte[] bytes=Get(new Uri(url),1024*1024,null,missing,token);if(bytes==null)return null;
            return new JavaScriptSerializer{MaxJsonLength=1024*1024}.Deserialize<T>(Encoding.UTF8.GetString(bytes));
        }
        private static Uri DownloadLink(string key,string path,CancellationToken token)
        {
            Link link=Read<Link>(Api+"/download"+Query(key,path),false,token);Uri uri;
            if(link==null||link.method!="GET"||!Uri.TryCreate(link.href,UriKind.Absolute,out uri))throw new InvalidDataException("Не удалось получить файл обновления.");
            ValidateUrl(uri);return uri;
        }
        internal static byte[] DownloadBytes(string key,string path,int maximum,CancellationToken token)
        {return Get(DownloadLink(key,path,token),maximum,null,false,token);}
        internal static void DownloadFile(string key,string path,string output,long expected,CancellationToken token)
        {Get(DownloadLink(key,path,token),expected,output,false,token);}
        private static void ValidateUrl(Uri uri)
        {
            string host=uri.DnsSafeHost;
            if(uri.Scheme!=Uri.UriSchemeHttps||!uri.IsDefaultPort||!String.IsNullOrEmpty(uri.UserInfo)||
                !(host=="cloud-api.yandex.net"||host.EndsWith(".yandex.net",StringComparison.OrdinalIgnoreCase)||host.EndsWith(".yandex.ru",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Неверный адрес сервера обновлений.");
        }
        private static byte[] Get(Uri uri,long maximum,string file,bool missing,CancellationToken token)
        {return UpdateHttp.Get(uri,maximum,file,missing,token,ValidateUrl);}
    }

    internal static class UpdateHttp
    {
        static UpdateHttp()
        {
            // HttpWebRequest captures the TLS policy when the request is created.
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        }

        internal static byte[] Get(Uri uri,long maximum,string file,bool missing,CancellationToken token,Action<Uri> validateUrl)
        {
            for(int redirects=0;redirects<6;redirects++){
                token.ThrowIfCancellationRequested();validateUrl(uri);
                var request=(HttpWebRequest)WebRequest.Create(uri);request.Method="GET";request.AllowAutoRedirect=false;
                request.Timeout=15000;request.ReadWriteTimeout=30000;request.UserAgent="MEDVED-Control-Center/"+SoftwareUpdates.CurrentVersion;
                using(token.Register(request.Abort)){
                    try{using(var response=(HttpWebResponse)request.GetResponse()){
                        int code=(int)response.StatusCode;
                        if(code>=300&&code<=399){string location=response.Headers["Location"];if(String.IsNullOrEmpty(location))throw new IOException("Сервер обновлений не указал файл.");uri=new Uri(uri,location);continue;}
                        if(code!=200)throw new IOException("Сервер обновлений недоступен.");
                        if(response.ContentLength>maximum)throw new InvalidDataException("Размер файла обновления превышен.");
                        using(Stream output=file==null?(Stream)new MemoryStream():new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        using(Stream input=response.GetResponseStream()){
                            byte[] buffer=new byte[65536];long count=0;int n;
                            while((n=input.Read(buffer,0,buffer.Length))>0){token.ThrowIfCancellationRequested();count+=n;if(count>maximum)throw new InvalidDataException("Размер файла обновления превышен.");output.Write(buffer,0,n);}
                            return file==null?((MemoryStream)output).ToArray():null;
                        }
                    }}catch(WebException ex){
                        token.ThrowIfCancellationRequested();
                        using(var error=ex.Response as HttpWebResponse){if(missing&&error!=null&&error.StatusCode==HttpStatusCode.NotFound)return null;}
                        throw new IOException("Не удалось связаться с сервером обновлений. Повторите проверку позднее.",ex);
                    }
                }
            }
            throw new IOException("Слишком много перенаправлений сервера обновлений.");
        }
    }
}
