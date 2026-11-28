using System;
using System.Collections.Generic;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private static bool WindowsAppearanceColor(Dictionary<string, object> message, string name,
                                                    bool required, out string color)
        {
            object value;
            color = null;
            if (!message.TryGetValue(name, out value) || value == null) return !required;
            if (!required || !(value is string)) return false;
            color = (string)value;
            if (color.Length != 7 || color[0] != '#') return false;
            for (int i = 1; i < color.Length; i++)
            {
                char c = color[i];
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F')) return false;
            }
            color = color.ToLowerInvariant();
            return true;
        }

        private static bool WindowsAppearanceSpeed(Dictionary<string, object> message, bool required,
                                                   out int? speed)
        {
            object value;
            speed = null;
            if (!message.TryGetValue("speed", out value) || value == null) return !required;
            long number;
            if (!required || !RgbLevelNumber(message, "speed", 1, 10, out number)) return false;
            speed = (int)number;
            return true;
        }

        private void WindowsAppearanceFromUi(Dictionary<string, object> message)
        {
            long requestId, connection, revision, fields, effect;
            bool valid = RgbLevelNumber(message, "requestId", 1, int.MaxValue, out requestId) &
                RgbLevelNumber(message, "connection", 1, uint.MaxValue, out connection) &
                RgbLevelNumber(message, "revision", 1, uint.MaxValue, out revision) &
                RgbLevelNumber(message, "fields", 1, 15, out fields) &
                RgbLevelNumber(message, "effect", 0, 6, out effect);
            string color, color2;
            valid = WindowsAppearanceColor(message, "color", (fields & 2) != 0, out color) &
                WindowsAppearanceColor(message, "color2", (fields & 4) != 0, out color2) & valid;
            int? speed;
            valid = WindowsAppearanceSpeed(message, (fields & 8) != 0, out speed) & valid;
            valid = valid && ((fields & 1) == 0 ? effect == 0 : effect != 3);
            string error = null;
            try
            {
                if (!valid) throw new InvalidOperationException("Некорректный запрос эффекта Windows.");
                if (Program.TestMode || closing || FirmwareBusy || serviceTransport == null ||
                    serviceDiscovery == null || windowsLightingSettings == null || lightingOperation != null)
                    throw new InvalidOperationException("Связь для настройки Windows занята или недоступна.");
                HidPresenceEntry selected = null;
                foreach (HidPresenceEntry entry in serviceDiscovery.Entries)
                {
                    if (entry.Target != 1) continue;
                    if (selected != null) throw new InvalidOperationException("Подключено несколько KD.");
                    selected = entry;
                }
                EventController controller = serviceTransport.Controller;
                if (selected == null || controller.Connection(selected.Path) != (uint)connection ||
                    !controller.Ready(selected.Path))
                    throw new InvalidOperationException("Подключение KD изменилось.");
                LightingStatus lighting = controller.LightingActual(selected.Path);
                if (lighting == null || !lighting.WindowsEnabled || controller.LightingPending(selected.Path))
                    throw new InvalidOperationException("Синхронизация KD с Windows не подтверждена.");
                windowsLightingSettings.SetDeviceAppearance(selected, (int)fields, (int)effect, color, color2, speed,
                                                           (uint)revision);
            }
            catch (Exception ex) { error = ex.Message; }
            WindowsLightingDeviceState actual = null;
            if (windowsLightingSettings != null)
            {
                foreach (WindowsLightingDeviceState state in windowsLightingSettings.States)
                {
                    if (state.target != "KD") continue;
                    if (actual != null) { actual = null; break; }
                    actual = state;
                }
            }
            PublishWindowsAppearanceResult((int)requestId, (uint)connection, actual, error);
            PublishService();
        }

        private async void PublishWindowsAppearanceResult(int requestId, uint connection,
                                                          WindowsLightingDeviceState actual, string error)
        {
            if (closing || IsDisposed || web.CoreWebView2 == null) return;
            var result = new { requestId, connection,
                revision = windowsLightingSettings == null ? 0 : windowsLightingSettings.Revision,
                status = error == null ? "applied" : "error", error,
                effect = actual == null ? (int?)null : actual.effect,
                color = actual == null ? null : actual.color,
                color2 = actual == null ? null : actual.color2,
                speed = actual == null ? (int?)null : actual.speed,
                speedKnown = actual != null && actual.speedKnown,
                speedError = actual == null ? null : actual.speedError,
                usesAccent = actual != null && actual.usesAccent };
            try
            {
                await web.ExecuteScriptAsync("window.__nativeWindowsAppearanceResult&&window.__nativeWindowsAppearanceResult(" +
                    Program.Json.Serialize(result) + ")");
            }
            catch (Exception) { /* Closing the view does not repeat a system setting write. */ }
        }
    }
}
