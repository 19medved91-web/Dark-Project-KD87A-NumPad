using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace MedvedControl
{
    internal static partial class SoftwareUpdateInstaller
    {
        internal const string ProtectedBootstrapArgument = "--authorize-program-update";
        internal const string ProtectedWorkerArgument = "--replace-protected-program-files";
        internal const string ProvisionGameDirectoryArgument = "--provision-game-directory";
        internal const string ProvisionFirmwareDirectoryArgument = "--provision-firmware-directory";
        private const string ProtectedPrefix = "protected-";
        private const string ProtectedExe = "MEDVED_UPDATE_ACCESS.exe";
        private const string ProtectedPlan = "update-plan.json";
        internal static string EnsureGameDirectory(){return EnsureLibraryDirectory(false);}
        internal static string EnsureFirmwareDirectory(){return EnsureLibraryDirectory(true);}

        private static readonly string[] FirmwareSubdirectories={
            "KD87A","KD87A/GAM","KD87A/GMS","NumPad","NumPad/GAM","NumPad/GMS"
        };

        // Normal startup may prepare writable portable folders. It never asks
        // for elevation; a protected installation is provisioned by explicit Save.
        internal static void PrepareWritableFirmwareFolders()
        {
            try{
                string root=Path.GetDirectoryName(Canonical(Assembly.GetExecutingAssembly().Location));
                string directory=Path.Combine(root,"FIRMWARE");
                RequirePlainPath(directory);
                Directory.CreateDirectory(directory);
                EnsureFirmwareSubdirectories(directory);
            }catch(UnauthorizedAccessException){}
            catch(IOException){}
            catch(System.Security.SecurityException){}
        }

        private static void EnsureFirmwareSubdirectories(string directory)
        {
            foreach(string relative in FirmwareSubdirectories){
                string path=SoftwareUpdates.FilePath(directory,relative);
                RequirePlainPath(path);
                Directory.CreateDirectory(path);
            }
        }

        private static string EnsureLibraryDirectory(bool firmware)
        {
            string executable = Canonical(Assembly.GetExecutingAssembly().Location);
            string root = Path.GetDirectoryName(executable);
            string name = firmware ? "FIRMWARE" : "GAMES";
            string directory = Path.Combine(root, name);
            RequirePlainPath(directory);
            try
            {
                Directory.CreateDirectory(directory);
                if (!NeedsInstallationPermission(directory)) {
                    if(firmware){
                        EnsureFirmwareSubdirectories(directory);
                        foreach(string relative in FirmwareSubdirectories)
                            if(NeedsInstallationPermission(SoftwareUpdates.FilePath(directory,relative)))
                                throw new UnauthorizedAccessException("Нет прав для записи в папку прошивок.");
                    }
                    return directory;
                }
            }
            catch (UnauthorizedAccessException) { }

            if (Program.TestMode || Program.OfflineUi)
                throw new UnauthorizedAccessException("Нет прав для записи в папку " + name + ".");
            if (File.Exists(executable + ".config"))
                throw new IOException("Рядом с программой находится посторонняя конфигурация запуска.");

            string nonce = Guid.NewGuid().ToString("N");
            var security = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));

            using (var pipe = new NamedPipeServerStream(LibraryPipe(firmware,nonce), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security))
            {
                string argument = firmware ? ProvisionFirmwareDirectoryArgument : ProvisionGameDirectoryArgument;
                var start = new ProcessStartInfo(executable, argument + " " + nonce)
                {
                    UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                try
                {
                    using (var image = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (Process helper = Process.Start(start))
                    {
                        if (helper == null) throw new IOException("Windows не открыла настройку папки " + name + ".");
                        var connected = Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
                        uint client;
                        if (!connected.Wait(15000) || !GetNamedPipeClientProcessId(pipe.SafePipeHandle, out client) ||
                            client != (uint)helper.Id)
                            throw new IOException("Windows не подтвердила настройку папки " + name + ".");
                        using (var reply = new BinaryReader(pipe, Utf8, true))
                        {
                            string error = reply.ReadString();
                            if (error.Length != 0) throw new IOException(error);
                        }
                    }
                }
                catch (Win32Exception error)
                {
                    if (error.NativeErrorCode == 1223)
                        throw new OperationCanceledException("Для записи в папку " + name + " подтвердите запрос Windows и повторите загрузку.", error);
                    throw;
                }
            }
            if (NeedsInstallationPermission(directory))
                throw new UnauthorizedAccessException("Windows не предоставила право записи в папку " + name + ".");
            if(firmware)EnsureFirmwareSubdirectories(directory);
            return directory;
        }

        private static string LibraryPipe(bool firmware,string nonce)
        {
            return (firmware ? "MEDVED_Firmware_" : "MEDVED_Games_") + nonce;
        }

        internal static int RunLibraryDirectoryProvision(string nonce,bool firmware)
        {
            if (!NonceName(nonce)) return 1;
            using (var pipe = new NamedPipeClientStream(".", LibraryPipe(firmware,nonce), PipeDirection.InOut,
                PipeOptions.None, TokenImpersonationLevel.Identification))
            {
                try { pipe.Connect(10000); }
                catch (IOException) { return 1; }
                catch (TimeoutException) { return 1; }
                string error = "";
                try
                {
                    RequireAdministrator();
                    string executable = Canonical(Assembly.GetExecutingAssembly().Location);
                    string root = Path.GetDirectoryName(executable);
                    uint server;
                    if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out server))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    SecurityIdentifier user;
                    using (var caller = OpenProcess(0x1000, false, server))
                    {
                        if (caller.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                        var image = new StringBuilder(32768);
                        int size = image.Capacity;
                        if (!QueryFullProcessImageName(caller, 0, image, ref size))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        if (!Same(image.ToString(), executable))
                            throw new UnauthorizedAccessException("Запрос записи поступил от другого приложения.");
                        SafeFileHandle token;
                        if (!OpenProcessToken(caller, 8, out token))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        using (token)
                        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
                            user = identity.User;
                    }
                    string data = Path.Combine(root, "Data");
                    RequirePlainPath(data);
                    if (!Directory.Exists(data)) throw new IOException("Не найдена папка Data установленного приложения.");
                    string name = firmware ? "FIRMWARE" : "GAMES";
                    string directory = Path.Combine(root, name);
                    var held = HoldDirectories(root);
                    try
                    {
                        RequirePlainPath(directory);
                        Directory.CreateDirectory(directory);
                        var libraryDirectory = HoldDirectories(directory);
                        try
                        {
                            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                                throw new IOException("Папка " + name + " перенаправлена.");
                            var permissions = Directory.GetAccessControl(directory, AccessControlSections.Access);
                            permissions.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Modify,
                                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                                PropagationFlags.None, AccessControlType.Allow));
                            Directory.SetAccessControl(directory, permissions);
                            if(firmware){
                                var heldFirmware=new Stack<SafeFileHandle>();
                                try{
                                    // The order is parent first. Retain every parent
                                    // until all children exist, so elevation never
                                    // follows a directory replaced by a junction.
                                    foreach(string relative in FirmwareSubdirectories){
                                        string child=SoftwareUpdates.FilePath(directory,relative);
                                        RequirePlainPath(child);
                                        Directory.CreateDirectory(child);
                                        var heldChild=HoldDirectories(child);
                                        while(heldChild.Count>0)heldFirmware.Push(heldChild.Pop());
                                        RequirePlainPath(child);
                                        var childPermissions=Directory.GetAccessControl(child,AccessControlSections.Access);
                                        childPermissions.AddAccessRule(new FileSystemAccessRule(user,FileSystemRights.Modify,
                                            InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,
                                            PropagationFlags.None,AccessControlType.Allow));
                                        Directory.SetAccessControl(child,childPermissions);
                                    }
                                }finally{while(heldFirmware.Count>0)heldFirmware.Pop().Dispose();}
                            }
                        }
                        finally { while (libraryDirectory.Count > 0) libraryDirectory.Pop().Dispose(); }
                    }
                    finally { while (held.Count > 0) held.Pop().Dispose(); }
                }
                catch (Exception failure) { error = failure.Message; }
                try
                {
                    using (var reply = new BinaryWriter(pipe, Utf8, true)) reply.Write(error);
                }
                catch (IOException) { return 1; }
                return error.Length == 0 ? 0 : 1;
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(SafeFileHandle process, uint access, out SafeFileHandle token);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(SafeFileHandle process, int flags, StringBuilder image, ref int size);

        private static string PipeName(SoftwareUpdatePlan plan)
        {
            return "MEDVED_Update_" + plan.Nonce;
        }

        private static void InstallWithPermission(SoftwareUpdatePlan plan)
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(plan.OriginSid),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            var held = HoldDirectories(plan.WorkRoot);
            string worker = null;
            try
            {
                using (var pipe = new NamedPipeServerStream(PipeName(plan), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security))
                {
                    var connection = Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
                    // Ask Windows to elevate only the installed executable. The helper
                    // and files under the original user's Data folder are never elevated.
                    var info = new ProcessStartInfo(plan.SourceExecutable, ProtectedBootstrapArgument + " " + Quote(plan.ContextPath))
                    {
                        UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    try
                    {
                        using (var source = new FileStream(plan.SourceExecutable, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (Process authorization = Process.Start(info))
                        {
                            if (authorization == null)
                                throw new IOException("Windows не запустила обновление.");
                            authorization.WaitForExit();
                            if (authorization.ExitCode != 0)
                                throw new IOException("Windows не завершила подготовку обновления.");
                        }
                    }
                    catch (Win32Exception ex)
                    {
                        if (ex.NativeErrorCode == 1223)
                            throw new OperationCanceledException("Разрешение Windows не подтверждено.", ex);
                        throw;
                    }

                    if (!connection.Wait(30000))
                        throw new IOException("Не удалось запустить замену файлов с правами администратора.");
                    // The installed executable and its elevated bootstrap have both
                    // closed by now, so the worker can remove the old executable.
                    pipe.WriteByte(1);
                    pipe.Flush();
                    using (var reply = new BinaryReader(pipe, Utf8, true))
                    {
                        bool success = reply.ReadBoolean();
                        worker = reply.ReadString();
                        string error = reply.ReadString();
                        if (!success) throw new IOException(error);
                    }
                }
            }
            finally
            {
                while (held.Count > 0) held.Pop().Dispose();
                DeleteClosedWorker(plan.WorkRoot, worker);
            }
        }

        internal static int RunProtectedBootstrap(string context)
        {
            string work = null;
            bool startedWorker = false;
            try
            {
                RequireAdministrator();
                SoftwareUpdatePlan plan = ReadPlan(context);
                ValidateContext(plan, context, false);
                if (File.ReadAllText(Path.Combine(plan.WorkRoot, "ready"), Utf8) != plan.Nonce)
                    throw new IOException("Установка обновления не подтверждена.");

                string installed = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string drive = Path.GetPathRoot(installed);
                if (drive.Length != 3 || new DriveInfo(drive).DriveType == DriveType.Network)
                    throw new IOException("Windows может повысить права для обновления только на локальном диске.");
                work = Path.Combine(plan.WorkRoot, ProtectedPrefix + Guid.NewGuid().ToString("N"));
                RequireAbsent(work);
                Directory.CreateDirectory(work, PrivateUpdatePermissions());
                string executable = Path.Combine(work, ProtectedExe);
                CopyNew(plan.SourceExecutable, executable);
                if (!String.Equals(SoftwareUpdates.HashFile(executable), plan.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Помощник обновления повреждён.");
                WriteNew(Path.Combine(work, ProtectedPlan), Serializer().Serialize(plan));

                var info = new ProcessStartInfo(executable, ProtectedWorkerArgument)
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work
                };
                info.EnvironmentVariables.Clear();
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                info.EnvironmentVariables["SystemRoot"] = windows;
                info.EnvironmentVariables["WINDIR"] = windows;
                info.EnvironmentVariables["TEMP"] = work;
                info.EnvironmentVariables["TMP"] = work;
                using (Process process = Process.Start(info))
                    if (process == null) throw new IOException("Не удалось открыть помощник обновления.");
                startedWorker = true;
                return 0;
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Медведь — обновление", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            finally
            {
                if (!startedWorker && work != null) TryDeleteUpdateFolder(work);
            }
        }

        internal static int RunProtectedWorker()
        {
            RequireAdministrator();
            string executable = Canonical(Assembly.GetExecutingAssembly().Location);
            string work = Path.GetDirectoryName(executable);
            string name = Path.GetFileName(work);
            if (!IsProtectedWorkerName(name)) return 1;
            string context = Path.Combine(work, ProtectedPlan);
            SoftwareUpdatePlan plan = ReadPlan(context);
            if (!Same(Path.GetDirectoryName(work), plan.WorkRoot)) return 1;
            ValidateContext(plan, plan.ContextPath, true, Path.Combine(work, ProtectedExe));

            using (var pipe = new NamedPipeClientStream(".", PipeName(plan), PipeDirection.InOut,
                PipeOptions.None, TokenImpersonationLevel.Identification))
            {
                pipe.Connect(30000);
                if (pipe.ReadByte() != 1) return 1;
                string error = null;
                try
                {
                    if (!String.Equals(SoftwareUpdates.HashFile(plan.SourceExecutable), plan.SourceSha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Установленная программа изменилась.");
                    SoftwareUpdateOffer offer = SoftwareUpdates.CheckAsync(SoftwareUpdates.CurrentVersion, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    if (offer == null || !String.Equals(offer.ManifestHash, plan.ManifestHash, StringComparison.OrdinalIgnoreCase) ||
                        offer.Manifest.version != plan.Manifest.version)
                        throw new IOException("Опубликованное обновление изменилось. Проверьте его заново.");

                    // Only the manifest read from the configured publication is
                    // authoritative for a privileged write. The staged files are
                    // copied and checked again inside the protected workspace.
                    plan.Manifest = offer.Manifest;
                    string folder = Path.GetDirectoryName(plan.SourceExecutable);
                    var permissions = Directory.GetAccessControl(folder, AccessControlSections.Access);
                    permissions.SetAccessRuleProtection(true, true);
                    permissions.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
                    InstallFiles(plan, folder, work, permissions);
                }
                catch (Exception failure)
                {
                    error = failure.Message;
                }
                string cleanup = "";
                if (!Directory.Exists(Path.Combine(work, "Previous")))
                {
                    try
                    {
                        File.Delete(context);
                        PermitWorkerRemoval(work, executable, new SecurityIdentifier(plan.OriginSid));
                        cleanup = name;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                using (var reply = new BinaryWriter(pipe, Utf8, true))
                {
                    reply.Write(error == null);
                    reply.Write(cleanup);
                    reply.Write(error ?? "");
                    reply.Flush();
                }
                return error == null ? 0 : 1;
            }
        }

        private static void RequireAdministrator()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException("Windows не предоставила права для замены файлов.");
        }

        private static DirectorySecurity PrivateUpdatePermissions()
        {
            var security = new DirectorySecurity();
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.SetOwner(admins);
            security.SetAccessRuleProtection(true, false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
                inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            return security;
        }

        private static bool IsProtectedWorkerName(string name)
        {
            return name != null && name.StartsWith(ProtectedPrefix, StringComparison.Ordinal) &&
                NonceName(name.Substring(ProtectedPrefix.Length));
        }

        private static void PermitWorkerRemoval(string folder, string executable, SecurityIdentifier user)
        {
            var rule = new FileSystemAccessRule(user, FileSystemRights.ReadAndExecute | FileSystemRights.Delete,
                AccessControlType.Allow);
            var file = File.GetAccessControl(executable, AccessControlSections.Access);
            file.AddAccessRule(rule);
            File.SetAccessControl(executable, file);
            var directory = Directory.GetAccessControl(folder, AccessControlSections.Access);
            directory.AddAccessRule(rule);
            Directory.SetAccessControl(folder, directory);
        }

        private static void DeleteClosedWorker(string work, string name)
        {
            if (!IsProtectedWorkerName(name)) return;
            string folder = Path.Combine(work, name);
            string executable = Path.Combine(folder, ProtectedExe);
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    RequirePlainPath(executable);
                    File.Delete(executable);
                    Directory.Delete(folder, false);
                    return;
                }
                catch (IOException) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { return; }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
            IntPtr security, FileMode mode, uint flags, IntPtr template);

        private static Stack<SafeFileHandle> HoldDirectories(string path)
        {
            var paths = new Stack<string>();
            for (var directory = new DirectoryInfo(path); directory.Parent != null; directory = directory.Parent)
                paths.Push(directory.FullName);
            var held = new Stack<SafeFileHandle>();
            try
            {
                foreach (string item in paths)
                {
                    // Hold real directories, from the volume root down, so a path
                    // in the user's Data folder cannot be redirected during UAC.
                    SafeFileHandle handle = CreateFile(item, 0x81, FileShare.ReadWrite, IntPtr.Zero,
                        FileMode.Open, 0x02200000, IntPtr.Zero);
                    if (handle.IsInvalid)
                    {
                        int error = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        throw new Win32Exception(error);
                    }
                    held.Push(handle);
                    RequirePlainPath(item);
                }
                return held;
            }
            catch
            {
                while (held.Count > 0) held.Pop().Dispose();
                throw;
            }
        }
    }
}
