using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The chinchilla and the hamster (original drawings on the same rig as the cat), and picture pets.
    ///  - Chinchilla: a round, soft body with a big rump, very large round ears, a long bushy tail, big dark bead
    ///    eyes and long whiskers. It hops rather than walks, and when it's happy it does "popcorn" — springing up
    ///    with a twist.
    ///  - Hamster: a round little body, small round ears, chubby cheek pouches and tiny feet. It scurries, and when
    ///    it's happy it wiggles and bounces on the spot.
    /// Both sit up on their back legs with their paws together, wash their faces, curl up to sleep, and nibble the
    /// pointer when they catch it.
    /// </summary>
    public static partial class PetArt
    {
        // ---------------- heads ----------------

        static void RodentEar(Rig r, Point c, double rx, double ry, double angle)
        {
            var outer = Rig.Oval(c, rx, ry, angle);
            var inner = Rig.Oval(new Point(c.X + 0.3, c.Y + 0.5), rx * 0.6, ry * 0.66, angle);
            r.Ear(outer, inner);
        }

        static void RodentHeadSide(Rig r, PetKind k, Point c, double tilt, bool closed, double earsBack = 0, double sniff = 0)
        {
            var m = new RotateTransform(tilt, c.X, c.Y);
            Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
            if (k == PetKind.Chinchilla)
            {
                r.Far(Rig.Oval(P(-5.5, -11), 6, 7.2, tilt - 16 - earsBack), PartRole.Ear);
                r.Near(Rig.Tube(new[] { P(-6, 0.5), P(0, -1), P(6.5, 1.8) }, new[] { 9.4, 10, 6.4 }), PartRole.Head);
                r.Near(Rig.Oval(P(5, 3.6), 5.4, 4.2, tilt), PartRole.Muzzle);
                RodentEar(r, P(-1.5, -11.5), 6.4, 7.6, tilt + 6 - earsBack);
                r.Nose(Rig.NoseAt(P(11.2, 2.2 + sniff * 0.3), 1.3, tilt));
                r.Mouth(P(11, 3.0), 0.8, tilt + 8, false);
                r.Blush(P(4.5, 3.4), 3.0, 1.8);
                for (int i = 0; i < 4; i++) r.Whisker(P(9, 3.4 + i * 0.8), P(24 + i, -1 + i * 3.6 + sniff * (1 + i * 0.4)));
                r.Eyes.Add(new Eye { At = P(3.2, -1.8), Size = 3.2, Angle = tilt, Closed = closed, Round = true });
            }
            else
            {
                r.Near(Rig.Tube(new[] { P(-5, 0.5), P(0.5, -0.8), P(6, 1.6) }, new[] { 8.4, 8.8, 5.8 }), PartRole.Head);
                r.Near(Rig.Oval(P(1.5, 3.6), 6.4, 5.4, tilt), PartRole.Muzzle); // cheek pouch (paler, like the chin)
                RodentEar(r, P(-3.2, -7.6), 3.5, 3.4, tilt - 10 - earsBack);
                r.Nose(Rig.NoseAt(P(9.6, 1.6 + sniff * 0.3), 1.1, tilt));
                r.Mouth(P(9.4, 2.4), 0.7, tilt + 8, false);
                r.Blush(P(2.5, 3.6), 2.8, 1.8);
                for (int i = 0; i < 3; i++) r.Whisker(P(8, 2.6 + i * 0.7), P(16.5 + i, 0.4 + i * 2.6 + sniff * (1 + i * 0.4)));
                r.Eyes.Add(new Eye { At = P(2.6, -2), Size = 2.4, Angle = tilt, Closed = closed, Round = true });
            }
        }

        static void RodentHeadFront(Rig r, PetKind k, Point c, double tilt, bool closed, double sniff = 0, double flick = 0)
        {
            var m = new RotateTransform(tilt, c.X, c.Y);
            Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
            if (k == PetKind.Chinchilla)
            {
                RodentEar(r, P(-7, -11.5), 6.2, 7.4, tilt - 18);
                RodentEar(r, P(7, -11.5), 6.2, 7.4, tilt + 18 + flick);
                r.Near(Rig.Tube(new[] { P(-6, 1), P(0, -0.5), P(6, 1) }, new[] { 9.6, 10, 9.6 }), PartRole.Head);
                r.Near(Rig.Oval(P(0, 4.6), 5, 3.6, tilt), PartRole.Muzzle);
                r.Nose(Rig.NoseAt(P(0, 2.6 + sniff * 0.35), 1.3, tilt));
                r.Mouth(P(0, 3.4 + sniff * 0.2), 0.8, tilt, true);
                r.Blush(P(-6, 3.4), 2.6, 1.6); r.Blush(P(6, 3.4), 2.6, 1.6);
                for (int side = -1; side <= 1; side += 2)
                    for (int i = 0; i < 4; i++) r.Whisker(P(side * 3, 4 + i * 0.6), P(side * (19 + i), 0 + i * 3.4 + sniff * (1 + i * 0.5)));
                r.Eyes.Add(new Eye { At = P(-4.7, -1.6), Size = 3.0, Angle = tilt, Closed = closed, Round = true });
                r.Eyes.Add(new Eye { At = P(4.7, -1.6), Size = 3.0, Angle = tilt, Closed = closed, Round = true });
            }
            else
            {
                RodentEar(r, P(-6.2, -7.6), 3.5, 3.4, tilt - 12);
                RodentEar(r, P(6.2, -7.6), 3.5, 3.4, tilt + 12 + flick);
                r.Near(Rig.Tube(new[] { P(-6, 1), P(0, -0.5), P(6, 1) }, new[] { 8.6, 9, 8.6 }), PartRole.Head);
                r.Near(Rig.Oval(P(-6.6, 3.6), 5, 4.4, tilt), PartRole.Muzzle); // cheeks
                r.Near(Rig.Oval(P(6.6, 3.6), 5, 4.4, tilt), PartRole.Muzzle);
                r.Near(Rig.Oval(P(0, 4), 3.6, 2.8, tilt), PartRole.Muzzle);
                r.Nose(Rig.NoseAt(P(0, 2.4 + sniff * 0.35), 1.1, tilt));
                r.Mouth(P(0, 3.1 + sniff * 0.2), 0.7, tilt, true);
                r.Blush(P(-6.4, 3.8), 2.6, 1.6); r.Blush(P(6.4, 3.8), 2.6, 1.6);
                for (int side = -1; side <= 1; side += 2)
                    for (int i = 0; i < 3; i++) r.Whisker(P(side * 3, 3.6 + i * 0.6), P(side * (15 + i), 1.4 + i * 2.8 + sniff * (1 + i * 0.5)));
                r.Eyes.Add(new Eye { At = P(-3.7, -1.8), Size = 2.3, Angle = tilt, Closed = closed, Round = true });
                r.Eyes.Add(new Eye { At = P(3.7, -1.8), Size = 2.3, Angle = tilt, Closed = closed, Round = true });
            }
        }

        // ---------------- bodies ----------------

        /// <summary>Points in a pose, lifted (hops) and turned (popcorn twist) about a centre.</summary>
        sealed class Frame
        {
            public double Lift, Twist, Cx, Cy, Sx = 1, Sy = 1;
            public Point P(double x, double y)
            {
                x = Cx + (x - Cx) * Sx; y *= Sy; // stretch long in the air, squash on the ground
                y -= Lift;
                if (Twist == 0) return new Point(x, y);
                double a = Twist * Math.PI / 180, cs = Math.Cos(a), sn = Math.Sin(a), dx = x - Cx, dy = y - (Cy - Lift);
                return new Point(Cx + dx * cs - dy * sn, Cy - Lift + dx * sn + dy * cs);
            }
        }

        enum RodentSit { Idle, Groom, Happy, Nibble }

        static void RodentPose(Rig r, PetKind k, Anim a, double u)
        {
            switch (a)
            {
                case Anim.Walk: RodentWalk(r, k, u, 0, 0); break;
                case Anim.Crouch: RodentWalk(r, k, 0.0, -3, S(u) * 1.4); break;
                case Anim.Land: RodentWalk(r, k, 0.0, -3 * (1 - u), 0); break;
                case Anim.Stretch: RodentStretch(r, k, u); break;
                case Anim.Groom: RodentSitUp(r, k, u, RodentSit.Groom); break;
                case Anim.Purr: RodentSitUp(r, k, u, RodentSit.Happy); break;
                case Anim.Kick: RodentSitUp(r, k, u, RodentSit.Nibble); break;
                case Anim.Sleep: RodentSleep(r, k, u); break;
                case Anim.Leap: RodentLeap(r, k, u); break;
                case Anim.Climb: RodentClimb(r, k, u); break;
                case Anim.Held: RodentHeld(r, k, u); break;
                default: RodentSitUp(r, k, u, RodentSit.Idle); break; // Sit, Swat
            }
        }

        /// <summary>Chinchilla: a hop (the whole body springs up and lands); hamster: a quick scurry. Also used low for crouching.</summary>
        static void RodentWalk(Rig r, PetKind k, double u, double low, double wiggle)
        {
            if (k == PetKind.Chinchilla)
            {
                // A walk: four feet stepping in diagonal pairs — the long back feet lift and tip their toes, the little
                // front paws patter — the haunch rocking with the back legs, the round body bobbing gently, the bushy
                // tail held up and swaying, the head nodding along.
                double bob = (1 - Math.Cos(4 * Math.PI * u)) * 0.7, sway = S(u) * 1.6, nod = S(2 * u + 0.3);
                var f = new Frame { Lift = bob + low, Cx = -2, Sy = 1 - bob * 0.02 };
                Point hindFar = Step(u, -7, 0.5, 11, 2.6), foreFar = Step(u, 12, 0.0, 9, 2.2);
                Point hindNear = Step(u, -5, 0.0, 11, 2.6), foreNear = Step(u, 14, 0.5, 9, 2.2);
                static double Toe(Point p) => -(p.Y + 1) * 9; // a lifted back foot tips its toe down
                r.Far(Rig.Oval(hindFar, 6.5, 2.4, Toe(hindFar)), PartRole.Leg);
                r.Far(Rig.Oval(foreFar, 2.6, 1.9), PartRole.Leg);
                r.Tail(new[] { f.P(-21 + wiggle, -14), f.P(-29, -20), f.P(-33 + sway * 0.4, -29 + sway * 0.3), f.P(-31 + sway, -37 + sway * 0.4) }, false, new[] { 5.0, 6.4, 6.8, 5.4 });
                r.Near(Rig.Tube(new[] { f.P(-17 + wiggle, -12), f.P(-5, -16), f.P(7, -14), f.P(12, -17) }, new[] { 12.5, 13.5, 11, 8 }));
                double rock = (hindNear.X + 5) * 0.22;
                r.Near(Rig.Oval(f.P(-11 + wiggle + rock, -8 + (hindNear.Y + 1) * 0.3), 8, 7), PartRole.Leg); // haunch, rocking with the back leg
                r.Near(Rig.Oval(hindNear, 7, 2.5, Toe(hindNear)), PartRole.Leg);
                r.Near(Rig.Oval(foreNear, 2.8, 2), PartRole.Leg);
                RodentHeadSide(r, k, f.P(17, -23 + nod * 0.6), -3 + nod * 1.4, false, 0, S(6 * u) * 0.4);
            }
            else
            {
                // A scurry: quick little steps in diagonal pairs, each foot lifting as it swings forward, the round
                // body bobbing twice a step and the head nodding along.
                Point Foot(double baseX, double phase, double ry)
                {
                    double s = (u + phase) % 1, stride = 8;
                    if (s < 0.55) return new Point(baseX + stride * (0.5 - s / 0.55), -1 - low * 0);
                    double q = (s - 0.55) / 0.45;
                    return new Point(baseX + stride * (-0.5 + q), -1 - Math.Sin(Math.PI * q) * 2.6);
                }
                double bob = (1 - Math.Cos(4 * Math.PI * u)) * 0.8;
                var f = new Frame { Lift = bob + low, Cx = 0, Sy = 1 - bob * 0.025, Sx = 1 + bob * 0.02 };
                r.Far(Rig.Oval(Foot(-8, 0.5, 1.8), 3.2, 1.8), PartRole.Leg);
                r.Far(Rig.Oval(Foot(9, 0.0, 1.6), 2.6, 1.6), PartRole.Leg);
                r.Near(Rig.Oval(f.P(-15 + wiggle, -8 + S(2 * u) * 0.6), 2.4, 2), PartRole.Tail);
                r.Near(Rig.Tube(new[] { f.P(-11 + wiggle, -9), f.P(-2, -12.5), f.P(8, -11) }, new[] { 9.0, 11, 9 }));
                r.Near(Rig.Oval(Foot(-8, 0.0, 1.9), 3.4, 1.9), PartRole.Leg);
                r.Near(Rig.Oval(Foot(9, 0.5, 1.7), 2.8, 1.7), PartRole.Leg);
                RodentHeadSide(r, k, f.P(13, -13 + S(4 * u + 0.3) * 0.5), -2 + S(4 * u) * 2, false, 0, S(8 * u) * 0.5);
            }
        }

        static void RodentStretch(Rig r, PetKind k, double u)
        {
            double e = Math.Sin(Math.PI * Math.Min(1, u * 1.15)), z = k == PetKind.Chinchilla ? 1.3 : 1;
            Point P(double x, double y) => new Point(x * z, y * z);
            if (k == PetKind.Chinchilla) r.Tail(new[] { P(-17, -13 - 3 * e), P(-23, -19), P(-25, -27 - 3 * e), P(-22, -33 - 3 * e) }, false, new[] { 5.0, 6.4, 6.6, 5.2 });
            else r.Near(Rig.Oval(P(-13, -9 - 2 * e), 2.4, 2), PartRole.Tail);
            r.Near(Rig.Tube(new[] { P(-11, -10 - 2 * e), P(-2, -11 - e), P(8, -9 + 3 * e), P(13, -8 + 4 * e) }, new[] { 9.0 * z, 10 * z, 8.6 * z, 6 * z }));
            r.Near(Rig.Oval(P(-8, -1), 3.4 * z, 1.9 * z), PartRole.Leg);
            r.Near(Rig.Oval(P(14 + 5 * e, -1), 3 * z, 1.8 * z), PartRole.Leg);
            RodentHeadSide(r, k, P(17 + 3 * e, -10 + 5 * e), 6 * e, e > 0.55);
        }

        /// <summary>Sitting up on its back legs: paws together (idle), washing its face, happy (popcorn / wiggle), or nibbling the pointer.</summary>
        static void RodentSitUp(Rig r, PetKind k, double u, RodentSit mode)
        {
            bool chin = k == PetKind.Chinchilla;
            var f = new Frame { Cx = 0, Cy = chin ? -18 : -12 };
            if (mode == RodentSit.Happy)
            {
                f.Lift = chin ? Math.Abs(S(u * 0.5)) * 16 : Math.Abs(S(u)) * 5;
                f.Twist = chin ? S(u * 0.5) * 16 : S(u) * 6;
            }
            double breath = 1 + S(u) * 0.015;
            if (chin)
            {
                r.Tail(new[] { f.P(-12, -6), f.P(-21, -9), f.P(-25, -19 + S(u) * 1.5), f.P(-22, -29 + S(u) * 1.5) }, true, new[] { 5.2, 6.4, 6.6, 5.0 });
                r.Far(Rig.Oval(f.P(1, -1.5), 7, 2.4), PartRole.Leg);
                r.Near(Rig.Tube(new[] { f.P(-5, -7), f.P(-2, -19), f.P(2, -29) }, new[] { 13 * breath, 12 * breath, 9.5 }));
                r.Near(Rig.Oval(f.P(-4, -9), 9, 8), PartRole.Leg);
                r.Near(Rig.Oval(f.P(4, -1.5), 7.5, 2.6), PartRole.Leg);
            }
            else
            {
                r.Far(Rig.Oval(f.P(-1, -1), 3.4, 1.9), PartRole.Leg);
                r.Near(Rig.Tube(new[] { f.P(-3, -6), f.P(-0.5, -12.5), f.P(1.5, -18) }, new[] { 12 * breath, 11.5 * breath, 9 }));
                r.Near(Rig.Oval(f.P(3, -1), 4, 2), PartRole.Leg);
            }
            double z = chin ? 1.25 : 1;
            Point Q(double x, double y) => f.P(x * z, y * z);
            switch (mode)
            {
                case RodentSit.Groom:
                {
                    double rub = S(u * 2) * 2;
                    r.Near(Rig.Oval(Q(6, -24 + rub), 2.6, 2.2), PartRole.Leg);
                    r.Near(Rig.Oval(Q(5, -26 - rub), 2.6, 2.2), PartRole.Leg);
                    RodentHeadSide(r, k, Q(3, -26), 18, true);
                    break;
                }
                case RodentSit.Nibble:
                {
                    double chew = S(u) * 1.2;
                    r.Near(Rig.Oval(Q(11, -15), 2.6, 2.2), PartRole.Leg); // paws holding the prey
                    r.Near(Rig.Oval(Q(10, -17), 2.6, 2.2), PartRole.Leg);
                    RodentHeadSide(r, k, Q(6 + chew * 0.4, -24 + chew), 14, false);
                    break;
                }
                default:
                {
                    // Sniffing the air in little bursts (nose and whiskers quiver), an ear flick, a curious tilt.
                    double burst = Bump(u, 0.25, 0.12) + Bump(u, 0.7, 0.1);
                    double sniff = mode == RodentSit.Happy ? 0 : Math.Sin(u * 2 * Math.PI * 9) * burst;
                    double curious = mode == RodentSit.Happy ? 0 : Bump(u, 0.48, 0.1) * 9;
                    r.Near(Rig.Oval(Q(6, -15 + sniff * 0.3), 2.4, 2.1), PartRole.Leg);
                    r.Near(Rig.Oval(Q(5, -17 + sniff * 0.3), 2.4, 2.1), PartRole.Leg);
                    RodentHeadFront(r, k, Q(2, (chin ? -27 : -25) + sniff * 0.25), S(u) * 2 + curious, mode == RodentSit.Happy, sniff, Bump(u, 0.88, 0.03) * 20);
                    break;
                }
            }
        }

        static void RodentSleep(Rig r, PetKind k, double u)
        {
            double b = 1 + S(u) * 0.045;
            if (k == PetKind.Chinchilla)
            {
                r.Near(Rig.Oval(new Point(0, -11 * b), 17, 11 * b));
                r.Tail(new[] { new Point(-14, -6), new Point(-20, 1), new Point(-8, 3.4), new Point(6, 3.4) }, false, new[] { 5.0, 6.2, 6.2, 4.6 });
                RodentHeadSide(r, k, new Point(12, -12), 16, true, 26);
            }
            else
            {
                r.Near(Rig.Oval(new Point(0, -8.5 * b), 13, 8.5 * b));
                RodentHeadSide(r, k, new Point(8, -9), 14, true, 10);
            }
        }

        static void RodentLeap(Rig r, PetKind k, double u)
        {
            double e = u * 1.25;
            if (k == PetKind.Chinchilla)
            {
                r.Tail(new[] { new Point(-22, -18), new Point(-32, -19), new Point(-40, -22 + e * 4), new Point(-46, -24 + e * 8) }, false, new[] { 5.0, 6.0, 6.0, 4.8 });
                r.Near(Rig.Tube(new[] { new Point(-18, -18), new Point(-4, -20), new Point(10, -19), new Point(15, -22) }, new[] { 11.0, 12.5, 10, 7.5 }));
                r.Near(Rig.Oval(new Point(-24 + e * 8, -10), 7, 2.2, -10 + e * 20), PartRole.Leg);
                r.Near(Rig.Oval(new Point(19, -13 + e * 6), 2.6, 2), PartRole.Leg);
                RodentHeadSide(r, k, new Point(20, -27), -4 + e * 10, false, 14);
            }
            else
            {
                r.Near(Rig.Oval(new Point(-15, -12), 2.4, 2), PartRole.Tail);
                r.Near(Rig.Tube(new[] { new Point(-12, -13), new Point(-2, -15), new Point(8, -14) }, new[] { 8.5, 10, 8.5 }));
                r.Near(Rig.Oval(new Point(-14 + e * 5, -6), 3.4, 1.9, -15), PartRole.Leg);
                r.Near(Rig.Oval(new Point(13, -9 + e * 5), 2.8, 1.7), PartRole.Leg);
                RodentHeadSide(r, k, new Point(13, -16), -4 + e * 8, false);
            }
        }

        /// <summary>Climbing a wall on its right: front paws at the top (0,0), body hanging below.</summary>
        static void RodentClimb(Rig r, PetKind k, double u)
        {
            double a = S(u) * 2.5, b = S(u + 0.5) * 2.5;
            if (k == PetKind.Chinchilla)
            {
                r.Tail(new[] { new Point(-10, 36), new Point(-12, 46), new Point(-11 + b * 0.5, 56), new Point(-14 + b, 64) }, false, new[] { 5.0, 6.0, 6.0, 4.6 });
                r.Near(Rig.Tube(new[] { new Point(-10, 34), new Point(-11, 20), new Point(-10, 6) }, new[] { 12.0, 13, 10 }));
                r.Near(Rig.Oval(new Point(-1, 30 + b), 2.4, 6.5), PartRole.Leg);
                r.Near(Rig.Oval(new Point(-1, a), 2.2, 2.6), PartRole.Leg);
                RodentHeadSide(r, k, new Point(-7, -8), -70, false);
            }
            else
            {
                r.Near(Rig.Tube(new[] { new Point(-8, 22), new Point(-9, 12), new Point(-8, 4) }, new[] { 9.0, 10, 8 }));
                r.Near(Rig.Oval(new Point(-1, 20 + b), 1.9, 3.2), PartRole.Leg);
                r.Near(Rig.Oval(new Point(-1, a), 1.8, 2.2), PartRole.Leg);
                RodentHeadSide(r, k, new Point(-6, -5), -70, false);
            }
        }

        static void RodentHeld(Rig r, PetKind k, double u)
        {
            double sw = S(u) * 3;
            if (k == PetKind.Chinchilla)
            {
                r.Tail(new[] { new Point(0, -14), new Point(1, -4), new Point(sw, 6), new Point(sw * 1.4, 14) }, true, new[] { 5.0, 6.0, 6.0, 4.6 });
                r.Near(Rig.Tube(new[] { new Point(0, -46), new Point(0, -32), new Point(0, -18) }, new[] { 9.0, 12, 12 }));
                r.Near(Rig.Oval(new Point(-5 - sw * 0.2, -7), 2.6, 6), PartRole.Leg);
                r.Near(Rig.Oval(new Point(5 - sw * 0.2, -7), 2.6, 6), PartRole.Leg);
                RodentHeadFront(r, k, new Point(0, -56), sw, false);
            }
            else
            {
                r.Near(Rig.Oval(new Point(0, -22), 10, 13));
                r.Near(Rig.Oval(new Point(-4 - sw * 0.2, -9), 2, 3.2), PartRole.Leg);
                r.Near(Rig.Oval(new Point(4 - sw * 0.2, -9), 2, 3.2), PartRole.Leg);
                RodentHeadFront(r, k, new Point(0, -38), sw, false);
            }
        }

        // ---------------- picture pets ----------------

        static readonly Dictionary<string, BitmapSource> Pictures = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The picture for a picture pet (read once, kept small), or null if it can't be read.</summary>
        public static BitmapSource LoadPicture(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            lock (Pictures)
            {
                if (Pictures.TryGetValue(path, out var pic)) return pic;
                try
                {
                    if (!File.Exists(path)) return null;
                    // Big pictures are read small; small ones (pixel art) are kept as they are, not blown up and blurred.
                    int height;
                    using (var s = File.OpenRead(path)) height = BitmapDecoder.Create(s, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelHeight;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    if (height > 256) bmp.DecodePixelHeight = 256;
                    bmp.UriSource = new Uri(path);
                    bmp.EndInit();
                    bmp.Freeze();
                    pic = bmp;
                }
                catch { pic = null; }
                Pictures[path] = pic;
                return pic;
            }
        }

        static readonly Dictionary<string, Dictionary<string, BitmapSource[]>> Animations = new Dictionary<string, Dictionary<string, BitmapSource[]>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Animation frames for a picture pet, if it has any: pictures next to it named "{name}-{move}-{n}.png" (moves:
        /// walk, idle, sit, sleep, jump, held), all the same size with the feet at the bottom. Null if there are none.
        /// </summary>
        public static Dictionary<string, BitmapSource[]> LoadFrames(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            lock (Animations)
            {
                if (Animations.TryGetValue(path, out var found)) return found;
                Dictionary<string, BitmapSource[]> result = null;
                try
                {
                    var dir = Path.GetDirectoryName(path);
                    var stem = Path.GetFileNameWithoutExtension(path);
                    if (Directory.Exists(dir))
                    {
                        var moves = new Dictionary<string, List<(int N, string File)>>(StringComparer.OrdinalIgnoreCase);
                        foreach (var f in Directory.GetFiles(dir, stem + "-*-*.png"))
                        {
                            var parts = Path.GetFileNameWithoutExtension(f).Substring(stem.Length + 1).Split('-');
                            if (parts.Length != 2 || !int.TryParse(parts[1], out int n)) continue;
                            if (!moves.TryGetValue(parts[0], out var list)) moves[parts[0]] = list = new List<(int, string)>();
                            list.Add((n, f));
                        }
                        foreach (var m in moves)
                        {
                            var frames = m.Value.OrderBy(x => x.N).Select(x => LoadPicture(x.File)).Where(b => b != null).ToArray();
                            if (frames.Length == 0) continue;
                            result ??= new Dictionary<string, BitmapSource[]>(StringComparer.OrdinalIgnoreCase);
                            result[m.Key] = frames;
                        }
                    }
                }
                catch { result = null; }
                Animations[path] = result;
                return result;
            }
        }

        /// <summary>Which frames a picture pet shows for what it's doing (first one it has wins), and how fast they play.</summary>
        static (string[] Moves, double Fps) FramesFor(CatBrain.Act a) => a switch
        {
            CatBrain.Act.Walk => (new[] { "walk" }, 11),
            CatBrain.Act.Carry => (new[] { "walk" }, 15),
            CatBrain.Act.Climb => (new[] { "walk" }, 9),
            CatBrain.Act.Sleep => (new[] { "sleep", "sit", "idle" }, 1.6),
            CatBrain.Act.Jump or CatBrain.Act.Fall => (new[] { "jump", "idle" }, 6),
            CatBrain.Act.Held => (new[] { "held", "idle" }, 5),
            CatBrain.Act.Sit or CatBrain.Act.Groom or CatBrain.Act.Purr or CatBrain.Act.Swat => (new[] { "sit", "idle" }, a == CatBrain.Act.Purr ? 7 : 4),
            CatBrain.Act.Kick => (new[] { "idle", "sit" }, 12),
            _ => (new[] { "idle", "sit" }, 5),
        };

        static readonly Brush Placeholder = Frozen(new SolidColorBrush(Color.FromRgb(120, 130, 150)));

        /// <summary>A picture of a pet sitting (for the settings page).</summary>
        public static BitmapSource Preview(PetKind kind, PetLook look, string picture)
        {
            var c = new CatBrain(3) { State = CatBrain.Act.Sit, Kind = kind, Look = look, Picture = picture, Scale = 2.2, Clock = 0.4, T = 1, Face = 1 };
            const int size = 280;
            var feet = new Point(size / 2.0 - (kind == PetKind.Cat ? 8 : 0), size - 40);
            c.X = feet.X; c.Y = feet.Y;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) Draw(dc, c, feet);
            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>
        /// A picture pet: your image, brought to life by squash, stretch, bounce and tilt — it bobs as it walks,
        /// breathes when it sits, squashes down to sleep, stretches as it leaps, turns to climb, dangles when held.
        /// (Pictures are taken to face right; they flip when it turns round.) If it has animation frames (see
        /// LoadFrames), it plays those for each move instead.
        /// </summary>
        static void DrawPicture(DrawingContext dc, CatBrain c, Point feet)
        {
            double s = c.Scale, t = c.Clock;
            var img = LoadPicture(c.Picture);
            // An animated picture pet: the frames for what it's doing.
            bool animated = false;
            var anim = LoadFrames(c.Picture);
            if (anim != null)
            {
                var (moves, fps) = FramesFor(c.State);
                foreach (var m in moves)
                    if (anim.TryGetValue(m, out var frames))
                    {
                        int i = c.State is CatBrain.Act.Jump or CatBrain.Act.Fall
                            ? Math.Clamp((int)((c.Vy + 700) / 1400 * frames.Length), 0, frames.Length - 1) // rising … falling
                            : (int)(t * fps) % frames.Length;
                        img = frames[i];
                        animated = true;
                        break;
                    }
            }
            double h = 64 * s, w = img == null ? h : h * img.PixelWidth / Math.Max(1, img.PixelHeight);
            if (w > 110 * s) { h *= 110 * s / w; w = 110 * s; }
            double sx = 1, sy = 1, rot = 0, dy = 0;
            Point pivot = new Point(0, 0);
            switch (c.State)
            {
                case CatBrain.Act.Walk:
                case CatBrain.Act.Carry: dy = -Math.Abs(Math.Sin(t * 9)) * 6 * s; rot = Math.Sin(t * 9) * 5; break;
                case CatBrain.Act.Sleep: sy = 0.8; sx = 1.08; break;
                case CatBrain.Act.Crouch:
                case CatBrain.Act.Land: sy = 0.78; sx = 1.12; break;
                case CatBrain.Act.Jump:
                case CatBrain.Act.Fall: sy = 1.12; sx = 0.9; rot = Math.Clamp(Math.Atan2(c.Vy, Math.Max(1, Math.Abs(c.Vx))) * 180 / Math.PI * 0.3, -20, 25); pivot = new Point(0, -h / 2); break;
                case CatBrain.Act.Held: rot = Math.Sin(t * 3) * 10; pivot = new Point(0, -h); break;
                case CatBrain.Act.Swat: rot = c.T < 0.45 ? -8 * c.T / 0.45 : 12 * (1 - (c.T - 0.45) / 0.55); break;
                case CatBrain.Act.Kick: rot = Math.Sin(c.T * 34) * 12; break;
                case CatBrain.Act.Purr: sy = 1 + Math.Abs(Math.Sin(t * 6)) * 0.05; break;
                default: sy = 1 + Math.Sin(t * 2) * 0.02; break;
            }
            if (animated)
            {
                // The frames do the moving; keep only a little bounce and the squash and stretch.
                if (c.State is CatBrain.Act.Walk or CatBrain.Act.Carry) { dy *= 0.25; rot = 0; }
                if (c.State is CatBrain.Act.Sleep or CatBrain.Act.Kick) { sx = 1; sy = 1; rot = 0; }
                if (c.State == CatBrain.Act.Held) rot *= 0.5;
            }
            bool grounded = c.State is not (CatBrain.Act.Jump or CatBrain.Act.Fall or CatBrain.Act.Held or CatBrain.Act.Climb);
            if (grounded) dc.DrawEllipse(ShadowBrush, null, feet, w * 0.45, 4.5 * s);
            dc.PushTransform(new TranslateTransform(feet.X, feet.Y + dy));
            dc.PushTransform(new ScaleTransform(c.Face, 1));
            if (c.State == CatBrain.Act.Climb) dc.PushTransform(new RotateTransform(-90)); // up the wall, its bottom against it
            else dc.PushTransform(new RotateTransform(rot, pivot.X, pivot.Y));
            dc.PushTransform(new ScaleTransform(sx, sy));
            var rect = c.State == CatBrain.Act.Climb ? new Rect(-w, -h, w, h) : new Rect(-w / 2, -h, w, h);
            dc.DrawRectangle(Grab, null, rect);
            if (img != null) dc.DrawImage(img, rect);
            else { dc.DrawEllipse(Placeholder, null, new Point(rect.X + w / 2, rect.Y + h / 2), w / 2, h / 2); }
            dc.Pop(); dc.Pop(); dc.Pop();
            if (c.State == CatBrain.Act.Sleep) Zzz(dc, c, s);
            if (c.State == CatBrain.Act.Purr) Hearts(dc, c, s);
            dc.Pop();
        }
    }
}
