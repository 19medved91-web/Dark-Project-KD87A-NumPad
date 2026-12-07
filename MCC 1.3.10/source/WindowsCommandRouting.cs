using System;
using System.Collections.Generic;

namespace MedvedControl
{
    // One press can reach the form through the HID report, WebView2 and WM_APPCOMMAND.
    // Keep individual presses so two quick presses from the same source remain distinct.
    internal sealed class WindowsCommandRouting
    {
        [Flags] internal enum Source { Raw = 1, View = 2, Native = 4 }
        private sealed class Press
        {
            public int Command;
            public Source Seen;
            public long Time;
            public bool Sent;
        }

        private const int RawDelay = 80, MatchWindow = 250;
        private readonly List<Press> recent = new List<Press>();
        private readonly Func<bool> active;
        private readonly Action<int> dispatch;
        private readonly Func<long> milliseconds;

        internal WindowsCommandRouting(Func<bool> active, Action<int> dispatch, Func<long> milliseconds)
        {
            this.active = active;
            this.dispatch = dispatch;
            this.milliseconds = milliseconds;
        }

        internal bool Observe(int command, Source source)
        {
            if (command < 1 || command > 18) return false;
            long now = milliseconds();
            recent.RemoveAll(p => p.Sent && now - p.Time > MatchWindow);
            if (!active()) return false;
            var press = recent.Find(p => p.Command == command && (p.Seen & source) == 0 &&
                                         now - p.Time <= MatchWindow);
            if (press == null) {
                press = new Press { Command = command, Time = now };
                recent.Add(press);
            }
            press.Seen |= source;
            if (!press.Sent && source != Source.Raw) Send(press);
            return true;
        }

        private void Send(Press press)
        {
            press.Sent = true;
            dispatch(press.Command);
        }

        internal int NextRawDelay()
        {
            var first = recent.Find(p => !p.Sent);
            return first == null ? 0 : (int)Math.Max(1L, first.Time + RawDelay - milliseconds());
        }

        internal void FlushRaw()
        {
            if (!active()) { CancelPending(); return; }
            long now = milliseconds();
            foreach (var press in recent)
                if (!press.Sent && now - press.Time >= RawDelay) Send(press);
        }

        internal void CancelPending() { recent.Clear(); }
    }
}
