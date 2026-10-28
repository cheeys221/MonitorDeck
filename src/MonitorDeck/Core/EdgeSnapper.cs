using System;
using System.Collections.Generic;
using System.Linq;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>When you finish dragging or resizing a window near an edge, lines it up exactly.</summary>
    public sealed class EdgeSnapper
    {
        readonly Dictionary<IntPtr, RECT> _start = new Dictionary<IntPtr, RECT>();
        public SnapSettings Settings { get; set; }

        public void OnMoveSizeStart(IntPtr h)
        {
            if (Settings?.Enabled != true) return;
            _start[h] = WindowUtil.GetFrame(h);
        }

        public void OnMoveSizeEnd(IntPtr h)
        {
            if (!_start.Remove(h, out var before)) return;
            if (Settings?.Enabled != true || Win32.IsZoomed(h) || Win32.IsIconic(h)) return;
            // Holding Shift while letting go skips snapping this once.
            if (Settings.ShiftSkips && (Win32.GetAsyncKeyState(Win32.VK_SHIFT) & 0x8000) != 0) return;
            var process = WindowUtil.GetProcessName(h);
            if ((Settings.ExcludedProcesses ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase))
                .Any(x => string.Equals(x, process, StringComparison.OrdinalIgnoreCase))) return;

            var f = WindowUtil.GetFrame(h);
            int t = Math.Max(1, Settings.Distance);
            var xs = new List<int>();
            var ys = new List<int>();

            foreach (var m in Monitors.GetAll())
            {
                xs.Add(m.WorkArea.Left); xs.Add(m.WorkArea.Right);
                ys.Add(m.WorkArea.Top); ys.Add(m.WorkArea.Bottom);
            }

            if (Settings.SnapToWindows)
            {
                foreach (var w in WindowUtil.GetAppWindows(true))
                {
                    if (w == h || Win32.IsIconic(w) || Win32.IsZoomed(w)) continue;
                    var o = WindowUtil.GetFrame(w);
                    bool verticalOverlap = o.Top < f.Bottom + t && o.Bottom > f.Top - t;
                    bool horizontalOverlap = o.Left < f.Right + t && o.Right > f.Left - t;
                    if (verticalOverlap) { xs.Add(o.Left); xs.Add(o.Right); }
                    if (horizontalOverlap) { ys.Add(o.Top); ys.Add(o.Bottom); }
                }
            }

            var r = f;
            bool resized = f.Width != before.Width || f.Height != before.Height;
            if (!resized)
            {
                int dx = Best(xs, t, f.Left, f.Right);
                int dy = Best(ys, t, f.Top, f.Bottom);
                if (dx == 0 && dy == 0) return;
                r = RECT.FromXYWH(f.Left + dx, f.Top + dy, f.Width, f.Height);
            }
            else
            {
                // Only snap the edges the user actually dragged.
                if (f.Left != before.Left) r.Left += Nearest(xs, t, f.Left) ?? 0;
                if (f.Right != before.Right) r.Right += Nearest(xs, t, f.Right) ?? 0;
                if (f.Top != before.Top) r.Top += Nearest(ys, t, f.Top) ?? 0;
                if (f.Bottom != before.Bottom) r.Bottom += Nearest(ys, t, f.Bottom) ?? 0;
                if (r.SameAs(f) || r.Width < 50 || r.Height < 30) return;
            }
            WindowUtil.SetFrame(h, r);
        }

        static int? Nearest(List<int> lines, int threshold, int value)
        {
            int? best = null;
            foreach (var line in lines)
            {
                int d = line - value;
                if (Math.Abs(d) <= threshold && (best == null || Math.Abs(d) < Math.Abs(best.Value))) best = d;
            }
            return best;
        }

        static int Best(List<int> lines, int threshold, int a, int b)
        {
            var d1 = Nearest(lines, threshold, a);
            var d2 = Nearest(lines, threshold, b);
            if (d1 == null) return d2 ?? 0;
            if (d2 == null) return d1.Value;
            return Math.Abs(d1.Value) <= Math.Abs(d2.Value) ? d1.Value : d2.Value;
        }
    }
}
