using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace MedvedControl
{
    internal static class WindowsApplicationKeys
    {
        internal static bool Required(Version os) { return os.Major == 10 && os.Build < 22000; }

        internal static void Attach(Version os, Form window, Control view, Func<bool> acceptsKeys, Action<int> commandPressed)
        {
            if (!Required(os)) return;

            var held = new HashSet<Keys>();
            view.KeyDown += delegate(object sender, KeyEventArgs key) {
                if (key.Handled || key.Modifiers != Keys.None || !acceptsKeys()) return;
                int code = (int)key.KeyCode;
                if (code < (int)Keys.BrowserBack || code > (int)Keys.LaunchApplication2) return;

                if (held.Contains(key.KeyCode) && key.KeyCode != Keys.VolumeUp && key.KeyCode != Keys.VolumeDown) {
                    key.Handled = true;
                    return;
                }
                // VK_BROWSER_BACK..VK_LAUNCH_APP2 correspond to APPCOMMAND 1..18.
                int command = code - (int)Keys.BrowserBack + 1;
                held.Add(key.KeyCode);
                key.Handled = true;
                commandPressed(command);
            };
            view.KeyUp += delegate(object sender, KeyEventArgs key) {
                if (held.Remove(key.KeyCode)) key.Handled = true;
            };
            // A launched app can receive the release of the very key that opened it.
            EventHandler reset = delegate { held.Clear(); };
            view.LostFocus += reset;
            window.Deactivate += reset;
            view.Disposed += delegate { window.Deactivate -= reset; };
        }
    }
}
