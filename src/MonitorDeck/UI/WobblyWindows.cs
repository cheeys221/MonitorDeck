using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Jiggly ("wobbly") windows while dragging.
    ///
    /// When a window starts moving, its picture is copied and drawn as a soft mesh on the overlay, and the real
    /// window is made invisible underneath (it keeps moving normally, so snapping still works). The mesh is a grid
    /// of points on springs: the spot you grabbed follows the window exactly, points further away are looser, so the
    /// far side lags and wobbles. When you let go the wobble settles, then the real window shows again right there.
    ///
    /// Windows that can't safely be made invisible (modern apps that draw without a redirection surface, apps running
    /// as administrator, windows that manage their own transparency) just drag normally. A note on disk lists any
    /// window made invisible, so it's shown again even if MonitorDeck stops in the middle of a drag.
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        bool _wobblyOn;
        double _wobbliness = 0.5; // 0 = firm, 1 = very jiggly
        Wobble _wobble;           // the drag in progress (overlay thread)

        static string HiddenNoteFile => System.IO.Path.Combine(AppPaths.DataDir, "wobbly-hidden-windows.txt");

        void ConfigureWobbly(WindowLookSettings s)
        {
            _wobblyOn = s?.WobblyWindows == true;
            _wobbliness = Math.Clamp((s?.Wobbliness ?? 50) / 100.0, 0, 1);
            ShowLeftoverHiddenWindows();
        }

        // ---------------- drag events (UI thread) ----------------

        /// <summary>A window started moving or resizing.</summary>
        public void OnMoveSizeStart(IntPtr h)
        {
            if (!_wobblyOn || h == IntPtr.Zero || !WindowUtil.IsAppWindow(h)) return; // MonitorDeck's own windows wobble too
            if (!CanHide(h)) return;
            try
            {
                Win32.GetCursorPos(out var cursor);
                Win32.GetWindowRect(h, out var rect);
                double strength = _wobbliness;
                bool maximized = Win32.IsZoomed(h);
                EnsureThread();
                UpdateHoles();
                _fx.BeginInvoke(new Action(() => WobbleArm(h, rect, cursor, strength, maximized)));
            }
            catch (Exception ex) { Log.Error(ex, "Wobbly start"); }
        }

        /// <summary>The move or resize ended: let the wobble settle.</summary>
        public void OnMoveSizeEnd(IntPtr h)
        {
            if (_fx == null) return;
            _fx.BeginInvoke(new Action(() =>
            {
                if (_wobble == null || _wobble.Window != h || _wobble.Released) return;
                _wobble.Released = true;
                _wobble.ReleasedAt = _wobble.Clock.Elapsed.TotalSeconds;
            }));
        }

        // ---------------- the drag (overlay thread) ----------------

        sealed class Wobble
        {
            public IntPtr Window;
            public RECT StartRect;           // full window rectangle when the drag began
            public int BorderL, BorderR, BorderB; // invisible resize borders (the picture is the visible part)
            public BitmapSource Picture;
            public double GrabU, GrabV;      // where on the window it was grabbed (0..1)
            public double Strength;
            public bool Moving, Hidden, Released, Done;
            public double ReleasedAt;
            public int WarmupFrames;
            public bool WasMaximized;        // a maximized window shrinks back to normal size when pulled off the top
            public int RearmFrames;          // frames to wait for it to redraw at that size before taking its picture
            public Point Origin;
            public GridMesh Mesh;
            public Point[] Pos, Vel;         // spring points (physics grid)
            public Stopwatch Clock = Stopwatch.StartNew();
            public double LastTime;
            public HiddenState HiddenAs;
        }

        const int PhysN = 7;    // physics grid: 7×7 points
        const int RenderN = 24; // drawn as a smooth 24×24 mesh through them

        void WobbleArm(IntPtr h, RECT rect, POINT cursor, double strength, bool maximized)
        {
            if (_wobble != null) EndWobble(_wobble, immediately: true);
            var (_, visible) = RestoredRectFor(h, rect);
            var w = new Wobble
            {
                Window = h,
                StartRect = rect,
                BorderL = visible.Left - rect.Left,
                BorderR = rect.Right - visible.Right,
                BorderB = rect.Bottom - visible.Bottom,
                Strength = strength,
                GrabU = Math.Clamp((cursor.X - visible.Left) / (double)Math.Max(1, visible.Width), 0, 1),
                GrabV = Math.Clamp((cursor.Y - visible.Top) / (double)Math.Max(1, visible.Height), 0, 1),
            };
            // Copy the picture now, while the window is still fully on screen. (A maximized window gets its picture
            // once it has shrunk back to its normal size, see WobbleTick.)
            w.WasMaximized = maximized;
            if (!maximized) w.Picture = ScreenTools.Capture(visible);
            _wobble = w;
            if (!_wobbleHooked) { System.Windows.Media.CompositionTarget.Rendering += WobbleTick; _wobbleHooked = true; }
        }

        bool _wobbleHooked;

        /// <summary>The visible part of a window rectangle (without invisible resize borders).</summary>
        static (RECT Full, RECT Visible) RestoredRectFor(IntPtr h, RECT full)
        {
            int border = 0;
            const long WS_THICKFRAME = 0x00040000;
            if ((Win32.GetWindowLongPtr(h, -16).ToInt64() & WS_THICKFRAME) != 0)
            {
                uint dpi = GetDpiForWindow(h);
                if (dpi == 0) dpi = 96;
                border = Math.Max(0, GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi) - 1);
            }
            var visible = new RECT(full.Left + border, full.Top, full.Right - border, full.Bottom - border);
            if (visible.Width < 20 || visible.Height < 20) visible = full;
            return (full, visible);
        }

        void WobbleTick(object sender, EventArgs e)
        {
            var w = _wobble;
            if (w == null) { StopWobbleTicks(); return; }
            try
            {
                if (!Win32.IsWindow(w.Window)) { EndWobble(w, immediately: true); return; }
                Win32.GetWindowRect(w.Window, out var now);

                if (now.Width != w.StartRect.Width || now.Height != w.StartRect.Height)
                {
                    // A maximized window pulled off the top shrinks back to its normal size first: start over at that size.
                    if (w.WasMaximized && !w.Moving && !Win32.IsZoomed(w.Window))
                    {
                        w.WasMaximized = false;
                        w.StartRect = now;
                        w.RearmFrames = 3;
                        return;
                    }
                    EndWobble(w, immediately: true); // a resize isn't a move: leave it alone
                    return;
                }
                if (w.RearmFrames > 0)
                {
                    if (--w.RearmFrames > 0) return;
                    Rearm(w, now); // it has redrawn at its normal size: take its picture now
                    return;
                }
                if (w.Picture == null)
                {
                    if (w.Released) EndWobble(w, immediately: true);
                    return; // still maximized (just clicked, not pulled off yet)
                }

                if (!w.Moving)
                {
                    if (w.Released) { EndWobble(w, immediately: true); return; } // clicked the title bar without moving
                    if (Math.Abs(now.Left - w.StartRect.Left) < 2 && Math.Abs(now.Top - w.StartRect.Top) < 2) return;
                    StartMoving(w, now);
                    return; // first frame: the mesh sits exactly on the window
                }
                if (w.Pos != null && w.Mesh != null) Step(w, now);
            }
            catch (Exception ex) { Log.Error(ex, "Wobbly frame"); EndWobble(w, immediately: true); }
        }

        /// <summary>Takes the picture of a formerly maximized window at its normal size, wherever the drag has it now.</summary>
        void Rearm(Wobble w, RECT now)
        {
            var (_, visible) = RestoredRectFor(w.Window, now);
            Win32.GetCursorPos(out var cursor);
            w.StartRect = now;
            w.BorderL = visible.Left - now.Left;
            w.BorderR = now.Right - visible.Right;
            w.BorderB = now.Bottom - visible.Bottom;
            w.GrabU = Math.Clamp((cursor.X - visible.Left) / (double)Math.Max(1, visible.Width), 0, 1);
            w.GrabV = Math.Clamp((cursor.Y - visible.Top) / (double)Math.Max(1, visible.Height), 0, 1);
            w.Picture = ScreenTools.Capture(visible);
        }

        void StartMoving(Wobble w, RECT now)
        {
            var visible = Visible(w, now);
            // Set everything up before showing the overlay: showing it can let the next frame run in between.
            var pos = new Point[PhysN * PhysN];
            for (int r = 0; r < PhysN; r++)
                for (int c = 0; c < PhysN; c++)
                    pos[r * PhysN + c] = Rest(visible, c, r);
            w.Vel = new Point[PhysN * PhysN];
            w.Pos = pos;
            w.Mesh = new GridMesh(w.Picture, RenderN);
            w.Moving = true; // before showing the overlay, so a frame that sneaks in doesn't start the drag a second time
            _overlay.ShowOver(AllScreens());
            w.Origin = _overlay.Origin;
            w.Mesh.Update(w.Pos, PhysN, w.Origin);
            _overlay.AddVisual(w.Mesh.Visual);
            w.LastTime = w.Clock.Elapsed.TotalSeconds;
            w.WarmupFrames = 2; // let the mesh reach the screen before the real window goes invisible
        }

        static RECT AllScreens()
        {
            var all = Monitors.GetAll();
            return new RECT(all.Min(m => m.Bounds.Left), all.Min(m => m.Bounds.Top), all.Max(m => m.Bounds.Right), all.Max(m => m.Bounds.Bottom));
        }

        static RECT Visible(Wobble w, RECT full) => new RECT(full.Left + w.BorderL, full.Top, full.Right - w.BorderR, full.Bottom - w.BorderB);

        static Point Rest(RECT v, int c, int r) => new Point(v.Left + v.Width * (double)c / (PhysN - 1), v.Top + v.Height * (double)r / (PhysN - 1));

        /// <summary>Moves the spring points one frame towards where the window really is.</summary>
        void Step(Wobble w, RECT now)
        {
            var visible = Visible(w, now);
            double t = w.Clock.Elapsed.TotalSeconds;
            double dt = Math.Clamp(t - w.LastTime, 0.001, 1 / 30.0);
            w.LastTime = t;

            // Springs: stiff where you grabbed it, looser further away (more so with more wobble).
            double kFar = 900 - 780 * w.Strength, kNear = 2600;
            double damping = 30 - 18 * w.Strength;
            const int sub = 4;
            double h = dt / sub;
            double maxOff = 0, maxVel = 0;
            for (int s = 0; s < sub; s++)
            {
                for (int r = 0; r < PhysN; r++)
                    for (int c = 0; c < PhysN; c++)
                    {
                        int i = r * PhysN + c;
                        var rest = Rest(visible, c, r);
                        double du = (double)c / (PhysN - 1) - w.GrabU, dv = (double)r / (PhysN - 1) - w.GrabV;
                        double d = Math.Sqrt(du * du + dv * dv);
                        if (d < 0.12) { w.Pos[i] = rest; w.Vel[i] = new Point(); continue; } // the grabbed spot sticks to the cursor
                        double k = kFar + (kNear - kFar) * Math.Exp(-d * d * 6);
                        double ax = k * (rest.X - w.Pos[i].X) - damping * w.Vel[i].X;
                        double ay = k * (rest.Y - w.Pos[i].Y) - damping * w.Vel[i].Y;
                        var v = new Point(w.Vel[i].X + ax * h, w.Vel[i].Y + ay * h);
                        w.Vel[i] = v;
                        w.Pos[i] = new Point(w.Pos[i].X + v.X * h, w.Pos[i].Y + v.Y * h);
                        if (s == sub - 1)
                        {
                            maxOff = Math.Max(maxOff, Math.Abs(rest.X - w.Pos[i].X) + Math.Abs(rest.Y - w.Pos[i].Y));
                            maxVel = Math.Max(maxVel, Math.Abs(v.X) + Math.Abs(v.Y));
                        }
                    }
            }

            w.Mesh.Update(w.Pos, PhysN, w.Origin);

            if (w.WarmupFrames > 0 && --w.WarmupFrames == 0)
            {
                w.HiddenAs = HideWindow(w.Window);
                w.Hidden = w.HiddenAs != null;
                if (!w.Hidden) { EndWobble(w, immediately: true); return; } // couldn't hide it: just drag normally
            }

            // Let go and calmed down (or taking too long): show the real window again.
            if (w.Released && ((maxOff < 0.8 && maxVel < 8) || t - w.ReleasedAt > 2))
                EndWobble(w, immediately: false);
        }

        void EndWobble(Wobble w, bool immediately)
        {
            if (w.Done) return;
            w.Done = true;
            if (w.Hidden) ShowWindowAgain(w.Window, w.HiddenAs);
            // Keep the picture up for a moment while the real window draws itself again.
            void Remove()
            {
                if (w.Mesh != null) _overlay.RemoveVisual(w.Mesh.Visual);
                if (_wobble == w) _wobble = null;
                lock (_lock) if (_running == 0 && _anims.Count == 0 && _wobble == null) _overlay.HideNow();
            }
            if (immediately || w.Mesh == null) { Remove(); return; }
            var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal, _fx) { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (s, e) => { timer.Stop(); Remove(); };
            timer.Start();
        }

        void StopWobbleTicks()
        {
            if (_wobbleHooked) { System.Windows.Media.CompositionTarget.Rendering -= WobbleTick; _wobbleHooked = false; }
        }

        // ---------------- making the real window invisible (and back) ----------------

        /// <summary>
        /// How a window was hidden for a drag, so it can be put back exactly.
        /// Classic windows (drawn through Windows' redirection surface) are made fully see-through, which also hides
        /// any background Windows draws behind them. Modern ones (Discord, Chrome, Windows' own apps...) can't be made
        /// see-through from outside, so they get an empty "window region" (the shape Windows draws them in) instead.
        /// </summary>
        sealed class HiddenState
        {
            public bool ByRegion;
            public bool WasLayered;
            public uint Key, Flags;
            public byte Alpha = 255;
            public string Note(IntPtr h) => ByRegion ? $"{h.ToInt64()} R" : $"{h.ToInt64()} L {(WasLayered ? 1 : 0)} {Key} {Alpha} {Flags}";
        }

        const long WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        const uint LWA_ALPHA = 0x2;

        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
        [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

        static bool HasOwnRegion(IntPtr h)
        {
            var probe = CreateRectRgn(0, 0, 0, 0);
            try { return GetWindowRgn(h, probe) != 0; } // 0 = ERROR: the window has no region of its own
            finally { DeleteObject(probe); }
        }

        static bool Classic(IntPtr h)
        {
            long ex = Win32.GetExStyle(h);
            if ((ex & WS_EX_NOREDIRECTIONBITMAP) != 0) return false;
            // A window that manages its own transparency (UpdateLayeredWindow) can't be faded from outside.
            return (ex & Win32.WS_EX_LAYERED) == 0 || Win32.GetLayeredWindowAttributes(h, out _, out _, out _);
        }

        /// <summary>Whether a window can be hidden for the drag at all.</summary>
        static bool CanHide(IntPtr h) => Classic(h) || !HasOwnRegion(h);

        readonly Dictionary<IntPtr, HiddenState> _hiddenWindows = new Dictionary<IntPtr, HiddenState>();

        HiddenState HideWindow(IntPtr h)
        {
            try
            {
                HiddenState state = Classic(h) ? HideClassic(h) : null;
                if (state == null && !HasOwnRegion(h))
                {
                    var empty = CreateRectRgn(0, 0, 0, 0); // Windows owns the region once it's set
                    if (SetWindowRgn(h, empty, true) != 0) state = new HiddenState { ByRegion = true };
                    else DeleteObject(empty); // not allowed (e.g. an admin app)
                }
                if (state == null) return null;
                lock (_lock) _hiddenWindows[h] = state;
                SaveHiddenNote();
                return state;
            }
            catch { return null; }
        }

        static HiddenState HideClassic(IntPtr h)
        {
            long ex = Win32.GetExStyle(h);
            var state = new HiddenState { WasLayered = (ex & Win32.WS_EX_LAYERED) != 0 };
            if (state.WasLayered)
            {
                if (!Win32.GetLayeredWindowAttributes(h, out state.Key, out state.Alpha, out state.Flags)) return null;
            }
            else
            {
                Win32.SetExStyle(h, ex | Win32.WS_EX_LAYERED);
                if ((Win32.GetExStyle(h) & Win32.WS_EX_LAYERED) == 0) return null; // not allowed (e.g. an admin app)
            }
            if (Win32.SetLayeredWindowAttributes(h, 0, 0, LWA_ALPHA)) return state;
            if (!state.WasLayered) Win32.SetExStyle(h, Win32.GetExStyle(h) & ~Win32.WS_EX_LAYERED);
            return null;
        }

        void ShowWindowAgain(IntPtr h, HiddenState state)
        {
            try
            {
                if (state != null && Win32.IsWindow(h))
                {
                    if (state.ByRegion) SetWindowRgn(h, IntPtr.Zero, true);
                    else if (state.WasLayered) Win32.SetLayeredWindowAttributes(h, state.Key, state.Alpha, state.Flags);
                    else
                    {
                        Win32.SetLayeredWindowAttributes(h, 0, 255, LWA_ALPHA);
                        Win32.SetExStyle(h, Win32.GetExStyle(h) & ~Win32.WS_EX_LAYERED);
                    }
                    RedrawWindow(h, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x80 | 0x400 | 0x100); // invalidate, all children, frame, update now
                }
            }
            catch (Exception ex) { Log.Error(ex, "Wobbly show window"); }
            lock (_lock) _hiddenWindows.Remove(h);
            SaveHiddenNote();
        }

        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

        void SaveHiddenNote()
        {
            try
            {
                List<string> lines;
                lock (_lock) lines = _hiddenWindows.Select(p => p.Value.Note(p.Key)).ToList();
                if (lines.Count == 0) { if (System.IO.File.Exists(HiddenNoteFile)) System.IO.File.Delete(HiddenNoteFile); }
                else System.IO.File.WriteAllLines(HiddenNoteFile, lines);
            }
            catch { }
        }

        /// <summary>Shows any window MonitorDeck hid during a drag and couldn't show again (it stopped mid-drag).</summary>
        void ShowLeftoverHiddenWindows()
        {
            try
            {
                if (!System.IO.File.Exists(HiddenNoteFile)) return;
                foreach (var line in System.IO.File.ReadAllLines(HiddenNoteFile))
                {
                    var p = line.Split(' ');
                    if (p.Length < 2 || !long.TryParse(p[0], out var hv)) continue;
                    var h = new IntPtr(hv);
                    lock (_lock) if (_hiddenWindows.ContainsKey(h)) continue;
                    HiddenState state;
                    if (p[1] == "R") state = new HiddenState { ByRegion = true };
                    else
                    {
                        int o = p[1] == "L" ? 2 : 1; // older notes (0.6.2) have no "L"
                        if (p.Length < o + 4) continue;
                        state = new HiddenState { WasLayered = p[o] == "1", Key = uint.Parse(p[o + 1]), Alpha = byte.Parse(p[o + 2]), Flags = uint.Parse(p[o + 3]) };
                    }
                    ShowWindowAgain(h, state);
                }
            }
            catch (Exception ex) { Log.Error(ex, "Wobbly leftovers"); }
        }

        /// <summary>On exit: nothing may stay invisible.</summary>
        void ShowAllHiddenWindows()
        {
            List<KeyValuePair<IntPtr, HiddenState>> all;
            lock (_lock) all = _hiddenWindows.ToList();
            foreach (var p in all) ShowWindowAgain(p.Key, p.Value);
        }

        // ---------------- the soft mesh ----------------

        /// <summary>A picture drawn as a smooth grid whose shape follows a small grid of spring points.</summary>
        sealed class GridMesh
        {
            readonly int _n;
            readonly MeshGeometry3D _mesh = new MeshGeometry3D();
            readonly Point3D[] _points;
            public ModelVisual3D Visual { get; }

            public GridMesh(BitmapSource picture, int n)
            {
                _n = n;
                _points = new Point3D[(n + 1) * (n + 1)];
                var uv = new PointCollection(_points.Length);
                var idx = new Int32Collection(n * n * 6);
                for (int r = 0; r <= n; r++)
                    for (int c = 0; c <= n; c++)
                        uv.Add(new Point((double)c / n, (double)r / n));
                for (int r = 0; r < n; r++)
                    for (int c = 0; c < n; c++)
                    {
                        int tl = r * (n + 1) + c, tr = tl + 1, bl = tl + n + 1, br = bl + 1;
                        idx.Add(tl); idx.Add(bl); idx.Add(tr);
                        idx.Add(tr); idx.Add(bl); idx.Add(br);
                    }
                uv.Freeze();
                idx.Freeze();
                _mesh.TextureCoordinates = uv;
                _mesh.TriangleIndices = idx;
                var brush = new ImageBrush(picture) { Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
                brush.Freeze();
                var material = new DiffuseMaterial(brush);
                material.Freeze();
                Visual = new ModelVisual3D { Content = new GeometryModel3D(_mesh, material) { BackMaterial = material } };
            }

            /// <summary>Lays the picture through the spring points with smooth (Catmull-Rom) curves between them.</summary>
            public void Update(Point[] phys, int pn, Point origin)
            {
                for (int r = 0; r <= _n; r++)
                {
                    double fy = (double)r / _n * (pn - 1);
                    for (int c = 0; c <= _n; c++)
                    {
                        double fx = (double)c / _n * (pn - 1);
                        var p = Sample(phys, pn, fx, fy);
                        _points[r * (_n + 1) + c] = new Point3D(p.X - origin.X, -(p.Y - origin.Y), 0);
                    }
                }
                var pts = new Point3DCollection(_points);
                pts.Freeze();
                _mesh.Positions = pts;
            }

            static Point Sample(Point[] g, int n, double fx, double fy)
            {
                int ix = Math.Min((int)fx, n - 2), iy = Math.Min((int)fy, n - 2);
                double tx = fx - ix, ty = fy - iy;
                double x = 0, y = 0;
                for (int j = -1; j <= 2; j++)
                {
                    double wy = CatmullRom(j, ty);
                    int ry = Math.Clamp(iy + j, 0, n - 1);
                    for (int i = -1; i <= 2; i++)
                    {
                        double wx = CatmullRom(i, tx) * wy;
                        var p = g[ry * n + Math.Clamp(ix + i, 0, n - 1)];
                        x += p.X * wx;
                        y += p.Y * wx;
                    }
                }
                return new Point(x, y);
            }

            /// <summary>Catmull-Rom weight for control point offset k (-1..2) at t in [0,1].</summary>
            static double CatmullRom(int k, double t)
            {
                double t2 = t * t, t3 = t2 * t;
                return k switch
                {
                    -1 => 0.5 * (-t3 + 2 * t2 - t),
                    0 => 0.5 * (3 * t3 - 5 * t2 + 2),
                    1 => 0.5 * (-3 * t3 + 4 * t2 + t),
                    _ => 0.5 * (t3 - t2),
                };
            }
        }
    }
}