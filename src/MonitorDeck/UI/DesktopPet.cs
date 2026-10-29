using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The desktop cat: a small see-through window that follows the cat around (on its own thread), drawn fresh each
    /// frame from <see cref="CatBrain"/>. Its empty parts let clicks through; the cat itself can be clicked (it
    /// purrs), picked up and thrown. When it swats a window, that window really gets nudged a little.
    /// </summary>
    public sealed class DesktopPet : IDisposable
    {
        Thread _thread;
        Dispatcher _d;
        CatBrain _cat;
        PetWindow _win;
        DispatcherTimer _worldTimer;
        bool _running;
        double _last, _sizeSetting = 1;

        public void Configure(PetSettings s)
        {
            if (s == null || !s.Enabled) { Stop(); return; }
            double size = s.Size / 100.0, activity = s.Activity / 100.0; bool swat = s.SwatWindows;
            EnsureThread();
            _d.BeginInvoke(new Action(() =>
            {
                _sizeSetting = size;
                if (_cat == null)
                {
                    _cat = new CatBrain();
                    var mon = Monitors.GetAll().First(m => m.IsPrimary);
                    _cat.X = mon.WorkArea.Left + mon.WorkArea.Width * 0.3;
                    _cat.Y = mon.WorkArea.Top + 40; // drops in from above
                    _cat.Nudge = NudgeWindow;
                }
                _cat.Activity = activity;
                _cat.MaySwat = swat;
                if (_win == null) { _win = new PetWindow(_cat); _win.Open(); }
                if (!_running)
                {
                    _running = true;
                    _last = 0;
                    RefreshWorld();
                    CompositionTarget.Rendering += OnFrame;
                    _worldTimer.Start();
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
                _worldTimer = new DispatcherTimer(DispatcherPriority.Normal, _d) { Interval = TimeSpan.FromMilliseconds(50) };
                _worldTimer.Tick += (s, e) => { try { RefreshWorld(); } catch (Exception ex) { Log.Error(ex, "Pet world"); } };
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "MonitorDeck pet" };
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
                _worldTimer?.Stop();
                _win?.Close();
                _win = null;
                _cat = null;
            }));
        }

        public void Dispose()
        {
            Stop();
            _d?.BeginInvokeShutdown(DispatcherPriority.Background);
            _d = null;
        }

        void OnFrame(object sender, EventArgs e)
        {
            if (_cat == null || _win == null) return;
            double now = e is RenderingEventArgs re ? re.RenderingTime.TotalSeconds : 0;
            double dt = _last == 0 ? 1 / 60.0 : now - _last;
            if (dt < 1 / 65.0) return;
            _last = now;
            try
            {
                Win32.GetCursorPos(out var cur);
                _cat.LookX = cur.X; _cat.LookY = cur.Y;
                if (_win.Dragging) _cat.HoldAt(cur.X, cur.Y);
                _cat.Step(dt);
                _win.Follow();
            }
            catch (Exception ex) { Log.Error(ex, "Pet frame"); }
        }

        /// <summary>Where it can walk: the window tops, taskbars and screen bottoms the weather uses, refreshed 20 times a second.</summary>
        void RefreshWorld()
        {
            if (_cat == null) return;
            var mons = Monitors.GetAll();
            var (wins, bars) = Weather.ScanWindows();
            _cat.Screens = mons.Select(m => m.Bounds).ToList();
            _cat.Surfaces = Weather.BuildSurfaces(wins, bars, new List<RECT>(), mons.Select(m => (m.Bounds, m.WorkArea)).ToList());
            _cat.Windows = wins.Select(w =>
            {
                var h = KeyHandle(w.Key);
                bool nudge = h != IntPtr.Zero && !WindowUtil.IsOwn(h) && !Win32.IsZoomed(h) && WindowUtil.IsAppWindow(h);
                return (w.Key, w.R, nudge);
            }).ToList();
            _cat.Resync();
            // Size follows the screen's scale where the cat is.
            var mon = Monitors.FromPoint((int)_cat.X, (int)Math.Max(_cat.Y - 10, mons.Min(m => m.Bounds.Top)));
            _cat.Scale = _sizeSetting * Win32.ScaleForMonitor(Win32.MonitorFromPoint(new POINT { X = (int)_cat.X, Y = (int)_cat.Y - 10 }, Win32.MONITOR_DEFAULTTONEAREST));
            // Out of the way of a full-screen game or video.
            var full = Weather.FullScreenFrame();
            _win.Hide(full.Width > 0 && mon.Bounds.Left >= full.Left && mon.Bounds.Right <= full.Right && mon.Bounds.Top >= full.Top && mon.Bounds.Bottom <= full.Bottom && !_win.Dragging);
        }

        static IntPtr KeyHandle(string key) => key != null && key.StartsWith("w:") && long.TryParse(key.Substring(2), out var v) ? new IntPtr(v) : IntPtr.Zero;

        /// <summary>The cat smacked a window: it slides over a few pixels (eased over a few frames).</summary>
        void NudgeWindow(string key, int dx, int dy)
        {
            var h = KeyHandle(key);
            if (h == IntPtr.Zero || !Win32.IsWindow(h) || Win32.IsZoomed(h) || Win32.IsIconic(h) || WindowUtil.IsOwn(h)) return;
            Win32.GetWindowRect(h, out var start);
            int step = 0;
            var t = new DispatcherTimer(DispatcherPriority.Send, _d) { Interval = TimeSpan.FromMilliseconds(16) };
            t.Tick += (s, e) =>
            {
                step++;
                double k = 1 - Math.Pow(1 - step / 6.0, 3);
                Win32.SetWindowPos(h, IntPtr.Zero, start.Left + (int)Math.Round(dx * k), start.Top + (int)Math.Round(dy * k), 0, 0,
                    Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                if (step >= 6) t.Stop();
            };
            t.Start();
        }

        // ---------------- the window the cat lives in ----------------

        sealed class PetWindow : Window
        {
            readonly CatBrain _cat;
            readonly CatView _view;
            IntPtr _hwnd;
            int _w, _h, _px = int.MinValue, _py, _sw;
            bool _hidden;
            public bool Dragging { get; private set; }
            Point _downAt;
            DateTime _downTime;

            public PetWindow(CatBrain cat)
            {
                _cat = cat;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                ShowInTaskbar = false;
                ShowActivated = false;
                Topmost = true;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -32000; Top = -32000; Width = 1; Height = 1;
                Title = "MonitorDeck pet";
                _view = new CatView(cat);
                Content = _view;
                _view.MouseLeftButtonDown += (s, e) =>
                {
                    Win32.GetCursorPos(out var p);
                    _downAt = new Point(p.X, p.Y);
                    _downTime = DateTime.UtcNow;
                    Dragging = true;
                    _view.CaptureMouse();
                    _cat.Grab(p.X, p.Y);
                    e.Handled = true;
                };
                _view.MouseLeftButtonUp += (s, e) =>
                {
                    if (!Dragging) return;
                    Dragging = false;
                    _view.ReleaseMouseCapture();
                    Win32.GetCursorPos(out var p);
                    bool click = Math.Abs(p.X - _downAt.X) + Math.Abs(p.Y - _downAt.Y) < 6 && (DateTime.UtcNow - _downTime).TotalSeconds < 0.4;
                    _cat.Release(click);
                    e.Handled = true;
                };
                _view.LostMouseCapture += (s, e) => { if (Dragging) { Dragging = false; _cat.Release(false); } };
            }

            public void Open()
            {
                _hwnd = new WindowInteropHelper(this).EnsureHandle();
                // Never takes focus or shows in Alt+Tab; the see-through parts let clicks through by themselves.
                Win32.SetExStyle(_hwnd, Win32.GetExStyle(_hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE);
                Show();
                Follow();
            }

            public new void Hide(bool hide)
            {
                if (hide == _hidden || _hwnd == IntPtr.Zero) return;
                _hidden = hide;
                Win32.ShowWindow(_hwnd, hide ? 0 : 4 /* SW_SHOWNOACTIVATE */);
            }

            /// <summary>Moves the window so the cat's feet are at its spot, and redraws it.</summary>
            public void Follow()
            {
                if (_hwnd == IntPtr.Zero) return;
                int w = (int)Math.Ceiling(200 * _cat.Scale), h = (int)Math.Ceiling(170 * _cat.Scale);
                int x = (int)Math.Round(_cat.X - w / 2.0), y = (int)Math.Round(_cat.Y - h + 30 * _cat.Scale);
                if (x != _px || y != _py || w != _w || h != _h || _sw++ % 120 == 0)
                {
                    bool sized = w != _w || h != _h;
                    _px = x; _py = y; _w = w; _h = h;
                    Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE | (sized ? 0 : Win32.SWP_NOSIZE));
                    var dpi = VisualTreeHelper.GetDpi(this);
                    _view.RenderTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
                    _view.Origin = new Point(w / 2.0, h - 30 * _cat.Scale);
                }
                _view.InvalidateVisual();
            }
        }

        sealed class CatView : FrameworkElement
        {
            readonly CatBrain _cat;
            public Point Origin;
            public CatView(CatBrain cat) { _cat = cat; }

            protected override void OnRender(DrawingContext dc)
            {
                // A barely-there backing over the cat's body, so the whole cat can be grabbed (not just its painted pixels).
                CatArt.Draw(dc, _cat, Origin);
            }
        }
    }

    /// <summary>
    /// Draws the cat from simple shapes, in pixels, with its feet at the given point. An original drawing: a sleek
    /// black cat with yellow-green eyes, a faint light rim so it shows up on dark backgrounds, and a pose for each thing
    /// it does (walking, sitting, grooming, stretching, curled up asleep, crouching, leaping, climbing, swatting,
    /// dangling when held, purring).
    /// </summary>
    public static class CatArt
    {
        static readonly Brush Fur = Frozen(new LinearGradientBrush(Color.FromRgb(46, 46, 56), Color.FromRgb(14, 14, 18), 90));
        static readonly Brush FurSolid = Frozen(new SolidColorBrush(Color.FromRgb(20, 20, 26)));
        static readonly Pen Rim = FrozenPen(Color.FromArgb(90, 210, 215, 235), 1.3);
        static readonly Pen Limb = MakeLimb(6.2);
        static readonly Pen LimbRim = FrozenPen(Color.FromArgb(70, 210, 215, 235), 8.2, true);
        static readonly Brush Iris = Frozen(new RadialGradientBrush(Color.FromRgb(236, 246, 120), Color.FromRgb(150, 196, 40)));
        static readonly Brush Pupil = Frozen(new SolidColorBrush(Color.FromRgb(8, 8, 10)));
        static readonly Brush InnerEar = Frozen(new SolidColorBrush(Color.FromRgb(74, 50, 60)));
        static readonly Brush Nose = Frozen(new SolidColorBrush(Color.FromRgb(120, 78, 90)));
        static readonly Pen Lid = FrozenPen(Color.FromRgb(150, 196, 40), 1.4);
        static readonly Brush Heart = Frozen(new SolidColorBrush(Color.FromRgb(255, 105, 150)));
        static readonly Brush Catch = Frozen(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));

        static Brush Frozen(Brush b) { b.Freeze(); return b; }
        static Pen FrozenPen(Color c, double w, bool round = false)
        {
            var p = new Pen(new SolidColorBrush(c), w);
            if (round) { p.StartLineCap = p.EndLineCap = PenLineCap.Round; p.LineJoin = PenLineJoin.Round; }
            p.Freeze();
            return p;
        }
        static Pen MakeLimb(double w) { var p = new Pen(new SolidColorBrush(Color.FromRgb(20, 20, 26)), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }

        public static void Draw(DrawingContext dc, CatBrain c, Point feet)
        {
            double s = c.Scale, t = c.Clock;
            dc.PushTransform(new TranslateTransform(feet.X, feet.Y));
            dc.PushTransform(new ScaleTransform(s, s));
            // Something to grab: an invisible patch over the body.
            dc.DrawEllipse(Catch, null, new Point(0, c.State == CatBrain.Act.Held ? -28 : -22), 34, 28);
            if (c.State == CatBrain.Act.Climb)
            {
                // Up the wall: the walking pose turned to point up, belly to the window.
                dc.PushTransform(new ScaleTransform(c.Face, 1));
                dc.PushTransform(new RotateTransform(-90));
                Walk(dc, c, t * 0.8, climbing: true);
                dc.Pop(); dc.Pop();
            }
            else
            {
                dc.PushTransform(new ScaleTransform(c.Face, 1));
                switch (c.State)
                {
                    case CatBrain.Act.Walk: Walk(dc, c, t, false); break;
                    case CatBrain.Act.Groom: Sit(dc, c, t, groom: true); break;
                    case CatBrain.Act.Stretch: Stretch(dc, c); break;
                    case CatBrain.Act.Sleep: Sleep(dc, c, t); break;
                    case CatBrain.Act.Crouch:
                    case CatBrain.Act.Land: Crouch(dc, c, t); break;
                    case CatBrain.Act.Jump:
                    case CatBrain.Act.Fall: Leap(dc, c); break;
                    case CatBrain.Act.Swat: Sit(dc, c, t, swat: true); break;
                    case CatBrain.Act.Held: Held(dc, c, t); break;
                    case CatBrain.Act.Purr: Sit(dc, c, t, purr: true); break;
                    default: Sit(dc, c, t); break;
                }
                dc.Pop();
            }
            dc.Pop(); dc.Pop();
        }

        // ---------------- pieces ----------------

        static void Leg(DrawingContext dc, Point a, Point b)
        {
            dc.DrawLine(LimbRim, a, b);
            dc.DrawLine(Limb, a, b);
        }

        static void Tail(DrawingContext dc, Point a, Point c1, Point c2, Point b)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open()) { ctx.BeginFigure(a, false, false); ctx.BezierTo(c1, c2, b, true, true); }
            g.Freeze();
            dc.DrawGeometry(null, LimbRim, g);
            dc.DrawGeometry(null, Limb, g);
        }

        static void Body(DrawingContext dc, Point c, double rx, double ry, double angle = 0)
        {
            if (angle != 0) dc.PushTransform(new RotateTransform(angle, c.X, c.Y));
            dc.DrawEllipse(Fur, Rim, c, rx, ry);
            if (angle != 0) dc.Pop();
        }

        /// <summary>Head with ears, eyes (open, looking toward the pointer, blinking now and then, or closed) and nose.</summary>
        static void Head(DrawingContext dc, CatBrain cat, Point h, double r, bool closed = false, bool side = true, double tilt = 0)
        {
            if (tilt != 0) dc.PushTransform(new RotateTransform(tilt, h.X, h.Y));
            // Ears.
            foreach (var (bx, tipx) in side ? new[] { (-5.0, -3.5), (4.0, 6.5) } : new[] { (-7.0, -8.0), (6.0, 7.5) })
            {
                var ear = new StreamGeometry();
                using (var ctx = ear.Open())
                {
                    ctx.BeginFigure(new Point(h.X + bx - 4, h.Y - r * 0.55), true, true);
                    ctx.LineTo(new Point(h.X + tipx, h.Y - r - 8.5), true, true);
                    ctx.LineTo(new Point(h.X + bx + 5, h.Y - r * 0.75), true, true);
                }
                ear.Freeze();
                dc.DrawGeometry(FurSolid, Rim, ear);
                dc.DrawEllipse(InnerEar, null, new Point(h.X + (bx + tipx) / 2, h.Y - r * 0.85), 1.6, 3);
            }
            dc.DrawEllipse(Fur, Rim, h, r, r * 0.92);
            // Eyes: facing the way it's looking (side view) or both (front view).
            bool blink = !closed && (cat.Clock % 4.3) < 0.13;
            double lookX = 0, lookY = 0;
            if (!double.IsNaN(cat.LookX))
            {
                double dx = (cat.LookX - cat.X) * cat.Face, dy = cat.LookY - (cat.Y - 30 * cat.Scale), d = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
                if (d < 500) { lookX = dx / d * 1.1; lookY = dy / d * 1.1; }
            }
            var eyes = side ? new[] { new Point(h.X + r * 0.45, h.Y - r * 0.12) } : new[] { new Point(h.X - r * 0.38, h.Y - r * 0.1), new Point(h.X + r * 0.38, h.Y - r * 0.1) };
            foreach (var e in eyes)
            {
                if (closed || blink)
                {
                    var arc = new StreamGeometry();
                    using (var ctx = arc.Open()) { ctx.BeginFigure(new Point(e.X - 2.6, e.Y), false, false); ctx.QuadraticBezierTo(new Point(e.X, e.Y + 2.2), new Point(e.X + 2.6, e.Y), true, true); }
                    arc.Freeze();
                    dc.DrawGeometry(null, Lid, arc);
                }
                else
                {
                    dc.DrawEllipse(Iris, null, e, 2.9, 2.6);
                    dc.DrawEllipse(Pupil, null, new Point(e.X + lookX, e.Y + lookY), 0.9, 2.2);
                }
            }
            dc.DrawEllipse(Nose, null, side ? new Point(h.X + r * 0.92, h.Y + r * 0.22) : new Point(h.X, h.Y + r * 0.3), 1.3, 1);
            if (tilt != 0) dc.Pop();
        }

        // ---------------- poses (facing right, feet at 0,0, y up is negative) ----------------

        static void Walk(DrawingContext dc, CatBrain c, double t, bool climbing)
        {
            double p = t * 9, bob = Math.Sin(p * 2) * 1.2;
            Tail(dc, new Point(-22, -24), new Point(-38, -30), new Point(-40, -50 + Math.Sin(t * 3) * 4), new Point(-30 + Math.Sin(t * 3) * 3, -58));
            double[] phases = { 0, Math.PI, Math.PI / 2, Math.PI * 1.5 };
            double[] hips = { -15, -11, 13, 17 };
            for (int i = 0; i < 4; i++)
            {
                double sw = Math.Sin(p + phases[i]);
                double lift = Math.Max(0, -Math.Cos(p + phases[i])) * 5;
                Leg(dc, new Point(hips[i], -16 + bob), new Point(hips[i] + sw * 7, -lift + (climbing ? 1 : 0)));
            }
            Body(dc, new Point(0, -23 + bob), 24, 11);
            Head(dc, c, new Point(25, -33 + bob), 10.5, tilt: climbing ? 75 : 0); // climbing: looks up the window
        }

        static void Sit(DrawingContext dc, CatBrain c, double t, bool groom = false, bool swat = false, bool purr = false)
        {
            Tail(dc, new Point(-14, -4), new Point(-22, 3), new Point(2, 5), new Point(16 + Math.Sin(t * 2.2) * 2, 1));
            Body(dc, new Point(-6, -11), 15, 10);          // haunches
            Body(dc, new Point(-1, -22), 13, 17, -12);     // chest
            Leg(dc, new Point(5, -22), new Point(8, -1));  // back front leg
            if (swat)
            {
                // Paw up, then a quick smack forward.
                double k = c.T < 0.35 ? c.T / 0.35 : c.T < 0.5 ? 1 - (c.T - 0.35) / 0.15 * 1.6 : Math.Max(0, (c.T - 0.5) / 0.5);
                var paw = c.T < 0.45 ? new Point(16, -40 * k - 22 * (1 - k)) : new Point(28, -22 + 6 * Math.Min(1, (c.T - 0.45) * 4));
                Leg(dc, new Point(9, -26), paw);
            }
            else if (groom)
            {
                double lick = Math.Sin(t * 8) * 2;
                Leg(dc, new Point(9, -24), new Point(17, -33 + lick));
            }
            else Leg(dc, new Point(10, -22), new Point(13, -1));
            if (groom) Head(dc, c, new Point(14, -36 + Math.Sin(t * 8) * 1.2), 10, closed: true, side: true, tilt: 22);
            else if (swat) Head(dc, c, new Point(8, -43), 10.5, side: true);
            else Head(dc, c, new Point(6, -43), 10.5, closed: purr, side: false);
            if (purr)
                for (int i = 0; i < 3; i++)
                {
                    double a = (c.T * 0.6 + i / 3.0) % 1;
                    DrawHeart(dc, new Point(12 + i * 6 + Math.Sin(a * 6 + i) * 4, -58 - a * 40), 4 + a * 3, 1 - a);
                }
        }

        static void Stretch(DrawingContext dc, CatBrain c)
        {
            double k = Math.Sin(Math.Min(1, c.T / (c.T < 0.8 ? 0.8 : 1.6)) * Math.PI);
            Tail(dc, new Point(-22, -30), new Point(-34, -44), new Point(-30, -60), new Point(-22, -64));
            Leg(dc, new Point(-14, -24), new Point(-14, 0));
            Leg(dc, new Point(-10, -24), new Point(-9, 0));
            Leg(dc, new Point(14, -14 + 6 * k), new Point(30 + 6 * k, 0));
            Leg(dc, new Point(18, -14 + 6 * k), new Point(34 + 6 * k, 0));
            Body(dc, new Point(0, -21 + 4 * k), 25, 10, 14 * k);
            Head(dc, c, new Point(28, -16 + 6 * k), 10, closed: k > 0.5);
        }

        static void Sleep(DrawingContext dc, CatBrain c, double t)
        {
            double breath = 1 + Math.Sin(t * 1.8) * 0.05;
            Body(dc, new Point(0, -10 * breath), 23, 10.5 * breath);
            Tail(dc, new Point(-20, -5), new Point(-28, 6), new Point(12, 7), new Point(24, -1));
            Head(dc, c, new Point(15, -12), 9.5, closed: true, side: true, tilt: 10);
            // Zzz drifting up.
            for (int i = 0; i < 3; i++)
            {
                double a = (t * 0.35 + i / 3.0) % 1;
                var ft = new FormattedText("z", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Italic, FontWeights.Bold, FontStretches.Normal),
                    8 + a * 8, new SolidColorBrush(Color.FromArgb((byte)(220 * (1 - a)), 230, 236, 255)), 1.0);
                dc.DrawText(ft, new Point(22 + a * 14 + Math.Sin(a * 7) * 3, -28 - a * 34));
            }
        }

        static void Crouch(DrawingContext dc, CatBrain c, double t)
        {
            double wiggle = c.State == CatBrain.Act.Crouch ? Math.Sin(t * 30) * 1.5 : 0;
            Tail(dc, new Point(-22, -14), new Point(-36, -16), new Point(-44, -22 + Math.Sin(t * 14) * 4), new Point(-50, -18));
            Leg(dc, new Point(-14, -10), new Point(-18 + wiggle, 0));
            Leg(dc, new Point(-10, -10), new Point(-12 + wiggle, 0));
            Leg(dc, new Point(14, -10), new Point(20, 0));
            Leg(dc, new Point(17, -10), new Point(24, 0));
            Body(dc, new Point(wiggle * 0.5, -15), 25, 9);
            Head(dc, c, new Point(26, -21), 10);
        }

        static void Leap(DrawingContext dc, CatBrain c)
        {
            double angle = Math.Clamp(Math.Atan2(c.Vy, Math.Max(1, Math.Abs(c.Vx))) * 180 / Math.PI, -45, 55);
            if (Math.Abs(c.Vx) < 60) angle = c.Vy < 0 ? -30 : 35;
            dc.PushTransform(new RotateTransform(angle, 0, -22));
            Tail(dc, new Point(-24, -24), new Point(-40, -26), new Point(-52, -32), new Point(-60, -30));
            Leg(dc, new Point(-16, -18), new Point(-34, -8));
            Leg(dc, new Point(-12, -18), new Point(-28, -6));
            Leg(dc, new Point(14, -20), new Point(36, -14));
            Leg(dc, new Point(18, -20), new Point(40, -18));
            Body(dc, new Point(0, -23), 28, 9.5);
            Head(dc, c, new Point(30, -30), 10);
            dc.Pop();
        }

        static void Held(DrawingContext dc, CatBrain c, double t)
        {
            // Dangling by the scruff: body hanging down, legs loose, tail swinging.
            double sway = Math.Sin(t * 3) * 6;
            dc.PushTransform(new RotateTransform(sway, 0, -56));
            Tail(dc, new Point(0, -8), new Point(4, 2), new Point(-6 + sway, 12), new Point(sway * 1.5, 22));
            Leg(dc, new Point(-6, -12), new Point(-8, 2));
            Leg(dc, new Point(6, -12), new Point(8, 2));
            Leg(dc, new Point(-7, -34), new Point(-11, -20));
            Leg(dc, new Point(7, -34), new Point(11, -20));
            Body(dc, new Point(0, -26), 11.5, 20);
            Head(dc, c, new Point(0, -50), 10.5, side: false);
            dc.Pop();
        }

        static void DrawHeart(DrawingContext dc, Point at, double size, double opacity)
        {
            var g = Geometry.Parse("M 0,3 C 0,0 4,-1 5,2 C 6,-1 10,0 10,3 C 10,6 5,9 5,10 C 5,9 0,6 0,3 Z");
            dc.PushOpacity(Math.Clamp(opacity, 0, 1));
            dc.PushTransform(new MatrixTransform(size / 10, 0, 0, size / 10, at.X - size / 2, at.Y - size / 2));
            dc.DrawGeometry(Heart, null, g);
            dc.Pop(); dc.Pop();
        }
    }
}
