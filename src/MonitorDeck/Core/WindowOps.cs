using System;
using System.Collections.Generic;
using System.Linq;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>Things you can do to a single window. All coordinates are physical pixels.</summary>
    public static class WindowOps
    {
        static readonly Dictionary<IntPtr, RECT> SpanRestore = new Dictionary<IntPtr, RECT>();
        static readonly HashSet<IntPtr> LayeredByUs = new HashSet<IntPtr>();

        public static void MoveToNextMonitor(IntPtr h) => MoveRelative(h, +1);
        public static void MoveToPreviousMonitor(IntPtr h) => MoveRelative(h, -1);

        static void MoveRelative(IntPtr h, int direction)
        {
            var all = Monitors.GetAll();
            if (all.Count < 2) return;
            var current = Monitors.FromWindow(h, all);
            MoveToMonitor(h, Monitors.Next(current, all, direction), all);
        }

        public static void MoveToMonitorNumber(IntPtr h, int number)
        {
            var all = Monitors.GetAll();
            if (number < 1 || number > all.Count) return;
            MoveToMonitor(h, all[number - 1], all);
        }

        /// <summary>Moves a window to another monitor, keeping its relative position and (where it fits) its size.</summary>
        public static void MoveToMonitor(IntPtr h, MonitorInfo target, List<MonitorInfo> all = null)
        {
            all ??= Monitors.GetAll();
            var src = Monitors.FromWindow(h, all);
            if (src == null || target == null || src.Handle == target.Handle) return;

            if (Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
            bool wasMaximized = Win32.IsZoomed(h);
            if (wasMaximized) Win32.ShowWindow(h, Win32.SW_RESTORE);

            var f = WindowUtil.GetFrame(h);
            var sw = src.WorkArea;
            var tw = target.WorkArea;
            int w = Math.Min(f.Width, tw.Width);
            int hgt = Math.Min(f.Height, tw.Height);
            double rx = sw.Width - f.Width > 0 ? (double)(f.Left - sw.Left) / (sw.Width - f.Width) : 0.5;
            double ry = sw.Height - f.Height > 0 ? (double)(f.Top - sw.Top) / (sw.Height - f.Height) : 0.5;
            rx = Math.Clamp(rx, 0, 1);
            ry = Math.Clamp(ry, 0, 1);
            int x = tw.Left + (int)Math.Round(rx * (tw.Width - w));
            int y = tw.Top + (int)Math.Round(ry * (tw.Height - hgt));

            WindowUtil.SetFrame(h, RECT.FromXYWH(x, y, w, hgt));
            if (wasMaximized) Win32.ShowWindow(h, Win32.SW_MAXIMIZE);
            SpanRestore.Remove(h);
        }

        /// <summary>Places the window at a fraction of its monitor's work area (0..1 values).</summary>
        public static void SnapFraction(IntPtr h, double fx, double fy, double fw, double fh)
        {
            var m = Monitors.FromWindow(h);
            if (m == null) return;
            if (Win32.IsZoomed(h) || Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
            var wa = m.WorkArea;
            int left = wa.Left + (int)Math.Round(wa.Width * fx);
            int top = wa.Top + (int)Math.Round(wa.Height * fy);
            int right = wa.Left + (int)Math.Round(wa.Width * (fx + fw));
            int bottom = wa.Top + (int)Math.Round(wa.Height * (fy + fh));
            WindowUtil.SetFrame(h, new RECT(left, top, right, bottom));
        }

        public static void Center(IntPtr h)
        {
            var m = Monitors.FromWindow(h);
            if (m == null) return;
            if (Win32.IsZoomed(h) || Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
            var f = WindowUtil.GetFrame(h);
            var wa = m.WorkArea;
            int w = Math.Min(f.Width, wa.Width), hgt = Math.Min(f.Height, wa.Height);
            WindowUtil.SetFrame(h, RECT.FromXYWH(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - hgt) / 2, w, hgt));
        }

        public static void ToggleMaximize(IntPtr h) => Win32.ShowWindow(h, Win32.IsZoomed(h) ? Win32.SW_RESTORE : Win32.SW_MAXIMIZE);
        public static void Minimize(IntPtr h) => Win32.ShowWindow(h, Win32.SW_MINIMIZE);
        public static void Close(IntPtr h)
        {
            var fx = App.CurrentEngine?.MinimizeFx;
            if (fx != null && fx.CloseOn) fx.CloseWindow(h); // takes its picture first, for the close effect
            else Win32.PostMessage(h, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        public static void ToggleTopmost(IntPtr h)
        {
            bool top = (Win32.GetExStyle(h) & Win32.WS_EX_TOPMOST) != 0;
            Win32.SetWindowPos(h, top ? Win32.HWND_NOTOPMOST : Win32.HWND_TOPMOST, 0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        }

        public static bool IsTopmost(IntPtr h) => (Win32.GetExStyle(h) & Win32.WS_EX_TOPMOST) != 0;

        /// <summary>Cycles opacity 100% → 80% → 60% → 40% → 100%.</summary>
        public static void CycleTransparency(IntPtr h)
        {
            long ex = Win32.GetExStyle(h);
            byte alpha = 255;
            if ((ex & Win32.WS_EX_LAYERED) != 0 && Win32.GetLayeredWindowAttributes(h, out _, out byte a, out uint flags) && (flags & Win32.LWA_ALPHA) != 0)
                alpha = a;

            byte next = alpha > 220 ? (byte)204 : alpha > 170 ? (byte)153 : alpha > 120 ? (byte)102 : (byte)255;
            if (next == 255)
            {
                if (LayeredByUs.Remove(h)) Win32.SetExStyle(h, ex & ~Win32.WS_EX_LAYERED);
                else Win32.SetLayeredWindowAttributes(h, 0, 255, Win32.LWA_ALPHA);
                return;
            }
            if ((ex & Win32.WS_EX_LAYERED) == 0)
            {
                Win32.SetExStyle(h, ex | Win32.WS_EX_LAYERED);
                LayeredByUs.Add(h);
            }
            Win32.SetLayeredWindowAttributes(h, 0, next, Win32.LWA_ALPHA);
        }

        /// <summary>Stretches a window across every monitor, or puts it back if it already is.</summary>
        public static void ToggleSpan(IntPtr h)
        {
            if (SpanRestore.TryGetValue(h, out var previous))
            {
                SpanRestore.Remove(h);
                WindowUtil.SetFrame(h, previous);
                return;
            }
            if (Win32.IsZoomed(h) || Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
            SpanRestore[h] = WindowUtil.GetFrame(h);
            WindowUtil.SetFrame(h, Monitors.WorkAreaUnion(Monitors.GetAll()));
        }

        public static void MinimizeOthersOnMonitor(IntPtr h)
        {
            var mon = Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST);
            foreach (var w in WindowUtil.GetAppWindows(false))
                if (w != h && !Win32.IsIconic(w) && Win32.MonitorFromWindow(w, Win32.MONITOR_DEFAULTTONEAREST) == mon)
                    Win32.ShowWindow(w, Win32.SW_MINIMIZE);
        }

        public static void MoveToPrimaryMonitor(IntPtr h)
        {
            var all = Monitors.GetAll();
            var p = all.FirstOrDefault(m => m.IsPrimary);
            if (p != null) MoveToMonitor(h, p, all);
        }

        public static void MoveToNextMonitorAndMaximize(IntPtr h)
        {
            MoveToNextMonitor(h);
            Win32.ShowWindow(h, Win32.SW_MAXIMIZE);
        }

        static readonly Dictionary<IntPtr, int> RolledUp = new Dictionary<IntPtr, int>();

        /// <summary>Shrinks a window to just its title bar, or rolls it back down.</summary>
        public static void ToggleRollup(IntPtr h)
        {
            var f = WindowUtil.GetFrame(h);
            if (RolledUp.Remove(h, out int height))
            {
                WindowUtil.SetFrame(h, RECT.FromXYWH(f.Left, f.Top, f.Width, height));
                return;
            }
            if (Win32.IsZoomed(h) || Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
            f = WindowUtil.GetFrame(h);
            RolledUp[h] = f.Height;
            double s = Win32.GetDpiForWindow(h) / 96.0;
            WindowUtil.SetFrame(h, RECT.FromXYWH(f.Left, f.Top, f.Width, (int)Math.Round(32 * (s > 0 ? s : 1))));
        }

        public static void SendToBack(IntPtr h) =>
            Win32.SetWindowPos(h, Win32.HWND_BOTTOM, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

        /// <summary>
        /// Places a window inside its monitor's usable area. Argument: "x, y, width, height", each in
        /// pixels or as a percentage, e.g. "0, 0, 50%, 100%" or "100, 100, 1280, 720".
        /// </summary>
        public static void SetPosition(IntPtr h, string arg)
        {
            var parts = (arg ?? "").Split(',', ';').Select(p => p.Trim()).ToArray();
            if (parts.Length != 4) return;
            var m = Monitors.FromWindow(h);
            if (m == null) return;
            var wa = m.WorkArea;
            int? Value(string s, int size)
            {
                if (s.EndsWith("%") && double.TryParse(s.TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double pct))
                    return (int)Math.Round(size * pct / 100);
                return int.TryParse(s, out int px) ? px : null;
            }
            var x = Value(parts[0], wa.Width); var y = Value(parts[1], wa.Height);
            var w = Value(parts[2], wa.Width); var hh = Value(parts[3], wa.Height);
            if (x == null || y == null || w == null || hh == null || w <= 0 || hh <= 0) return;
            if (Win32.IsZoomed(h) || Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
            WindowUtil.SetFrame(h, RECT.FromXYWH(wa.Left + x.Value, wa.Top + y.Value, w.Value, hh.Value));
        }

        /// <summary>Minimizes every window on the monitor the mouse is on.</summary>
        public static void MinimizeAllOnCursorMonitor()
        {
            var m = Monitors.FromCursor();
            if (m == null) return;
            foreach (var w in WindowUtil.GetAppWindows(false))
                if (!Win32.IsIconic(w) && Win32.MonitorFromWindow(w, Win32.MONITOR_DEFAULTTONEAREST) == m.Handle)
                    Win32.ShowWindow(w, Win32.SW_MINIMIZE);
        }

        /// <summary>Pulls every window from all monitors onto the monitor the mouse is on.</summary>
        public static void GatherAllToCursorMonitor()
        {
            var all = Monitors.GetAll();
            var m = Monitors.FromCursor(all);
            if (m == null) return;
            foreach (var w in WindowUtil.GetAppWindows(false))
                if (!Win32.IsIconic(w)) MoveToMonitor(w, m, all);
        }
    }
}
