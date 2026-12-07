using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private const string StoreUrl = "https://medved.local/store/";
        private const string StoreRepositoryRoot = "releases/Store/";
        private static readonly Regex StoreObjectId = new Regex(@"\A[0-9a-f]{40}\z", RegexOptions.CultureInvariant);
        private readonly Dictionary<string,StoreCatalog> storeSnapshots = new Dictionary<string,StoreCatalog>(StringComparer.Ordinal);
        private readonly Queue<string> storeSnapshotOrder = new Queue<string>();
        private readonly SemaphoreSlim storeReadGate = new SemaphoreSlim(4,4);
        private Task<StoreCatalog> storeCatalogLoading;
#if LOCAL_DISPLAY_THEMES
        private StoreCatalog currentStoreCatalog;
#endif

        private async Task<StoreCatalog> LoadStoreCatalog()
        {
            if(closing)return null;
            if(storeCatalogLoading==null){
                var token=softwareUpdateCancellation.Token;
                bool offline=Program.TestMode||Program.OfflineUi;
                storeCatalogLoading=Task.Run(()=>StoreCatalog.Load(Program.DataRoot,offline,token),token);
            }
            var pending=storeCatalogLoading;
            StoreCatalog catalog=null;
            try{catalog=await pending;}
            catch(OperationCanceledException){return null;}
            catch(Exception error){LogWindowError("Каталог тем",error);}
            finally{if(storeCatalogLoading==pending)storeCatalogLoading=null;}
            if(closing)return null;
            if(catalog!=null){
                if(!storeSnapshots.ContainsKey(catalog.Revision)){
                    storeSnapshotOrder.Enqueue(catalog.Revision);
                    if(storeSnapshotOrder.Count>4)storeSnapshots.Remove(storeSnapshotOrder.Dequeue());
                }
                storeSnapshots[catalog.Revision]=catalog;
#if LOCAL_DISPLAY_THEMES
                currentStoreCatalog=catalog;
#endif
            }
            return catalog;
        }

        private async Task PublishStoreCatalog(StartupAttempt attempt,Dictionary<string,object> message)
        {
#if LOCAL_DISPLAY_THEMES
            var loading=LoadStoreCatalog();
            var folderThemes=await LoadLocalDisplayThemes();
            var cached=currentStoreCatalog;
            await PublishStoreCatalogResult(attempt,message,cached,folderThemes);
            var catalog=await loading;
            if(catalog!=null&&catalog!=cached)
                await PublishStoreCatalogResult(attempt,message,catalog,folderThemes);
#else
            var catalog=await LoadStoreCatalog();
            await PublishStoreCatalogResult(attempt,message,catalog,new DisplayThemeDescriptor[0]);
#endif
        }

        private async Task PublishStoreCatalogResult(StartupAttempt attempt,Dictionary<string,object> message,
            StoreCatalog catalog,DisplayThemeDescriptor[] folderThemes)
        {
            if(!IsCurrentStartup(attempt)||!interfaceUsable)return;
            object request;
            string json=Program.Json.Serialize(new {
                requestId=message.TryGetValue("requestId",out request)&&request is int?(int?)request:null,
                revision=catalog==null?null:catalog.Revision,
                themes=catalog==null?(object)new object[0]:catalog.Themes,
                customThemes=DisplayThemeCatalog(catalog,folderThemes)
            });
            await web.ExecuteScriptAsync("window.__nativeStoreCatalog&&window.__nativeStoreCatalog("+json+")");
        }

        private bool TryStoreRoute(string url,out StoreCatalog snapshot,out UpdateRemoteFile file)
        {
            snapshot=null;file=null;
            if(!url.StartsWith(StoreUrl,StringComparison.Ordinal))return false;
            int slash=url.IndexOf('/',StoreUrl.Length);
            if(slash!=StoreUrl.Length+40||!storeSnapshots.TryGetValue(url.Substring(StoreUrl.Length,40),out snapshot))return false;
            string path=url.Substring(slash+1);
            if(path=="clock.html?movieProfiles=1")path="clock.html";
            if(path.Length==0||path.Length>2048||path.IndexOfAny(new[]{'?','#','\\'})>=0||
                path.IndexOf("%2f",StringComparison.OrdinalIgnoreCase)>=0||path.IndexOf("%5c",StringComparison.OrdinalIgnoreCase)>=0)return false;
            return snapshot.TryGetFile(Uri.UnescapeDataString(path),out file);
        }

        private bool IsStoreFrame(string uri)
        {
            if(IsDisplayThemeFrame(uri))return true;
            StoreCatalog snapshot;UpdateRemoteFile file;
            if(TryStoreRoute(uri,out snapshot,out file))return StoreMime(file.Path)=="text/html";
            string bundled=StorePreviewResource(uri);
            return bundled!=null&&bundled.EndsWith(".html",StringComparison.Ordinal);
        }

        private static string StoreMime(string path)
        {
            switch(Path.GetExtension(path).ToLowerInvariant()){
                case ".html": case ".htm": return "text/html";
                case ".js": case ".mjs": return "text/javascript";
                case ".css": return "text/css";
                case ".json": return "application/json";
                case ".png": return "image/png";
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".webp": return "image/webp";
                case ".gif": return "image/gif";
                case ".svg": return "image/svg+xml";
                case ".avif": return "image/avif";
                case ".otf": return "font/otf";
                case ".ttf": return "font/ttf";
                case ".woff": return "font/woff";
                case ".woff2": return "font/woff2";
                default: return null;
            }
        }

        private static byte[] VerifiedStoreStream(Stream input,UpdateRemoteFile file)
        {
            if(input==null||input.Length>StoreCatalog.MaximumFileBytes||(file.Bytes>=0&&input.Length!=file.Bytes))return null;
            using(var reader=new BinaryReader(input)){
                int length=(int)input.Length;
                byte[] data=reader.ReadBytes(length);
                return data.Length==length&&GithubReleaseCatalog.MatchesBlob(data,file.GitBlobSha)?data:null;
            }
        }

        private static byte[] VerifiedStoreFile(string path,UpdateRemoteFile file)
        {
            try{
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                    return VerifiedStoreStream(input,file);
            }catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
        }

        private static byte[] ReadStoreFile(StoreCatalog snapshot,UpdateRemoteFile file,CancellationToken token)
        {
            if(file.Bytes< -1||file.Bytes>StoreCatalog.MaximumFileBytes||file.IsDirectory||file.GitBlobSha==null||
                !StoreObjectId.IsMatch(file.GitBlobSha)||!file.Path.StartsWith(StoreRepositoryRoot,StringComparison.Ordinal))
                throw new InvalidDataException("Недопустимый ресурс магазина.");
            token.ThrowIfCancellationRequested();
            string cacheName="Store/blobs/"+file.GitBlobSha;
            string cache=SoftwareUpdates.FilePath(Program.DataRoot,cacheName);
            byte[] data=VerifiedStoreFile(cache,file);
            if(data!=null)return data;
            // Only reuse a bundled asset if its bytes are exactly the pinned Git object.
            string relative=file.Path.Substring(StoreRepositoryRoot.Length);
            using(var bundled=OpenStoreResource(relative,false))data=VerifiedStoreStream(bundled,file);
            if(data!=null)return data;
            if(!snapshot.Online||Program.OfflineUi||Program.TestMode)throw new FileNotFoundException("Ресурс темы ещё не сохранён для работы без сети.");
            data=snapshot.Download(file,token);
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(cache));
            string temporary=SoftwareUpdates.FilePath(Program.DataRoot,cacheName+"."+Guid.NewGuid().ToString("N")+".tmp");
            try{
                using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    output.Write(data,0,data.Length);
                token.ThrowIfCancellationRequested();
                cache=SoftwareUpdates.FilePath(Program.DataRoot,cacheName);
                try{
                    if(File.Exists(cache))File.Replace(temporary,cache,null);
                    else File.Move(temporary,cache);
                }catch(IOException){
                    // Concurrent requests for this immutable blob can finish together.
                    if(VerifiedStoreFile(cache,file)==null)throw;
                }
            }finally{if(File.Exists(temporary))File.Delete(temporary);}
            return data;
        }

        private async Task<byte[]> ReadStoreFileAsync(StoreCatalog snapshot,UpdateRemoteFile file)
        {
            var token=softwareUpdateCancellation.Token;
            await storeReadGate.WaitAsync(token);
            try{return await Task.Run(()=>ReadStoreFile(snapshot,file,token),token);}
            finally{storeReadGate.Release();}
        }

        private static string StoreResponseHeaders(string mime,string root,bool animation)
        {
            string charset=mime.StartsWith("text/",StringComparison.Ordinal)?"; charset=utf-8":"";
            string headers="Content-Type: "+mime+charset+"\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff";
            if(mime!="text/html")return headers+"\r\nAccess-Control-Allow-Origin: null";
            return headers+"\r\nContent-Security-Policy: sandbox allow-scripts; default-src 'none'; script-src 'unsafe-inline' "+root+
                "; style-src 'unsafe-inline' "+root+"; img-src data: blob: "+root+(animation?" https://medved.local/animation/":"")+
                "; font-src data: blob: "+root+"; connect-src "+root+"; frame-src "+root+
                "; worker-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";
        }

        private async Task RespondStoreFile(CoreWebView2Environment environment,CoreWebView2WebResourceRequestedEventArgs e,
            StoreCatalog snapshot,UpdateRemoteFile file)
        {
            var deferral=e.GetDeferral();
            try{
                string mime=StoreMime(file.Path);
                if(mime==null||e.Request.Method!="GET"||(e.ResourceContext==CoreWebView2WebResourceContext.Document&&mime!="text/html"))
                    throw new InvalidDataException("Недоступный тип ресурса магазина.");
                byte[] data=await ReadStoreFileAsync(snapshot,file);
                if(closing||IsDisposed)return;
                string root=StoreUrl+snapshot.Revision+"/";
                if(mime=="text/html"||mime=="text/css"||mime=="text/javascript"){
                    string original=Encoding.UTF8.GetString(data);
                    // Older Store modules contain absolute URLs to the shared script, fonts and clock iframe.
                    if(original.Contains(StoreUrl))data=Encoding.UTF8.GetBytes(original.Replace(StoreUrl,root));
                }
                e.Response=environment.CreateWebResourceResponse(new MemoryStream(data,false),200,"OK",
                    StoreResponseHeaders(mime,root,file.Path==StoreRepositoryRoot+"animation.html"));
            }catch(Exception error){
                if(!closing&&!IsDisposed){
                    LogWindowError("Ресурс магазина",error);
                    e.Response=environment.CreateWebResourceResponse(new MemoryStream(),404,"Not Found","Content-Type: text/plain");
                }
            }finally{try{deferral.Complete();}catch(ObjectDisposedException){}}
        }
    }
}
