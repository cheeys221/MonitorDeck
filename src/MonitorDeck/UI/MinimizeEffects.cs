using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Custom minimize and restore animations.
    ///
    /// Genie (like macOS): when a window starts to minimize, its last picture is shown where it was for a moment and
    /// copied, then that copy is bent on the graphics card as one smooth mesh that funnels into the taskbar button.
    /// Scale, Fade and Drop move a single live picture of the window (a DWM thumbnail), which is cheap.
    ///
    /// Restoring from MonitorDeck's taskbar plays the same animation backwards first, then brings the real window back
    /// exactly where the animation ends. (Windows doesn't let one app hide another's window, so the window can't be
    /// restored first and hidden while it animates.)
    ///
    /// Everything is drawn on a see-through overlay that runs on its own thread, so busy moments elsewhere in
    /// MonitorDeck (like the taskbar updating for the window that just minimized) can't make it stutter.
    /// Windows' own minimize animation is turned off while one of these is chosen, and put back afterwards.
    /// </summary>
    public sealed partial class MinimizeEffects : IDisposable
    {
        public static readonly string[] Styles = { "Off", "Genie", "Scale", "Fade", "Drop", "Vortex", "Wave", "Elastic", "Jelly", "Roll up", "Spin" };

        readonly Engine _engine;
        readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
        string _style = "Off";
        double _speed = 1;
        int? _windowsAnimation; // what Windows had before we turned its animation off

        // The overlay thread and what it's animating (only touched on that thread, except the counts read under the lock).
        Thread _fxThread;
        Dispatcher _fx;
        FxOverlay _overlay;
        readonly List<Anim> _anims = new List<Anim>();
        readonly object _lock = new object();
        int _running;

        // Pictures of minimized windows, for playing their restore animation (newest last).
        readonly Dictionary<IntPtr, (BitmapSource Picture, RECT Visible)> _snapshots = new Dictionary<IntPtr, (BitmapSource, RECT)>();

        [DllImport("dwmapi.dll")] static extern int DwmFlush();

        public MinimizeEffects(Engine engine) { _engine = engine; }

        public bool IsOn => _style != "Off";

        /// <summary>True while an animation is playing (other drawing work can wait so it stays smooth).</summary>
        public bool IsAnimating { get { lock (_lock) return _running > 0 && (DateTime.UtcNow - _lastStart).TotalSeconds < 3; } }
        DateTime _lastStart;

        public void Configure(WindowLookSettings s)
        {
            _style = Styles.Contains(s?.MinimizeEffect) ? s.MinimizeEffect : "Off";
            _speed = Math.Clamp((s?.MinimizeSpeed ?? 100) / 100.0, 0.25, 4);
            SetWindowsAnimation(!IsOn);
            if (!IsOn) lock (_lock) _snapshots.Clear();
            ConfigureWobbly(s);
            ConfigureClose(s);
        }

        /// <summary>
        /// The overlay leaves a hole over each taskbar, so the bars stay clickable while an animation plays (the
        /// overlay belongs to another thread, so Windows won't pass clicks through it to them).
        /// </summary>
        void UpdateHoles()
        {
            try { _overlay?.SetHoles(_engine.Taskbars.BarRects().ToArray()); } catch { }
        }

        /// <summary>Calls off a restore animation that's playing for this window (it stays minimized).</summary>
        public void CancelRestore(IntPtr h)
        {
            _fx?.BeginInvoke(new Action(() =>
            {
                foreach (var a in _anims.Where(x => x.Source == h && x.Restoring && !x.Cancelled).ToList())
                {
                    a.Cancelled = true;
                    Finish(a);
                }
            }));
        }

        /// <summary>A window closed: drop its picture.</summary>
        public void Forget(IntPtr h)
        {
            lock (_lock) _snapshots.Remove(h);
        }

        // ---------------- Windows' own animation ----------------

        [StructLayout(LayoutKind.Sequential)]
        struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }

        [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, uint param, ref ANIMATIONINFO info, int flags);
        const int SPI_GETANIMATION = 0x48, SPI_SETANIMATION = 0x49, SPIF_SENDCHANGE = 0x2;

        /// <summary>
        /// Remembers on disk what Windows' animation setting was, so it's put back even if MonitorDeck was closed
        /// without a chance to tidy up (a crash or Task Manager): the next start sees the note and restores it.
        /// </summary>
        static string NoteFile => System.IO.Path.Combine(AppPaths.DataDir, "windows-minimize-animation.txt");

        /// <summary>
        /// Turns Windows' minimize/maximize animation off while ours runs, and back to how it was otherwise. Not saved to
        /// the registry, so it can never stay off after a restart.
        /// </summary>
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

        // ---------------- the animation thread ----------------

        void EnsureThread()
        {
            if (_fx != null) return;
            using var ready = new ManualResetEventSlim();
            _fxThread = new Thread(() =>
            {
                _fx = Dispatcher.CurrentDispatcher;
                _overlay = new FxOverlay();
                _overlay.Create();
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "MonitorDeck animations", Priority = ThreadPriority.AboveNormal };
            _fxThread.SetApartmentState(ApartmentState.STA);
            _fxThread.Start();
            ready.Wait(3000);
        }

        sealed class Anim
        {
            public IntPtr Source;
            public string Style;
            public bool Restoring;            // plays backwards, then brings the window back
            public bool Cancelled;            // a restore that was called off (double-click): the window stays minimized
            public RECT From, To;             // From: the window (full rect, incl. invisible borders); To: the taskbar button
            public RECT Visible;              // the window's visible part (what Genie bends)
            public int SrcW, SrcH;
            public IntPtr Thumb;              // live picture (Scale/Fade/Drop, and Genie's first moment)
            public MeshView Mesh;             // Genie's bent picture
            public int WarmupFrames;          // Genie: frames to wait before the live picture can go (the mesh must be on screen)
            public double Duration;
            public Stopwatch Clock;
            public Point Origin;
            public readonly List<double> FrameTimes = new List<double>(); // test builds: how smooth it ran
        }

        int Busy() { lock (_lock) return _running; }

        /// <summary>Called when a window starts minimizing.</summary>
        public void OnMinimizeStart(IntPtr h)
        {
            if (!IsOn || h == IntPtr.Zero || Busy() >= 6) return; // "minimize all" shouldn't start dozens at once
            try
            {
                if (!WindowUtil.IsAppWindow(h)) return;
                var target = TargetRect(h);
                var style = _style;
                EnsureThread();
                UpdateHoles();
                lock (_lock) { _running++; _lastStart = DateTime.UtcNow; }
                _fx.BeginInvoke(new Action(() => Start(h, style, target, restoring: false)));
            }
            catch (Exception ex) { Log.Error(ex, "Minimize animation"); }
        }

        /// <summary>
        /// Restores a minimized window with the animation played backwards out of its taskbar button. Returns false when
        /// there's nothing to animate, so the caller just restores it normally.
        /// </summary>
        public bool AnimateRestore(IntPtr h)
        {
            if (!IsOn || h == IntPtr.Zero || !Win32.IsIconic(h) || Busy() >= 6) return false;
            try
            {
                var target = TargetRect(h);
                var style = _style;
                EnsureThread();
                UpdateHoles();
                lock (_lock)
                {
                    if (_anims.Any(a => a.Source == h)) return true; // already on its way
                    _running++;
                    _lastStart = DateTime.UtcNow;
                }
                _fx.BeginInvoke(new Action(() => Start(h, style, target, restoring: true)));
                return true;
            }
            catch (Exception ex) { Log.Error(ex, "Restore animation"); return false; }
        }

        /// <summary>Sets up one animation (on the overlay thread).</summary>
        void Start(IntPtr h, string style, RECT target, bool restoring)
        {
            Anim anim = null;
            try
            {
                if (_anims.Any(x => x.Source == h)) { Done(null, h, false); return; } // Windows sometimes reports one minimize twice
                if (Win32.DwmRegisterThumbnail(_overlay.Hwnd, h, out var thumb) != 0) { Done(null, h, restoring); return; }
                Win32.DwmQueryThumbnailSourceSize(thumb, out var size);
                if (size.x < 20 || size.y < 20) { Win32.DwmUnregisterThumbnail(thumb); Done(null, h, restoring); return; }
                anim = new Anim { Source = h, Style = style, Restoring = restoring, Thumb = thumb, SrcW = size.x, SrcH = size.y, To = target };
                (anim.From, anim.Visible) = RestoredRect(h, size);

                // Genie needs a funnel along the bar's direction; for side bars a straight scale reads better.
                bool towardSide = Math.Abs(Center(anim.To).Y - Center(anim.Visible).Y) < anim.Visible.Height / 2.0
                                  && (anim.To.Right < anim.Visible.Left || anim.To.Left > anim.Visible.Right);
                if (anim.Style == "Genie" && towardSide) anim.Style = "Scale";
                anim.Duration = (anim.Style switch { "Genie" => 520, "Scale" => 330, "Fade" => 230, "Vortex" => 620, "Wave" => 560, "Elastic" => 540, "Jelly" => 620, "Roll up" => 720, "Spin" => 520, _ => 300 }) / _speed;

                // Only cover the area the animation passes through: a smaller overlay is much less work to redraw each frame.
                var area = Union(anim.From, anim.To);
                foreach (var other in _anims) area = Union(area, Union(other.From, other.To));
                if (_overlay.ShowOver(Inflate(area, 24)))
                    foreach (var other in _anims) other.Origin = _overlay.Origin;
                anim.Origin = _overlay.Origin;

                // Every style draws a copy of the window's picture as a mesh, moved smoothly by the graphics card in step
                // with the screen. The live picture is only a fallback (a restore with no picture saved from its minimize).
                {
                    BitmapSource picture = null;
                    if (restoring)
                    {
                        lock (_lock) if (_snapshots.TryGetValue(h, out var snap)) { picture = snap.Picture; }
                        if (picture == null && anim.Style == "Genie") anim.Style = "Scale"; // no picture from when it minimized: scale its live picture instead
                    }
                    else
                    {
                        // Show the live picture exactly where the window was, let it reach the screen, and copy it.
                        Place(anim.Thumb, Offset(anim.From, anim.Origin), Full(anim), 255);
                        DwmFlush(); DwmFlush();
                        picture = ScreenTools.Capture(anim.Visible);
                        Remember(h, picture, anim.Visible);
                    }
                    if (picture != null)
                    {
                        anim.Mesh = _overlay.AddMesh(picture);
                        anim.WarmupFrames = 2;
                        if (restoring) Hide(anim.Thumb);
                    }
                }

                anim.Clock = Stopwatch.StartNew();
                _anims.Add(anim);
                Frame(anim);
                _overlay.Animating(true, OnRendering);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Animation start");
                if (anim != null) Finish(anim); else Done(null, h, restoring);
            }
        }

        /// <summary>Keeps a smaller copy of a minimized window's picture for its restore animation.</summary>
        void Remember(IntPtr h, BitmapSource picture, RECT visible)
        {
            BitmapSource keep = picture;
            if (picture.PixelWidth > 1280)
            {
                double k = 1280.0 / picture.PixelWidth;
                keep = new TransformedBitmap(picture, new ScaleTransform(k, k));
                keep.Freeze();
            }
            lock (_lock)
            {
                _snapshots.Remove(h);
                _snapshots[h] = (keep, visible);
                while (_snapshots.Count > 12) _snapshots.Remove(_snapshots.Keys.First());
            }
        }

        // ---------------- frames ----------------

        void OnRendering(object sender, EventArgs e)
        {
            foreach (var a in _anims.ToList())
            {
                try
                {
                    if (a.WarmupFrames > 0)
                    {
                        // The mesh is on screen now; the live picture underneath can go.
                        if (--a.WarmupFrames == 0 && a.Mesh != null) Hide(a.Thumb);
                    }
                    if (a.Clock.Elapsed.TotalMilliseconds >= a.Duration) Finish(a);
                    else Frame(a);
                }
                catch (Exception ex) { Log.Error(ex, "Animation frame"); Finish(a); }
            }
            CloseFrames();
            if (_anims.Count == 0 && _closes.Count == 0) _overlay.Animating(false, OnRendering);
        }

        void Frame(Anim a)
        {
            a.FrameTimes.Add(a.Clock.Elapsed.TotalMilliseconds);
            double t = Clamp01(a.Clock.Elapsed.TotalMilliseconds / a.Duration);
            if (a.Restoring) t = 1 - t; // the same path, backwards
            FrameAt(a, t);
        }

        void FrameAt(Anim a, double t)
        {
            var o = a.Origin;
            if (a.Mesh != null && WarpFrame(a, t)) return; // the bending styles (Vortex, Wave, …)
            var style = a.Mesh == null && WarpStyles.Contains(a.Style) ? "Scale" : a.Style; // no picture to bend: plain scale
            switch (style)
            {
                case "Genie":
                    if (a.Mesh != null) GenieMesh(a, t);
                    break;
                case "Scale":
                {
                    double e = EaseInOut(t);
                    Draw(a, Lerp(Base(a), a.To, e), t < 0.75 ? 1 : 1 - (t - 0.75) / 0.25 * 0.8);
                    break;
                }
                case "Fade":
                {
                    double e = EaseOut(t);
                    Draw(a, Shrink(Base(a), 1 - 0.08 * e), 1 - e);
                    break;
                }
                default: // Drop
                {
                    double e = EaseIn(t);
                    var r = Shrink(Base(a), 1 - 0.12 * e);
                    int dy = (int)(Math.Min(140, a.From.Height * 0.25) * e);
                    Draw(a, new RECT(r.Left, r.Top + dy, r.Right, r.Bottom + dy), 1 - EaseOut(t));
                    break;
                }
            }
        }

        /// <summary>Where the window starts: its visible part for the copied picture, its full rectangle for the live one.</summary>
        static RECT Base(Anim a) => a.Mesh != null ? a.Visible : a.From;

        /// <summary>Draws the window as a flat rectangle (Scale, Fade, Drop), with the copied picture or else the live one.</summary>
        static void Draw(Anim a, RECT r, double opacity)
        {
            if (a.Mesh == null)
            {
                Place(a.Thumb, Offset(r, a.Origin), Full(a), (byte)Math.Round(255 * Clamp01(opacity)));
                return;
            }
            var m = a.Mesh;
            for (int row = 0; row <= m.Rows; row++)
                m.SetRow(row, r.Left - a.Origin.X, r.Right - a.Origin.X, r.Top + (double)(r.Bottom - r.Top) * row / m.Rows - a.Origin.Y);
            m.Commit(opacity);
        }

        /// <summary>
        /// The genie: the window's sides first curve into a funnel ending at the button, then the picture slides down
        /// the funnel and squeezes into the button. The picture is one mesh the graphics card bends smoothly, so there
        /// are no steps or tearing. (Mirrored for a bar at the top.)
        /// </summary>
        void GenieMesh(Anim a, double t) => Genie(a.Mesh, a.Visible, a.To, a.Origin, t);

        /// <summary>The genie bend (shared by minimize and close): picture <paramref name="v"/> pours into <paramref name="to"/>.</summary>
        static void Genie(MeshView m, RECT v, RECT to, Point origin, double t)
        {
            double x0 = v.Left, x1 = v.Right, y0 = v.Top, y1 = v.Bottom;
            double ty = Center(to).Y;
            bool up = ty < (y0 + y1) / 2;
            double iconW = Math.Max(16, to.Width * 0.7), tcx = Center(to).X;
            double tl = tcx - iconW / 2, tr = tcx + iconW / 2;

            // Work in "down" space, where the button is below the window.
            double Y0 = up ? -y1 : y0, Y1 = up ? -y0 : y1, TY = up ? -ty : ty;
            double span = Math.Max(1, TY - Y0);
            double curve = EaseOut(Clamp01(t / 0.4));             // phase 1: sides bend into a funnel
            double slide = EaseInOut(Clamp01((t - 0.18) / 0.82)); // phase 2: the picture pours into the button
            double shift = slide * (TY - Y0);

            for (int r = 0; r <= m.Rows; r++)
            {
                double s = (double)r / m.Rows;            // 0 = top of the window, 1 = bottom
                double vd = up ? 1 - s : s;               // the same row in "down" space
                double yd = Math.Min(TY, Y0 + vd * (Y1 - Y0) + shift);
                double f = Smooth((yd - Y0) / span) * curve;
                double left = x0 + (tl - x0) * f, right = x1 + (tr - x1) * f;
                double y = up ? -yd : yd;
                m.SetRow(r, left - origin.X, right - origin.X, y - origin.Y);
            }
            m.Commit(t < 0.88 ? 1 : 1 - (t - 0.88) / 0.12);
        }

        /// <summary>Ends an animation: tidies up and, for a restore, brings the real window back.</summary>
        void Finish(Anim a)
        {
#if DEBUG
            if (a.FrameTimes.Count > 1)
            {
                var gaps = a.FrameTimes.Zip(a.FrameTimes.Skip(1), (x, y) => y - x).ToList();
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "md-fx.txt"),
                    $"[{WindowUtil.GetTitle(a.Source)} {a.Source}] {(a.Restoring ? "restore " : "")}{a.Style} {a.Duration:0}ms mesh={a.Mesh != null} frames={a.FrameTimes.Count} avgGap={gaps.Average():0.0} maxGap={gaps.Max():0.0} over25ms={gaps.Count(g => g > 25)} gaps=[{string.Join(",", gaps.Select(g => g.ToString("0")))}]\n");
            }
#endif
            _anims.Remove(a);
            if (a.Restoring && !a.Cancelled)
            {
                // Bring the window back first, then clear the animation a moment later, so there's no gap in between.
                _ui.BeginInvoke(new Action(() => WindowUtil.Activate(a.Source)));
                var t = new DispatcherTimer(DispatcherPriority.Normal, _fx) { Interval = TimeSpan.FromMilliseconds(60) };
                t.Tick += (s, e) => { t.Stop(); Cleanup(a); };
                t.Start();
            }
            else Cleanup(a);
        }

        void Cleanup(Anim a)
        {
            if (a.Thumb != IntPtr.Zero) Win32.DwmUnregisterThumbnail(a.Thumb);
            a.Thumb = IntPtr.Zero;
            if (a.Mesh != null) _overlay.RemoveMesh(a.Mesh);
            a.Mesh = null;
            Done(a, a.Source, a.Restoring);
        }

        void Done(Anim a, IntPtr h, bool restoring)
        {
            bool idle;
            lock (_lock) { _running = Math.Max(0, _running - 1); idle = _running == 0; }
            if (a == null && restoring) _ui.BeginInvoke(new Action(() => WindowUtil.Activate(h))); // couldn't animate: just restore it
            if (idle && _anims.Count == 0 && _wobble == null) _overlay.HideNow();
        }

        // ---------------- geometry ----------------

        static Point Center(RECT r) => new Point(r.Left + r.Width / 2.0, r.Top + r.Height / 2.0);

        [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

        /// <summary>
        /// Where the window was before it minimized (normal or maximized), in screen pixels: the full window rectangle
        /// and the part you actually see (without the invisible resize borders Windows adds around it).
        /// </summary>
        static (RECT Full, RECT Visible) RestoredRect(IntPtr h, PSIZE size)
        {
            var mon = Monitors.FromWindow(h);
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            Win32.GetWindowPlacement(h, ref wp);
            if ((wp.flags & 0x2) != 0) // WPF_RESTORETOMAXIMIZED: it was maximized, so it filled the work area
            {
                var w = mon.WorkArea;
                int bx = (size.x - w.Width) / 2, by = (size.y - w.Height) / 2;
                return (new RECT(w.Left - bx, w.Top - by, w.Left - bx + size.x, w.Top - by + size.y), w);
            }
            // The normal position is in "workspace" coordinates (shifted by a taskbar on the left/top) unless it's a tool window.
            var r = wp.rcNormalPosition;
            if ((Win32.GetExStyle(h) & Win32.WS_EX_TOOLWINDOW) == 0)
            {
                int dx = mon.WorkArea.Left - mon.Bounds.Left, dy = mon.WorkArea.Top - mon.Bounds.Top;
                r = new RECT(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy);
            }
            var full = new RECT(r.Left, r.Top, r.Left + size.x, r.Top + size.y);
            // Resizable windows have invisible borders on the left, right and bottom (Windows 10/11).
            int border = 0;
            const long WS_THICKFRAME = 0x00040000;
            if ((Win32.GetWindowLongPtr(h, -16).ToInt64() & WS_THICKFRAME) != 0)
            {
                uint dpi = GetDpiForWindow(h);
                if (dpi == 0) dpi = 96;
                border = Math.Max(0, GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi) - 1); // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
            }
            var visible = new RECT(full.Left + border, full.Top, full.Right - border, full.Bottom - border);
            if (visible.Width < 20 || visible.Height < 20) visible = full;
            return (full, visible);
        }

        /// <summary>The window's taskbar button, or the middle of the bottom of its screen if no bar shows it.</summary>
        RECT TargetRect(IntPtr h)
        {
            var icon = _engine.Taskbars.IconRectFor(h);
            if (icon is RECT r && r.Width > 0) return r;
            var m = Monitors.FromWindow(h).Bounds;
            int cx = m.Left + m.Width / 2;
            return new RECT(cx - 22, m.Bottom - 44, cx + 22, m.Bottom);
        }

        static RECT Full(Anim a) => new RECT(0, 0, a.SrcW, a.SrcH);

        static RECT Union(RECT a, RECT b) => new RECT(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

        static RECT Inflate(RECT r, int by) => new RECT(r.Left - by, r.Top - by, r.Right + by, r.Bottom + by);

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

        static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
        static double EaseIn(double t) => t * t * t;
        static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);
        static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        static double Smooth(double t) { t = Clamp01(t); return t * t * (3 - 2 * t); }

        static void Place(IntPtr thumb, RECT dst, RECT src, byte opacity)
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
            if (thumb == IntPtr.Zero) return;
            var p = new DWM_THUMBNAIL_PROPERTIES { dwFlags = 0x8, fVisible = false };
            Win32.DwmUpdateThumbnailProperties(thumb, ref p);
        }

        public void Dispose()
        {
            try
            {
                _fx?.Invoke(new Action(() =>
                {
                    foreach (var a in _anims.ToList()) { if (a.Thumb != IntPtr.Zero) Win32.DwmUnregisterThumbnail(a.Thumb); }
                    _anims.Clear();
                    _overlay?.Close();
                }), TimeSpan.FromSeconds(1));
                _fx?.InvokeShutdown();
            }
            catch { }
            StopInputWatch();
            ShowAllHiddenWindows(); // a window being dragged must never stay invisible
            SetWindowsAnimation(true);
        }

        // ---------------- the bent picture ----------------

        /// <summary>A picture drawn as a grid the graphics card can bend: each row's left and right edge can move.</summary>
        sealed class MeshView
        {
            public const int Cols = 16;
            public int Rows { get; }
            public ModelVisual3D Visual { get; }
            readonly MeshGeometry3D _mesh = new MeshGeometry3D();
            readonly Point3D[] _points;
            readonly ImageBrush _brush;

            public MeshView(BitmapSource picture, int rows)
            {
                Rows = rows;
                _points = new Point3D[(rows + 1) * (Cols + 1)];
                var uv = new PointCollection(_points.Length);
                var idx = new Int32Collection(rows * Cols * 6);
                for (int r = 0; r <= rows; r++)
                    for (int c = 0; c <= Cols; c++)
                        uv.Add(new Point((double)c / Cols, (double)r / rows));
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < Cols; c++)
                    {
                        int tl = r * (Cols + 1) + c, tr = tl + 1, bl = tl + Cols + 1, br = bl + 1;
                        idx.Add(tl); idx.Add(bl); idx.Add(tr);
                        idx.Add(tr); idx.Add(bl); idx.Add(br);
                    }
                uv.Freeze();
                idx.Freeze();
                _mesh.TextureCoordinates = uv;
                _mesh.TriangleIndices = idx;
                _brush = new ImageBrush(picture) { Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(_brush, BitmapScalingMode.Linear);
                // Lit by a plain white light (added once to the scene), so the picture shows at its real colors.
                var material = new DiffuseMaterial(_brush);
                Visual = new ModelVisual3D { Content = new GeometryModel3D(_mesh, material) { BackMaterial = material } };
            }

            /// <summary>Puts one grid point anywhere on the overlay (pixels; y grows downwards).</summary>
            public void SetPoint(int r, int c, double x, double y) => _points[r * (Cols + 1) + c] = new Point3D(x, -y, 0);

            /// <summary>Sets one row: its left and right edge and height on the overlay (pixels; y grows downwards).</summary>
            public void SetRow(int r, double left, double right, double y)
            {
                for (int c = 0; c <= Cols; c++)
                    _points[r * (Cols + 1) + c] = new Point3D(left + (right - left) * c / Cols, -y, 0);
            }

            public void Commit(double opacity)
            {
                var pts = new Point3DCollection(_points);
                pts.Freeze();
                _mesh.Positions = pts;
                _brush.Opacity = Math.Clamp(opacity, 0, 1);
            }
        }

        // ---------------- the overlay ----------------

        /// <summary>
        /// A borderless, fully see-through window over every screen that the animations are drawn on. It can't be a
        /// "layered" see-through window (those can't show live window pictures), so it uses the glass trick instead:
        /// the frame is extended over the whole window and the background left clear.
        /// </summary>
        sealed class FxOverlay : Window
        {
            public IntPtr Hwnd { get; private set; }
            public Point Origin { get; private set; }
            /// <summary>Flat things drawn over the 3D pictures (close effects), in screen pixels.</summary>
            public Canvas Layer { get; } = new Canvas { IsHitTestVisible = false, ClipToBounds = false };
            readonly Viewport3D _view = new Viewport3D { ClipToBounds = false, IsHitTestVisible = false };
            readonly OrthographicCamera _camera = new OrthographicCamera { LookDirection = new Vector3D(0, 0, -1), UpDirection = new Vector3D(0, 1, 0), NearPlaneDistance = 0.1, FarPlaneDistance = 1000 };
            bool _hooked;
            RECT _area;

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
                _view.Camera = _camera;
                _view.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
                RenderOptions.SetEdgeMode(_view, EdgeMode.Unspecified);
                var root = new Grid();
                root.Children.Add(_view);
                root.Children.Add(Layer);
                Content = root;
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
                Show();
                Win32.ShowWindow(Hwnd, 0);
            }

            /// <summary>
            /// Covers an area of the screen (pixels), with the 3D camera set so 1 unit = 1 screen pixel. While already
            /// showing it only ever grows, so running animations keep their place. Returns true if the origin moved.
            /// </summary>
            public bool ShowOver(RECT need)
            {
                bool visible = Win32.IsWindowVisible(Hwnd);
                var r = visible ? new RECT(Math.Min(need.Left, _area.Left), Math.Min(need.Top, _area.Top), Math.Max(need.Right, _area.Right), Math.Max(need.Bottom, _area.Bottom)) : need;
                bool moved = false;
                if (!visible || r.Left != _area.Left || r.Top != _area.Top || r.Width != _area.Width || r.Height != _area.Height)
                {
                    moved = r.Left != _area.Left || r.Top != _area.Top;
                    _area = r;
                    Origin = new Point(r.Left, r.Top);
                    Win32.SetWindowPos(Hwnd, Win32.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
                    _camera.Width = r.Width;
                    _camera.Position = new Point3D(r.Width / 2.0, -r.Height / 2.0, 10);
                    var dpi = VisualTreeHelper.GetDpi(this);
                    Layer.RenderTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
                    UpdateLayout();
                }
                ApplyHoles();
                return moved;
            }

            RECT[] _holes = Array.Empty<RECT>();

            [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
            [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
            [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

            /// <summary>Areas (screen pixels) the overlay must leave uncovered: the taskbars.</summary>
            public void SetHoles(RECT[] holes)
            {
                Dispatcher.BeginInvoke(new Action(() => { _holes = holes ?? Array.Empty<RECT>(); if (Win32.IsWindowVisible(Hwnd)) ApplyHoles(); }));
            }

            /// <summary>
            /// A gap around the pointer while a button is held on a window's close button. Without it the overlay pops up
            /// under the pointer mid-click, the app thinks the pointer left its button, and ignores the release.
            /// </summary>
            public RECT? PressHole;

            void ApplyHoles()
            {
                var rgn = CreateRectRgn(0, 0, _area.Width, _area.Height);
                foreach (var h in PressHole is RECT ph ? _holes.Append(ph) : _holes)
                {
                    var hole = CreateRectRgn(h.Left - _area.Left, h.Top - _area.Top, h.Right - _area.Left, h.Bottom - _area.Top);
                    CombineRgn(rgn, rgn, hole, 4); // RGN_DIFF
                    DeleteObject(hole);
                }
                SetWindowRgn(Hwnd, rgn, true); // Windows owns the region from here
            }

            public MeshView AddMesh(BitmapSource picture)
            {
                int rows = Math.Clamp(picture.PixelHeight / 10, 24, 96);
                var mesh = new MeshView(picture, rows);
                _view.Children.Add(mesh.Visual);
                return mesh;
            }

            public void RemoveMesh(MeshView mesh) => _view.Children.Remove(mesh.Visual);

#if DEBUG
            Grid _offRoot;

            /// <summary>Test builds: lay the overlay out over an area without showing any window, for Snapshot().</summary>
            public void Offscreen(RECT r)
            {
                _area = r;
                Origin = new Point(r.Left, r.Top);
                _camera.Width = r.Width;
                _camera.Position = new Point3D(r.Width / 2.0, -r.Height / 2.0, 10);
                Layer.RenderTransform = Transform.Identity;
                _offRoot = (Grid)Content;
                Content = null;
            }

            public BitmapSource Snapshot()
            {
                _offRoot.Measure(new Size(_area.Width, _area.Height));
                _offRoot.Arrange(new Rect(0, 0, _area.Width, _area.Height));
                _offRoot.UpdateLayout();
                var rtb = new RenderTargetBitmap(_area.Width, _area.Height, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(_offRoot);
                rtb.Freeze();
                return rtb;
            }
#endif
            public void AddVisual(ModelVisual3D v) => _view.Children.Add(v);
            public void RemoveVisual(ModelVisual3D v) => _view.Children.Remove(v);

            /// <summary>Removes every picture but keeps the light.</summary>
            void ClearMeshes()
            {
                for (int i = _view.Children.Count - 1; i >= 1; i--) _view.Children.RemoveAt(i);
            }

            public void Animating(bool on, EventHandler tick)
            {
                if (on && !_hooked) { CompositionTarget.Rendering += tick; _hooked = true; }
                else if (!on && _hooked) { CompositionTarget.Rendering -= tick; _hooked = false; }
            }

            public void HideNow()
            {
                PressHole = null;
                ClearMeshes();
                Layer.Children.Clear();
                Win32.ShowWindow(Hwnd, 0);
            }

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
