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
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Close effects that play like moments from well-known games: a brick breaker, a space shooter, slicing fruit,
    /// a "wasted" screen, a "you died" screen and a snake. The game ideas are borrowed; all the art is drawn here.
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        // ---------------- shared helpers ----------------

        /// <summary>A mesh of separate rectangles cut from the picture (rectangles in window pixels).</summary>
        PieceMesh QuadMesh(CloseAnim a, BitmapSource picture, IList<Rect> quads, RECT r, Color glow)
        {
            var uv = new Point[quads.Count * 4];
            var idx = new int[quads.Count * 6];
            for (int i = 0; i < quads.Count; i++)
            {
                var q = quads[i];
                double u0 = q.Left / r.Width, u1 = q.Right / r.Width, v0 = q.Top / r.Height, v1 = q.Bottom / r.Height;
                uv[i * 4] = new Point(u0, v0); uv[i * 4 + 1] = new Point(u1, v0); uv[i * 4 + 2] = new Point(u1, v1); uv[i * 4 + 3] = new Point(u0, v1);
                int b = i * 4;
                idx[i * 6] = b; idx[i * 6 + 1] = b + 1; idx[i * 6 + 2] = b + 2; idx[i * 6 + 3] = b; idx[i * 6 + 4] = b + 2; idx[i * 6 + 5] = b + 3;
            }
            return AddMesh(a, picture, uv, idx, glow);
        }

        /// <summary>Puts rectangle <paramref name="i"/> of a quad mesh at a screen point, half-sized (hw, hh), turned by ang radians.</summary>
        void PlaceQuad(PieceMesh m, int i, double x, double y, double hw, double hh, double ang)
        {
            var o = _overlay.Origin;
            double c = Math.Cos(ang), s = Math.Sin(ang);
            Point3D P(double dx, double dy) => new Point3D(x + dx * c - dy * s - o.X, -(y + dx * s + dy * c - o.Y), 0);
            m.Points[i * 4] = P(-hw, -hh); m.Points[i * 4 + 1] = P(hw, -hh); m.Points[i * 4 + 2] = P(hw, hh); m.Points[i * 4 + 3] = P(-hw, hh);
        }

        static RECT MonitorOf(RECT r) => Monitors.FromPoint(r.Left + r.Width / 2, r.Top + r.Height / 2).Bounds;

        static SolidColorBrush Solid(byte r, byte g, byte b, byte alpha = 255) { var s = new SolidColorBrush(Color.FromArgb(alpha, r, g, b)); s.Freeze(); return s; }

        // ---------------- Brick breaker: the window turns into rows of bricks and a fireball smashes through them ----------------

        Action<double, double> BrickBreaker(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            var mon = MonitorOf(r);
            int rows = Math.Clamp((int)Math.Round(h / Math.Clamp(h / 12, 18, 42)), 4, 16);
            double bh = h / rows;
            int cols = Math.Clamp((int)Math.Round(w / (bh * 2.6)), 3, 18);
            double bw = w / cols, gap = Math.Min(2, bh * 0.08);
            Color[] rowColors = { Color.FromRgb(255, 70, 70), Color.FromRgb(255, 150, 40), Color.FromRgb(255, 220, 50), Color.FromRgb(90, 220, 80),
                                  Color.FromRgb(60, 200, 255), Color.FromRgb(90, 110, 255), Color.FromRgb(190, 90, 255) };
            var meshes = new PieceMesh[rows];
            for (int j = 0; j < rows; j++)
                meshes[j] = QuadMesh(a, p.Picture, Enumerable.Range(0, cols).Select(i => new Rect(i * bw, j * bh, bw, bh)).ToList(), r, rowColors[j % rowColors.Length]);

            double padW = Math.Clamp(w * 0.2, 70, 220), padH = Math.Clamp(bh * 0.5, 9, 18);
            double padY = Math.Min(r.Bottom + Math.Clamp(h * 0.15, 40, 110), mon.Bottom - padH * 2);
            double R = Math.Clamp(bh * 0.42, 7, 15);

            var trailFill = Glow((0, 0xC0FFE090), (1, 0x00FF7000));
            var trail = Enumerable.Range(0, 8).Select(_ => Add(a, Blob(R * 2.2, trailFill))).ToArray();
            var halo = Add(a, Blob(R * 6, Glow((0, 0x90FFC050), (1, 0x00FF6000))));
            var ball = Add(a, Blob(R * 2, Glow((0, 0xFFFFFFFF), (0.55, 0xFFFFF0C0), (1, 0xFFFFA030))));
            var paddle = Add(a, Centered(new Rectangle
            {
                Width = padW, Height = padH, RadiusX = padH / 2, RadiusY = padH / 2,
                Fill = new LinearGradientBrush(Color.FromRgb(250, 252, 255), Color.FromRgb(120, 150, 190), 90),
                Stroke = Solid(30, 40, 64), StrokeThickness = 2,
            }));

            // Work out the ball's whole flight up front: it bounces off the window's sides, its top and the paddle,
            // and burns through every brick it touches.
            const double t0 = 0.14, t1 = 0.8;
            const int steps = 2400;
            double step = (7.5 * (padY - r.Top) + 2 * w) / steps;
            var path = new Point[steps + 1];
            double bx = r.Left + w * Rnd(0.3, 0.7), by = padY - padH / 2 - R;
            double ang = Rnd(25, 55) * Math.PI / 180 * (Random.Shared.Next(2) == 0 ? -1 : 1);
            double vx = Math.Sin(ang), vy = -Math.Cos(ang);
            int n = rows * cols;
            var hitT = Enumerable.Repeat(-1.0, n).ToArray();
            var fly = Enumerable.Range(0, n).Select(_ => (Vx: Rnd(-160, 160), Vy: Rnd(-320, -60), Spin: Rnd(-9, 9))).ToArray();
            double reach = R * 1.8 + 2;
            for (int k = 0; k <= steps; k++)
            {
                path[k] = new Point(bx, by);
                double tk = t0 + (t1 - t0) * k / steps;
                int i0 = Math.Max(0, (int)((bx - r.Left - reach) / bw)), i1 = Math.Min(cols - 1, (int)((bx - r.Left + reach) / bw));
                int j0 = Math.Max(0, (int)((by - r.Top - reach) / bh)), j1 = Math.Min(rows - 1, (int)((by - r.Top + reach) / bh));
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        int q = j * cols + i;
                        if (hitT[q] >= 0) continue;
                        double nx = Math.Clamp(bx, r.Left + i * bw, r.Left + (i + 1) * bw), ny = Math.Clamp(by, r.Top + j * bh, r.Top + (j + 1) * bh);
                        if ((nx - bx) * (nx - bx) + (ny - by) * (ny - by) < reach * reach) hitT[q] = tk;
                    }
                bx += vx * step; by += vy * step;
                if (bx < r.Left + R) { bx = 2 * (r.Left + R) - bx; vx = Math.Abs(vx); }
                if (bx > r.Right - R) { bx = 2 * (r.Right - R) - bx; vx = -Math.Abs(vx); }
                if (by < r.Top + R) { by = 2 * (r.Top + R) - by; vy = Math.Abs(vy); }
                if (by > padY - padH / 2 - R)
                {
                    by = 2 * (padY - padH / 2 - R) - by;
                    double a2 = Math.Atan2(vx, 1) + Rnd(-0.25, 0.25); // a little spin off the paddle so it doesn't repeat itself
                    a2 = Math.Sign(a2) * Math.Clamp(Math.Abs(a2), 0.35, 1.1);
                    vx = Math.Sin(a2); vy = -Math.Cos(a2);
                }
            }
            for (int q = 0; q < n; q++) if (hitT[q] < 0) hitT[q] = t1 - 0.02 + Rnd(0, 0.08) + (rows - q / cols) * 0.004; // the rest crumble

            Point BallAt(double t)
            {
                double f = Clamp01((t - t0) / (t1 - t0)) * steps;
                int k = Math.Min(steps - 1, (int)f);
                double u = f - k;
                return new Point(path[k].X + (path[k + 1].X - path[k].X) * u, path[k].Y + (path[k + 1].Y - path[k].Y) * u);
            }

            return (t, sec) =>
            {
                double dur = a.Duration / 1000, end = 1 - Phase(t, 0.9, 1);
                var b = BallAt(t);
                double ballOn = (t < 0.06 ? Phase(t, 0.02, 0.06) : 1) * (1 - Phase(t, t1, t1 + 0.06));
                At(ball, b.X, b.Y, 1 + 0.6 * Phase(t, t1, t1 + 0.06), ballOn);
                At(halo, b.X, b.Y, 0.9 + 0.15 * Math.Sin(sec * 40), ballOn * (t > t0 ? 1 : 0.4));
                for (int k = 0; k < trail.Length; k++)
                {
                    double tt = t - (k + 1) * 0.006;
                    var q = BallAt(tt);
                    At(trail[k], q.X, q.Y, 1 - k * 0.1, t > t0 && tt > t0 ? ballOn * (0.7 - k * 0.08) : 0);
                }
                double px = Math.Clamp(b.X, r.Left + padW / 2, r.Right - padW / 2);
                double py = padY + (mon.Bottom + padH - padY) * (1 - EaseOut(Phase(t, 0, 0.1)));
                At(paddle, px, py, 1, (1 - Phase(t, 0.84, 0.96)));

                for (int j = 0; j < rows; j++)
                {
                    for (int i = 0; i < cols; i++)
                    {
                        int q = j * cols + i;
                        double hx = r.Left + (i + 0.5) * bw, hy = r.Top + (j + 0.5) * bh;
                        double age = (t - hitT[q]) * dur;
                        if (age < 0) { PlaceQuad(meshes[j], i, hx, hy, bw / 2 - gap, bh / 2 - gap, 0); continue; }
                        double s = 1 - Clamp01(age / 0.32);
                        var f = fly[q];
                        PlaceQuad(meshes[j], i, hx + f.Vx * age, hy + f.Vy * age + 1500 * age * age, (bw / 2 - gap) * s, (bh / 2 - gap) * s, f.Spin * age);
                    }
                    meshes[j].Commit(end, 0.4);
                }
            };
        }

        // ---------------- Space shooter: a little ship flies in and shoots the window apart from the bottom up ----------------

        Action<double, double> SpaceShooter(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            var mon = MonitorOf(r);
            double cs = Math.Clamp(Math.Min(w, h) / 9, 18, 52);
            int C = Math.Max(2, (int)Math.Round(w / cs)), Rw = Math.Max(2, (int)Math.Round(h / cs));
            double cw = w / C, ch = h / Rw;
            int n = C * Rw;
            var mesh = QuadMesh(a, p.Picture, Enumerable.Range(0, n).Select(q => new Rect(q % C * cw, q / C * ch, cw, ch)).ToList(), r, Colors.White);

            double S = Math.Clamp(Math.Min(w, h) * 0.13, 40, 90);
            double shipY = Math.Min(r.Bottom + S * 1.4, mon.Bottom - S * 0.75);
            double ShipX(double t) => cx + (w * 0.42) * Math.Sin((Math.Clamp(t, 0.12, 0.8) - 0.12) * Math.PI * 2 * 1.6);
            double vL = (shipY - (mon.Top - 60)) / 0.09; // laser speed, pixels per unit of t

            var die = Enumerable.Repeat(-1.0, n).ToArray();
            var vel = new Vector[n];
            var shots = new List<(double F, double X, double HitT, double HitY, bool Hit)>();
            double blastR = Math.Max(cw, ch) * 1.3;
            int s = 0;
            for (double f = 0.13; f < 0.76; f += 0.021, s++)
            {
                double x = ShipX(f) + (s % 2 == 0 ? -1 : 1) * S * 0.28;
                int col = (int)Math.Floor((x - r.Left) / cw);
                int row = -1;
                if (col >= 0 && col < C) for (int j = Rw - 1; j >= 0; j--) if (die[j * C + col] < 0) { row = j; break; }
                if (row < 0) { shots.Add((f, x, f + (shipY - mon.Top + 80) / vL, mon.Top - 80, false)); continue; }
                double hitY = r.Top + (row + 1) * ch, ht = f + (shipY - S * 0.5 - hitY) / vL;
                double ex = x, ey = hitY - ch * 0.35;
                for (int q = 0; q < n; q++)
                {
                    if (die[q] >= 0) continue;
                    double qx = r.Left + (q % C + 0.5) * cw, qy = r.Top + (q / C + 0.5) * ch, d = Math.Sqrt((qx - ex) * (qx - ex) + (qy - ey) * (qy - ey));
                    if (d > blastR) continue;
                    die[q] = ht + d / blastR * 0.012;
                    var dir = d < 1 ? new Vector(0, -1) : new Vector((qx - ex) / d, (qy - ey) / d);
                    vel[q] = dir * Rnd(300, 800) + new Vector(0, -Rnd(100, 300));
                }
                shots.Add((f, x, ht, hitY, true));
            }
            const double finale = 0.8;
            for (int q = 0; q < n; q++)
            {
                if (die[q] >= 0) continue;
                double qx = r.Left + (q % C + 0.5) * cw - cx, qy = r.Top + (q / C + 0.5) * ch - cy, d = Math.Max(1, Math.Sqrt(qx * qx + qy * qy));
                die[q] = finale + d / Math.Max(w, h) * 0.05;
                vel[q] = new Vector(qx / d, qy / d) * Rnd(400, 1300) + new Vector(0, -Rnd(0, 250));
            }
            var spin = Enumerable.Range(0, n).Select(_ => Rnd(-10, 10)).ToArray();

            var laserFill = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromRgb(255, 255, 255), 0), new GradientStop(Color.FromRgb(120, 240, 255), 0.45), new GradientStop(Color.FromArgb(0, 0, 200, 255), 1),
            }, 90);
            laserFill.Freeze();
            var lasers = shots.Select(_ => Add(a, Centered(new Rectangle { Width = Math.Max(3, S * 0.07), Height = S * 0.55, RadiusX = 2, RadiusY = 2, Fill = laserFill }))).ToArray();
            var fireFill = Glow((0, 0xFFFFFFFF), (0.3, 0xFFFFF0A0), (0.65, 0xD0FF8A20), (1, 0x00E03010));
            var booms = shots.Select(sh => sh.Hit ? Add(a, Blob(blastR * 1.7, fireFill)) : null).ToArray();
            var bigBoom = Add(a, Blob(Math.Max(w, h) * 0.9, fireFill));
            var flame = Add(a, Blob(S * 0.5, Glow((0, 0xFFFFFFFF), (0.4, 0xFF80E0FF), (1, 0x002060FF))));
            var ship = Add(a, Centered(BuildShip(S)));

            return (t, sec) =>
            {
                double dur = a.Duration / 1000;
                double sy = shipY + (mon.Bottom + S - shipY) * (1 - EaseOut(Phase(t, 0, 0.12))) - (shipY - mon.Top + S * 2) * EaseIn(Phase(t, 0.84, 1));
                double sx = ShipX(t), bank = Math.Cos((Math.Clamp(t, 0.12, 0.8) - 0.12) * Math.PI * 2 * 1.6) * (t > 0.12 && t < 0.8 ? 14 : 0);
                At(ship, sx, sy, 1, 1, bank);
                At(flame, sx, sy + S * 0.5, 0.8 + 0.3 * Math.Sin(sec * 60), 0.9);

                for (int k = 0; k < shots.Count; k++)
                {
                    var sh = shots[k];
                    bool flying = t >= sh.F && t < sh.HitT;
                    double ly = shipY - S * 0.5 - (t - sh.F) * vL;
                    At(lasers[k], sh.X, ly, 1, flying ? 1 : 0);
                    if (booms[k] != null)
                    {
                        double bt = Phase(t, sh.HitT, sh.HitT + 0.07);
                        At(booms[k], sh.X, sh.HitY - ch * 0.3, 0.3 + 0.9 * EaseOut(bt), t < sh.HitT ? 0 : 1 - bt);
                    }
                }
                double fb = Phase(t, finale, finale + 0.12);
                At(bigBoom, cx, cy, 0.2 + 0.9 * EaseOut(fb), t < finale ? 0 : 1 - fb);

                for (int q = 0; q < n; q++)
                {
                    double hx = r.Left + (q % C + 0.5) * cw, hy = r.Top + (q / C + 0.5) * ch, age = (t - die[q]) * dur;
                    if (age < 0) { PlaceQuad(mesh, q, hx, hy, cw / 2, ch / 2, 0); continue; }
                    double k2 = 1 - Clamp01(age / 0.5);
                    PlaceQuad(mesh, q, hx + vel[q].X * age, hy + vel[q].Y * age + 900 * age * age, cw / 2 * k2, ch / 2 * k2, spin[q] * age);
                }
                mesh.Commit(1 - Phase(t, 0.92, 1), 0);
            };
        }

        /// <summary>An original little arrow-shaped starfighter, nose up, <paramref name="S"/> pixels across.</summary>
        static Canvas BuildShip(double S)
        {
            var c = new Canvas { Width = S, Height = S, IsHitTestVisible = false };
            (double X, double Y)[] hull = { (0, -1), (0.2, -0.35), (0.35, 0.15), (0.92, 0.5), (0.92, 0.78), (0.32, 0.6), (0.22, 0.88), (-0.22, 0.88), (-0.32, 0.6), (-0.92, 0.78), (-0.92, 0.5), (-0.35, 0.15), (-0.2, -0.35) };
            var fig = new PathFigure { IsClosed = true, IsFilled = true, StartPoint = new Point(S / 2 + hull[0].X * S / 2, S / 2 + hull[0].Y * S / 2) };
            foreach (var pt in hull.Skip(1)) fig.Segments.Add(new LineSegment(new Point(S / 2 + pt.X * S / 2, S / 2 + pt.Y * S / 2), true));
            var g = new PathGeometry(new[] { fig }); g.Freeze();
            c.Children.Add(new Path
            {
                Data = g, StrokeThickness = Math.Max(1.5, S * 0.035), Stroke = Solid(12, 30, 80), StrokeLineJoin = PenLineJoin.Round,
                Fill = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromRgb(255, 255, 255), 0), new GradientStop(Color.FromRgb(150, 210, 255), 0.5), new GradientStop(Color.FromRgb(40, 90, 200), 1) }, 90),
            });
            // Red wing tips and a glass cockpit.
            foreach (int side in new[] { -1, 1 })
            {
                var tip = new Rectangle { Width = S * 0.07, Height = S * 0.2, Fill = Solid(255, 70, 70), RadiusX = 2, RadiusY = 2 };
                Canvas.SetLeft(tip, S / 2 + side * S * 0.43 - S * 0.035); Canvas.SetTop(tip, S * 0.73);
                c.Children.Add(tip);
            }
            var glass = new Ellipse { Width = S * 0.16, Height = S * 0.3, Fill = Glow((0, 0xFFE8FFFF), (0.5, 0xFF40C8FF), (1, 0xFF0A3C8C)), Stroke = Solid(12, 30, 80), StrokeThickness = Math.Max(1, S * 0.02) };
            Canvas.SetLeft(glass, S / 2 - S * 0.08); Canvas.SetTop(glass, S * 0.3);
            c.Children.Add(glass);
            return c;
        }

        // ---------------- Fruit slice: two quick blade swipes cut the window into four pieces that fly and fall, with juice ----------------

        Action<double, double> FruitSlice(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            var I = new Point(w * Rnd(0.42, 0.58), h * Rnd(0.42, 0.58)); // where the two cuts cross (window pixels)
            double sign = Random.Shared.Next(2) == 0 ? -1 : 1;
            double a1 = sign * Rnd(15, 40) * Math.PI / 180, a2 = a1 - sign * Rnd(70, 110) * Math.PI / 180;
            var d1 = new Vector(Math.Cos(a1), Math.Sin(a1)); var d2 = new Vector(Math.Cos(a2), Math.Sin(a2));
            const double slice1 = 0.05, slice2 = 0.2;

            // Cut the window rectangle into four pieces with the two lines.
            var rect = new List<Point> { new Point(0, 0), new Point(w, 0), new Point(w, h), new Point(0, h) };
            var pieces = new List<(Point C, Vector[] Off, int Side1, Vector V, double Spin)>();
            var uv = new List<Point>(); var idx = new List<int>();
            foreach (int s1 in new[] { 1, -1 })
                foreach (int s2 in new[] { 1, -1 })
                {
                    var poly = ClipHalf(ClipHalf(rect, I, d1, s1), I, d2, s2);
                    if (poly.Count < 3) continue;
                    var c = new Point(poly.Average(q => q.X), poly.Average(q => q.Y));
                    int b = uv.Count;
                    foreach (var q in poly) uv.Add(new Point(q.X / w, q.Y / h));
                    for (int k = 1; k < poly.Count - 1; k++) idx.AddRange(new[] { b, b + k, b + k + 1 });
                    var away = c - I; if (away.Length < 1) away = new Vector(0, -1); away.Normalize();
                    pieces.Add((c, poly.Select(q => q - c).ToArray(), s1, away * Rnd(220, 420) + new Vector(0, -Rnd(260, 460)), Rnd(1.2, 3.2) * (away.X < 0 ? -1 : 1)));
                }
            var mesh = AddMesh(a, p.Picture, uv.ToArray(), idx.ToArray(), Colors.White);

            Color[] juices = { Color.FromRgb(232, 36, 64), Color.FromRgb(255, 150, 20), Color.FromRgb(130, 215, 40), Color.FromRgb(170, 60, 205), Color.FromRgb(255, 205, 40) };
            var juice = juices[Random.Shared.Next(juices.Length)];
            uint J(byte alpha, Color c) => (uint)alpha << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
            var light = Color.FromRgb((byte)((juice.R + 255) / 2), (byte)((juice.G + 255) / 2), (byte)((juice.B + 255) / 2));
            var dropFill = Glow((0, J(255, light)), (0.6, J(255, juice)), (1, J(0, juice)));

            var splatFill = Glow((0, J(235, juice)), (0.75, J(200, juice)), (1, J(0, juice)));
            double splatSize = Math.Min(w, h) * 0.22;
            var splats = Enumerable.Range(0, 9).Select(k => (E: Add(a, Blob(splatSize * (k == 0 ? 1.6 : Rnd(0.35, 0.8)), splatFill)), Dx: k == 0 ? 0 : Rnd(-1, 1) * splatSize * 1.3, Dy: k == 0 ? 0 : Rnd(-1, 1) * splatSize * 1.3)).ToList();
            double L = Math.Sqrt(w * w + h * h) * 1.1;
            var blades = new[] { (Dir: d1, T: slice1), (Dir: d2, T: slice2) }.Select(bl => (bl.Dir, bl.T, Glow: Blade(L, 26, Color.FromArgb(150, juice.R, juice.G, juice.B)), Core: Blade(L, 9, Colors.White))).ToList();
            foreach (var bl in blades) { Add(a, bl.Glow); Add(a, bl.Core); }
            var drops = new List<(Ellipse E, Point P, Vector V, double Born, double Life)>();
            foreach (var bl in blades)
            {
                var nrm = new Vector(-bl.Dir.Y, bl.Dir.X);
                for (int k = 0; k < 22; k++)
                {
                    double u = Rnd(-0.45, 0.45) * L;
                    var at = I + bl.Dir * u;
                    if (at.X < 0 || at.Y < 0 || at.X > w || at.Y > h) { u *= 0.3; at = I + bl.Dir * u; }
                    var v = nrm * (k % 2 == 0 ? 1 : -1) * Rnd(150, 560) + bl.Dir * Rnd(-120, 120) + new Vector(0, -Rnd(0, 220));
                    drops.Add((Add(a, Blob(Rnd(6, 17), dropFill)), new Point(r.Left + at.X, r.Top + at.Y), v, bl.T + (u / L + 0.5) * 0.05, Rnd(0.4, 0.8)));
                }
            }

            return (t, sec) =>
            {
                double dur = a.Duration / 1000;
                var o = _overlay.Origin;
                int vi = 0;
                foreach (var pc in pieces)
                {
                    double x, y, ang = 0;
                    if (t < slice2)
                    {
                        // After the first cut the two halves slide apart a little along it.
                        var nrm = new Vector(-d1.Y, d1.X) * (pc.Side1 * 5 * Phase(t, slice1 + 0.03, slice1 + 0.1)) + d1 * (pc.Side1 * 4 * Phase(t, slice1 + 0.03, slice1 + 0.1));
                        x = r.Left + pc.C.X + nrm.X; y = r.Top + pc.C.Y + nrm.Y;
                    }
                    else
                    {
                        double age = (t - slice2) * dur;
                        x = r.Left + pc.C.X + pc.V.X * age; y = r.Top + pc.C.Y + pc.V.Y * age + 1700 * age * age; ang = pc.Spin * age;
                    }
                    double c = Math.Cos(ang), s = Math.Sin(ang);
                    foreach (var off in pc.Off)
                        mesh.Points[vi++] = new Point3D(x + off.X * c - off.Y * s - o.X, -(y + off.X * s + off.Y * c - o.Y), 0);
                }
                mesh.Commit(1 - Phase(t, 0.85, 1), 0);

                foreach (var bl in blades)
                {
                    double reveal = Phase(t, bl.T - 0.03, bl.T + 0.02), fade = 1 - Phase(t, bl.T + 0.03, bl.T + 0.13);
                    var start = new Point(r.Left + I.X - bl.Dir.X * L / 2, r.Top + I.Y - bl.Dir.Y * L / 2);
                    foreach (var path in new[] { bl.Glow, bl.Core })
                    {
                        var tg = (TransformGroup)path.RenderTransform;
                        ((ScaleTransform)tg.Children[0]).ScaleX = Math.Max(0.001, reveal);
                        ((RotateTransform)tg.Children[1]).Angle = Math.Atan2(bl.Dir.Y, bl.Dir.X) * 180 / Math.PI;
                        ((TranslateTransform)tg.Children[2]).X = start.X - o.X;
                        ((TranslateTransform)tg.Children[2]).Y = start.Y - o.Y;
                        path.Opacity = t < bl.T - 0.03 ? 0 : fade;
                    }
                }
                foreach (var d in drops)
                {
                    double age = (t - d.Born) * dur, life = age / d.Life;
                    At(d.E, d.P.X + d.V.X * age, d.P.Y + d.V.Y * age + 1800 * age * age, 1 - 0.4 * Clamp01(life), age < 0 || life >= 1 ? 0 : 1 - life * life);
                }
                double sp = Phase(t, slice2, slice2 + 0.06);
                foreach (var sp2 in splats)
                    At(sp2.E, r.Left + I.X + sp2.Dx * EaseOut(sp), r.Top + I.Y + sp2.Dy * EaseOut(sp) + 40 * Phase(t, slice2, 1), 0.3 + 0.7 * EaseOutBack(sp), t < slice2 ? 0 : 0.85 * (1 - Phase(t, 0.5, 0.95)));
            };
        }

        /// <summary>The part of a polygon on one side of a line through <paramref name="at"/> along <paramref name="dir"/>.</summary>
        static List<Point> ClipHalf(List<Point> poly, Point at, Vector dir, int side)
        {
            double Side(Point q) => side * (dir.X * (q.Y - at.Y) - dir.Y * (q.X - at.X));
            var res = new List<Point>();
            for (int i = 0; i < poly.Count; i++)
            {
                Point a = poly[i], b = poly[(i + 1) % poly.Count];
                double sa = Side(a), sb = Side(b);
                if (sa >= 0) res.Add(a);
                if ((sa >= 0) != (sb >= 0)) { double k = sa / (sa - sb); res.Add(new Point(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k)); }
            }
            return res;
        }

        /// <summary>A long thin blade streak starting at (0, 0) and pointing along +x; moved and stretched with its transforms.</summary>
        static Path Blade(double length, double thick, Color color)
        {
            var fig = new PathFigure { IsClosed = true, IsFilled = true, StartPoint = new Point(0, 0) };
            fig.Segments.Add(new LineSegment(new Point(length * 0.8, -thick / 2), true));
            fig.Segments.Add(new LineSegment(new Point(length, 0), true));
            fig.Segments.Add(new LineSegment(new Point(length * 0.8, thick / 2), true));
            var g = new PathGeometry(new[] { fig }); g.Freeze();
            var fill = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0), new GradientStop(color, 0.7), new GradientStop(color, 1) }, 0);
            fill.Freeze();
            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform());
            tg.Children.Add(new RotateTransform());
            tg.Children.Add(new TranslateTransform());
            return new Path { Data = g, Fill = fill, RenderTransform = tg, IsHitTestVisible = false, Opacity = 0 };
        }

        // ---------------- Wasted: the window drains of colour, drifts in slow motion, and WASTED comes up on a dark band ----------------

        Action<double, double> Wasted(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            var fx = new FxShader(Shader("Wasted"), null) { P1 = w, P2 = h };
            var el = Add(a, Centered(new Rectangle { Width = w, Height = h, Fill = new ImageBrush(p.Picture) { Stretch = Stretch.Fill }, Effect = fx }));
            double ts = Math.Clamp(Math.Min(w, h) * 0.2, 46, 160);
            var text = OutlinedText("WASTED", ts,
                new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromRgb(232, 48, 48), 0), new GradientStop(Color.FromRgb(160, 14, 14), 1) }, 90),
                Color.FromRgb(8, 0, 0));
            double fit = Math.Min(1, w * 0.85 / text.Width);
            var bandMask = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 0.15), new GradientStop(Colors.Black, 0.85), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) }, 0);
            var band = Add(a, Centered(new Rectangle { Width = w, Height = text.Height * fit * 1.35, Fill = Brushes.Black, OpacityMask = bandMask }));
            Add(a, text);
            double tilt = Random.Shared.Next(2) == 0 ? -1.5 : 1.5;

            return (t, sec) =>
            {
                fx.P0 = t;
                double drift = EaseOut(Phase(t, 0, 0.95));
                At(el, cx, cy, 1 + 0.09 * drift, 1, tilt * drift);
                double show = Phase(t, 0.3, 0.38), gone = 1 - Phase(t, 0.85, 1);
                At(band, cx, cy, 1, 0.6 * Phase(t, 0.26, 0.36) * gone);
                At(text, cx, cy, fit * (1.25 - 0.25 * EaseOut(show)), show * gone);
            };
        }

        // ---------------- You died: the window darkens and fades while a dark band and red letters rise across the screen ----------------

        Action<double, double> YouDied(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height, cx = r.Left + w / 2.0, cy = r.Top + h / 2.0;
            var mon = MonitorOf(r);
            var fx = new FxShader(Shader("You died"), null) { P1 = w, P2 = h };
            var el = Add(a, Centered(new Rectangle { Width = w, Height = h, Fill = new ImageBrush(p.Picture) { Stretch = Stretch.Fill }, Effect = fx }));
            double ts = Math.Clamp(mon.Height * 0.085, 48, 150);
            var ft = new FormattedText(string.Join(" ", "YOU DIED".ToCharArray()), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Times New Roman"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), ts, Brushes.White, 1.0);
            var g = ft.BuildGeometry(new Point(0, 0)); g.Freeze();
            var text = Centered(new Path { Data = g, Fill = Solid(168, 22, 22), Width = ft.WidthIncludingTrailingWhitespace, Height = ft.Height });
            double fit = Math.Min(1, mon.Width * 0.8 / text.Width);
            double ty = Math.Clamp(cy, mon.Top + ts * 1.5, mon.Bottom - ts * 1.5);
            var bandMask = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 0.3), new GradientStop(Colors.Black, 0.7), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) }, 90);
            var band = Add(a, Centered(new Rectangle { Width = mon.Width, Height = ts * 2.4 * fit, Fill = Brushes.Black, OpacityMask = bandMask }));
            Add(a, text);

            return (t, sec) =>
            {
                fx.P0 = Math.Min(t, 0.8);
                At(el, cx, cy, 1, 1 - Smooth(Phase(t, 0.25, 0.65)));
                double gone = 1 - Phase(t, 0.82, 1);
                At(band, mon.Left + mon.Width / 2.0, ty, 1, 0.8 * Smooth(Phase(t, 0.12, 0.35)) * gone);
                At(text, mon.Left + mon.Width / 2.0, ty, fit * (1 + 0.1 * Phase(t, 0.18, 1)), Smooth(Phase(t, 0.2, 0.48)) * gone);
            };
        }

        // ---------------- Snake: the window turns into a grid of food and a snake winds back and forth eating it, growing ----------------

        Action<double, double> Snake(CloseAnim a, Primed p)
        {
            var r = p.Rect;
            double w = r.Width, h = r.Height;
            double cs0 = Math.Clamp(Math.Max(h / 6, w / 12), 28, 110);
            int R = Math.Max(2, (int)Math.Round(h / cs0)), C = Math.Max(2, (int)Math.Round(w / cs0));
            double cw = w / C, ch = h / R, seg = Math.Min(cw, ch);
            int n = R * C;
            var mesh = QuadMesh(a, p.Picture, Enumerable.Range(0, n).Select(q => new Rect(q % C * cw, q / C * ch, cw, ch)).ToList(), r, Colors.White);

            // A path back and forth along the rows, turning just outside the window.
            var pts = new List<Point>();
            var eatS = new double[n];
            double len = 0;
            int maxSeg = Math.Min(24, 3 + n / 2);
            double bodyLen = maxSeg * seg;
            for (int j = 0; j < R; j++)
            {
                double y = r.Top + (j + 0.5) * ch;
                bool right = j % 2 == 0;
                double xa = right ? r.Left - seg * 0.6 : r.Right + seg * 0.6, xb = right ? r.Right + seg * 0.6 : r.Left - seg * 0.6;
                if (pts.Count > 0) len += Math.Abs(y - pts[^1].Y);
                pts.Add(new Point(xa, y));
                for (int i = 0; i < C; i++)
                {
                    double x = r.Left + (i + 0.5) * cw;
                    eatS[j * C + i] = len + Math.Abs(x - xa);
                }
                len += Math.Abs(xb - xa);
                pts.Add(new Point(xb, y));
            }
            double rowsLen = len;
            var cum = new double[pts.Count];
            for (int k = 1; k < pts.Count; k++) cum[k] = cum[k - 1] + (pts[k] - pts[k - 1]).Length;

            Point PathAt(double s)
            {
                if (s <= 0) return pts[0] + (pts[1] - pts[0]) / (pts[1] - pts[0]).Length * s;
                for (int k = 1; k < pts.Count; k++)
                    if (s <= cum[k]) return pts[k - 1] + (pts[k] - pts[k - 1]) * ((s - cum[k - 1]) / (cum[k] - cum[k - 1]));
                var dl = pts[^1] - pts[^2]; dl.Normalize();
                return pts[^1] + dl * (s - cum[^1]);
            }

            var bodyFill = new LinearGradientBrush(Color.FromRgb(140, 240, 90), Color.FromRgb(70, 180, 40), 90); bodyFill.Freeze();
            var edge = Solid(24, 90, 20);
            var body = Enumerable.Range(0, maxSeg).Select(_ => Add(a, Centered(new Rectangle { Width = seg * 0.86, Height = seg * 0.86, RadiusX = seg * 0.18, RadiusY = seg * 0.18, Fill = bodyFill, Stroke = edge, StrokeThickness = Math.Max(1.5, seg * 0.05) }))).ToArray();
            var head = new Canvas { Width = seg, Height = seg };
            head.Children.Add(new Rectangle { Width = seg, Height = seg, RadiusX = seg * 0.3, RadiusY = seg * 0.3, Fill = Solid(160, 250, 100), Stroke = edge, StrokeThickness = Math.Max(1.5, seg * 0.05) });
            foreach (int side in new[] { -1, 1 })
            {
                var eye = new Ellipse { Width = seg * 0.24, Height = seg * 0.24, Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = Math.Max(1, seg * 0.03) };
                Canvas.SetLeft(eye, seg * 0.58); Canvas.SetTop(eye, seg / 2 + side * seg * 0.2 - seg * 0.12);
                var pupil = new Ellipse { Width = seg * 0.11, Height = seg * 0.11, Fill = Brushes.Black };
                Canvas.SetLeft(pupil, seg * 0.7); Canvas.SetTop(pupil, seg / 2 + side * seg * 0.2 - seg * 0.055);
                head.Children.Add(eye); head.Children.Add(pupil);
            }
            var tongue = new Rectangle { Width = seg * 0.22, Height = Math.Max(2, seg * 0.07), Fill = Solid(230, 40, 60) };
            Canvas.SetLeft(tongue, seg * 0.95); Canvas.SetTop(tongue, seg / 2 - Math.Max(1, seg * 0.035));
            head.Children.Insert(0, tongue);
            var headEl = Add(a, Centered(head));
            var crumbs = Enumerable.Range(0, 10).Select(_ => Add(a, Centered(new Rectangle { Width = seg * 0.16, Height = seg * 0.16, Fill = Solid(255, 240, 120) }))).ToArray();

            const double go = 0.03, stop = 0.97;
            double total = rowsLen + bodyLen + seg * 2;
            double S(double t) => -seg * 0.5 + Phase(t, go, stop) * total;

            return (t, sec) =>
            {
                double s = S(t);
                // The snake gets longer with every bite.
                int eaten = 0;
                for (int q = 0; q < n; q++) if (eatS[q] <= s) eaten++;
                int segs = Math.Min(maxSeg, 3 + eaten / 2);
                double gone = 1 - Phase(t, 0.93, 1);
                for (int k = 0; k < maxSeg; k++)
                {
                    if (k >= segs) { body[k].Visibility = Visibility.Hidden; continue; }
                    var bp = PathAt(s - (k + 1) * seg);
                    At(body[k], bp.X, bp.Y, 1 - 0.25 * k / maxSeg, gone);
                }
                var hp = PathAt(s);
                var dir = hp - PathAt(s - 2);
                At(headEl, hp.X, hp.Y, 1 + 0.08 * Math.Sin(sec * 30), gone, Math.Atan2(dir.Y, dir.X) * 180 / Math.PI);
                ((Rectangle)head.Children[0]).Visibility = Math.Sin(sec * 25) > 0 ? Visibility.Visible : Visibility.Hidden; // tongue flick

                double ds = total / (stop - go); // path length per unit of t
                for (int q = 0; q < n; q++)
                {
                    double hx = r.Left + (q % C + 0.5) * cw, hy = r.Top + (q / C + 0.5) * ch;
                    double k2 = 1 - Clamp01((s - eatS[q] + seg * 0.4) / (ds * 0.035));
                    if (s < eatS[q] - seg * 0.4) k2 = 1;
                    PlaceQuad(mesh, q, hx, hy, cw / 2 * k2, ch / 2 * k2, 0);
                }
                mesh.Commit(1, 0);

                // A few crumbs fly out of its mouth from the latest bite.
                int last = -1; double lastS = double.MinValue;
                for (int q = 0; q < n; q++) if (eatS[q] <= s && eatS[q] > lastS) { lastS = eatS[q]; last = q; }
                double since = (s - lastS) / ds * a.Duration / 1000;
                for (int k = 0; k < crumbs.Length; k++)
                {
                    if (last < 0 || since > 0.25) { crumbs[k].Visibility = Visibility.Hidden; continue; }
                    double ang = k * Math.PI * 2 / crumbs.Length + last;
                    double cxq = r.Left + (last % C + 0.5) * cw, cyq = r.Top + (last / C + 0.5) * ch;
                    At(crumbs[k], cxq + Math.Cos(ang) * since * 500, cyq + Math.Sin(ang) * since * 500 + 900 * since * since, 1, 1 - since / 0.25, ang * 50);
                }
            };
        }

        const string WastedHlsl = @"
sampler2D input : register(s0);
float progress : register(c0);
float width : register(c1);
float height : register(c2);
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float t = progress;
    float k = smoothstep(0.0, 0.3, t);
    float4 c = tex2D(input, uv);
    float4 c2 = tex2D(input, uv + float2(0.006 * k, 0.003 * k));
    c = lerp(c, c2, 0.35 * k);
    float g = dot(c.rgb, float3(0.3, 0.59, 0.11));
    c.rgb = lerp(c.rgb, float3(g, g, g) * 0.9, k);
    float2 d = uv - 0.5;
    c.rgb *= 1 - k * 0.7 * dot(d, d) * 2.0;
    c.rgb *= 1 - 0.35 * smoothstep(0.3, 0.8, t);
    return c * (1 - smoothstep(0.85, 1.0, t));
}";
    }
}
