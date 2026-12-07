using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace MedvedControl
{
    internal static class WindowsMediaCommands
    {
        private static Task pendingMedia;
        private const int MediaTimeout = 1500;

        internal static async Task<bool> ExecuteAsync(int command)
        {
            if (command >= 8 && command <= 10) return WithDefaultEndpoint(volume => AdjustEndpoint(volume, command));
            if (command < 11 || command > 14) return false;
            if (Environment.OSVersion.Version.Build >= 17763) {
                bool? handled = await TryCurrentSessionAsync(command);
                if (handled.HasValue) return handled.Value;
            }
            return SendToOnlyClassicPlayer(command);
        }

        // Keep WinRT media types outside the entry point, including its async state machine.
        // Windows 10 before 1809 can still load the application and use its classic player.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static async Task<bool?> TryCurrentSessionAsync(int command)
        {
            CheckPreviousMediaOperation();
            GlobalSystemMediaTransportControlsSessionManager manager;
            try {
                manager = await WaitForMedia(GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(), MediaTimeout);
            } catch (UnauthorizedAccessException) { return null; }
            catch (COMException ex) {
                if (ex.ErrorCode == unchecked((int)0x80040154)) return null; // Runtime class unavailable.
                throw;
            }
            var session = manager.GetCurrentSession();
            if (session == null) return manager.GetSessions().Count == 0 ? (bool?)null : false;
            return await SessionCommand.SendAsync(session, command);
        }

        internal static void CheckPreviousMediaOperation()
        {
            var old = Volatile.Read(ref pendingMedia);
            if (old != null && !old.IsCompleted)
                throw new InvalidOperationException("Windows ещё обрабатывает предыдущую мультимедийную команду.");
        }

        private static void RememberTimeout(Task operation)
        {
            Interlocked.Exchange(ref pendingMedia, operation);
            operation.ContinueWith(completed => {
                if (completed.IsFaulted) GC.KeepAlive(completed.Exception);
                Interlocked.CompareExchange(ref pendingMedia, null, completed);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        internal static async Task<T> WaitForMedia<T>(Task<T> operation, int timeout)
        {
            if (!operation.IsCompleted) {
                using (var timer = new CancellationTokenSource()) {
                    await Task.WhenAny(operation, Task.Delay(timeout, timer.Token));
                    timer.Cancel();
                    if (!operation.IsCompleted) {
                        RememberTimeout(operation);
                        throw new TimeoutException("Windows не подтвердила мультимедийную команду за отведённое время.");
                    }
                }
            }
            return await operation;
        }

        internal static class SessionCommand
        {
            internal static Task<bool> SendAsync(GlobalSystemMediaTransportControlsSession session, int command)
            {
                var info = session.GetPlaybackInfo();
                if (info == null || info.Controls == null) return Task.FromResult(false);
                var controls = info.Controls;
                var buttons = new PlaybackButtons();
                if (controls.IsNextEnabled) buttons.Next = () => session.TrySkipNextAsync().AsTask();
                if (controls.IsPreviousEnabled) buttons.Previous = () => session.TrySkipPreviousAsync().AsTask();
                if (controls.IsStopEnabled) buttons.Stop = () => session.TryStopAsync().AsTask();
                if (controls.IsPlayPauseToggleEnabled) buttons.Toggle = () => session.TryTogglePlayPauseAsync().AsTask();
                if (controls.IsPlayEnabled) buttons.Play = () => session.TryPlayAsync().AsTask();
                if (controls.IsPauseEnabled) buttons.Pause = () => session.TryPauseAsync().AsTask();
                return buttons.Press(command, info.PlaybackStatus);
            }
        }

        internal sealed class PlaybackButtons
        {
            internal Func<Task<bool>> Next, Previous, Stop, Toggle, Play, Pause;
            internal Task<bool> Press(int command, GlobalSystemMediaTransportControlsSessionPlaybackStatus state)
            {
                Func<Task<bool>> button = null;
                switch (command) {
                    case 11: button = Next; break;
                    case 12: button = Previous; break;
                    case 13: button = Stop; break;
                    case 14:
                        button = Toggle;
                        if (button != null) break;
                        if (state == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) button = Pause;
                        if (state == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused ||
                            state == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped ||
                            state == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened) button = Play;
                        break;
                }
                return button == null ? Task.FromResult(false) : WaitForMedia(button(), MediaTimeout);
            }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, uint mask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice endpoint);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid iid, uint context, IntPtr parameters, out IEndpointVolume volume);
        }
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IEndpointVolume
        {
            void RegisterControlChangeNotify(IntPtr callback);
            void UnregisterControlChangeNotify(IntPtr callback);
            void GetChannelCount(out uint channels);
            void SetMasterVolumeLevel(float level, IntPtr context);
            void SetMasterVolumeLevelScalar(float level, IntPtr context);
            void GetMasterVolumeLevel(out float level);
            void GetMasterVolumeLevelScalar(out float level);
            void SetChannelVolumeLevel(uint channel, float level, IntPtr context);
            void SetChannelVolumeLevelScalar(uint channel, float level, IntPtr context);
            void GetChannelVolumeLevel(uint channel, out float level);
            void GetChannelVolumeLevelScalar(uint channel, out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
            void GetVolumeStepInfo(out uint step, out uint count);
            void VolumeStepUp(IntPtr context);
            void VolumeStepDown(IntPtr context);
        }

        internal static bool WithDefaultEndpoint(Action<IEndpointVolume> command)
        {
            var enumerator = (IDeviceEnumerator)new MMDeviceEnumerator();
            IDevice device = null;
            IEndpointVolume volume = null;
            try {
                // eRender/eConsole is the system's default output, even when a
                // separate default device is configured for communications.
                int hr = enumerator.GetDefaultAudioEndpoint(0, 0, out device);
                if (hr == unchecked((int)0x80070490)) return false;
                Marshal.ThrowExceptionForHR(hr);
                Guid iid = typeof(IEndpointVolume).GUID;
                device.Activate(ref iid, 23, IntPtr.Zero, out volume);
                command(volume);
                return true;
            } finally {
                if (volume != null) Marshal.ReleaseComObject(volume);
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        internal static void AdjustEndpoint(IEndpointVolume volume, int command)
        {
            bool muted;
            switch (command) {
                case 8:
                    volume.GetMute(out muted);
                    volume.SetMute(!muted, IntPtr.Zero);
                    break;
                case 9:
                    volume.VolumeStepDown(IntPtr.Zero);
                    break;
                case 10:
                    volume.VolumeStepUp(IntPtr.Zero);
                    volume.GetMute(out muted);
                    if (muted) volume.SetMute(false, IntPtr.Zero);
                    break;
                default: throw new ArgumentOutOfRangeException("command");
            }
        }

        private delegate bool EnumWindow(IntPtr window, IntPtr unused);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr source, IntPtr data, uint flags, uint timeout, out UIntPtr result);

        // Match a classic player's top-level window and executable. Generic Qt or
        // Chromium window classes alone also occur in applications unrelated to media.
        internal static bool IsClassicPlayer(string windowClass, string image)
        {
            switch (image.ToLowerInvariant()) {
                case "wmplayer": return windowClass == "WMPlayerApp";
                case "mpc-hc": case "mpc-hc64": return windowClass == "MediaPlayerClassicW";
                case "mpc-be": case "mpc-be64": return windowClass == "MPC-BE";
                case "vlc": return windowClass.StartsWith("Qt", StringComparison.Ordinal) &&
                                   windowClass.EndsWith("QWindowIcon", StringComparison.Ordinal);
                case "winamp": return windowClass == "Winamp v1.x";
                default: return false;
            }
        }

        private static bool SendToOnlyClassicPlayer(int command)
        {
            IntPtr target = IntPtr.Zero;
            int targetPid = 0;
            int currentPid;
            using (var current = Process.GetCurrentProcess()) currentPid = current.Id;
            bool completed = EnumWindows(delegate(IntPtr window, IntPtr unused) {
                if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero) return true; // GW_OWNER
                int pid;
                if (GetWindowThreadProcessId(window, out pid) == 0 || pid == currentPid) return true;
                var name = new StringBuilder(128);
                if (GetClassName(window, name, name.Capacity) == 0) return true;
                try {
                    using (var process = Process.GetProcessById(pid))
                        if (!IsClassicPlayer(name.ToString(), process.ProcessName)) return true;
                } catch (ArgumentException) { return true; }
                catch (InvalidOperationException) { return true; }
                catch (Win32Exception) { return true; }
                if (target != IntPtr.Zero) return false;
                target = window;
                targetPid = pid;
                return true;
            }, IntPtr.Zero);
            int livePid;
            return completed && target != IntPtr.Zero && GetWindowThreadProcessId(target, out livePid) != 0 &&
                   livePid == targetPid && SendClassicCommand(target, command);
        }

        internal static bool SendClassicCommand(IntPtr target, int command)
        {
            if (target == IntPtr.Zero || command < 11 || command > 14) return false;
            UIntPtr result;
            if (SendMessageTimeout(target, 0x0319, target, new IntPtr(command << 16), 0x22, 250, out result) == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Проигрыватель не подтвердил получение команды.");
            // A return of zero can mean that the player passed it to the shell.
            // Do not deliver a second copy, including on an uncertain timeout.
            if (result == UIntPtr.Zero)
                throw new InvalidOperationException("Проигрыватель не подтвердил обработку команды.");
            return true;
        }
    }
}
