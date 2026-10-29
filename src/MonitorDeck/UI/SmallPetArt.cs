using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The bunny, the guinea pig and the hedgehog (original drawings on the same rig as the others):
    ///  - Bunny: long upright ears, a round body with big back feet and a cotton tail. It hops, sits up to look
    ///    about, and does "binkies" (leaping twists) when it's happy.
    ///  - Guinea pig: a long round loaf with no tail, little drooping petal ears and short legs. It waddles,
    ///    stands about sniffing, and "popcorns" (hops straight up) when it's happy.
    ///  - Hedgehog: a dome of quills over a pale face and belly, a pointed snout with a shiny nose, tiny feet.
    ///    It trundles about, sniffs, wiggles when happy, and curls into a spiky ball to sleep.
    /// </summary>
    public static partial class PetArt
    {
        // ---------------- ears ----------------

        /// <summary>A long rabbit ear standing up from its base (tipped back by the angle).</summary>
        static void BunnyEar(Rig r, Point b, double angle, bool far)
        {
            var m = new RotateTransform(angle, b.X, b.Y);
            Point Q(double x, double y) => m.Transform(new Point(b.X + x, b.Y + y));
            var outer = Rig.Tube(new[] { Q(0, 0), Q(0.7, -7), Q(0, -14.5) }, new[] { 2.4, 3.6, 2.0 });
            if (far) { r.Far(outer, PartRole.Ear); return; }
            var inner = Rig.Tube(new[] { Q(0.3, -2), Q(0.9, -7), Q(0.4, -12.6) }, new[] { 0.9, 2.0, 0.9 });
            r.Ear(outer, inner);
        }

        /// <summary>A guinea pig's little drooping petal ear.</summary>
        static void PetalEar(Rig r, Point b, double angle)
        {
            var outer = Rig.Oval(b, 3.9, 2.5, angle);
            var inner = Rig.Oval(new Point(b.X + 0.3, b.Y + 0.4), 2.3, 1.3, angle);
            r.Ear(outer, inner);
        }

        /// <summary>
        /// A hedgehog's coat of quills: a fan of tapering spines over the back of an oval (centre, radii) between two
        /// angles (0° = front, 270° = top), leaning back toward the tail, in two staggered rows, with pale tips.
        /// </summary>
        static void Quills(Rig r, Func<double, double, Point> P, double cx, double cy, double rx, double ry, double a0, double a1, double len)
        {
            var g = new GeometryGroup { FillRule = FillRule.Nonzero };
            // The mat the quills grow from.
            var mat = new StreamGeometry();
            using (var ctx = mat.Open())
            {
                var pts = new List<Point>();
                for (int i = 0; i <= 24; i++)
                {
                    double a = (a0 + (a1 - a0) * i / 24.0) * Math.PI / 180;
                    pts.Add(P(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)));
                }
                pts.Add(P(cx, cy + ry * 0.2));
                ctx.BeginFigure(pts[0], true, true);
                ctx.PolyLineTo(pts.GetRange(1, pts.Count - 1), true, true);
            }
            mat.Freeze();
            g.Children.Add(mat);
            for (int row = 0; row < 2; row++)
            {
                double step = 7.5, off = row * step / 2, l = len * (row == 0 ? 1 : 0.8);
                for (double deg = a0 + off; deg <= a1; deg += step)
                {
                    double a = deg * Math.PI / 180, cs = Math.Cos(a), sn = Math.Sin(a);
                    double k = row == 0 ? 0.92 : 0.78;
                    var b = new Point(cx + rx * k * cs, cy + ry * k * sn);
                    var tip = new Point(cx + (rx + l) * cs - l * 0.55, cy + (ry + l) * sn + l * 0.12);
                    var mid = new Point((b.X + tip.X) / 2 + sn * 0.6, (b.Y + tip.Y) / 2 - cs * 0.6);
                    g.Children.Add(PetLook.Taper(P(b.X, b.Y), P(mid.X, mid.Y), P(tip.X, tip.Y), 2.7, 0.2));
                    var t0 = new Point(b.X + (tip.X - b.X) * 0.62, b.Y + (tip.Y - b.Y) * 0.62);
                    r.QuillTip(P(t0.X, t0.Y), P(tip.X - (tip.X - b.X) * 0.06, tip.Y - (tip.Y - b.Y) * 0.06));
                }
            }
            g.Freeze();
            r.Near(g, PartRole.Spines);
        }

        // ---------------- heads ----------------

        static void SmallHeadSide(Rig r, PetKind k, Point c, double tilt, bool closed, double earsBack = 0, double sniff = 0)
        {
            var m = new RotateTransform(tilt, c.X, c.Y);
            Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
            switch (k)
            {
                case PetKind.Bunny:
                    BunnyEar(r, P(-4, -7), tilt - 16 - earsBack, far: true);
                    r.Near(Rig.Tube(new[] { P(-5.5, 0.5), P(0, -1), P(6, 1.6) }, new[] { 8.6, 9.4, 6.0 }), PartRole.Head);
                    r.Near(Rig.Oval(P(5.6, 3.6), 4.6, 3.8, tilt), PartRole.Muzzle);
                    BunnyEar(r, P(-1.2, -7.6), tilt - 6 - earsBack, far: false);
                    r.Nose(Rig.NoseAt(P(10.4, 2.0 + sniff * 0.3), 1.1, tilt));
                    r.Mouth(P(10.2, 2.8), 0.7, tilt + 8, false);
                    r.Blush(P(4.2, 3.4), 2.8, 1.7);
                    for (int i = 0; i < 3; i++) r.Whisker(P(8.5, 3 + i * 0.7), P(19 + i, 0.5 + i * 3 + sniff * (1 + i * 0.4)));
                    r.Eyes.Add(new Eye { At = P(2.8, -1.6), Size = 3.0, Angle = tilt, Closed = closed, Round = true });
                    break;
                case PetKind.GuineaPig:
                    r.Near(Rig.Tube(new[] { P(-6, 0.5), P(0.5, -0.6), P(7, 2) }, new[] { 9.2, 9.2, 5.8 }), PartRole.Head);
                    r.Near(Rig.Oval(P(6.2, 3.4), 4.8, 4.0, tilt), PartRole.Muzzle);
                    PetalEar(r, P(-3.4, -7.2), tilt - 25 - earsBack);
                    r.Nose(Rig.NoseAt(P(11.2, 2.0 + sniff * 0.3), 1.2, tilt));
                    r.Mouth(P(11, 2.9), 0.7, tilt + 8, false);
                    r.Blush(P(4, 3.6), 2.8, 1.7);
                    for (int i = 0; i < 3; i++) r.Whisker(P(9, 3 + i * 0.7), P(18 + i, 0.8 + i * 2.8 + sniff * (1 + i * 0.4)));
                    r.Eyes.Add(new Eye { At = P(2.6, -2.2), Size = 2.6, Angle = tilt, Closed = closed, Round = true });
                    break;
                default: // hedgehog: a pointed snout with a big shiny nose
                    r.Near(Rig.Tube(new[] { P(-4.5, 0), P(3, 1.4), P(11, 3.4) }, new[] { 7.4, 5.6, 1.9 }), PartRole.Head);
                    RodentEar(r, P(-1.4, -5.6), 2.4, 2.2, tilt - 10 - earsBack);
                    r.Nose(Rig.NoseAt(P(12.4, 3.2 + sniff * 0.3), 1.7, tilt));
                    r.Mouth(P(11.6, 4.6), 0.6, tilt + 14, false);
                    for (int i = 0; i < 2; i++) r.Whisker(P(10, 4 + i * 0.7), P(16 + i, 3 + i * 2.4 + sniff));
                    r.Eyes.Add(new Eye { At = P(2.8, -0.6), Size = 2.0, Angle = tilt, Closed = closed, Round = true });
                    break;
            }
        }

        static void SmallHeadFront(Rig r, PetKind k, Point c, double tilt, bool closed, double sniff = 0, double flick = 0)
        {
            var m = new RotateTransform(tilt, c.X, c.Y);
            Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
            switch (k)
            {
                case PetKind.Bunny:
                    BunnyEar(r, P(-3.4, -7.6), tilt - 10, far: false);
                    BunnyEar(r, P(3.4, -7.6), tilt + 10 + flick, far: false);
                    r.Near(Rig.Tube(new[] { P(-5.5, 0.5), P(0, -0.6), P(5.5, 0.5) }, new[] { 9.0, 9.6, 9.0 }), PartRole.Head);
                    r.Near(Rig.Oval(P(-2.6, 4.4), 3.8, 3.2, tilt), PartRole.Muzzle);
                    r.Near(Rig.Oval(P(2.6, 4.4), 3.8, 3.2, tilt), PartRole.Muzzle);
                    r.Nose(Rig.NoseAt(P(0, 2.6 + sniff * 0.35), 1.1, tilt));
                    r.Mouth(P(0, 3.4 + sniff * 0.2), 0.75, tilt, true);
                    r.Blush(P(-6, 3.2), 2.6, 1.6); r.Blush(P(6, 3.2), 2.6, 1.6);
                    for (int side = -1; side <= 1; side += 2)
                        for (int i = 0; i < 3; i++) r.Whisker(P(side * 3, 4 + i * 0.6), P(side * (16 + i), 1 + i * 3 + sniff * (1 + i * 0.5)));
                    r.Eyes.Add(new Eye { At = P(-4.9, -1.6), Size = 2.9, Angle = tilt, Closed = closed, Round = true });
                    r.Eyes.Add(new Eye { At = P(4.9, -1.6), Size = 2.9, Angle = tilt, Closed = closed, Round = true });
                    break;
                case PetKind.GuineaPig:
                    r.Near(Rig.Tube(new[] { P(-5.5, 0.5), P(0, -0.8), P(5.5, 0.5) }, new[] { 9.4, 10, 9.4 }), PartRole.Head);
                    PetalEar(r, P(-8.2, -5.2), tilt - 35);
                    PetalEar(r, P(8.2, -5.2), tilt + 35 + flick);
                    r.Near(Rig.Oval(P(0, 4.4), 5.2, 4.0, tilt), PartRole.Muzzle);
                    r.Nose(Rig.NoseAt(P(0, 2.8 + sniff * 0.35), 1.2, tilt));
                    r.Mouth(P(0, 3.6 + sniff * 0.2), 0.75, tilt, true);
                    r.Blush(P(-6.2, 3.6), 2.6, 1.6); r.Blush(P(6.2, 3.6), 2.6, 1.6);
                    for (int side = -1; side <= 1; side += 2)
                        for (int i = 0; i < 3; i++) r.Whisker(P(side * 3, 4 + i * 0.6), P(side * (15 + i), 1.6 + i * 2.8 + sniff * (1 + i * 0.5)));
                    r.Eyes.Add(new Eye { At = P(-4.6, -2), Size = 2.5, Angle = tilt, Closed = closed, Round = true });
                    r.Eyes.Add(new Eye { At = P(4.6, -2), Size = 2.5, Angle = tilt, Closed = closed, Round = true });
                    break;
                default: // hedgehog
                    RodentEar(r, P(-5.8, -5.2), 2.4, 2.2, tilt - 20);
                    RodentEar(r, P(5.8, -5.2), 2.4, 2.2, tilt + 20 + flick);
                    r.Near(Rig.Oval(P(0, 0), 7.6, 7.0, tilt), PartRole.Head);
                    r.Near(Rig.Oval(P(0, 4.0), 3.2, 3.4, tilt), PartRole.Muzzle);
                    r.Nose(Rig.NoseAt(P(0, 5.6 + sniff * 0.3), 1.6, tilt));
                    for (int side = -1; side <= 1; side += 2) r.Whisker(P(side * 2, 6), P(side * 9, 5 + sniff));
                    r.Eyes.Add(new Eye { At = P(-3.2, -0.8), Size = 1.9, Angle = tilt, Closed = closed, Round = true });
                    r.Eyes.Add(new Eye { At = P(3.2, -0.8), Size = 1.9, Angle = tilt, Closed = closed, Round = true });
                    break;
            }
        }

        // ---------------- poses ----------------

        static void SmallPose(Rig r, PetKind k, Anim a, double u)
        {
            switch (a)
            {
                case Anim.Walk: SmallWalk(r, k, u, 0, 0); break;
                case Anim.Crouch: SmallWalk(r, k, 0.0, -3, S(u) * 1.4); break;
                case Anim.Land: SmallWalk(r, k, 0.0, -3 * (1 - u), 0); break;
                case Anim.Stretch: SmallStretch(r, k, u); break;
                case Anim.Groom: SmallSit(r, k, u, RodentSit.Groom); break;
                case Anim.Purr: SmallSit(r, k, u, RodentSit.Happy); break;
                case Anim.Kick: SmallSit(r, k, u, RodentSit.Nibble); break;
                case Anim.Sleep: SmallSleep(r, k, u); break;
                case Anim.Leap: SmallWalk(r, k, k == PetKind.Bunny ? 0.25 : 0.3, k == PetKind.Bunny ? -10 : 0, 0); break; // the hop's airborne moment
                case Anim.Climb:
                case Anim.Held: SmallHeld(r, k, u); break;
                default: SmallSit(r, k, u, RodentSit.Idle); break; // Sit, Swat
            }
        }

        /// <summary>A foot's place in a little stepping cycle: planted and pushing back, then lifted and swung forward.</summary>
        static Point Step(double u, double baseX, double phase, double stride, double lift)
        {
            double s = ((u + phase) % 1 + 1) % 1;
            if (s < 0.55) return new Point(baseX + stride * (0.5 - s / 0.55), -1);
            double q = (s - 0.55) / 0.45;
            return new Point(baseX + stride * (-0.5 + q), -1 - Math.Sin(Math.PI * q) * lift);
        }

        static void SmallWalk(Rig r, PetKind k, double u, double low, double wiggle)
        {
            switch (k)
            {
                case PetKind.Bunny:
                {
                    // A hop: big back feet push off and trail, front paws reach, the body stretches in the air and squashes
                    // on landing, ears and cotton tail lag behind.
                    double air = Math.Max(0, Math.Sin(2 * Math.PI * u)), ground = Math.Max(0, -Math.Sin(2 * Math.PI * u));
                    double lag = Math.Max(0, Math.Sin(2 * Math.PI * (u - 0.12)));
                    var f = new Frame { Lift = air * 10 + low, Cx = -2, Sx = 1 + air * 0.12 - ground * 0.03, Sy = 1 - air * 0.04 - ground * 0.07 };
                    r.Far(Rig.Oval(f.P(-9 - air * 6, -1 + air * 3), 7, 2.3, air * -25), PartRole.Leg);
                    r.Far(Rig.Oval(f.P(11 + air * 5, -1 + air), 2.4, 1.8), PartRole.Leg);
                    r.Near(Rig.Tube(new[] { f.P(-16 + wiggle, -11), f.P(-5, -15), f.P(7, -13), f.P(12, -16) }, new[] { 12.0, 12.5, 10, 7.5 }));
                    r.Near(Rig.Oval(f.P(-10 + wiggle, -8), 8, 7.5), PartRole.Leg); // haunch
                    r.Near(Rig.Oval(f.P(-23 + wiggle, -14 + lag * 2), 3.8, 3.6), PartRole.Muzzle); // cotton tail
                    r.Near(Rig.Oval(f.P(-5 - air * 6, -1 + air * 3), 7.5, 2.4, air * -25), PartRole.Leg);
                    r.Near(Rig.Oval(f.P(13 + air * 5, -1 + air), 2.6, 1.9), PartRole.Leg);
                    SmallHeadSide(r, k, f.P(17, -22 + ground * 1.2), -4 + air * 5, false, lag * 22);
                    break;
                }
                case PetKind.GuineaPig:
                {
                    // A waddle: short legs stepping in diagonal pairs under a long body that rolls a little.
                    double bob = (1 - Math.Cos(4 * Math.PI * u)) * 0.6, roll = S(2 * u) * 0.6;
                    var f = new Frame { Lift = bob + low, Sx = 1 + bob * 0.02, Sy = 1 - bob * 0.03 };
                    r.Far(Rig.Oval(Step(u, -9, 0.5, 7, 2), 3.0, 1.7), PartRole.Leg);
                    r.Far(Rig.Oval(Step(u, 9, 0.0, 7, 2), 2.6, 1.6), PartRole.Leg);
                    r.Near(Rig.Tube(new[] { f.P(-15 + wiggle, -9), f.P(-4, -12.5 + roll), f.P(8, -11.5) }, new[] { 9.5, 11.5, 9.5 }));
                    r.Near(Rig.Oval(Step(u, -9, 0.0, 7, 2), 3.2, 1.8), PartRole.Leg);
                    r.Near(Rig.Oval(Step(u, 9, 0.5, 7, 2), 2.8, 1.7), PartRole.Leg);
                    SmallHeadSide(r, k, f.P(15, -12 + S(4 * u + 0.3) * 0.5), -3 + S(4 * u) * 1.5, false, 0, S(8 * u) * 0.4);
                    break;
                }
                default:
                {
                    // A trundle: tiny feet pattering under the dome of quills, the snout bobbing as it goes.
                    double bob = (1 - Math.Cos(4 * Math.PI * u)) * 0.5;
                    var f = new Frame { Lift = bob + low };
                    r.Far(Rig.Oval(Step(u, -7, 0.5, 6, 1.8), 2.4, 1.5), PartRole.Leg);
                    r.Far(Rig.Oval(Step(u, 7, 0.0, 6, 1.8), 2.2, 1.4), PartRole.Leg);
                    r.Near(Rig.Tube(new[] { f.P(-11 + wiggle, -6.5), f.P(-1, -9), f.P(8, -6.5) }, new[] { 7.5, 9.0, 6.5 }));
                    Quills(r, f.P, -1.5 + wiggle * 0.5, -8, 13, 11, 172, 342, 7);
                    r.Near(Rig.Oval(Step(u, -7, 0.0, 6, 1.8), 2.6, 1.6), PartRole.Leg);
                    r.Near(Rig.Oval(Step(u, 7, 0.5, 6, 1.8), 2.4, 1.5), PartRole.Leg);
                    SmallHeadSide(r, k, f.P(11, -6.5 + S(4 * u + 0.3) * 0.4), -2 + S(4 * u) * 1.5, false, 0, S(8 * u) * 0.5);
                    break;
                }
            }
        }

        static void SmallStretch(Rig r, PetKind k, double u)
        {
            double e = Math.Sin(Math.PI * Math.Min(1, u * 1.15));
            if (k == PetKind.Bunny)
            {
                // Long and low, front paws pushed forward, ears laid back.
                r.Near(Rig.Tube(new[] { new Point(-16, -11 - 2 * e), new Point(-4, -12 - e), new Point(8, -9 + 3 * e), new Point(14 + 3 * e, -8 + 4 * e) }, new[] { 11.5, 12.0, 9.5, 7.0 }));
                r.Near(Rig.Oval(new Point(-10, -8), 8, 7.5), PartRole.Leg);
                r.Near(Rig.Oval(new Point(-23, -14), 3.8, 3.6), PartRole.Muzzle);
                r.Near(Rig.Oval(new Point(-6, -1), 7.5, 2.4), PartRole.Leg);
                r.Near(Rig.Oval(new Point(16 + 8 * e, -1), 2.8, 1.9), PartRole.Leg);
                SmallHeadSide(r, k, new Point(19 + 5 * e, -18 + 8 * e), 8 * e, e > 0.55, 40 * e);
                return;
            }
            SmallWalk(r, k, 0.0, -2 * e, 0);
        }

        /// <summary>Resting: the bunny sits up tall; the guinea pig and hedgehog stand about. Also grooming, happy and nibbling.</summary>
        static void SmallSit(Rig r, PetKind k, double u, RodentSit mode)
        {
            double burst = Bump(u, 0.25, 0.12) + Bump(u, 0.7, 0.1);
            double sniff = mode == RodentSit.Idle ? Math.Sin(u * 2 * Math.PI * 9) * burst : 0;
            double curious = mode == RodentSit.Idle ? Bump(u, 0.48, 0.1) * 9 : 0;
            double flick = Bump(u, 0.88, 0.03) * 20;
            double breath = 1 + S(u) * 0.02;
            if (k == PetKind.Bunny)
            {
                var f = new Frame { Cx = 0, Cy = -16 };
                if (mode == RodentSit.Happy) { f.Lift = Math.Abs(S(u * 0.5)) * 15; f.Twist = S(u * 0.5) * 16; } // binky
                r.Far(Rig.Oval(f.P(1, -1.5), 7, 2.3), PartRole.Leg);
                r.Near(Rig.Oval(f.P(-15, -6), 3.8, 3.6), PartRole.Muzzle); // cotton tail
                r.Near(Rig.Tube(new[] { f.P(-5, -7), f.P(-2, -18), f.P(1.5, -27) }, new[] { 12.5 * breath, 11 * breath, 8.5 }));
                r.Near(Rig.Oval(f.P(-4, -9), 9, 8.5), PartRole.Leg);
                r.Near(Rig.Oval(f.P(4, -1.5), 7.5, 2.4), PartRole.Leg);
                const double z = 1.2;
                Point Q(double x, double y) => f.P(x * z, y * z);
                switch (mode)
                {
                    case RodentSit.Groom:
                    {
                        double rub = S(u * 2) * 2;
                        r.Near(Rig.Oval(Q(6, -24 + rub), 2.6, 2.2), PartRole.Leg);
                        r.Near(Rig.Oval(Q(5, -26 - rub), 2.6, 2.2), PartRole.Leg);
                        SmallHeadSide(r, k, Q(3, -26), 18, true, 10);
                        break;
                    }
                    case RodentSit.Nibble:
                    {
                        double chew = S(u) * 1.2;
                        r.Near(Rig.Oval(Q(11, -15), 2.6, 2.2), PartRole.Leg);
                        r.Near(Rig.Oval(Q(10, -17), 2.6, 2.2), PartRole.Leg);
                        SmallHeadSide(r, k, Q(6 + chew * 0.4, -24 + chew), 14, false);
                        break;
                    }
                    default:
                        r.Near(Rig.Oval(Q(6, -14 + sniff * 0.3), 2.4, 2.1), PartRole.Leg);
                        r.Near(Rig.Oval(Q(5, -16 + sniff * 0.3), 2.4, 2.1), PartRole.Leg);
                        SmallHeadFront(r, k, Q(2, -26 + sniff * 0.25), S(u) * 2 + curious, mode == RodentSit.Happy, sniff, flick);
                        break;
                }
                return;
            }

            // Guinea pig and hedgehog: standing still, breathing, sniffing about.
            bool pig = k == PetKind.GuineaPig;
            var g = new Frame { Cx = 0, Cy = -10, Sy = breath };
            if (mode == RodentSit.Happy)
            {
                if (pig) { g.Lift = Math.Abs(S(u * 0.5)) * 12; g.Twist = S(u * 0.5) * 10; } // popcorn
                else { g.Lift = Math.Abs(S(u)) * 2.5; g.Twist = S(u) * 6; } // a happy wiggle
            }
            if (pig)
            {
                r.Far(Rig.Oval(g.P(-9, -1), 3.0, 1.7), PartRole.Leg);
                r.Far(Rig.Oval(g.P(10, -1), 2.6, 1.6), PartRole.Leg);
                r.Near(Rig.Tube(new[] { g.P(-15, -9), g.P(-4, -12.5), g.P(8, -11.5) }, new[] { 9.5, 11.5, 9.5 }));
                r.Near(Rig.Oval(g.P(-8, -1), 3.2, 1.8), PartRole.Leg);
            }
            else
            {
                r.Far(Rig.Oval(g.P(-7, -1), 2.4, 1.5), PartRole.Leg);
                r.Far(Rig.Oval(g.P(7.5, -1), 2.2, 1.4), PartRole.Leg);
                r.Near(Rig.Tube(new[] { g.P(-11, -6.5), g.P(-1, -9), g.P(8, -6.5) }, new[] { 7.5, 9.0, 6.5 }));
                Quills(r, g.P, -1.5, -8, 13, 11, 172, 342, 7 + (mode == RodentSit.Happy ? 1.5 : 0));
                r.Near(Rig.Oval(g.P(-6, -1), 2.6, 1.6), PartRole.Leg);
            }
            Point head = pig ? g.P(15, -12) : g.P(11, -6.5);
            switch (mode)
            {
                case RodentSit.Groom:
                    // Washing its face with a front paw.
                    r.Near(Rig.Oval(new Point(head.X + 3, head.Y + 3 + S(u * 2) * 1.2), pig ? 2.6 : 2.2, pig ? 2.2 : 1.8), PartRole.Leg);
                    SmallHeadSide(r, k, new Point(head.X, head.Y + 1), 18, true);
                    break;
                case RodentSit.Nibble:
                {
                    double chew = S(u) * 1.0;
                    r.Near(Rig.Oval(g.P(pig ? 11 : 8.5, -1), pig ? 2.8 : 2.4, pig ? 1.7 : 1.5), PartRole.Leg);
                    SmallHeadSide(r, k, new Point(head.X + 1, head.Y + 2 + chew), 16, false);
                    break;
                }
                case RodentSit.Happy:
                    r.Near(Rig.Oval(g.P(pig ? 11 : 8.5, -1), pig ? 2.8 : 2.4, pig ? 1.7 : 1.5), PartRole.Leg);
                    SmallHeadSide(r, k, head, -8, true);
                    break;
                default:
                    r.Near(Rig.Oval(g.P(pig ? 11 : 8.5, -1), pig ? 2.8 : 2.4, pig ? 1.7 : 1.5), PartRole.Leg);
                    SmallHeadSide(r, k, new Point(head.X, head.Y + sniff * 0.25), -2 - curious * 0.6, false, flick * 0.5, sniff);
                    break;
            }
        }

        static void SmallSleep(Rig r, PetKind k, double u)
        {
            double b = 1 + S(u) * 0.045;
            switch (k)
            {
                case PetKind.Bunny:
                    // A loaf, ears laid flat along its back.
                    r.Near(Rig.Oval(new Point(-1, -10 * b), 16, 10 * b));
                    r.Near(Rig.Oval(new Point(-16, -8), 3.6, 3.4), PartRole.Muzzle);
                    SmallHeadSide(r, k, new Point(11, -11), 10, true, 72);
                    break;
                case PetKind.GuineaPig:
                    r.Near(Rig.Oval(new Point(-1, -9 * b), 15, 9 * b));
                    SmallHeadSide(r, k, new Point(11, -9), 8, true);
                    break;
                default:
                    // Curled into a spiky ball, just the tip of the nose showing.
                    r.Near(Rig.Oval(new Point(0, -9 * b), 10, 8.5 * b));
                    Quills(r, (x, y) => new Point(x, y), 0, -9 * b, 9.2, 8 * b, 150, 400, 5.5);
                    r.Nose(Rig.NoseAt(new Point(9.4, -3.6), 1.4, 20));
                    break;
            }
        }

        /// <summary>Held up (or the rare climb): hanging from your pointer, feet dangling, looking at you.</summary>
        static void SmallHeld(Rig r, PetKind k, double u)
        {
            double sw = S(u) * 3;
            switch (k)
            {
                case PetKind.Bunny:
                    r.Near(Rig.Oval(new Point(-sw * 0.3, -4), 3.4, 3.2), PartRole.Muzzle);
                    r.Near(Rig.Oval(new Point(0, -24), 11, 15));
                    r.Near(Rig.Oval(new Point(-5 - sw * 0.2, -6), 2.6, 6.5), PartRole.Leg);
                    r.Near(Rig.Oval(new Point(5 - sw * 0.2, -6), 2.6, 6.5), PartRole.Leg);
                    SmallHeadFront(r, k, new Point(0, -42), sw, false);
                    break;
                case PetKind.GuineaPig:
                    r.Near(Rig.Oval(new Point(0, -22), 11, 14));
                    r.Near(Rig.Oval(new Point(-4.5 - sw * 0.2, -8), 2.2, 3.0), PartRole.Leg);
                    r.Near(Rig.Oval(new Point(4.5 - sw * 0.2, -8), 2.2, 3.0), PartRole.Leg);
                    SmallHeadFront(r, k, new Point(0, -38), sw, false);
                    break;
                default:
                    r.Near(Rig.Oval(new Point(0, -18), 8.5, 11));
                    Quills(r, (x, y) => new Point(x, y), 0, -20, 9, 11.5, 160, 380, 5);
                    r.Near(Rig.Oval(new Point(-3.5 - sw * 0.2, -7), 1.8, 2.6), PartRole.Leg);
                    r.Near(Rig.Oval(new Point(3.5 - sw * 0.2, -7), 1.8, 2.6), PartRole.Leg);
                    SmallHeadFront(r, k, new Point(0, -24), sw, false);
                    break;
            }
        }
    }
}
