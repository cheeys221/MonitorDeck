using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// Video-game styled close effects: block breaking (Minecraft-style), an arcade Game Over, collecting a coin, a
    /// fighting-game K.O., a puzzle-game line clear and a sci-fi teleport. All drawn from scratch (no game art).
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        // ---------------- Game Over: pixelates, goes grey and dark, GAME OVER blinks in pixel letters ----------------

        Action<double, double> GameOver(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            var fx = new FxShader(Shader("Game Over"), null) { P1 = w, P2 = h };
            var el = Add(a, new Rectangle { Width = w, Height = h, Fill = new ImageBrush(p.Picture) { Stretch = Stretch.Fill }, Effect = fx, IsHitTestVisible = false });
            var text = Add(a, PixelText("GAME OVER", Color.FromRgb(255, 48, 48), Color.FromRgb(90, 0, 0), Math.Min(w * 0.7, 900)));
            double cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            return (t, sec) =>
            {
                fx.P0 = t;
                Canvas.SetLeft(el, r.Left - _overlay.Origin.X);
                Canvas.SetTop(el, r.Top - _overlay.Origin.Y);
                double on = t < 0.42 ? 0 : Phase(t, 0.42, 0.48);
                if (t > 0.55 && t < 0.76 && ((int)((t - 0.55) / 0.05)) % 2 == 1) on = 0; // blink
                At(text, cx, cy, 1 + 0.1 * (1 - Phase(t, 0.42, 0.5)), on * (1 - Phase(t, 0.86, 1)));
            };
        }

        /// <summary>Text drawn as chunky pixels (rendered tiny with hard edges, then blown up without smoothing).</summary>
        static Image PixelText(string text, Color color, Color shadow, double width)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 11, Brushes.White, 1.0);
            int bw = (int)Math.Ceiling(ft.Width) + 3, bh = (int)Math.Ceiling(ft.Height) + 2;
            var dv = new DrawingVisual();
            TextOptions.SetTextRenderingMode(dv, TextRenderingMode.Aliased);
            using (var dc = dv.RenderOpen()) dc.DrawText(ft, new Point(1, 0));
            var rtb = new RenderTargetBitmap(bw, bh, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var src = new byte[bw * bh * 4];
            rtb.CopyPixels(src, bw * 4, 0);
            bool On(int px, int py) => px >= 0 && py >= 0 && px < bw && py < bh && src[(py * bw + px) * 4 + 3] > 110;
            var dst = new byte[bw * bh * 4];
            for (int py = 0; py < bh; py++)
                for (int px = 0; px < bw; px++)
                {
                    var c = On(px, py) ? color : On(px - 1, py - 1) ? shadow : (Color?)null;
                    if (c is Color cc) { int i = (py * bw + px) * 4; dst[i] = cc.B; dst[i + 1] = cc.G; dst[i + 2] = cc.R; dst[i + 3] = 255; }
                }
            var bmp = BitmapSource.Create(bw, bh, 96, 96, PixelFormats.Pbgra32, null, dst, bw * 4);
            bmp.Freeze();
            var img = new Image { Source = bmp, Width = width, Height = width * bh / bw, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            return Centered(img);
        }

        /// <summary>Big bold text with a dark outline, as a shape.</summary>
        static Path OutlinedText(string text, double size, Brush fill, Color stroke)
        {
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Black"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal), size, Brushes.White, 1.0);
            var g = ft.BuildGeometry(new Point(size * 0.05, 0));
            g.Freeze();
            return Centered(new Path
            {
                Data = g, Fill = fill, Stroke = new SolidColorBrush(stroke), StrokeThickness = size * 0.055, StrokeLineJoin = PenLineJoin.Round,
                Width = ft.WidthIncludingTrailingWhitespace + size * 0.1, Height = ft.Height,
            });
        }

        /// <summary>A star / burst shape: points sticking out from a centre.</summary>
        static Path Burst(int points, double inner, double size, Brush fill, Brush stroke = null)
        {
            var fig = new PathFigure { IsClosed = true, IsFilled = true };
            for (int i = 0; i < points * 2; i++)
            {
                double ang = Math.PI * i / points - Math.PI / 2, rad = i % 2 == 0 ? 1 : inner;
                var pt = new Point(size / 2 + Math.Cos(ang) * rad * size / 2, size / 2 + Math.Sin(ang) * rad * size / 2);
                if (i == 0) fig.StartPoint = pt; else fig.Segments.Add(new LineSegment(pt, true));
            }
            var g = new PathGeometry(new[] { fig });
            g.Freeze();
            return Centered(new Path { Data = g, Fill = fill, Stroke = stroke, StrokeThickness = stroke != null ? Math.Max(1.5, size * 0.03) : 0, Width = size, Height = size });
        }

        // ---------------- tilting a picture in 3D (K.O., Coin, Fly away style) ----------------

        PieceMesh TiltMesh(CloseAnim a, BitmapSource picture, int n, Color glow)
        {
            var uv = new Point[(n + 1) * (n + 1)];
            var idx = new List<int>(n * n * 6);
            for (int j = 0; j <= n; j++)
                for (int i = 0; i <= n; i++)
                {
                    uv[j * (n + 1) + i] = new Point((double)i / n, (double)j / n);
                    if (i < n && j < n) { int b = j * (n + 1) + i; idx.AddRange(new[] { b, b + n + 1, b + 1, b + 1, b + n + 1, b + n + 2 }); }
                }
            return AddMesh(a, picture, uv, idx.ToArray(), glow);
        }

        /// <summary>
        /// Lays the picture out turned by ax/ay/az (radians), pushed back by <paramref name="push"/> pixels, moved by
        /// (dx, dy) and sized by (sx, sy). <paramref name="pivot"/> is where it turns: 0 the middle, 0.5 its bottom edge.
        /// </summary>
        void Project(PieceMesh m, int n, RECT r, double ax, double ay, double az, double push, double dx, double dy, double pivot = 0, double sx = 1, double sy = 1)
        {
            var o = _overlay.Origin;
            double w = r.Width * sx, h = r.Height * sy, cx = r.Left + r.Width / 2.0 + dx, cy = r.Top + r.Height / 2.0 + dy;
            double focal = Math.Max(r.Width, r.Height) * 1.6;
            double cX = Math.Cos(ax), sX = Math.Sin(ax), cY = Math.Cos(ay), sY = Math.Sin(ay), cZ = Math.Cos(az), sZ = Math.Sin(az);
            for (int j = 0; j <= n; j++)
                for (int i = 0; i <= n; i++)
                {
                    double x = (i / (double)n - 0.5) * w, y = (j / (double)n - 0.5) * h - pivot * h;
                    double y1 = y * cX, z1 = y * sX;
                    double x2 = x * cY + z1 * sY, z2 = -x * sY + z1 * cY;
                    double x3 = x2 * cZ - y1 * sZ, y3 = x2 * sZ + y1 * cZ + pivot * h;
                    double k = focal / Math.Max(1, focal + z2 + push);
                    m.Points[j * (n + 1) + i] = new Point3D(cx + x3 * k - o.X, -(cy + y3 * k - o.Y), 0);
                }
        }

        static double EaseOutBack(double x) { const double c1 = 1.70158, c3 = c1 + 1; return 1 + c3 * Math.Pow(x - 1, 3) + c1 * Math.Pow(x - 1, 2); }

        // ---------------- Coin collect: spins down into a gold coin that jumps up, sparkles and gives +1 ----------------

        Action<double, double> Coin(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            const int n = 8;
            var mesh = TiltMesh(a, p.Picture, n, Color.FromRgb(255, 196, 40));
            double D = Math.Clamp(Math.Min(w, h) * 0.34, 90, 220);

            var face = new Grid { Width = D, Height = D, IsHitTestVisible = false };
            face.Children.Add(new Ellipse
            {
                Fill = Glow((0, 0xFFFFF6B8), (0.55, 0xFFFFCF33), (1, 0xFFE0920C)),
                Stroke = new SolidColorBrush(Color.FromRgb(0xA8, 0x68, 0x00)), StrokeThickness = D * 0.06,
            });
            face.Children.Add(new Ellipse { Width = D * 0.72, Height = D * 0.72, Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xE8, 0x80)), StrokeThickness = D * 0.04 });
            face.Children.Add(new Rectangle
            {
                Width = D * 0.15, Height = D * 0.46, RadiusX = D * 0.07, RadiusY = D * 0.07,
                Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0xB0)), Stroke = new SolidColorBrush(Color.FromRgb(0xC8, 0x8A, 0x00)), StrokeThickness = D * 0.03,
            });
            var coin = Add(a, Centered(face));
            var flash = Add(a, Blob(D * 2.6, Glow((0, 0xFFFFFFFF), (0.35, 0xC0FFF0A0), (1, 0x00FFD040))));
            var starFill = Glow((0, 0xFFFFFFFF), (0.6, 0xFFFFF2A0), (1, 0xFFFFC830));
            var stars = Enumerable.Range(0, 6).Select(i => (E: Add(a, Burst(4, 0.28, D * Rnd(0.28, 0.45), starFill)), Ang: i * Math.PI / 3 + Rnd(-0.3, 0.3), Rad: D * Rnd(0.75, 1.1), Ph: Rnd(0, 6))).ToList();
            var plus = Add(a, OutlinedText("+1", D * 0.55, new LinearGradientBrush(Color.FromRgb(255, 255, 255), Color.FromRgb(255, 214, 60), 90), Color.FromRgb(0x6A, 0x3C, 0x00)));

            return (t, sec) =>
            {
                double k = EaseIn(Phase(t, 0, 0.42));
                double spin = k * k * Math.PI * 3;
                Project(mesh, n, r, 0, spin, 0, 0, 0, 0, 0, 1 + (D / w - 1) * k, 1 + (D / h - 1) * k);
                mesh.Commit(t < 0.42 ? 1 : 0, k * 0.9);

                double k2 = Phase(t, 0.4, 1);
                double coinY = cy - Math.Min(h * 0.45, 170) * Math.Sin(Math.Min(1, k2 * 1.7) * Math.PI / 2);
                double fade = 1 - Phase(t, 0.82, 1);
                At(coin, cx, coinY, 1, t < 0.4 ? 0 : fade);
                ((ScaleTransform)((TransformGroup)coin.RenderTransform).Children[0]).ScaleX = Math.Max(0.06, Math.Abs(Math.Cos(sec * 13)));
                At(flash, cx, cy, 0.3 + 0.9 * EaseOut(Phase(t, 0.38, 0.55)), t < 0.38 ? 0 : 1 - Phase(t, 0.4, 0.62));
                for (int i = 0; i < stars.Count; i++)
                {
                    var s = stars[i];
                    double tw = Math.Max(0, Math.Sin((t - 0.45) * 16 + s.Ph));
                    At(s.E, cx + Math.Cos(s.Ang + t * 2) * s.Rad, coinY + Math.Sin(s.Ang + t * 2) * s.Rad, tw, t < 0.45 ? 0 : tw * fade, t * 200);
                }
                At(plus, cx + D * 0.15, coinY - D * 0.75 - 70 * Phase(t, 0.5, 1), 0.7 + 0.3 * EaseOutBack(Phase(t, 0.5, 0.6)), t < 0.5 ? 0 : Phase(t, 0.5, 0.56) * fade);
            };
        }

        // ---------------- K.O.: three hits with sparks, then a big K.O. slams in and the window falls over ----------------

        Action<double, double> KnockOut(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            const int n = 10;
            var mesh = TiltMesh(a, p.Picture, n, Colors.White);
            double[] hits = { 0.03, 0.13, 0.23 };
            var dirs = hits.Select((_, i) => i % 2 == 0 ? 1.0 : -1.0).ToArray();
            var sparkFill = Glow((0, 0xFFFFFFFF), (0.35, 0xFFFFF27A), (0.75, 0xFFFF9A1E), (1, 0xFFE8401A));
            double sparkSize = Math.Clamp(Math.Min(w, h) * 0.4, 90, 260);
            var sparks = hits.Select(_ => (E: Add(a, Burst(9, 0.42, sparkSize, sparkFill, new SolidColorBrush(Color.FromRgb(0xFF, 0xF8, 0xD0)))),
                                           X: cx + Rnd(-0.3, 0.3) * w, Y: cy + Rnd(-0.3, 0.3) * h)).ToList();
            var flash = Add(a, new Rectangle { Width = w, Height = h, Fill = Brushes.White, IsHitTestVisible = false, Opacity = 0 });
            double ts = Math.Clamp(Math.Min(w, h) * 0.4, 70, 240);
            var ko = Add(a, OutlinedText("K.O.", ts,
                new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromRgb(0xFF, 0xF2, 0x7A), 0), new GradientStop(Color.FromRgb(0xFF, 0x8A, 0x1E), 0.55), new GradientStop(Color.FromRgb(0xE8, 0x26, 0x1A), 1) }, 90),
                Color.FromRgb(0x1E, 0x07, 0x00)));
            double side = Random.Shared.Next(2) == 0 ? -1 : 1;

            return (t, sec) =>
            {
                double dur = a.Duration / 1000, dx = 0, dy = 0, glow = 0;
                for (int i = 0; i < hits.Length; i++)
                {
                    double since = (t - hits[i]) * dur;
                    if (since < 0) continue;
                    double amp = 26 * Math.Exp(-since * 20);
                    dx += dirs[i] * amp * Math.Cos(since * 60);
                    dy += amp * 0.4 * Math.Sin(since * 55);
                    glow = Math.Max(glow, Math.Exp(-since * 24) * 0.8);
                    double s = Phase(t, hits[i], hits[i] + 0.1);
                    At(sparks[i].E, sparks[i].X, sparks[i].Y, 0.3 + EaseOut(s), s < 1 ? 1 - s * s : 0, i * 25 + s * 25);
                }
                double fall = EaseIn(Phase(t, 0.36, 0.92));
                double slam = Phase(t, 0.32, 0.44);
                if (t > 0.32 && t < 0.42) { dy += Math.Sin((t - 0.32) * 300) * 10 * (1 - slam); } // the slam shakes it
                Project(mesh, n, r, -1.3 * fall, 0, side * 0.15 * fall, fall * Math.Max(w, h) * 0.3, dx, dy + h * 0.1 * fall, 0.5);
                mesh.Commit(1 - Phase(t, 0.72, 0.95), glow);

                Canvas.SetLeft(flash, r.Left + dx - _overlay.Origin.X);
                Canvas.SetTop(flash, r.Top + dy - _overlay.Origin.Y);
                flash.Opacity = t < 0.32 ? 0 : 0.85 * (1 - Phase(t, 0.32, 0.45));
                At(ko, cx, cy, 3.0 - 2.0 * EaseOutBack(slam), t < 0.32 ? 0 : Phase(t, 0.32, 0.36) * (1 - Phase(t, 0.86, 1)));
            };
        }

        // ---------------- Line clear: the window becomes rows of blocks that flash and clear from the bottom up ----------------

        Action<double, double> LineClear(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0;
            int R = Math.Clamp((int)Math.Round(h / Math.Clamp(Math.Min(w, h) / 7, 26, 80)), 5, 16);
            double rowH = h / R;
            int cols = Math.Max(3, (int)Math.Round(w / rowH));
            double colW = w / cols;

            var uv = new Point[R * 4]; var idx = new int[R * 6];
            for (int j = 0; j < R; j++)
            {
                double v0 = (double)j / R, v1 = (double)(j + 1) / R;
                uv[j * 4] = new Point(0, v0); uv[j * 4 + 1] = new Point(1, v0); uv[j * 4 + 2] = new Point(1, v1); uv[j * 4 + 3] = new Point(0, v1);
                int b = j * 4;
                idx[j * 6] = b; idx[j * 6 + 1] = b + 1; idx[j * 6 + 2] = b + 2; idx[j * 6 + 3] = b; idx[j * 6 + 4] = b + 2; idx[j * 6 + 5] = b + 3;
            }
            var mesh = AddMesh(a, p.Picture, uv, idx, Colors.White);

            // Block outlines for each row, so it reads as a stack of blocks.
            var gridGeo = new StreamGeometry();
            using (var ctx = gridGeo.Open())
            {
                for (int i = 0; i <= cols; i++) { ctx.BeginFigure(new Point(i * colW, 0), false, false); ctx.LineTo(new Point(i * colW, rowH), true, false); }
                ctx.BeginFigure(new Point(0, 0), false, false); ctx.LineTo(new Point(w, 0), true, false);
            }
            gridGeo.Freeze();
            var gridLight = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));
            var grids = Enumerable.Range(0, R).Select(_ => Add(a, new Path { Data = gridGeo, Stroke = gridLight, StrokeThickness = 2, Width = w, Height = rowH, IsHitTestVisible = false })).ToArray();
            var flashes = Enumerable.Range(0, R).Select(_ => Add(a, Centered(new Rectangle { Width = w, Height = rowH, Fill = Brushes.White }))).ToArray();
            Color[] sparkColors = { Colors.White, Color.FromRgb(0x7C, 0xF3, 0xFF), Color.FromRgb(0xFF, 0xE4, 0x5C), Color.FromRgb(0xFF, 0x7A, 0xD9) };
            var sparks = Enumerable.Range(0, R).Select(j => Enumerable.Range(0, 10).Select(k => (E: Add(a, Centered(new Rectangle { Width = 7, Height = 7, Fill = new SolidColorBrush(sparkColors[k % 4]) })),
                X: Rnd(0, 1), Vx: (k % 2 == 0 ? -1 : 1) * Rnd(250, 700), Vy: Rnd(-260, 40))).ToArray()).ToArray();

            double Clear(int fromBottom) => 0.05 + fromBottom * 0.68 / R;

            return (t, sec) =>
            {
                var o = _overlay.Origin;
                double dur = a.Duration / 1000;
                var pts = mesh.Points;
                for (int j = 0; j < R; j++)
                {
                    int i = R - 1 - j; // counted from the bottom
                    double drop = 0;
                    for (int below = 0; below < i; below++) drop += rowH * EaseInOut(Phase(t, Clear(below) + 0.11, Clear(below) + 0.19));
                    double ci = Clear(i), f = Phase(t, ci, ci + 0.05), g = Phase(t, ci + 0.05, ci + 0.12);
                    double top = r.Top + j * rowH + drop, hh = rowH * (1 - EaseIn(g)), yc = top + rowH / 2;
                    int b = j * 4;
                    pts[b] = new Point3D(r.Left - o.X, -(yc - hh / 2 - o.Y), 0); pts[b + 1] = new Point3D(r.Right - o.X, -(yc - hh / 2 - o.Y), 0);
                    pts[b + 2] = new Point3D(r.Right - o.X, -(yc + hh / 2 - o.Y), 0); pts[b + 3] = new Point3D(r.Left - o.X, -(yc + hh / 2 - o.Y), 0);

                    Canvas.SetLeft(grids[j], r.Left - o.X); Canvas.SetTop(grids[j], top - o.Y);
                    grids[j].Opacity = Phase(t, 0, 0.04) * (1 - f);
                    flashes[j].Width = w * (1 - 0.3 * g); flashes[j].Height = Math.Max(1, hh);
                    At(flashes[j], cx, yc, 1, f * (1 - g) * 0.95);
                    double age = (t - ci - 0.05) * dur;
                    foreach (var s in sparks[j])
                    {
                        if (age < 0 || age > 0.45) { s.E.Visibility = Visibility.Hidden; continue; }
                        At(s.E, r.Left + s.X * w + s.Vx * age, yc + s.Vy * age + 900 * age * age, 1 - age / 0.45 * 0.5, 1 - age / 0.45, age * 400);
                    }
                }
                mesh.Commit(1, 0);
            };
        }

        // ---------------- Teleport: a beam of light; the window turns to glowing streaks that rise away ----------------

        Action<double, double> Teleport(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            var fx = new FxShader(Shader("Teleport"), null) { P1 = w, P2 = h };
            var el = Add(a, new Rectangle { Width = w, Height = h, Fill = new ImageBrush(p.Picture) { Stretch = Stretch.Fill }, Effect = fx, IsHitTestVisible = false });
            var beamFill = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(0, 0, 229, 255), 0), new GradientStop(Color.FromArgb(80, 0, 229, 255), 0.28),
                new GradientStop(Color.FromArgb(200, 230, 255, 255), 0.5), new GradientStop(Color.FromArgb(80, 0, 229, 255), 0.72), new GradientStop(Color.FromArgb(0, 0, 229, 255), 1),
            }, 0);
            var beamMask = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 0.2), new GradientStop(Colors.Black, 0.8), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1),
            }, 90);
            var beam = Add(a, Centered(new Rectangle { Width = w, Height = h * 1.6, Fill = beamFill, OpacityMask = beamMask }));
            var dotFill = Glow((0, 0xFFFFFFFF), (0.4, 0xFF9AF4FF), (1, 0x0000D0FF));
            var dots = Enumerable.Range(0, 55).Select(_ => (E: Add(a, Blob(Rnd(5, 12), dotFill)), X: r.Left + Rnd(0.05, 0.95) * w, Y: r.Top + Rnd(0.1, 1) * h, Vy: -Rnd(180, 480), Born: Rnd(0.08, 0.7), Life: Rnd(0.35, 0.7))).ToList();

            return (t, sec) =>
            {
                fx.P0 = t;
                Canvas.SetLeft(el, r.Left - _overlay.Origin.X);
                Canvas.SetTop(el, r.Top - _overlay.Origin.Y);
                beam.Width = Math.Max(6, w * 1.05 * Smooth(Phase(t, 0, 0.25)) * (1 - EaseIn(Phase(t, 0.55, 0.95))));
                At(beam, cx, cy, 1, 0.8 * Phase(t, 0, 0.15) * (1 - Phase(t, 0.85, 1)));
                double dur = a.Duration / 1000;
                foreach (var d in dots)
                {
                    double age = (t - d.Born) * dur, life = age / d.Life;
                    At(d.E, d.X, d.Y + d.Vy * Math.Max(0, age), 1 - 0.5 * Clamp01(life), age < 0 || life >= 1 ? 0 : Math.Sin(Math.PI * life));
                }
            };
        }

        const string GameOverHlsl = @"
sampler2D input : register(s0);
float progress : register(c0);
float width : register(c1);
float height : register(c2);
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float t = progress;
    float bs = floor(1.0 + pow(saturate(t / 0.4), 1.5) * 20.0);
    float2 size = float2(width, height);
    float2 suv = (floor(uv * size / bs) + 0.5) * bs / size;
    float4 c = tex2D(input, suv);
    float g = dot(c.rgb, float3(0.3, 0.59, 0.11));
    c.rgb = lerp(c.rgb, float3(g, g, g), smoothstep(0.25, 0.5, t));
    c.rgb *= 1 - 0.62 * smoothstep(0.3, 0.6, t);
    c.rgb *= 0.82 + 0.18 * step(0.5, frac(uv.y * height / 4.0));
    return c * (1 - smoothstep(0.86, 1.0, t));
}";

        const string TeleportHlsl = @"
sampler2D input : register(s0);
float progress : register(c0);
float width : register(c1);
float height : register(c2);
float hash(float2 p) { return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453); }
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float t = progress;
    float col = floor(uv.x * width / 3.0);
    float n = hash(float2(col, 3.7));
    float k = saturate((t - n * 0.3) / 0.6);
    float2 suv = float2(uv.x, uv.y + k * k * 0.35);
    float4 c = tex2D(input, suv) * step(suv.y, 1.0);
    c.rgb = lerp(c.rgb, float3(0.45, 0.95, 1.0) * c.a, saturate(k * 1.6));
    float sp = step(0.988 - 0.05 * k, hash(floor(uv * float2(width, height) / 3.0) + floor(t * 30.0)));
    c.rgb += sp * c.a * 0.9 * saturate(t * 4);
    c *= 1 - smoothstep(0.35, 1.0, k);
    return saturate(c);
}";
    }
}
