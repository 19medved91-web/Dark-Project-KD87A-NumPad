using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.Firmware;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private NumInputState numInputActual;
        private bool numInputReadPending = true, numInputReadScheduled, numInputReadDeferred, numInputActive;
        private TaskCompletionSource<bool> numToggleIdle;

        private bool NumInputSettingsBusy {
            get { return numRgbOperation || numWindowsOperation || (serviceRgb != null && serviceRgb.Busy && !FirmwareBusy); }
        }

        private sealed class NumInputRequest
        {
            internal int Id, Fields;
            internal uint Connection, Epoch, Revision;
            internal bool InvertNumLock;
            internal byte[] Map;
        }
        private void NumInputHidChanged(string path)
        {
            if(!NumControlPath(path))return;
            // numRgbConnection is advanced by the existing NUM PnP hook first.
            InvalidateNumInputConnection();
        }
        private void InvalidateNumInputConnection()
        {
            numInputActual = null; numInputReadPending = true; numInputReadDeferred = false;
            PublishNumInputBackground(0, "connection", false, false, "Подключение NumPad изменилось.", numRgbConnection, null);
        }
        private async Task EnsureNumInputState()
        {
            if (closing || Program.TestMode || numInputActive) return;
            if (numInputActual != null && !numInputActual.Pending && numInputActual.Status == 0 && numInputActual.Error == 0) {
                await PublishNumInput(0, "read", true, false, null, numRgbConnection, numInputActual);
                return;
            }
            numInputReadPending = true;
            ScheduleNumInputRead();
        }
        private void ScheduleNumInputRead()
        {
            if (!numInputReadPending || numInputReadScheduled || NumBackgroundBlocked || firmwareNumCaptureBusy ||
                closing || Program.TestMode || firmwareNumStatus == null || firmwareNumStatus.Phase != "user" ||
                web == null || web.CoreWebView2 == null) return;
            numInputReadScheduled = true;
            try { BeginInvoke((Action)(async delegate {
                numInputReadScheduled = false;
                if (!numInputReadPending || closing || NumBackgroundBlocked || firmwareNumCaptureBusy ||
                    firmwareNumStatus == null || firmwareNumStatus.Phase != "user") return;
                numInputReadPending = false;
                await RunNumInput(0, "read", null);
            })); } catch (InvalidOperationException) { numInputReadScheduled = false; }
        }
        private void RetryNumInputAfterExternalCompletion()
        {
            // Only a new NUM operation/metadata completion consumes this flag.
            // The failed input read's own PublishFirmware must not retry itself.
            if (!numInputReadDeferred || closing || serviceSuspended) return;
            numInputReadDeferred = false; numInputReadPending = true;
            ScheduleNumInputRead();
        }
        private static NumInputRequest ParseNumInput(Dictionary<string, object> message, string operation)
        {
            if (operation != "read" && operation != "write" && operation != "toggle") throw new ArgumentException("Неизвестная операция настройки клавиш NUM.");
            var request = new NumInputRequest { Id = NumRgbInt(message, "requestId", 1, int.MaxValue),
                Connection = NumRgbUint(message, "connection", operation != "write") };
            if (operation == "read") return request;
            if (operation == "toggle") {
                request.Fields = 1;
                if (!message.ContainsKey("epoch") && !message.ContainsKey("invertNumLock")) return request;
                object desired;
                if (request.Connection == 0 || !message.TryGetValue("invertNumLock", out desired) || !(desired is bool))
                    throw new ArgumentException("Не подтверждено состояние инверсии NumLock.");
                request.Epoch = NumRgbUint(message, "epoch", false);
                request.InvertNumLock = (bool)desired;
                return request;
            }
            request.Epoch = NumRgbUint(message, "epoch", false);
            request.Revision = NumRgbUint(message, "revision", false);
            request.Fields = NumRgbInt(message, "fields", 1, 3);
            if ((request.Fields & 1) != 0) {
                object invert;
                if (!message.TryGetValue("invertNumLock", out invert) || !(invert is bool))
                    throw new ArgumentException("Некорректная инверсия индикатора NUM.");
                request.InvertNumLock = (bool)invert;
            }
            if ((request.Fields & 2) != 0) {
                request.Map = NumRgbByteList(message, "map", 21, 0, 255);
                foreach (byte code in request.Map) if (!NumInputState.ValidTarget(code, true))
                    throw new ArgumentException("Недопустимое назначение клавиши NUM.");
            }
            return request;
        }
        private async Task NumInputFromUi(Dictionary<string, object> message, string operation)
        {
            if (Program.TestMode || closing) return;
            NumInputRequest request = null; string error = null;
            try { request = ParseNumInput(message, operation); }
            catch (Exception ex) { error = ex.Message; }
            if (error != null) {
                object raw; int id = message.TryGetValue("requestId", out raw) && raw is int ? (int)raw : 0;
                await PublishNumInput(id, operation, false, false, error, numRgbConnection, null); return;
            }
            if (operation == "toggle" && request.Connection == 0) request.Connection = numRgbConnection;
            if (operation == "toggle" && NumInputSettingsBusy && !rgbSaveWaitingForNum) {
                var idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                numToggleIdle = idle;
                rgbSaveWaitingForNum = true;
                try {
                    if (await Task.WhenAny(idle.Task, Task.Delay(12000)) != idle.Task) {
                        await PublishNumInput(request.Id, operation, false, false,
                            "Настройка подсветки ещё выполняется. Повторите переключение NumLock.", request.Connection, numInputActual);
                        return;
                    }
                } finally { numToggleIdle = null; rgbSaveWaitingForNum = false; }
                if (closing) return;
            } else if (request.Fields == 1) {
                var background = PendingNumBackgroundOperation();
                if (background != null) {
                    try { await background; }
                    finally { rgbSaveWaitingForNum = false; }
                    if (closing) return;
                }
            }
            await RunNumInput(request.Id, operation, request);
        }
        private async Task RunNumInput(int id, string operation, NumInputRequest request)
        {
            uint connection = numRgbConnection;
            if (NumBackgroundBlocked) {
                if (id == 0) { numInputReadPending = true; return; }
                await PublishNumInput(id, operation, false, false, "Дождитесь завершения операции с устройством.", connection, numInputActual); return;
            }
            if (request != null && request.Connection != 0 && request.Connection != connection) {
                await PublishNumInput(id, operation, false, false, "Подключение NumPad изменилось.", connection, null); return;
            }
            NumInputState expected = numInputActual;
            if (operation == "write" && (request == null || expected == null || !expected.Supported ||
                expected.Epoch != request.Epoch || expected.Revision != request.Revision)) {
                await PublishNumInput(id, operation, false, false, "Прочитайте актуальные настройки клавиш NumPad перед изменением.", connection, null); return;
            }
            if (operation == "read") { numInputReadPending = false; numInputReadDeferred = false; }
            var worker = new NumRomWorker(); var cancellation = new CancellationTokenSource();
            firmwareNumWorker = worker; firmwareNumCancellation = cancellation; numRgbOperation = true; numInputActive = true;
            if(id==0)numBackgroundOperation=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            NumInputState result = null; string error = null;
            try {
                if (firmwareNumCaptureCancellation != null) firmwareNumCaptureCancellation.Cancel();
                await firmwareNumCaptureTask;
                await PublishFirmware();
                cancellation.Token.ThrowIfCancellationRequested();
                PublishNumInputBackground(id, operation, true, true, null, connection, expected);
                if (operation == "read") result = await worker.ReadInputConfig(cancellation.Token);
                else if (operation == "toggle") {
                    result = await ToggleNumLock(worker, request, connection, cancellation.Token);
                    if (!result.Supported) error = result.Message;
                }
                else result = await worker.WriteInputConfig(request.Fields, request.InvertNumLock, request.Map,
                    request.Epoch, request.Revision, expected, cancellation.Token);
                if (connection != numRgbConnection) throw new IOException("Подключение NumPad изменилось во время настройки клавиш.");
                numInputActual = result; numInputReadPending = false;
                if (result != null && result.Supported && (result.Status != 0 || result.Error != 0))
                    error = String.IsNullOrEmpty(result.Message) ? "NUM не подтвердил сохранение настройки клавиш." : result.Message;
            } catch (OperationCanceledException) { error = "Настройка клавиш NumPad остановлена."; numInputActual = null; }
            catch (Exception ex) { error = ex.Message; numInputActual = null; }
            finally {
                worker.Dispose(); cancellation.Dispose();
                if (firmwareNumWorker == worker) { firmwareNumWorker = null; firmwareNumCancellation = null; }
                numRgbOperation = false; numInputActive = false;
                if(id==0)CompleteNumBackgroundOperation();
                ResumeNumBrightnessSync();
            }
            if (operation == "read") numInputReadDeferred = error != null;
            if (operation == "write" && result == null) numInputReadPending = true;
            if (!closing) {
                await PublishNumInput(id, operation, error == null, false, error, connection, result);
                await PublishFirmware(); PublishService();
            }
        }
        private async Task<NumInputState> ToggleNumLock(NumRomWorker worker, NumInputRequest request, uint connection, CancellationToken token)
        {
            var before = await worker.ReadInputConfig(token);
            if (numRgbConnection != connection || request.Epoch != 0 && before.Supported && before.Epoch != request.Epoch)
                throw new IOException("Подключение NumPad изменилось. Нажмите переключатель ещё раз.");
            if (!before.Supported || before.Status != 0 || before.Error != 0) return before;
            bool desired = request.Epoch == 0 ? !before.InvertNumLock : request.InvertNumLock;
            var written = await worker.WriteInputConfig(1, desired, null, before.Epoch, before.Revision, before, token);
            if (!written.Supported || written.Status != 0 || written.Error != 0) return written;
            if (numRgbConnection != connection) throw new IOException("Подключение NumPad изменилось.");
            var confirmed = await worker.ReadInputConfig(token);
            if (!confirmed.Supported || confirmed.Status != 0 || confirmed.Error != 0) return confirmed;
            if (!String.Equals(confirmed.ControlPath, before.ControlPath, StringComparison.OrdinalIgnoreCase) ||
                confirmed.Epoch != before.Epoch || confirmed.Pending || confirmed.InvertNumLock != desired)
                throw new IOException("NumPad не подтвердил новое состояние инверсии NumLock при чтении.");
            return confirmed;
        }
        private async void PublishNumInputBackground(int id, string operation, bool ok, bool pending,
            string error, uint connection, NumInputState state)
        { await PublishNumInput(id, operation, ok, pending, error, connection, state); }
        private async Task PublishNumInput(int id, string operation, bool ok, bool pending,
            string error, uint connection, NumInputState state)
        {
            if (!closing && !serviceSuspended && firmwareNumCaptureDirty) StartNumFirmwareCapture();
            if (closing || IsDisposed || web == null || web.CoreWebView2 == null) return;
            var envelope = new { requestId = id, operation = operation, ok = ok, pending = pending,
                error = error, connection = connection, state = state };
            try { await web.ExecuteScriptAsync("window.__nativeNumInputState&&window.__nativeNumInputState(" + Program.Json.Serialize(envelope) + ")"); }
            catch (Exception) { }
        }
    }
}
