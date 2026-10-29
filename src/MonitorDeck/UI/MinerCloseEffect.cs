using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using MonitorDeck.Core;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The "Minecraft" close effect, a little scene: a blocky miner walks in, mines the window (it cracks with every
    /// hit), the window pops into a small spinning block item that drops to the floor, the miner walks over and picks
    /// it up, then walks off screen. The miner is MonitorDeck's own blocky character, drawn from plain rectangles.
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        Action<double, double> BlockBreak(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            var mon = Monitors.FromPoint((int)cx, (int)cy).Bounds;
            double speed = 1700 / a.Duration; // the speed slider

            // Sizes: the miner is 32 "pixels" tall, each u screen pixels.
            double H = Math.Clamp(h * 0.45, 120, 260), u = H / 32, half = 5 * u;
            double floorY = Math.Min(r.Bottom, mon.Bottom);
            double S = Math.Clamp(H * 0.42, 48, 110);

            // The timeline, in seconds (at normal speed).
            double startX = mon.Left - half * 2;
            double standX = Math.Max(mon.Left + half, r.Left - 9 * u);
            double v1 = Math.Max(650, (standX - startX) / 0.9), T1 = Math.Max(0, standX - startX) / v1;
            const double swing = 0.3;
            double T2 = T1 + swing * 3;          // three hits
            double T3 = T2 + 0.6;                // breaks, the item drops and lands
            double itemX = Math.Clamp(cx, mon.Left + S, mon.Right - S), itemFloor = floorY - S / 2;
            double d2 = itemX - standX, v2 = 650, T4 = T3 + Math.Max(0.08, Math.Abs(d2) / v2);
            double T5 = T4 + 0.18;               // picks it up
            double endX = mon.Right + half * 2, v3 = Math.Max(700, (endX - itemX) / 1.2), T6 = T5 + (endX - itemX) / v3 + 0.05;
            a.Duration = T6 * 1000 / speed;

            // The window, then the item: one picture that shrinks to a small spinning block.
            const int n = 4;
            var mesh = TiltMesh(a, p.Picture, n, Colors.White);

            // Cracks (the same pixel-crack pattern on every block of the window, growing in 8 steps).
            double target = Math.Clamp(Math.Max(w, h) / 6, 40, 160);
            int cols = Math.Max(2, (int)Math.Round(w / target)), rows = Math.Max(2, (int)Math.Round(h / target));
            double cw = w / cols, ch = h / rows;
            var cracks = CrackStages(a, w, h, cols, rows, cw, ch);

            // Breaking bits in the window's colours.
            int bits = 60;
            var buv = new Point[bits * 4]; var bidx = new int[bits * 6];
            var bx = new double[bits]; var by = new double[bits]; var bvx = new double[bits]; var bvy = new double[bits]; var bs = new double[bits];
            for (int k = 0; k < bits; k++)
            {
                double uu = Rnd(0.02, 0.98), vv = Rnd(0.02, 0.98);
                for (int c = 0; c < 4; c++) buv[k * 4 + c] = new Point(uu + (c is 1 or 2 ? 0.004 : 0), vv + (c >= 2 ? 0.004 : 0));
                int b = k * 4;
                bidx[k * 6] = b; bidx[k * 6 + 1] = b + 1; bidx[k * 6 + 2] = b + 2; bidx[k * 6 + 3] = b; bidx[k * 6 + 4] = b + 2; bidx[k * 6 + 5] = b + 3;
                bx[k] = r.Left + uu * w; by[k] = r.Top + vv * h; bs[k] = Rnd(4, 10);
                bvx[k] = Rnd(-420, 420); bvy[k] = Rnd(-700, -150);
            }
            var bitMesh = AddMesh(a, p.Picture, buv, bidx, Colors.White);

            if (_look != null)
            {
                UsePickaxe(_look);
                _minerSkin = _look.MinerSkin ?? "";
            }
            var miner = BuildMiner(u, out var frontArm, out var backArm, out var frontLeg, out var backLeg, out var flip, LoadSkin(_minerSkin));
            Add(a, miner);

            double itemY = cy, itemVy = 0, lastT = 0, walked = 0, lastX = startX;
            bool landed = false;

            return (t, sec) =>
            {
                var o = _overlay.Origin;
                double T = t * T6, dt = Math.Clamp(T - lastT, 0, 0.05);
                lastT = T;

                // ---- the miner ----
                double x, face = 1, armFront = 0;
                bool walking;
                if (T < T1) { x = startX + v1 * T; walking = true; }
                else if (T < T3)
                {
                    x = standX; walking = false;
                    if (T < T2)
                    {
                        double m = (T - T1) / swing, f = m - Math.Floor(m);
                        armFront = f < 0.55 ? -20 - 140 * EaseOut(f / 0.55) : -160 + 130 * EaseIn((f - 0.55) / 0.45);
                    }
                }
                else if (T < T4) { x = standX + Math.Sign(d2) * Math.Min(Math.Abs(d2), v2 * (T - T3)); walking = true; face = d2 < 0 ? -1 : 1; }
                else if (T < T5) { x = itemX; walking = false; armFront = -50 * Math.Sin(Math.PI * (T - T4) / (T5 - T4)); }
                else { x = itemX + v3 * (T - T5); walking = true; }
                walked += Math.Abs(x - lastX);
                lastX = x;
                double ph = walked / (u * 9) * Math.PI;
                double legA = walking ? Math.Sin(ph) * 30 : 0;
                frontLeg.Angle = legA; backLeg.Angle = -legA;
                backArm.Angle = walking ? legA * 0.8 : 0;
                frontArm.Angle = walking ? -legA * 0.8 - 15 : armFront;
                flip.ScaleX = face;
                double bob = walking ? Math.Abs(Math.Sin(ph)) * u * 0.6 : 0;
                Canvas.SetLeft(miner, x - miner.Width / 2 - o.X);
                Canvas.SetTop(miner, floorY - miner.Height + u - bob - o.Y);
                miner.Visibility = Visibility.Visible;

                // ---- cracks and the window ----
                int hitsDone = T < T1 ? 0 : (int)Math.Min(3, Math.Floor((T - T1) / swing + 0.05));
                double sinceHit = T < T1 ? 9 : (T - T1) - Math.Floor((T - T1) / swing + 0.05) * swing + 0.05 * swing;
                int stage = T < T1 ? -1 : T >= T2 ? -1 : Math.Min(7, (int)((T - T1) / (T2 - T1) * 8));
                for (int s = 0; s < cracks.Count; s++)
                {
                    cracks[s].Visibility = s == stage ? Visibility.Visible : Visibility.Hidden;
                    Canvas.SetLeft(cracks[s], r.Left - o.X);
                    Canvas.SetTop(cracks[s], r.Top - o.Y);
                }

                if (T < T2)
                {
                    double shake = hitsDone > 0 && sinceHit < 0.12 ? Math.Sin(sinceHit * 120) * 5 * (1 - sinceHit / 0.12) : 0;
                    Project(mesh, n, r, 0, 0, 0, 0, shake, 0);
                    mesh.Commit(1, 0);
                }
                else
                {
                    double pop = EaseOut(Phase(T, T2, T2 + 0.15));
                    if (T >= T2 + 0.1 && !landed)
                    {
                        if (itemVy == 0 && itemY == cy) itemVy = -380;
                        itemVy += 2600 * dt; itemY += itemVy * dt;
                        if (itemY > itemFloor && itemVy > 0)
                        {
                            itemY = itemFloor; itemVy = -itemVy * 0.3;
                            if (Math.Abs(itemVy) < 120) { itemVy = 0; landed = true; }
                        }
                    }
                    double ix = cx + (itemX - cx) * pop, iy = itemY - (landed ? (Math.Sin(T * 4) + 1) * u * 0.8 : 0);
                    double size = 1;
                    if (T >= T4)
                    {
                        // Picked up: it flies into the miner.
                        double k = EaseIn(Phase(T, T4, T5));
                        ix += (x - ix) * k; iy += (floorY - 18 * u - iy) * k; size = 1 - k;
                    }
                    double sx = 1 + (S / w - 1) * pop, sy = 1 + (S / h - 1) * pop;
                    Project(mesh, n, r, 0, pop * T * 2.4, 0, 0, ix - cx, iy - cy, 0, sx * size, sy * size);
                    mesh.Commit(T >= T5 ? 0 : 1, 0);
                }

                // ---- breaking bits ----
                var bp = bitMesh.Points;
                double age = T >= T2 ? T - T2 : -1;
                for (int k = 0; k < bits; k++)
                {
                    double life = age < 0 ? 1 : age / 0.55;
                    double s = life >= 1 ? 0 : bs[k] * (1 - life) / 2;
                    double aa = Math.Max(0, age);
                    double px = bx[k] + bvx[k] * aa - o.X, py = by[k] + bvy[k] * aa + 1300 * aa * aa - o.Y;
                    int b = k * 4;
                    bp[b] = new Point3D(px - s, -(py - s), 3); bp[b + 1] = new Point3D(px + s, -(py - s), 3); bp[b + 2] = new Point3D(px + s, -(py + s), 3); bp[b + 3] = new Point3D(px - s, -(py + s), 3);
                }
                bitMesh.Commit(1, 0);
            };
        }

        /// <summary>8 growing stages of a pixel-crack pattern, repeated on every block of the window (all hidden at first).</summary>
        List<Path> CrackStages(CloseAnim a, double w, double h, int cols, int rows, double cw, double ch)
        {
            var rnd = new Random();
            var tips = new List<(int X, int Y, int D)> { (8, 8, 0), (8, 8, 1), (7, 9, 2), (9, 7, 3) };
            var all = new List<(Point A, Point B)>();
            var stages = new List<List<(Point A, Point B)>>();
            for (int s = 0; s < 8; s++)
            {
                if (s == 3) tips.Add((rnd.Next(4, 12), rnd.Next(4, 12), rnd.Next(4)));
                if (s == 5) tips.Add((rnd.Next(2, 14), rnd.Next(2, 14), rnd.Next(4)));
                for (int t = 0; t < tips.Count; t++)
                {
                    var (tx, ty, d) = tips[t];
                    for (int step = 0; step < 2; step++)
                    {
                        if (rnd.Next(3) == 0) d = (d + (rnd.Next(2) == 0 ? 1 : 3)) % 4;
                        int len = rnd.Next(1, 4);
                        int nx = Math.Clamp(tx + (d == 0 ? len : d == 2 ? -len : 0), 0, 16), ny = Math.Clamp(ty + (d == 1 ? len : d == 3 ? -len : 0), 0, 16);
                        all.Add((new Point(tx, ty), new Point(nx, ny)));
                        tx = nx; ty = ny;
                    }
                    tips[t] = (tx, ty, d);
                }
                stages.Add(all.ToList());
            }
            return stages.Select(segs =>
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                    for (int j = 0; j < rows; j++)
                        for (int i = 0; i < cols; i++)
                            foreach (var (pa, pb) in segs)
                            {
                                ctx.BeginFigure(new Point(i * cw + pa.X * cw / 16, j * ch + pa.Y * ch / 16), false, false);
                                ctx.LineTo(new Point(i * cw + pb.X * cw / 16, j * ch + pb.Y * ch / 16), true, false);
                            }
                g.Freeze();
                return Add(a, new Path
                {
                    Data = g, Width = w, Height = h, IsHitTestVisible = false, Visibility = Visibility.Hidden,
                    Stroke = new SolidColorBrush(Color.FromArgb(185, 18, 18, 18)), StrokeThickness = Math.Max(2, Math.Min(cw, ch) / 22),
                    StrokeStartLineCap = PenLineCap.Square, StrokeEndLineCap = PenLineCap.Square,
                });
            }).ToList();
        }

        /// <summary>
        /// A blocky miner seen from the side, facing right: hard hat with a lamp, orange shirt, grey trousers, and a
        /// pickaxe in the front hand. Arms and legs turn at the shoulder and hip.
        /// </summary>
        static Canvas BuildMiner(double u, out RotateTransform frontArm, out RotateTransform backArm, out RotateTransform frontLeg, out RotateTransform backLeg, out ScaleTransform flip, SkinParts parts = null)
        {
            if (parts != null) return BuildFromSkin(u, parts, out frontArm, out backArm, out frontLeg, out backLeg, out flip);
            double W = 30 * u, H = 34 * u, ox = 15 * u, oy = 33 * u; // feet at (ox, oy)
            var fig = new Canvas { Width = W, Height = H, IsHitTestVisible = false, Visibility = Visibility.Hidden };
            Rectangle Box(Canvas parent, double x0, double y0, double x1, double y1, uint rgb)
            {
                var rect = new Rectangle
                {
                    Width = (x1 - x0) * u + 0.5, Height = (y1 - y0) * u + 0.5,
                    Fill = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)),
                };
                Canvas.SetLeft(rect, ox + x0 * u); Canvas.SetTop(rect, oy + y0 * u);
                parent.Children.Add(rect);
                return rect;
            }
            Canvas Limb(double px, double py, out RotateTransform rot)
            {
                var c = new Canvas { Width = W, Height = H };
                rot = new RotateTransform(0, ox + px * u, oy + py * u);
                c.RenderTransform = rot;
                fig.Children.Add(c);
                return c;
            }
            const uint skin = 0xD9A27A, skinLight = 0xE8B892, skinDark = 0xB98663, skinShade = 0x9E6F52,
                shirt = 0xE07A1F, shirtLight = 0xF29A42, shirtDark = 0xB45F14, shirtShade = 0x8E4A10,
                pants = 0x3B3F46, pantsLight = 0x4D525B, pantsDark = 0x2C2F35, pantsShade = 0x22252A,
                boots = 0x3A2A1E, bootsDark = 0x231912, sole = 0x14100C,
                hat = 0xF2C230, hatLight = 0xFFE27A, hatDark = 0xC99A1A, lamp = 0xFFF6C8, hair = 0x5A3A22, hairDark = 0x3E2716;

            // ---- back leg and back arm (darker: in the shade behind the body) ----
            var bl = Limb(0, -12, out backLeg);
            Box(bl, -2, -12, 2, 0, pantsDark); Box(bl, -2, -12, -1.2, -2, pantsShade); Box(bl, -2, -7, 2, -6, pantsShade);
            Box(bl, -2, -3, 2.6, 0, bootsDark); Box(bl, -2, -0.6, 2.6, 0, sole);
            var ba = Limb(0, -22, out backArm);
            Box(ba, -2, -24, 2, -17, shirtDark); Box(ba, -2, -24, -1.2, -17, shirtShade); Box(ba, -2, -17.6, 2, -17, shirtShade);
            Box(ba, -2, -17, 2, -12, skinDark); Box(ba, -2, -13, 2, -12, skinShade);

            // ---- body: shirt with shading, collar, pocket, belt and buckle ----
            Box(fig, -2, -24, 2, -12, shirt);
            Box(fig, -2, -24, -1.2, -13, shirtDark);          // back edge in shade
            Box(fig, 1.2, -24, 2, -13, shirtLight);           // front edge catching the light
            Box(fig, 0.4, -24, 2, -23.2, skin);               // open collar
            Box(fig, -0.4, -21.6, 1.4, -19.6, shirtDark); Box(fig, -0.4, -21.6, 1.4, -21.1, shirtShade); // pocket
            Box(fig, -2, -13.4, 2, -12, 0x4A2E16); Box(fig, 0.6, -13.4, 1.8, -12, 0xC9B26A); // belt, buckle

            // ---- head: face, ear, hair under the hard hat ----
            Box(fig, -4, -32, 4, -24, skin);
            Box(fig, -4, -30, -2, -26.4, hair); Box(fig, -4, -27, -2.6, -26.4, hairDark);   // hair at the back
            Box(fig, -1.6, -28.4, -0.2, -26.6, skinDark); Box(fig, -1.2, -28, -0.6, -27, skinShade); // ear
            Box(fig, 1.2, -29.4, 3, -28.8, hair);                                             // eyebrow
            Box(fig, 1.4, -28.6, 2.8, -27.6, 0xF4F4F4); Box(fig, 2.2, -28.6, 2.8, -27.6, 0x3A2C6E); // eye
            Box(fig, 3.6, -27.6, 4.6, -26.2, skinDark); Box(fig, 3.6, -26.6, 4.6, -26.2, skinShade); // nose
            Box(fig, 2.4, -25.6, 3.8, -25, 0x8A4A3A);                                         // mouth
            Box(fig, 3.2, -30, 4, -24.6, skinLight);                                          // light on the face
            Box(fig, -4, -24.8, 4, -24, skinDark);                                            // under the chin

            // ---- hard hat with a lamp ----
            Box(fig, -4.6, -33.8, 4.4, -30, hat);
            Box(fig, -4.6, -33.8, 4.4, -33.2, hatLight);       // shine on top
            Box(fig, -1.2, -34.2, 0.6, -30, hatDark);          // ridge
            Box(fig, -4.6, -30.6, 6.2, -29.6, hatDark);        // brim
            Box(fig, 3.0, -33.4, 5.0, -31.0, 0x5C5C5C); Box(fig, 3.4, -33.0, 5.0, -31.4, lamp); // lamp
            var glow = new Ellipse { Width = 6 * u, Height = 4 * u, Fill = Glow((0, 0x90FFF6C8), (1, 0x00FFF6C8)), IsHitTestVisible = false };
            Canvas.SetLeft(glow, ox + 2.2 * u); Canvas.SetTop(glow, oy - 34.2 * u);
            fig.Children.Add(glow);

            // ---- front leg ----
            var fl = Limb(0, -12, out frontLeg);
            Box(fl, -2, -12, 2, 0, pants); Box(fl, 1.2, -12, 2, -3, pantsLight); Box(fl, -2, -12, -1.2, -3, pantsDark);
            Box(fl, -2, -7, 2, -6, pantsDark);                                          // knee patch seam
            Box(fl, -2, -3, 2.6, 0, boots); Box(fl, -2, -3, 2.6, -2.5, bootsDark); Box(fl, 0.6, -2.4, 1.4, -1.8, 0xC9A66A); // lace
            Box(fl, -2, -0.6, 2.6, 0, sole);

            // ---- front arm, holding the pickaxe ----
            var fa = Limb(0, -22, out frontArm);
            AddPickaxe(fa, u, ox, oy);
            Box(fa, -2, -24, 2, -17, shirt); Box(fa, 1.2, -24, 2, -17, shirtLight); Box(fa, -2, -17.6, 2, -17, shirtDark); // sleeve and cuff
            Box(fa, -2, -17, 2, -12, skin); Box(fa, 1.2, -17, 2, -12, skinLight); Box(fa, -2, -12.8, 2, -12, skinDark);     // forearm and hand

            flip = new ScaleTransform(1, 1, ox, 0);
            fig.RenderTransform = flip;
            return fig;
        }

        /// <summary>
        /// A 16×16 pixel-art pickaxe (MonitorDeck's own drawing): a shaded wooden handle running diagonally up to the
        /// right, a curved iron head across its top, and a dark outline around everything.
        /// </summary>
        public static readonly string[] PickaxeMaterials = { "Wood", "Stone", "Iron", "Gold", "Diamond" };

        // The pickaxe the miner carries (set from settings): material, size in percent, and an optional picture of the user's.
        static string _pickMaterial = "Iron", _pickPicture = "";
        static double _pickSize = 1, _pickAngle, _pickX, _pickY;

        public void SetPickaxe(WindowLookSettings s) => UsePickaxe(s);

        static void UsePickaxe(WindowLookSettings s)
        {
            if (s == null) return;
            _pickMaterial = PickaxeMaterials.Contains(s.PickaxeMaterial) ? s.PickaxeMaterial : "Iron";
            _pickSize = Math.Clamp(s.PickaxeSize / 100.0, 0.4, 1.6);
            _pickPicture = s.PickaxePicture ?? "";
            _pickAngle = Math.Clamp(s.PickaxeAngle, -180, 180);
            _pickX = Math.Clamp(s.PickaxeX, -12, 12);
            _pickY = Math.Clamp(s.PickaxeY, -12, 12);
        }

        /// <summary>
        /// A still picture of the miner holding the pickaxe as set in <paramref name="s"/> (for the settings page), its
        /// arm held forward so the tool is easy to see.
        /// </summary>
        public static FrameworkElement MinerPreview(WindowLookSettings s, double u)
        {
            UsePickaxe(s);
            var fig = BuildMiner(u, out var frontArm, out _, out _, out _, out _, LoadSkin(s?.MinerSkin));
            frontArm.Angle = -35;
            fig.Visibility = Visibility.Visible;
            return fig;
        }

        /// <summary>
        /// Puts the pickaxe in the hand of an arm (arm hanging down, hand at (0, -12) in miner pixels), pointing forward
        /// and up. A picture of the user's is drawn the same way: handle at the bottom left, head at the top right.
        /// </summary>
        static void AddPickaxe(Canvas arm, double u, double ox, double oy)
        {
            BitmapSource sprite = LoadToolPicture(_pickPicture) ?? PickaxeSprite(_pickMaterial);
            double size = 16 * 0.62 * u * _pickSize, grip = size / 16;
            var pick = new Image { Source = sprite, Stretch = Stretch.Fill, Width = size, Height = size };
            RenderOptions.SetBitmapScalingMode(pick, BitmapScalingMode.NearestNeighbor);
            // The grip pixel goes in the hand, moved by the user's left/right and up/down (miner pixels), and the tool
            // turns around that grip by the user's angle.
            Canvas.SetLeft(pick, ox - 3.5 * grip + _pickX * u); Canvas.SetTop(pick, oy - 12.4 * u - 12.5 * grip + _pickY * u);
            pick.RenderTransform = new RotateTransform(_pickAngle, 3.5 * grip, 12.5 * grip);
            arm.Children.Add(pick);
        }

        static string _toolPath; static DateTime _toolTime; static BitmapSource _tool;

        static BitmapSource LoadToolPicture(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return null;
            try
            {
                var time = System.IO.File.GetLastWriteTimeUtc(path);
                if (path == _toolPath && time == _toolTime) return _tool;
                _tool = ReadToolPicture(path, out _);
                _toolPath = path; _toolTime = time;
                return _tool;
            }
            catch (Exception ex) { Log.Error(ex, "Pickaxe picture"); return null; }
        }

        /// <summary>Checks a picture can be used as the tool (square-ish, not huge); <paramref name="problem"/> says why not.</summary>
        public static bool IsToolPicture(string path, out string problem)
        {
            try { return ReadToolPicture(path, out problem) != null; }
            catch (Exception ex) { problem = ex.Message; return false; }
        }

        static BitmapSource ReadToolPicture(string path, out string problem)
        {
            problem = null;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            int w = img.PixelWidth, h = img.PixelHeight;
            if (w > 512 || h > 512 || Math.Abs(w - h) > Math.Max(w, h) / 4)
            {
                problem = $"That picture is {w}×{h}. Use a square picture up to 512×512 (like a 16×16 pixel-art tool), with the handle at the bottom left.";
                return null;
            }
            return img;
        }

        static readonly Dictionary<string, BitmapSource> _sprites = new Dictionary<string, BitmapSource>();

        static BitmapSource PickaxeSprite(string material)
        {
            lock (_sprites)
            {
                if (!_sprites.TryGetValue(material, out var s)) _sprites[material] = s = DrawPickaxe(material);
                return s;
            }
        }

        static BitmapSource DrawPickaxe(string material)
        {
            // The head's colours: highlight, main, shadow.
            var (hi, mid, lo) = material switch
            {
                "Wood" => (0xFFC99A5Au, 0xFF9C6B32u, 0xFF6B4520u),
                "Stone" => (0xFFAFAFAFu, 0xFF838383u, 0xFF5A5A5Au),
                "Gold" => (0xFFFFF4A0u, 0xFFF2C832u, 0xFFB8860Bu),
                "Diamond" => (0xFFD8FFFAu, 0xFF4FE3D6u, 0xFF1E9C94u),
                _ => (0xFFE4EBF0u, 0xFFB3BDC6u, 0xFF7D868Eu),
            };
            const int N = 16;
            var px = new uint[N * N];
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    // Head: an arc around a point behind it on the handle, thick 2 pixels, tips curving back.
                    double dx = x + 0.5 - 5, dy = y + 0.5 - 10.5, d = Math.Sqrt(dx * dx + dy * dy);
                    double ang = Math.Atan2(dy, dx) * 180 / Math.PI;
                    if (d >= 8.9 && d <= 11.1 && ang >= -108 && ang <= 18)
                        px[y * N + x] = d > 10.3 ? hi : d < 9.6 ? lo : mid;
                    // Handle: two pixels wide from bottom left up to the head.
                    else if (x + y >= 14 && x + y <= 15 && x >= 1 && x <= 10)
                        px[y * N + x] = x + y == 14 ? ((x % 3 == 0) ? 0xFF9A6634u : 0xFFB07A3Fu) : ((x % 3 == 1) ? 0xFF4A2E14u : 0xFF6E4520u); // wood with grain
                }
            // Where the handle meets the head: a dark binding.
            px[4 * N + 10] = 0xFF4A4038; px[5 * N + 10] = 0xFF4A4038;
            // Dark outline around the whole shape.
            var outPx = (uint[])px.Clone();
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    if (px[y * N + x] != 0) continue;
                    bool edge = false;
                    for (int oy2 = -1; oy2 <= 1 && !edge; oy2++)
                        for (int ox2 = -1; ox2 <= 1; ox2++)
                        {
                            if ((ox2 != 0 && oy2 != 0)) continue; // only side neighbours: a clean pixel outline
                            int nx = x + ox2, ny = y + oy2;
                            if (nx >= 0 && ny >= 0 && nx < N && ny < N && px[ny * N + nx] != 0) { edge = true; break; }
                        }
                    if (edge) outPx[y * N + x] = 0xFF221C18;
                }
            var bmp = BitmapSource.Create(N, N, 96, 96, PixelFormats.Bgra32, null, outPx, N * 4);
            bmp.Freeze();
            return bmp;
        }
    }
}
