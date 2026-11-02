using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Close effects: a window that's closed explodes, burns away, shatters, turns to dust, switches off like an old
    /// TV, gets sucked into a black hole or melts.
    ///
    /// A window is already gone by the time Windows says it closed, so its picture is taken just before: when the
    /// mouse goes down on a close button, when Alt+F4 / Ctrl+W / Ctrl+Q is pressed, or when MonitorDeck itself closes
    /// it (taskbar menu, previews, actions). If the window really disappears soon after, the effect plays where it was.
    /// Everything is drawn on the same overlay as the minimize animations.
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        public static readonly string[] CloseStyles = { "Off", "Genie", "Explosion", "Burn away", "Shatter", "Disintegrate", "TV off", "Black hole", "Melt", "Glitch", "Shredder", "Fly away", "Pixelate",
            "Minecraft", "Game Over", "Coin collect", "K.O.", "Line clear", "Teleport", "Brick breaker", "Space shooter", "Fruit slice", "Wasted", "You died", "Snake",
            "Balloon pop", "Butterflies", "Fireworks", "Ink in water", "Unzip", "Paper plane" };

        string _closeStyle = "Off";
        double _closeSpeed = 1;
        readonly Dictionary<IntPtr, Primed> _primed = new Dictionary<IntPtr, Primed>(); // under _lock
        readonly List<CloseAnim> _closes = new List<CloseAnim>();                         // overlay thread

        /// <summary>A picture of a window that may be about to close.</summary>
        sealed class Primed
        {
            public BitmapSource Picture;
            public RECT Rect;   // its visible frame on screen (pixels)
            public Point Hit;   // where it was closed from (the close button), or its middle
            public DateTime At;
            public long Taken;  // Stopwatch ticks just before the picture was taken
            public double Ttl;  // seconds it stays usable
            public RECT? Target; // Genie: its taskbar button (filled in from the taskbar's thread), if it has one
        }

        /// <summary>For the genie close: looks up where the window's taskbar button is (on the taskbar's own thread).</summary>
        void FindTarget(IntPtr h, Primed p)
        {
            if (_closeStyle != "Genie") return;
            _ui.BeginInvoke(new Action(() =>
            {
                try { if (_engine.Taskbars?.IconRectFor(h) is RECT r && r.Width > 0) p.Target = r; }
                catch { } // no MonitorDeck taskbar button: it pours down to the screen's edge instead
            }));
        }

        readonly Dictionary<IntPtr, long> _goneEarly = new Dictionary<IntPtr, long>(); // windows that went before their picture was ready (under _lock)

        public bool CloseOn => _closeStyle != "Off";

        void ConfigureClose(WindowLookSettings s)
        {
            _closeStyle = CloseStyles.Contains(s?.CloseEffect) ? s.CloseEffect : "Off";
            _closeSpeed = Math.Clamp((s?.CloseSpeed ?? 100) / 100.0, 0.25, 4);
            _minerSkin = s?.MinerSkin ?? "";
            _look = s;
            if (CloseOn) StartInputWatch();
            else
            {
                StopInputWatch();
                lock (_lock) _primed.Clear();
            }
        }

        // ---------------- watching for closes (its own thread, so a busy MonitorDeck never slows the mouse) ----------------

        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hmod, uint threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct MSLL { public int x, y; public uint mouseData, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] struct KBLL { public uint vk, scan, flags, time; public IntPtr extra; }

        Thread _inputThread;
        uint _inputThreadId;
        HookProc _mouseProc, _keyProc;

        void StartInputWatch()
        {
            if (_inputThread != null) return;
            _mouseProc = MouseHook;
            _keyProc = KeyHook;
            EnsureClickWorker();
            using var ready = new ManualResetEventSlim();
            _inputThread = new Thread(() =>
            {
                _inputThreadId = GetCurrentThreadId();
                var mod = GetModuleHandle(null);
                var mouse = SetWindowsHookEx(14, _mouseProc, mod, 0); // WH_MOUSE_LL
                var keys = SetWindowsHookEx(13, _keyProc, mod, 0);    // WH_KEYBOARD_LL
                ready.Set();
                while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
                if (mouse != IntPtr.Zero) UnhookWindowsHookEx(mouse);
                if (keys != IntPtr.Zero) UnhookWindowsHookEx(keys);
            })
            { IsBackground = true, Name = "MonitorDeck close watch" };
            _inputThread.Start();
            ready.Wait(2000);
        }

        void StopInputWatch()
        {
            if (_inputThread == null) return;
            PostThreadMessage(_inputThreadId, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
            _inputThread = null;
        }

        // Clicks are checked on a worker of their own (not the shared thread pool, which can be slow to start when
        // busy): the picture has to be taken in the moment between the mouse going down and the window closing.
        readonly System.Collections.Concurrent.BlockingCollection<POINT> _clicks = new System.Collections.Concurrent.BlockingCollection<POINT>();
        Thread _clickWorker;

        void EnsureClickWorker()
        {
            if (_clickWorker != null) return;
            _clickWorker = new Thread(() =>
            {
                foreach (var pt in _clicks.GetConsumingEnumerable())
                    if (_clicks.Count < 3) ProbeCloseButton(pt); // a burst of clicks: only the latest matter
            })
            { IsBackground = true, Name = "MonitorDeck close pictures", Priority = ThreadPriority.AboveNormal };
            _clickWorker.Start();
        }

        IntPtr MouseHook(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && (int)w == 0x0201 && !ShareManager.ControllingRemote) // WM_LBUTTONDOWN: check the button under it on the worker
            {
                var m = Marshal.PtrToStructure<MSLL>(l);
                _clicks.Add(new POINT(m.x, m.y));
            }
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        IntPtr KeyHook(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0 && ((int)w == 0x0100 || (int)w == 0x0104) && !ShareManager.ControllingRemote)
            {
                var k = Marshal.PtrToStructure<KBLL>(l);
                bool alt = (k.flags & 0x20) != 0, ctrl = GetAsyncKeyState(0x11) < 0;
                // Right now, before the key reaches the window: it may close the moment it does.
                if ((k.vk == 0x73 && alt) || (ctrl && !alt && (k.vk == 0x57 || k.vk == 0x51)))
                    try { Prime(Win32.GetForegroundWindow(), null); } catch { }
            }
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        /// <summary>
        /// The mouse went down. On a window's close button (as the window itself reports it), or in the top-right corner
        /// where apps that draw their own title bar (Discord, Spotify, VS Code...) put theirs, take the window's picture.
        /// In the corner the picture is taken first and the button checked after, so a quick click isn't missed.
        /// </summary>
        void ProbeCloseButton(POINT pt)
        {
            try
            {
                if (!CloseOn) return;
                var w = Win32.WindowFromPoint(pt);
                if (w == IntPtr.Zero) return;
                var root = Win32.GetAncestor(w, 2); // GA_ROOT
                if (root == IntPtr.Zero || !WindowUtil.IsAppWindow(root)) return; // MonitorDeck's own windows (settings) included
                var frame = WindowUtil.GetFrame(root);
                uint dpi = GetDpiForWindow(root);
                double k = (dpi == 0 ? 96 : dpi) / 96.0;
                bool corner = pt.X >= frame.Right - 64 * k && pt.Y <= frame.Top + 48 * k && pt.X <= frame.Right && pt.Y >= frame.Top;

                var lp = (IntPtr)((pt.Y << 16) | (pt.X & 0xFFFF));
                int Hit(IntPtr h) => Win32.SendMessageTimeout(h, 0x0084, IntPtr.Zero, lp, Win32.SMTO_ABORTIFHUNG, 120, out var r) != IntPtr.Zero ? (int)r.ToInt64() : -1;

                if (corner)
                {
                    var shot = Shoot(root, new Point(pt.X, pt.Y));
                    if (shot == null) return;
                    int a = Hit(root), b = w != root ? Hit(w) : a;
                    // Its own minimize or maximize button, or the plain title bar: not a close.
                    if (a != 20 && b != 20 && (a is 8 or 9 or 2 || b is 8 or 9)) return;
                    shot.Ttl = a == 20 || b == 20 ? 15 : 4; // a drawn-on button is less certain: keep it briefly
                    Keep(root, shot, pt);
                }
                else if (Hit(root) == 20 || (w != root && Hit(w) == 20))
                {
                    var shot = Shoot(root, new Point(pt.X, pt.Y));
                    if (shot != null) Keep(root, shot, pt);
                }
            }
            catch { }
        }

        /// <summary>Takes a picture of a window that's on screen, in case it closes in a moment.</summary>
        void Prime(IntPtr h, Point? hit)
        {
            var shot = Shoot(h, hit);
            if (shot != null) Keep(h, shot);
        }

        Primed Shoot(IntPtr h, Point? hit)
        {
            if (!CloseOn || h == IntPtr.Zero || Win32.IsIconic(h) || !WindowUtil.IsAppWindow(h)) return null;
            var r = ClipToScreens(WindowUtil.GetFrame(h));
            if (r.Width < 40 || r.Height < 40) return null;
            long taken = Stopwatch.GetTimestamp();
            return new Primed { Picture = ScreenTools.Capture(r), Rect = r, Hit = hit ?? Center(r), At = DateTime.UtcNow, Taken = taken, Ttl = 15 };
        }

        void Keep(IntPtr h, BitmapSource picture, RECT r, Point hit) =>
            Keep(h, new Primed { Picture = picture, Rect = r, Hit = hit, At = DateTime.UtcNow, Taken = Stopwatch.GetTimestamp(), Ttl = 15 });

        /// <param name="press">Where the mouse button went down on the close button, if it did: the overlay leaves a gap there.</param>
        void Keep(IntPtr h, Primed shot, POINT? press = null)
        {
            FindTarget(h, shot);
            var r = shot.Rect;
            bool closedAlready = false;
            lock (_lock)
            {
                foreach (var old in _primed.Where(p => (DateTime.UtcNow - p.Value.At).TotalSeconds > p.Value.Ttl).Select(p => p.Key).ToList()) _primed.Remove(old);
                // The window went while its picture was being taken (a very quick click): the picture is from before, so play now.
                if (_goneEarly.TryGetValue(h, out var goneAt))
                {
                    _goneEarly.Remove(h);
                    closedAlready = goneAt >= shot.Taken && Stopwatch.GetElapsedTime(goneAt).TotalSeconds < 1.5;
                }
                if (!closedAlready)
                {
                    _primed[h] = shot;
                    while (_primed.Count > 8) _primed.Remove(_primed.OrderBy(p => p.Value.At).First().Key);
                }
            }
            if (closedAlready) { _ui.BeginInvoke(new Action(() => Play(shot))); return; }
            // Get the (see-through) overlay up and sized now, so the effect can draw its first frame the moment the window goes.
            var style = _closeStyle;
            _ui.BeginInvoke(new Action(() =>
            {
                try
                {
                    EnsureThread();
                    UpdateHoles();
                    _fx.BeginInvoke(new Action(() =>
                    {
                        // The button is still held: keep the overlay off the pointer, or the app misses the release.
                        if (press is POINT q) _overlay.PressHole = new RECT(q.X - 160, q.Y - 90, q.X + 160, q.Y + 90);
                        Cover(CloseArea(style, r));
                        HideSoonIfIdle();
                    }));
                }
                catch { }
            }));
        }

        /// <summary>The part of the screen an effect draws on.</summary>
        static RECT CloseArea(string style, RECT r)
        {
            var mon = Monitors.FromPoint(r.Left + r.Width / 2, r.Top + r.Height / 2).Bounds;
            return style switch
            {
                "Explosion" or "Shatter" or "Disintegrate" or "Shredder" or "Fly away" or "Minecraft" or "Coin collect" or "K.O." or "Line clear" or "Teleport"
                    or "Brick breaker" or "Space shooter" or "Fruit slice" or "You died" or "Snake"
                    or "Balloon pop" or "Butterflies" or "Fireworks" or "Unzip" or "Paper plane" => Union(r, mon),
                "Genie" => Union(r, mon),
                "Ink in water" => Inflate(r, (int)(Math.Max(r.Width, r.Height) * 0.12) + 20),
                "Wasted" => Inflate(r, (int)(Math.Max(r.Width, r.Height) * 0.08) + 20),
                "Game Over" => Inflate(r, 20),
                "Glitch" => Inflate(r, Math.Max(40, r.Width / 10)),
                "Burn away" => Inflate(r, 60),
                "Black hole" => Inflate(r, (int)(Math.Max(r.Width, r.Height) * 0.25)),
                "Melt" => new RECT(r.Left, r.Top, r.Right, r.Bottom + MeltRoom(r)),
                _ => Inflate(r, 80),
            };
        }

        /// <summary>How far below the window the drips can run.</summary>
        static int MeltRoom(RECT r)
        {
            var mon = Monitors.FromPoint(r.Left + r.Width / 2, r.Top + r.Height / 2).Bounds;
            return (int)Math.Min(r.Height * 0.8, Math.Max(0, mon.Bottom - r.Bottom));
        }

        static RECT ClipToScreens(RECT r)
        {
            var v = Monitors.VirtualBounds(Monitors.GetAll());
            return new RECT(Math.Max(r.Left, v.Left), Math.Max(r.Top, v.Top), Math.Min(r.Right, v.Right), Math.Min(r.Bottom, v.Bottom));
        }

        /// <summary>
        /// Closes a window from MonitorDeck (taskbar, previews, actions): its picture is taken first (shown on the overlay
        /// for a moment, so it's right even if other windows cover it), then it's asked to close.
        /// </summary>
        public void CloseWindow(IntPtr h)
        {
            if (!CloseOn || h == IntPtr.Zero || Win32.IsIconic(h) || !WindowUtil.IsAppWindow(h)) { PostClose(h); return; }
            try
            {
                EnsureThread();
                UpdateHoles();
                _fx.BeginInvoke(new Action(() =>
                {
                    try { CaptureForClose(h); } catch (Exception ex) { Log.Error(ex, "Close effect picture"); }
                    _ui.BeginInvoke(new Action(() => PostClose(h)));
                }));
            }
            catch { PostClose(h); }
        }

        static void PostClose(IntPtr h) => Win32.PostMessage(h, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        /// <summary>On the overlay thread: the window's live picture shown exactly over it, copied off the screen.</summary>
        void CaptureForClose(IntPtr h)
        {
            if (Win32.DwmRegisterThumbnail(_overlay.Hwnd, h, out var thumb) != 0) return;
            try
            {
                Win32.DwmQueryThumbnailSourceSize(thumb, out var size);
                Win32.GetWindowRect(h, out var full);
                var frame = ClipToScreens(WindowUtil.GetFrame(h));
                if (size.x < 20 || size.y < 20 || frame.Width < 40 || frame.Height < 40) return;
                Cover(Inflate(full, 4));
                Place(thumb, Offset(new RECT(full.Left, full.Top, full.Left + size.x, full.Top + size.y), _overlay.Origin), new RECT(0, 0, size.x, size.y), 255);
                DwmFlush(); DwmFlush();
                Keep(h, ScreenTools.Capture(frame), frame, Center(frame));
            }
            finally
            {
                Win32.DwmUnregisterThumbnail(thumb);
                HideSoonIfIdle();
            }
        }

        /// <summary>Called when a window hides or is destroyed: if its picture was just taken, play the effect.</summary>
        public void OnWindowGone(IntPtr h)
        {
            if (!CloseOn) return;
            Primed p;
            lock (_lock)
            {
                if (!_primed.TryGetValue(h, out p))
                {
                    // Its picture may still be on the way (a very quick click): note when it went.
                    if (!_goneEarly.ContainsKey(h))
                    {
                        foreach (var old in _goneEarly.Where(g => Stopwatch.GetElapsedTime(g.Value).TotalSeconds > 2).Select(g => g.Key).ToList()) _goneEarly.Remove(old);
                        _goneEarly[h] = Stopwatch.GetTimestamp();
                    }
                    return;
                }
                // Still on screen (another kind of "hidden" notice): keep waiting.
                if (Win32.IsWindow(h) && Win32.IsWindowVisible(h) && !WindowUtil.IsCloaked(h)) return;
                _primed.Remove(h);
            }
            if ((DateTime.UtcNow - p.At).TotalSeconds > p.Ttl) return;
            Play(p);
        }

        /// <summary>Starts the effect for a window that just went.</summary>
        void Play(Primed p)
        {
            if (!CloseOn || Busy() >= 8) return;
            try
            {
                var style = _closeStyle;
                double speed = _closeSpeed;
                EnsureThread();
                UpdateHoles();
                lock (_lock) { _running++; _lastStart = DateTime.UtcNow; }
                long gone = Stopwatch.GetTimestamp();
                _fx.BeginInvoke(DispatcherPriority.Send, new Action(() => StartClose(p, style, speed, gone)));
            }
            catch (Exception ex) { Log.Error(ex, "Close effect"); }
        }

        /// <summary>Settings' "Try it": a sample window that closes with the chosen effect.</summary>
        public void PreviewClose(Window near)
        {
            var area = near != null && near.IsVisible ? WindowUtil.GetFrame(new System.Windows.Interop.WindowInteropHelper(near).Handle) : Monitors.FromCursor().WorkArea;
            var sample = new Window
            {
                Title = "Close effect preview",
                Width = 460, Height = 300,
                WindowStyle = WindowStyle.SingleBorderWindow,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Background = new LinearGradientBrush(Color.FromRgb(0x5B, 0x3C, 0xC4), Color.FromRgb(0x1E, 0x88, 0xE5), 35),
                Content = SampleContent(),
            };
            sample.SourceInitialized += (s, e) =>
            {
                // Centre it on the settings window, in pixels (the screens may be scaled differently).
                var hw = new System.Windows.Interop.WindowInteropHelper(sample).Handle;
                Win32.GetWindowRect(hw, out var r);
                Win32.SetWindowPos(hw, IntPtr.Zero, area.Left + (area.Width - r.Width) / 2, area.Top + (area.Height - r.Height) / 2, 0, 0,
                    Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | 0x0004 /* SWP_NOZORDER */);
            };
            sample.ContentRendered += (s, e) =>
            {
                var hw = new System.Windows.Interop.WindowInteropHelper(sample).Handle;
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                t.Tick += (s2, e2) =>
                {
                    t.Stop();
                    if (!CloseOn) { sample.Close(); return; }
                    EnsureThread();
                    UpdateHoles();
                    _fx.BeginInvoke(new Action(() =>
                    {
                        try { CaptureForClose(hw); } catch (Exception ex) { Log.Error(ex, "Close preview"); }
                        _ui.BeginInvoke(new Action(() =>
                        {
                            sample.Close();
                            OnWindowGone(hw); // MonitorDeck isn't told about its own windows closing
                        }));
                    }));
                };
                t.Start();
            };
            sample.Show();
        }

        static UIElement SampleContent()
        {
            var g = new Grid();
            var rnd = new Random(7);
            for (int i = 0; i < 9; i++)
            {
                double d = 30 + rnd.NextDouble() * 110;
                g.Children.Add(new Ellipse
                {
                    Width = d, Height = d, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(rnd.NextDouble() * 400 - 20, rnd.NextDouble() * 240 - 20, 0, 0),
                    Fill = new SolidColorBrush(Color.FromArgb((byte)(40 + rnd.Next(60)), 255, 255, 255)),
                });
            }
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            text.Children.Add(new TextBlock { Text = "Goodbye!", FontSize = 44, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
            text.Children.Add(new TextBlock { Text = "This is how windows will close", FontSize = 16, Foreground = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
            g.Children.Add(text);
            return g;
        }

        /// <summary>Grows the overlay to cover an area, keeping running animations in place.</summary>
        void Cover(RECT area)
        {
            if (_overlay.ShowOver(area))
                foreach (var other in _anims) other.Origin = _overlay.Origin;
        }

        void HideSoonIfIdle()
        {
            var t = new DispatcherTimer(DispatcherPriority.Background, _fx) { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (s, e) => { t.Stop(); HideIfIdle(); };
            t.Start();
        }

        void HideIfIdle()
        {
            lock (_lock)
                if (_running == 0 && _anims.Count == 0 && _closes.Count == 0 && _wobble == null) _overlay.HideNow();
        }

        // ---------------- playing an effect (overlay thread) ----------------

        sealed class CloseAnim
        {
            public string Style;
            public double Duration; // ms
            public Stopwatch Clock;
            public Action<double, double> Frame; // (0..1, seconds)
            public long GoneAt;                  // when the window disappeared (Stopwatch ticks), for test builds' timing notes
            public readonly List<double> FrameTimes = new List<double>();
            public readonly List<ModelVisual3D> Visuals = new List<ModelVisual3D>();
            public readonly List<UIElement> Elements = new List<UIElement>();
            public readonly List<MeshView> Meshes = new List<MeshView>();
        }

        /// <summary>
        /// Genie: the window pours into its taskbar button like the minimize genie (or, with no button on a MonitorDeck
        /// taskbar, down into the bottom edge of its screen), and a soft glow winks out where it went in.
        /// </summary>
        Action<double, double> GenieClose(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            var mon = Monitors.FromPoint(r.Left + r.Width / 2, r.Top + r.Height / 2).Bounds;
            int cx = Math.Clamp(r.Left + r.Width / 2, mon.Left + 30, mon.Right - 30);
            var target = p.Target ?? new RECT(cx - 22, mon.Bottom - 40, cx + 22, mon.Bottom);
            // A button off to the side (a side taskbar) has no funnel along the way; pour downward instead.
            var tc0 = Center(target);
            if (Math.Abs(tc0.Y - Center(r).Y) < r.Height / 2.0 && (target.Right < r.Left || target.Left > r.Right))
                target = new RECT(cx - 22, mon.Bottom - 40, cx + 22, mon.Bottom);
            var tc = Center(target);
            bool up = tc.Y < Center(r).Y;
            var mesh = _overlay.AddMesh(p.Picture);
            a.Meshes.Add(mesh);
            double size = Math.Max(110, target.Width * 2.6);
            var glow = Add(a, Blob(size, Glow((0, 0xF0FFFFFF), (0.18, 0xC0D8ECFF), (0.45, 0x6090C8FF), (1, 0x0090C8FF))));
            At(glow, tc.X, tc.Y, 0.3, 0);
            return (t, s) =>
            {
                Genie(mesh, r, target, _overlay.Origin, Math.Min(1, t / 0.86));
                // The glow where it went in: swells as the last of the window pours in, then fades.
                double g = Phase(t, 0.62, 1.0);
                At(glow, tc.X, tc.Y + (up ? 6 : -6), 0.35 + 0.85 * g, Math.Sin(Math.PI * g) * 0.95);
            };
        }

        static readonly string[] ShaderStyles = { "Burn away", "Black hole", "Melt", "Glitch", "Pixelate", "Game Over", "Teleport", "Wasted", "You died", "Ink in water" };

        void StartClose(Primed p, string style, double speed, long gone)
        {
            var a = new CloseAnim { Style = style, GoneAt = gone };
            try
            {
                if (ShaderStyles.Contains(style) && Shader(style) == null) style = a.Style = "Disintegrate"; // no shader support on this PC
                var r = p.Rect;
                int ext = MeltRoom(r);
                _overlay.PressHole = null; // the window's gone: the effect draws everywhere again
                Cover(CloseArea(style, r));
                // Closing a window activates the next one, and an always-on-top one would come up over the overlay.
                Win32.SetWindowPos(_overlay.Hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                a.Duration = CloseDuration(style) / speed;
                a.Frame = MakeClose(a, p, style, ext);
                a.Clock = Stopwatch.StartNew();
                a.Frame(0, 0);
                _closes.Add(a);
                _overlay.Animating(true, OnRendering);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Close effect start");
                RemoveClose(a);
                Done(null, IntPtr.Zero, false);
            }
        }

        static double CloseDuration(string style) => style switch
        {
            "Genie" => 720, "Explosion" => 1100, "Burn away" => 1500, "Shatter" => 1300, "Disintegrate" => 1600,
            "TV off" => 700, "Black hole" => 1000, "Glitch" => 750, "Shredder" => 1500, "Fly away" => 750, "Pixelate" => 900,
            "Minecraft" => 1700, "Game Over" => 1700, "Coin collect" => 1100, "K.O." => 1500, "Line clear" => 1300, "Teleport" => 1100,
            "Brick breaker" => 1900, "Space shooter" => 2000, "Fruit slice" => 1300, "Wasted" => 2000, "You died" => 2400, "Snake" => 1900,
            "Balloon pop" => 1900, "Butterflies" => 2000, "Fireworks" => 2300, "Ink in water" => 1800, "Unzip" => 1700, "Paper plane" => 2200, _ => 1300,
        };

        /// <summary>Sets up the chosen effect and returns its per-frame drawing.</summary>
        Action<double, double> MakeClose(CloseAnim a, Primed p, string style, int ext) => style switch
                {
                    "Genie" => GenieClose(a, p),
                    "Explosion" => Explosion(a, p),
                    "Burn away" => BurnAway(a, p),
                    "Shatter" => Shatter(a, p),
                    "Disintegrate" => Disintegrate(a, p),
                    "TV off" => TvOff(a, p),
                    "Black hole" => BlackHole(a, p),
                    "Glitch" => Glitch(a, p),
                    "Shredder" => Shredder(a, p),
                    "Fly away" => FlyAway(a, p),
                    "Pixelate" => Pixelate(a, p),
                    "Minecraft" => BlockBreak(a, p),
                    "Game Over" => GameOver(a, p),
                    "Coin collect" => Coin(a, p),
                    "K.O." => KnockOut(a, p),
                    "Line clear" => LineClear(a, p),
                    "Teleport" => Teleport(a, p),
                    "Brick breaker" => BrickBreaker(a, p),
                    "Space shooter" => SpaceShooter(a, p),
                    "Fruit slice" => FruitSlice(a, p),
                    "Wasted" => Wasted(a, p),
                    "You died" => YouDied(a, p),
                    "Snake" => Snake(a, p),
                    "Balloon pop" => Balloon(a, p),
                    "Butterflies" => Butterflies(a, p),
                    "Fireworks" => Fireworks(a, p),
                    "Ink in water" => InkInWater(a, p),
                    "Unzip" => Unzip(a, p),
                    "Paper plane" => PaperPlane(a, p),
                    _ => Melt(a, p, ext),
                };

        /// <summary>One frame of every close effect (called from the overlay's frame loop).</summary>
        void CloseFrames()
        {
            foreach (var c in _closes.ToList())
            {
                try
                {
                    double ms = c.Clock.Elapsed.TotalMilliseconds;
                    c.FrameTimes.Add(Stopwatch.GetElapsedTime(c.GoneAt).TotalMilliseconds);
                    if (ms >= c.Duration) FinishClose(c);
                    else c.Frame(ms / c.Duration, ms / 1000);
                }
                catch (Exception ex) { Log.Error(ex, "Close effect frame"); FinishClose(c); }
            }
        }

        void FinishClose(CloseAnim a)
        {
#if DEBUG
            if (a.FrameTimes.Count > 1)
            {
                var gaps = a.FrameTimes.Zip(a.FrameTimes.Skip(1), (x, y) => y - x).ToList();
                File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "md-fx.txt"),
                    $"[close] {a.Style} {a.Duration:0}ms firstFrameAfterGone={a.FrameTimes[0]:0}ms frames={a.FrameTimes.Count} avgGap={gaps.Average():0.0} maxGap={gaps.Max():0.0} over25ms={gaps.Count(g => g > 25)}\n");
            }
#endif
            RemoveClose(a);
            Done(null, IntPtr.Zero, false);
        }

        void RemoveClose(CloseAnim a)
        {
            _closes.Remove(a);
            foreach (var v in a.Visuals) _overlay.RemoveVisual(v);
            foreach (var e in a.Elements) _overlay.Layer.Children.Remove(e);
            foreach (var m in a.Meshes) _overlay.RemoveMesh(m);
            a.Visuals.Clear();
            a.Elements.Clear();
            a.Meshes.Clear();
        }

        T Add<T>(CloseAnim a, T e) where T : UIElement
        {
            _overlay.Layer.Children.Add(e);
            a.Elements.Add(e);
            return e;
        }

        PieceMesh AddMesh(CloseAnim a, BitmapSource picture, Point[] uv, int[] tris, Color glow, Color? tint = null)
        {
            var m = new PieceMesh(picture, uv, tris, glow, tint);
            _overlay.AddVisual(m.Visual);
            a.Visuals.Add(m.Visual);
            return m;
        }

        /// <summary>Puts an element's centre at a screen point (pixels), scaled and faded.</summary>
        void At(FrameworkElement e, double x, double y, double scale, double opacity, double angle = 0)
        {
            var o = _overlay.Origin;
            Canvas.SetLeft(e, x - o.X - e.Width / 2);
            Canvas.SetTop(e, y - o.Y - e.Height / 2);
            if (e.RenderTransform is TransformGroup g && g.Children.Count == 2)
            {
                var s = (ScaleTransform)g.Children[0];
                s.ScaleX = s.ScaleY = Math.Max(0.0001, scale);
                ((RotateTransform)g.Children[1]).Angle = angle;
            }
            e.Opacity = Clamp01(opacity);
            e.Visibility = opacity <= 0.003 ? Visibility.Hidden : Visibility.Visible;
        }

        static T Centered<T>(T e) where T : FrameworkElement
        {
            e.RenderTransformOrigin = new Point(0.5, 0.5);
            var g = new TransformGroup();
            g.Children.Add(new ScaleTransform());
            g.Children.Add(new RotateTransform());
            e.RenderTransform = g;
            e.IsHitTestVisible = false;
            return e;
        }

        static Brush Glow(params (double At, uint Argb)[] stops)
        {
            var b = new RadialGradientBrush();
            foreach (var s in stops)
                b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(s.Argb >> 24), (byte)(s.Argb >> 16), (byte)(s.Argb >> 8), (byte)s.Argb), s.At));
            b.Freeze();
            return b;
        }

        static Ellipse Blob(double size, Brush fill) => Centered(new Ellipse { Width = size, Height = size, Fill = fill });

        static double Rnd(double a, double b) => a + Random.Shared.NextDouble() * (b - a);
        static double Phase(double t, double from, double to) => Clamp01((t - from) / (to - from));

        // ---------------- pieces that fly (Explosion, Shatter) ----------------

        sealed class Piece
        {
            public Point C;            // centre (window pixels)
            public Point[] Off;        // corners around the centre
            public double Vx, Vy, Spin, Flip, Delay, Dist;
            public double Dx, Dy;      // direction away from the impact
        }

        /// <summary>Turns triangles (window pixels) into pieces and a mesh whose texture lines up with the picture.</summary>
        PieceMesh BuildPieces(CloseAnim a, BitmapSource picture, RECT r, List<Point[]> tris, Color glow, out List<Piece> pieces)
        {
            pieces = new List<Piece>(tris.Count);
            var uv = new Point[tris.Count * 3];
            var idx = new int[tris.Count * 3];
            for (int i = 0; i < tris.Count; i++)
            {
                var t = tris[i];
                var c = new Point((t[0].X + t[1].X + t[2].X) / 3, (t[0].Y + t[1].Y + t[2].Y) / 3);
                pieces.Add(new Piece { C = c, Off = t.Select(q => new Point(q.X - c.X, q.Y - c.Y)).ToArray() });
                for (int k = 0; k < 3; k++)
                {
                    uv[i * 3 + k] = new Point(t[k].X / r.Width, t[k].Y / r.Height);
                    idx[i * 3 + k] = i * 3 + k;
                }
            }
            return AddMesh(a, picture, uv, idx, glow);
        }

        /// <summary>Writes a piece's corners into the mesh: moved to (x, y) on screen, turned, flipped and scaled.</summary>
        void PlacePiece(PieceMesh m, int i, Piece p, double x, double y, double angle, double flip, double scale, double z)
        {
            var o = _overlay.Origin;
            double cs = Math.Cos(angle), sn = Math.Sin(angle);
            for (int k = 0; k < p.Off.Length; k++)
            {
                double ox = p.Off[k].X * flip * scale, oy = p.Off[k].Y * scale;
                m.Points[i * p.Off.Length + k] = new Point3D(x + ox * cs - oy * sn - o.X, -(y + ox * sn + oy * cs - o.Y), z);
            }
        }

        static List<Point[]> JitteredGrid(double w, double h, int cells)
        {
            int cols = Math.Clamp((int)Math.Round(Math.Sqrt(cells * w / h)), 3, 30), rows = Math.Clamp((int)Math.Round(cells / (double)cols), 3, 30);
            var g = new Point[cols + 1, rows + 1];
            for (int i = 0; i <= cols; i++)
                for (int j = 0; j <= rows; j++)
                {
                    double jx = i == 0 || i == cols ? 0 : Rnd(-0.38, 0.38), jy = j == 0 || j == rows ? 0 : Rnd(-0.38, 0.38);
                    g[i, j] = new Point((i + jx) * w / cols, (j + jy) * h / rows);
                }
            var tris = new List<Point[]>();
            for (int i = 0; i < cols; i++)
                for (int j = 0; j < rows; j++)
                {
                    Point a = g[i, j], b = g[i + 1, j], c = g[i + 1, j + 1], d = g[i, j + 1];
                    if (Random.Shared.Next(2) == 0) { tris.Add(new[] { a, b, c }); tris.Add(new[] { a, c, d }); }
                    else { tris.Add(new[] { a, b, d }); tris.Add(new[] { b, c, d }); }
                }
            return tris;
        }

        Action<double, double> Explosion(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, big = Math.Max(w, h);
            var boom = new Point(w / 2 + Rnd(-0.08, 0.08) * w, h / 2 + Rnd(-0.08, 0.08) * h); // window pixels
            var mesh = BuildPieces(a, p.Picture, r, JitteredGrid(w, h, 64), Color.FromRgb(255, 105, 20), out var pieces);
            double maxDist = Math.Sqrt(w * w + h * h) / 2;
            foreach (var pc in pieces)
            {
                double dx = pc.C.X - boom.X, dy = pc.C.Y - boom.Y, d = Math.Sqrt(dx * dx + dy * dy);
                if (d < 1) { double ang = Rnd(0, Math.PI * 2); dx = Math.Cos(ang); dy = Math.Sin(ang); d = 1; }
                double speed = Rnd(500, 1700) * (0.45 + 0.75 * d / maxDist);
                pc.Vx = dx / d * speed;
                pc.Vy = dy / d * speed - Rnd(100, 450);
                pc.Spin = Rnd(3, 13) * (Random.Shared.Next(2) == 0 ? -1 : 1);
                pc.Flip = Rnd(2, 11);
            }

            // Fire, light and smoke on top.
            double bx = r.Left + boom.X, by = r.Top + boom.Y;
            var smoke = Enumerable.Range(0, 8).Select(_ => (E: Add(a, Blob(big * 0.45, Glow((0, 0x80454545), (0.55, 0x50383838), (1, 0x00303030)))),
                                                            X: bx + Rnd(-0.3, 0.3) * w, Y: by + Rnd(-0.25, 0.25) * h, Vx: Rnd(-60, 60), Vy: Rnd(-110, -30), S: Rnd(0.6, 1.1))).ToList();
            var fireball = Add(a, Blob(big * 1.0, Glow((0, 0xFFFFF1B0), (0.35, 0xF0FF9A2A), (0.7, 0x90D23A0A), (1, 0x00500000))));
            var flash = Add(a, Blob(big * 1.3, Glow((0, 0xFFFFFFFF), (0.2, 0xFFFFF6D0), (0.5, 0xA0FFB040), (1, 0x00FF6000))));
            var ring = Add(a, Centered(new Ellipse { Width = big * 1.8, Height = big * 1.8, Stroke = new SolidColorBrush(Color.FromArgb(220, 255, 220, 170)), StrokeThickness = 7 }));
            var sparkFill = new LinearGradientBrush(Color.FromArgb(0, 255, 140, 30), Color.FromArgb(255, 255, 250, 210), 0);
            sparkFill.Freeze();
            var sparks = Enumerable.Range(0, 90).Select(_ =>
            {
                double ang = Rnd(0, Math.PI * 2), sp = Rnd(700, 2400);
                return (E: Add(a, Centered(new Rectangle { Width = Rnd(10, 26), Height = Rnd(2, 4), Fill = sparkFill, RadiusX = 1.5, RadiusY = 1.5 })),
                        X: bx + Rnd(-0.25, 0.25) * w, Y: by + Rnd(-0.25, 0.25) * h, Vx: Math.Cos(ang) * sp, Vy: Math.Sin(ang) * sp - 200, Life: Rnd(0.35, 0.85));
            }).ToList();

            return (t, sec) =>
            {
                double s = sec;
                for (int i = 0; i < pieces.Count; i++)
                {
                    var pc = pieces[i];
                    const double drag = 1.4;
                    double k = (1 - Math.Exp(-drag * s)) / drag;
                    double x = r.Left + pc.C.X + pc.Vx * k, y = r.Top + pc.C.Y + pc.Vy * k + 700 * s * s;
                    PlacePiece(mesh, i, pc, x, y, pc.Spin * s, Math.Cos(pc.Flip * s), 1 - 0.5 * EaseOut(t), i * 0.002);
                }
                double glow = t < 0.04 ? t / 0.04 : 1 - Phase(t, 0.04, 0.4);
                mesh.Commit(t < 0.45 ? 1 : 1 - Phase(t, 0.45, 1), glow * 0.65);

                At(flash, bx, by, 0.15 + 0.85 * EaseOut(Phase(t, 0, 0.2)), 1 - Phase(t, 0.05, 0.3));
                At(fireball, bx, by - 30 * t, 0.2 + 0.95 * EaseOut(Phase(t, 0, 0.45)), 0.95 * (1 - Phase(t, 0.2, 0.62)));
                var rp = Phase(t, 0, 0.38);
                At(ring, bx, by, 0.08 + 0.92 * EaseOut(rp), 0.8 * (1 - rp));
                foreach (var sm in smoke)
                {
                    double life = Phase(t, 0.08, 1);
                    At(sm.E, sm.X + sm.Vx * sec, sm.Y + sm.Vy * sec, sm.S * (0.4 + 1.1 * EaseOut(life)), Math.Min(Phase(t, 0.08, 0.25), 1 - life) * 0.8);
                }
                foreach (var sp in sparks)
                {
                    double life = sec / (sp.Life * a.Duration / 1000);
                    if (life >= 1) { sp.E.Visibility = Visibility.Hidden; continue; }
                    const double drag = 2.2;
                    double k = (1 - Math.Exp(-drag * sec)) / drag;
                    double vx = sp.Vx * Math.Exp(-drag * sec), vy = sp.Vy * Math.Exp(-drag * sec) + 900 * sec;
                    At(sp.E, sp.X + sp.Vx * k, sp.Y + sp.Vy * k + 450 * sec * sec, 1, 1 - life * life, Math.Atan2(vy, vx) * 180 / Math.PI);
                }
            };
        }

        Action<double, double> Shatter(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            // Breaks from where it was closed (the close button), or its middle.
            var hit = new Point(Math.Clamp(p.Hit.X - r.Left, 8, w - 8), Math.Clamp(p.Hit.Y - r.Top, 8, h - 8));
            double far = new[] { new Point(0, 0), new Point(w, 0), new Point(0, h), new Point(w, h) }.Max(c => (c - hit).Length);

            // Glass-like shards: spokes out from the impact, cut by rings that get further apart.
            int spokes = 15;
            var angles = Enumerable.Range(0, spokes).Select(i => (i + Rnd(-0.3, 0.3)) * Math.PI * 2 / spokes).ToArray();
            var radii = new List<double> { 0 };
            for (double rad = Rnd(22, 34); ; rad *= Rnd(1.45, 1.75)) { radii.Add(rad); if (rad > far) break; }
            var v = new Point[radii.Count, spokes];
            for (int j = 0; j < radii.Count; j++)
                for (int k = 0; k < spokes; k++)
                {
                    double rr = radii[j] * (j == 0 || j == radii.Count - 1 ? 1 : Rnd(0.85, 1.15)), ang = angles[k] + (j == 0 ? 0 : Rnd(-0.08, 0.08));
                    v[j, k] = new Point(Math.Clamp(hit.X + Math.Cos(ang) * rr, 0, w), Math.Clamp(hit.Y + Math.Sin(ang) * rr, 0, h));
                }
            var tris = new List<Point[]>();
            static double Area(Point[] t) => Math.Abs((t[1].X - t[0].X) * (t[2].Y - t[0].Y) - (t[2].X - t[0].X) * (t[1].Y - t[0].Y)) / 2;
            void Tri(Point x, Point y, Point z) { var t = new[] { x, y, z }; if (Area(t) > 3) tris.Add(t); }
            for (int k = 0; k < spokes; k++)
            {
                int k2 = (k + 1) % spokes;
                Tri(hit, v[1, k], v[1, k2]);
                for (int j = 1; j < radii.Count - 1; j++)
                {
                    Tri(v[j, k], v[j, k2], v[j + 1, k2]);
                    Tri(v[j, k], v[j + 1, k2], v[j + 1, k]);
                }
            }
            var mesh = BuildPieces(a, p.Picture, r, tris, Colors.White, out var pieces);
            foreach (var pc in pieces)
            {
                var d = pc.C - hit;
                double len = Math.Max(1, d.Length);
                pc.Dx = d.X / len; pc.Dy = d.Y / len;
                pc.Dist = len / far;
                pc.Delay = 0.1 + pc.Dist * 0.24 + Rnd(0, 0.05);
                double push = Rnd(40, 260) * (1.2 - pc.Dist);
                pc.Vx = pc.Dx * push + Rnd(-40, 40);
                pc.Vy = pc.Dy * push * 0.6 - Rnd(0, 120);
                pc.Spin = Rnd(0.6, 4.5) * (Random.Shared.Next(2) == 0 ? -1 : 1);
                pc.Flip = Rnd(0, 6);
            }

            // The cracks, drawn as fine bright lines for a moment before the pieces fall.
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (int k = 0; k < spokes; k++)
                {
                    ctx.BeginFigure(hit, false, false);
                    for (int j = 1; j < radii.Count; j++) ctx.LineTo(v[j, k], true, true);
                }
                for (int j = 1; j < radii.Count - 1; j++)
                {
                    ctx.BeginFigure(v[j, 0], false, true);
                    for (int k = 1; k < spokes; k++) ctx.LineTo(v[j, k], true, true);
                }
            }
            geo.Freeze();
            var cracks = Add(a, new System.Windows.Shapes.Path { Data = geo, Stroke = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)), StrokeThickness = 1.3, Width = w, Height = h, Clip = new RectangleGeometry(new Rect(0, 0, w, h)), IsHitTestVisible = false });
            var cracksSoft = Add(a, new System.Windows.Shapes.Path { Data = geo, Stroke = new SolidColorBrush(Color.FromArgb(90, 200, 230, 255)), StrokeThickness = 4, Width = w, Height = h, Clip = new RectangleGeometry(new Rect(0, 0, w, h)), IsHitTestVisible = false });
            var impact = Add(a, Blob(140, Glow((0, 0xFFFFFFFF), (0.3, 0xB0DDEEFF), (1, 0x00A0C8FF))));
            double hx = r.Left + hit.X, hy = r.Top + hit.Y;

            return (t, sec) =>
            {
                double dur = a.Duration / 1000;
                double crack = Phase(t, 0, 0.05);
                for (int i = 0; i < pieces.Count; i++)
                {
                    var pc = pieces[i];
                    double s = Math.Max(0, t - pc.Delay) * dur;
                    double gap = 2.2 * crack * (1 - pc.Dist * 0.5);
                    double x = r.Left + pc.C.X + pc.Dx * gap + pc.Vx * s;
                    double y = r.Top + pc.C.Y + pc.Dy * gap + pc.Vy * s + 0.5 * 2600 * s * s;
                    PlacePiece(mesh, i, pc, x, y, pc.Spin * s, Math.Cos(pc.Flip * s), 1, i * 0.002);
                }
                mesh.Commit(1 - Phase(t, 0.7, 1), t < 0.04 ? t / 0.04 * 0.45 : 0.45 * (1 - Phase(t, 0.04, 0.22)));
                double lines = crack * (1 - Phase(t, 0.1, 0.24));
                foreach (var c in new[] { cracks, cracksSoft })
                {
                    Canvas.SetLeft(c, r.Left - _overlay.Origin.X);
                    Canvas.SetTop(c, r.Top - _overlay.Origin.Y);
                    c.Opacity = lines;
                }
                At(impact, hx, hy, 0.3 + 0.9 * EaseOut(Phase(t, 0, 0.12)), 1 - Phase(t, 0.03, 0.2));
            };
        }

        // ---------------- Disintegrate: the window turns into dust that drifts away ----------------

        Action<double, double> Disintegrate(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            double size = Math.Max(4, Math.Sqrt(w * h / 9000));
            int nx = (int)Math.Ceiling(w / size), ny = (int)Math.Ceiling(h / size), n = nx * ny;
            var noise = new ValueNoise(48, Math.Max(8, (int)(48 * h / w)), Random.Shared.Next());
            var uv = new Point[n * 4];
            var idx = new int[n * 6];
            var cx = new double[n]; var cy = new double[n]; var start = new double[n];
            var dx = new double[n]; var dy = new double[n]; var wob = new double[n]; var phase = new double[n];
            const double pad = 0.6; // pieces overlap a hair so no seams show while still whole
            int q = 0;
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++, q++)
                {
                    double x0 = i * size, y0 = j * size, x1 = Math.Min(w, x0 + size), y1 = Math.Min(h, y0 + size);
                    cx[q] = (x0 + x1) / 2; cy[q] = (y0 + y1) / 2;
                    uv[q * 4] = new Point((x0 - pad) / w, (y0 - pad) / h);
                    uv[q * 4 + 1] = new Point((x1 + pad) / w, (y0 - pad) / h);
                    uv[q * 4 + 2] = new Point((x1 + pad) / w, (y1 + pad) / h);
                    uv[q * 4 + 3] = new Point((x0 - pad) / w, (y1 + pad) / h);
                    int b = q * 4;
                    idx[q * 6] = b; idx[q * 6 + 1] = b + 3; idx[q * 6 + 2] = b + 1;
                    idx[q * 6 + 3] = b + 1; idx[q * 6 + 4] = b + 3; idx[q * 6 + 5] = b + 2;
                    double nv = noise.At(cx[q] / w, cy[q] / h);
                    start[q] = 0.52 * Clamp01(cx[q] / w * 0.7 + nv * 0.3 + Rnd(-0.04, 0.04));
                    double ang = Rnd(-0.95, -0.15), dist = Rnd(140, 520);
                    dx[q] = Math.Cos(ang) * dist; dy[q] = Math.Sin(ang) * dist;
                    wob[q] = Rnd(8, 30); phase[q] = Rnd(0, Math.PI * 2);
                }
            var mesh = AddMesh(a, p.Picture, uv, idx, Colors.White);

            return (t, sec) =>
            {
                var o = _overlay.Origin;
                var pts = mesh.Points;
                for (int k = 0; k < n; k++)
                {
                    double life = Clamp01((t - start[k]) / 0.46);
                    double e = Math.Pow(life, 1.6);
                    double x = r.Left + cx[k] + dx[k] * e + Math.Sin(phase[k] + life * 5) * wob[k] * life - o.X;
                    double y = r.Top + cy[k] + dy[k] * e + Math.Cos(phase[k] + life * 4) * wob[k] * 0.6 * life - o.Y;
                    double hs = (size / 2 + pad) * (life <= 0 ? 1 : Math.Pow(1 - life, 0.75) * 0.8);
                    int b = k * 4;
                    pts[b] = new Point3D(x - hs, -(y - hs), 0);
                    pts[b + 1] = new Point3D(x + hs, -(y - hs), 0);
                    pts[b + 2] = new Point3D(x + hs, -(y + hs), 0);
                    pts[b + 3] = new Point3D(x - hs, -(y + hs), 0);
                }
                mesh.Commit(1, 0);
            };
        }

        // ---------------- TV off: squashed to a bright line, then a dot ----------------

        Action<double, double> TvOff(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            var quad = new List<Point[]> { new[] { new Point(0, 0), new Point(w, 0), new Point(w, h) }, new[] { new Point(0, 0), new Point(w, h), new Point(0, h) } };
            var mesh = BuildPieces(a, p.Picture, r, quad, Colors.White, out _);
            var glowBrush = Glow((0, 0xFFFFFFFF), (0.35, 0xD0E4F4FF), (1, 0x0090C0FF));
            var line = Add(a, Centered(new Rectangle { Width = w * 1.15, Height = 46, Fill = glowBrush }));
            var dot = Add(a, Blob(90, glowBrush));

            return (t, sec) =>
            {
                var o = _overlay.Origin;
                double hw, hh, glow, lineOn, dotOn, dotScale = 1;
                if (t < 0.4)
                {
                    double k = Math.Pow(Phase(t, 0, 0.4), 2.2);
                    hw = w / 2 * (1 + 0.04 * k); hh = Math.Max(1.5, h / 2 * (1 - k)); glow = k; lineOn = Phase(t, 0.24, 0.4) * 0.95; dotOn = 0;
                }
                else if (t < 0.72)
                {
                    double k = Math.Pow(Phase(t, 0.4, 0.72), 2.4);
                    hw = Math.Max(1, w / 2 * 1.04 * (1 - k)); hh = 1.5; glow = 1; lineOn = 0.95; dotOn = Phase(t, 0.6, 0.72);
                }
                else { hw = 0; hh = 0; glow = 1; lineOn = 0; double k = Phase(t, 0.72, 1); dotOn = 1 - k; dotScale = 1 - 0.7 * k; }
                var pts = mesh.Points;
                Point3D P(double x, double y) => new Point3D(x - o.X, -(y - o.Y), 0);
                pts[0] = P(cx - hw, cy - hh); pts[1] = P(cx + hw, cy - hh); pts[2] = P(cx + hw, cy + hh);
                pts[3] = P(cx - hw, cy - hh); pts[4] = P(cx + hw, cy + hh); pts[5] = P(cx - hw, cy + hh);
                mesh.Commit(hw > 0 ? 1 : 0, glow);
                line.Width = Math.Max(4, hw * 2 * 1.15 + 30);
                At(line, cx, cy, 1, lineOn);
                At(dot, cx, cy, dotScale, dotOn);
            };
        }

        // ---------------- shader effects (Burn away, Black hole, Melt) ----------------

        Action<double, double> BurnAway(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            int gw = 256, gh = Math.Max(16, (int)Math.Round(256 * h / w));
            var noise = new ValueNoise(gw, gh, Random.Shared.Next(), octaves: 5, baseCell: 28);
            var hit = new Point(Clamp01((p.Hit.X - r.Left) / w), Clamp01((p.Hit.Y - r.Top) / h));
            var fx = new FxShader(Shader("Burn away"), noise.ToBrush()) { P1 = w / h, P2 = hit.X, P3 = hit.Y };
            var pic = Add(a, new Rectangle { Width = w, Height = h, Fill = new ImageBrush(p.Picture) { Stretch = Stretch.Fill }, Effect = fx, IsHitTestVisible = false });
            double diag = Math.Sqrt((w / h) * (w / h) + 1);
            double Burn(double u, double v) => noise.At(u, v) * 0.7 + Math.Sqrt(Math.Pow((u - hit.X) * w / h, 2) + Math.Pow(v - hit.Y, 2)) / diag * 0.3;

            var emberFill = Glow((0, 0xFFFFF6C8), (0.4, 0xFFFFA030), (1, 0x00FF5000));
            var embers = new List<(Ellipse E, double X, double Y, double Vx, double Vy, double Born, double Life)>();
            double last = 0;

            return (t, sec) =>
            {
                double progress = 1 - Math.Pow(1 - t, 1.5); // catches quickly, then eats the rest
                fx.P0 = progress;
                Canvas.SetLeft(pic, r.Left - _overlay.Origin.X);
                Canvas.SetTop(pic, r.Top - _overlay.Origin.Y);

                // Embers rise from the burning edge.
                double thr = progress * 1.1 - 0.04;
                int want = (int)((sec - last) * 160);
                if (want > 0) last = sec;
                for (int tries = 0; tries < 60 && want > 0 && embers.Count < 110; tries++)
                {
                    double u = Random.Shared.NextDouble(), v = Random.Shared.NextDouble();
                    if (Math.Abs(Burn(u, v) - thr) > 0.012) continue;
                    want--;
                    embers.Add((Add(a, Blob(Rnd(4, 10), emberFill)), r.Left + u * w, r.Top + v * h, Rnd(-50, 50), Rnd(-170, -50), sec, Rnd(0.35, 0.9)));
                }
                for (int i = embers.Count - 1; i >= 0; i--)
                {
                    var em = embers[i];
                    double age = sec - em.Born, life = age / em.Life;
                    if (life >= 1) { _overlay.Layer.Children.Remove(em.E); a.Elements.Remove(em.E); embers.RemoveAt(i); continue; }
                    At(em.E, em.X + em.Vx * age + Math.Sin(age * 9 + i) * 6, em.Y + em.Vy * age, 1 - life * 0.6, (1 - life) * (0.75 + 0.25 * Math.Sin(age * 40 + i)));
                }
            };
        }

        Action<double, double> BlackHole(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, mx = w * 0.25, my = h * 0.25;
            // A bigger box than the window, so the swirl has room to turn the corners.
            var brush = new ImageBrush(p.Picture) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(mx, my, w, h), TileMode = TileMode.None };
            var fx = new FxShader(Shader("Black hole"), null) { P1 = (w + 2 * mx) / (h + 2 * my) };
            var el = Add(a, new Rectangle { Width = w + 2 * mx, Height = h + 2 * my, Fill = brush, Effect = fx, IsHitTestVisible = false });
            return (t, sec) =>
            {
                fx.P0 = t;
                Canvas.SetLeft(el, r.Left - mx - _overlay.Origin.X);
                Canvas.SetTop(el, r.Top - my - _overlay.Origin.Y);
            };
        }

        Action<double, double> Melt(CloseAnim a, Primed p, int ext)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            var noise = new ValueNoise(256, 64, Random.Shared.Next(), octaves: 4, baseCell: 18);
            var brush = new ImageBrush(p.Picture) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, w, h), TileMode = TileMode.None };
            var fx = new FxShader(Shader("Melt"), noise.ToBrush()) { P2 = h / (h + ext) };
            var el = Add(a, new Rectangle { Width = w, Height = h + ext, Fill = brush, Effect = fx, IsHitTestVisible = false });
            return (t, sec) =>
            {
                fx.P0 = t;
                Canvas.SetLeft(el, r.Left - _overlay.Origin.X);
                Canvas.SetTop(el, r.Top - _overlay.Origin.Y);
            };
        }

        // ---------------- Glitch, Pixelate, Shredder, Fly away ----------------

        Action<double, double> Glitch(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, mx = Math.Max(40, w / 10);
            // Wider than the window, so slices can jump sideways.
            var brush = new ImageBrush(p.Picture) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(mx, 0, w, h), TileMode = TileMode.None };
            var fx = new FxShader(Shader("Glitch"), null) { P2 = mx / (w + 2 * mx) };
            var el = Add(a, new Rectangle { Width = w + 2 * mx, Height = h, Fill = brush, Effect = fx, IsHitTestVisible = false });
            return (t, sec) =>
            {
                fx.P0 = t;
                fx.P1 = Math.Floor(sec * 22) * 0.1379 % 1; // a new random look ~22 times a second, like a bad signal
                Canvas.SetLeft(el, r.Left - mx - _overlay.Origin.X);
                Canvas.SetTop(el, r.Top - _overlay.Origin.Y);
            };
        }

        Action<double, double> Pixelate(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            var fx = new FxShader(Shader("Pixelate"), null) { P1 = w, P2 = h };
            var el = Add(a, new Rectangle { Width = w, Height = h, Fill = new ImageBrush(p.Picture) { Stretch = Stretch.Fill }, Effect = fx, IsHitTestVisible = false });
            return (t, sec) =>
            {
                fx.P0 = t;
                Canvas.SetLeft(el, r.Left - _overlay.Origin.X);
                Canvas.SetTop(el, r.Top - _overlay.Origin.Y);
            };
        }

        /// <summary>The window slides down into a shredder slot along its bottom edge and comes out as swaying paper strips.</summary>
        Action<double, double> Shredder(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            int strips = Math.Clamp((int)(w / 16), 8, 120), rows = 18;
            double sw = w / strips;
            int perStrip = (rows + 1) * 2;
            var uv = new Point[strips * perStrip];
            var idx = new List<int>(strips * rows * 6);
            for (int s = 0; s < strips; s++)
                for (int j = 0; j <= rows; j++)
                {
                    int b = s * perStrip + j * 2;
                    uv[b] = new Point(s * sw / w, (double)j / rows);
                    uv[b + 1] = new Point((s + 1) * sw / w, (double)j / rows);
                    if (j < rows) { idx.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 }); }
                }
            var mesh = AddMesh(a, p.Picture, uv, idx.ToArray(), Colors.White);
            var sway = Enumerable.Range(0, strips).Select(_ => Rnd(-1, 1)).ToArray();
            var phase = Enumerable.Range(0, strips).Select(_ => Rnd(0, Math.PI * 2)).ToArray();
            var fall = Enumerable.Range(0, strips).Select(_ => Rnd(0.85, 1.25)).ToArray();
            double slot = r.Bottom, cx = r.Left + w / 2.0;

            // The shredder: a dark slot with a metal lip along the bottom of the window.
            var bar = Add(a, new Rectangle
            {
                Width = w + 36, Height = 16, RadiusX = 4, RadiusY = 4, IsHitTestVisible = false,
                Fill = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromRgb(0x9A, 0xA3, 0xAD), 0), new GradientStop(Color.FromRgb(0x3A, 0x40, 0x48), 0.45), new GradientStop(Color.FromRgb(0x10, 0x12, 0x16), 1) }, 90),
            });
            bar.RenderTransform = new ScaleTransform(1, 1);

            return (t, sec) =>
            {
                var o = _overlay.Origin;
                double feed = EaseIn(Phase(t, 0.05, 0.82)) * 0.25 + Phase(t, 0.05, 0.82) * 0.9; // how far the paper has gone down (window heights)
                var pts = mesh.Points;
                for (int s = 0; s < strips; s++)
                {
                    double sx = r.Left + s * sw, scx = sx + sw / 2;
                    for (int j = 0; j <= rows; j++)
                    {
                        double y = r.Top + h * j / rows + feed * h;
                        double depth = Math.Max(0, y - slot);
                        // Under the slot the strips fan out a little and sway, more the further down they hang.
                        double dx = (scx - cx) * 0.18 * depth / h * fall[s] + sway[s] * Math.Sin(phase[s] + depth * 0.025 + sec * 5) * Math.Min(depth, 90) * 0.22;
                        double dy = depth * (fall[s] - 1) * 0.6;
                        int b = s * perStrip + j * 2;
                        double gap = depth > 0 ? 1.2 : 0; // a hair apart once cut
                        pts[b] = new Point3D(sx + gap + dx - o.X, -(y + dy - o.Y), 0);
                        pts[b + 1] = new Point3D(sx + sw - gap + dx - o.X, -(y + dy - o.Y), 0);
                    }
                }
                mesh.Commit(1 - Phase(t, 0.78, 1), 0);
                Canvas.SetLeft(bar, r.Left - 18 - o.X);
                Canvas.SetTop(bar, slot - 8 - o.Y);
                bar.Opacity = Phase(t, 0, 0.06) * (1 - Phase(t, 0.85, 1));
            };
        }

        /// <summary>The window tips back and flies off into the distance, like a card thrown away.</summary>
        Action<double, double> FlyAway(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            int n = 12;
            var uv = new Point[(n + 1) * (n + 1)];
            var idx = new List<int>(n * n * 6);
            for (int j = 0; j <= n; j++)
                for (int i = 0; i <= n; i++)
                {
                    uv[j * (n + 1) + i] = new Point((double)i / n, (double)j / n);
                    if (i < n && j < n) { int b = j * (n + 1) + i; idx.AddRange(new[] { b, b + n + 1, b + 1, b + 1, b + n + 1, b + n + 2 }); }
                }
            var mesh = AddMesh(a, p.Picture, uv, idx.ToArray(), Colors.Black);
            double focal = Math.Max(w, h) * 1.6;
            double side = Random.Shared.Next(2) == 0 ? -1 : 1;

            return (t, sec) =>
            {
                var o = _overlay.Origin;
                double e = EaseIn(t) * 0.6 + t * 0.4;
                double ax = -1.05 * Smooth(t * 1.4);          // tips back
                double ay = side * 0.45 * e;                    // and turns a little
                double az = side * 0.25 * e;
                double z = e * focal * 3.2, ty = -h * 0.55 * e;  // away and up
                double cxs = Math.Cos(ax), sxs = Math.Sin(ax), cys = Math.Cos(ay), sys = Math.Sin(ay), czs = Math.Cos(az), szs = Math.Sin(az);
                var pts = mesh.Points;
                for (int j = 0; j <= n; j++)
                    for (int i = 0; i <= n; i++)
                    {
                        double x = (i / (double)n - 0.5) * w, y = (j / (double)n - 0.5) * h, zz = 0;
                        // pivot near the bottom edge so it tips back like a lid
                        y -= h * 0.5;
                        double y1 = y * cxs - zz * sxs, z1 = y * sxs + zz * cxs;
                        double x2 = x * cys + z1 * sys, z2 = -x * sys + z1 * cys;
                        double x3 = x2 * czs - y1 * szs, y3 = x2 * szs + y1 * czs;
                        y3 += h * 0.5 + ty;
                        double depth = Math.Max(1, focal + z2 + z);
                        double k = focal / depth;
                        pts[j * (n + 1) + i] = new Point3D(cx + x3 * k - o.X, -(cy + y3 * k - o.Y), 0);
                    }
                // Darkens a touch as it turns away from the light.
                mesh.Commit(1 - Phase(t, 0.55, 1), 0);
            };
        }

        const string GlitchHlsl = @"
sampler2D input : register(s0);
float progress : register(c0);
float seed : register(c1);
float mx : register(c2);
float hash(float2 p) { return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453); }
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float t = progress;
    float k = saturate(t * 1.5);
    float band = floor(uv.y * 26.0);
    float hb = hash(float2(band, seed * 91.0));
    float shift = (hash(float2(band + 7.0, seed * 37.0)) - 0.5) * 2.0 * mx * k * step(1.0 - 0.75 * k, hb);
    float2 u = uv + float2(shift, 0);
    float off = (0.004 + 0.02 * k) * (1 - 2 * mx);
    float4 cr = tex2D(input, u + float2(off, 0));
    float4 cg = tex2D(input, u);
    float4 cb = tex2D(input, u - float2(off, 0));
    float a = max(cg.a, max(cr.a, cb.a));
    float4 c = float4(cr.r, cg.g, cb.b, a);
    c.rgb *= 0.88 + 0.12 * sin(uv.y * 900.0);
    float2 blk = floor(float2((uv.x - mx) / (1 - 2 * mx), uv.y) * float2(16, 11));
    float gone = step(hash(blk + 3.1), t * 1.3 - 0.2);
    float flash = step(0.94, hash(blk + seed * 13.0)) * k;
    c.rgb = lerp(c.rgb, float3(0.6, 1.0, 1.0) * c.a, flash * 0.55);
    c *= 1 - gone;
    c *= 1 - smoothstep(0.82, 1.0, t);
    return c;
}";

        const string PixelateHlsl = @"
sampler2D input : register(s0);
float progress : register(c0);
float width : register(c1);
float height : register(c2);
float hash(float2 p) { return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453); }
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float t = progress;
    float bs = max(1.0, floor(1.0 + pow(saturate(t / 0.55), 1.6) * 44.0));
    float2 size = float2(width, height);
    float2 cell = floor(uv * size / bs);
    float2 suv = (cell + 0.5) * bs / size;
    float4 c = tex2D(input, suv);
    float2 big = floor(uv * size / 44.0);
    float h = hash(big);
    float leave = saturate((t - 0.35) / 0.6);
    float a = saturate((h - leave) * 10.0 + 1.0);
    a *= step(leave * 1.02, h + 0.02);
    return c * saturate(a);
}";

        // Pixel shaders, compiled once by Windows' own shader compiler (d3dcompiler_47.dll ships with Windows 10/11).
        // WPF works with premultiplied colours, so a pixel's colour is always scaled by its alpha.
        const string BurnHlsl = @"
sampler2D input : register(s0);
sampler2D noise : register(s1);
float progress : register(c0);
float aspect : register(c1);
float hx : register(c2);
float hy : register(c3);
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 c = tex2D(input, uv);
    float n = tex2D(noise, uv).r;
    float2 dh = (uv - float2(hx, hy)) * float2(aspect, 1);
    float d = n * 0.7 + length(dh) / sqrt(aspect * aspect + 1) * 0.3;
    float e = d - (progress * 1.1 - 0.04);
    float alive = smoothstep(0.0, 0.004, e);
    float3 base = c.rgb / max(c.a, 0.001);
    float charred = 1 - smoothstep(0.015, 0.09, e);
    float hot = 1 - smoothstep(0.0, 0.028, e);
    float3 fire = lerp(float3(1.0, 0.95, 0.65), float3(1.0, 0.42, 0.06), smoothstep(0.0, 0.028, e));
    float3 col = lerp(base * (1 - 0.85 * charred), fire, hot);
    float halo = (1 - smoothstep(0.0, 0.022, -e)) * (1 - alive) * 0.85;
    float a = alive * c.a + halo;
    return float4(col * alive * c.a + float3(1.0, 0.45, 0.08) * halo, a);
}";

        const string BlackHoleHlsl = @"
sampler2D input : register(s0);
float progress : register(c0);
float aspect : register(c1);
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float t = progress;
    float2 p = (uv - 0.5) * float2(aspect, 1);
    float r = length(p);
    float e = t * t * (3 - 2 * t);
    float s = max(1 - 0.985 * e, 0.012);
    float twist = t * t * 9.0 / (r * 2.6 + 0.3);
    float sn, cs;
    sincos(-twist, sn, cs);
    float2 q = float2(p.x * cs - p.y * sn, p.x * sn + p.y * cs) / s;
    float2 suv = q / float2(aspect, 1) + 0.5;
    float inside = step(0, suv.x) * step(suv.x, 1) * step(0, suv.y) * step(suv.y, 1);
    float4 c = tex2D(input, suv) * inside;
    float pull = saturate(t * 1.6 - r * 1.4);
    c.rgb = lerp(c.rgb, float3(0.55, 0.32, 1.0) * c.a, pull * 0.55);
    float core = max(0.11 * sin(3.14159 * min(t * 1.15, 1)), 0.0005);
    float disk = 1 - smoothstep(core * 0.8, core, r);
    float rim = (1 - smoothstep(0, core * 0.6, abs(r - core))) * saturate(core * 40);
    float4 o = c * (1 - disk) + float4(0, 0, 0, 1) * disk * saturate(t * 6);
    o += float4(0.85, 0.65, 1.0, 1) * rim * 0.8;
    o *= 1 - smoothstep(0.82, 1.0, t);
    return saturate(o);
}";

        const string MeltHlsl = @"
sampler2D input : register(s0);
sampler2D noise : register(s1);
float progress : register(c0);
float frac : register(c2);
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float t = progress;
    float lo = tex2D(noise, float2(uv.x * 0.3 + 0.35, 0.3)).r;
    float hi = tex2D(noise, float2(uv.x, 0.75)).r;
    float n = saturate(lo * 0.4 + hi * 0.6);
    float n2 = pow(n, 2.5);
    float stretch = t * t * (0.08 + 3.4 * n2);
    float shift = pow(t, 2.5) * frac * (0.08 + 0.8 * n2);
    float sy = (uv.y - shift) / (1 + stretch);
    float2 suv = float2(uv.x + sin(uv.y * 40 + n * 12) * 0.0025 * t, sy);
    float4 c = tex2D(input, suv) * step(0, sy);
    float wet = saturate(stretch * 0.5) * 0.18;
    c.rgb = c.rgb * (1 - wet);
    return c * (1 - smoothstep(0.62, 1.0, t));
}";

        static readonly Dictionary<string, byte[]> Compiled = new Dictionary<string, byte[]>();
        static bool? _shadersOk;

        [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ID3DBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] IntPtr GetBufferSize(); }

        [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
        static extern int D3DCompile([MarshalAs(UnmanagedType.LPStr)] string src, IntPtr size, string name, IntPtr defines, IntPtr include,
            string entry, string target, uint flags1, uint flags2, out ID3DBlob code, out ID3DBlob errors);

        /// <summary>The compiled shader for an effect, or null if this PC can't run it.</summary>
        static byte[] Shader(string style)
        {
            lock (Compiled)
            {
                if (Compiled.TryGetValue(style, out var done)) return done;
                byte[] code = null;
                try
                {
                    _shadersOk ??= RenderCapability.IsPixelShaderVersionSupported(3, 0);
                    if (_shadersOk == true)
                    {
                        var src = style switch { "Burn away" => BurnHlsl, "Black hole" => BlackHoleHlsl, "Glitch" => GlitchHlsl, "Pixelate" => PixelateHlsl,
                            "Game Over" => GameOverHlsl, "Teleport" => TeleportHlsl, "Wasted" or "You died" => WastedHlsl, "Ink in water" => InkHlsl, _ => MeltHlsl };
                        int hr = D3DCompile(src, (IntPtr)src.Length, style, IntPtr.Zero, IntPtr.Zero, "main", "ps_3_0", 1 << 15, 0, out var blob, out var errors);
                        if (hr >= 0 && blob != null)
                        {
                            code = new byte[(int)blob.GetBufferSize()];
                            Marshal.Copy(blob.GetBufferPointer(), code, 0, code.Length);
                        }
                        else if (errors != null)
                            Log.Info("Close effect shader: " + Marshal.PtrToStringAnsi(errors.GetBufferPointer()));
                    }
                }
                catch (Exception ex) { Log.Error(ex, "Close effect shader"); }
                Compiled[style] = code;
                return code;
            }
        }

        sealed class FxShader : ShaderEffect
        {
            public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(FxShader), 0);
            public static readonly DependencyProperty NoiseProperty = RegisterPixelShaderSamplerProperty("Noise", typeof(FxShader), 1);
            public static readonly DependencyProperty P0Property = DependencyProperty.Register("P0", typeof(double), typeof(FxShader), new UIPropertyMetadata(0.0, PixelShaderConstantCallback(0)));
            public static readonly DependencyProperty P1Property = DependencyProperty.Register("P1", typeof(double), typeof(FxShader), new UIPropertyMetadata(1.0, PixelShaderConstantCallback(1)));
            public static readonly DependencyProperty P2Property = DependencyProperty.Register("P2", typeof(double), typeof(FxShader), new UIPropertyMetadata(0.0, PixelShaderConstantCallback(2)));
            public static readonly DependencyProperty P3Property = DependencyProperty.Register("P3", typeof(double), typeof(FxShader), new UIPropertyMetadata(0.0, PixelShaderConstantCallback(3)));

            public FxShader(byte[] code, Brush noise)
            {
                var ps = new PixelShader();
                ps.SetStreamSource(new MemoryStream(code));
                PixelShader = ps;
                UpdateShaderValue(InputProperty);
                if (noise != null) SetValue(NoiseProperty, noise);
                UpdateShaderValue(P0Property);
                UpdateShaderValue(P1Property);
                UpdateShaderValue(P2Property);
                UpdateShaderValue(P3Property);
            }

            public double P0 { get => (double)GetValue(P0Property); set => SetValue(P0Property, value); }
            public double P1 { get => (double)GetValue(P1Property); set => SetValue(P1Property, value); }
            public double P2 { get => (double)GetValue(P2Property); set => SetValue(P2Property, value); }
            public double P3 { get => (double)GetValue(P3Property); set => SetValue(P3Property, value); }
        }

        /// <summary>Smooth random "clouds" (0..1), for burn edges, drips and when dust leaves.</summary>
        sealed class ValueNoise
        {
            readonly float[] _v;
            readonly int _w, _h;

            public ValueNoise(int w, int h, int seed, int octaves = 4, int baseCell = 12)
            {
                _w = w; _h = h;
                _v = new float[w * h];
                var rnd = new Random(seed);
                double amp = 1, total = 0;
                for (int o = 0, cell = Math.Max(2, baseCell); o < octaves && cell >= 2; o++, cell /= 2, amp *= 0.5)
                {
                    int gx = w / cell + 2, gy = h / cell + 2;
                    var g = new double[gx * gy];
                    for (int i = 0; i < g.Length; i++) g[i] = rnd.NextDouble();
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            double fx = (double)x / cell, fy = (double)y / cell;
                            int ix = (int)fx, iy = (int)fy;
                            double tx = Smooth(fx - ix), ty = Smooth(fy - iy);
                            double a = g[iy * gx + ix], b = g[iy * gx + ix + 1], c = g[(iy + 1) * gx + ix], d = g[(iy + 1) * gx + ix + 1];
                            _v[y * w + x] += (float)(amp * ((a + (b - a) * tx) * (1 - ty) + (c + (d - c) * tx) * ty));
                        }
                    total += amp;
                }
                float min = _v.Min(), max = _v.Max(), span = Math.Max(1e-5f, max - min);
                for (int i = 0; i < _v.Length; i++) _v[i] = (_v[i] - min) / span;
            }

            public double At(double u, double v)
            {
                int x = Math.Clamp((int)(u * (_w - 1)), 0, _w - 1), y = Math.Clamp((int)(v * (_h - 1)), 0, _h - 1);
                return _v[y * _w + x];
            }

            public Brush ToBrush()
            {
                var px = _v.Select(f => (byte)Math.Round(f * 255)).ToArray();
                var bmp = BitmapSource.Create(_w, _h, 96, 96, PixelFormats.Gray8, null, px, _w);
                bmp.Freeze();
                var b = new ImageBrush(bmp) { Stretch = Stretch.Fill };
                b.Freeze();
                return b;
            }
        }

        /// <summary>A picture cut into separate pieces (triangles or squares) that can each move on their own.</summary>
        sealed class PieceMesh
        {
            public ModelVisual3D Visual { get; }
            public Point3D[] Points { get; }
            readonly MeshGeometry3D _mesh = new MeshGeometry3D();
            readonly ImageBrush _brush;
            readonly SolidColorBrush _glow;

            public PieceMesh(BitmapSource picture, Point[] uv, int[] tris, Color glow, Color? tint = null)
            {
                Points = new Point3D[uv.Length];
                var tc = new PointCollection(uv); tc.Freeze();
                var ix = new Int32Collection(tris); ix.Freeze();
                _mesh.TextureCoordinates = tc;
                _mesh.TriangleIndices = ix;
                // Absolute 0..1 mapping, so texture coordinates are exact even when pieces reach a little past the edges.
                _brush = new ImageBrush(picture) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1) };
                RenderOptions.SetBitmapScalingMode(_brush, BitmapScalingMode.Linear);
                _glow = new SolidColorBrush(glow) { Opacity = 0 };
                var material = new MaterialGroup();
                material.Children.Add(new DiffuseMaterial(_brush) { Color = tint ?? Colors.White }); // a grey tint shades it darker
                material.Children.Add(new EmissiveMaterial(_glow));
                Visual = new ModelVisual3D { Content = new GeometryModel3D(_mesh, material) { BackMaterial = material } };
            }

            public void Commit(double opacity, double glow)
            {
                var pts = new Point3DCollection(Points);
                pts.Freeze();
                _mesh.Positions = pts;
                _brush.Opacity = Math.Clamp(opacity, 0, 1);
                _glow.Opacity = Math.Clamp(glow, 0, 1) * Math.Clamp(opacity, 0, 1);
            }
        }
    }
}
