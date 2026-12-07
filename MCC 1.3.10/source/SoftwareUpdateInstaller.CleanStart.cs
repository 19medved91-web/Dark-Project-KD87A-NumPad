using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MedvedControl
{
    internal static partial class SoftwareUpdateInstaller
    {
        internal const string CleanInstallArgument = "--finish-clean-install";

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        private static bool WithinCleanRoot(string path, string root)
        {
            return Same(path, root) || Canonical(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static void RequireCleanInstallRoot(string root)
        {
            RequirePlainPath(root);
            var dir = new DirectoryInfo(root);
            bool shared = dir.Parent == null || WithinCleanRoot(root, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            // Exclude the volume root, shell folders, and any ancestor containing them.
            foreach (Environment.SpecialFolder id in Enum.GetValues(typeof(Environment.SpecialFolder)))
            {
                string path = Environment.GetFolderPath(id);
                if (!String.IsNullOrEmpty(path) && WithinCleanRoot(path, root)) shared = true;
            }
            Guid downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr pointer;
            if (SHGetKnownFolderPath(ref downloads, 0, IntPtr.Zero, out pointer) == 0)
            {
                try { shared |= WithinCleanRoot(Marshal.PtrToStringUni(pointer), root); }
                finally { Marshal.FreeCoTaskMem(pointer); }
            }
            if (shared || Directory.Exists(Path.Combine(root, ".git")) || File.Exists(Path.Combine(root, ".git")) ||
                File.Exists(Path.Combine(root, "AGENTS.md")))
                throw new IOException("Для чистой установки нужна отдельная папка Центра управления: " + root);
        }

        private static void ConfirmMixedInstallFolder(string root)
        {
            string name = Path.GetFileName(root);
            if (new[] { "MEDVED", "Медведь", "MCC", "Центр Управления Медведь ДаркПроджект KD87A" }.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                System.Text.RegularExpressions.Regex.IsMatch(name, @"^MEDVED_CONTROL_CENTER(_\d+\.\d+\.\d+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return;
            var owned = new HashSet<string>(new[] { "Data", "Resources", "FIRMWARE", "GAMES", "Themes",
                "WEBVIEW2_LICENSE.txt", "update.json", CleanWorkName }, StringComparer.OrdinalIgnoreCase);
            var other = Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Where(entry =>
                !owned.Contains(entry) && !System.Text.RegularExpressions.Regex.IsMatch(entry,
                    @"^MEDVED_CONTROL_CENTER_\d+\.\d+\.\d+\.exe$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Take(4).ToArray();
            if (other.Length != 0 && MessageBox.Show("Папка установки:\n" + root +
                "\n\nВ ней также находятся: " + String.Join(", ", other) +
                ".\nВсё прежнее содержимое этой папки будет удалено. Выполнить чистую установку?",
                "Медведь — обновление", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                throw new OperationCanceledException("Чистая установка отменена.");
        }

        private static void WaitForPreviousHelper(string data)
        {
            string updates = Path.Combine(data, "Updates");
            foreach (Process process in Process.GetProcessesByName("MEDVED_UPDATE_HELPER"))
            {
                using (process)
                {
                    string image;
                    try { image = process.MainModule.FileName; }
                    catch (InvalidOperationException) { continue; }
                    catch (System.ComponentModel.Win32Exception) { continue; }
                    if (WithinCleanRoot(image, updates) && !process.WaitForExit(15000))
                        throw new IOException("Закройте окно предыдущего помощника обновления и снова откройте Центр управления.");
                }
            }
        }

        private static bool PendingExternalClean(string shortcutTarget)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(shortcutTarget),
                @"^MEDVED_CONTROL_CENTER_\d+\.\d+\.\d+\.exe$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
            string work = Path.Combine(Path.GetDirectoryName(shortcutTarget), CleanWorkName);
            if (!Directory.Exists(work)) return false;
            RequirePlainPath(work);
            try
            {
                return Directory.EnumerateFiles(work).Select(Path.GetFileName).Any(name =>
                    name == "detach" || name == "publish" || name == "committed");
            }
            // Protected recovery is checked again by the administrator before any move.
            catch (UnauthorizedAccessException) { return !File.Exists(shortcutTarget); }
        }

        internal static void CompleteCleanInstallation()
        {
            FinishCleanInstallation(false);
        }

        internal static int CompleteCleanInstallationElevated()
        {
            try { RequireAdministrator(); FinishCleanInstallation(true); return 0; }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Медведь — обновление", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static void RequestCleanInstallPermission(string image, string done, string work)
        {
            if (File.Exists(image + ".config")) throw new IOException("Рядом с программой находится посторонняя конфигурация запуска.");
            var start = new ProcessStartInfo(image, CleanInstallArgument) {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory,
                WindowStyle = ProcessWindowStyle.Hidden };
            using (var locked = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var child = Process.Start(start))
            {
                if (child == null) throw new IOException("Windows не запустила установку.");
                child.WaitForExit();
                if (child.ExitCode != 0 || !File.Exists(done) || Directory.Exists(work))
                    throw new IOException("Чистая установка не завершилась.");
            }
        }

        private static void FinishCleanInstallation(bool elevated)
        {
            string image = Canonical(Assembly.GetExecutingAssembly().Location);
            string root = Path.GetDirectoryName(image);
            string work = Path.Combine(root, CleanWorkName);
            string done = Path.Combine(root, "Resources", CleanDoneName);
            if (!Directory.Exists(work) && File.Exists(done)) return;
            if (Directory.Exists(work) && File.Exists(done))
            {
                // The completion stamp is written after disposal of the old data.
                // A subsequently created directory of the same name must never arm a reset.
                try
                {
                    RequirePlainPath(work);
                    if (Directory.EnumerateFileSystemEntries(work).Any(entry =>
                        !String.Equals(Path.GetFileName(entry), "committed", StringComparison.Ordinal) ||
                        (File.GetAttributes(entry) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)) return;
                }
                catch (UnauthorizedAccessException) { if (elevated) throw; }
            }
            // After a power loss the live manifest may still be in the private
            // transaction directory. Only its administrative owner can resume it.
            if (!elevated && Directory.Exists(work) && NeedsInstallationPermission(root))
            {
                RequireCleanInstallRoot(root);
                RequestCleanInstallPermission(image, done, work);
                return;
            }
            string data = Path.Combine(root, "Data");
            string updates = Path.Combine(data, "Updates");
            bool resume = Directory.Exists(work) && new[] { "detach", "publish", "committed" }
                .Any(phase => File.Exists(SoftwareUpdates.FilePath(work, phase)));
            bool finished = Directory.Exists(work) && File.Exists(done);
            if (!resume && !finished)
            {
                if (!File.Exists(Path.Combine(root, "update.json"))) return;
                bool receipt = Directory.Exists(updates) && (File.Exists(ReleaseNotesMarker(data, "installed")) ||
                    HasUpdateReceipt(data, updates, SoftwareUpdates.CurrentVersion.ToString(3), image, CancellationToken.None, false));
                if (!receipt)
                {
                    string shortcut = InstalledExecutableFromShortcut();
                    if (String.IsNullOrEmpty(shortcut) || !Same(shortcut, image)) return;
                }
            }
            RequireCleanInstallRoot(root);
            string payload = Path.Combine(work, "Payload");
            // A committed transaction may already have removed its staging files.
            string package = resume && !File.Exists(Path.Combine(work, "committed")) ? payload : root;
            var manifest = ReadPinnedRelease(package, image);
            SoftwareUpdates.VerifyPayload(package, manifest, CancellationToken.None);
            if (!String.Equals(SoftwareUpdates.HashFile(image), manifest.files.First(f => f.path == manifest.executable).sha256,
                StringComparison.OrdinalIgnoreCase)) throw new IOException("Файл установленной программы изменился.");

            if (!elevated && NeedsInstallationPermission(root))
            {
                // The elevation may use another Windows account with a different desktop.
                // Leave the verified install receipt before asking Windows for access.
                if (!resume && !finished) WriteReleaseNotesMarker(data, "installed");
                RequestCleanInstallPermission(image, done, work);
                return;
            }
            if (!resume && !finished) ConfirmMixedInstallFolder(root);
            WaitForPreviousHelper(data);
            if (WithinCleanRoot(Environment.CurrentDirectory, root)) Environment.CurrentDirectory = root;
            InstallCleanRelease(package, root, manifest, image, elevated);
        }
    }
}
