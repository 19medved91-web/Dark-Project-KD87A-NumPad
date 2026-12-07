using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private const string DisplayThemeUrl = "https://medved.local/display-themes/";
        private const string HtmlManifestTag = "<script type=\"application/json\" id=\"medved-theme\">";
        private const string HtmlPreviewPath = "index.html";
        private const int MaximumDisplayHtmlBytes = 4*1024*1024;
        internal const string LocalDisplayThemeSource = "local:Themes";
        private static readonly Regex DisplayId = new Regex(@"\A[a-z][a-z0-9-]{0,62}\z", RegexOptions.CultureInvariant);
        private static readonly Regex DisplayRevision = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
        private static readonly Regex DisplayFrameToken = new Regex(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
        private readonly SemaphoreSlim displayThemeCommands = new SemaphoreSlim(1,1);

        internal static bool IsDisplayThemeId(string id)
        {
            return id!=null&&DisplayId.IsMatch(id)&&id!="animation"&&id!="bear"&&id!="base"&&id!="clock"&&id!="daisy";
        }

        private static string DisplayPath(DisplayThemeDescriptor theme)
        {
            return DisplayThemeUrl+theme.id+"/"+theme.revision+"/";
        }

        private static object InstalledDisplayTheme(DisplayThemeDescriptor theme,StoreCatalog catalog)
        {
            bool fromFolder=theme.StoreCardId==LocalDisplayThemeSource;
            bool remote=!fromFolder&&catalog!=null&&catalog.DisplayPackages.Any(p=>p.Id==theme.id);
            return new {id=theme.id,title=theme.name,name=theme.name,version=theme.version,revision=theme.revision,
                theme.description,
                custom=true,source=fromFolder?"folder":"local",installed=true,settings=theme.settings,theme.positionEditing,
                previewUrl=DisplayPath(theme)+"files/"+theme.preview,theme.kdUnavailableReason,
                canDownload=remote,catalogRevision=remote?catalog.Revision:null};
        }

        private object[] DisplayThemeCatalog(StoreCatalog catalog,DisplayThemeDescriptor[] folderThemes)
        {
            var cards=new List<object>();
            var installed=displayThemes.List().Where(theme=>theme.ImportedExplicitly&&theme.StoreCardId==null)
                .Concat(folderThemes).ToArray();
            foreach(var theme in installed)cards.Add(InstalledDisplayTheme(theme,catalog));
            if(catalog!=null)
                foreach(var package in catalog.DisplayPackages)
                    if(!installed.Any(t=>t.id==package.Id))
                        cards.Add(new {id=package.Id,title=package.Id,name=package.Id,custom=true,source="store",
                            installed=false,settings=new object[0],description="Пакет из магазина",
                            canDownload=true,catalogRevision=catalog.Revision});
            return cards.ToArray();
        }

        private static string DisplayText(Dictionary<string,object> message,string key)
        {
            object value;
            return message.TryGetValue(key,out value)?value as string:null;
        }

        private StoreCatalog DisplayStoreSnapshot(string revision)
        {
            StoreCatalog catalog;
            return revision!=null&&storeSnapshots.TryGetValue(revision,out catalog)?catalog:null;
        }

        private static string ChooseDisplayThemeFile(IWin32Window owner,string title,string filter)
        {
            using(var dialog=new OpenFileDialog{Title=title,Filter=filter,CheckFileExists=true,
                CheckPathExists=true,Multiselect=false,RestoreDirectory=true})
                return dialog.ShowDialog(owner)==DialogResult.OK?dialog.FileName:null;
        }

        private async Task<DisplayThemeDescriptor> DownloadDisplayTheme(string id,StoreCatalog catalog,CancellationToken token)
        {
            var item=catalog==null?null:catalog.DisplayPackages.FirstOrDefault(p=>p.Id==id);
            UpdateRemoteFile file;
            if(item==null||!catalog.TryGetFile(item.Path,out file))
                throw new IOException("Пакет темы отсутствует в текущем каталоге. Обновите магазин.");
            var data=await ReadStoreFileAsync(catalog,file);
            return await ImportDisplayArchive(id,data,token);
        }

        private Task<DisplayThemeDescriptor> ImportDisplayArchive(string id,byte[] data,CancellationToken token,string storeCardId=null)
        {
            return Task.Run(()=>ImportDisplayArchive(displayThemes,Program.DataRoot,id,data,token,storeCardId),token);
        }

        private static DisplayThemeDescriptor ImportDisplayArchive(DisplayThemeLibrary library,string dataRoot,
            string id,byte[] data,CancellationToken token,string storeCardId)
        {
            string path=SoftwareUpdates.FilePath(dataRoot,"Temp/display-theme-"+Guid.NewGuid().ToString("N")+".medved-theme");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            try {
                using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    output.Write(data,0,data.Length);
                return library.Import(path,token,id,storeCardId);
            }finally{if(File.Exists(path))File.Delete(path);}
        }

        private async Task<DisplayThemeDescriptor> InspectStoreHtml(string cardId,StoreCatalog catalog,CancellationToken token)
        {
            var card=catalog==null?null:catalog.Themes.FirstOrDefault(item=>item.id==cardId);
            UpdateRemoteFile file;
            if(card==null||!catalog.TryGetFile(card.path,out file))return null;
            byte[] data=await ReadStoreFileAsync(catalog,file);
            return await ImportDisplayHtml(data,cardId,token);
        }

        private async Task<DisplayThemeDescriptor> ImportDisplayHtml(byte[] data,string storeCardId,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] descriptor=DisplayHtmlDescriptor(data);
            if(descriptor==null)return null;
            return await ImportDisplayArchive(null,PackDisplayHtml(data,descriptor),token,storeCardId);
        }

        private static byte[] DisplayHtmlDescriptor(byte[] data)
        {
            // Legacy pages keep using the normal preview and exporter when there is no descriptor.
            string html=Encoding.UTF8.GetString(data);
            int start=html.IndexOf(HtmlManifestTag,StringComparison.OrdinalIgnoreCase);
            if(start<0)return null;
            if(data.Length>MaximumDisplayHtmlBytes)throw new InvalidDataException("HTML-тема превышает 4 МБ.");
            start+=HtmlManifestTag.Length;
            int end=html.IndexOf("</script>",start,StringComparison.OrdinalIgnoreCase);
            if(end<0||end-start>128*1024||html.IndexOf(HtmlManifestTag,start,StringComparison.OrdinalIgnoreCase)>=0)
                throw new InvalidDataException("Некорректный описатель настроек HTML-темы.");
            return Encoding.UTF8.GetBytes(html.Substring(start,end-start));
        }

        private static byte[] PackDisplayHtml(byte[] data,byte[] descriptor,bool fromFolder=false)
        {
            // Separate revision URLs for local and Store versions of identical HTML.
            var stamp=new DateTimeOffset(2000,1,fromFolder?2:1,0,0,0,TimeSpan.Zero);
            using(var output=new MemoryStream()){
                using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true)){
                    AddDisplayHtmlEntry(zip,"theme.json",descriptor,stamp);
                    AddDisplayHtmlEntry(zip,HtmlPreviewPath,data,stamp);
                }
                return output.ToArray();
            }
        }

        private static void AddDisplayHtmlEntry(ZipArchive zip,string name,byte[] contents,DateTimeOffset stamp)
        {
            var entry=zip.CreateEntry(name,CompressionLevel.Fastest);
            // Identical HTML must keep the same package identity on every load.
            entry.LastWriteTime=stamp;
            using(var file=entry.Open())file.Write(contents,0,contents.Length);
        }

        private Dictionary<string,object> DisplayClientValues(DisplayThemeDescriptor theme,Dictionary<string,object> stored)
        {
            var values=new Dictionary<string,object>(stored,StringComparer.Ordinal);
            foreach(var field in theme.settings.Where(f=>f.type=="image"||f.type=="font")){
                object raw;
                if(!stored.TryGetValue(field.key,out raw)||raw==null)continue;
                var asset=raw as IDictionary<string,object>;
                if(asset==null)asset=Program.Json.Deserialize<Dictionary<string,object>>(Program.Json.Serialize(raw));
                object assetRevision,name,mime;
                if(asset==null||!asset.TryGetValue("revision",out assetRevision)||!(assetRevision is string)||
                    !DisplayRevision.IsMatch((string)assetRevision)||!asset.TryGetValue("name",out name)||
                    !asset.TryGetValue("mime",out mime)){values[field.key]=null;continue;}
                values[field.key]=new {name,mime,url=DisplayPath(theme)+"assets/"+field.key+"?v="+assetRevision};
            }
            return values;
        }

        private async Task DisplayThemeFromUi(StartupAttempt attempt,Dictionary<string,object> message)
        {
            object number;
            if(!message.TryGetValue("requestId",out number)||!(number is int)||(int)number<1)return;
            int requestId=(int)number;
            string action=DisplayText(message,"action"),id=DisplayText(message,"id");
            string revision=DisplayText(message,"revision");
            var token=softwareUpdateCancellation.Token;
            bool acquired=false,cancelled=false;
            string error=null,base64=null;
            DisplayThemeDescriptor theme=null;
            Dictionary<string,object> values=null;
            DisplayKdState kd=null;
            StoreCatalog catalog=null;
            try{
                await displayThemeCommands.WaitAsync(token);acquired=true;
                if(!IsCurrentStartup(attempt)||closing)return;
                var library=action=="inspect"||action=="download"?displayThemes:DisplayLibrary(id,revision);
                catalog=DisplayStoreSnapshot(DisplayText(message,"catalogRevision"));
                if(action=="inspect"){
                    theme=await InspectStoreHtml(id,catalog,token);
                }else{
                    if(!IsDisplayThemeId(id))throw new InvalidDataException("Недопустимый ID темы.");
                    theme=library.Find(id);
                    if(action=="download")theme=await DownloadDisplayTheme(id,catalog,token);
                    if(theme==null)throw new IOException("Тема не установлена в локальный каталог.");
                    if(action!="download"&&action!="load"){
                        if(revision!=theme.revision)
                            throw new IOException("Тема обновилась. Откройте её настройки заново.");
                        string key=DisplayText(message,"key");
                        object value;
                        if(action=="set"){
                            if(!message.TryGetValue("value",out value))throw new InvalidDataException("Значение настройки отсутствует.");
                            values=library.SetValue(id,key,value);
                        }else if(action=="positions"){
                            if(!message.TryGetValue("values",out value)||!(value is Dictionary<string,object>))
                                throw new InvalidDataException("Координаты темы отсутствуют.");
                            values=library.SetPositions(id,(Dictionary<string,object>)value);
                        }else if(action=="reset")values=library.Reset(id);
                        else if(action=="asset"){
                            var field=theme.settings.FirstOrDefault(f=>f.key==key&&(f.type=="image"||f.type=="font"));
                            if(field==null)throw new InvalidDataException("Настройка не принимает файл.");
                            if(message.TryGetValue("value",out value)){
                                if(value!=null)throw new InvalidDataException("Файл выбирается только в диалоге Центра.");
                                values=library.ClearAsset(id,key);
                            }else{
                                string filter=String.Join(";",field.extensions.Select(ext=>"*"+ext));
                                string path=ChooseDisplayThemeFile(this,field.label,"Поддерживаемые файлы ("+filter+")|"+filter);
                                if(path==null)cancelled=true;
                                else values=await Task.Run(()=>library.SetAsset(id,key,path),token);
                            }
                        }else if(action=="export"){
                            var state=GetDisplayKdState(theme,library.ReadValues(id));
                            if(!state.available)throw new InvalidDataException(state.reason);
                            base64=Convert.ToBase64String(ReadDisplayExport(library,theme));
                        }else throw new InvalidDataException("Неизвестная команда темы.");
                    }
                }
                if(theme!=null&&!cancelled){
                    var stored=values??library.ReadValues(theme.id);
                    kd=GetDisplayKdState(theme,stored);
                    values=DisplayClientValues(theme,stored);
                }
            }catch(OperationCanceledException){cancelled=true;}
            catch(Exception failure){error=failure.Message;}
            finally{if(acquired)displayThemeCommands.Release();}
            if(!IsCurrentStartup(attempt)||closing||web.CoreWebView2==null)return;
            string json=Program.Json.Serialize(new {requestId,action,ok=error==null&&!cancelled,cancelled,error,
                theme=theme==null?null:InstalledDisplayTheme(theme,catalog),values,kd,base64});
            await web.ExecuteScriptAsync("window.__nativeDisplayThemeResult&&window.__nativeDisplayThemeResult("+json+")");
        }

        private sealed class DisplayKdState
        {
            public bool available {get;set;}
            public string reason {get;set;}
        }

        private const int ImportedStoreThemeId = 6;

        private static DisplayKdState GetDisplayKdState(DisplayThemeDescriptor theme,Dictionary<string,object> values)
        {
            if(theme.exports==null||!theme.exports.Any(e=>e.format=="MTH1"))
                return new DisplayKdState{reason=theme.kdUnavailableReason??"Для темы нет готового файла MTH1."};
            foreach(var field in theme.settings){
                object value;
                if(!values.TryGetValue(field.key,out value)||Program.Json.Serialize(value)!=Program.Json.Serialize(field.@default))
                    return new DisplayKdState{reason="Готовый файл MTH1 использует исходные настройки темы."};
            }
            return new DisplayKdState{available=true};
        }

        private byte[] ReadDisplayExport(DisplayThemeLibrary library,DisplayThemeDescriptor theme)
        {
            using(var stream=library.OpenExport(theme.id,theme.revision,"MTH1")){
                if(stream==null||stream.Length<64832||stream.Length>MaxStoreThemeBytes)
                    throw new InvalidDataException("Проверенный экспорт MTH1 отсутствует или повреждён.");
                using(var reader=new BinaryReader(stream)){
                    var data=reader.ReadBytes((int)stream.Length);
                    if(data.Length<64832||data[4]<10||data[4]>11||data[5]==128)
                        throw new InvalidDataException("Установка импортируемой темы поддерживает MTH1 версии 10 или 11 для оформления экрана.");
                    return StoreThemeBlob(data,ImportedStoreThemeId);
                }
            }
        }

        private sealed class DisplayThemeRoute
        {
            internal string Id,Revision,File,Key,AssetRevision;
        }

        private static DisplayThemeRoute ParseDisplayThemeRoute(string absolute,bool frame)
        {
            if(absolute==null||!absolute.StartsWith(DisplayThemeUrl,StringComparison.Ordinal)||absolute.Length>900)return null;
            string path=absolute.Substring(DisplayThemeUrl.Length),assetRevision=null;
            int fragment=path.IndexOf('#');
            if(fragment>=0){
                if(!frame||!DisplayFrameToken.IsMatch(path.Substring(fragment+1)))return null;
                path=path.Substring(0,fragment);
            }
            int query=path.IndexOf('?');
            if(query>=0){
                string suffix=path.Substring(query+1);
                if(frame||!suffix.StartsWith("v=",StringComparison.Ordinal)||!DisplayRevision.IsMatch(suffix.Substring(2)))return null;
                assetRevision=suffix.Substring(2);path=path.Substring(0,query);
            }
            if(path.IndexOfAny(new[]{'\\','%'})>=0)return null;
            string[] parts=path.Split(new[]{'/'},4);
            if(parts.Length!=4||!IsDisplayThemeId(parts[0])||!DisplayRevision.IsMatch(parts[1]))return null;
            var result=new DisplayThemeRoute{Id=parts[0],Revision=parts[1]};
            if(parts[2]=="files"&&assetRevision==null&&parts[3].Length>0)result.File=parts[3];
            else if(!frame&&parts[2]=="assets"&&assetRevision!=null&&DisplayId.IsMatch(parts[3])){
                result.Key=parts[3];result.AssetRevision=assetRevision;
            }else return null;
            return result;
        }

        private DisplayThemeLibrary DisplayLibrary(string id,string revision)
        {
#if LOCAL_DISPLAY_THEMES
            string folderRevision;
            if(id!=null&&folderThemeRevisions.TryGetValue(id,out folderRevision)&&folderRevision==revision)
                return folderThemeLibrary;
#endif
            return displayThemes;
        }

        private bool IsDisplayThemeFrame(string absolute)
        {
            var route=ParseDisplayThemeRoute(absolute,true);
            if(route==null)return false;
            var theme=DisplayLibrary(route.Id,route.Revision).Find(route.Id);
            return theme!=null&&theme.revision==route.Revision&&theme.preview==route.File;
        }

        private sealed class DisplayResource
        {
            internal Stream Data;
            internal string Mime;
        }

        private async Task RespondDisplayThemeFile(CoreWebView2Environment environment,CoreWebView2WebResourceRequestedEventArgs e)
        {
            var deferral=e.GetDeferral();
            Stream response=null;
            try{
                var route=ParseDisplayThemeRoute(e.Request.Uri,false);
                if(route==null||e.Request.Method!="GET"||
                    (e.ResourceContext==CoreWebView2WebResourceContext.Document&&!IsDisplayThemeFrame(e.Request.Uri)))
                    throw new InvalidDataException("Недоступный адрес ресурса темы.");
                var resource=await Task.Run(delegate{
                    string mime;
                    var library=DisplayLibrary(route.Id,route.Revision);
                    Stream data=route.File==null
                        ?library.OpenAsset(route.Id,route.Revision,route.Key,route.AssetRevision,out mime)
                        :library.OpenFile(route.Id,route.Revision,route.File,out mime);
                    return new DisplayResource{Data=data,Mime=mime};
                },softwareUpdateCancellation.Token);
                response=resource==null?null:resource.Data;
                if(closing||IsDisposed)return;
                if(response==null||String.IsNullOrEmpty(resource.Mime))throw new FileNotFoundException();
                string root=DisplayThemeUrl+route.Id+"/"+route.Revision+"/";
                string charset=resource.Mime.StartsWith("text/",StringComparison.Ordinal)?"; charset=utf-8":"";
                string headers="Content-Type: "+resource.Mime+charset+"\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff";
                if(resource.Mime=="text/html"){
                    headers+="\r\nContent-Security-Policy: sandbox allow-scripts; default-src 'none'; script-src 'unsafe-inline' "+root+"files/"+
                        "; style-src 'unsafe-inline' "+root+"files/; img-src data: blob: "+root+"; font-src data: blob: "+root+
                        "; connect-src 'none'; frame-src 'none'; worker-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";
                }else headers+="\r\nAccess-Control-Allow-Origin: null";
                e.Response=environment.CreateWebResourceResponse(response,200,"OK",headers);
                response=null;
            }catch(Exception){
                if(!closing&&!IsDisposed)e.Response=environment.CreateWebResourceResponse(new MemoryStream(),404,"Not Found","Content-Type: text/plain");
            }finally{
                if(response!=null)response.Dispose();
                try{deferral.Complete();}catch(ObjectDisposedException){}
            }
        }
    }
}
