using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl
{
    internal static partial class SoftwareUpdateInstaller
    {
        internal static readonly string CleanWorkName = ".medved-clean-" + SoftwareUpdates.CurrentVersion.ToString(3) + ".work";
        internal static readonly string CleanDoneName = ".medved-clean-" + SoftwareUpdates.CurrentVersion.ToString(3) + ".done";

        private static void CopyCleanPayload(string source, string target, SoftwareUpdateManifest manifest)
        {
            foreach (var file in manifest.files)
            {
                string path = SoftwareUpdates.FilePath(target, file.path);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                CopyNew(SoftwareUpdates.FilePath(source, file.path), path);
            }
            WriteNew(Path.Combine(target, "update.json"), Serializer().Serialize(manifest));
            SoftwareUpdates.VerifyPayload(target, manifest, CancellationToken.None);
        }

        // Move the directory entry itself, including a junction or a dangling link.
        // Never allow an implicit cross-volume copy or replacement of an existing name.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string from, string to, uint flags);

        private static string CleanNativePath(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
        }

        private static void CleanMove(string from, string to)
        {
            if (!MoveFileEx(CleanNativePath(from), CleanNativePath(to), 8)) // MOVEFILE_WRITE_THROUGH
                throw new IOException("Не удалось переместить «" + from + "».", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CleanFindData
        {
            internal uint Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            internal uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] internal string AlternateName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFile(string path, out CleanFindData data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool FindNextFile(IntPtr search, out CleanFindData data);
        [DllImport("kernel32.dll")]
        private static extern bool FindClose(IntPtr search);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributes(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool DeleteFile(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool RemoveDirectory(string path);

        private static IOException CleanIo(string path, int code)
        {
            return new IOException("Не удалось обработать «" + path + "».", new Win32Exception(code));
        }

        private static FileAttributes CleanAttributes(string path)
        {
            uint attributes = GetFileAttributes(CleanNativePath(path));
            if (attributes == UInt32.MaxValue) throw CleanIo(path, Marshal.GetLastWin32Error());
            return (FileAttributes)attributes;
        }

        // Moving the old browser profile below Previous can push a previously valid path
        // beyond MAX_PATH. The .NET Framework directory enumerator cannot walk it.
        private static List<string> CleanEntries(string folder)
        {
            var entries = new List<string>();
            CleanFindData data;
            IntPtr search = FindFirstFile(CleanNativePath(folder) + @"\*", out data);
            if (search == new IntPtr(-1))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 2) return entries;
                throw CleanIo(folder, error);
            }
            try
            {
                do
                {
                    if (data.Name != "." && data.Name != "..") entries.Add(folder + @"\" + data.Name);
                } while (FindNextFile(search, out data));
                int error = Marshal.GetLastWin32Error();
                if (error != 18) throw CleanIo(folder, error); // ERROR_NO_MORE_FILES
            }
            finally { FindClose(search); }
            return entries;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref uint flags, uint size);

        private static void DeleteCleanLeaf(string path, FileAttributes attributes)
        {
            string native = CleanNativePath(path);
            if ((attributes & FileAttributes.Directory) != 0 ? RemoveDirectory(native) : DeleteFile(native)) return;
            int error = Marshal.GetLastWin32Error();
            if (error == 5 && (attributes & FileAttributes.ReadOnly) != 0)
            {
                // Unlink this name only. Changing a read-only attribute on a hard link
                // would also change the object at other names outside this installation.
                using (var handle = CreateFile(native, 0x10100, FileShare.ReadWrite, IntPtr.Zero,
                    FileMode.Open, 0x02200000, IntPtr.Zero))
                {
                    uint flags = 0x13; // DELETE | POSIX_SEMANTICS | IGNORE_READONLY_ATTRIBUTE
                    if (handle.IsInvalid || !SetFileInformationByHandle(handle, 21, ref flags, 4))
                        throw CleanIo(path, Marshal.GetLastWin32Error());
                }
                return;
            }
            throw CleanIo(path, error);
        }

        private static void RemoveCleanEntry(string path)
        {
            var attributes = CleanAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
            {
                // Pin each directory without following it. No directory in the recursion
                // can be renamed or changed into a junction while children are visited.
                using (var handle = CreateFile(CleanNativePath(path), 0x81, FileShare.Read, IntPtr.Zero, FileMode.Open, 0x02200000, IntPtr.Zero))
                {
                    if (handle.IsInvalid) throw new IOException("Не удаётся открыть «" + path + "».", new Win32Exception(Marshal.GetLastWin32Error()));
                    attributes = CleanAttributes(path);
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
                        foreach (string child in CleanEntries(path)) RemoveCleanEntry(child);
                }
            }
            DeleteCleanLeaf(path, attributes);
        }

        private static DirectorySecurity CleanDirectoryPermissions(string path)
        {
            // Same-volume moves retain the prepared ACL. Keep inherited rights of
            // the installation, not the private ACL of the temporary rollback area.
            var acl = Directory.GetAccessControl(path, AccessControlSections.Access);
            acl.SetAccessRuleProtection(true, true);
            return acl;
        }

        private static void CheckCleanWorkPermissions(string work)
        {
            var acl = Directory.GetAccessControl(work, AccessControlSections.Access | AccessControlSections.Owner);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var owner = acl.GetOwner(typeof(SecurityIdentifier));
            if (!acl.AreAccessRulesProtected || (!owner.Equals(admins) && !owner.Equals(system)))
                throw new UnauthorizedAccessException("Недопустимый владелец временной папки установки.");
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !rule.IdentityReference.Equals(admins) && !rule.IdentityReference.Equals(system))
                    throw new UnauthorizedAccessException("Недопустимые права временной папки установки.");
        }

        private static void CleanPhase(string work, string from, string to)
        {
            CleanMove(Path.Combine(work, from), Path.Combine(work, to));
        }

        private static IEnumerable<string> CleanTopEntries(SoftwareUpdateManifest manifest)
        {
            return manifest.files.Select(f => f.path.Split('/')[0]).Concat(new[] { "Data", "update.json" })
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static void RestoreCleanFiles(string work, string destination, SoftwareUpdateManifest manifest, bool keepImage)
        {
            string candidate = Path.Combine(work, "Candidate"), backup = Path.Combine(work, "Previous");
            if (File.Exists(Path.Combine(work, "publish")))
            {
                foreach (string name in CleanTopEntries(manifest))
                {
                    if (keepImage && name == manifest.executable) continue;
                    string staged = Path.Combine(candidate, name), live = Path.Combine(destination, name);
                    if (!File.Exists(staged) && !Directory.Exists(staged) && (File.Exists(live) || Directory.Exists(live)))
                        CleanMove(live, staged);
                }
                CleanPhase(work, "publish", "detach");
            }
            foreach (string item in CleanEntries(backup))
                CleanMove(item, Path.Combine(destination, Path.GetFileName(item)));
        }

        internal static void InstallCleanRelease(string package, string destination, SoftwareUpdateManifest manifest,
            string runningExecutable, bool elevated)
        {
            destination = Canonical(destination);
            RequireCleanInstallRoot(destination);
            string key = SoftwareUpdates.HashBytes(Utf8.GetBytes(destination.ToUpperInvariant()));
            using (var mutex = new Mutex(false, @"Global\MEDVED_CleanInstall_" + key))
            {
                bool owned;
                try { owned = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned) throw new IOException("В этой папке уже выполняется установка обновления.");
                try { ReplaceCleanRelease(package, destination, manifest, runningExecutable, elevated); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private static void ReplaceCleanRelease(string package, string destination, SoftwareUpdateManifest manifest,
            string runningExecutable, bool elevated)
        {
            if (manifest == null || manifest.version != SoftwareUpdates.CurrentVersion.ToString(3)) throw new InvalidDataException("Неверная версия чистого обновления.");
            SoftwareUpdates.ValidateManifest(manifest);
            if (!String.Equals(SoftwareUpdates.HashFile(runningExecutable),
                    manifest.files.First(f => f.path == manifest.executable).sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Запущенный файл отличается от проверенного выпуска.");
            string work = Path.Combine(destination, CleanWorkName), payload = Path.Combine(work, "Payload");
            string candidate = Path.Combine(work, "Candidate"), backup = Path.Combine(work, "Previous");
            bool keepImage = Same(Path.Combine(destination, manifest.executable), runningExecutable);
            if (!keepImage && Canonical(runningExecutable).StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Запущенный установщик находится внутри прежней установки.");
            var held = HoldDirectories(destination);
            try
            {
                RequirePlainPath(work);
                bool exists = Directory.Exists(work);
                if (!exists)
                {
                    SoftwareUpdates.VerifyPayload(package, manifest, CancellationToken.None);
                    if (elevated) Directory.CreateDirectory(work, PrivateUpdatePermissions());
                    else Directory.CreateDirectory(work);
                }
                var workHeld = HoldDirectories(work);
                bool cleaned = false;
                try
                {
                    if (elevated) CheckCleanWorkPermissions(work);
                    foreach (string path in new[] { candidate, payload, backup }) RequirePlainPath(path);
                    string committed = Path.Combine(work, "committed");
                    string complete = Path.Combine(destination, "Resources", CleanDoneName);
                    // Power loss between unlinking the last journal entry and removing
                    // its empty directory must never trigger another settings reset.
                    if (exists && File.Exists(complete) && !File.Exists(committed))
                    {
                        if (CleanEntries(work).Count != 0)
                            throw new IOException("Папка прежней чистой установки занята посторонними файлами.");
                        cleaned = true;
                    }
                    else if (!File.Exists(committed))
                    {
                        bool detaching = File.Exists(Path.Combine(work, "detach"));
                        bool publishing = File.Exists(Path.Combine(work, "publish"));
                        if (!detaching && !publishing)
                        {
                            // No live file may move until both complete copies and their
                            // metadata have been flushed, checked and marked ready.
                            SoftwareUpdates.VerifyPayload(package, manifest, CancellationToken.None);
                            foreach (string item in CleanEntries(work)) RemoveCleanEntry(item);
                            Directory.CreateDirectory(payload);
                            CopyCleanPayload(package, payload, manifest);
                            Directory.CreateDirectory(candidate, CleanDirectoryPermissions(destination));
                            Directory.CreateDirectory(backup);
                            CopyCleanPayload(payload, candidate, manifest);
                            string data = Path.Combine(destination, "Data"), fresh = Path.Combine(candidate, "Data");
                            if (Directory.Exists(data) && (File.GetAttributes(data) & FileAttributes.ReparsePoint) == 0)
                            {
                                var dataHeld = HoldDirectories(data);
                                try { Directory.CreateDirectory(fresh, CleanDirectoryPermissions(data)); }
                                finally { while (dataHeld.Count != 0) dataHeld.Pop().Dispose(); }
                            }
                            else Directory.CreateDirectory(fresh);
                            // New children must inherit the original user's Data grant.
                            // Pin both writable directories while creating the marker.
                            var freshHeld = HoldDirectories(fresh);
                            try
                            {
                                string updates = Path.Combine(fresh, "Updates");
                                Directory.CreateDirectory(updates);
                                var updatesHeld = HoldDirectories(updates);
                                try { WriteReleaseNotesMarker(fresh, "installed"); }
                                finally { while (updatesHeld.Count != 0) updatesHeld.Pop().Dispose(); }
                            }
                            finally { while (freshHeld.Count != 0) freshHeld.Pop().Dispose(); }
                            WriteNew(Path.Combine(work, "detach"), manifest.version);
                        }
                        SoftwareUpdates.VerifyPayload(payload, manifest, CancellationToken.None);
                        try
                        {
                            if (!publishing)
                            {
                                foreach (string item in CleanEntries(destination))
                                {
                                    if (Same(item, work) || (keepImage && Same(item, runningExecutable))) continue;
                                    CleanMove(item, Path.Combine(backup, Path.GetFileName(item)));
                                }
                                if (CleanEntries(destination).Any(item =>
                                    !Same(item, work) && !(keepImage && Same(item, runningExecutable))))
                                    throw new IOException("Содержимое папки установки изменилось во время обновления.");
                                CleanPhase(work, "detach", "publish");
                            }
                            var expected = new HashSet<string>(CleanTopEntries(manifest), StringComparer.OrdinalIgnoreCase);
                            foreach (string item in CleanEntries(candidate))
                            {
                                string name = Path.GetFileName(item);
                                if (!expected.Contains(name)) throw new InvalidDataException("Посторонний файл среди подготовленных файлов программы.");
                                if (keepImage && name == manifest.executable) continue;
                                CleanMove(item, Path.Combine(destination, name));
                            }
                            SoftwareUpdates.VerifyPayload(destination, manifest, CancellationToken.None);
                            if (File.ReadAllText(SoftwareUpdates.FilePath(destination, "update.json"), Utf8) != Serializer().Serialize(manifest))
                                throw new InvalidDataException("Описание установленного пакета изменилось во время установки.");
                            CleanPhase(work, "publish", "committed");
                        }
                        catch (Exception failure)
                        {
                            try { RestoreCleanFiles(work, destination, manifest, keepImage); }
                            catch (Exception rollback)
                            {
                                throw new IOException("Не удалось восстановить прежнюю установку из папки «" +
                                    backup + "».", new AggregateException(failure, rollback));
                            }
                            throw;
                        }
                    }
                    // This phase is resumable: a locked old helper may delay disposal,
                    // but no fresh settings are opened until the old contents are gone.
                    SoftwareUpdates.VerifyPayload(destination, manifest, CancellationToken.None);
                    foreach (string item in CleanEntries(work))
                        if (!Same(item, committed)) RemoveCleanEntry(item);
                    RequirePlainPath(complete);
                    if (!File.Exists(complete)) WriteNew(complete, manifest.version);
                    cleaned = true;
                }
                finally { while (workHeld.Count != 0) workHeld.Pop().Dispose(); }
                if (cleaned)
                {
                    File.Delete(Path.Combine(work, "committed"));
                    Directory.Delete(work, false);
                }
            }
            finally { while (held.Count != 0) held.Pop().Dispose(); }
        }
    }
}
