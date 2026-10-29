using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// More playful close effects: the window inflates into a balloon and pops, breaks into butterflies, launches as a
    /// firework, dissolves like ink in water, unzips down the middle, or folds into a paper plane and flies off.
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        // ---------------- shared helpers ----------------

        /// <summary>Puts grid point (i, j) of an n×n picture grid (TiltMesh) at a screen point.</summary>
        void SetGrid(PieceMesh m, int n, int i, int j, double x, double y)
        {
            var o = _overlay.Origin;
            m.Points[j * (n + 1) + i] = new Point3D(x - o.X, -(y - o.Y), 0);
        }

        /// <summary>A few bright colors taken from the window's picture (so the pieces look made of it), topped up with vivid ones.</summary>
        static Color[] Palette(BitmapSource picture, int count)
        {
            var list = new List<Color>();
            try
            {
                var src = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
                int W = src.PixelWidth, H = src.PixelHeight;
                var px = new byte[4];
                for (int tries = 0; tries < count * 6 && list.Count < (count + 1) / 2; tries++) // half from the window, half bright
                {
                    src.CopyPixels(new Int32Rect(Random.Shared.Next(W), Random.Shared.Next(H), 1, 1), px, 4, 0);
                    double r = px[2], g = px[1], b = px[0], max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                    if (max < 30 || (max - min) / max < 0.3) continue; // too dark or too grey to sparkle
                    double k = 255 / max;
                    list.Add(Color.FromRgb((byte)(r * k), (byte)(g * k), (byte)(b * k)));
                }
            }
            catch { }
            Color[] vivid = { Color.FromRgb(255, 80, 110), Color.FromRgb(255, 200, 60), Color.FromRgb(90, 220, 255), Color.FromRgb(140, 255, 120), Color.FromRgb(200, 120, 255), Color.FromRgb(255, 140, 50) };
            for (int i = 0; list.Count < count; i++) list.Add(vivid[i % vivid.Length]);
            return list.ToArray();
        }

        static uint Argb(byte a, Color c) => (uint)a << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;

        static ScaleTransform ScaleOf(FrameworkElement e) => (ScaleTransform)((TransformGroup)e.RenderTransform).Children[0];

        // ---------------- Balloon pop: the window puffs up into a round balloon, wobbles, rises and pops into confetti ----------------

        Action<double, double> Balloon(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            const int n = 16;
            var mesh = TiltMesh(a, p.Picture, n, Color.FromRgb(255, 120, 170));
            double Ry = Math.Clamp(Math.Max(w, h) * 0.42, 90, 420), Rx = Ry * 0.84;
            const double pop = 0.62;
            var latex = Color.FromRgb(240, 70, 120);
            var stringEl = Add(a, new Rectangle { Width = 2, Height = Ry * 0.9, Fill = new LinearGradientBrush(Color.FromArgb(220, 230, 230, 240), Color.FromArgb(0, 230, 230, 240), 90), RenderTransformOrigin = new Point(0.5, 0), IsHitTestVisible = false });
            stringEl.RenderTransform = new RotateTransform();
            var knotGeo = Geometry.Parse("M 0,0 L 14,0 L 7,-12 Z"); knotGeo.Freeze();
            var knot = Add(a, Centered(new Path { Data = knotGeo, Fill = new SolidColorBrush(latex), Width = 14, Height = 12, Stretch = Stretch.Fill }));
            var shine = Add(a, Blob(Rx * 0.55, Glow((0, 0xB0FFFFFF), (1, 0x00FFFFFF))));
            var ring = Add(a, Centered(new Ellipse { Width = Ry * 2, Height = Ry * 2, Stroke = Brushes.White, StrokeThickness = 6 }));
            var popText = Add(a, OutlinedText("POP!", Math.Clamp(Ry * 0.45, 46, 150), new LinearGradientBrush(Color.FromRgb(255, 255, 255), Color.FromRgb(255, 210, 90), 90), Color.FromRgb(120, 20, 60)));
            var colors = Palette(p.Picture, 8);
            var shards = Enumerable.Range(0, 60).Select(i =>
            {
                double ang = Rnd(0, Math.PI * 2), d = Math.Sqrt(Rnd(0, 1));
                var c = colors[i % colors.Length];
                return (E: Add(a, Centered(new Rectangle { Width = Rnd(12, 26), Height = Rnd(7, 15), Fill = new SolidColorBrush(c), RadiusX = 2, RadiusY = 2 })),
                        X: Math.Cos(ang) * Rx * d, Y: Math.Sin(ang) * Ry * d, Vx: Math.Cos(ang) * Rnd(300, 1000), Vy: Math.Sin(ang) * Rnd(300, 1000) - 200,
                        Spin: Rnd(-12, 12), Flip: Rnd(8, 20));
            }).ToList();
            Point balloonC = new Point(cx, cy);
            double knotY = cy + h / 2;

            return (t, sec) =>
            {
                double dur = a.Duration / 1000;
                if (t < pop)
                {
                    double k = Phase(t, 0, pop), m = EaseInOut(Phase(t, 0, 0.45));
                    double puff = 1 + 0.06 * EaseIn(Phase(t, 0.35, pop)) + 0.025 * Math.Sin(sec * 22) * m; // strains just before it pops
                    double rise = -EaseIn(k) * Math.Min(120, h * 0.15);
                    double sway = Math.Sin(sec * 3.2) * 0.07 * m;
                    balloonC = new Point(cx, cy + rise);
                    double cs = Math.Cos(sway), sn = Math.Sin(sway);
                    for (int j = 0; j <= n; j++)
                        for (int i = 0; i <= n; i++)
                        {
                            double dx = i / (double)n * 2 - 1, dy = j / (double)n * 2 - 1;
                            // A square grid stretched onto a round disc, then an egg shape (wider at the top).
                            double ex = dx * Math.Sqrt(1 - dy * dy / 2) * Rx * puff * (1 - 0.12 * dy), ey = dy * Math.Sqrt(1 - dx * dx / 2) * Ry * puff;
                            double x = dx * w / 2 + (ex - dx * w / 2) * m, y = dy * h / 2 + (ey - dy * h / 2) * m;
                            y += rise;
                            // Sway around the knot at the bottom.
                            double ky = Ry * m + h / 2 * (1 - m);
                            double rx = x * cs - (y - ky - rise) * sn, ry = x * sn + (y - ky - rise) * cs + ky + rise;
                            SetGrid(mesh, n, i, j, cx + rx, cy + ry);
                        }
                    mesh.Commit(1, 0.28 * m);
                    double kx = cx, kyy = cy + rise + (Ry * puff * m + h / 2 * (1 - m));
                    knotY = kyy;
                    At(knot, kx, kyy + 4, 1, m);
                    Canvas.SetLeft(stringEl, kx - 1 - _overlay.Origin.X); Canvas.SetTop(stringEl, kyy + 8 - _overlay.Origin.Y);
                    ((RotateTransform)stringEl.RenderTransform).Angle = Math.Sin(sec * 4) * 6;
                    stringEl.Opacity = m;
                    At(shine, cx - Rx * 0.38 * m, cy + rise - Ry * 0.45 * m, 1, 0.8 * m);
                    ring.Visibility = popText.Visibility = Visibility.Hidden;
                    foreach (var s in shards) s.E.Visibility = Visibility.Hidden;
                    return;
                }
                // Pop!
                mesh.Commit(0, 0);
                knot.Visibility = shine.Visibility = Visibility.Hidden;
                double age = (t - pop) * dur;
                double after = Phase(t, pop, 1);
                At(ring, balloonC.X, balloonC.Y, 0.6 + 0.7 * EaseOut(Phase(t, pop, pop + 0.12)), 1 - Phase(t, pop, pop + 0.12));
                At(popText, balloonC.X, balloonC.Y, 0.4 + 0.8 * EaseOutBack(Phase(t, pop, pop + 0.08)), 1 - Phase(t, 0.82, 1), -8);
                foreach (var s in shards)
                {
                    double drag = (1 - Math.Exp(-age * 3)) / 3;
                    At(s.E, balloonC.X + s.X + s.Vx * drag, balloonC.Y + s.Y + s.Vy * drag + 500 * age * age, 1, 1 - Phase(t, 0.8, 1), s.Spin * age * 57);
                    ScaleOf(s.E).ScaleX = Math.Cos(age * s.Flip);
                }
                // The string drops.
                Canvas.SetTop(stringEl, knotY + 8 + 900 * age * age - _overlay.Origin.Y);
                stringEl.Opacity = 1 - after;
            };
        }

        // ---------------- Butterflies: the window breaks into tiles that become butterflies and flutter away ----------------

        Action<double, double> Butterflies(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            var mon = MonitorOf(r);
            int cols = Math.Clamp((int)Math.Round(w / 110), 3, 9), rows = Math.Clamp((int)Math.Round(h / 110), 2, 7);
            double cw = w / cols, ch = h / rows;
            int n = cols * rows;
            // Each tile is two wings (its left and right half), each a 4-corner shape.
            var uv = new Point[n * 8];
            var idx = new int[n * 12];
            for (int q = 0; q < n; q++)
            {
                double u0 = (q % cols) / (double)cols, u1 = (q % cols + 1) / (double)cols, um = (u0 + u1) / 2, v0 = (q / cols) / (double)rows, v1 = (q / cols + 1) / (double)rows;
                Point[] wings = { new Point(um, v0), new Point(u0, v0), new Point(u0, v1), new Point(um, v1), new Point(um, v0), new Point(u1, v0), new Point(u1, v1), new Point(um, v1) };
                for (int k = 0; k < 8; k++) uv[q * 8 + k] = wings[k];
                for (int wg = 0; wg < 2; wg++)
                {
                    int b = q * 8 + wg * 4, at = q * 12 + wg * 6;
                    idx[at] = b; idx[at + 1] = b + 1; idx[at + 2] = b + 2; idx[at + 3] = b; idx[at + 4] = b + 2; idx[at + 5] = b + 3;
                }
            }
            var mesh = AddMesh(a, p.Picture, uv, idx, Colors.White);
            var bodyFill = new LinearGradientBrush(Color.FromRgb(70, 50, 40), Color.FromRgb(20, 14, 10), 0); bodyFill.Freeze();
            var bugs = Enumerable.Range(0, n).Select(q =>
            {
                double ang = Rnd(-150, -30) * Math.PI / 180;
                return (Body: Add(a, Centered(new Rectangle { Width = Math.Max(3, cw * 0.06), Height = ch * 0.55, RadiusX = 3, RadiusY = 3, Fill = bodyFill })),
                        Hx: r.Left + (q % cols + 0.5) * cw, Hy: r.Top + (q / cols + 0.5) * ch,
                        Start: 0.06 + Rnd(0, 0.28), Vx: Math.Cos(ang) * Rnd(220, 480), Vy: Math.Sin(ang) * Rnd(220, 480),
                        Wig: Rnd(20, 60), WigF: Rnd(3, 7), Flap: Rnd(14, 22), Ph: Rnd(0, 6), Size: Rnd(0.35, 0.6));
            }).ToList();

            return (t, sec) =>
            {
                double dur = a.Duration / 1000;
                var o = _overlay.Origin;
                for (int q = 0; q < n; q++)
                {
                    var bug = bugs[q];
                    double mm = Phase(t, bug.Start - 0.05, bug.Start + 0.08); // tile → butterfly
                    double age = Math.Max(0, (t - bug.Start) * dur);
                    double s = 1 + (bug.Size - 1) * mm;
                    double bx = bug.Hx + bug.Vx * age + Math.Sin(age * bug.WigF + bug.Ph) * bug.Wig * mm;
                    double by = bug.Hy + bug.Vy * age + Math.Cos(age * bug.WigF * 1.3 + bug.Ph) * bug.Wig * 0.5 * mm;
                    double fold = 1 - mm + mm * (0.2 + 0.8 * Math.Abs(Math.Cos(sec * bug.Flap + bug.Ph)));
                    double tilt = Math.Sin(age * bug.WigF + bug.Ph) * 0.25 * mm, cs = Math.Cos(tilt), sn = Math.Sin(tilt);
                    double hw = cw / 2 * s, hh = ch / 2 * s;
                    for (int wg = 0; wg < 2; wg++)
                    {
                        double side = wg == 0 ? -1 : 1;
                        // Corners: body top, tip top, tip bottom, body bottom — morphing from a tile half to a wing.
                        (double X, double Y)[] tile = { (0, -hh), (side * hw, -hh), (side * hw, hh), (0, hh) };
                        (double X, double Y)[] wing = { (0, -hh * 0.35), (side * hw * 1.1 * fold, -hh * 1.05), (side * hw * 0.75 * fold, hh * 0.85), (0, hh * 0.4) };
                        for (int k = 0; k < 4; k++)
                        {
                            double lx = tile[k].X + (wing[k].X - tile[k].X) * mm, ly = tile[k].Y + (wing[k].Y - tile[k].Y) * mm;
                            mesh.Points[q * 8 + wg * 4 + k] = new Point3D(bx + lx * cs - ly * sn - o.X, -(by + lx * sn + ly * cs - o.Y), 0);
                        }
                    }
                    At(bug.Body, bx, by, s, mm * (1 - Phase(t, 0.85, 1)), tilt * 57.3);
                }
                mesh.Commit(1 - Phase(t, 0.85, 1), 0);
            };
        }

        // ---------------- Fireworks: the window shrinks to a spark, shoots up and bursts in its own colors ----------------

        Action<double, double> Fireworks(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            var mon = MonitorOf(r);
            const int n = 4;
            var mesh = TiltMesh(a, p.Picture, n, Color.FromRgb(255, 220, 150));
            double burstY = Math.Max(mon.Top + 160, cy - Math.Min(420, h * 0.75));
            double burstX = cx + Rnd(-0.1, 0.1) * w;
            var sparkFill = Glow((0, 0xFFFFFFFF), (0.35, 0xFFFFF0B0), (1, 0x00FF9020));
            var rocket = Add(a, Blob(22, sparkFill));
            var trail = Enumerable.Range(0, 12).Select(_ => Add(a, Blob(10, sparkFill))).ToArray();
            var flash = Add(a, Blob(Math.Max(w, h) * 0.9, Glow((0, 0xC0FFFFFF), (0.4, 0x50FFE0A0), (1, 0x00FFA040))));
            var colors = Palette(p.Picture, 8);
            var fills = colors.Select(c => Glow((0, 0xFFFFFFFF), (0.35, Argb(255, c)), (1, Argb(0, c)))).ToArray();
            double S = Math.Clamp(Math.Max(w, h) * 0.85, 380, 820);
            var stars = Enumerable.Range(0, 160).Select(i =>
            {
                double ang = Rnd(0, Math.PI * 2), sp = S * Math.Sqrt(Rnd(0.15, 1)); // a filled ball, not a ring
                return (E: Add(a, Blob(Rnd(12, 22), fills[i % fills.Length])), Vx: Math.Cos(ang) * sp, Vy: Math.Sin(ang) * sp, Ph: Rnd(0, 6));
            }).ToList();
            var crackles = Enumerable.Range(0, 3).Select(_ => (X: burstX + Rnd(-0.6, 0.6) * S, Y: burstY + Rnd(-0.4, 0.5) * S, At: Rnd(0.64, 0.74),
                Bits: Enumerable.Range(0, 14).Select(k => (E: Add(a, Blob(Rnd(4, 7), sparkFill)), Ang: k * Math.PI * 2 / 14 + Rnd(-0.2, 0.2), Sp: Rnd(60, 140))).ToList())).ToList();
            const double launch = 0.16, boom = 0.42;

            return (t, sec) =>
            {
                double dur = a.Duration / 1000;
                double shrink = EaseIn(Phase(t, 0, launch + 0.02));
                double sc = 1 - 0.97 * shrink;
                Project(mesh, n, r, 0, 0, shrink * 2, 0, 0, 0, 0, sc, sc);
                mesh.Commit(t < launch + 0.02 ? 1 : 0, shrink);

                // The rocket climbs with a little wobble and a trail.
                Point Rocket(double tt)
                {
                    double k = EaseOut(Phase(tt, launch, boom));
                    return new Point(cx + (burstX - cx) * k + Math.Sin(k * 18) * 4 * (1 - k), cy + (burstY - cy) * k);
                }
                bool flying = t >= launch && t < boom;
                var rp = Rocket(t);
                At(rocket, rp.X, rp.Y, 1 + 0.2 * Math.Sin(sec * 50), flying ? 1 : 0);
                for (int k = 0; k < trail.Length; k++)
                {
                    double tt = t - (k + 1) * 0.012;
                    var tp = Rocket(tt);
                    At(trail[k], tp.X + Rnd(-1.5, 1.5), tp.Y, 1 - k * 0.07, flying && tt > launch ? 0.75 - k * 0.06 : 0);
                }
                double fb = Phase(t, boom, boom + 0.08);
                At(flash, burstX, burstY, 0.3 + 0.8 * EaseOut(fb), t < boom ? 0 : 1 - fb);
                double age = Math.Max(0, (t - boom) * dur);
                double life = Phase(t, boom, 1);
                foreach (var st in stars)
                {
                    double drag = (1 - Math.Exp(-age * 2.6)) / 2.6;
                    double tw = life > 0.55 ? 0.55 + 0.45 * Math.Sin(age * 40 + st.Ph) : 1;
                    At(st.E, burstX + st.Vx * drag, burstY + st.Vy * drag + 120 * age * age, 1 - 0.5 * life, t < boom ? 0 : (1 - EaseIn(life)) * tw);
                }
                foreach (var c in crackles)
                {
                    double ca = Math.Max(0, (t - c.At) * dur), cl = Phase(t, c.At, c.At + 0.12);
                    foreach (var b in c.Bits)
                        At(b.E, c.X + Math.Cos(b.Ang) * b.Sp * ca, c.Y + Math.Sin(b.Ang) * b.Sp * ca, 1, t < c.At ? 0 : 1 - cl);
                }
            };
        }

        // ---------------- Ink in water: the window swirls and spreads like a drop of ink, thinning away ----------------

        Action<double, double> InkInWater(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            int gw = 256, gh = Math.Max(16, (int)Math.Round(256 * h / w));
            var noise = new ValueNoise(gw, gh, Random.Shared.Next(), octaves: 4, baseCell: 40);
            var fx = new FxShader(Shader("Ink in water"), noise.ToBrush()) { P1 = w / h };
            var el = Add(a, Centered(new Rectangle { Width = w, Height = h, Fill = new ImageBrush(p.Picture) { Stretch = Stretch.Fill }, Effect = fx }));
            return (t, sec) =>
            {
                fx.P0 = t;
                At(el, cx, cy + h * 0.05 * EaseIn(t), 1 + 0.1 * EaseOut(t), 1);
            };
        }

        // ---------------- Unzip: a zipper pull runs down the middle and the two halves peel open and fall away ----------------

        Action<double, double> Unzip(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0;
            const int nx = 8, ny = 24;
            PieceMesh Half(double u0, double u1)
            {
                var uv = new Point[(nx + 1) * (ny + 1)];
                var idx = new List<int>(nx * ny * 6);
                for (int j = 0; j <= ny; j++)
                    for (int i = 0; i <= nx; i++)
                    {
                        uv[j * (nx + 1) + i] = new Point(u0 + (u1 - u0) * i / nx, (double)j / ny);
                        if (i < nx && j < ny) { int b = j * (nx + 1) + i; idx.AddRange(new[] { b, b + nx + 1, b + 1, b + 1, b + nx + 1, b + nx + 2 }); }
                    }
                return AddMesh(a, p.Picture, uv, idx.ToArray(), Colors.Black);
            }
            var left = Half(0, 0.5);
            var right = Half(0.5, 1);
            double tw = Math.Clamp(w * 0.018, 8, 16);
            // Zipper teeth: little alternating metal blocks, tiled down the closed part.
            var teethDraw = new DrawingGroup();
            var metal = new LinearGradientBrush(Color.FromRgb(235, 238, 245), Color.FromRgb(140, 146, 160), 0); metal.Freeze();
            teethDraw.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, tw, tw))));
            teethDraw.Children.Add(new GeometryDrawing(metal, null, new RectangleGeometry(new Rect(0, 0, tw * 0.62, tw * 0.45), 1, 1)));
            teethDraw.Children.Add(new GeometryDrawing(metal, null, new RectangleGeometry(new Rect(tw * 0.38, tw * 0.5, tw * 0.62, tw * 0.45), 1, 1)));
            var teethBrush = new DrawingBrush(teethDraw) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, tw, tw), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
            var teeth = Add(a, new Rectangle { Width = tw, Height = h, Fill = teethBrush, IsHitTestVisible = false });
            var pull = new Canvas { Width = tw * 2.2, Height = tw * 3.6 };
            var slider = new Rectangle { Width = tw * 2.2, Height = tw * 1.4, RadiusX = tw * 0.4, RadiusY = tw * 0.4, Fill = metal, Stroke = new SolidColorBrush(Color.FromRgb(90, 96, 110)), StrokeThickness = 1.2 };
            var tab = new Rectangle { Width = tw * 1.3, Height = tw * 2.3, RadiusX = tw * 0.5, RadiusY = tw * 0.5, Fill = metal, Stroke = new SolidColorBrush(Color.FromRgb(90, 96, 110)), StrokeThickness = 1.2 };
            var hole = new Rectangle { Width = tw * 0.55, Height = tw * 0.9, RadiusX = tw * 0.25, RadiusY = tw * 0.25, Fill = new SolidColorBrush(Color.FromRgb(60, 64, 76)) };
            Canvas.SetLeft(tab, tw * 0.45); Canvas.SetTop(tab, tw * 1.2);
            Canvas.SetLeft(hole, tw * 0.82); Canvas.SetTop(hole, tw * 2.3);
            pull.Children.Add(tab); pull.Children.Add(hole); pull.Children.Add(slider);
            var pullEl = Add(a, Centered(pull));

            return (t, sec) =>
            {
                var o = _overlay.Origin;
                double zip = EaseInOut(Phase(t, 0.06, 0.58));
                double pullY = r.Top + h * zip;
                double fall = EaseIn(Phase(t, 0.55, 1));
                for (int half = 0; half < 2; half++)
                {
                    var m = half == 0 ? left : right;
                    double side = half == 0 ? -1 : 1;
                    double hx0 = half == 0 ? r.Left : cx; // left edge of this half
                    double pivotX = half == 0 ? r.Left : r.Right, pivotY = r.Bottom;
                    double ang = side * fall * 1.1, cs = Math.Cos(ang), sn = Math.Sin(ang);
                    for (int j = 0; j <= ny; j++)
                        for (int i = 0; i <= nx; i++)
                        {
                            double x = hx0 + (w / 2) * i / nx, y = r.Top + h * j / (double)ny;
                            double fromSeam = half == 0 ? 1 - (double)i / nx : (double)i / nx; // 0 at the zipper, 1 at the outer edge
                            double open = Math.Max(0, pullY - y) / h; // how far the zipper has opened above this row
                            double peel = Math.Pow(1 - fromSeam, 1.6) * open * w * 0.32 + open * w * 0.05;
                            x += side * peel;
                            y += Math.Pow(1 - fromSeam, 2) * open * h * 0.04;
                            // Then each half swings out around its outer bottom corner and drops.
                            double dx = x - pivotX, dy = y - pivotY;
                            double fx = pivotX + dx * cs - dy * sn + side * fall * w * 0.25, fy = pivotY + dx * sn + dy * cs + fall * h * 0.5;
                            m.Points[j * (nx + 1) + i] = new Point3D(fx - o.X, -(fy - o.Y), 0);
                        }
                    m.Commit(1 - Phase(t, 0.82, 1), 0);
                }
                Canvas.SetLeft(teeth, cx - tw / 2 - o.X);
                Canvas.SetTop(teeth, pullY - o.Y);
                teeth.Height = Math.Max(0, r.Bottom - pullY);
                teeth.Opacity = 1 - Phase(t, 0.55, 0.65);
                At(pullEl, cx, pullY + tw * 1.1 + fall * h * 0.6, 1, Phase(t, 0, 0.06) * (1 - Phase(t, 0.6, 0.75)), Math.Sin(sec * 9) * 6 * (1 - zip));
            };
        }

        // ---------------- Paper plane: the window folds in half, creases into a paper plane and swoops away ----------------

        Action<double, double> PaperPlane(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            var mon = MonitorOf(r);
            const int n = 12;
            var mesh = TiltMesh(a, p.Picture, n, Colors.White);
            double L = Math.Clamp(Math.Min(w, h) * 0.55, 120, 280), span = L * 0.95;
            double dir = Random.Shared.Next(2) == 0 ? -1 : 1;
            var start = new Point(r.Left + w / 4.0 + (dir > 0 ? w / 4.0 : 0), cy);
            var exit = new Point(dir > 0 ? mon.Right + L * 1.5 : mon.Left - L * 1.5, mon.Top - L);
            var c1 = new Point(start.X + dir * 220, start.Y + 120);
            var c2 = new Point(exit.X - dir * 420, exit.Y + 380);
            Point Path(double k)
            {
                double q = 1 - k;
                return new Point(q * q * q * start.X + 3 * q * q * k * c1.X + 3 * q * k * k * c2.X + k * k * k * exit.X,
                                 q * q * q * start.Y + 3 * q * q * k * c1.Y + 3 * q * k * k * c2.Y + k * k * k * exit.Y);
            }
            double Heading(double k) { var p0 = Path(Math.Max(0, k - 0.01)); var p1 = Path(Math.Min(1, k + 0.01)); return Math.Atan2(p1.Y - p0.Y, p1.X - p0.X); }
            var dotFill = new SolidColorBrush(Color.FromArgb(170, 235, 240, 250)); dotFill.Freeze();
            var trail = Enumerable.Range(0, 16).Select(_ => Add(a, Blob(5, dotFill))).ToArray();
            const double foldEnd = 0.28, creaseEnd = 0.5;
            double F = Math.Max(w, h) * 1.8;

            return (t, sec) =>
            {
                double fold = Math.PI * EaseInOut(Phase(t, 0.02, foldEnd));
                double crease = EaseInOut(Phase(t, foldEnd, creaseEnd));
                double fly = Phase(t, creaseEnd - 0.02, 1);
                double k = EaseIn(fly) * 0.85 + fly * 0.15;
                var at = Path(k);
                double head = Heading(Math.Max(0.02, k));
                // Before flying it points the way it will go.
                double h0 = Heading(0.02);
                double heading = fly > 0 ? head : h0;
                var center = new Point(start.X + (at.X - start.X), start.Y + (at.Y - start.Y));
                double roll = 1 - 0.25 * Math.Sin(sec * 7) * fly;
                double ch = Math.Cos(heading), sh = Math.Sin(heading);
                for (int j = 0; j <= n; j++)
                    for (int i = 0; i <= n; i++)
                    {
                        double u = (double)i / n, v = (double)j / n;
                        double x = r.Left + u * w, y = r.Top + v * h;
                        // 1. Fold the right half over onto the left (it swings toward you as it turns).
                        if (u > 0.5)
                        {
                            double dx = x - cx, z = dx * Math.Sin(fold);
                            double kk = F / Math.Max(1, F - z);
                            x = cx + dx * Math.Cos(fold);
                            y = cy + (y - cy) * kk;
                        }
                        if (dir > 0) x += w / 2.0 * EaseInOut(Phase(t, 0.1, foldEnd)); // fold toward the side it flies to
                        // 2. Crease into a dart: the fold line becomes the keel, the outer edges the wing tips, the top the nose.
                        double uf = u < 0.5 ? u * 2 : (1 - u) * 2; // 0 = outer edge, 1 = the fold
                        double lx = (0.5 - v) * L;
                        double ly = (1 - uf) * v * span / 2 * (u < 0.5 ? -1 : 0.55) * roll;
                        double px = center.X + lx * ch - ly * sh, py = center.Y + lx * sh + ly * ch;
                        SetGrid(mesh, n, i, j, x + (px - x) * crease, y + (py - y) * crease);
                    }
                mesh.Commit(1 - Phase(t, 0.95, 1), 0.15 * crease);
                for (int d = 0; d < trail.Length; d++)
                {
                    double kd = k - (d + 1) * 0.02;
                    var tp = Path(Math.Max(0, kd));
                    At(trail[d], tp.X, tp.Y, 1, fly > 0.05 && kd > 0 && d % 2 == 0 ? 0.8 - d * 0.04 : 0);
                }
            };
        }

        const string InkHlsl = @"
sampler2D input : register(s0);
sampler2D noise : register(s1);
float progress : register(c0);
float aspect : register(c1);
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float t = progress;
    float k = t * t;
    float2 p = uv;
    float a1 = tex2D(noise, frac(p * 0.8 + float2(0.13, t * 0.18))).r - 0.5;
    float a2 = tex2D(noise, frac(p * 0.8 + float2(0.61 + t * 0.15, 0.29))).r - 0.5;
    p += float2(a1, a2) * 0.6 * k;
    float b1 = tex2D(noise, frac(p * 2.1 + float2(t * 0.3, 0.71))).r - 0.5;
    float b2 = tex2D(noise, frac(p * 2.1 + float2(0.37, t * 0.3))).r - 0.5;
    p += float2(b1, b2) * 0.2 * k;
    p.y -= 0.1 * k;
    float4 c = tex2D(input, saturate(p));
    float inside = step(0, p.x) * step(p.x, 1) * step(0, p.y) * step(p.y, 1);
    float n = tex2D(noise, frac(uv * 1.3 + float2(a1, a2) * 0.6)).r;
    float edge = min(min(uv.x, 1 - uv.x), min(uv.y, 1 - uv.y));
    float alive = smoothstep(t * 1.3 - 0.22, t * 1.3, n * 0.7 + edge * 1.1 + 0.05);
    float3 col = c.rgb / max(c.a, 0.001);
    float g = dot(col, float3(0.3, 0.59, 0.11));
    col = lerp(col, saturate(lerp(float3(g, g, g), col, 1.7)) * 0.82, smoothstep(0.1, 0.6, t));
    float alpha = c.a * inside * alive * (1 - smoothstep(0.85, 1.0, t));
    return float4(col * alpha, alpha);
}";
    }
}
