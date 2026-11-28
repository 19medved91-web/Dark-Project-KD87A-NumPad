using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MedvedControl
{
    internal sealed partial class SoftwareUpdatePlan
    {
        public string SourceExecutable {get;set;}
        public string SourceDataRoot {get;set;}
        public string ManifestHash {get;set;}
        public string OriginSid {get;set;}
        public string WorkRoot {get;set;}
        public string HelperExecutable {get;set;}
        public string SourceSha256 {get;set;}
        public string Nonce {get;set;}
        public string ContextPath {get;set;}
        public int ParentPid {get;set;}
        public long ParentStartUtcTicks {get;set;}
        public bool StartInTray {get;set;}
        internal int HelperPid;
        internal long HelperStartUtcTicks;
    }

    // Early entry in the trusted CURRENT executable, before LocalStorage/WebView.
    // A check never calls this class. Start is an explicit per-update action;
    // Arm is the final successful save/drain receipt, not permission to close.
    internal static partial class SoftwareUpdateInstaller
    {
        internal const string Argument="--apply-software-update";
        private const string AppMutex=Program.InstanceMutex;
        private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        private static readonly object StartGate=new object();
        private static bool started;
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false);

        internal static Process Start(SoftwareUpdatePlan plan,bool startInTray)
        {
            lock(StartGate){
                if(started)throw new IOException("Помощник обновления уже запущен.");
                if(Program.TestMode||Program.OfflineUi)throw new IOException("Установка обновления недоступна в этом режиме.");
                if(plan==null)throw new ArgumentNullException("plan");
                SoftwareUpdates.ValidateManifest(plan.Manifest);
                if(SoftwareUpdates.ParseVersion(plan.Manifest.version)<=SoftwareUpdates.CurrentVersion)
                    throw new IOException("Эта версия программы уже установлена.");
                string source=Canonical(Assembly.GetExecutingAssembly().Location);
                string sourceDirectory=Path.GetDirectoryName(source);
                string data=Canonical(Path.Combine(sourceDirectory,"Data"));
                if(!Same(data,Program.DataRoot))throw new IOException("Папка данных программы не совпала.");
                string staging=Path.Combine(data,"Updates","Staging");
                string stage=Canonical(plan.StageRoot);
                if(!Same(Path.GetDirectoryName(stage),staging)||!NonceName(Path.GetFileName(stage)))
                    throw new IOException("Неверная папка загруженного обновления.");
                RequirePlainPath(stage);RequirePlainPath(source);RequirePlainPath(data);
                SoftwareUpdates.VerifyPayload(stage,plan.Manifest,CancellationToken.None);
                string nonce=Guid.NewGuid().ToString("N");
                string work=Canonical(Path.Combine(data,"Updates","work"+nonce));
                RequireAbsent(work);Directory.CreateDirectory(work);RequirePlainPath(work);
                plan.StageRoot=stage;plan.SourceExecutable=source;plan.SourceDataRoot=data;
                using(var identity=WindowsIdentity.GetCurrent())plan.OriginSid=identity.User.Value;
                plan.WorkRoot=work;plan.Nonce=nonce;plan.ContextPath=Path.Combine(work,"plan.json");
                plan.HelperExecutable=Path.Combine(work,"MEDVED_UPDATE_HELPER.exe");
                plan.SourceSha256=SoftwareUpdates.HashFile(source);plan.StartInTray=startInTray;
                using(Process parent=Process.GetCurrentProcess()){
                    plan.ParentPid=parent.Id;plan.ParentStartUtcTicks=parent.StartTime.ToUniversalTime().Ticks;
                }
                File.Copy(source,plan.HelperExecutable,false);
                if(!String.Equals(SoftwareUpdates.HashFile(plan.HelperExecutable),plan.SourceSha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Не удалось подготовить помощник обновления.");
                WriteNew(plan.ContextPath,Serializer().Serialize(plan));
                string temporary=Path.Combine(work,"Temp");Directory.CreateDirectory(temporary);
                var info=new ProcessStartInfo(plan.HelperExecutable,Argument+" "+Quote(plan.ContextPath)){
                    UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=work};
                info.EnvironmentVariables["TEMP"]=temporary;info.EnvironmentVariables["TMP"]=temporary;
                Process helper=Process.Start(info);
                if(helper==null)throw new IOException("Не удалось запустить помощник обновления.");
                // The caller may dispose its Process handle; Arm reopens this identity.
                plan.HelperPid=helper.Id;plan.HelperStartUtcTicks=helper.StartTime.ToUniversalTime().Ticks;
                started=true;return helper;
            }
        }

        internal static void Arm(SoftwareUpdatePlan plan)
        {
            if(plan==null)throw new IOException("Нет подготовленного обновления.");
            ValidateContext(plan,plan.ContextPath,false);
            using(Process parent=Process.GetCurrentProcess()){
                if(parent.Id!=plan.ParentPid||parent.StartTime.ToUniversalTime().Ticks!=plan.ParentStartUtcTicks)
                    throw new IOException("Сеанс установки изменился.");
            }
            try{
                using(Process helper=Process.GetProcessById(plan.HelperPid)){
                    if(helper.StartTime.ToUniversalTime().Ticks!=plan.HelperStartUtcTicks||helper.HasExited)
                        throw new IOException("Помощник обновления уже завершён. Запустите установку заново.");
                }
            }catch(ArgumentException){throw new IOException("Помощник обновления уже завершён. Запустите установку заново.");}
            SoftwareUpdatePlan saved=ReadPlan(plan.ContextPath);
            if(!String.Equals(Serializer().Serialize(saved),Serializer().Serialize(plan),StringComparison.Ordinal))
                throw new IOException("Подготовленный план установки изменился.");
            string ready=Path.Combine(plan.WorkRoot,"ready");
            if(File.Exists(ready)){
                RequirePlainPath(ready);
                if(File.ReadAllText(ready,Utf8)==plan.Nonce)return;
                throw new IOException("Подтверждение установки повреждено.");
            }
            WriteNew(ready,plan.Nonce);
        }

        private static bool NeedsInstallationPermission(string folder)
        {
            RequirePlainPath(folder);
            string probe=Path.Combine(folder,".medved-update-"+Guid.NewGuid().ToString("N"));
            try{
                using(new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)){}
                return false;
            }catch(UnauthorizedAccessException){return true;}
        }

        internal static int Run(string planPath)
        {
            SoftwareUpdatePlan plan=null;
            Mutex mutex=null;
            bool ownsMutex=false,installed=false;
            try{
                plan=ReadPlan(planPath);ValidateContext(plan,planPath,true);
                if(!WaitForParent(plan))throw new IOException("Программа не закрылась за отведённое время. Установка отменена.");
                string ready=Path.Combine(plan.WorkRoot,"ready");RequirePlainPath(ready);
                if(!File.Exists(ready)||new FileInfo(ready).Length!=32||File.ReadAllText(ready,Utf8)!=plan.Nonce){
                    Record(plan,"not-armed",null);return 0;
                }
                mutex=new Mutex(false,AppMutex);
                try{ownsMutex=mutex.WaitOne(10000);}catch(AbandonedMutexException){ownsMutex=true;}
                if(!ownsMutex)throw new IOException("Другая копия программы работает. Установка отменена.");
                if(!String.Equals(SoftwareUpdates.HashFile(plan.SourceExecutable),plan.SourceSha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Исходная программа изменилась. Установка отменена.");

                string folder=Path.GetDirectoryName(plan.SourceExecutable);
                string executable=SoftwareUpdates.FilePath(folder,plan.Manifest.executable);
                List<string> desktopShortcuts=null;
                string shortcutError=null;
                try{desktopShortcuts=FindDesktopShortcuts(plan.SourceExecutable,executable);}
                catch(Exception ex){shortcutError=ex.Message;}
                if(NeedsInstallationPermission(folder))InstallWithPermission(plan);
                else InstallFiles(plan,folder,plan.WorkRoot,null);
                installed=true;
                try{MoveStartup(plan.SourceExecutable,executable);}catch(Exception ex){shortcutError=ex.Message;}
                try{MoveDesktopShortcuts(desktopShortcuts,plan.SourceExecutable,executable);}catch(Exception ex){shortcutError=ex.Message;}
                Record(plan,"installed",shortcutError);
                mutex.ReleaseMutex();ownsMutex=false;
                Launch(executable,plan.StartInTray);
                TryDeleteStage(plan);
                if(shortcutError!=null)
                    MessageBox.Show("Обновление установлено. Windows не сохранила путь запуска: "+shortcutError,
                        "Медведь — обновление",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                return 0;
            }catch(Exception ex){
                if(plan!=null)Record(plan,installed?"installed":"failed",ex.Message);
                if(ownsMutex){
                    mutex.ReleaseMutex();ownsMutex=false;
                    if(!installed&&File.Exists(plan.SourceExecutable)){
                        try{Launch(plan.SourceExecutable,plan.StartInTray);}
                        catch(Exception failure){Record(plan,"failed-restart",ex.Message+" "+failure.Message);}
                    }
                }
                MessageBox.Show((installed?"Файлы обновлены, но программа не запустилась.":"Не удалось установить обновление.")+
                    "\n\n"+ex.Message,"Медведь — обновление",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }finally{
                if(ownsMutex)mutex.ReleaseMutex();
                if(mutex!=null)mutex.Dispose();
            }
        }

        private sealed class FileChange
        {
            internal readonly string Live,Prepared,Backup;
            internal bool OldMoved,NewMoved;
            internal FileChange(string live,string prepared,string backup){Live=live;Prepared=prepared;Backup=backup;}
        }

        private static void InstallFiles(SoftwareUpdatePlan plan,string folder,string work,DirectorySecurity candidatePermissions)
        {
            SoftwareUpdates.VerifyPayload(plan.StageRoot,plan.Manifest,CancellationToken.None);
            string prepared=Path.Combine(work,"Candidate");
            string backup=Path.Combine(work,"Previous");
            RequireAbsent(prepared);RequireAbsent(backup);
            if(candidatePermissions==null)Directory.CreateDirectory(prepared);
            else Directory.CreateDirectory(prepared,candidatePermissions);
            Directory.CreateDirectory(backup);
            var changes=new List<FileChange>();
            bool keepBackup=false;
            try{
                foreach(SoftwareUpdateFile file in plan.Manifest.files){
                    string input=SoftwareUpdates.FilePath(plan.StageRoot,file.path);
                    string output=SoftwareUpdates.FilePath(prepared,file.path);
                    Directory.CreateDirectory(Path.GetDirectoryName(output));
                    CopyNew(input,output);
                }
                WriteNew(Path.Combine(prepared,"update.json"),Serializer().Serialize(plan.Manifest));
                SoftwareUpdates.VerifyPayload(prepared,plan.Manifest,CancellationToken.None);

                // Resources belongs to the package. Moving the whole directory removes
                // obsolete resources together, while Data and other folders stay in place.
                string[] packageEntries={"Resources","WEBVIEW2_LICENSE.txt","update.json",plan.Manifest.executable};
                foreach(string entry in packageEntries)
                    ReplaceEntry(changes,folder,prepared,backup,entry);
                SoftwareUpdates.VerifyPayload(folder,plan.Manifest,CancellationToken.None);
                string old=Path.GetFileName(plan.SourceExecutable);
                if(!String.Equals(old,plan.Manifest.executable,StringComparison.OrdinalIgnoreCase))
                    ReplaceEntry(changes,folder,prepared,backup,old);
                foreach(string stale in OlderApplicationExecutables(folder,plan.Manifest.version))
                    ReplaceEntry(changes,folder,prepared,backup,stale);
            }catch(Exception failure){
                Exception restoreError=null;
                for(int i=changes.Count-1;i>=0;i--){
                    FileChange change=changes[i];
                    try{
                        if(change.NewMoved)MoveEntry(change.Live,change.Prepared);
                        if(change.OldMoved)MoveEntry(change.Backup,change.Live);
                    }catch(Exception ex){if(restoreError==null)restoreError=ex;}
                }
                if(restoreError!=null){
                    keepBackup=true;
                    throw new IOException("Не удалось вернуть некоторые файлы программы. Резервная копия: "+backup+
                        ". Причина: "+restoreError.Message,failure);
                }
                throw;
            }finally{
                TryDeleteUpdateFolder(prepared);
                if(!keepBackup)TryDeleteUpdateFolder(backup);
            }
        }

        private static IEnumerable<string> OlderApplicationExecutables(string folder,string incomingVersion)
        {
            Version incoming=SoftwareUpdates.ParseVersion(incomingVersion);
            const string prefix="MEDVED_CONTROL_CENTER_";
            foreach(string file in Directory.GetFiles(folder,prefix+"*.exe",SearchOption.TopDirectoryOnly)){
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)continue;
                string stem=Path.GetFileNameWithoutExtension(file);
                Version version;
                if(!stem.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
                    !Version.TryParse(stem.Substring(prefix.Length),out version)||version.Revision!=-1||
                    version.Build<0||version>=incoming)continue;
                AssemblyName assembly;
                try{assembly=AssemblyName.GetAssemblyName(file);}
                catch(BadImageFormatException){continue;}
                catch(FileLoadException){continue;}
                if(String.Equals(assembly.Name,stem,StringComparison.OrdinalIgnoreCase)&&
                    assembly.Version==new Version(version.Major,version.Minor,version.Build,0))
                    yield return Path.GetFileName(file);
            }
        }

        private static void ReplaceEntry(List<FileChange> changes,string folder,string prepared,string backup,string name)
        {
            var change=new FileChange(Path.Combine(folder,name),Path.Combine(prepared,name),Path.Combine(backup,name));
            RequirePlainPath(change.Live);
            changes.Add(change);
            if(File.Exists(change.Live)||Directory.Exists(change.Live)){
                MoveEntry(change.Live,change.Backup);change.OldMoved=true;
            }
            if(File.Exists(change.Prepared)||Directory.Exists(change.Prepared)){
                MoveEntry(change.Prepared,change.Live);change.NewMoved=true;
            }
        }

        private static void MoveEntry(string source,string target)
        {
            if(Directory.Exists(source))Directory.Move(source,target);
            else File.Move(source,target);
        }

        private static void TryDeleteUpdateFolder(string folder)
        {
            try{if(Directory.Exists(folder))DeletePlainTree(folder);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        private static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=2*1024*1024};}
        private static SoftwareUpdatePlan ReadPlan(string path)
        {
            string full=Canonical(path);RequirePlainPath(full);
            if(!File.Exists(full)||new FileInfo(full).Length>2*1024*1024)throw new IOException("Нет плана установки.");
            SoftwareUpdatePlan plan=Serializer().Deserialize<SoftwareUpdatePlan>(File.ReadAllText(full,Utf8));
            if(plan==null)throw new IOException("Повреждён план установки.");return plan;
        }
        private static void ValidateContext(SoftwareUpdatePlan plan,string path,bool helper,string protectedExecutable=null)
        {
            SoftwareUpdates.ValidateManifest(plan.Manifest);
            if(SoftwareUpdates.ParseVersion(plan.Manifest.version)<=SoftwareUpdates.CurrentVersion||!NonceName(plan.Nonce)||plan.ParentPid<=0||plan.ParentStartUtcTicks<=0)
                throw new IOException("Неверный сеанс установки.");
            string source=Canonical(plan.SourceExecutable),data=Canonical(Path.Combine(Path.GetDirectoryName(source),"Data"));
            string work=Canonical(Path.Combine(data,"Updates","work"+plan.Nonce));
            string root=Path.GetDirectoryName(source);
            if(!Same(plan.SourceDataRoot,data)||!Same(plan.WorkRoot,work)||!Same(plan.ContextPath,Path.Combine(work,"plan.json"))||
                !Same(path,plan.ContextPath)||!Same(plan.HelperExecutable,Path.Combine(work,"MEDVED_UPDATE_HELPER.exe"))||
                !Same(Path.GetDirectoryName(Canonical(plan.StageRoot)),Path.Combine(data,"Updates","Staging"))||!NonceName(Path.GetFileName(plan.StageRoot)))
                throw new IOException("Пути установки изменились.");
            RequirePlainPath(source);RequirePlainPath(work);RequirePlainPath(plan.StageRoot);RequirePlainPath(root);
            string current=Canonical(Assembly.GetExecutingAssembly().Location);
            if(!Same(current,protectedExecutable??(helper?plan.HelperExecutable:source))||String.IsNullOrEmpty(plan.SourceSha256)||plan.SourceSha256.Length!=64||
                !String.Equals(SoftwareUpdates.HashFile(current),plan.SourceSha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Не подтверждён исходный помощник установки.");
        }
        private static bool WaitForParent(SoftwareUpdatePlan plan)
        {
            try{
                using(Process parent=Process.GetProcessById(plan.ParentPid)){
                    // Hold the process object before checking identity, so PID reuse
                    // cannot redirect this wait to an unrelated later process.
                    IntPtr handle=parent.Handle;
                    if(handle==IntPtr.Zero)throw new IOException("Не удалось дождаться закрытия программы.");
                    if(parent.StartTime.ToUniversalTime().Ticks!=plan.ParentStartUtcTicks)return true;
                    return parent.WaitForExit(120000);
                }
            }catch(ArgumentException){return true;}
            catch(InvalidOperationException){return true;}
        }
        private static void CopyNew(string input,string output)
        {
            RequirePlainPath(input);RequirePlainPath(output);
            using(var source=new FileStream(input,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var target=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                long length=source.Length;source.CopyTo(target,65536);target.Flush(true);
                if(target.Length!=length||source.Length!=length)throw new IOException("Файл изменился во время переноса.");
            }
        }
        private static bool MoveStartup(string previous,string next)
        {
            using(RegistryKey run=Registry.CurrentUser.OpenSubKey(RunKey,true)){
                if(run==null)return false;
                object current=run.GetValue(WindowsStartup.RunName,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(!WindowsStartup.Matches(current,previous))return false;
                run.SetValue(WindowsStartup.RunName,WindowsStartup.Command(next),RegistryValueKind.String);return true;
            }
            // StartupApproved is deliberately neither read nor reset by installation.
        }
        private static List<string> FindDesktopShortcuts(string previous,string next)
        {
            var paths=new List<string>();
            string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if(String.IsNullOrEmpty(desktop)||!Directory.Exists(desktop))return paths;
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            try{
                foreach(string path in Directory.EnumerateFiles(desktop,"*.lnk")){
                    if(!String.Equals(Path.GetExtension(path),".lnk",StringComparison.OrdinalIgnoreCase))continue;
                    try{
                        dynamic shortcut=shell.CreateShortcut(path);
                        try{if(PointsToPreviousVersion((string)shortcut.TargetPath,previous,next))paths.Add(path);}
                        finally{Marshal.FinalReleaseComObject((object)shortcut);}
                    }catch(COMException){}
                    catch(ArgumentException){}
                }
            }finally{Marshal.FinalReleaseComObject((object)shell);}
            return paths;
        }
        private static void MoveDesktopShortcuts(List<string> paths,string previous,string next)
        {
            if(paths==null||paths.Count==0)return;
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            Exception firstError=null;
            try{
                foreach(string path in paths){
                    if(!File.Exists(path))continue;
                    try{
                        dynamic shortcut=shell.CreateShortcut(path);
                        try{
                            string target=shortcut.TargetPath;
                            if(!PointsToPreviousVersion(target,previous,next))continue;
                            string icon=shortcut.IconLocation;
                            int index=String.IsNullOrEmpty(icon)?-1:icon.LastIndexOf(',');
                            if(index>0&&String.Equals(icon.Substring(0,index).Trim().Trim('"'),target,StringComparison.OrdinalIgnoreCase))
                                shortcut.IconLocation=next+icon.Substring(index);
                            shortcut.TargetPath=next;
                            string workingDirectory=shortcut.WorkingDirectory;
                            if(String.IsNullOrEmpty(workingDirectory)||String.Equals(workingDirectory,Path.GetDirectoryName(target),StringComparison.OrdinalIgnoreCase))
                                shortcut.WorkingDirectory=Path.GetDirectoryName(next);
                            shortcut.Save();
                        }finally{Marshal.FinalReleaseComObject((object)shortcut);}
                    }catch(COMException ex){if(firstError==null)firstError=ex;}
                    catch(UnauthorizedAccessException ex){if(firstError==null)firstError=ex;}
                    catch(ArgumentException ex){if(firstError==null)firstError=ex;}
                }
            }finally{Marshal.FinalReleaseComObject((object)shell);}
            if(firstError!=null)throw new IOException("Не удалось обновить один из ярлыков Центра управления.",firstError);
        }
        internal static void RepairDesktopShortcutsAfterUpdate()
        {
            string executable=Canonical(Assembly.GetExecutingAssembly().Location);
            MoveDesktopShortcuts(FindDesktopShortcuts(null,executable),null,executable);
        }
        private static bool PointsToPreviousVersion(string target,string previous,string next)
        {
            if(String.IsNullOrEmpty(target)||!Path.IsPathRooted(target)||
                !String.Equals(Path.GetDirectoryName(target),Path.GetDirectoryName(next),StringComparison.OrdinalIgnoreCase))
                return false;
            if(String.Equals(target,previous,StringComparison.OrdinalIgnoreCase))return true;
            const string prefix="MEDVED_CONTROL_CENTER_";
            string old=Path.GetFileNameWithoutExtension(target);
            string current=Path.GetFileNameWithoutExtension(next);
            Version version;
            return String.Equals(Path.GetExtension(target),".exe",StringComparison.OrdinalIgnoreCase)&&
                old.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&
                Version.TryParse(old.Substring(prefix.Length),out version)&&version.Revision==-1&&version.Build>=0&&
                version<SoftwareUpdates.ParseVersion(current.Substring(prefix.Length));
        }
        private static void Launch(string executable,bool tray)
        {
            var info=new ProcessStartInfo(executable,tray?"--startup":""){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)};
            using(Process process=Process.Start(info))if(process==null)throw new IOException("Не удалось запустить программу.");
        }
        private static void Record(SoftwareUpdatePlan plan,string status,string error)
        {
            try{
                RequirePlainPath(plan.WorkRoot);
                string json=Serializer().Serialize(new{status,error,version=plan.Manifest.version,destination=Path.GetDirectoryName(plan.SourceExecutable),utc=DateTime.UtcNow.ToString("o")});
                File.WriteAllText(Path.Combine(plan.WorkRoot,"result.json"),json,Utf8);
            }catch(Exception){}
        }
        private static void DeletePlainTree(string directory)
        {
            int entries=0;DeletePlainTree(directory,0,ref entries);
        }
        private static void DeletePlainTree(string directory,int depth,ref int entries)
        {
            if(depth>96)throw new IOException("Слишком глубокая временная папка обновления.");
            RequirePlainPath(directory);
            foreach(string item in Directory.GetFileSystemEntries(directory)){
                if(++entries>250000)throw new IOException("Слишком большая временная папка обновления.");
                RequirePlainPath(item);if(Directory.Exists(item))DeletePlainTree(item,depth+1,ref entries);else File.Delete(item);
            }
            Directory.Delete(directory,false);
        }
        private static void TryDeleteStage(SoftwareUpdatePlan plan)
        {
            try{
                string stage=Canonical(plan.StageRoot);
                if(!NonceName(Path.GetFileName(stage))||!Same(Path.GetDirectoryName(stage),Path.Combine(plan.SourceDataRoot,"Updates","Staging")))return;
                RequirePlainPath(stage);DeletePlainTree(stage);
            }catch(Exception){}
        }
        private static void WriteNew(string path,string text)
        {
            RequirePlainPath(path);
            using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                byte[] bytes=Utf8.GetBytes(text);stream.Write(bytes,0,bytes.Length);stream.Flush(true);
            }
        }
        private static string Canonical(string path)
        {
            if(String.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path))throw new IOException("Нужен полный путь установки.");
            string full=Path.GetFullPath(path),root=Path.GetPathRoot(full);
            return String.Equals(full,root,StringComparison.OrdinalIgnoreCase)?root:full.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        }
        private static bool Same(string a,string b){return String.Equals(Canonical(a),Canonical(b),StringComparison.OrdinalIgnoreCase);}
        private static bool NonceName(string value)
        {
            if(value==null||value.Length!=32)return false;
            foreach(char c in value)if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')))return false;return true;
        }
        private static void RequirePlainPath(string path)
        {
            string current=Canonical(path);
            while(current!=null){
                if((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Установка не поддерживает перенаправленные папки.");
                current=Path.GetDirectoryName(current);
            }
        }
        private static void RequireAbsent(string path)
        {
            RequirePlainPath(path);if(File.Exists(path)||Directory.Exists(path))throw new IOException("Папка новой версии уже существует: "+path);
        }
        private static string Quote(string value)
        {
            if(value.IndexOfAny(new[]{'"','\r','\n','\0'})>=0)throw new IOException("Неверный путь помощника.");return "\""+value+"\"";
        }
    }
}
