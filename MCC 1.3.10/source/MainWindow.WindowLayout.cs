using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MedvedControl
{
    internal sealed class WindowLayout
    {
        internal readonly Rectangle Work;
        internal readonly int Dpi;
        internal readonly Size Preferred, Minimum;

        internal WindowLayout(Rectangle work, int dpi)
        {
            Work = work;
            Dpi = dpi;
            // 1152 x 720 at 1080p/100%. A restored-size window leaves at least
            // 16% of the smaller available dimension for the surrounding desktop.
            double desktopScale = Math.Min(work.Width / 1920.0, work.Height / 1040.0);
            double fit = 0.84 * Math.Min(work.Width / 1280.0, work.Height / 800.0);
            double scale = Math.Min(fit, Math.Max(0.90 * dpi / 96.0, desktopScale - 0.10));
            Preferred = Scaled(new Size(1280, 800), scale);
            Minimum = Scaled(new Size(960, 600), Math.Min(scale, dpi / 96.0));
        }

        internal static Size Scaled(Size size, double scale)
        {
            return new Size(Math.Max(1, (int)Math.Round(size.Width * scale)),
                            Math.Max(1, (int)Math.Round(size.Height * scale)));
        }

        internal Rectangle Fit(Point location, Size size)
        {
            size.Width = Math.Min(Work.Width, Math.Max(Minimum.Width, size.Width));
            size.Height = Math.Min(Work.Height, Math.Max(Minimum.Height, size.Height));
            int x = Math.Max(Work.Left, Math.Min(location.X, Work.Right - size.Width));
            int y = Math.Max(Work.Top, Math.Min(location.Y, Work.Bottom - size.Height));
            return new Rectangle(x, y, size.Width, size.Height);
        }

        internal Size Resize(Size old, Size reference)
        {
            return new Size((int)Math.Round(Math.Min(Work.Width, old.Width * (Preferred.Width / (double)reference.Width))),
                            (int)Math.Round(Math.Min(Work.Height, old.Height * (Preferred.Height / (double)reference.Height))));
        }

        internal Rectangle Restore(Rectangle old, Rectangle oldWork, Size reference)
        {
            Size size = Fit(Work.Location, Resize(old.Size, reference)).Size;
            double x = oldWork.Width > old.Width ? (old.X - oldWork.X) / (double)(oldWork.Width - old.Width) : 0.5;
            double y = oldWork.Height > old.Height ? (old.Y - oldWork.Y) / (double)(oldWork.Height - old.Height) : 0.5;
            return Fit(new Point(Work.X + (int)Math.Round((Work.Width - size.Width) * Math.Max(0, Math.Min(1, x))),
                                 Work.Y + (int)Math.Round((Work.Height - size.Height) * Math.Max(0, Math.Min(1, y)))), size);
        }

        internal Rectangle Centered()
        {
            return Fit(new Point(Work.X + (Work.Width - Preferred.Width) / 2,
                                 Work.Y + (Work.Height - Preferred.Height) / 2), Preferred);
        }

        internal Rectangle Legacy(Rectangle old)
        {
            if (!Work.IntersectsWith(old)) return Centered();
            if (old.Size != new Size(1280, 800)) return Fit(old.Location, old.Size);
            var origin = new Point(old.X + (old.Width - Preferred.Width) / 2, old.Y + (old.Height - Preferred.Height) / 2);
            return Fit(origin, Preferred);
        }

        internal static int Border(Size client)
        {
            return Math.Max(1, (int)Math.Round(6 * Math.Min(client.Width / 1280.0, client.Height / 800.0)));
        }

        internal static double Zoom(Size viewport, int dpi)
        {
            // WebView2 applies monitor DPI to the page after the browser zoom.
            // Exclude the native frame from both the viewport and reference size.
            double pixelsPerCssPixel = Math.Min(viewport.Width / 1268.0, viewport.Height / 788.0);
            return Math.Max(0.25, Math.Min(5.0, pixelsPerCssPixel * 96.0 / dpi));
        }
    }

    internal sealed partial class MainWindow
    {
        private WindowLayout normalLayout;
        private string normalMonitor;
        private bool changingLayout, movingWindow;

        private sealed class SavedWindow
        {
            public int x, y, width, height, workX, workY, workWidth, workHeight, referenceWidth, referenceHeight;
            public string monitor;
        }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

        private static int MonitorDpi(Screen screen)
        {
            uint x, y;
            var center = new Point(screen.Bounds.X + screen.Bounds.Width / 2, screen.Bounds.Y + screen.Bounds.Height / 2);
            try {
                if (GetDpiForMonitor(MonitorFromPoint(center, 2), 0, out x, out y) == 0 && x > 0) return (int)x;
            } catch (EntryPointNotFoundException) { } catch (DllNotFoundException) { }
            using (var desktop = Graphics.FromHwnd(IntPtr.Zero)) return (int)Math.Round(desktop.DpiX);
        }

        private void RestoreWindowPlacement(bool readSaved)
        {
            Screen screen = Screen.FromPoint(Cursor.Position);
            SavedWindow saved = null;
            if (readSaved && File.Exists(boundsFile)) {
                try { saved = Program.Json.Deserialize<SavedWindow>(LocalStorage.ReadSettingsText(boundsFile, 4096)); }
                catch (Exception) { /* Fall back to the current monitor for a damaged placement. */ }
            }
            if (saved != null && (saved.width <= 0 || saved.height <= 0 || saved.width > 65535 || saved.height > 65535 ||
                    Math.Abs((long)saved.x) > 1000000 || Math.Abs((long)saved.y) > 1000000)) saved = null;
            if (saved != null) {
                var match = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == saved.monitor);
                var old = new Rectangle(saved.x, saved.y, saved.width, saved.height);
                var nearest = Screen.FromRectangle(old);
                if (match != null) screen = match;
                else if (nearest.WorkingArea.IntersectsWith(old)) screen = nearest;
            }
            normalMonitor = screen.DeviceName;
            normalLayout = new WindowLayout(screen.WorkingArea, MonitorDpi(screen));
            Rectangle bounds = normalLayout.Centered();
            if (saved != null) {
                var old = new Rectangle(saved.x, saved.y, saved.width, saved.height);
                if (saved.referenceWidth >= 1 && saved.referenceWidth <= 65535 && saved.referenceHeight >= 1 && saved.referenceHeight <= 65535 &&
                    saved.workWidth > 0 && saved.workHeight > 0) {
                    bounds = normalLayout.Restore(old, new Rectangle(saved.workX, saved.workY, saved.workWidth, saved.workHeight),
                        new Size(saved.referenceWidth, saved.referenceHeight));
                } else {
                    // Legacy files have physical pixels only. Migrate the former
                    // default window to the monitor default and retain custom sizes.
                    bounds = normalLayout.Legacy(old);
                }
            }
            changingLayout = true;
            try {
                StartPosition = FormStartPosition.Manual;
                MinimumSize = normalLayout.Minimum;
                Bounds = bounds;
            } finally { changingLayout = false; }
        }

        private void SaveWindowPlacement()
        {
            Rectangle r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var screen = Screen.FromRectangle(r);
            var layout = new WindowLayout(screen.WorkingArea, MonitorDpi(screen));
            var saved = new SavedWindow { x = r.X, y = r.Y, width = r.Width, height = r.Height,
                workX = layout.Work.X, workY = layout.Work.Y, workWidth = layout.Work.Width, workHeight = layout.Work.Height,
                referenceWidth = layout.Preferred.Width, referenceHeight = layout.Preferred.Height, monitor = screen.DeviceName };
            File.WriteAllText(boundsFile, Program.Json.Serialize(saved));
        }

        private void AdaptToMonitor(Screen screen, Rectangle oldBounds, Point location, int dpi, bool fit)
        {
            if (WindowState != FormWindowState.Normal) return;
            if (screen.DeviceName != normalMonitor || screen.WorkingArea != normalLayout.Work || dpi > 0 && dpi != normalLayout.Dpi) {
                var next = new WindowLayout(screen.WorkingArea, dpi > 0 ? dpi : MonitorDpi(screen));
                Size size = next.Resize(oldBounds.Size, normalLayout.Preferred);
                normalMonitor = screen.DeviceName;
                normalLayout = next;
                MinimumSize = next.Minimum;
                var fitted = next.Fit(location, size);
                Bounds = movingWindow ? new Rectangle(location, fitted.Size) : fitted;
            } else if (fit) {
                Rectangle bounds = normalLayout.Fit(location, oldBounds.Size);
                if (bounds != Bounds) Bounds = bounds;
            }
        }

        private void UpdateInterfaceScale()
        {
            if (closing || WindowState == FormWindowState.Minimized || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            int border = WindowLayout.Border(ClientSize);
            if (Padding.All != border) Padding = new Padding(border);
            if (!interfaceUsable || web == null || !web.IsHandleCreated) return;
            int dpi = MonitorDpi(Screen.FromHandle(Handle));
            double zoom = WindowLayout.Zoom(DisplayRectangle.Size, dpi);
            try { if (Math.Abs(web.ZoomFactor - zoom) >= 0.001) web.ZoomFactor = zoom; }
            catch (InvalidOperationException error) { HandleInterfaceControlFailure(error); }
            catch (COMException error) { HandleInterfaceControlFailure(error); }
        }

        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo {
            public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
        }

        private void HandleWindowLayoutMessage(ref Message m)
        {
            const int getMinMax = 0x24, windowPosChanged = 0x47, dpiChanged = 0x2e0;
            const int enterSizeMove = 0x231, exitSizeMove = 0x232, displayChange = 0x7e, settingChange = 0x1a;
            if (m.Msg == getMinMax && normalLayout != null) {
                base.WndProc(ref m);
                var screen = Screen.FromHandle(m.HWnd);
                var limits = (MinMaxInfo)Marshal.PtrToStructure(m.LParam, typeof(MinMaxInfo));
                limits.MaxPosition = new Point(screen.WorkingArea.X - screen.Bounds.X, screen.WorkingArea.Y - screen.Bounds.Y);
                limits.MaxSize = new Point(screen.WorkingArea.Width, screen.WorkingArea.Height);
                Marshal.StructureToPtr(limits, m.LParam, false);
                return;
            }
            if (normalLayout == null || changingLayout) { base.WndProc(ref m); return; }
            if (m.Msg == enterSizeMove) movingWindow = true;
            if (m.Msg == exitSizeMove) movingWindow = false;
            bool desktopChanged = m.Msg == displayChange || m.Msg == settingChange && m.WParam.ToInt64() == 47; // SPI_SETWORKAREA
            if (m.Msg != dpiChanged && m.Msg != exitSizeMove && !desktopChanged && (m.Msg != windowPosChanged || movingWindow)) {
                base.WndProc(ref m);
                return;
            }
            changingLayout = true;
            try {
                Rectangle before = Bounds;
                base.WndProc(ref m);
                if (m.Msg == dpiChanged) {
                    var rect = (NativeRect)Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
                    var suggested = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
                    AdaptToMonitor(Screen.FromRectangle(suggested), before, suggested.Location, (int)(m.WParam.ToInt64() & 65535), !movingWindow);
                } else if (WindowState == FormWindowState.Normal) {
                    AdaptToMonitor(Screen.FromRectangle(Bounds), Bounds, Location, 0, desktopChanged || m.Msg == exitSizeMove);
                }
                if (m.Msg == dpiChanged || desktopChanged) UpdateInterfaceScale();
            } finally { changingLayout = false; }
        }
    }
}
