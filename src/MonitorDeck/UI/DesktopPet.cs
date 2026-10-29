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
        CatSounds _sounds;
        CatCamera _camera;
        double _still, _struggle;
        POINT _lastCur;
        Point? _lastSet;
        bool _leftWasDown;
        Vector _lastPull;
        readonly List<double> _reversals = new List<double>();

        /// <summary>Starts or stops the camera watcher (only while the cat is shown and the setting is on).</summary>
        void SetCamera(bool on)
        {
            if (_cat != null) _cat.Watching = on;
            if (on && _camera == null)
            {
                var cam = new CatCamera();
                _camera = cam;
                cam.Seen += (here, x, size) => _d?.BeginInvoke(new Action(() => { if (_camera == cam) _cat?.See(here, x, size); }));
                System.Threading.Tasks.Task.Run(async () =>
                {
                    await cam.StartAsync();
                    if (cam.Problem != null) Log.Info("Desktop pet camera: " + cam.Problem);
                });
            }
            else if (!on && _camera != null)
            {
                _camera.Dispose();
                _camera = null;
                if (_cat != null) _cat.PersonHere = false;
            }
        }

        public void Configure(PetSettings s)
        {
            if (s == null || !s.Enabled) { Stop(); return; }
            double size = s.Size / 100.0, activity = s.Activity / 100.0, volume = s.Volume / 100.0;
            bool swat = s.SwatWindows, sounds = s.Sounds, camera = s.UseCamera, play = s.PlayWithPointer;
            EnsureThread();
            _d.BeginInvoke(new Action(() =>
            {
                _sizeSetting = size;
                _sounds ??= new CatSounds();
                _sounds.On = sounds;
                _sounds.Volume = volume;
                if (_cat == null)
                {
                    _cat = new CatBrain();
                    var mon = Monitors.GetAll().First(m => m.IsPrimary);
                    _cat.X = mon.WorkArea.Left + mon.WorkArea.Width * 0.3;
                    _cat.Y = mon.WorkArea.Top + 40; // drops in from above
                    _cat.Nudge = NudgeWindow;
                    _cat.Sound = what => _sounds?.Play(what);
                }
                _cat.Activity = activity;
                _cat.MaySwat = swat;
                _cat.MayPlay = play;
                if (!play) _cat.LetGo();
                SetCamera(camera);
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
                SetCamera(false);
                _sounds?.Dispose();
                _sounds = null;
                _lastSet = null;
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
                bool left = (Win32.GetAsyncKeyState(0x01) & 0x8000) != 0;
                bool button = left || (Win32.GetAsyncKeyState(0x02) & 0x8000) != 0;
                // Picking the cat up: a press on it starts the drag even if the click didn't reach its (moving) window,
                // and letting go of the button always ends it.
                if (left && !_leftWasDown && !_win.Dragging && _lastSet == null && _win.IsOnCat(cur)) _win.BeginDrag();
                if (!left && _win.Dragging) _win.EndDrag();
                _leftWasDown = left;
                // The pointer in the cat's paws: a tug-of-war. Each frame the cat pulls it back; the person has to shake it
                // back and forth hard for a moment to get it free (Esc always frees it).
                if (_lastSet is Point set)
                {
                    var off = new Vector(cur.X - set.X, cur.Y - set.Y);
                    _struggle *= Math.Exp(-dt * 1.4);
                    if (off.Length > 2)
                    {
                        _struggle += off.Length;
                        if (off.Length > 6 && _lastPull.Length > 6 && off * _lastPull < 0) _reversals.Add(_cat.Clock); // changed direction
                        _lastPull = off;
                    }
                    _reversals.RemoveAll(t => _cat.Clock - t > 1.5);
                    bool escape = (Win32.GetAsyncKeyState(0x1B) & 0x8000) != 0;
                    if ((_struggle > 900 && _reversals.Count >= 3) || escape || _cat.T > 8)
                    {
                        _cat.LetGo();
                        _lastSet = null;
                        _still = 0;
                        _struggle = 0;
                        _reversals.Clear();
                    }
                }
                else { _struggle = 0; _reversals.Clear(); _lastPull = default; }
                // How long the pointer has been still (moves the cat makes don't count); it won't hunt while a button's held.
                bool moved = Math.Abs(cur.X - _lastCur.X) + Math.Abs(cur.Y - _lastCur.Y) > 1 && _lastSet == null;
                _still = moved || button ? 0 : _still + dt;
                _lastCur = cur;
                _cat.CursorStill = _still;
                // Looking: at the pointer, or at the person in front of the screen when the pointer's been left alone.
                if (_cat.PersonHere && _still > 3 && _cat.Hold == null)
                {
                    _cat.LookX = _cat.X + _cat.PersonX * 400 * _cat.Scale;
                    _cat.LookY = _cat.Y - 60 * _cat.Scale;
                }
                else { _cat.LookX = cur.X; _cat.LookY = cur.Y; }
                if (_win.Dragging) _cat.HoldAt(cur.X, cur.Y);
                _cat.Step(dt);
                if (_cat.Hold is Point h && !_win.Dragging)
                {
                    Win32.SetCursorPos((int)Math.Round(h.X), (int)Math.Round(h.Y));
                    _lastSet = new Point(Math.Round(h.X), Math.Round(h.Y));
                    _lastCur = new POINT { X = (int)_lastSet.Value.X, Y = (int)_lastSet.Value.Y };
                }
                else _lastSet = null;
                // On a window (or climbing one): sit just above it, so windows in front of it cover the cat too.
                // On a taskbar, the ground, in the air, in your hand or hunting: on top of everything.
                var zKey = _win.Dragging || _cat.Hold != null ? null : _cat.ZKey;
                var under = KeyHandle(zKey);
                _win.StackAbove(under != IntPtr.Zero && !WindowUtil.IsOwn(under) ? under : IntPtr.Zero);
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
                Topmost = false; // its place among the windows is managed by StackAbove
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -32000; Top = -32000; Width = 1; Height = 1;
                Title = "MonitorDeck pet";
                _view = new CatView(cat);
                Content = _view;
                _view.MouseLeftButtonDown += (s, e) => { BeginDrag(); _view.CaptureMouse(); e.Handled = true; };
                _view.MouseLeftButtonUp += (s, e) => { EndDrag(); e.Handled = true; };
                // Losing the capture (another window took it) doesn't end the drag: the button being let go does (see DesktopPet.OnFrame).
            }

            /// <summary>Picks the cat up where the pointer is (from a click on its window, or the pet's own check for a press on it).</summary>
            public void BeginDrag()
            {
                if (Dragging) return;
                Win32.GetCursorPos(out var p);
                _downAt = new Point(p.X, p.Y);
                _downTime = DateTime.UtcNow;
                Dragging = true;
                _cat.Grab(p.X, p.Y);
            }

            /// <summary>Lets the cat go (a quick click without moving it counts as petting).</summary>
            public void EndDrag()
            {
                if (!Dragging) return;
                Dragging = false;
                if (_view.IsMouseCaptured) _view.ReleaseMouseCapture();
                Win32.GetCursorPos(out var p);
                bool click = Math.Abs(p.X - _downAt.X) + Math.Abs(p.Y - _downAt.Y) < 6 && (DateTime.UtcNow - _downTime).TotalSeconds < 0.4;
                _cat.Release(click);
            }

            // ---------------- where it sits among the windows ----------------

            IntPtr _zAfter = new IntPtr(-99);
            int _zTick;

            /// <summary>
            /// Puts the cat just above window <paramref name="under"/> in the stack of windows, so windows in front of that
            /// one cover the cat too (climbing up a window that's behind another, it goes behind the other one).
            /// Zero puts it back on top of everything.
            /// </summary>
            public void StackAbove(IntPtr under)
            {
                if (_hwnd == IntPtr.Zero) return;
                IntPtr after;
                if (under == IntPtr.Zero || !Win32.IsWindow(under)) after = Win32.HWND_TOPMOST;
                else
                {
                    // The window directly above it (skipping the cat itself): the cat goes right under that one.
                    after = Win32.GetWindow(under, 3 /* GW_HWNDPREV */);
                    while (after == _hwnd) after = Win32.GetWindow(after, 3);
                    if (after == IntPtr.Zero) after = IntPtr.Zero; // it's the top window: HWND_TOP
                }
                // Re-applied now and then too (about every 3/4 second), since clicking around reorders windows.
                if (after == _zAfter && _zTick++ % 15 != 0) return;
                _zAfter = after;
                if (after != Win32.HWND_TOPMOST)
                    Win32.SetWindowPos(_hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                Win32.SetWindowPos(_hwnd, after, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            }

            public void Open()
            {
                _hwnd = new WindowInteropHelper(this).EnsureHandle();
                // Never takes focus or shows in Alt+Tab; the see-through parts let clicks through by themselves.
                Win32.SetExStyle(_hwnd, Win32.GetExStyle(_hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE);
                Show();
                Follow();
                StackAbove(IntPtr.Zero);
            }

            /// <summary>Is a screen point on the cat's body (a generous oval, so a walking cat is easy to catch)?</summary>
            public bool IsOnCat(POINT p)
            {
                if (_hidden) return false;
                double s = _cat.Scale, cx = _cat.X, cy = _cat.State switch
                {
                    CatBrain.Act.Held => _cat.Y - 34 * s,
                    CatBrain.Act.Climb => _cat.Y + 18 * s,
                    CatBrain.Act.Sleep => _cat.Y - 12 * s,
                    _ => _cat.Y - 26 * s,
                };
                double dx = (p.X - cx) / (44 * s), dy = (p.Y - cy) / (34 * s);
                return dx * dx + dy * dy <= 1;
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
                var origin = CatArt.CanvasOrigin(_cat.Scale, out double cw, out double ch);
                int w = (int)cw, h = (int)ch;
                int x = (int)Math.Round(_cat.X - origin.X), y = (int)Math.Round(_cat.Y - origin.Y);
                if (x != _px || y != _py || w != _w || h != _h || _sw++ % 120 == 0)
                {
                    bool sized = w != _w || h != _h;
                    _px = x; _py = y; _w = w; _h = h;
                    // Position only: its place among the windows is looked after by StackAbove.
                    Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER | (sized ? 0 : Win32.SWP_NOSIZE));
                    var dpi = VisualTreeHelper.GetDpi(this);
                    _view.RenderTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
                    _view.Origin = origin;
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

}
