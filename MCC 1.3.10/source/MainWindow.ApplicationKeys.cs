using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private WindowsCommandRouting windowsCommands;
        private Timer pendingWindowsCommand;
        private int commandFocusGeneration;
        private readonly Queue<KeyValuePair<int, int>> queuedWindowsCommands = new Queue<KeyValuePair<int, int>>();
        private bool dispatchingWindowsCommands;
        private const int WmAppCommand = 0x0319;

        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);

        private bool AcceptsWindowsCommands()
        {
            if (!interfaceUsable || closing || exitAccepted || sessionEnding || softwareUpdateRecording ||
                !Visible || !Enabled || !IsHandleCreated || WindowState == FormWindowState.Minimized) return false;
            IntPtr foreground = GetForegroundWindow();
            return foreground == Handle || IsChild(Handle, foreground);
        }

        private Action<int, bool> InitializeWindowsCommands()
        {
            if (!WindowsApplicationKeys.Required(Environment.OSVersion.Version)) return null;
            var elapsed = Stopwatch.StartNew();
            windowsCommands = new WindowsCommandRouting(AcceptsWindowsCommands, QueueSystemCommand, () => elapsed.ElapsedMilliseconds);
            pendingWindowsCommand = new Timer();
            pendingWindowsCommand.Tick += delegate {
                pendingWindowsCommand.Stop();
                windowsCommands.FlushRaw();
                ScheduleRawCommand();
            };
            Deactivate += delegate {
                commandFocusGeneration++;
                pendingWindowsCommand.Stop();
                windowsCommands.CancelPending();
            };
            Disposed += delegate { pendingWindowsCommand.Dispose(); };
            return delegate(int command, bool down) {
                if (down && ModifierKeys == Keys.None && windowsCommands.Observe(command, WindowsCommandRouting.Source.Raw))
                    ScheduleRawCommand();
            };
        }

        private void ScheduleRawCommand()
        {
            if (pendingWindowsCommand.Enabled) return;
            int delay = windowsCommands.NextRawDelay();
            if (delay == 0) return;
            pendingWindowsCommand.Interval = delay;
            pendingWindowsCommand.Start();
        }

        private bool HandleNativeApplicationCommand(ref Message message)
        {
            if (windowsCommands == null || message.Msg != WmAppCommand || message.HWnd != Handle) return false;
            long data = message.LParam.ToInt64();
            // Mouse navigation buttons and modified shortcuts retain their ordinary window behavior.
            if ((data & 0x80000000L) != 0 || (data & 0xffffL) != 0 ||
                (message.WParam != Handle && !IsChild(Handle, message.WParam))) return false;
            if (!windowsCommands.Observe((int)((data >> 16) & 0xfff), WindowsCommandRouting.Source.Native)) return false;
            message.Result = new IntPtr(1);
            return true;
        }

        private void QueueSystemCommand(int command)
        {
            queuedWindowsCommands.Enqueue(new KeyValuePair<int, int>(commandFocusGeneration, command));
            if (dispatchingWindowsCommands) return;
            dispatchingWindowsCommands = true;
            // Leave the input callback. Complete each action before starting the next one.
            BeginInvoke((Action)DispatchWindowsCommands);
        }

        private async void DispatchWindowsCommands()
        {
            try {
                while (queuedWindowsCommands.Count != 0) {
                    var item = queuedWindowsCommands.Dequeue();
                    int command = item.Value;
                    Func<bool> canAct = () => item.Key == commandFocusGeneration && AcceptsWindowsCommands();
                    if (!canAct()) continue;
                    try {
                        bool completed = await ExecuteWindowsCommand(command, canAct);
                        if (!completed && canAct())
                            ShowCommandError("windowsCommand", new InvalidOperationException(MissingCommandTarget(command)));
                    } catch (Exception error) {
                        LogWindowError("Команда Windows " + command, error);
                        if (canAct()) ShowCommandError("windowsCommand", error);
                    }
                }
            } finally { dispatchingWindowsCommands = false; }
        }

        private async Task<bool> ExecuteWindowsCommand(int command, Func<bool> canAct)
        {
            if (command <= 7) return await WindowsBrowserCommands.ExecuteAsync(command, Handle, canAct);
            if (command <= 14) return await WindowsMediaCommands.ExecuteAsync(command);
            if (command <= 17) return WindowsLaunchCommands.Execute(command);
            try {
                LaunchWindowsCalculator();
            } catch (Win32Exception error) {
                LogWindowError("Запуск калькулятора Windows", error);
                var native = Message.Create(Handle, WmAppCommand, Handle, new IntPtr(18 << 16));
                DefWndProc(ref native);
            }
            return true;
        }

        private static string MissingCommandTarget(int command)
        {
            if (command <= 7) return "Не удалось передать команду браузеру.";
            if (command <= 10) return "Недоступно устройство вывода звука Windows.";
            if (command <= 14) return "Нет проигрывателя, готового выполнить эту команду.";
            if (command == 15) return "Не удалось открыть почтовое приложение по умолчанию.";
            if (command == 16) return "Не удалось открыть медиаплеер по умолчанию.";
            return "Не удалось открыть «Этот компьютер».";
        }

        private static void LaunchWindowsCalculator()
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "calc.exe")) {
                UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory
            };
            using (Process.Start(start)) { }
        }
    }
}
