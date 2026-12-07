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
            object targetValue;
            string target = message.TryGetValue("target", out targetValue) ? targetValue as string : "KD";
            long requestId, connection, revision, fields, effect, epoch = 0;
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
            valid = valid && ((fields & 1) == 0 ? effect == 0 : effect != 3) &&
                (target == "KD" || target == "NUM" && RgbLevelNumber(message, "epoch", 1, uint.MaxValue, out epoch));
            string error = null;
            HidPresenceEntry selected = null;
            try
            {
                if (!valid) throw new InvalidOperationException("Некорректный запрос эффекта Windows.");
                if (Program.TestMode || closing || serviceSuspended || FirmwareBusy ||
                    windowsLightingSettings == null || lightingOperation != null)
                    throw new InvalidOperationException("Связь для настройки Windows занята или недоступна.");
                if (target == "NUM")
                {
                    CheckNumWindowsConnection((uint)connection);
                    var state = numWindowsActual;
                    if (numWindowsConnection != connection || state == null || !state.Supported || state.Epoch != epoch ||
                        firmwareNumStatus == null || firmwareNumStatus.Phase != "user")
                        throw new InvalidOperationException("Подключение NumPad изменилось.");
                    if (NumBackgroundBlocked || numWindowsOperation || !state.Preferred || !state.Allowed || state.Pending ||
                        NumWindowsPolicy(state) == null)
                        throw new InvalidOperationException("Синхронизация NumPad с Windows не подтверждена.");
                    selected = new HidPresenceEntry(state.ControlPath, 2, state.Container);
                }
                else
                {
                    var kd = serviceDiscovery == null ? null : serviceDiscovery.SingleTarget(1);
                    if (kd == null || serviceTransport == null || serviceTransport.Controller.Connection(kd.Path) != connection ||
                        !serviceTransport.Controller.Ready(kd.Path))
                        throw new InvalidOperationException("Подключение KD не подтверждено.");
                    EventController controller = serviceTransport.Controller;
                    LightingStatus lighting = controller.LightingActual(kd.Path);
                    if (lighting == null || !lighting.WindowsEnabled || controller.LightingPending(kd.Path) || KdPolicyGatePending)
                        throw new InvalidOperationException("Синхронизация KD с Windows не подтверждена.");
                    selected = kd;
                }
                windowsLightingSettings.SetDeviceAppearance(selected, (int)fields, (int)effect, color, color2, speed,
                                                           (uint)revision);
            }
            catch (Exception ex) { error = ex.Message; }
            var actual = selected == null ? null : windowsLightingSettings.SingleDeviceState(selected.Target, selected.ContainerId);
            PublishWindowsAppearanceResult(target, (int)requestId, (uint)connection, (uint)epoch, actual, error);
            PublishService();
        }

        private async void PublishWindowsAppearanceResult(string target, int requestId, uint connection, uint epoch,
                                                          WindowsLightingDeviceState actual, string error)
        {
            if (closing || IsDisposed || web.CoreWebView2 == null) return;
            var result = new { target, requestId, connection, epoch,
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
