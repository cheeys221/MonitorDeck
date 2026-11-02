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
    /// The desktop pets: each one a small see-through window that follows its pet around (all on one thread of their
    /// own), drawn fresh each frame from its <see cref="CatBrain"/>. Their empty parts let clicks through; a pet itself
    /// can be clicked (it's happy), picked up and thrown. Only one pet at a time gets to run off with the pointer.
    /// </summary>
    public sealed class DesktopPet : IDisposable
    {
        sealed class Pet
        {
            public string Id;
            public CatBrain Brain;
            public PetWindow Win;
            public string Voice = "Cat";
            public double Size = 1;
            public bool Explore = true;
        }

        Thread _thread;
        Dispatcher _d;
        readonly List<Pet> _pets = new List<Pet>();
        DispatcherTimer _worldTimer;
        bool _running;
        double _last;
        CatSounds _sounds;
        CatCamera _camera;
        bool _watching;
        // The pointer (there's only one, so this is shared by all the pets).
        double _still, _struggle;
        POINT _lastCur;
        Point? _lastSet;
        Pet _holder;
        bool _leftWasDown;
        Vector _lastPull;
        readonly List<double> _reversals = new List<double>();
        // Inside apps: what the pets can walk on and bat at, and the jiggles playing now.
        AppUiScanner _ui;
        readonly Dictionary<string, RECT> _bitRects = new Dictionary<string, RECT>();
        readonly HashSet<IntPtr> _effects = new HashSet<IntPtr>();
        int _wobbling;

        /// <summary>Starts or stops the camera watcher (only while pets are shown and the setting is on).</summary>
        void SetCamera(bool on)
        {
            _watching = on;
            foreach (var p in _pets) p.Brain.Watching = on;
            if (on && _camera == null)
            {
                var cam = new CatCamera();
                _camera = cam;
                cam.Seen += (here, x, size) => _d?.BeginInvoke(new Action(() => { if (_camera == cam) foreach (var p in _pets) p.Brain.See(here, x, size); }));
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
                foreach (var p in _pets) p.Brain.PersonHere = false;
            }
        }

        public void Configure(PetSettings s)
        {
            if (s == null || !s.Enabled || s.Pets == null || !s.Pets.Any(p => p.Show)) { Stop(); return; }
            double volume = s.Volume / 100.0;
            bool sounds = s.Sounds, camera = s.UseCamera;
            // A copy of what each shown pet should be (the settings object belongs to the main thread).
            var wanted = s.Pets.Where(p => p.Show).Select(p => (p.Id, Kind: PetKinds.Parse(p.Species),
                Look: PetLook.For(PetKinds.Parse(p.Species), p.Skin, p.Fur, p.Belly, p.Pattern, p.Pattern2, p.Marking, p.Eyes),
                p.Picture, p.Voice, Size: p.Size / 100.0, Activity: p.Activity / 100.0, p.SwatWindows, p.PlayWithPointer, p.ExploreApps)).ToList();
            EnsureThread();
            _d.BeginInvoke(new Action(() =>
            {
                _sounds ??= new CatSounds();
                _sounds.On = sounds;
                _sounds.Volume = volume;
                // Pets that were removed or hidden go away; new ones drop in; the rest are updated in place.
                foreach (var gone in _pets.Where(p => wanted.All(w => w.Id != p.Id)).ToList())
                {
                    if (_holder == gone) { gone.Brain.LetGo(); _holder = null; _lastSet = null; }
                    _sounds.StopPurr(gone.Id);
                    gone.Win.Close();
                    _pets.Remove(gone);
                }
                var mon = Monitors.GetAll().First(m => m.IsPrimary);
                int n = 0;
                foreach (var w in wanted)
                {
                    var pet = _pets.FirstOrDefault(p => p.Id == w.Id);
                    if (pet == null)
                    {
                        var brain = new CatBrain();
                        brain.X = mon.WorkArea.Left + mon.WorkArea.Width * (0.2 + 0.15 * (_pets.Count % 5));
                        brain.Y = mon.WorkArea.Top + 40; // drops in from above
                        pet = new Pet { Id = w.Id, Brain = brain };
                        var self = pet;
                        brain.Nudge = NudgeWindow;
                        brain.Sound = what => _sounds?.Play(what, self.Voice, self.Id);
                        pet.Win = new PetWindow(brain);
                        _pets.Add(pet);
                        pet.Win.Open();
                    }
                    if (pet.Brain.Kind != w.Kind) pet.Brain.Kind = w.Kind;
                    pet.Brain.Look = w.Look;
                    pet.Brain.Picture = w.Picture;
                    pet.Brain.Activity = w.Activity;
                    pet.Brain.MaySwat = w.SwatWindows;
                    pet.Brain.MayPlay = w.PlayWithPointer;
                    pet.Brain.Watching = camera;
                    if (!w.PlayWithPointer && _holder == pet) { pet.Brain.LetGo(); _holder = null; _lastSet = null; }
                    pet.Voice = w.Voice;
                    pet.Size = w.Size;
                    pet.Explore = w.ExploreApps;
                    n++;
                }
                SetCamera(camera);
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
            { IsBackground = true, Name = "MonitorDeck pets" };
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
                foreach (var p in _pets) p.Win.Close();
                _pets.Clear();
                SetCamera(false);
                _sounds?.Dispose();
                _sounds = null;
                _lastSet = null;
                _holder = null;
                _ui?.Dispose();
                _ui = null;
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
            if (_pets.Count == 0) return;
            double now = e is RenderingEventArgs re ? re.RenderingTime.TotalSeconds : 0;
            double dt = _last == 0 ? 1 / 60.0 : now - _last;
            if (dt < 1 / 65.0) return;
            _last = now;
            try
            {
                Win32.GetCursorPos(out var cur);
                bool left = (Win32.GetAsyncKeyState(0x01) & 0x8000) != 0;
                bool button = left || (Win32.GetAsyncKeyState(0x02) & 0x8000) != 0;
                var dragging = _pets.FirstOrDefault(p => p.Win.Dragging);
                // A window's minimize / maximize / close buttons always win: over them the pets let clicks through,
                // can't be picked up, and don't pounce on the pointer.
                bool atButtons = AtCaptionButtons(cur);
                foreach (var p in _pets) p.Win.ClickThrough(atButtons && !p.Win.Dragging);
                // Picking a pet up: a press on it starts the drag even if the click didn't reach its (moving) window,
                // and letting go of the button always ends it. The front-most pet under the pointer is the one picked up.
                if (left && !_leftWasDown && dragging == null && _lastSet == null && !atButtons)
                {
                    var hit = _pets.LastOrDefault(p => p.Win.IsOnCat(cur));
                    if (hit != null) { hit.Win.BeginDrag(); dragging = hit; }
                }
                if (!left) foreach (var p in _pets.Where(p => p.Win.Dragging)) p.Win.EndDrag();
                _leftWasDown = left;

                // The pointer in a pet's paws: a tug-of-war. Each frame it pulls it back; the person has to shake it
                // back and forth hard for a moment to get it free (Esc always frees it).
                if (_lastSet is Point set && _holder != null)
                {
                    var off = new Vector(cur.X - set.X, cur.Y - set.Y);
                    _struggle *= Math.Exp(-dt * 1.4);
                    if (off.Length > 2)
                    {
                        _struggle += off.Length;
                        if (off.Length > 6 && _lastPull.Length > 6 && off * _lastPull < 0) _reversals.Add(now);
                        _lastPull = off;
                    }
                    _reversals.RemoveAll(t => now - t > 1.5);
                    bool escape = (Win32.GetAsyncKeyState(0x1B) & 0x8000) != 0;
                    if ((_struggle > 900 && _reversals.Count >= 3) || escape || _holder.Brain.T > 8)
                    {
                        _holder.Brain.LetGo();
                        _holder = null;
                        _lastSet = null;
                        _still = 0;
                        _struggle = 0;
                        _reversals.Clear();
                    }
                }
                else { _struggle = 0; _reversals.Clear(); _lastPull = default; }
                // How long the pointer has been still (moves a pet makes don't count); nobody hunts while a button's held.
                bool moved = Math.Abs(cur.X - _lastCur.X) + Math.Abs(cur.Y - _lastCur.Y) > 1 && _lastSet == null;
                _still = moved || button || atButtons ? 0 : _still + dt;
                _lastCur = cur;

                var brains = _pets.Select(p => p.Brain).ToList();
                foreach (var pet in _pets)
                {
                    var b = pet.Brain;
                    b.Others = brains; // so it doesn't walk through the others
                    // Only one pet hunts the pointer at a time.
                    b.CursorStill = _holder == null || _holder == pet ? _still : 0;
                    if (b.PersonHere && _still > 3 && b.Hold == null)
                    {
                        b.LookX = b.X + b.PersonX * 400 * b.Scale;
                        b.LookY = b.Y - 60 * b.Scale;
                    }
                    else { b.LookX = cur.X; b.LookY = cur.Y; }
                    if (pet.Win.Dragging) b.HoldAt(cur.X, cur.Y);
                    b.Step(dt);
                    if (b.Hold != null && _holder == null && !pet.Win.Dragging) _holder = pet; // it just caught the pointer
                    if (b.Hold != null && _holder != pet) b.LetGo(quietly: true);   // someone else already has it
                }
                if (_holder != null && _holder.Brain.Hold is Point h && !_holder.Win.Dragging)
                {
                    Win32.SetCursorPos((int)Math.Round(h.X), (int)Math.Round(h.Y));
                    _lastSet = new Point(Math.Round(h.X), Math.Round(h.Y));
                    _lastCur = new POINT { X = (int)_lastSet.Value.X, Y = (int)_lastSet.Value.Y };
                }
                else { _lastSet = null; _holder = null; }

                Stack();
                foreach (var pet in _pets) pet.Win.Follow();
            }
            catch (Exception ex) { Log.Error(ex, "Pet frame"); }
        }

        POINT _btnAt = new POINT { X = int.MinValue };
        bool _btnWas;
        int _btnTick;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

        /// <summary>
        /// Is the pointer on a window's minimize / maximize / close buttons? That's the top-right corner of the
        /// front-most app window under the pointer (not counting the pets): wide enough for the three standard buttons
        /// and for apps that draw their own title bar (browsers, Discord, Spotify, VS Code…). Rechecked when the
        /// pointer moves, and a few times a second while it's still (windows move under it).
        /// </summary>
        bool AtCaptionButtons(POINT p)
        {
            if (p.X == _btnAt.X && p.Y == _btnAt.Y && _btnTick++ % 10 != 0) return _btnWas;
            _btnAt = p;
            bool found = false, result = false;
            Win32.EnumWindows((h, l) =>
            {
                // Front to back: the first visible window here is the one the click would go to.
                if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h) || WindowUtil.IsOwn(h) || WindowUtil.IsCloaked(h)) return true;
                var f = WindowUtil.GetFrame(h);
                if (p.X < f.Left || p.X >= f.Right || p.Y < f.Top || p.Y >= f.Bottom) return true;
                found = true;
                if (!WindowUtil.IsAppWindow(h)) return false;
                uint dpi = GetDpiForWindow(h);
                double k = (dpi == 0 ? 96 : dpi) / 96.0;
                result = p.X >= f.Right - 170 * k && p.Y <= f.Top + 52 * k;
                return false;
            }, IntPtr.Zero);
            _btnWas = found && result;
            return _btnWas;
        }

        string _lastStack = "";
        int _stackTick;

        /// <summary>
        /// Puts the pets in their places among the windows, all together so they never trade places:
        ///  - on a window (or climbing one): just above that window, so windows in front of it cover the pet too;
        ///  - on a taskbar, the ground, in the air, in your hand or hunting: on top of everything.
        /// Pets sharing a place keep a fixed order (the one held in front, then the one lower on screen, then the
        /// one added last), so where they overlap one is simply in front of the other instead of flickering.
        /// Re-applied when anything changes, and about every 3/4 second anyway (clicking around reorders windows).
        /// </summary>
        void Stack()
        {
            var petWindows = new HashSet<IntPtr>(_pets.Select(p => p.Win.Handle).Concat(_effects)); // jiggles stay under the pets
            var plan = new List<(PetWindow Win, IntPtr After, bool Top)>();
            foreach (var g in _pets.GroupBy(p =>
            {
                var zKey = p.Win.Dragging || p.Brain.Hold != null ? null : p.Brain.ZKey;
                var under = KeyHandle(zKey);
                return under != IntPtr.Zero && !WindowUtil.IsOwn(under) && Win32.IsWindow(under) ? under : IntPtr.Zero;
            }))
            {
                var frontFirst = g.OrderByDescending(p => p.Win.Dragging)
                                  .ThenByDescending(p => Math.Round(p.Brain.Y / 8))
                                  .ThenByDescending(p => _pets.IndexOf(p)).ToList();
                if (g.Key == IntPtr.Zero)
                {
                    // Each one put on top in turn, back to front, so the front one ends up on top.
                    for (int i = frontFirst.Count - 1; i >= 0; i--) plan.Add((frontFirst[i].Win, Win32.HWND_TOPMOST, true));
                }
                else
                {
                    // The window right above theirs (not counting pets): the front pet goes just under it, the next just under that pet…
                    var above = Win32.GetWindow(g.Key, 3 /* GW_HWNDPREV */);
                    while (above != IntPtr.Zero && petWindows.Contains(above)) above = Win32.GetWindow(above, 3);
                    var after = above; // zero: the window is the top one, so HWND_TOP
                    foreach (var p in frontFirst) { plan.Add((p.Win, after, false)); after = p.Win.Handle; }
                }
            }
            var sig = string.Join(";", plan.Select(x => $"{x.Win.Handle}>{x.After}"));
            if (sig == _lastStack && _stackTick++ % 45 != 0) return;
            _lastStack = sig;
            foreach (var (win, after, top) in plan) win.PlaceAfter(after, top);
        }

        /// <summary>Where the pets can walk: the window tops, taskbars and screen bottoms the weather uses, refreshed 20 times a second.</summary>
        void RefreshWorld()
        {
            if (_pets.Count == 0) return;
            var mons = Monitors.GetAll();
            var (wins, bars) = Weather.ScanWindows();
            var screens = mons.Select(m => m.Bounds).ToList();
            var surfaces = Weather.BuildSurfaces(wins, bars, new List<RECT>(), mons.Select(m => (m.Bounds, m.WorkArea)).ToList());
            var windows = wins.Select(w =>
            {
                var h = KeyHandle(w.Key);
                bool nudge = h != IntPtr.Zero && !WindowUtil.IsOwn(h) && !Win32.IsZoomed(h) && WindowUtil.IsAppWindow(h);
                return (w.Key, w.R, nudge);
            }).ToList();
            var (appSurfaces, bits) = InsideApps(wins, bars, surfaces);
            var full = Weather.FullScreenFrame();
            foreach (var pet in _pets)
            {
                var b = pet.Brain;
                b.Screens = screens;
                b.Surfaces = pet.Explore ? appSurfaces : surfaces;
                b.Bits = pet.Explore ? bits : NoBits;
                b.Windows = windows;
                b.Resync();
                // Size follows the screen's scale where the pet is.
                var mon = Monitors.FromPoint((int)b.X, (int)Math.Max(b.Y - 10, mons.Min(m => m.Bounds.Top)));
                b.Scale = pet.Size * Win32.ScaleForMonitor(Win32.MonitorFromPoint(new POINT { X = (int)b.X, Y = (int)b.Y - 10 }, Win32.MONITOR_DEFAULTTONEAREST));
                // Out of the way of a full-screen game or video.
                pet.Win.Hide(full.Width > 0 && mon.Bounds.Left >= full.Left && mon.Bounds.Right <= full.Right && mon.Bounds.Top >= full.Top && mon.Bounds.Bottom <= full.Bottom && !pet.Win.Dragging);
            }
        }

        static IntPtr KeyHandle(string key) => key != null && key.StartsWith("w:") && long.TryParse(key.Substring(2), out var v) ? new IntPtr(v) : IntPtr.Zero;

        static readonly List<(string, RECT)> NoBits = new List<(string, RECT)>();

        /// <summary>
        /// Inside apps: asks the reader about the app windows the exploring pets are in or near (front-most first, at most
        /// three), and turns what it found into ledges (the uncovered parts of their tops) and bits to bat at.
        /// </summary>
        (List<WeatherSim.Surface> Surfaces, List<(string, RECT)> Bits) InsideApps(List<(string Key, RECT R)> wins, List<(string Key, RECT R)> bars, List<WeatherSim.Surface> surfaces)
        {
            if (!_pets.Any(p => p.Explore))
            {
                if (_ui != null) { _ui.Dispose(); _ui = null; }
                return (surfaces, NoBits);
            }
            _ui ??= new AppUiScanner();
            var hosts = new List<(int Z, IntPtr H, RECT R)>();
            for (int k = 0; k < wins.Count && hosts.Count < 3; k++)
            {
                var h = KeyHandle(wins[k].Key);
                if (h == IntPtr.Zero || WindowUtil.IsOwn(h) || !WindowUtil.IsAppWindow(h)) continue;
                var r = wins[k].R;
                if (_pets.Any(p => p.Explore && (CatBrain.WindowOf(p.Brain.Key) == wins[k].Key || Distance(r, p.Brain.X, p.Brain.Y) < 450 * p.Brain.Scale)))
                    hosts.Add((k, h, r));
            }
            _ui.Want(hosts.Select(x => x.H));
            var list = new List<WeatherSim.Surface>(surfaces);
            var bits = new List<(string, RECT)>();
            _bitRects.Clear();
            var barRects = bars.Select(b => b.R).ToList();
            foreach (var (k, h, r) in hosts)
            {
                var items = _ui.Get(h);
                if (items == null) continue;
                var above = barRects.Concat(wins.Take(k).Select(w => w.R)).ToList();
                foreach (var it in items)
                {
                    if (it.Ledge) Weather.AddExposedEdge(list, it.Key, it.R, 4, above);
                    int cx = (it.R.Left + it.R.Right) / 2, cy = (it.R.Top + it.R.Bottom) / 2;
                    if (it.Bit && !above.Any(o => o.Contains(cx, cy))) { bits.Add((it.Key, it.R)); _bitRects[it.Key] = it.R; }
                }
            }
            return (list, bits);
        }

        static double Distance(RECT r, double x, double y)
        {
            double dx = x < r.Left ? r.Left - x : x > r.Right ? x - r.Right : 0;
            double dy = y < r.Top ? r.Top - y : y > r.Bottom ? y - r.Bottom : 0;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct GUITHREADINFO { public int cbSize, flags; public IntPtr active, focus, capture, menuOwner, moveSize, caret; public RECT caretRect; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);

        /// <summary>
        /// Is the person using this window right now? A mouse button is held, a window is being moved or resized, or
        /// the pointer is over the window they're working in. Pets leave such a window alone: a swat that slides it
        /// fights a drag, and the picture a bat takes makes some apps (Steam and other Chrome-based ones) stutter.
        /// </summary>
        static bool InUse(IntPtr h)
        {
            if ((Win32.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Win32.GetAsyncKeyState(0x02) & 0x8000) != 0) return true;
            var info = new GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<GUITHREADINFO>() };
            if (GetGUIThreadInfo(0, ref info) && (info.flags & 0x2 /* GUI_INMOVESIZE */) != 0) return true;
            var fg = Win32.GetForegroundWindow();
            if (fg == IntPtr.Zero || (fg != h && Win32.GetAncestor(fg, 3 /* GA_ROOTOWNER */) != h && Win32.GetAncestor(h, 3) != fg)) return false;
            Win32.GetCursorPos(out var c);
            var f = WindowUtil.GetFrame(h);
            return c.X >= f.Left - 8 && c.X < f.Right + 8 && c.Y >= f.Top - 8 && c.Y < f.Bottom + 8;
        }

        /// <summary>A pet batted at a bit of an app: a copy of it jiggles where it is (the app itself is never touched).</summary>
        void Wobble(string key, int dir)
        {
            if (_wobbling >= 3 || !_bitRects.TryGetValue(key, out var r)) return;
            var host = KeyHandle(CatBrain.WindowOf(key));
            if (host == IntPtr.Zero || !Win32.IsWindow(host) || InUse(host)) return;
            _wobbling++;
            var d = _d;
            System.Threading.Tasks.Task.Run(() =>
            {
                AppBitWobble.Shot shot = null;
                try { shot = AppBitWobble.Capture(host, r); } catch (Exception ex) { Log.Error(ex, "Pet bat"); }
                d?.BeginInvoke(new Action(() =>
                {
                    if (shot == null || !_running) { _wobbling--; return; }
                    try
                    {
                        // Just above the app's window: under the window in front of it (not counting pets and other jiggles).
                        var above = Win32.GetWindow(host, 3 /* GW_HWNDPREV */);
                        var skip = new HashSet<IntPtr>(_pets.Select(p => p.Win.Handle).Concat(_effects));
                        while (above != IntPtr.Zero && skip.Contains(above)) above = Win32.GetWindow(above, 3);
                        var w = new AppBitWobble(shot, dir);
                        w.Play(host, above, () => { _effects.Remove(w.Hwnd); _wobbling--; });
                        _effects.Add(w.Hwnd);
                        _lastStack = ""; // put the pets back on top of it
                    }
                    catch (Exception ex) { _wobbling--; Log.Error(ex, "Pet bat"); }
                }));
            });
        }

        /// <summary>A pet smacked a window: it slides over a few pixels (eased over a few frames).</summary>
        void NudgeWindow(string key, int dx, int dy)
        {
            if (key != null && key.StartsWith("e:")) { Wobble(key, dx); return; }
            var h = KeyHandle(key);
            if (h == IntPtr.Zero || !Win32.IsWindow(h) || Win32.IsZoomed(h) || Win32.IsIconic(h) || WindowUtil.IsOwn(h) || InUse(h)) return;
            Win32.GetWindowRect(h, out var start);
            int step = 0;
            var t = new DispatcherTimer(DispatcherPriority.Send, _d) { Interval = TimeSpan.FromMilliseconds(16) };
            t.Tick += (s, e) =>
            {
                // Stop the moment the person grabs it (or it moved some other way): their move wins.
                Win32.GetWindowRect(h, out var now);
                int wantX = start.Left + (int)Math.Round(dx * (1 - Math.Pow(1 - step / 6.0, 3)));
                int wantY = start.Top + (int)Math.Round(dy * (1 - Math.Pow(1 - step / 6.0, 3)));
                if (!Win32.IsWindow(h) || InUse(h) || now.Left != wantX || now.Top != wantY) { t.Stop(); return; }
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

            public IntPtr Handle => _hwnd;

            /// <summary>
            /// Puts the pet's window just under window <paramref name="after"/> (zero: at the top of the normal windows),
            /// or on top of everything.
            /// </summary>
            public void PlaceAfter(IntPtr after, bool topmost)
            {
                if (_hwnd == IntPtr.Zero) return;
                const uint flags = Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE;
                if (topmost) { Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, flags); return; }
                // Leave the always-on-top layer first (only if it's in it), then slot in.
                if ((Win32.GetExStyle(_hwnd) & Win32.WS_EX_TOPMOST) != 0)
                    Win32.SetWindowPos(_hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, flags);
                Win32.SetWindowPos(_hwnd, after, 0, 0, 0, 0, flags);
            }

            public void Open()
            {
                _hwnd = new WindowInteropHelper(this).EnsureHandle();
                // Never takes focus or shows in Alt+Tab; the see-through parts let clicks through by themselves.
                Win32.SetExStyle(_hwnd, Win32.GetExStyle(_hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE);
                Show();
                Follow();
                PlaceAfter(IntPtr.Zero, topmost: true);
            }

            /// <summary>Is a screen point on the cat's body (a generous oval, so a walking cat is easy to catch)?</summary>
            bool _clickThrough;

            /// <summary>Lets clicks pass straight through the pet to whatever is under it (and back).</summary>
            public void ClickThrough(bool on)
            {
                if (on == _clickThrough || _hwnd == IntPtr.Zero) return;
                _clickThrough = on;
                var ex = Win32.GetExStyle(_hwnd);
                Win32.SetExStyle(_hwnd, on ? ex | Win32.WS_EX_TRANSPARENT : ex & ~Win32.WS_EX_TRANSPARENT);
            }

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
                var origin = PetArt.CanvasOrigin(_cat.Scale, out double cw, out double ch);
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
                PetArt.Draw(dc, _cat, Origin);
            }
        }
    }

}
