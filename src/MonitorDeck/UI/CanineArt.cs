using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The dog and the fox (original drawings), on the cat's four-legged body and moves with their own heads and tails:
    ///  - Dog: a rounder skull, a long snout with a big nose, soft floppy ears, round eyes; the tail is shorter and
    ///    held up; it pants with its tongue out when happy.
    ///  - Fox: a narrow pointed snout with pale cheeks and chin, tall pointed ears, amber eyes; a big bushy tail held
    ///    low and out behind, with a pale tip.
    /// </summary>
    public static partial class PetArt
    {
        sealed partial class Rig
        {
            // ---------------- dog ----------------

            /// <summary>A soft floppy ear hanging from the top of the head (swinging back when it runs or jumps).</summary>
            void FloppyEar(Point top, double angle, bool far)
            {
                var m = new RotateTransform(angle, top.X, top.Y);
                Point Q(double x, double y) => m.Transform(new Point(top.X + x, top.Y + y));
                var g = Tube(new[] { Q(0, 0), Q(-2.2, 4.5), Q(-2.4, 10) }, new[] { 2.8, 4.3, 3.4 });
                if (far) Far(g, PartRole.Ear); else Near(g, PartRole.Ear);
            }

            void DogHeadSide(Point c, double tilt, bool closed, double earsBack)
            {
                var m = new RotateTransform(tilt, c.X, c.Y);
                Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
                FloppyEar(P(-1, -7.5), tilt + 14 + earsBack * 2, far: true);
                Near(Tube(new[] { P(-6.5, 0), P(-1, -1.6), P(4, -0.6) }, new[] { 8.8, 9.6, 8.0 }), PartRole.Head);
                Near(Tube(new[] { P(3, 2.4), P(9, 2.6), P(14.5, 3.0) }, new[] { 5.6, 4.9, 4.1 }), PartRole.Muzzle); // snout
                Nose(NoseAt(P(16.2, 1.6), 2.3, tilt));
                Mouth(P(15.8, 3.2), 1.2, tilt + 12, false);
                FloppyEar(P(-3.5, -7.2), tilt + 8 + earsBack * 2, far: false);
                Eyes.Add(new Eye { At = P(4.4, -2.6), Size = 2.8, Angle = tilt, Closed = closed, Round = true });
            }

            void DogHeadFront(Point c, double tilt, bool closed, double twitch)
            {
                var m = new RotateTransform(tilt, c.X, c.Y);
                Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
                Near(Tube(new[] { P(-5.5, 0), P(0, -1.4), P(5.5, 0) }, new[] { 9.4, 10.2, 9.4 }), PartRole.Head);
                Near(Oval(P(0, 5.2), 6.2, 4.6, tilt), PartRole.Muzzle);
                // Floppy ears down each side of the head (one lifts now and then, like it's listening).
                FloppyEar(P(-6.5, -6.5), tilt + 22, far: false);
                FloppyEar(P(6.5, -6.5), tilt - 22 - twitch * 1.6, far: false);
                Nose(NoseAt(P(0, 3.0), 2.5, tilt));
                Mouth(P(0, 4.6), 1.2, tilt, true);
                if (closed)
                {
                    // Happy panting: tongue out.
                    var t = Tube(new[] { P(0, 6.2), P(0.2, 9.0), P(0, 11.2) }, new[] { 2.2, 2.6, 2.2 });
                    TongueShape(t);
                }
                Eyes.Add(new Eye { At = P(-4.3, -2.2), Size = 2.9, Angle = tilt, Closed = closed, Round = true });
                Eyes.Add(new Eye { At = P(4.3, -2.2), Size = 2.9, Angle = tilt, Closed = closed, Round = true });
            }

            /// <summary>A dog's tail: shorter than a cat's (it keeps the same curve and swing).</summary>
            IList<Point> DogTail(IList<Point> pts)
            {
                var b = pts[0];
                return pts.Select(p => new Point(b.X + (p.X - b.X) * 0.72, b.Y + (p.Y - b.Y) * 0.72)).ToList();
            }

            // ---------------- fox ----------------

            void FoxHeadSide(Point c, double tilt, bool closed, double earsBack)
            {
                var m = new RotateTransform(tilt, c.X, c.Y);
                Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
                EarShape(P(-1, -7.5), tilt - 6 - earsBack, 1.05, 1.4, true, false);
                Near(Tube(new[] { P(-6, 0.5), P(-1, -1), P(4, 0.6) }, new[] { 8.4, 9.2, 7.4 }), PartRole.Head);
                Near(Oval(P(3.5, 4.6), 5.6, 3.6, tilt + 6), PartRole.Muzzle);                     // pale cheek and chin
                Near(Tube(new[] { P(3, 2.4), P(9, 3.0), P(15.5, 3.8) }, new[] { 4.4, 3.2, 1.8 }), PartRole.Head); // the pointed snout
                Near(Tube(new[] { P(6, 4.6), P(11, 4.8), P(14.8, 4.6) }, new[] { 2.2, 1.6, 1.0 }), PartRole.Muzzle); // pale lower jaw
                EarShape(P(-4.5, -7.6), tilt - 18 - earsBack, 1.05, 1.4, false, false);
                Nose(NoseAt(P(16.2, 3.4), 1.5, tilt));
                Mouth(P(15.6, 4.6), 0.9, tilt + 14, false);
                for (int i = 0; i < 3; i++) Whisker(P(12, 4 + i * 0.6), P(21 + i * 0.4, 2.6 + i * 2.6));
                Eyes.Add(new Eye { At = P(4.2, -1.4), Size = 3.0, Angle = tilt - 6, Closed = closed });
            }

            void FoxHeadFront(Point c, double tilt, bool closed, double twitch)
            {
                var m = new RotateTransform(tilt, c.X, c.Y);
                Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
                EarShape(P(-6.4, -7), tilt - 20, 1.1, 1.45, false, false);
                EarShape(P(6.4, -7), tilt + 20 + twitch, 1.1, 1.45, false, true);
                Near(Tube(new[] { P(-5.5, 0.5), P(0, -0.8), P(5.5, 0.5) }, new[] { 9.0, 9.8, 9.0 }), PartRole.Head);
                // White cheek ruff either side, the orange bridge of the nose down the middle, a pale chin.
                Near(Oval(P(-5.6, 4.4), 5.4, 4.2, tilt + 15), PartRole.Muzzle);
                Near(Oval(P(5.6, 4.4), 5.4, 4.2, tilt - 15), PartRole.Muzzle);
                Near(Tube(new[] { P(0, -1), P(0, 3), P(0, 6.4) }, new[] { 3.2, 3.0, 2.2 }), PartRole.Head);
                Near(Oval(P(0, 8.2), 2.8, 2.0, tilt), PartRole.Muzzle);
                Nose(NoseAt(P(0, 6.8), 1.6, tilt));
                Mouth(P(0, 7.8), 0.8, tilt, true);
                for (int side = -1; side <= 1; side += 2)
                    for (int i = 0; i < 3; i++) Whisker(P(side * 2.4, 7 + i * 0.5), P(side * (14 + i), 5 + i * 2.6));
                Eyes.Add(new Eye { At = P(-4.4, -1.4), Size = 3.2, Angle = tilt - 8, Closed = closed });
                Eyes.Add(new Eye { At = P(4.4, -1.4), Size = 3.2, Angle = tilt + 8, Closed = closed });
            }

            /// <summary>
            /// A fox's big bushy tail with a pale tip. Where the cat would hold its tail up, the fox carries it low and
            /// out behind (the same swing, turned down); wrapped round its feet when sitting, it stays wrapped.
            /// </summary>
            void FoxTail(IList<Point> pts, bool far)
            {
                var b = pts[0];
                var end = pts[^1];
                if (end.Y - b.Y < -12)
                {
                    // Turn the raised tail down and back.
                    double from = Math.Atan2(end.Y - b.Y, end.X - b.X), to = Math.Atan2(0.45, -1);
                    var rot = new RotateTransform((to - from) * 180 / Math.PI, b.X, b.Y);
                    pts = pts.Select(p => rot.Transform(p)).ToList();
                }
                int n = pts.Count;
                var radii = Enumerable.Range(0, n).Select(i =>
                {
                    double t = (double)i / (n - 1);
                    return 3.4 + 4.4 * Math.Sin(Math.PI * Math.Min(1, t * 0.85)) - (t > 0.9 ? (t - 0.9) * 18 : 0);
                }).ToList();
                var g = Tube(pts, radii, 34);
                // The pale tip: the last stretch of the tail.
                var a = pts[n - 2]; var e = pts[n - 1];
                var tip = Tube(new[] { new Point(a.X + (e.X - a.X) * 0.35, a.Y + (e.Y - a.Y) * 0.35), e }, new[] { Math.Max(3.2, radii[n - 2] * 0.92), Math.Max(1.6, radii[n - 1]) });
                if (far) { Far(g, PartRole.Tail); Far(tip, PartRole.Muzzle); }
                else { Near(g, PartRole.Tail); Near(tip, PartRole.Muzzle); }
            }
        }
    }
}
