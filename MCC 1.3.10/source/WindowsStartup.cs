using System;
using System.IO;
using Microsoft.Win32;

namespace MedvedControl
{
    internal sealed class StartupStatus
    {
        internal readonly bool Enabled;
        internal readonly string Error;
        internal StartupStatus(bool enabled, string error) { Enabled = enabled; Error = error; }
    }
    internal static class WindowsStartup
    {
        // Stable identity across numbered releases; Windows lists this Run entry in Startup apps.
        internal const string RunName = "MEDVEDControlCenter";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        internal static string Command(string executable)
        {
            if (String.IsNullOrWhiteSpace(executable) || !Path.IsPathRooted(executable) ||
                executable.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("Некорректный путь программы.");
            string command = "\"" + Path.GetFullPath(executable) + "\" --startup";
            if (command.Length > 260) throw new ArgumentException("Путь программы слишком длинный для автозапуска Windows.");
            return command;
        }
        internal static bool Matches(object value, string executable)
        {
            return String.Equals(value as string, Command(executable), StringComparison.OrdinalIgnoreCase);
        }
        // Compatibility read only: never infer permission from malformed/unknown approval data.
        // Enabling startup changes only this application's Run and approval entries.
        internal static bool ApprovalAllows(object value)
        {
            if (value == null) return true;
            byte[] bytes = value as byte[];
            if (bytes == null || bytes.Length != 12 || (bytes[0] != 0 && bytes[0] != 2)) return false;
            for (int i = 1; i < bytes.Length; i++) if (bytes[i] != 0) return false;
            return true;
        }
        internal static StartupStatus Read(string executable)
        {
            try
            {
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    object value = run == null ? null : run.GetValue(RunName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (value == null) return new StartupStatus(false, null);
                    if (!Matches(value, executable)) return new StartupStatus(false, "Автозапуск указывает на другую версию. Включите его для этой программы.");
                }
                using (RegistryKey approval = Registry.CurrentUser.OpenSubKey(ApprovalKey))
                {
                    if (!ApprovalAllows(approval == null ? null : approval.GetValue(RunName)))
                        return new StartupStatus(false, "Автозапуск отключён или не подтверждён Windows. Проверьте «Автозагрузка приложений» в диспетчере задач.");
                }
                return new StartupStatus(true, null);
            }
            catch (Exception ex) { return new StartupStatus(false, "Не удалось проверить автозапуск: " + ex.Message); }
        }
#if SERVER_UPDATE
        internal static void InitializeReleaseDefault(string executable, string dataRoot)
        {
            try
            {
                string sid;
                using (var user = System.Security.Principal.WindowsIdentity.GetCurrent())
                    sid = user.User.Value;
                string marker = SoftwareUpdates.FilePath(dataRoot, "Updates/startup-" + sid + ".done");
                Directory.CreateDirectory(Path.GetDirectoryName(marker));
                using (var stamp = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    if (stamp.ReadByte() == 1) return;
                    if (!Read(executable).Enabled)
                    {
                        StartupStatus status = Set(executable, true);
                        if (status.Error != null) MainWindow.LogWindowError("Автозапуск после установки", new IOException(status.Error));
                    }
                    stamp.Position = 0;
                    stamp.WriteByte(1);
                    stamp.Flush(true);
                }
            }
            catch (Exception ex) { MainWindow.LogWindowError("Автозапуск после установки", ex); }
        }
#endif
        internal static StartupStatus Set(string executable, bool enabled)
        {
            string error = null;
            try
            {
                string command = Command(executable);
                using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (run == null) throw new IOException("Нет доступа к настройке Windows.");
                    if (enabled) run.SetValue(RunName, command, RegistryValueKind.String);
                    else run.DeleteValue(RunName, false);
                }
                // Clear only our approval value when applying the requested startup setting.
                using (RegistryKey approval = Registry.CurrentUser.OpenSubKey(ApprovalKey, true))
                    if (approval != null) approval.DeleteValue(RunName, false);
            }
            catch (Exception ex) { error = "Не удалось изменить автозапуск: " + ex.Message; }
            StartupStatus actual = Read(executable);
            return new StartupStatus(actual.Enabled, error ?? actual.Error ??
                (actual.Enabled == enabled ? null : "Windows не сохранила настройку автозапуска."));
        }
    }
}
