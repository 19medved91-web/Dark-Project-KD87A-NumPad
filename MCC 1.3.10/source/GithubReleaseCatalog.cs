using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace MedvedControl
{
    // Resolve main once per check. All files of one offer come from the same commit.
    internal sealed class GithubReleaseCatalog
    {
        private const string Repo="19medved91-web/Dark-Project-KD87A-NumPad";
        private const string Api="https://api.github.com/repos/"+Repo+"/git/";
        private const string Raw="https://raw.githubusercontent.com/"+Repo+"/";
        private static readonly Regex ObjectId=new Regex(@"\A[0-9a-f]{40}\z",RegexOptions.CultureInvariant);
        private static readonly SemaphoreSlim RefreshLock=new SemaphoreSlim(1,1);
        private static GithubReleaseCatalog latest;
        private static DateTime checkAfter;
        private static IOException recentFailure;
        private static readonly Dictionary<string,string> hashes=new Dictionary<string,string>(StringComparer.Ordinal);
        private readonly Dictionary<string,Entry> entries=new Dictionary<string,Entry>(StringComparer.Ordinal);
        internal readonly string Commit;
        private sealed class Entry
        {
            public Entry(){}
            public string path {get;set;} public string type {get;set;} public string sha {get;set;}
            public long size {get;set;} public string mode {get;set;}
        }
        private sealed class Tree
        {
            public Tree(){}
            public bool truncated {get;set;} public List<Entry> tree {get;set;}
        }
        private sealed class Reference { public Reference(){} public Entry @object {get;set;} }

        private static void CheckUrl(Uri uri)
        {
            if(uri.Scheme!=Uri.UriSchemeHttps||!uri.IsDefaultPort||uri.UserInfo.Length!=0||
                (uri.DnsSafeHost!="api.github.com"&&uri.DnsSafeHost!="raw.githubusercontent.com"))
                throw new InvalidDataException("Недопустимый адрес файла GitHub.");
        }
        private static T Json<T>(string resource,int maximum,CancellationToken token) where T:class
        {
            byte[] data=UpdateHttp.Get(new Uri(Api+resource),maximum,null,false,token,CheckUrl);
            try{
                T value=new JavaScriptSerializer{MaxJsonLength=maximum}.Deserialize<T>(Encoding.UTF8.GetString(data));
                if(value!=null)return value;
            }catch(ArgumentException ex){throw new InvalidDataException("Неверный ответ GitHub.",ex);}
            catch(InvalidOperationException ex){throw new InvalidDataException("Неверный ответ GitHub.",ex);}
            throw new InvalidDataException("Пустой ответ GitHub.");
        }
        private static bool ValidId(string id){return id!=null&&ObjectId.IsMatch(id);}
        private static Tree ReadTree(string id,bool recursive,CancellationToken token)
        {
            Tree t=Json<Tree>("trees/"+id+(recursive?"?recursive=1":""),16*1024*1024,token);
            if(t.truncated||t.tree==null)throw new InvalidDataException("GitHub вернул неполный каталог.");
            return t;
        }
        private GithubReleaseCatalog(string commit,CancellationToken token)
        {
            Commit=commit;
            Entry release=ReadTree(commit,false,token).tree.Find(e=>e!=null&&e.type=="tree"&&e.path=="releases");
            if(release==null||!ValidId(release.sha))throw new InvalidDataException("На GitHub не найден каталог releases.");
            foreach(Entry e in ReadTree(release.sha,true,token).tree){
                token.ThrowIfCancellationRequested();
                if(e==null||String.IsNullOrEmpty(e.path)||!ValidId(e.sha)||e.size<0)throw new InvalidDataException("Неверное описание файла GitHub.");
                if(e.type!="tree"&&(e.type!="blob"||(e.mode!="100644"&&e.mode!="100755")))continue;
                string path="releases/"+e.path;
                if(entries.ContainsKey(path))throw new InvalidDataException("Повторяющийся путь в каталоге GitHub.");
                entries.Add(path,e);
            }
        }
        internal static GithubReleaseCatalog Open(CancellationToken token,bool forceRefresh=false)
        {
            RefreshLock.Wait(token);
            try{
                if(!forceRefresh&&DateTime.UtcNow<checkAfter){
                    if(recentFailure!=null)throw new IOException(recentFailure.Message,recentFailure);
                    return latest;
                }
                try{
                    Reference head=Json<Reference>("ref/heads/main",64*1024,token);
                    if(head.@object==null||head.@object.type!="commit"||!ValidId(head.@object.sha))
                        throw new InvalidDataException("Не удалось определить версию каталога GitHub.");
                    if(latest==null||latest.Commit!=head.@object.sha)latest=new GithubReleaseCatalog(head.@object.sha,token);
                    recentFailure=null;checkAfter=DateTime.UtcNow.AddSeconds(30);
                    return latest;
                }catch(IOException ex){
                    recentFailure=ex;checkAfter=DateTime.UtcNow.AddSeconds(10);throw;
                }
            }finally{RefreshLock.Release();}
        }
        private static UpdateRemoteFile Describe(Entry e)
        {
            string name=e.path.Substring(e.path.LastIndexOf('/')+1);
            return new UpdateRemoteFile{Name=name,Path="/"+name,Bytes=e.size,IsDirectory=e.type=="tree",GitBlobSha=e.sha};
        }
        internal List<UpdateRemoteFile> List(string folder)
        {
            Entry dir;
            if(folder!="releases"&&(!entries.TryGetValue(folder,out dir)||dir.type!="tree"))
                throw new DirectoryNotFoundException("На GitHub не найден каталог "+folder+".");
            string prefix=folder+"/";
            var files=new List<UpdateRemoteFile>();
            foreach(var pair in entries)if(pair.Key.StartsWith(prefix,StringComparison.Ordinal)&&pair.Key.IndexOf('/',prefix.Length)<0)
                files.Add(Describe(pair.Value));
            return files;
        }
        internal bool TryGetFile(string path,out UpdateRemoteFile file)
        {
            Entry e;file=null;
            if(!entries.TryGetValue(path,out e)||e.type!="blob")return false;
            file=Describe(e);return true;
        }
        internal bool HasFile(string path){UpdateRemoteFile file;return TryGetFile(path,out file);}
        internal IEnumerable<UpdateRemoteFile> FilesBelow(string folder)
        {
            string prefix=folder+"/";
            foreach(var pair in entries)if(pair.Key.StartsWith(prefix,StringComparison.Ordinal)&&pair.Value.type=="blob"){
                UpdateRemoteFile file=Describe(pair.Value);file.Path=pair.Key;yield return file;
            }
        }
        private Entry RequireFile(string path,long maximum)
        {
            Entry e;
            if(!entries.TryGetValue(path,out e)||e.type!="blob")throw new FileNotFoundException("На GitHub отсутствует "+path+".");
            if(e.size>maximum)throw new InvalidDataException("Файл GitHub превышает допустимый размер.");
            return e;
        }
        private Uri FileUri(string path)
        {return new Uri(Raw+Commit+"/"+String.Join("/",Array.ConvertAll(path.Split('/'),Uri.EscapeDataString)));}
        private static string BlobHash(Stream input)
        {
            using(var sha=SHA1.Create()){
                byte[] header=Encoding.ASCII.GetBytes("blob "+input.Length.ToString(CultureInfo.InvariantCulture)+"\0");
                sha.TransformBlock(header,0,header.Length,header,0);
                byte[] buffer=new byte[65536];int n;
                while((n=input.Read(buffer,0,buffer.Length))>0)sha.TransformBlock(buffer,0,n,buffer,0);
                sha.TransformFinalBlock(buffer,0,0);
                return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
            }
        }
        internal static bool MatchesBlob(byte[] bytes,string gitBlobSha)
        {using(var input=new MemoryStream(bytes,false))return BlobHash(input)==gitBlobSha;}
        internal byte[] DownloadBytes(string path,int maximum,CancellationToken token)
        {
            Entry e=RequireFile(path,maximum);
            byte[] data=UpdateHttp.Get(FileUri(path),e.size,null,false,token,CheckUrl);
            if(data.LongLength!=e.size||!MatchesBlob(data,e.sha))throw new InvalidDataException("Содержимое файла GitHub изменено: "+path);
            return data;
        }
        internal void DownloadFile(string path,string output,long expected,CancellationToken token)
        {
            Entry e=RequireFile(path,expected);
            if(e.size!=expected)throw new InvalidDataException("Размер файла GitHub отличается от ожидаемого.");
            UpdateHttp.Get(FileUri(path),expected,output,false,token,CheckUrl);
            using(Stream input=File.OpenRead(output))
                if(input.Length!=expected||BlobHash(input)!=e.sha)throw new InvalidDataException("Содержимое файла GitHub изменено: "+path);
        }
        internal string Sha256(string path,int maximum,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Entry e=RequireFile(path,maximum);string hash;
            lock(hashes)if(hashes.TryGetValue(e.sha,out hash))return hash;
            hash=SoftwareUpdates.HashBytes(DownloadBytes(path,maximum,token));
            lock(hashes){if(hashes.Count>=2048)hashes.Clear();hashes[e.sha]=hash;}
            return hash;
        }
    }
}
