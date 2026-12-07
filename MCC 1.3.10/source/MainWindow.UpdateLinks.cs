using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal static class FirmwareLibrary
    {
        internal sealed class Entry
        {
            internal string Name,Description,LocalPath,Hash;
            internal FirmwareUpdateOffer Remote;
        }

        internal sealed class Catalog
        {
            internal readonly List<Entry> Entries=new List<Entry>();
            internal string Message="";
        }

        internal static string Device(string target)
        {
            switch(target){
                case "kd":return "KD87A";
                case "kd-gam":return "KD87A GAM";
                case "kd-gms":return "KD87A GMS";
                case "gam":return "NumPad GAM";
                case "gms":return "NumPad GMS";
                default:return null;
            }
        }

        internal static bool IsKdTarget(string target){return target=="kd"||target=="kd-gam"||target=="kd-gms";}
        internal static string Extension(string target){return IsKdTarget(target)?".md":".nmd";}
        internal static NumPadModel NumModel(string target){return target=="gms"?NumPadModel.GMS:NumPadModel.GAM;}

        private static int MaximumBytes(string target)
        {
            return IsKdTarget(target)?KdFirmwareImage.HeaderBytes+KdFirmwareImage.CodeBytes+KdFirmwareImage.GraphicsBytes:NumFirmwareImage.ImageBytes;
        }

        private static string DirectoryPath(string library,string target)
        {
            string relative;
            switch(target){
                case "kd":relative="KD87A";break; // Existing unclassified files are read only.
                case "kd-gam":relative="KD87A/GAM";break;
                case "kd-gms":relative="KD87A/GMS";break;
                case "gam":relative="NumPad/GAM";break;
                case "gms":relative="NumPad/GMS";break;
                default:throw new ArgumentException("Неизвестная модель устройства.");
            }
            return SoftwareUpdates.FilePath(library,relative);
        }

        private static string ProgramDirectory
        {get{return Path.GetDirectoryName(typeof(FirmwareLibrary).Assembly.Location);}}

        private static string LibraryDirectory(string root)
        {return SoftwareUpdates.FilePath(root,"FIRMWARE");}

        internal static void PrepareWritableFirmwareFolders()
        {SoftwareUpdateInstaller.PrepareWritableFirmwareFolders();}

        internal static string BrowseDirectory(string target)
        {
            string library=LibraryDirectory(ProgramDirectory);
            string selected=DirectoryPath(library,target);
            if(Directory.Exists(selected))return selected;
            return Directory.Exists(library)?library:ProgramDirectory;
        }

        private static string SavedPath(string target,string name)
        {
            if(target=="kd")throw new InvalidDataException("Перед сохранением прошивки KD87A выберите GAM или GMS.");
            if(String.IsNullOrEmpty(name)||!String.Equals(Path.GetExtension(name),Extension(target),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Для прошивки "+Device(target)+" нужно расширение "+Extension(target)+".");
            return SoftwareUpdates.FilePath(DirectoryPath(LibraryDirectory(ProgramDirectory),target),name);
        }

        internal static Catalog Read(string target,bool includeRemote,CancellationToken token)
        {
            if(Device(target)==null)throw new ArgumentException("Неизвестная модель устройства.");
            var catalog=new Catalog();
            var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(includeRemote){
                if(target=="kd"){
                    catalog.Message="Для загрузки прошивки KD87A выберите GAM или GMS.";return catalog;
                }
                try{
                    foreach(var remote in FirmwareUpdateVersions.List(target,token)){
                        if(remote.CatalogTarget!=target||!CompatibleHash(target,remote.Hash))continue;
                        if(!known.Add(remote.FileName))continue;
                        catalog.Entries.Add(new Entry{Name=remote.FileName,Remote=remote,Hash=remote.Hash,Description=remote.Description});
                        if(remote.NotesUnavailable)
                            catalog.Message+=(catalog.Message.Length==0?"":" ")+"Не удалось прочитать описание "+remote.FileName+".";
                    }
                }catch(IOException error){catalog.Message=error.Message;}
                catch(InvalidDataException error){catalog.Message=error.Message;}
            }else{
                string current=LibraryDirectory(ProgramDirectory);
                string previous=LibraryDirectory(Program.DataRoot);
                AddSaved(catalog,known,DirectoryPath(current,target),target,token,false);
                AddLegacySaved(catalog,known,current,target,token);
                AddSaved(catalog,known,current,target,token,true);
                AddSaved(catalog,known,DirectoryPath(previous,target),target,token,false);
                AddLegacySaved(catalog,known,previous,target,token);
                AddSaved(catalog,known,previous,target,token,true);
                catalog.Entries.Sort((left,right)=>StringComparer.CurrentCultureIgnoreCase.Compare(left.Name,right.Name));
            }
            return catalog;
        }

        internal static Catalog ReadForSelection(string target,CancellationToken token)
        {
            if(Device(target)==null)throw new ArgumentException("Неизвестная модель устройства.");
            token.ThrowIfCancellationRequested();
            var catalog=new Catalog();
            var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // The public list is preferred. A network failure must not remove
            // the saved files or the separate local-PC picker.
            foreach(bool remote in new[]{true,false}){
                token.ThrowIfCancellationRequested();
                Catalog part;
                try{part=Read(target,remote,token);}
                catch(OperationCanceledException){throw;}
                catch(Exception error){
                    catalog.Message+=(catalog.Message.Length==0?"":" ")+error.Message;continue;
                }
                if(part.Message.Length!=0)
                    catalog.Message+=(catalog.Message.Length==0?"":" ")+part.Message;
                foreach(var entry in part.Entries){
                    // A matching saved copy does not hide the remote row.
                    // Different bytes with the same filename remain distinct.
                    string key=entry.Name+"\0"+entry.Hash;
                    if(known.Add(key))catalog.Entries.Add(entry);
                }
            }
            return catalog;
        }

        private static void AddLegacySaved(Catalog catalog,HashSet<string> known,string library,string target,CancellationToken token)
        {
            if(target=="gam"||target=="gms")
                AddSaved(catalog,known,SoftwareUpdates.FilePath(library,NumModel(target).ToString()),target,token,false);
            else if(target=="kd-gam"||target=="kd-gms")
                AddSaved(catalog,known,SoftwareUpdates.FilePath(library,"KD87A"),target,token,true);
        }

        private static bool IsCleanupHash(string hash)
        {return String.Equals(hash,KdFirmwarePlan.GamCleanupSha256,StringComparison.OrdinalIgnoreCase)||
            String.Equals(hash,KdFirmwarePlan.GmsCleanupSha256,StringComparison.OrdinalIgnoreCase);}

        private static string KdTargetModel(string target)
        {return target=="kd-gam"?"GAM":target=="kd-gms"?"GMS":"";}

        private static string KdFileModel(KdFirmwareImage image)
        {
            string legacy=FirmwareUpdateVersions.KdModelForHash(image.Sha256);
            return legacy.Length!=0?legacy:LegacyLcd.ReadOnlyHid.KdModelFromProduct(image.UsbProductName());
        }

        private static bool CompatibleHash(string target,string hash)
        {
            if(!IsKdTarget(target))return true;
            if(IsCleanupHash(hash))return false;
            string expected=KdTargetModel(target),actual=FirmwareUpdateVersions.KdModelForHash(hash);
            return expected.Length==0||actual.Length==0||expected==actual;
        }

        private static void AddSaved(Catalog catalog,HashSet<string> known,string directory,string target,CancellationToken token,bool shared)
        {
            if(Directory.Exists(directory)){
                foreach(string path in Directory.EnumerateFiles(directory,"*"+Extension(target))){
                    token.ThrowIfCancellationRequested();
                    var file=new FileInfo(path);
                    if(!String.Equals(file.Extension,Extension(target),StringComparison.OrdinalIgnoreCase)||
                        known.Contains(file.Name))continue;
                    string hash,description;
                    try{
                        if((file.Attributes&FileAttributes.ReparsePoint)!=0||file.Length>MaximumBytes(target))continue;
                        Selection image=Parse(target,file.Name,ReadLocal(target,path));
                        hash=image.Kd!=null?image.Kd.Sha256:image.Num.Sha256;
                        // Shared old KD folders have no trustworthy model label.
                        // Use the verified image identity for a model-specific list.
                        if(shared&&IsKdTarget(target)&&target!="kd"&&
                            KdFileModel(image.Kd)!=KdTargetModel(target))continue;
                        description=ReadPublication(target,hash).Description;
                    }
                    catch(InvalidDataException){continue;}
                    catch(IOException){continue;}
                    catch(UnauthorizedAccessException){continue;}
                    known.Add(file.Name);
                    catalog.Entries.Add(new Entry{Name=file.Name,LocalPath=file.FullName,Hash=hash,Description=description});
                }
            }
        }

        internal sealed class Selection
        {
            internal KdFirmwareImage Kd;
            internal NumFirmwareImage Num;
            internal PublishedInfo Publication;
            internal string Hash {get{return Kd==null?Num.Sha256:Kd.Sha256;}}
        }

        // Display metadata only. Model checks and firmware operations use the parsed image.
        internal sealed class PublishedInfo
        {
            internal string Description;
        }

        private static string PublicationPath(string target,string imageHash)
        {return SoftwareUpdates.FilePath(Program.DataRoot,"firmware-notes/"+target+"/"+imageHash+".txt");}

        private static PublishedInfo ReadPublication(string target,string imageHash)
        {
            var result=new PublishedInfo{Description=FirmwareUpdateVersions.Description(imageHash)};
            if(String.IsNullOrEmpty(Program.DataRoot))return result;
            try{
                string path=PublicationPath(target,imageHash);
                if(!File.Exists(path))return result;
                string text=LocalStorage.ReadSettingsText(path,FirmwareUpdateVersions.MaximumNoteBytes+128);
                int separator=text.IndexOf('\n');
                FirmwareUpdateVersions.VersionKey ignored;string version;
                if(separator>0&&FirmwareUpdateVersions.TryCatalogLabel(target,text.Substring(0,separator),out ignored,out version)){
                    result.Description=text.Substring(separator+1);
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}
            return result;
        }

        internal static Selection Select(string target,string local,bool import,CancellationToken token)
        {
            if(Device(target)==null)throw new ArgumentException("Неизвестная модель устройства.");
            token.ThrowIfCancellationRequested();
            string name=Path.GetFileName(local);
            if(!import)SoftwareUpdates.FilePath(Path.GetDirectoryName(local),name);
            byte[] bytes=ReadLocal(target,local);
            var selection=Parse(target,name,bytes);
            selection.Publication=ReadPublication(target,selection.Hash);
            if(import){
                string saveTarget=target;
                if(target=="kd"){
                    string model=KdFileModel(selection.Kd);
                    saveTarget=model=="GAM"?"kd-gam":model=="GMS"?"kd-gms":null;
                }
                // An unknown legacy/manual image can be selected in place.
                // It is never guessed into either model's library.
                if(saveTarget!=null){
                    string destination=SavedPath(saveTarget,name);
                    if(!String.Equals(Path.GetFullPath(local),destination,StringComparison.OrdinalIgnoreCase))
                        Save(destination,bytes,token);
                }
            }
            return selection;
        }

        private static Selection Parse(string target,string name,byte[] bytes)
        {
            var selection=new Selection();
            if(IsKdTarget(target)){
                selection.Kd=KdFirmwareImage.ParseFull(bytes,name);
                if(IsCleanupHash(selection.Kd.Sha256)||
                    (selection.Kd.StockBetaRevision==KdFirmwarePlan.CleanupRevision&&!selection.Kd.HasDisplayResources))
                    throw new InvalidDataException("Служебный образ используется только кнопкой «Полностью очистить».");
                string actual=KdFileModel(selection.Kd),expected=KdTargetModel(target);
                if(expected.Length!=0 && !String.IsNullOrEmpty(actual) && actual!=expected)
                    throw new InvalidDataException("Образ KD87A предназначен для другой модели. Выберите GAM или GMS в соответствии с образом.");
            }
            else selection.Num=NumFirmwareImage.Parse(bytes,name,NumModel(target));
            return selection;
        }

        internal static void Download(string target,FirmwareUpdateOffer offer,CancellationToken token)
        {DownloadForSelection(target,offer,token);}

        internal static Selection DownloadForSelection(string target,FirmwareUpdateOffer offer,CancellationToken token)
        {
            if(Device(target)==null||target=="kd"||offer==null||offer.CatalogTarget!=target)
                throw new InvalidDataException("Каталог скачиваемого образа не соответствует выбранной модели.");
            string destination=SavedPath(target,offer.FileName);
            byte[] bytes=FirmwareUpdateVersions.Download(offer,token);
            var selection=Parse(target,offer.FileName,bytes);
            selection.Publication=new PublishedInfo{Description=offer.Description};
            Save(destination,bytes,token);
            // A temporary failure to fetch a note must not replace a previously saved copy.
            if(!offer.NotesUnavailable&&!String.IsNullOrEmpty(Program.DataRoot)){
                try{
                    byte[] publication=Encoding.UTF8.GetBytes(offer.Version+"\n"+offer.Description);
                    SaveAtomically(PublicationPath(target,selection.Hash),publication,token);
                }catch(IOException){}catch(UnauthorizedAccessException){}catch(InvalidDataException){}
            }
            return selection;
        }

        private static byte[] ReadLocal(string target,string path)
        {
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var reader=new BinaryReader(stream)){
                if(stream.Length<=0||stream.Length>MaximumBytes(target))
                    throw new InvalidDataException("Недопустимый размер файла прошивки.");
                int length=(int)stream.Length;
                byte[] bytes=reader.ReadBytes(length);
                if(bytes.Length!=length||stream.ReadByte()!=-1)throw new InvalidDataException("Размер образа изменился при чтении.");
                return bytes;
            }
        }

        private static void Save(string destination,byte[] bytes,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            SoftwareUpdateInstaller.EnsureFirmwareDirectory();
            SaveAtomically(destination,bytes,token);
        }

        private static void SaveAtomically(string destination,byte[] bytes,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string directory=Path.GetDirectoryName(destination);
            Directory.CreateDirectory(directory);
            string temporary=SoftwareUpdates.FilePath(directory,".firmware-"+Guid.NewGuid().ToString("N")+".part");
            try{
                using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    file.Write(bytes,0,bytes.Length);
                    file.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                if(File.Exists(destination))File.Replace(temporary,destination,null,true);
                else File.Move(temporary,destination);
            }finally{
                try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }

    internal sealed partial class MainWindow
    {
        private bool firmwareDownloading;
        private FirmwareLibrary.PublishedInfo firmwareKdPublication,firmwareNumPublication;
        private string firmwareDownloadMessage="",firmwareCatalogTarget;
        private int firmwareCatalogRequest;
        private FirmwareLibrary.Catalog firmwareCatalog;
        private bool firmwareCatalogDownloadOnly;
        private FirmwareSelectionGuard firmwareCatalogGuard;

        private sealed class FirmwareSelectionGuard
        {
            internal string Target,KdPath;
            internal int Request;
            internal bool CatalogBound;
            internal ulong UsbRevision;
            internal uint KdConnection,NumConnection;
            internal NumPadModel NumModel;
            internal MedvedControl.EventProtocol.WindowsHidTransport Transport;
        }

        private FirmwareSelectionGuard CaptureFirmwareSelectionGuard(string target,int request,bool catalogBound)
        {
            string path=FirmwareLibrary.IsKdTarget(target)?FirmwareKdEndpoint():null;
            return new FirmwareSelectionGuard{Target=target,Request=request,CatalogBound=catalogBound,
                UsbRevision=firmwareUsbRevision,Transport=serviceTransport,KdPath=path,
                KdConnection=path==null||serviceTransport==null?0:serviceTransport.Controller.Connection(path),
                NumModel=NumRomWorker.SelectedModel,NumConnection=numRgbConnection};
        }

        private bool CurrentFirmwareSelection(FirmwareSelectionGuard guard)
        {
            if(guard==null||closing||softwareUpdateStopped||serviceSuspended||driverBusy||
                firmwareUsbRevision!=guard.UsbRevision||serviceTransport!=guard.Transport)return false;
            if(guard.CatalogBound&&(firmwareCatalogRequest!=guard.Request||firmwareCatalogTarget!=guard.Target||firmwareCatalogDownloadOnly))return false;
            if(!FirmwareLibrary.IsKdTarget(guard.Target))
                return NumRomWorker.SelectedModel==guard.NumModel&&numRgbConnection==guard.NumConnection&&
                    NumRomWorker.SelectedModel==FirmwareLibrary.NumModel(guard.Target);
            string path=FirmwareKdEndpoint();
            if(!String.Equals(path,guard.KdPath,StringComparison.OrdinalIgnoreCase)||
                (path!=null&&serviceTransport.Controller.Connection(path)!=guard.KdConnection))return false;
            var detected=kdDetection;
            if(guard.Target!="kd"&&detected!=null&&CurrentKdDetection(detected)&&!detected.Checking&&
                detected.Connection!=0&&detected.Source!=null&&serviceTransport!=null&&
                serviceTransport.Controller.Connection(detected.Source.Path)==detected.Connection){
                string known=detected.Model=="GAM"?"kd-gam":detected.Model=="GMS"?"kd-gms":null;
                if(known!=null&&known!=guard.Target)return false;
            }
            return true;
        }

        private void FirmwareSelectionMessage(string target,string message)
        {
            firmwareDownloadMessage=message;
            if(FirmwareLibrary.IsKdTarget(target))firmwareMessage=message;
            else firmwareNumMessage=message;
        }

        private void ApplyFirmwareSelection(string target,FirmwareLibrary.Selection selection)
        {
            if(FirmwareLibrary.IsKdTarget(target)){
                firmwareKd=selection.Kd;
                firmwareKdPublication=selection.Publication;
                FirmwareSelectionMessage(target,"Образ KD "+FirmwareUpdateVersions.KdPublishedVersion(firmwareKd)+" выбран. Для установки нажмите «Прошить».");
            }else{
                firmwareNum=selection.Num;firmwareNumProgress=0;
                firmwareNumPublication=selection.Publication;
                FirmwareSelectionMessage(target,"Файл "+firmwareNum.FileName+" выбран. Для установки нажмите «Прошить».");
            }
        }

        private static string FirmwareCatalogTarget(Dictionary<string,object> message)
        {
            object value;
            return message.TryGetValue("target",out value)?value as string:null;
        }

        private async Task ChooseFirmwareFromUi(Dictionary<string,object> message)
        {
            object raw;
            string target=FirmwareCatalogTarget(message);
            if(closing||FirmwareLibrary.Device(target)==null||!message.TryGetValue("request",out raw)||!(raw is int))return;
            int request=(int)raw;
            bool includeRemote=message.TryGetValue("includeRemote",out raw)&&raw is bool&&(bool)raw;
            firmwareCatalog=null;firmwareCatalogTarget=target;firmwareCatalogRequest=request;firmwareCatalogDownloadOnly=includeRemote;
            firmwareCatalogGuard=includeRemote?null:CaptureFirmwareSelectionGuard(target,request,true);
            var rows=new List<object>();
            string status="";
            try{
                if(Program.TestMode||Program.OfflineUi)status="Каталог недоступен в автономном режиме.";
                else{
                    CancellationToken token=softwareUpdateCancellation.Token;
                    var catalog=await Task.Run(()=>includeRemote?FirmwareLibrary.Read(target,true,token):FirmwareLibrary.ReadForSelection(target,token),token);
                    if(firmwareCatalogTarget!=target||firmwareCatalogRequest!=request||firmwareCatalogDownloadOnly!=includeRemote)return;
                    firmwareCatalog=catalog;
                    status=catalog.Message;
                    foreach(var entry in catalog.Entries)
                        rows.Add(new{name=entry.Name,description=entry.Description,remote=entry.Remote!=null});
                }
            }catch(OperationCanceledException){return;}
            catch(Exception error){status=error.Message;}
            // Eight complete notes, even after JSON escaping, fit the existing bridge limit.
            const int batchSize=8;
            try{
                for(int start=0;start<Math.Max(1,rows.Count);start+=batchSize){
                    if(closing||softwareUpdateStopped||web==null||web.CoreWebView2==null||
                        firmwareCatalogRequest!=request||firmwareCatalogTarget!=target)return;
                    var files=rows.GetRange(start,Math.Min(batchSize,rows.Count-start));
                    string json=Program.Json.Serialize(new{target,request,start,files,message=status});
                    string shown=await web.ExecuteScriptAsync("window.__nativeFirmwareCatalog&&window.__nativeFirmwareCatalog("+json+")");
                    if(shown!="true")return;
                }
            }
            catch(InvalidOperationException){}
            catch(System.Runtime.InteropServices.COMException){}
        }

        private bool FirmwareSelectionUnavailable
        {
            get{return closing||softwareUpdateStopped||Program.TestMode||Program.OfflineUi||serviceSuspended||driverBusy||FirmwareBusy||firmwareDownloading;}
        }

        private async Task SelectCatalogFirmwareFromUi(Dictionary<string,object> message)
        {
            object raw;
            string target=FirmwareCatalogTarget(message);
            if(firmwareCatalog==null||target!=firmwareCatalogTarget||
                !message.TryGetValue("request",out raw)||!(raw is int)||(int)raw!=firmwareCatalogRequest||
                !message.TryGetValue("index",out raw)||!(raw is int))return;
            int index=(int)raw;
            if(index<0||index>=firmwareCatalog.Entries.Count)return;
            var entry=firmwareCatalog.Entries[index];
            var guard=firmwareCatalogGuard;
            if(entry.Remote!=null){
                if(firmwareCatalogDownloadOnly&&!closing&&!softwareUpdateStopped&&!Program.TestMode&&!Program.OfflineUi&&!firmwareDownloading)
                    await DownloadFirmware(target,entry.Remote);
                else if(!firmwareCatalogDownloadOnly&&!FirmwareSelectionUnavailable){
                    if(!CurrentFirmwareSelection(guard)){
                        FirmwareSelectionMessage(target,"Подключение или модель изменились. Откройте «Выбрать образ» повторно.");await PublishFirmware();return;
                    }
                    await DownloadAndSelectFirmware(target,entry.Remote,guard);
                }
            }else if(!firmwareCatalogDownloadOnly&&!FirmwareSelectionUnavailable){
                if(!CurrentFirmwareSelection(guard)){
                    FirmwareSelectionMessage(target,"Подключение или модель изменились. Откройте «Выбрать образ» повторно.");await PublishFirmware();return;
                }
                await SelectFirmwareFile(target,entry.LocalPath,guard);
            }
        }

        private async Task ChooseLocalFirmwareFromUi(Dictionary<string,object> message)
        {
            string target=FirmwareCatalogTarget(message);
            if(FirmwareSelectionUnavailable||FirmwareLibrary.Device(target)==null)return;
            await SelectFirmwareFile(target,null);
        }

        private async Task DownloadFirmware(string target,FirmwareUpdateOffer offer)
        {
            firmwareDownloading=true;
            firmwareDownloadMessage="Скачивание "+offer.FileName+"…";
            PublishSoftwareUpdates(false);
            var token=softwareUpdateCancellation.Token;
            try{
                await Task.Run(()=>FirmwareLibrary.Download(target,offer,token),token);
                firmwareDownloadMessage=offer.FileName+" сохранён для "+FirmwareLibrary.Device(target)+". Откройте «Выбрать образ».";
            }catch(OperationCanceledException error){firmwareDownloadMessage=token.IsCancellationRequested?"":error.Message;}
            catch(Exception error){
                LogWindowError("Скачивание "+offer.FileName,error);
                firmwareDownloadMessage="Не удалось скачать "+offer.FileName+". "+error.Message;
            }finally{firmwareDownloading=false;}
            if(!closing&&!softwareUpdateStopped){
                PublishSoftwareUpdates(false);
                ConsiderSoftwareUpdateInstall();
            }
        }

        private async Task DownloadAndSelectFirmware(string target,FirmwareUpdateOffer offer,FirmwareSelectionGuard guard)
        {
            bool kd=FirmwareLibrary.IsKdTarget(target);
            firmwareDownloading=true;
            if(kd)firmwareSelecting=true;else firmwareNumSelecting=true;
            FirmwareSelectionMessage(target,"Скачивание и проверка "+offer.FileName+"…");
            var token=softwareUpdateCancellation.Token;
            try{
                PublishSoftwareUpdates(false);await PublishFirmware();
                var selection=await Task.Run(()=>FirmwareLibrary.DownloadForSelection(target,offer,token),token);
                token.ThrowIfCancellationRequested();
                if(!CurrentFirmwareSelection(guard))
                    FirmwareSelectionMessage(target,offer.FileName+" сохранён для "+FirmwareLibrary.Device(target)+". Подключение или модель изменились; выберите образ повторно.");
                else ApplyFirmwareSelection(target,selection);
            }catch(OperationCanceledException error){
                if(!closing)FirmwareSelectionMessage(target,token.IsCancellationRequested?"Выбор образа остановлен.":error.Message);
            }catch(Exception error){
                LogWindowError("Скачивание и выбор "+offer.FileName,error);
                FirmwareSelectionMessage(target,"Не удалось выбрать образ "+FirmwareLibrary.Device(target)+". "+error.Message);
            }finally{
                if(kd)firmwareSelecting=false;else firmwareNumSelecting=false;
                firmwareDownloading=false;
            }
            if(closing||softwareUpdateStopped)return;
            PublishSoftwareUpdates(false);
            PublishService();
            await PublishFirmware();
            ConsiderSoftwareUpdateInstall();
        }

        private async Task SelectFirmwareFile(string target,string local,FirmwareSelectionGuard guard=null)
        {
            string device=FirmwareLibrary.Device(target);
            bool pickLocal=local==null;
            bool kd=FirmwareLibrary.IsKdTarget(target);
            if(guard==null)guard=CaptureFirmwareSelectionGuard(target,0,false);
            firmwareDownloading=true;
            if(kd)firmwareSelecting=true;else firmwareNumSelecting=true;
            firmwareDownloadMessage="";
            var token=softwareUpdateCancellation.Token;
            try{
                if(pickLocal){
                    await Task.Yield();
                    if(closing||IsDisposed)return;
                    using(var dialog=new OpenFileDialog()){
                        string pattern="*"+FirmwareLibrary.Extension(target);
                        dialog.Title="Выбрать образ прошивки "+device;
                        dialog.Filter="Образ MEDVED "+device+" ("+pattern+")|"+pattern;
                        dialog.CheckFileExists=true;
                        dialog.Multiselect=false;
                        dialog.RestoreDirectory=true;
                        dialog.InitialDirectory=FirmwareLibrary.BrowseDirectory(target);
                        if(dialog.ShowDialog(this)==DialogResult.OK)local=dialog.FileName;
                    }
                }
                token.ThrowIfCancellationRequested();
                if(!closing&&local!=null){
                    firmwareDownloadMessage="Проверка образа "+device+"…";
                    if(kd)firmwareMessage=firmwareDownloadMessage;
                    else if(NumRomWorker.SelectedModel==FirmwareLibrary.NumModel(target))firmwareNumMessage=firmwareDownloadMessage;
                    PublishSoftwareUpdates(false);
                    await PublishFirmware();
                    var selection=await Task.Run(()=>FirmwareLibrary.Select(target,local,pickLocal,token),token);
                    if(closing)return;
                    if(CurrentFirmwareSelection(guard))ApplyFirmwareSelection(target,selection);
                    else FirmwareSelectionMessage(target,"Файл "+Path.GetFileName(local)+" проверен. Подключение или модель изменились; выберите образ повторно.");
                }
            }catch(OperationCanceledException error){
                firmwareDownloadMessage=token.IsCancellationRequested?"":error.Message;
                if(kd)firmwareMessage=firmwareDownloadMessage;
                else if(NumRomWorker.SelectedModel==FirmwareLibrary.NumModel(target))firmwareNumMessage=firmwareDownloadMessage;
            }
            catch(Exception error){
                LogWindowError("Выбор образа "+device,error);
                firmwareDownloadMessage="Не удалось выбрать образ "+device+". "+error.Message;
                if(kd)firmwareMessage=firmwareDownloadMessage;
                else if(NumRomWorker.SelectedModel==FirmwareLibrary.NumModel(target))firmwareNumMessage=firmwareDownloadMessage;
            }finally{
                if(kd)firmwareSelecting=false;else firmwareNumSelecting=false;
                firmwareDownloading=false;
            }
            if(closing||softwareUpdateStopped)return;
            PublishSoftwareUpdates(false);
            PublishService();
            await PublishFirmware();
            ConsiderSoftwareUpdateInstall();
        }
    }
}
