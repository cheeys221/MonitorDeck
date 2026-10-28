using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Custom minimize animations. When a window starts to minimize, its last picture (a live DWM thumbnail, so it's
    /// the real window content) is drawn on a see-through overlay and animated into the window's taskbar button.
    /// Genie draws the window as thin strips that bend into a funnel and slide into the button, like macOS.
    /// Windows' own minimize animation is switched off while one of these is chosen (and put back afterwards),
    /// otherwise both would play at once.
    /// </summary>
    public sealed class MinimizeEffects : IDisposable
    {
        public static readonly string[] Styles = { "Off", "Genie", "Scale", "Fade", "Drop" };

        readonly Engine _engine;
        string _style = "Off";
        double _speed = 1;
        int? _windowsAnimation; // what Windows had before we turned its animation off
        FxOverlay _overlay;
        readonly List<Anim> _anims = new List<Anim>();
        bool _rendering;

        public MinimizeEffects(Engine engine) { _engine = engine; }

        public bool IsOn => _style != "Off";

        public void Configure(WindowLookSettings s)
        {
            _style = Styles.Contains(s?.MinimizeEffect) ? s.MinimizeEffect : "Off";
            _speed = Math.Clamp((s?.MinimizeSpeed ?? 100) / 100.0, 0.25, 4);
            SetWindowsAnimation(!IsOn);
        }

        // ---------------- Windows' own animation ----------------

        [StructLayout(LayoutKind.Sequential)]
        struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }

        [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, uint param, ref ANIMATIONINFO info, int flags);
        const int SPI_GETANIMATION = 0x48, SPI_SETANIMATION = 0x49, SPIF_SENDCHANGE = 0x2;

        /// <summary>
        /// Turns Windows' minimize/maximize animation off while ours runs, and back to how it was otherwise. Not saved to
        /// the registry, so it can never stay off after a restart.
        /// </summary>
        /// <summary>
        /// Remembers on disk what Windows' animation setting was, so it's put back even if MonitorDeck was closed
        /// without a chance to tidy up (a crash or Task Manager): the next start sees the note and restores it.
        /// </summary>
        static string NoteFile => System.IO.Path.Combine(AppPaths.DataDir, "windows-minimize-animation.txt");

        void SetWindowsAnimation(bool windowsOwn)
        {
            try
            {
                var info = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>() };
                if (_windowsAnimation == null && System.IO.File.Exists(NoteFile) && int.TryParse(System.IO.File.ReadAllText(NoteFile).Trim(), out var noted))
                    _windowsAnimation = noted; // left over from a run that didn't get to put it back
                if (!windowsOwn)
                {
                    if (_windowsAnimation == null && SystemParametersInfo(SPI_GETANIMATION, info.cbSize, ref info, 0))
                    {
                        _windowsAnimation = info.iMinAnimate;
                        System.IO.File.WriteAllText(NoteFile, info.iMinAnimate.ToString());
                    }
                    info.iMinAnimate = 0;
                    SystemParametersInfo(SPI_SETANIMATION, info.cbSize, ref info, SPIF_SENDCHANGE);
                }
                else if (_windowsAnimation != null)
                {
                    info.iMinAnimate = _windowsAnimation.Value;
                    SystemParametersInfo(SPI_SETANIMATION, info.cbSize, ref info, SPIF_SENDCHANGE);
                    _windowsAnimation = null;
                    try { System.IO.File.Delete(NoteFile); } catch { }
                }
            }
            catch (Exception ex) { Log.Error(ex, "Minimize animation setting"); }
        }

        // ---------------- starting an animation ----------------

        sealed class Anim
        {
            public IntPtr Source;
            public readonly List<IntPtr> Thumbs = new List<IntPtr>();
            public RECT From, To;
            public int SrcW, SrcH;
            public string Style;
            public double Duration;
            public readonly Stopwatch Clock = Stopwatch.StartNew();
        }

        /// <summary>Called when a window starts minimizing.</summary>
        public void OnMinimizeStart(IntPtr h)
        {
            if (!IsOn || h == IntPtr.Zero || _anims.Count >= 6) return; // "minimize all" shouldn't start dozens at once
            try
            {
                if (!WindowUtil.IsAppWindow(h) || _anims.Any(a => a.Source == h)) return;
                EnsureOverlay();
                var anim = new Anim { Source = h, Style = _style };
                if (Win32.DwmRegisterThumbnail(_overlay.Hwnd, h, out var probe) != 0) return;
                Win32.DwmQueryThumbnailSourceSize(probe, out var size);
                if (size.x < 20 || size.y < 20) { Win32.DwmUnregisterThumbnail(probe); return; }
                anim.SrcW = size.x;
                anim.SrcH = size.y;
                anim.From = RestoredRect(h, size);
                anim.To = TargetRect(h, anim.From);

                // Genie needs a funnel along the bar's direction; for side bars a straight scale reads better.
                bool towardSide = Math.Abs(Center(anim.To).Y - Center(anim.From).Y) < anim.From.Height / 2.0
                                  && (anim.To.Right < anim.From.Left || anim.To.Left > anim.From.Right);
                if (anim.Style == "Genie" && towardSide) anim.Style = "Scale";

                // Thin strips (about 4 px) keep the funnel's edges smooth and the content from looking sheared.
                int count = anim.Style == "Genie" ? Math.Clamp(anim.From.Height / 4, 40, 180) : 1;
                anim.Thumbs.Add(probe);
                for (int i = 1; i < count; i++)
                    if (Win32.DwmRegisterThumbnail(_overlay.Hwnd, h, out var t) == 0) anim.Thumbs.Add(t);
                anim.Duration = (anim.Style switch { "Genie" => 560, "Scale" => 330, "Fade" => 230, _ => 300 }) / _speed;

                _anims.Add(anim);
                ShowOverlay();
                Frame(anim); // first frame right away, so the window doesn't blink out
                if (!_rendering) { CompositionTarget.Rendering += OnRender; _rendering = true; }
            }
            catch (Exception ex) { Log.Error(ex, "Minimize animation"); }
        }

        static Point Center(RECT r) => new Point(r.Left + r.Width / 2.0, r.Top + r.Height / 2.0);

        /// <summary>Where the window was before it minimized (normal or maximized), in screen pixels.</summary>
        static RECT RestoredRect(IntPtr h, PSIZE size)
        {
            var mon = Monitors.FromWindow(h);
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            Win32.GetWindowPlacement(h, ref wp);
            if ((wp.flags & 0x2) != 0) // WPF_RESTORETOMAXIMIZED: it was maximized, so it filled the work area
            {
                var w = mon.WorkArea;
                int bx = (size.x - w.Width) / 2, by = (size.y - w.Height) / 2;
                return new RECT(w.Left - bx, w.Top - by, w.Left - bx + size.x, w.Top - by + size.y);
            }
            // Normal position is in "workspace" coordinates (shifted by a taskbar on the left/top) unless it's a tool window.
            var r = wp.rcNormalPosition;
            if ((Win32.GetExStyle(h) & Win32.WS_EX_TOOLWINDOW) == 0)
            {
                int dx = mon.WorkArea.Left - mon.Bounds.Left, dy = mon.WorkArea.Top - mon.Bounds.Top;
                r = new RECT(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy);
            }
            return new RECT(r.Left, r.Top, r.Left + size.x, r.Top + size.y);
        }

        /// <summary>The window's taskbar button, or the middle of the bottom of its screen if no bar shows it.</summary>
        RECT TargetRect(IntPtr h, RECT from)
        {
            var icon = _engine.Taskbars.IconRectFor(h);
            if (icon is RECT r && r.Width > 0) return r;
            var m = Monitors.FromWindow(h).Bounds;
            int cx = m.Left + m.Width / 2;
            return new RECT(cx - 22, m.Bottom - 44, cx + 22, m.Bottom);
        }

        // ---------------- drawing ----------------

        void OnRender(object sender, EventArgs e)
        {
            foreach (var a in _anims.ToList())
            {
                if (a.Clock.Elapsed.TotalMilliseconds >= a.Duration) Finish(a);
                else Frame(a);
            }
            if (_anims.Count == 0)
            {
                CompositionTarget.Rendering -= OnRender;
                _rendering = false;
                _overlay?.HideNow();
            }
        }

        void Finish(Anim a)
        {
            foreach (var t in a.Thumbs) Win32.DwmUnregisterThumbnail(t);
            _anims.Remove(a);
        }

        static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
        static double EaseIn(double t) => t * t * t;
        static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);
        static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        static double Smooth(double t) { t = Clamp01(t); return t * t * (3 - 2 * t); }

        void Frame(Anim a)
        {
            double t = Clamp01(a.Clock.Elapsed.TotalMilliseconds / a.Duration);
            var o = _overlay.Origin;
            switch (a.Style)
            {
                case "Genie": Genie(a, t, o); break;
                case "Scale":
                {
                    double e = EaseInOut(t);
                    var r = Lerp(a.From, a.To, e);
                    Show(a.Thumbs[0], Offset(r, o), Full(a), (byte)(255 * (t < 0.75 ? 1 : 1 - (t - 0.75) / 0.25 * 0.8)));
                    break;
                }
                case "Fade":
                {
                    double e = EaseOut(t);
                    Show(a.Thumbs[0], Offset(Shrink(a.From, 1 - 0.08 * e), o), Full(a), (byte)(255 * (1 - e)));
                    break;
                }
                default: // Drop
                {
                    double e = EaseIn(t);
                    var r = Shrink(a.From, 1 - 0.12 * e);
                    int dy = (int)(Math.Min(140, a.From.Height * 0.25) * e);
                    Show(a.Thumbs[0], Offset(new RECT(r.Left, r.Top + dy, r.Right, r.Bottom + dy), o), Full(a), (byte)(255 * (1 - EaseOut(t))));
                    break;
                }
            }
        }

        /// <summary>
        /// The macOS-style genie: the window is cut into horizontal strips. Its sides first curve into a funnel that ends
        /// at the button, then the content slides down the funnel and squeezes into the button. (Mirrored for a top bar.)
        /// </summary>
        static void Genie(Anim a, double t, Point o)
        {
            int n = a.Thumbs.Count;
            double x0 = a.From.Left, x1 = a.From.Right, y0 = a.From.Top, y1 = a.From.Bottom;
            double ty = Center(a.To).Y;
            bool up = ty < (y0 + y1) / 2; // bar at the top: work upside down
            double iconW = Math.Max(16, a.To.Width * 0.7), tcx = Center(a.To).X;
            double tl = tcx - iconW / 2, tr = tcx + iconW / 2;

            // In "down" space the button is below the window.
            double Y0 = up ? -y1 : y0, Y1 = up ? -y0 : y1, TY = up ? -ty : ty;
            double span = Math.Max(1, TY - Y0);
            double curve = EaseOut(Clamp01(t / 0.4));           // phase 1: sides bend into a funnel
            double slide = EaseInOut(Clamp01((t - 0.18) / 0.82)); // phase 2: content pours into the button
            double shift = slide * (TY - Y0);
            byte opacity = (byte)(255 * (t < 0.85 ? 1 : 1 - (t - 0.85) / 0.15));

            for (int i = 0; i < n; i++)
            {
                double v0 = (double)i / n, v1 = (double)(i + 1) / n;
                double ya = Math.Min(TY, Y0 + v0 * (Y1 - Y0) + shift);
                double yb = Math.Min(TY, Y0 + v1 * (Y1 - Y0) + shift);
                if (yb - ya < 0.6) { Hide(a.Thumbs[i]); continue; }
                double f = Smooth(((ya + yb) / 2 - Y0) / span) * curve;
                double left = x0 + (tl - x0) * f, right = x1 + (tr - x1) * f;
                if (right - left < 1) right = left + 1;
                double top = up ? -yb : ya, bottom = up ? -ya : yb;
                // Which rows of the real window this strip shows (flipped when working upside down).
                double s0 = up ? 1 - v1 : v0, s1 = up ? 1 - v0 : v1;
                var src = new RECT(0, (int)Math.Round(s0 * a.SrcH), a.SrcW, (int)Math.Round(s1 * a.SrcH));
                var dst = new RECT((int)Math.Round(left - o.X), (int)Math.Floor(top - o.Y), (int)Math.Round(right - o.X), (int)Math.Ceiling(bottom - o.Y));
                Show(a.Thumbs[i], dst, src, opacity);
            }
        }

        static RECT Full(Anim a) => new RECT(0, 0, a.SrcW, a.SrcH);

        static RECT Offset(RECT r, Point o) => new RECT(r.Left - (int)o.X, r.Top - (int)o.Y, r.Right - (int)o.X, r.Bottom - (int)o.Y);

        static RECT Lerp(RECT a, RECT b, double e) => new RECT(
            (int)Math.Round(a.Left + (b.Left - a.Left) * e), (int)Math.Round(a.Top + (b.Top - a.Top) * e),
            (int)Math.Round(a.Right + (b.Right - a.Right) * e), (int)Math.Round(a.Bottom + (b.Bottom - a.Bottom) * e));

        static RECT Shrink(RECT r, double k)
        {
            var c = Center(r);
            double w = r.Width * k / 2, h = r.Height * k / 2;
            return new RECT((int)(c.X - w), (int)(c.Y - h), (int)(c.X + w), (int)(c.Y + h));
        }

        static void Show(IntPtr thumb, RECT dst, RECT src, byte opacity)
        {
            var p = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10, // destination, source, opacity, visible, whole window
                rcDestination = dst,
                rcSource = src,
                opacity = opacity,
                fVisible = true,
                fSourceClientAreaOnly = false,
            };
            Win32.DwmUpdateThumbnailProperties(thumb, ref p);
        }

        static void Hide(IntPtr thumb)
        {
            var p = new DWM_THUMBNAIL_PROPERTIES { dwFlags = 0x8, fVisible = false };
            Win32.DwmUpdateThumbnailProperties(thumb, ref p);
        }

        // ---------------- the overlay ----------------

        void EnsureOverlay()
        {
            if (_overlay != null) return;
            _overlay = new FxOverlay();
            _overlay.Create();
        }

        void ShowOverlay()
        {
            var all = Monitors.GetAll();
            var r = new RECT(all.Min(m => m.Bounds.Left), all.Min(m => m.Bounds.Top), all.Max(m => m.Bounds.Right), all.Max(m => m.Bounds.Bottom));
            _overlay.ShowOver(r);
        }

        public void Dispose()
        {
            foreach (var a in _anims.ToList()) Finish(a);
            if (_rendering) { CompositionTarget.Rendering -= OnRender; _rendering = false; }
            _overlay?.Close();
            _overlay = null;
            SetWindowsAnimation(true);
        }

        /// <summary>
        /// A borderless, fully see-through window over every screen that the animation's window pictures are drawn on.
        /// It can't be a "layered" see-through window (those can't show live window pictures), so it uses the glass
        /// trick instead: the frame is extended over the whole window and the background left clear.
        /// </summary>
        sealed class FxOverlay : Window
        {
            public IntPtr Hwnd { get; private set; }
            public Point Origin { get; private set; }

            [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int L, R, T, B; }
            [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);
            [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

            public FxOverlay()
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                ShowActivated = false;
                Topmost = true;
                AllowsTransparency = false;
                Background = Brushes.Transparent;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -32000; Top = -32000; Width = 1; Height = 1;
                Title = "MonitorDeck animation";
            }

            public void Create()
            {
                Hwnd = new WindowInteropHelper(this).EnsureHandle();
                var src = HwndSource.FromHwnd(Hwnd);
                src.CompositionTarget.BackgroundColor = Colors.Transparent;
                src.AddHook(WndProc);
                Win32.SetExStyle(Hwnd, Win32.GetExStyle(Hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT);
                int off = 1; DwmSetWindowAttribute(Hwnd, 2, ref off, 4);    // no shadow or border (DWMNCRP_DISABLED)
                int square = 1; DwmSetWindowAttribute(Hwnd, 33, ref square, 4); // no rounded corners
                var m = new MARGINS { L = -1, R = -1, T = -1, B = -1 };
                DwmExtendFrameIntoClientArea(Hwnd, ref m);
            }

            public void ShowOver(RECT r)
            {
                Origin = new Point(r.Left, r.Top);
                Win32.SetWindowPos(Hwnd, Win32.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            }

            public void HideNow() => Win32.ShowWindow(Hwnd, 0);

            IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if (msg == 0x02E0) { handled = true; return IntPtr.Zero; }  // spans screens with different scaling: keep our exact size
                if (msg == 0x0084) { handled = true; return (IntPtr)(-1); } // clicks fall through where Windows allows
                if (msg == 0x0021) { handled = true; return (IntPtr)3; }    // MA_NOACTIVATE
                return IntPtr.Zero;
            }
        }
    }
}
