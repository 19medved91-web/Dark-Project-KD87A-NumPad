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
        internal const string ProvisionGameDirectoryArgument = "--provision-game-directory";
        internal const string ProvisionFirmwareDirectoryArgument = "--provision-firmware-directory";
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

        private static void InstallWithPermission(SoftwareUpdatePlan plan)
        {
            string executable = SoftwareUpdates.FilePath(plan.StageRoot, plan.Manifest.executable);
            string manifest = SoftwareUpdates.FilePath(plan.StageRoot, "update.json");
            string configuration = executable + ".config";
            var held = HoldDirectories(plan.StageRoot);
            try
            {
                // Windows explicitly elevates the verified release executable.
                // Reserve its runtime configuration before launch and hold all three files.
                const string emptyConfiguration = "<configuration />";
                foreach (string item in Directory.EnumerateFileSystemEntries(plan.StageRoot))
                    if (!Same(item, executable) && !Same(item, manifest) &&
                        Path.GetFileName(item) != "Resources" && Path.GetFileName(item) != "WEBVIEW2_LICENSE.txt")
                        throw new IOException("В папке обновления есть посторонние файлы.");
                WriteNew(configuration, emptyConfiguration);
                using (var image = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var metadata = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var runtime = new FileStream(configuration, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (runtime.Length != emptyConfiguration.Length || File.ReadAllText(configuration, Utf8) != emptyConfiguration ||
                        metadata.Length > 1024 * 1024 || File.ReadAllText(manifest, Utf8) != Serializer().Serialize(plan.Manifest))
                        throw new IOException("Локальные данные обновления изменились.");
                    SoftwareUpdates.VerifyPayload(plan.StageRoot, plan.Manifest, CancellationToken.None);
                    var info = new ProcessStartInfo(executable,
                        InstallReleaseArgument + " " + Quote(plan.SourceExecutable) + " " + plan.SourceSha256)
                    {
                        UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    try
                    {
                        using (Process installer = Process.Start(info))
                        {
                            if (installer == null) throw new IOException("Windows не запустила обновление.");
                            installer.WaitForExit();
                            if (installer.ExitCode != 0) throw new IOException("Локальная установка с правами администратора не завершена.");
                        }
                    }
                    catch (Win32Exception error)
                    {
                        if (error.NativeErrorCode == 1223)
                            throw new OperationCanceledException("Разрешение Windows не подтверждено.", error);
                        throw;
                    }
                }
            }
            finally
            {
                while (held.Count > 0) held.Pop().Dispose();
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
