using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Desktop weather: rain, snow or autumn leaves falling across the screens and landing on what's there — the
    /// tops of windows, the taskbars, desktop icons and the bottom of the screen (see <see cref="WeatherSim"/>).
    /// Purely for looks: it draws on see-through, click-through layers (one per monitor) that run on their own
    /// thread, either just above the desktop (behind windows) or in front of everything. It hides on a screen while
    /// a full-screen app (a game or video) is in front.
    /// </summary>
    public sealed class Weather : IDisposable
    {
        readonly WeatherSim _sim = new WeatherSim();
        Thread _thread;
        Dispatcher _d;
        readonly List<Sky> _skies = new List<Sky>();
        DispatcherTimer _surfaceTimer;
        Stopwatch _clock;
        double _last;
        bool _running, _inFront;
        volatile List<RECT> _icons = new List<RECT>();
        int _iconsBusy;
        DateTime _iconsAt;

        public void Configure(WeatherSettings s)
        {
            if (s == null || s.Mode == "Off") { Stop(); return; }
            var mode = s.Mode; double amount = s.Amount / 100.0, wind = s.Wind / 100.0; bool pile = s.Pile, front = !s.BehindWindows;
            EnsureThread();
            _d.BeginInvoke(new Action(() =>
            {
                _sim.Mode = mode; _sim.Amount = amount; _sim.WindSetting = wind; _sim.PileUp = pile;
                if (!pile) { _sim.Piles.Clear(); _sim.Particles.RemoveAll(p => p.Resting); }
                bool rebuild = _inFront != front || _skies.Count == 0;
                _inFront = front;
                if (rebuild) BuildSkies();
                if (!_running)
                {
                    _running = true;
                    _clock = Stopwatch.StartNew(); _last = 0;
                    CompositionTarget.Rendering += OnFrame;
                    _surfaceTimer.Start();
                }
            }));
        }

        void EnsureThread()
        {
            if (_d != null) return;
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _d = Dispatcher.CurrentDispatcher;
                _surfaceTimer = new DispatcherTimer(DispatcherPriority.Normal, _d) { Interval = TimeSpan.FromMilliseconds(33) };
                _surfaceTimer.Tick += (s, e) => { try { RefreshSurfaces(); } catch (Exception ex) { Log.Error(ex, "Weather surfaces"); } };
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "MonitorDeck weather" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait(3000);
        }

        void Stop()
        {
            _d?.BeginInvoke(new Action(() =>
            {
                if (_running) CompositionTarget.Rendering -= OnFrame;
                _running = false;
                _surfaceTimer?.Stop();
                foreach (var s in _skies) s.Close();
                _skies.Clear();
                _sim.Particles.Clear();
                _sim.Piles.Clear();
            }));
        }

        public void Dispose()
        {
            Stop();
            _d?.BeginInvokeShutdown(DispatcherPriority.Background);
            _d = null;
        }

        // ---------------- the layers ----------------

        void BuildSkies()
        {
            foreach (var s in _skies) s.Close();
            _skies.Clear();
            var mons = Monitors.GetAll();
            _sim.Screens = mons.Select(m => m.Bounds).ToList();
            foreach (var m in mons)
            {
                var sky = new Sky(m.Bounds, _sim, _inFront);
                sky.Open();
                _skies.Add(sky);
            }
            RefreshSurfaces();
        }

        void OnFrame(object sender, EventArgs e)
        {
            // Paced by the screen's own frame times, so motion is even: every frame on a 60 Hz screen, a steady every
            // 2nd or 3rd frame on faster ones (never a mix of skipped and drawn frames, which looks jerky).
            double now = e is RenderingEventArgs re ? re.RenderingTime.TotalSeconds : _clock.Elapsed.TotalSeconds;
            double dt = now - _last;
            if (_last == 0) { _last = now; return; }
            if (dt < 1 / 65.0) return;
            _last = now;
            if (dt > 0.1) dt = 1 / 60.0; // after a pause (the PC was busy or asleep), carry on instead of jumping ahead
            try
            {
                Win32.GetCursorPos(out var cur);
                _sim.SetCursor(cur.X, cur.Y, dt);
                _sim.Step(dt);
                foreach (var s in _skies) if (s.Showing) s.View.InvalidateVisual();
            }
            catch (Exception ex) { Log.Error(ex, "Weather frame"); }
        }

        // ---------------- what things can land on ----------------

        int _zTick;

        void RefreshSurfaces()
        {
            if (!_running && _skies.Count == 0) return;
            _zTick++;
            var mons = Monitors.GetAll();
            if (mons.Count != _skies.Count || mons.Any(m => !_skies.Any(s => s.Area.SameAs(m.Bounds)))) { BuildSkies(); return; }

            var (wins, bars) = ScanWindows();

            // Hide on a screen where a full-screen app is in front (a game or a video).
            var fgFrame = FullScreenFrame();
            foreach (var s in _skies)
            {
                bool full = fgFrame.Width > 0 && fgFrame.Left <= s.Area.Left && fgFrame.Top <= s.Area.Top && fgFrame.Right >= s.Area.Right && fgFrame.Bottom >= s.Area.Bottom;
                s.Show(!full);
                if (!_inFront) s.KeepAtBottom();
                else if (_zTick % 30 == 0) s.KeepOnTop(); // about once a second: stay above widgets and windows that are pinned on top
            }

            // Desktop icons come from a slower lookup, refreshed in the background.
            if ((DateTime.UtcNow - _iconsAt).TotalSeconds > 4 && Interlocked.Exchange(ref _iconsBusy, 1) == 0)
            {
                _iconsAt = DateTime.UtcNow;
                Task.Run(() => { try { _icons = ReadIcons(); } catch { } finally { _iconsBusy = 0; } });
            }
            _sim.SetSurfaces(BuildSurfaces(wins, bars, _icons, mons.Select(m => (m.Bounds, m.WorkArea)).ToList()));
        }

        /// <summary>
        /// Visible windows, top first ("w:" + handle), and the taskbars ("bar:" + handle): MonitorDeck's and Windows' own.
        /// MonitorDeck's widgets, dock and settings window count as windows; its overlays (weather, pet, effects) don't.
        /// </summary>
        public static (List<(string Key, RECT R)> Wins, List<(string Key, RECT R)> Bars) ScanWindows()
        {
            var wins = new List<(string Key, RECT R)>();
            var bars = new List<(string Key, RECT R)>();
            uint own = (uint)Environment.ProcessId;
            Win32.EnumWindows((h, l) =>
            {
                if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h)) return true;
                if (WindowUtil.GetPid(h) == own)
                {
                    var title = WindowUtil.GetTitle(h);
                    if (title == "MonitorDeck taskbar") { Win32.GetWindowRect(h, out var br); if (br.Width > 0) bars.Add(("bar:" + h, br)); }
                    else if (title == "MonitorDeck widget" || title == "MonitorDeck dock" || WindowUtil.IsAppWindow(h))
                    {
                        var r = WindowUtil.GetFrame(h);
                        if (r.Width > 30 && r.Height > 20 && !WindowUtil.IsCloaked(h)) wins.Add(("w:" + h, r));
                    }
                    return true;
                }
                if (WindowUtil.IsShell(h))
                {
                    var c = WindowUtil.GetClass(h);
                    if ((c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") && !WindowUtil.IsCloaked(h)) { Win32.GetWindowRect(h, out var tr); if (tr.Width > 0 && tr.Height > 0) bars.Add(("bar:" + h, tr)); }
                    return true;
                }
                if (WindowUtil.IsAppWindow(h)) { var r = WindowUtil.GetFrame(h); if (r.Width > 30 && r.Height > 30) wins.Add(("w:" + h, r)); }
                return true;
            }, IntPtr.Zero);
            return (wins, bars);
        }

        /// <summary>The frame of the window in front if it's an app (else empty); covering a whole screen means full screen.</summary>
        public static RECT FullScreenFrame()
        {
            var fg = Win32.GetForegroundWindow();
            return fg != IntPtr.Zero && WindowUtil.IsAppWindow(fg) ? WindowUtil.GetFrame(fg) : default;
        }

        /// <summary>Adds the parts of the top edge of <paramref name="r"/> that the rectangles in front don't cover.</summary>
        public static void AddExposedEdge(List<WeatherSim.Surface> list, string key, RECT r, byte type, IEnumerable<RECT> above)
        {
            var pieces = new List<(double A, double B)> { (r.Left, r.Right) };
            double y = r.Top - 1;
            foreach (var o in above)
            {
                if (!(o.Top <= y && o.Bottom > y)) continue;
                var next = new List<(double, double)>();
                foreach (var (a, b) in pieces)
                {
                    if (o.Right <= a || o.Left >= b) { next.Add((a, b)); continue; }
                    if (o.Left > a) next.Add((a, o.Left));
                    if (o.Right < b) next.Add((o.Right, b));
                }
                pieces = next;
                if (pieces.Count == 0) return;
            }
            foreach (var (a, b) in pieces)
                if (b - a >= 6) list.Add(new WeatherSim.Surface { Key = key, Anchor = r.Left, Width = r.Width, X0 = a, X1 = b, Y = r.Top, Type = type });
        }

        /// <summary>
        /// The exposed top edges of everything: windows (not counting the parts covered by windows in front or
        /// windows pushed against the top of the screen, like maximized ones), taskbars, icons and screen bottoms.
        /// </summary>
        public static List<WeatherSim.Surface> BuildSurfaces(List<(string Key, RECT R)> wins, List<(string Key, RECT R)> bars, List<RECT> icons, List<(RECT Bounds, RECT Work)> screens)
        {
            var list = new List<WeatherSim.Surface>();
            void AddEdge(string key, RECT r, byte type, IEnumerable<RECT> above) => AddExposedEdge(list, key, r, type, above);
            var barRects = bars.Select(b => b.R).ToList();
            foreach (var b in bars) AddEdge(b.Key, b.R, 1, Enumerable.Empty<RECT>());
            for (int k = 0; k < wins.Count; k++)
            {
                var r = wins[k].R;
                // A window pressed against the top of its screen (maximized, snapped) has no top to land on.
                if (screens.Any(s => r.Left < s.Bounds.Right && r.Right > s.Bounds.Left && r.Top <= Math.Max(s.Bounds.Top, s.Work.Top) + 8 && r.Top >= s.Bounds.Top - 20)) continue;
                AddEdge(wins[k].Key, r, 0, barRects.Concat(wins.Take(k).Select(w => w.R)));
            }
            var all = barRects.Concat(wins.Select(w => w.R)).ToList();
            for (int i = 0; i < icons.Count; i++)
            {
                var ic = icons[i];
                AddEdge("i:" + ic.Left + "," + ic.Top, new RECT(ic.Left + 6, ic.Top + 4, ic.Right - 6, ic.Bottom), 2, all);
            }
            for (int i = 0; i < screens.Count; i++)
            {
                var b = screens[i].Bounds;
                AddEdge("g:" + i, new RECT(b.Left, b.Bottom, b.Right, b.Bottom + 10), 3, Enumerable.Empty<RECT>());
            }
            return list;
        }

        /// <summary>Desktop icon rectangles (screen pixels), read through UI Automation. Empty if icons are hidden.</summary>
        static List<RECT> ReadIcons()
        {
            var list = new List<RECT>();
            IntPtr defView = IntPtr.Zero;
            var progman = Win32.FindWindow("Progman", null);
            if (progman != IntPtr.Zero) defView = Win32.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero)
                for (var w = Win32.FindWindowEx(IntPtr.Zero, IntPtr.Zero, "WorkerW", null); w != IntPtr.Zero && defView == IntPtr.Zero; w = Win32.FindWindowEx(IntPtr.Zero, w, "WorkerW", null))
                    defView = Win32.FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero) return list;
            var lv = Win32.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
            if (lv == IntPtr.Zero || !Win32.IsWindowVisible(lv)) return list;
            var items = AutomationElement.FromHandle(lv).FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition);
            foreach (AutomationElement it in items)
            {
                var r = it.Current.BoundingRectangle;
                if (r.IsEmpty || r.Width < 10) continue;
                list.Add(new RECT((int)r.Left, (int)r.Top, (int)r.Right, (int)r.Bottom));
                if (list.Count > 300) break;
            }
            return list;
        }

        // ---------------- one monitor's layer ----------------

        sealed class Sky : Window
        {
            public RECT Area { get; }
            public WeatherView View { get; }
            public bool Showing { get; private set; }
            readonly bool _front;
            IntPtr _hwnd;

            [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int L, R, T, B; }
            [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);
            [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
            [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);

            public Sky(RECT area, WeatherSim sim, bool front)
            {
                Area = area;
                _front = front;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                ShowActivated = false;
                Topmost = front;
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -32000; Top = -32000; Width = 1; Height = 1;
                Title = "MonitorDeck weather";
                View = new WeatherView(sim, area);
                Content = View;
            }

            public void Open()
            {
                _hwnd = new WindowInteropHelper(this).EnsureHandle();
                // See-through (WPF's own per-pixel transparency) and click-through.
                Win32.SetExStyle(_hwnd, Win32.GetExStyle(_hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | 0x20 /* WS_EX_TRANSPARENT */);
                if (!_front)
                {
                    // Owned by the desktop and kept at the bottom: above the wallpaper and icons, behind every window.
                    var desktop = Win32.FindWindow("Progman", null);
                    if (desktop != IntPtr.Zero) SetWindowLongPtr(_hwnd, -8 /* GWLP_HWNDPARENT */, desktop);
                }
                Show();
                Show(true);
                KeepClickThrough();
                var dpi = VisualTreeHelper.GetDpi(this);
                View.RenderTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
                DpiChanged += (s, e) => View.RenderTransform = new ScaleTransform(1 / e.NewDpi.DpiScaleX, 1 / e.NewDpi.DpiScaleY);
            }

            /// <summary>Click-through needs "transparent" on top of "layered"; puts it back if anything took it off.</summary>
            void KeepClickThrough()
            {
                long ex = Win32.GetExStyle(_hwnd);
                const long want = 0x20 /* WS_EX_TRANSPARENT */ | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW;
                if ((ex & want) != want) Win32.SetExStyle(_hwnd, ex | want);
            }

            public void Show(bool on)
            {
                if (_hwnd == IntPtr.Zero) return;
                KeepClickThrough();
                if (on)
                {
                    if (!Showing)
                        Win32.SetWindowPos(_hwnd, _front ? Win32.HWND_TOPMOST : new IntPtr(1) /* HWND_BOTTOM */, Area.Left, Area.Top, Area.Width, Area.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
                }
                else if (Showing) Win32.ShowWindow(_hwnd, 0);
                Showing = on;
            }

            public void KeepOnTop()
            {
                if (Showing) Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            }

            public void KeepAtBottom()
            {
                if (Showing) Win32.SetWindowPos(_hwnd, new IntPtr(1), 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            }
        }
    }

    /// <summary>Draws the weather for one screen area (in pixels; the window scales it to its own units).</summary>
    public sealed class WeatherView : FrameworkElement
    {
        readonly WeatherSim _sim;
        readonly RECT _area;

        public WeatherView(WeatherSim sim, RECT area)
        {
            _sim = sim;
            _area = area;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc) => WeatherArt.Draw(dc, _sim, _area);
    }

    /// <summary>The look of the weather: rain streaks and splashes, soft snowflakes, snow piles and leaves.</summary>
    public static class WeatherArt
    {
        static readonly Pen RainFar = FrozenPen(Color.FromArgb(95, 200, 215, 235), 1.1);
        static readonly Pen RainNear = FrozenPen(Color.FromArgb(165, 215, 228, 245), 1.7);
        static readonly Pen Droplet = FrozenPen(Color.FromArgb(150, 220, 232, 248), 1.4);
        static readonly Pen PileEdge = FrozenPen(Color.FromArgb(120, 255, 255, 255), 1.2);
        static readonly Brush PileFill = MakePileFill();
        static readonly BitmapSource Flake = MakeFlake();
        static readonly BitmapSource[] LeafArt = Enumerable.Range(0, 6).Select(MakeLeaf).ToArray();

        static Pen FrozenPen(Color c, double w) { var p = new Pen(new SolidColorBrush(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

        static Brush MakePileFill()
        {
            var b = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(250, 255, 255, 255), 0), new GradientStop(Color.FromArgb(240, 232, 240, 252), 0.6), new GradientStop(Color.FromArgb(225, 205, 218, 238), 1),
            }, 90);
            b.Freeze();
            return b;
        }

        public static void Draw(DrawingContext dc, WeatherSim sim, RECT area)
        {
            double ox = area.Left, oy = area.Top;

            // Snow piles along each exposed edge on this screen.
            foreach (var s in sim.Surfaces)
            {
                if (s.X1 < area.Left || s.X0 > area.Right || s.Y < area.Top || s.Y > area.Bottom + 12) continue;
                if (!sim.Piles.TryGetValue(s.Key, out var pile)) continue;
                int i0 = Math.Max(0, (int)((s.X0 - pile.Anchor) / WeatherSim.Bin)), i1 = Math.Min(pile.H.Length - 1, (int)((s.X1 - pile.Anchor) / WeatherSim.Bin));
                if (i1 < i0) continue;
                bool any = false;
                for (int i = i0; i <= i1; i++) if (pile.H[i] > 0.4) { any = true; break; }
                if (!any) continue;
                // A soft, rounded top: the heights are smoothed over a few neighbours and drawn as curves through
                // the midpoints, so single flakes landing don't make the edge flicker in little steps.
                double H(int i)
                {
                    double sum = 0, wsum = 0;
                    for (int k = -3; k <= 3; k++)
                    {
                        int j = i + k;
                        if (j < 0 || j >= pile.H.Length) continue;
                        double wk = 4 - Math.Abs(k);
                        sum += pile.H[j] * wk; wsum += wk;
                    }
                    return wsum > 0 ? sum / wsum : 0;
                }
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    double baseY = s.Y - oy + 1;
                    c.BeginFigure(new Point(s.X0 - ox, baseY), true, true);
                    Point Top(int i) => new Point(Math.Clamp(pile.Anchor + (i + 0.5) * WeatherSim.Bin, s.X0, s.X1) - ox, baseY - H(i));
                    var prev = Top(i0);
                    c.LineTo(prev, true, true);
                    for (int i = i0 + 1; i <= i1; i++)
                    {
                        var cur = Top(i);
                        c.QuadraticBezierTo(prev, new Point((prev.X + cur.X) / 2, (prev.Y + cur.Y) / 2), true, true);
                        prev = cur;
                    }
                    c.LineTo(prev, true, true);
                    c.LineTo(new Point(s.X1 - ox, baseY), true, true);
                }
                g.Freeze();
                dc.DrawGeometry(PileFill, PileEdge, g);
            }

            // Rain: one shape for all the far streaks, one for the near ones, one for the splashes.
            var far = new StreamGeometry(); var near = new StreamGeometry(); var drops = new StreamGeometry();
            bool anyFar = false, anyNear = false, anyDrops = false;
            using (var cf = far.Open())
            using (var cn = near.Open())
            using (var cd = drops.Open())
            {
                foreach (var p in sim.Particles)
                {
                    if (p.X < area.Left - 40 || p.X > area.Right + 40 || p.Y < area.Top - 60 || p.Y > area.Bottom + 10) continue;
                    if (p.Kind == WeatherSim.Kind.Rain)
                    {
                        double v = Math.Max(1, Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy));
                        var c = p.Depth < 0.6 ? cf : cn;
                        c.BeginFigure(new Point(p.X - ox, p.Y - oy), false, false);
                        c.LineTo(new Point(p.X - ox - p.Vx / v * p.Size, p.Y - oy - p.Vy / v * p.Size), true, false);
                        if (p.Depth < 0.6) anyFar = true; else anyNear = true;
                    }
                    else if (p.Kind == WeatherSim.Kind.Splash)
                    {
                        cd.BeginFigure(new Point(p.X - ox, p.Y - oy), false, false);
                        cd.LineTo(new Point(p.X - ox - p.Vx * 0.012, p.Y - oy - p.Vy * 0.012), true, false);
                        anyDrops = true;
                    }
                }
            }
            if (anyFar) { far.Freeze(); dc.DrawGeometry(null, RainFar, far); }
            if (anyNear) { near.Freeze(); dc.DrawGeometry(null, RainNear, near); }
            if (anyDrops) { drops.Freeze(); dc.DrawGeometry(null, Droplet, drops); }

            // Snowflakes and leaves.
            foreach (var p in sim.Particles)
            {
                if (p.X < area.Left - 40 || p.X > area.Right + 40 || p.Y < area.Top - 60 || p.Y > area.Bottom + 10) continue;
                if (p.Kind == WeatherSim.Kind.Snow || p.Kind == WeatherSim.Kind.Clump)
                {
                    double r = p.Size * (p.Kind == WeatherSim.Kind.Clump ? 1.8 : 1.6);
                    dc.DrawImage(Flake, new Rect(p.X - ox - r, p.Y - oy - r, r * 2, r * 2));
                }
                else if (p.Kind == WeatherSim.Kind.Leaf)
                {
                    double fade = p.Life == double.MaxValue ? 1 : Math.Clamp((p.Life - p.Age) / 1.5, 0, 1);
                    double flip = p.Resting ? 1 : Math.Cos(p.Age * 3.1 + p.Ph); // tumbling
                    if (Math.Abs(flip) < 0.15) flip = 0.15 * Math.Sign(flip == 0 ? 1 : flip);
                    var m = Matrix.Identity;
                    m.Scale(flip, p.Resting ? 0.55 : 1); // lying flat it's seen edge-on-ish
                    m.Rotate(p.Rot);
                    m.Translate(p.X - ox, p.Y - oy);
                    dc.PushTransform(new MatrixTransform(m));
                    if (fade < 1) dc.PushOpacity(fade);
                    dc.DrawImage(LeafArt[p.Look % LeafArt.Length], new Rect(-p.Size / 2, -p.Size / 2, p.Size, p.Size));
                    if (fade < 1) dc.Pop();
                    dc.Pop();
                }
            }
        }

        static BitmapSource MakeFlake()
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var b = new RadialGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(255, 255, 255, 255), 0), new GradientStop(Color.FromArgb(235, 250, 252, 255), 0.35), new GradientStop(Color.FromArgb(0, 235, 242, 255), 1),
                });
                dc.DrawEllipse(b, null, new Point(16, 16), 16, 16);
            }
            var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>Six autumn leaves drawn from scratch: maple-like, oval and birch shapes in reds, oranges, golds and browns.</summary>
        static BitmapSource MakeLeaf(int look)
        {
            (Color A, Color B)[] colors =
            {
                (Color.FromRgb(214, 58, 30), Color.FromRgb(150, 26, 18)), (Color.FromRgb(240, 140, 30), Color.FromRgb(196, 82, 18)),
                (Color.FromRgb(246, 196, 52), Color.FromRgb(206, 140, 26)), (Color.FromRgb(160, 96, 48), Color.FromRgb(104, 58, 28)),
                (Color.FromRgb(232, 92, 40), Color.FromRgb(176, 46, 22)), (Color.FromRgb(196, 168, 54), Color.FromRgb(134, 112, 34)),
            };
            var (ca, cb) = colors[look];
            const double S = 64, c = S / 2;
            Geometry shape;
            if (look % 3 == 0)
            {
                // Maple-like: five pointed lobes.
                var fig = new PathFigure { IsClosed = true, IsFilled = true };
                double[] r = { 30, 13, 26, 12, 22, 14, 10, 14, 22, 12, 26, 13 };
                for (int i = 0; i < r.Length; i++)
                {
                    double ang = -Math.PI / 2 + i * Math.PI * 2 / r.Length;
                    var pt = new Point(c + Math.Cos(ang) * r[i], c + 2 + Math.Sin(ang) * r[i]);
                    if (i == 0) fig.StartPoint = pt; else fig.Segments.Add(new LineSegment(pt, true));
                }
                shape = new PathGeometry(new[] { fig });
            }
            else if (look % 3 == 1)
                shape = Geometry.Parse("M 32,4 C 50,14 54,36 32,60 C 10,36 14,14 32,4 Z"); // oval, pointed
            else
                shape = Geometry.Parse("M 32,6 C 46,12 52,30 40,46 L 32,58 L 24,46 C 12,30 18,12 32,6 Z"); // birch-like
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var fill = new RadialGradientBrush(ca, cb) { GradientOrigin = new Point(0.35, 0.3), RadiusX = 0.8, RadiusY = 0.8 };
                dc.DrawGeometry(fill, new Pen(new SolidColorBrush(Color.FromArgb(200, (byte)(cb.R * 0.7), (byte)(cb.G * 0.7), (byte)(cb.B * 0.7))), 1.2), shape);
                var vein = new Pen(new SolidColorBrush(Color.FromArgb(150, (byte)(cb.R * 0.6), (byte)(cb.G * 0.55), (byte)(cb.B * 0.5))), 1.1);
                dc.DrawLine(vein, new Point(c, 8), new Point(c, 60)); // midrib, on into the stem
                for (int i = 0; i < 3; i++)
                {
                    double y = 18 + i * 10;
                    dc.DrawLine(vein, new Point(c, y + 6), new Point(c - 11 + i * 2, y));
                    dc.DrawLine(vein, new Point(c, y + 6), new Point(c + 11 - i * 2, y));
                }
            }
            var rtb = new RenderTargetBitmap((int)S, (int)S, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }
}
