using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace MedvedControl
{
    internal static partial class SoftwareUpdateInstaller
    {
        internal const string InstallReleaseArgument = "--install-this-release";

        internal static int? OfferReleaseInstallation()
        {
            string source = Canonical(Assembly.GetExecutingAssembly().Location);
            string package = Path.GetDirectoryName(source);
            if (!File.Exists(Path.Combine(package, "update.json")))
                return null;

            string previous = InstalledExecutableFromShortcut();
#if SERVER_UPDATE
            bool resume = !String.IsNullOrEmpty(previous) && !Same(package, Path.GetDirectoryName(previous)) &&
                PendingExternalClean(previous);
            if (!resume && (String.IsNullOrEmpty(previous) || !File.Exists(previous) ||
                Same(package, Path.GetDirectoryName(previous)) || !IsOlderInstallation(previous)))
                return null;
#else
            if (String.IsNullOrEmpty(previous) || !File.Exists(previous) ||
                Same(package, Path.GetDirectoryName(previous)) || !IsOlderInstallation(previous))
                return null;
#endif
            previous = Canonical(previous);
            string destination = Path.GetDirectoryName(previous);
            if (!ConfirmReleaseInstallation(destination))
                return 0;

            using (var mutex = new Mutex(false, AppMutex))
            {
                bool owned = false;
                try
                {
                    try { owned = mutex.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned)
                        throw new IOException("Завершите работу Центра управления через меню в трее и повторите установку.");

                    string next = Path.Combine(destination, Path.GetFileName(source));
                    List<string> desktopShortcuts = null;
                    string linkError = null;
                    try { desktopShortcuts = FindDesktopShortcuts(previous, next); }
                    catch (Exception error) { linkError = error.Message; }
#if SERVER_UPDATE
                    string oldHash = resume ? "resume" : SoftwareUpdates.HashFile(previous);
#else
                    string oldHash = SoftwareUpdates.HashFile(previous);
#endif
                    if (NeedsInstallationPermission(destination))
                    {
                        if (File.Exists(source + ".config"))
                            throw new IOException("Рядом с новой версией находится посторонняя конфигурация запуска.");
                        var start = new ProcessStartInfo(source, InstallReleaseArgument + " " + Quote(previous) + " " + oldHash)
                        {
                            UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
                        };
                        try
                        {
                            using (var image = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                            using (Process installer = Process.Start(start))
                            {
                                if (installer == null) throw new IOException("Windows не запустила установку.");
                                installer.WaitForExit();
                                if (installer.ExitCode != 0) return installer.ExitCode;
                            }
                        }
                        catch (Win32Exception error)
                        {
                            if (error.NativeErrorCode == 1223) return 0;
                            throw;
                        }
                    }
                    else ApplyReleasedFiles(previous, oldHash, false);

                    SoftwareUpdateManifest manifest = ReadPinnedRelease(package, source);
                    SoftwareUpdates.VerifyPayload(destination, manifest, CancellationToken.None);
                    try { MoveStartup(previous, next); } catch (Exception error) { linkError = error.Message; }
                    try { MoveDesktopShortcuts(desktopShortcuts, previous, next); } catch (Exception error) { linkError = error.Message; }
                    try { WriteReleaseNotesMarker(Path.Combine(destination,"Data"),"installed"); }
                    catch (IOException error) { Debug.WriteLine(error); }
                    catch (UnauthorizedAccessException error) { Debug.WriteLine(error); }
                    mutex.ReleaseMutex();
                    owned = false;
                    Launch(next, false);
                    if (linkError != null)
                        MessageBox.Show("Обновление установлено. Windows не сохранила путь запуска: " + linkError,
                            "Медведь — обновление", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 0;
                }
                finally
                {
                    if (owned) mutex.ReleaseMutex();
                }
            }
        }

        private static string ReleaseNotesMarker(string data,string state)
        {
            return SoftwareUpdates.FilePath(data,"Updates/notes-"+SoftwareUpdates.CurrentVersion.ToString(3)+"."+state);
        }

        private static void WriteReleaseNotesMarker(string data,string state)
        {
            string marker=ReleaseNotesMarker(data,state);
            Directory.CreateDirectory(Path.GetDirectoryName(marker));
            if(!File.Exists(marker))WriteNew(marker,SoftwareUpdates.CurrentVersion.ToString(3));
        }

        internal static void DismissReleaseNotes()
        { WriteReleaseNotesMarker(Program.DataRoot,"seen"); }

        internal static bool HasPendingReleaseNotes(CancellationToken token)
        {
            string data=Program.DataRoot,version=SoftwareUpdates.CurrentVersion.ToString(3);
            if(File.Exists(ReleaseNotesMarker(data,"seen")))return false;
            if(File.Exists(ReleaseNotesMarker(data,"installed")))return true;
            string updates=SoftwareUpdates.FilePath(data,"Updates");
            string executable=Canonical(Assembly.GetExecutingAssembly().Location);
            string destination=Path.GetDirectoryName(executable);
            if(Directory.Exists(updates)&&HasUpdateReceipt(data,updates,version,executable,token))return true;

            // The standalone installer creates a shortcut and copies update.json.
            // A staged or unpacked package on its own does not indicate installation.
            string shortcut=InstalledExecutableFromShortcut();
            if(String.IsNullOrEmpty(shortcut)||!Same(shortcut,executable))return false;
            string manifestPath=SoftwareUpdates.FilePath(destination,"update.json");
            if(!File.Exists(manifestPath))return false;
            var manifest=ReadPinnedRelease(destination,executable);
            var installedImage=manifest.files.Find(file=>file.path==manifest.executable);
            return installedImage.bytes==new FileInfo(executable).Length&&
                String.Equals(installedImage.sha256,SoftwareUpdates.HashFile(executable),StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasUpdateReceipt(string data,string updates,string version,string executable,CancellationToken token,bool allowLegacyFolder=true)
        {
            string destination=Path.GetDirectoryName(executable);
            // 0.3.127 published a versioned directory with an ownership marker.
            string versionFolder=Path.GetFileNameWithoutExtension(executable);
            string legacyFolder=Path.GetFileName(destination)=="release"?Path.GetDirectoryName(destination):destination;
            if(allowLegacyFolder&&String.Equals(Path.GetFileName(legacyFolder),versionFolder,StringComparison.OrdinalIgnoreCase)){
                var legacy=new FileInfo(SoftwareUpdates.FilePath(data,"Updates/install-owner.txt"));
                if(legacy.Exists&&legacy.Length==32&&NonceName(File.ReadAllText(legacy.FullName,Utf8)))return true;
            }
            foreach(string work in Directory.EnumerateDirectories(updates,"work*")){
                token.ThrowIfCancellationRequested();
                string name=Path.GetFileName(work);
                if(name.Length!=36||!NonceName(name.Substring(4)))continue;
                try{
                    string result=SoftwareUpdates.FilePath(data,"Updates/"+name+"/result.json");
                    var info=new FileInfo(result);
                    if(info.Exists&&info.Length>0&&info.Length<=65536){
                        Dictionary<string,string> receipt=null;
                        try{receipt=Serializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(result,Utf8));}
                        catch(IOException){}
                        catch(ArgumentException){}
                        string status,target,folder;
                        if(receipt!=null&&receipt.TryGetValue("status",out status)){
                            if((status=="installed"||status=="installed-launch-requested")&&receipt.TryGetValue("version",out target)&&target==version&&
                                receipt.TryGetValue("destination",out folder)&&Same(folder,destination))return true;
                        }
                    }

                    // Older helpers write result.json after starting the replacement.
                    // The new process already owns the app mutex after the file swap.
                    string ready=SoftwareUpdates.FilePath(data,"Updates/"+name+"/ready");
                    if(!File.Exists(ready)||new FileInfo(ready).Length!=32||File.ReadAllText(ready,Utf8)!=name.Substring(4))continue;
                    var plan=ReadPlan(SoftwareUpdates.FilePath(data,"Updates/"+name+"/plan.json"));
                    if(plan.Manifest==null||plan.Manifest.version!=version||plan.Manifest.executable!=Path.GetFileName(executable)||
                        !Same(plan.SourceDataRoot,data)||!Same(Path.GetDirectoryName(plan.SourceExecutable),destination)||
                        Same(plan.SourceExecutable,executable)||File.Exists(plan.SourceExecutable))continue;
                    var image=plan.Manifest.files==null?null:plan.Manifest.files.Find(file=>file!=null&&file.path==plan.Manifest.executable);
                    if(image!=null&&String.Equals(image.sha256,SoftwareUpdates.HashFile(executable),StringComparison.OrdinalIgnoreCase))return true;
                }catch(IOException){}
                catch(UnauthorizedAccessException){}
                catch(ArgumentException){}
                catch(InvalidOperationException){}
            }
            return false;
        }

        private static bool ConfirmReleaseInstallation(string folder)
        {
            Application.EnableVisualStyles();
            using (var dialog = new Form
            {
                Text = "Медведь — обновление", ClientSize = new Size(570, 163),
                FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
                MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi
            })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(14) };
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var message = new Label
                {
                    Dock = DockStyle.Fill,
                    Text = "Обновление до " + SoftwareUpdates.CurrentVersion.ToString(3) + "\n\n" +
#if SERVER_UPDATE
                        folder + "\n\nПрежние файлы и папки в этой папке установки будут удалены."
#else
                        folder + "\n\nНастройки сохранятся."
#endif
                };
                var install = new Button { Text = "Установить", AutoSize = true, Anchor = AnchorStyles.Right, DialogResult = DialogResult.OK };
                layout.Controls.Add(message, 0, 0);
                layout.Controls.Add(install, 0, 1);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = install;
                return dialog.ShowDialog() == DialogResult.OK;
            }
        }

        internal static int InstallReleaseElevated(string previous, string oldHash)
        {
            try
            {
                RequireAdministrator();
                ApplyReleasedFiles(previous, oldHash, true);
                return 0;
            }
            catch (Exception error)
            {
                MessageBox.Show("Не удалось установить обновление.\n\n"+error.Message,
                    "Медведь — обновление", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return Marshal.GetHRForException(error);
            }
        }

        private static void ApplyReleasedFiles(string previous, string oldHash, bool elevated)
        {
            previous = Canonical(previous);
            string destination = Path.GetDirectoryName(previous);
            string source = Canonical(Assembly.GetExecutingAssembly().Location);
            string package = Path.GetDirectoryName(source);
            string data = Path.Combine(destination, "Data");
            RequirePlainPath(previous);
            RequirePlainPath(data);
            bool recover = false;
#if SERVER_UPDATE
            recover = oldHash == "resume" && PendingExternalClean(previous);
#endif
            if ((!Directory.Exists(data) && !recover) || Same(destination, package))
                throw new IOException("Не найдена папка данных установленной версии.");

#if SERVER_UPDATE
            RequireCleanInstallRoot(destination);
            // Older protected helpers execute this release from Data/Updates/Staging and
            // keep that directory open. The installed image finishes the clean transaction
            // after the old helper exits, before opening settings or loading WebView.
            if (!package.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                if (!recover && (!IsOlderInstallation(previous) ||
                    !String.Equals(SoftwareUpdates.HashFile(previous), oldHash, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Установленная версия изменилась.");
                if (elevated && !recover) ConfirmMixedInstallFolder(destination);
                InstallCleanRelease(package, destination, ReadPinnedRelease(package, source), source, elevated);
                return;
            }
            if (!Same(Path.GetDirectoryName(package), Path.Combine(data, "Updates", "Staging")) ||
                !NonceName(Path.GetFileName(package)))
                throw new IOException("Запустите пакет обновления из отдельной папки вне установленной программы.");
#endif
            string updates = Path.Combine(data, "Updates");
            RequirePlainPath(updates);
            Directory.CreateDirectory(updates);
            var held = elevated ? HoldDirectories(updates) : null;
            try
            {
                if (!IsOlderInstallation(previous) ||
                    !String.Equals(SoftwareUpdates.HashFile(previous), oldHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Установленная версия изменилась.");
                SoftwareUpdateManifest manifest = ReadPinnedRelease(package, source);
                string work = Path.Combine(updates, "release-" + Guid.NewGuid().ToString("N"));
                RequireAbsent(work);
                DirectorySecurity permissions = null;
                if (elevated)
                {
                    permissions = Directory.GetAccessControl(destination, AccessControlSections.Access);
                    permissions.SetAccessRuleProtection(true, true);
                    permissions.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
                    Directory.CreateDirectory(work, PrivateUpdatePermissions());
                }
                else Directory.CreateDirectory(work);
                try
                {
                    var plan = new SoftwareUpdatePlan { SourceExecutable = previous, StageRoot = package, Manifest = manifest };
                    InstallFiles(plan, destination, work, permissions);
                }
                finally
                {
                    if (!Directory.Exists(Path.Combine(work, "Previous")))
                        TryDeleteUpdateFolder(work);
                }
            }
            finally
            {
                if (held != null)
                    while (held.Count > 0) held.Pop().Dispose();
            }
        }

        private static SoftwareUpdateManifest ReadPinnedRelease(string package, string source)
        {
            string path = SoftwareUpdates.FilePath(package, "update.json");
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 1024*1024)
                throw new IOException("Не найдено описание распакованных файлов обновления.");
            SoftwareUpdateManifest manifest = Serializer().Deserialize<SoftwareUpdateManifest>(File.ReadAllText(path, Utf8));
            SoftwareUpdates.ValidateManifest(manifest);
            if (manifest.executable != Path.GetFileName(source) ||
                SoftwareUpdates.ParseVersion(manifest.version) != SoftwareUpdates.CurrentVersion)
                throw new IOException("Файлы обновления относятся к другой версии.");

            // These hashes are part of this build, so editable update.json cannot
            // authorize a different resource in a privileged installation.
            var pinned = new Dictionary<string,SoftwareUpdateFile>(StringComparer.OrdinalIgnoreCase);
            foreach (SoftwareUpdateFile file in Serializer().Deserialize<List<SoftwareUpdateFile>>(Program.ResourceText("ReleaseAssets.json")))
                pinned.Add(file.path, file);
            if (manifest.files.Count != pinned.Count + 1)
                throw new IOException("Состав распакованного обновления изменился.");
            foreach (SoftwareUpdateFile file in manifest.files)
            {
                if (file.path == manifest.executable) continue;
                SoftwareUpdateFile expected;
                if (!pinned.TryGetValue(file.path, out expected) || expected.bytes != file.bytes ||
                    !String.Equals(expected.sha256, file.sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Ресурс обновления не совпал со сборкой: " + file.path);
            }
            return manifest;
        }

        private static bool IsOlderInstallation(string path)
        {
            const string prefix = "MEDVED_CONTROL_CENTER_";
            string stem = Path.GetFileNameWithoutExtension(path);
            Version version;
            if (!String.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ||
                !stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !Version.TryParse(stem.Substring(prefix.Length), out version) || version.Revision != -1 || version.Build < 0 ||
                version >= SoftwareUpdates.CurrentVersion) return false;
            try
            {
                var assembly = AssemblyName.GetAssemblyName(path);
                return String.Equals(assembly.Name, stem, StringComparison.OrdinalIgnoreCase) &&
                    assembly.Version == new Version(version.Major, version.Minor, version.Build, 0);
            }
            catch (BadImageFormatException) { return false; }
            catch (FileLoadException) { return false; }
            catch (FileNotFoundException) { return false; }
        }

        private static string InstalledExecutableFromShortcut()
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (String.IsNullOrEmpty(desktop)) return null;
            string link = Path.Combine(desktop, "Медведь — Центр управления.lnk");
            if (!File.Exists(link)) return null;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            try
            {
                dynamic shortcut = shell.CreateShortcut(link);
                try { return (string)shortcut.TargetPath; }
                finally { Marshal.FinalReleaseComObject((object)shortcut); }
            }
            finally { Marshal.FinalReleaseComObject((object)shell); }
        }
    }
}
