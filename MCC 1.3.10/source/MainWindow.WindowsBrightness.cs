using System;
using System.Collections.Generic;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private void WindowsBrightnessFromUi(Dictionary<string, object> message)
        {
            long requestId, connection, value, revision;
            bool valid = RgbLevelNumber(message, "requestId", 1, int.MaxValue, out requestId) &
                RgbLevelNumber(message, "connection", 1, uint.MaxValue, out connection) &
                RgbLevelNumber(message, "value", 0, 100, out value) &
                RgbLevelNumber(message, "revision", 1, uint.MaxValue, out revision);
            int? actual = null;
            string error = null;
            try
            {
                if (!valid) throw new InvalidOperationException("Некорректный запрос яркости Windows.");
                if (Program.TestMode || closing || FirmwareBusy || serviceTransport == null ||
                    serviceDiscovery == null || windowsLightingSettings == null || lightingOperation != null)
                    throw new InvalidOperationException("Связь для регулировки Windows занята или недоступна.");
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
                actual = windowsLightingSettings.SetDeviceBrightness(selected, (int)value, (uint)revision);
            }
            catch (Exception ex) { error = ex.Message; }
            PublishWindowsBrightnessResult((int)requestId, (uint)connection, actual, error);
            PublishService();
        }

        private async void PublishWindowsBrightnessResult(int requestId, uint connection, int? value, string error)
        {
            if (closing || IsDisposed || web.CoreWebView2 == null) return;
            var result = new { requestId, connection, value,
                revision = windowsLightingSettings == null ? 0 : windowsLightingSettings.Revision,
                status = error == null ? "applied" : "error", error };
            try
            {
                await web.ExecuteScriptAsync("window.__nativeWindowsBrightnessResult&&window.__nativeWindowsBrightnessResult(" +
                    Program.Json.Serialize(result) + ")");
            }
            catch (Exception) { /* Closing the view does not repeat a system setting write. */ }
        }
    }
}
