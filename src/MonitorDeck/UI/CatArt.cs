using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The look of the desktop cat — an original drawing made the way a 2D animator would rig one. Every part is a
    /// smooth tapered shape grown along a spine (torso, neck, tail, legs), legs bend at real joints (a cat's hind leg
    /// has its backward hock), with rounded paws, a head with cheeks and muzzle, curved shaded ears, whiskers, and
    /// almond eyes with slit pupils. Fur has a soft sheen, the far legs sit darker behind, and a faint rim of light
    /// keeps the outline visible on dark wallpapers.
    ///
    /// Each animation (walk, sit, groom, purr, sleep, stretch, crouch, land, leap, climb, swat, held) is a run of
    /// frames, drawn once into pictures at the cat's current size and reused; only the eyes (which follow the pointer
    /// and blink), the ground shadow, hearts and z's are drawn live.
    /// </summary>
    public static partial class PetArt
    {
        // ---------------- colors (the coat colors come from the pet's skin, see PetLook) ----------------

        static readonly Brush PupilBrush = Frozen(new SolidColorBrush(Color.FromRgb(6, 6, 8)));
        static readonly Brush Glint = Frozen(new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)));
        static readonly Pen LidPen = FrozenPen(Color.FromRgb(4, 4, 6), 0.7);
        static readonly Brush LidShade = Frozen(new RadialGradientBrush(Color.FromArgb(110, 0, 0, 0), Color.FromArgb(0, 0, 0, 0)));
        static readonly Brush BeadSheen = Frozen(new RadialGradientBrush(Color.FromArgb(70, 140, 150, 190), Color.FromArgb(0, 140, 150, 190)));
        static readonly Brush HeartBrush = Frozen(new SolidColorBrush(Color.FromRgb(255, 110, 155)));
        static readonly Brush ShadowBrush = Frozen(new RadialGradientBrush(Color.FromArgb(90, 0, 0, 0), Color.FromArgb(0, 0, 0, 0)));
        static readonly Brush Grab = Frozen(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));

        static Brush Frozen(Brush b) { b.Freeze(); return b; }
        static Pen FrozenPen(Color c, double w)
        {
            var p = new Pen(new SolidColorBrush(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            p.Freeze();
            return p;
        }

        // ---------------- animations ----------------

        enum Anim { Walk, Sit, Groom, Purr, Sleep, Stretch, Crouch, Land, Leap, Climb, Swat, Held, Kick }
        static readonly Dictionary<Anim, int> Frames = new Dictionary<Anim, int>
        {
            [Anim.Walk] = 16, [Anim.Sit] = 30, [Anim.Groom] = 12, [Anim.Purr] = 10, [Anim.Sleep] = 20, [Anim.Stretch] = 16,
            [Anim.Crouch] = 6, [Anim.Land] = 5, [Anim.Leap] = 5, [Anim.Climb] = 10, [Anim.Swat] = 14, [Anim.Held] = 12, [Anim.Kick] = 8,
        };

        static (Anim A, int F) Pick(CatBrain c)
        {
            int Cycle(Anim a, double period) { int n = Frames[a]; return (int)(c.Clock / period * n) % n; }
            int Once(Anim a, double length) { int n = Frames[a]; return Math.Clamp((int)(c.T / length * n), 0, n - 1); }
            switch (c.State)
            {
                case CatBrain.Act.Walk: return (Anim.Walk, Cycle(Anim.Walk, 0.72));
                case CatBrain.Act.Carry: return (Anim.Walk, Cycle(Anim.Walk, 0.5));
                case CatBrain.Act.Kick: return (Anim.Kick, Cycle(Anim.Kick, 0.19));
                case CatBrain.Act.Groom: return (Anim.Groom, Cycle(Anim.Groom, 0.8));
                case CatBrain.Act.Purr: return (Anim.Purr, Cycle(Anim.Purr, 1.0));
                case CatBrain.Act.Sleep: return (Anim.Sleep, Cycle(Anim.Sleep, 5.0));
                case CatBrain.Act.Stretch: return (Anim.Stretch, Once(Anim.Stretch, 1.6));
                case CatBrain.Act.Crouch: return (Anim.Crouch, Cycle(Anim.Crouch, 0.24));
                case CatBrain.Act.Land: return (Anim.Land, Once(Anim.Land, 0.3));
                case CatBrain.Act.Jump:
                case CatBrain.Act.Fall:
                    return (Anim.Leap, c.Vy < -700 ? 0 : c.Vy < -200 ? 1 : c.Vy < 200 ? 2 : c.Vy < 700 ? 3 : 4);
                case CatBrain.Act.Climb: return (Anim.Climb, Cycle(Anim.Climb, 0.7));
                case CatBrain.Act.Swat: return (Anim.Swat, Once(Anim.Swat, 1.0));
                case CatBrain.Act.Held: return (Anim.Held, Cycle(Anim.Held, 2.0));
                default: return (Anim.Sit, Cycle(Anim.Sit, 6.0));
            }
        }

        // ---------------- drawing (live) ----------------

        /// <summary>Where the cat's feet are within the canvas the window gives it (pixels from its top-left).</summary>
        public static Point CanvasOrigin(double scale, out double width, out double height)
        {
            width = Math.Ceiling(240 * scale); height = Math.Ceiling(260 * scale);
            return new Point(width / 2, height - 100 * scale);
        }

        public static void Draw(DrawingContext dc, CatBrain c, Point feet)
        {
            if (c.Kind == PetKind.Picture) { DrawPicture(dc, c, feet); return; }
            var look = c.Look ?? PetLook.Default(c.Kind);
            var (a, f) = Pick(c);
            var frame = Get(look, c.Kind, a, f, c.Scale);
            Warm(look, c.Kind, c.Scale);
            double s = c.Scale;
            // Squash and stretch, done live: breathing while it rests, squashing into a landing, stretching as it takes off.
            double sx = 1, sy = 1;
            switch (c.State)
            {
                case CatBrain.Act.Land:
                { double k = 1 - Math.Clamp(c.T / 0.3, 0, 1); k = Math.Sin(Math.PI * Math.Min(1, k * 1.2)); sy = 1 - 0.17 * k; sx = 1 + 0.12 * k; break; }
                case CatBrain.Act.Jump:
                case CatBrain.Act.Fall:
                { double v = Math.Clamp(-c.Vy / 900, -0.6, 1); sy = 1 + 0.09 * v; sx = 1 - 0.06 * v; break; }
                case CatBrain.Act.Sleep: sy = 1 + Math.Sin(c.Clock * 1.7) * 0.03; sx = 1 - Math.Sin(c.Clock * 1.7) * 0.008; break;
                case CatBrain.Act.Sit:
                case CatBrain.Act.Groom:
                case CatBrain.Act.Purr:
                case CatBrain.Act.Swat:
                    sy = 1 + Math.Sin(c.Clock * 2.3) * 0.012; break;
            }
            // A soft shadow under it when it's standing on something (wider when it squashes).
            bool grounded = c.State is not (CatBrain.Act.Jump or CatBrain.Act.Fall or CatBrain.Act.Held or CatBrain.Act.Climb);
            double shadowW = c.Spec.Half * 1.05 * s * sx;
            if (grounded) dc.DrawEllipse(ShadowBrush, null, new Point(feet.X, feet.Y), shadowW, 4.5 * s);
            dc.PushTransform(new TranslateTransform(feet.X, feet.Y));
            dc.PushTransform(new ScaleTransform(c.Face * sx, sy));
            double tilt = 0;
            if (a == Anim.Leap && Math.Abs(c.Vx) > 60) tilt = Math.Clamp(Math.Atan2(c.Vy, Math.Abs(c.Vx)) * 180 / Math.PI * 0.4, -22, 26);
            if (tilt != 0) dc.PushTransform(new RotateTransform(tilt, 0, -24 * s));
            // Something to grab: an invisible patch over the body (so the whole cat can be clicked, not just its pixels).
            dc.DrawEllipse(Grab, null, new Point(0, a == Anim.Held ? -34 * s : a == Anim.Climb ? 18 * s : -24 * s), 36 * s, 30 * s);
            dc.DrawImage(frame.Picture, new Rect(-frame.Origin.X, -frame.Origin.Y, frame.Picture.PixelWidth, frame.Picture.PixelHeight));
            // Eyes: live, so they can follow the pointer and blink (each pet on its own rhythm, now and then a double blink).
            double bt = (c.Clock + (c.GetHashCode() & 0xFF) * 0.031) % 5.2;
            bool blink = bt < 0.12 || (((int)((c.Clock + 7) / 5.2)) % 3 == 0 && bt > 0.24 && bt < 0.34);
            foreach (var e in frame.Eyes) DrawEye(dc, c, e, s, blink, feet, tilt, look);
            if (tilt != 0) dc.Pop();
            dc.Pop();
            if (c.State == CatBrain.Act.Sleep) Zzz(dc, c, s);
            if (c.State == CatBrain.Act.Purr) Hearts(dc, c, s);
            dc.Pop();
        }

        /// <summary>An eye: almond with a slit pupil (cat), or a round shiny bead (hamster, chinchilla).</summary>
        sealed class Eye { public Point At; public double Size, Angle; public bool Closed, Round; }

        static void DrawEye(DrawingContext dc, CatBrain c, Eye e, double s, bool blink, Point feet, double tilt, PetLook look)
        {
            var at = new Point(e.At.X * s, e.At.Y * s);
            double w = e.Size * s, h = e.Size * 0.92 * s;
            dc.PushTransform(new RotateTransform(e.Angle, at.X, at.Y));
            // Where the pointer is, in the pet's own space (undoing its facing, head angle and tilt).
            double lx = 0, ly = 0;
            if (!double.IsNaN(c.LookX))
            {
                double dx = (c.LookX - feet.X) * c.Face, dy = c.LookY - (feet.Y - 30 * s);
                double ang = -(e.Angle + tilt) * Math.PI / 180;
                double rx = dx * Math.Cos(ang) - dy * Math.Sin(ang), ry = dx * Math.Sin(ang) + dy * Math.Cos(ang);
                double d = Math.Max(1, Math.Sqrt(rx * rx + ry * ry));
                if (d < 700) { lx = rx / d; ly = ry / d; }
            }
            if (e.Closed || blink)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open()) { ctx.BeginFigure(new Point(at.X - w, at.Y), false, false); ctx.QuadraticBezierTo(new Point(at.X, at.Y + h * 1.2), new Point(at.X + w, at.Y), true, true); }
                g.Freeze();
                dc.DrawGeometry(null, new Pen(look.ClosedEye.Brush, 1.1 * s), g);
            }
            else if (e.Round)
            {
                // A shiny bead: dark, with the eye color as a rim and a glint that slides toward the pointer.
                dc.DrawEllipse(look.Iris, null, at, w * 1.05, w * 1.05);
                dc.DrawEllipse(PupilBrush, null, new Point(at.X + lx * w * 0.08, at.Y + ly * w * 0.08), w * 0.86, w * 0.86);
                dc.DrawEllipse(BeadSheen, null, new Point(at.X, at.Y + w * 0.35), w * 0.7, w * 0.45); // light coming through from below
                dc.DrawEllipse(Glint, null, new Point(at.X + w * 0.3 + lx * w * 0.18, at.Y - w * 0.34 + ly * w * 0.12), w * 0.32, w * 0.3);
                dc.DrawEllipse(Glint, null, new Point(at.X - w * 0.3, at.Y + w * 0.32), w * 0.12, w * 0.12);
            }
            else
            {
                // An almond: two curves from corner to corner, the outer corner a little higher.
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(at.X - w, at.Y + h * 0.15), true, true);
                    ctx.QuadraticBezierTo(new Point(at.X - w * 0.05, at.Y - h * 1.6), new Point(at.X + w, at.Y - h * 0.02), true, true);
                    ctx.QuadraticBezierTo(new Point(at.X + w * 0.05, at.Y + h * 1.5), new Point(at.X - w, at.Y + h * 0.15), true, true);
                }
                g.Freeze();
                dc.DrawGeometry(look.Iris, null, g);
                dc.PushClip(g);
                lx *= w * 0.35; ly *= h * 0.3; // the pupil looks toward the pointer
                // Wide round pupils when it's on the hunt, thin slits when it's relaxed.
                double wide = c.State is CatBrain.Act.Crouch or CatBrain.Act.Kick or CatBrain.Act.Jump or CatBrain.Act.Swat ? 0.62
                            : c.State is CatBrain.Act.Held ? 0.45 : 0.26;
                dc.DrawEllipse(PupilBrush, null, new Point(at.X + lx, at.Y + ly - h * 0.05), w * wide, h * 0.95);
                dc.DrawEllipse(LidShade, null, new Point(at.X, at.Y - h * 1.0), w * 1.3, h * 0.7); // the lid's shadow on the eye
                dc.DrawEllipse(Glint, null, new Point(at.X + lx + w * 0.28, at.Y + ly - h * 0.45), w * 0.19, w * 0.19);
                dc.DrawEllipse(Glint, null, new Point(at.X + lx - w * 0.3, at.Y + ly + h * 0.42), w * 0.08, w * 0.08);
                dc.Pop();
                dc.DrawGeometry(null, new Pen(LidPen.Brush, 0.7 * s), g);
                // A heavier upper lid line.
                var lid = new StreamGeometry();
                using (var ctx = lid.Open())
                {
                    ctx.BeginFigure(new Point(at.X - w * 1.05, at.Y + h * 0.18), false, false);
                    ctx.QuadraticBezierTo(new Point(at.X - w * 0.05, at.Y - h * 1.62), new Point(at.X + w * 1.08, at.Y - h * 0.04), true, true);
                }
                lid.Freeze();
                dc.DrawGeometry(null, new Pen(LidPen.Brush, 1.15 * s) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, lid);
            }
            dc.Pop();
        }

        static void Zzz(DrawingContext dc, CatBrain c, double s)
        {
            for (int i = 0; i < 3; i++)
            {
                double a = (c.Clock * 0.33 + i / 3.0) % 1;
                var ft = new FormattedText("z", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Italic, FontWeights.SemiBold, FontStretches.Normal),
                    (7 + a * 9) * s, new SolidColorBrush(Color.FromArgb((byte)(210 * Math.Sin(Math.PI * a)), 225, 232, 255)), 1.0);
                dc.DrawText(ft, new Point((18 + a * 14 + Math.Sin(a * 7) * 3) * s * c.Face - (c.Face < 0 ? ft.Width : 0), (-26 - a * 36) * s));
            }
        }

        static void Hearts(DrawingContext dc, CatBrain c, double s)
        {
            var g = Geometry.Parse("M 0,3 C 0,0 4,-1 5,2 C 6,-1 10,0 10,3 C 10,6 5,9 5,10 C 5,9 0,6 0,3 Z");
            for (int i = 0; i < 3; i++)
            {
                double a = (c.T * 0.55 + i / 3.0) % 1, size = (4 + a * 4) * s;
                dc.PushOpacity(Math.Sin(Math.PI * a));
                dc.PushTransform(new MatrixTransform(size / 10, 0, 0, size / 10, (6 + i * 7 + Math.Sin(a * 6 + i) * 4) * s * c.Face - size / 2, (-60 - a * 40) * s - size / 2));
                dc.DrawGeometry(HeartBrush, null, g);
                dc.Pop(); dc.Pop();
            }
        }

        // ---------------- the frame cache ----------------

        sealed class FramePic { public BitmapSource Picture; public Point Origin; public List<Eye> Eyes; }
        // Frames for each skin, species and size in use (several pets can share them; unused sizes are dropped).
        static readonly Dictionary<(string Look, PetKind Kind, double Scale, Anim A, int F), FramePic> Cache = new Dictionary<(string, PetKind, double, Anim, int), FramePic>();

        static FramePic Get(PetLook look, PetKind kind, Anim a, int f, double scale)
        {
            scale = Math.Round(scale * 20) / 20;
            var key = (look.Id, kind, scale, a, f);
            lock (Cache) if (Cache.TryGetValue(key, out var hit)) return hit;
            var pic = Render(look, kind, a, f, scale); // outside the lock, so a warm-up thread never holds up drawing
            lock (Cache)
            {
                if (Cache.Count > 3000) Cache.Clear(); // a lot of sizes or skins came and went
                Cache[key] = pic;
            }
            return pic;
        }

        static readonly Dictionary<(string, PetKind, double), int> Seen = new Dictionary<(string, PetKind, double), int>();

        /// <summary>
        /// Once a pet has kept the same skin and size for a moment, draws all its frames on a quiet background thread,
        /// so the first time it does something new it doesn't stutter.
        /// </summary>
        static void Warm(PetLook look, PetKind kind, double scale)
        {
            scale = Math.Round(scale * 20) / 20;
            var key = (look.Id, kind, scale);
            lock (Seen)
            {
                Seen.TryGetValue(key, out int n);
                Seen[key] = n + 1;
                if (n + 1 != 90) return;
                if (Seen.Count > 200) { Seen.Clear(); Seen[key] = 91; }
            }
            var t = new System.Threading.Thread(() =>
            {
                try { foreach (var a in Frames.Keys) for (int f = 0; f < Frames[a]; f++) Get(look, kind, a, f, scale); }
                catch { }
            }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Pet frames" };
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
        }

        static FramePic Render(PetLook look, PetKind kind, Anim a, int f, double s)
        {
            double u = (double)f / Frames[a];
            var rig = new Rig(look)
            {
                Kind = kind,
                Fluff = kind switch { PetKind.Chinchilla => 2.2, PetKind.Hamster => 1.6, PetKind.Fox => 1.5, PetKind.Bunny => 1.8, PetKind.GuineaPig => 1.9, PetKind.Hedgehog => 1.0, _ => 1.0 },
            };
            if (PetKinds.Quadruped(kind)) Pose(rig, a, u);
            else if (kind is PetKind.Chinchilla or PetKind.Hamster) RodentPose(rig, kind, a, u);
            else SmallPose(rig, kind, a, u);
            int W = (int)Math.Ceiling(220 * s), H = (int)Math.Ceiling(240 * s);
            var origin = new Point(W / 2.0, H - 100 * s);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(origin.X, origin.Y));
                dc.PushTransform(new ScaleTransform(s, s));
                rig.Paint(dc);
                dc.Pop(); dc.Pop();
            }
            var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return new FramePic { Picture = rtb, Origin = origin, Eyes = rig.Eyes };
        }

        // ---------------- the rig ----------------

        /// <summary>The parts of one frame, painted far to near, with a rim of light around the whole outline.</summary>
        sealed partial class Rig
        {
            readonly PetLook _look;
            /// <summary>Which animal (the dog and fox swap in their own heads and tails on the cat's body).</summary>
            public PetKind Kind = PetKind.Cat;
            readonly List<Geometry> _tongues = new List<Geometry>();
            readonly List<(Point A, Point B)> _quillTips = new List<(Point, Point)>();
            public void TongueShape(Geometry g) => _tongues.Add(g);
            public void QuillTip(Point a, Point b) => _quillTips.Add((a, b));
            readonly List<(Geometry G, bool Far, PartRole Role)> _parts = new List<(Geometry, bool, PartRole)>();
            readonly List<(Geometry Outer, Geometry Inner)> _ears = new List<(Geometry, Geometry)>();
            readonly List<(Point A, Point B)> _whiskers = new List<(Point, Point)>();
            readonly List<Geometry> _noses = new List<Geometry>();
            readonly List<Geometry> _mouths = new List<Geometry>();
            readonly List<(Point A, Point B)> _earFur = new List<(Point, Point)>();
            readonly List<(Point At, double Rx, double Ry)> _blush = new List<(Point, double, double)>();
            readonly List<(Point A, Point B)> _toes = new List<(Point, Point)>();
            public readonly List<Eye> Eyes = new List<Eye>();
            /// <summary>How long the fur is round the edge (short for the cat, fluffy for the rodents).</summary>
            public double Fluff = 1.5;

            public Rig(PetLook look) { _look = look; }

            public void Far(Geometry g, PartRole role = PartRole.Body) => _parts.Add((g, true, role));
            public void Near(Geometry g, PartRole role = PartRole.Body) => _parts.Add((g, false, role));
            public void Ear(Geometry outer, Geometry inner) { _ears.Add((outer, inner)); _parts.Add((outer, false, PartRole.Ear)); }
            public void Nose(Geometry g) => _noses.Add(g);
            public void Whisker(Point a, Point b) => _whiskers.Add((a, b));
            public void EarFur(Point a, Point b) => _earFur.Add((a, b));
            public void Blush(Point at, double rx, double ry) => _blush.Add((at, rx, ry));

            /// <summary>A little mouth: a line down from the nose, then a curve (one side, or both when facing us).</summary>
            public void Mouth(Point top, double size, double angle, bool front)
            {
                var m = new RotateTransform(angle, top.X, top.Y);
                Point Q(double x, double y) => m.Transform(new Point(top.X + x * size, top.Y + y * size));
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(Q(0, 0), false, false);
                    ctx.LineTo(Q(0, 0.9), true, true);
                    ctx.QuadraticBezierTo(Q(-0.9, 1.9), Q(-2.1, 1.1), true, true);
                    if (front)
                    {
                        ctx.BeginFigure(Q(0, 0.9), false, false);
                        ctx.QuadraticBezierTo(Q(0.9, 1.9), Q(2.1, 1.1), true, true);
                    }
                }
                g.Freeze();
                _mouths.Add(g);
            }

            /// <summary>Toe lines on the front of a near paw.</summary>
            public void Toes(Point c, double rx, double ry)
            {
                for (int i = 0; i < 2; i++)
                {
                    double x = c.X + rx * (0.15 + i * 0.4);
                    _toes.Add((new Point(x, c.Y + ry * 0.05), new Point(x + 0.3, c.Y + ry * 0.95)));
                }
            }

            public void Paint(DrawingContext dc)
            {
                if (_parts.Count == 0) return;
                // The whole pet as one shape, so the outline and the fur go round the outside only.
                Geometry all = _parts[0].G;
                for (int k = 1; k < _parts.Count; k++) all = Geometry.Combine(all, _parts[k].G, GeometryCombineMode.Union, null, 0.15, ToleranceType.Absolute);
                var tufts = Tufts(all);
                Geometry sil = all;
                if (tufts.Count > 0)
                {
                    var tg = new GeometryGroup { FillRule = FillRule.Nonzero };
                    foreach (var t in tufts) tg.Children.Add(t.G);
                    sil = Geometry.Combine(all, tg, GeometryCombineMode.Union, null, 0.15, ToleranceType.Absolute);
                }
                // Rim under everything, so only its outer half shows; the fur breaks through it.
                dc.DrawGeometry(null, _look.Rim, all);
                foreach (var p in _parts.Where(p => p.Far))
                {
                    dc.DrawGeometry(_look.FarFor(p.Role), null, p.G);
                    dc.PushClip(p.G); dc.DrawGeometry(null, _look.EdgeShade, p.G); dc.Pop();
                }
                foreach (var t in tufts) dc.DrawGeometry(t.Brush, null, t.G);
                dc.PushClip(sil);
                int i = 0;
                foreach (var p in _parts.Where(p => !p.Far))
                {
                    // A soft contact shadow where this part lies over the ones behind it.
                    if (i > 0 && p.Role != PartRole.Ear)
                    {
                        dc.PushOpacity(0.55); dc.PushTransform(new TranslateTransform(-0.6, 1.0)); dc.DrawGeometry(_look.CastShadow, null, p.G); dc.Pop(); dc.Pop();
                        dc.PushOpacity(0.35); dc.PushTransform(new TranslateTransform(-1.3, 2.2)); dc.DrawGeometry(_look.CastShadow, null, p.G); dc.Pop(); dc.Pop();
                    }
                    dc.DrawGeometry(_look.NearFor(p.Role), _look.Dark ? _look.Seam : null, p.G);
                    _look.PaintPattern(dc, p.G, p.Role, i++);
                    // Roundness: light from above, the edges turning away into shade.
                    dc.PushClip(p.G);
                    dc.DrawGeometry(null, _look.EdgeShade, p.G);
                    dc.DrawGeometry(_look.Gloss, null, p.G);
                    dc.Pop();
                    if (p.Role == PartRole.Spines) foreach (var q in _quillTips) dc.DrawLine(_look.QuillTip, q.A, q.B);
                }
                foreach (var t in _tongues)
                {
                    dc.DrawGeometry(_look.Tongue, null, t);
                    var tb = t.Bounds;
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(120, 150, 40, 60)), 0.5), new Point(tb.Left + tb.Width / 2, tb.Top + tb.Height * 0.15), new Point(tb.Left + tb.Width / 2, tb.Top + tb.Height * 0.6));
                }
                dc.Pop();
                foreach (var e in _ears)
                {
                    dc.DrawGeometry(_look.EarBrush, null, e.Inner);
                    dc.PushClip(e.Inner); dc.DrawGeometry(null, _look.EdgeShade, e.Inner); dc.Pop();
                }
                foreach (var f in _earFur) dc.DrawLine(_look.EarFur, f.A, f.B);
                foreach (var b in _blush) dc.DrawEllipse(_look.Blush, null, b.At, b.Rx, b.Ry);
                foreach (var t in _toes) dc.DrawLine(_look.Line, t.A, t.B);
                foreach (var n in _noses)
                {
                    dc.DrawGeometry(_look.NoseBrush, null, n);
                    var nb = n.Bounds;
                    dc.DrawEllipse(_look.NoseShine, null, new Point(nb.Left + nb.Width * 0.38, nb.Top + nb.Height * 0.3), nb.Width * 0.16, nb.Height * 0.14);
                }
                foreach (var m in _mouths) dc.DrawGeometry(null, _look.Line, m);
                foreach (var w in _whiskers) dc.DrawLine(_look.Whisker, w.A, w.B);
            }

            sealed class Tuft { public Geometry G; public Brush Brush; public Point Root, Inner; }

            /// <summary>
            /// Fur round the outside: little tufts along the outline, leaning back toward the tail, colored like the
            /// part they grow from (longer on the tail and chest, short on legs and muzzle, none on ears).
            /// </summary>
            List<Tuft> Tufts(Geometry all)
            {
                var list = new List<Tuft>();
                if (Fluff <= 0) return list;
                var flat = all.GetFlattenedPathGeometry(0.3, ToleranceType.Absolute);
                double spacing = 3.0;
                var lean = new Vector(-0.85, 0.5); lean.Normalize();
                int seed = 0;
                foreach (var fig in flat.Figures)
                {
                    var pts = new List<Point> { fig.StartPoint };
                    foreach (var seg in fig.Segments)
                    {
                        if (seg is PolyLineSegment pl) pts.AddRange(pl.Points);
                        else if (seg is LineSegment ls) pts.Add(ls.Point);
                    }
                    if (pts.Count < 6) continue;
                    double area = 0;
                    for (int k = 0; k < pts.Count; k++) { var a = pts[k]; var b = pts[(k + 1) % pts.Count]; area += a.X * b.Y - b.X * a.Y; }
                    if (Math.Abs(area) < 40) continue; // a sliver, not worth fur
                    double sign = area > 0 ? 1 : -1, carry = spacing * 0.5;
                    for (int k = 0; k < pts.Count; k++)
                    {
                        var a = pts[k]; var b = pts[(k + 1) % pts.Count];
                        var seg = b - a; double len = seg.Length;
                        if (len < 1e-6) continue;
                        var t = seg / len;
                        var n = new Vector(t.Y, -t.X) * sign; // outward
                        double d = carry;
                        for (; d < len; d += spacing)
                        {
                            var p = a + t * d;
                            seed++;
                            double rnd = Hash(seed);
                            if (rnd < 0.3) continue; // gaps, so it reads as fur rather than a saw edge
                            var (role, far, bounds) = PartAt(p - n * 1.2);
                            if (role is PartRole.Ear or PartRole.Spines || bounds.IsEmpty) continue;
                            double h = Fluff * role switch { PartRole.Tail => 1.3, PartRole.Leg or PartRole.Paw => 0.45, PartRole.Muzzle => 0.6, PartRole.Head => 0.95, _ => 1.0 };
                            if (n.Y > 0.7) h *= 0.75; // the underside
                            h *= 0.6 + 0.6 * Hash(seed * 31 + 7);
                            double w = spacing * (0.75 + 0.2 * rnd);
                            // A soft, rounded lock of fur lying back along the body, not a spike.
                            var b1 = p - t * w - n * 0.8; var b2 = p + t * w - n * 0.8;
                            var tip = p + n * h + lean * (h * 0.9);
                            var g = new StreamGeometry();
                            using (var ctx = g.Open())
                            {
                                ctx.BeginFigure(b1, true, true);
                                ctx.QuadraticBezierTo(p - t * (w * 0.6) + n * (h * 1.1) + lean * (h * 0.3), tip, true, true);
                                ctx.QuadraticBezierTo(p + t * (w * 0.5) + n * (h * 0.8) + lean * (h * 0.4), b2, true, true);
                            }
                            g.Freeze();
                            double v = (p.Y - bounds.Top) / Math.Max(1, bounds.Height);
                            var c = _look.CoatAt(role, far, v);
                            c = Color.FromRgb((byte)(c.R * 0.9), (byte)(c.G * 0.9), (byte)(c.B * 0.9));
                            var br = new SolidColorBrush(c); br.Freeze();
                            list.Add(new Tuft { G = g, Brush = br, Root = p - n * 0.6, Inner = p - n * (1.6 + h * 0.5) + lean * 0.8 });
                        }
                        carry = d - len;
                    }
                }
                return list;
            }

            (PartRole Role, bool Far, Rect Bounds) PartAt(Point q)
            {
                for (int k = _parts.Count - 1; k >= 0; k--)
                {
                    var p = _parts[k];
                    if (p.Far) continue;
                    var b = p.G.Bounds;
                    if (b.Contains(q) && p.G.FillContains(q)) return (p.Role, false, b);
                }
                for (int k = _parts.Count - 1; k >= 0; k--)
                {
                    var p = _parts[k];
                    if (!p.Far) continue;
                    var b = p.G.Bounds;
                    if (b.Contains(q) && p.G.FillContains(q)) return (p.Role, true, b);
                }
                return (PartRole.Body, false, Rect.Empty);
            }

            static double Hash(int n)
            {
                unchecked { uint x = (uint)n * 2654435761u; x ^= x >> 15; x *= 2246822519u; x ^= x >> 13; return (x & 0xFFFF) / 65535.0; }
            }

            // ----- building blocks -----

            /// <summary>A smooth shape grown along a curve, with a width that changes along it and rounded ends.</summary>
            public static Geometry Tube(IList<Point> spine, IList<double> radii, int samples = 28)
            {
                var pts = new List<Point>(); var rs = new List<double>();
                int segs = spine.Count - 1;
                for (int i = 0; i <= samples; i++)
                {
                    double t = (double)i / samples * segs;
                    int k = Math.Min(segs - 1, (int)t);
                    double u = t - k;
                    Point p0 = spine[Math.Max(0, k - 1)], p1 = spine[k], p2 = spine[k + 1], p3 = spine[Math.Min(spine.Count - 1, k + 2)];
                    pts.Add(CatmullRom(p0, p1, p2, p3, u));
                    double r1 = radii[k], r2 = radii[k + 1];
                    rs.Add(r1 + (r2 - r1) * (u * u * (3 - 2 * u)));
                }
                var left = new List<Point>(); var right = new List<Point>();
                for (int i = 0; i < pts.Count; i++)
                {
                    var a = pts[Math.Max(0, i - 1)]; var b = pts[Math.Min(pts.Count - 1, i + 1)];
                    var tan = b - a; if (tan.Length < 1e-6) tan = new Vector(1, 0); tan.Normalize();
                    var n = new Vector(-tan.Y, tan.X);
                    left.Add(pts[i] + n * rs[i]); right.Add(pts[i] - n * rs[i]);
                }
                var outline = new List<Point>(left);
                Cap(outline, pts[^1], rs[^1], pts[^1] - pts[^2], true);
                for (int i = right.Count - 1; i >= 0; i--) outline.Add(right[i]);
                Cap(outline, pts[0], rs[0], pts[0] - pts[1], true);
                var fig = new PathFigure { StartPoint = outline[0], IsClosed = true, IsFilled = true };
                fig.Segments.Add(new PolyLineSegment(outline.Skip(1), true));
                var g = new PathGeometry(new[] { fig }) { FillRule = FillRule.Nonzero };
                g.Freeze();
                return g;
            }

            static void Cap(List<Point> outline, Point c, double r, Vector dir, bool _)
            {
                if (dir.Length < 1e-6) dir = new Vector(1, 0);
                dir.Normalize();
                var n = new Vector(-dir.Y, dir.X);
                for (int k = 1; k < 8; k++)
                {
                    double a = Math.PI * k / 8;
                    outline.Add(c + n * (r * Math.Cos(a)) + dir * (r * Math.Sin(a)));
                }
            }

            static Point CatmullRom(Point p0, Point p1, Point p2, Point p3, double t)
            {
                double t2 = t * t, t3 = t2 * t;
                return new Point(
                    0.5 * (2 * p1.X + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3),
                    0.5 * (2 * p1.Y + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3));
            }

            public static Geometry Oval(Point c, double rx, double ry, double angle = 0)
            {
                var g = new EllipseGeometry(c, rx, ry);
                if (angle != 0) g.Transform = new RotateTransform(angle, c.X, c.Y);
                g.Freeze();
                return g;
            }

            /// <summary>Where a two-part limb bends: from joint a to end b with these lengths, bending to one side.</summary>
            public static Point Knee(Point a, Point b, double l1, double l2, double bend)
            {
                var v = b - a;
                double d = Math.Clamp(v.Length, Math.Abs(l1 - l2) + 0.01, l1 + l2 - 0.01);
                if (v.Length < 1e-6) v = new Vector(0, 1);
                v.Normalize();
                double x = (l1 * l1 - l2 * l2 + d * d) / (2 * d), y = Math.Sqrt(Math.Max(0, l1 * l1 - x * x));
                return a + v * x + new Vector(-v.Y, v.X) * (y * bend);
            }

            /// <summary>A hind leg: thigh, the backward-bending hock, and a paw.</summary>
            public void Hind(Point hip, Point paw, bool far, double thick = 1)
            {
                var hock = new Point(paw.X - 3.5, paw.Y - 7);
                var knee = Knee(hip, hock, 11, 10, -1);
                var g = Tube(new[] { hip, knee, hock, new Point(paw.X - 0.5, paw.Y - 2) }, new[] { 8.2 * thick, 4.4, 3.1, 2.8 });
                var p = Oval(new Point(paw.X + 1.2, paw.Y - 2), 4.4, 2.6);
                if (far) { Far(g, PartRole.Leg); Far(p, PartRole.Paw); } else { Near(g, PartRole.Leg); Near(p, PartRole.Paw); Toes(new Point(paw.X + 1.2, paw.Y - 2), 4.4, 2.6); }
            }

            /// <summary>A front leg: shoulder, elbow bending back, and a paw.</summary>
            public void Fore(Point shoulder, Point paw, bool far, double bend = 1)
            {
                var elbow = Knee(shoulder, new Point(paw.X, paw.Y - 2), 10, 10, bend);
                var g = Tube(new[] { shoulder, elbow, new Point(paw.X, paw.Y - 2) }, new[] { 5.8, 3.7, 2.9 });
                var p = Oval(new Point(paw.X + 1.2, paw.Y - 2), 4, 2.5);
                if (far) { Far(g, PartRole.Leg); Far(p, PartRole.Paw); } else { Near(g, PartRole.Leg); Near(p, PartRole.Paw); Toes(new Point(paw.X + 1.2, paw.Y - 2), 4, 2.5); }
            }

            public void Tail(IList<Point> pts, bool far = false, IList<double> radii = null)
            {
                if (Kind == PetKind.Fox) { FoxTail(pts, far); return; }
                if (Kind == PetKind.Dog) pts = DogTail(pts);
                var r = radii ?? Enumerable.Range(0, pts.Count).Select(i => (Kind == PetKind.Dog ? 4.0 : 4.4) - (Kind == PetKind.Dog ? 2.4 : 2.2) * i / (pts.Count - 1.0)).ToList();
                var g = Tube(pts, r, 34);
                if (far) Far(g, PartRole.Tail); else Near(g, PartRole.Tail);
            }

            /// <summary>A head seen from the side (facing right): skull, cheek, muzzle, ears, nose, whiskers and one eye.</summary>
            public void HeadSide(Point c, double tilt, bool closed, double earsBack = 0)
            {
                if (Kind == PetKind.Dog) { DogHeadSide(c, tilt, closed, earsBack); return; }
                if (Kind == PetKind.Fox) { FoxHeadSide(c, tilt, closed, earsBack); return; }
                var m = new RotateTransform(tilt, c.X, c.Y);
                Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
                // Far ear first (behind), then the head, then the near ear.
                EarShape(P(-1.5, -7.5), tilt - 8 - earsBack, 0.92, far: true);
                Near(Tube(new[] { P(-6.5, 0.5), P(-1, -1.2), P(4.5, 0.6), P(8.6, 2.8) }, new[] { 8.6, 10.2, 8.2, 5.2 }), PartRole.Head);
                Near(Oval(P(7.6, 4.6), 4.6, 3.6, tilt + 8), PartRole.Muzzle); // muzzle and chin
                EarShape(P(-5.5, -7.2), tilt - 22 - earsBack, 1.0, far: false);
                Nose(NoseAt(P(12.4, 2.4), 1.7, tilt));
                Mouth(P(12.2, 3.3), 1.05, tilt + 8, false);
                for (int i = 0; i < 3; i++) Whisker(P(9.5, 4.6 + i * 0.8), P(20 + i * 0.5, 2.5 + i * 3.4));
                Eyes.Add(new Eye { At = P(5.4, -1.5), Size = 3.4, Angle = tilt, Closed = closed });
            }

            /// <summary>A head turned toward the viewer: wide cheeks, both ears, both eyes, nose and whiskers.</summary>
            public void HeadFront(Point c, double tilt, bool closed, double twitch = 0)
            {
                if (Kind == PetKind.Dog) { DogHeadFront(c, tilt, closed, twitch); return; }
                if (Kind == PetKind.Fox) { FoxHeadFront(c, tilt, closed, twitch); return; }
                var m = new RotateTransform(tilt, c.X, c.Y);
                Point P(double x, double y) => m.Transform(new Point(c.X + x, c.Y + y));
                EarShape(P(-6.4, -7), tilt - 22, 1.0, far: false);
                EarShape(P(6.4, -7), tilt + 22 + twitch, 1.0, far: false, mirror: true);
                Near(Tube(new[] { P(-5.5, 0.5), P(0, -0.8), P(5.5, 0.5) }, new[] { 9.6, 10.4, 9.6 }), PartRole.Head);
                Near(Oval(P(0, 5.4), 5.6, 3.8, tilt), PartRole.Muzzle); // muzzle
                Nose(NoseAt(P(0, 2.8), 1.8, tilt));
                Mouth(P(0, 3.8), 1.0, tilt, true);
                for (int side = -1; side <= 1; side += 2)
                    for (int i = 0; i < 3; i++) _whiskers.Add((P(side * 3.4, 4.6 + i * 0.7), P(side * (16 + i), 2 + i * 3.4)));
                Eyes.Add(new Eye { At = P(-4.4, -1.5), Size = 3.6, Angle = tilt - 1, Closed = closed });
                Eyes.Add(new Eye { At = P(4.4, -1.5), Size = 3.6, Angle = tilt + 1, Closed = closed });
            }

            void EarShape(Point basePt, double angle, double size, bool far, bool mirror = false) => EarShape(basePt, angle, size, size, far, mirror);

            void EarShape(Point basePt, double angle, double size, double tall, bool far, bool mirror)
            {
                var m = new RotateTransform(angle, basePt.X, basePt.Y);
                double fx = mirror ? -1 : 1;
                Point Q(double x, double y) => m.Transform(new Point(basePt.X + x * size * fx, basePt.Y + y * tall));
                var outer = new StreamGeometry();
                using (var ctx = outer.Open())
                {
                    ctx.BeginFigure(Q(-5.2, 2), true, true);
                    ctx.QuadraticBezierTo(Q(-3.8, -6), Q(0.3, -10.5), true, true);   // outer edge up to the tip
                    ctx.QuadraticBezierTo(Q(3.4, -5.5), Q(5.4, 1.5), true, true);    // inner edge down
                    ctx.QuadraticBezierTo(Q(0, 3.4), Q(-5.2, 2), true, true);
                }
                outer.Freeze();
                var inner = new StreamGeometry();
                using (var ctx = inner.Open())
                {
                    ctx.BeginFigure(Q(-2.6, 0.5), true, true);
                    ctx.QuadraticBezierTo(Q(-1.8, -4.6), Q(0.3, -7.6), true, true);
                    ctx.QuadraticBezierTo(Q(2, -3.8), Q(2.9, 0.4), true, true);
                    ctx.QuadraticBezierTo(Q(0, 1.4), Q(-2.6, 0.5), true, true);
                }
                inner.Freeze();
                if (far) { Far(outer, PartRole.Ear); return; }
                Ear(outer, inner);
                // Wisps of fur growing out of the ear.
                EarFur(Q(-2.2, 1.6), Q(-0.6, -4.2));
                EarFur(Q(0.2, 1.8), Q(0.8, -5.0));
                EarFur(Q(2.4, 1.4), Q(1.6, -3.6));
            }

            public static Geometry NoseAt(Point p, double s, double angle)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(p.X - s, p.Y - s * 0.5), true, true);
                    ctx.QuadraticBezierTo(new Point(p.X, p.Y - s * 0.9), new Point(p.X + s, p.Y - s * 0.5), true, true);
                    ctx.QuadraticBezierTo(new Point(p.X + s * 0.3, p.Y + s * 0.4), new Point(p.X, p.Y + s * 0.6), true, true);
                    ctx.QuadraticBezierTo(new Point(p.X - s * 0.3, p.Y + s * 0.4), new Point(p.X - s, p.Y - s * 0.5), true, true);
                }
                g.Transform = new RotateTransform(angle, p.X, p.Y);
                g.Freeze();
                return g;
            }
        }

        // ---------------- the poses (facing right, feet at 0,0, up is negative y) ----------------

        static double S(double u) => Math.Sin(2 * Math.PI * u);
        static Point Pt(double x, double y) => new Point(x, y);

        static void Pose(Rig r, Anim a, double u)
        {
            switch (a)
            {
                case Anim.Walk: Walk(r, u); break;
                case Anim.Sit: Sit(r, u, SitKind.Idle); break;
                case Anim.Groom: Sit(r, u, SitKind.Groom); break;
                case Anim.Purr: Sit(r, u, SitKind.Purr); break;
                case Anim.Swat: Sit(r, u, SitKind.Swat); break;
                case Anim.Sleep: Sleep(r, u); break;
                case Anim.Stretch: Stretch(r, u); break;
                case Anim.Crouch: Crouch(r, S(u) * 1.6, 0); break;
                case Anim.Land: Crouch(r, 0, 1 - u); break;
                case Anim.Leap: Leap(r, u); break;
                case Anim.Climb: Climb(r, u); break;
                case Anim.Held: Held(r, u); break;
                case Anim.Kick: Kick(r, u); break;
            }
        }

        /// <summary>A walk cycle: each foot plants and pushes back, then lifts and swings forward (hind, fore, hind, fore).</summary>
        static void Walk(Rig r, double u)
        {
            double bob = S(2 * u) * 0.9;
            Point Foot(double baseX, double phase)
            {
                double s = (u + phase) % 1, stride = 21;
                if (s < 0.6) return Pt(baseX + stride * (0.5 - s / 0.6), 0);
                double k = (s - 0.6) / 0.4;
                return Pt(baseX + stride * (-0.5 + k), -Math.Sin(Math.PI * k) * 5.5);
            }
            // Hips and shoulders rise and fall out of step (each over the leg that's pushing), the head stays steadier.
            double hip = S(2 * u + 0.2) * 1.2, sh = S(2 * u) * 1.2;
            var hipPt = Pt(-19, -24 + hip); var shPt = Pt(15, -24 + sh);
            r.Hind(hipPt, Foot(-17, 0.5), far: true);
            r.Fore(shPt, Foot(17, 0.75), far: true);
            // The tail: a wave rolling from the base to the tip.
            var tailBase = new[] { Pt(-27, -31), Pt(-35, -36), Pt(-39, -45), Pt(-37, -55), Pt(-31, -66), Pt(-26, -65) };
            var tail = new Point[tailBase.Length];
            for (int i = 0; i < tail.Length; i++)
            {
                double amp = 0.3 + i * 0.75;
                tail[i] = Pt(tailBase[i].X + S(u - i * 0.1) * amp, tailBase[i].Y + (i == 0 ? hip : S(u - i * 0.1 + 0.25) * amp * 0.35));
            }
            r.Tail(tail);
            r.Near(Rig.Tube(new[] { Pt(-24, -29 + hip), Pt(-8, -30 + (hip + sh) * 0.5), Pt(8, -29.5 + sh), Pt(18, -32 + sh), Pt(25, -38 + sh) },
                            new[] { 10.4, 9.6, 10.6, 9.4, 6.4 }));
            r.Hind(hipPt, Foot(-17, 0), far: false);
            r.Fore(shPt, Foot(17, 0.25), far: false);
            r.HeadSide(Pt(33, -43 + sh * 0.45 + S(2 * u + 0.5) * 0.4), -4 + S(2 * u + 0.3) * 1.4, false);
        }

        /// <summary>A bump from 0 up to 1 and back, centred on c with this half-width (for one-off twitches in a loop).</summary>
        static double Bump(double u, double c, double w) { double d = (u - c) / w; return Math.Abs(d) >= 1 ? 0 : 0.5 + 0.5 * Math.Cos(Math.PI * d); }

        enum SitKind { Idle, Groom, Purr, Swat }

        /// <summary>Sitting tall on its haunches, tail wrapped round its front paws; also grooming, purring and swatting.</summary>
        static void Sit(Rig r, double u, SitKind kind)
        {
            double breath = 1 + S(u) * 0.015;
            // Far front leg, then the round haunch and the chest.
            r.Fore(Pt(4, -25), Pt(7, 0), far: true, bend: 0.25);
            r.Near(Rig.Tube(new[] { Pt(-15, -11), Pt(-8, -13) }, new[] { 11.5 * breath, 12.5 * breath }));
            r.Near(Rig.Tube(new[] { Pt(-9, -13), Pt(-3, -25), Pt(4, -35), Pt(8, -40) }, new[] { 11.5 * breath, 10 * breath, 8.6, 6.4 }));
            r.Near(Rig.Oval(Pt(-3, -2.2), 6.4, 2.9)); // hind paw peeking out in front
            // Near front leg: down to the ground, lifted to the mouth (grooming), kneading (purr) or swatting.
            switch (kind)
            {
                case SitKind.Groom:
                    r.Fore(Pt(7, -27), Pt(15 + S(u) * 0.8, -36 + S(u) * 1.2), far: false, bend: -1);
                    break;
                case SitKind.Purr:
                    r.Fore(Pt(7, -26), Pt(11, -Math.Max(0, S(u)) * 3), far: false, bend: 0.25);
                    break;
                case SitKind.Swat:
                {
                    // Up (0–0.35), a fast smack forward (0.35–0.5), then back down.
                    Point paw = u < 0.35 ? Lerp(Pt(11, 0), Pt(17, -36), Smooth(u / 0.35))
                              : u < 0.5 ? Lerp(Pt(17, -36), Pt(34, -24), Smooth((u - 0.35) / 0.15))
                              : Lerp(Pt(34, -24), Pt(11, 0), Smooth((u - 0.5) / 0.5));
                    r.Fore(Pt(7, -28), paw, far: false, bend: u < 0.5 ? -1 : 0.4);
                    break;
                }
                default:
                    r.Fore(Pt(7, -26), Pt(11, 0), far: false, bend: 0.25);
                    break;
            }
            // The tail tip curls up and flicks twice a loop; the flick rolls along the last part of the tail.
            double flick = Bump(u, 0.2, 0.12) + Bump(u, 0.62, 0.1) * 0.8;
            double ripple = S(u * 2) * 0.6;
            r.Tail(new[] { Pt(-24, -5), Pt(-27, 0), Pt(-17, 2.4), Pt(-3, 2.6 - flick * 0.3), Pt(10, 1.6 - flick * 1.4 + ripple * 0.4), Pt(17 + flick * 1.5, -2 - flick * 5.5 + ripple) });
            switch (kind)
            {
                case SitKind.Groom: r.HeadSide(Pt(12, -42 + S(u) * 1), 26 + S(u) * 3, true); break;
                case SitKind.Swat: r.HeadSide(Pt(10, -49), -4, false, earsBack: 14); break;
                case SitKind.Purr: r.HeadFront(Pt(8, -50 + S(u) * 0.4), S(u) * 3, true); break;
                default:
                {
                    // Looking about: a slow sway, a curious head tilt, and an ear that twitches now and then.
                    double curious = Bump(u, 0.45, 0.14) * 11;
                    r.HeadFront(Pt(8 + curious * 0.08, -50 + Bump(u, 0.45, 0.14) * 0.6), S(u) * 2.2 + curious, false, twitch: Bump(u, 0.82, 0.04) * 22);
                    break;
                }
            }
        }

        /// <summary>Curled up asleep: a loaf with its head tucked in and the tail around the front, breathing slowly.</summary>
        static void Sleep(Rig r, double u)
        {
            double b = 1 + S(u) * 0.045;
            r.Near(Rig.Tube(new[] { Pt(-19, -9 * b), Pt(-6, -12.5 * b), Pt(8, -11 * b) }, new[] { 9.6 * b, 11 * b, 9.6 * b }));
            r.Near(Rig.Oval(Pt(13, -2.4), 5.2, 2.6)); // tucked front paws
            r.HeadSide(Pt(14, -13 + (b - 1) * 4), 14, true, earsBack: 10 - Bump(u, 0.7, 0.06) * 14);
            double tw = Bump(u, 0.35, 0.08);
            r.Tail(new[] { Pt(-24, -6), Pt(-28, 0), Pt(-18, 3.4), Pt(0, 3.6), Pt(16, 2.6 - tw * 0.8), Pt(25 + tw, -1 - tw * 3.5) });
        }

        /// <summary>The big front stretch: chest down, paws out, rear up, then back to standing.</summary>
        static void Stretch(Rig r, double u)
        {
            double k = Math.Sin(Math.PI * Math.Min(1, u * 1.15));
            r.Hind(Pt(-18, -21 - 3 * k), Pt(-16, 0), far: true);
            r.Fore(Pt(15, -18 + 7 * k), Pt(20 + 13 * k, 0), far: true, bend: 0.2);
            r.Tail(new[] { Pt(-26, -27 - 3 * k), Pt(-33, -35), Pt(-35, -46 - 4 * k), Pt(-30, -56 - 5 * k), Pt(-24, -58 - 5 * k) });
            r.Near(Rig.Tube(new[] { Pt(-23, -26 - 3 * k), Pt(-6, -24 - k), Pt(9, -20 + 5 * k), Pt(18, -21 + 9 * k), Pt(24, -26 + 12 * k) },
                            new[] { 10.4, 9.6, 10.6, 9.4, 6.4 }));
            r.Hind(Pt(-18, -21 - 3 * k), Pt(-19, 0), far: false);
            r.Fore(Pt(15, -18 + 7 * k), Pt(24 + 13 * k, 0), far: false, bend: 0.2);
            r.HeadSide(Pt(32, -31 + 16 * k), -4 + 10 * k, k > 0.55, earsBack: 12 * k);
        }

        /// <summary>Low and coiled, ready to pounce (with a little bottom wiggle), or squashing down from a landing.</summary>
        static void Crouch(Rig r, double wiggle, double squash)
        {
            double low = 5 + squash * 3;
            r.Hind(Pt(-19 + wiggle, -19 + low), Pt(-21 + wiggle * 0.5, 0), far: true, thick: 1.1);
            r.Fore(Pt(15, -19 + low), Pt(21, 0), far: true, bend: 0.6);
            r.Tail(new[] { Pt(-27 + wiggle, -22 + low), Pt(-36, -21 + low), Pt(-45, -22 + low + wiggle), Pt(-53, -19 + low), Pt(-58, -15 + low) });
            r.Near(Rig.Tube(new[] { Pt(-24 + wiggle, -23 + low), Pt(-8, -23 + low), Pt(8, -22.5 + low), Pt(18, -25 + low), Pt(26, -29 + low) },
                            new[] { 10.4, 9.4, 10.4, 9.2, 6.4 }));
            r.Hind(Pt(-19 + wiggle, -19 + low), Pt(-23 + wiggle * 0.5, 0), far: false, thick: 1.1);
            r.Fore(Pt(15, -19 + low), Pt(24, 0), far: false, bend: 0.6);
            r.HeadSide(Pt(34, -33 + low * 0.8), -2, false, earsBack: 6);
        }

        /// <summary>In the air: 0 = springing up (front paws reaching), 2 = floating, 4 = coming down (paws out to land).</summary>
        static void Leap(Rig r, double u)
        {
            double k = u * 1.25; // 0 .. 1
            Point fore = Lerp(Pt(36, -36), Pt(30, -6), k), hind = Lerp(Pt(-42, -10), Pt(-20, -4), k);
            r.Hind(Pt(-19, -22), Lerp(hind, Pt(hind.X + 4, hind.Y - 3), 0.5), far: true);
            r.Fore(Pt(15, -24), Pt(fore.X - 3, fore.Y + 2), far: true, bend: 0.6);
            r.Tail(new[] { Pt(-27, -26), Pt(-37, -27), Pt(-47, -29 + k * 4), Pt(-56, -28 + k * 8), Pt(-62, -24 + k * 12) });
            r.Near(Rig.Tube(new[] { Pt(-25, -25), Pt(-8, -26.5), Pt(8, -27), Pt(18, -29), Pt(26, -34) }, new[] { 9.8, 8.8, 10, 9, 6.4 }));
            r.Hind(Pt(-19, -22), hind, far: false);
            r.Fore(Pt(15, -24), fore, far: false, bend: 0.6);
            r.HeadSide(Pt(34, -40), -4 + k * 12, false, earsBack: 8);
        }

        /// <summary>Climbing up a wall on its right: front paws at the top (0,0), body hanging below, paws reaching in turn.</summary>
        static void Climb(Rig r, double u)
        {
            double a = S(u) * 4, b = S(u + 0.5) * 4;
            r.Fore(Pt(-9, 6), Pt(-1, -2 + a), far: true, bend: -0.6);
            r.Hind(Pt(-12, 40), Pt(-1, 34 + b), far: true);
            r.Tail(new[] { Pt(-14, 46), Pt(-17, 56), Pt(-15 + b * 0.5, 66), Pt(-18 + b, 76), Pt(-22 + b, 82) });
            r.Near(Rig.Tube(new[] { Pt(-14, 46), Pt(-15, 32), Pt(-14, 18), Pt(-12, 6), Pt(-10, -2) }, new[] { 10.2, 9.4, 10.4, 9, 6.4 }));
            r.Hind(Pt(-12, 40), Pt(-1, 32 - b), far: false);
            r.Fore(Pt(-9, 6), Pt(-1, 0 - a), far: false, bend: -0.6);
            r.HeadSide(Pt(-6, -10), -70, false);
        }

        /// <summary>Dangling when picked up: hanging from the scruff, legs loose, tail swinging.</summary>
        static void Held(Rig r, double u)
        {
            double sw = S(u) * 4;
            r.Fore(Pt(4, -42), Pt(8 + sw * 0.2, -28), far: true, bend: 0.3);
            r.Hind(Pt(4, -14), Pt(6 + sw * 0.3, 2), far: true);
            r.Tail(new[] { Pt(0, -10), Pt(1, -2), Pt(sw * 0.5, 6), Pt(sw, 14), Pt(sw * 1.4, 22) });
            r.Near(Rig.Tube(new[] { Pt(0, -52), Pt(-1, -38), Pt(0, -24), Pt(0, -12) }, new[] { 7, 9.6, 10.4, 9 }));
            r.Fore(Pt(-4, -42), Pt(-8 - sw * 0.2, -28), far: false, bend: -0.3);
            r.Hind(Pt(-4, -14), Pt(-5 - sw * 0.3, 2), far: false);
            r.HeadFront(Pt(0, -62), sw * 0.8, false);
        }

        /// <summary>
        /// Bunny-kicking the pointer: rolled onto its side, front paws hugging the prey at about (18, -24), back feet
        /// pedalling hard against it, tail lashing, ears back.
        /// </summary>
        static void Kick(Rig r, double u)
        {
            double k1 = S(u), k2 = S(u + 0.5);
            r.Tail(new[] { Pt(-24, -7), Pt(-34, -6), Pt(-42, -10 + k1 * 5), Pt(-50, -8 + k2 * 6), Pt(-56, -12 + k1 * 6) }, far: true);
            // Far back leg kicks too, half a beat apart from the near one.
            r.Hind(Pt(-16, -12), Pt(6 + k2 * 5, -24 - k2 * 3), far: true);
            r.Fore(Pt(10, -14), Pt(16, -30), far: true, bend: -1);
            r.Near(Rig.Tube(new[] { Pt(-22, -9), Pt(-7, -11.5), Pt(8, -12), Pt(17, -15), Pt(22, -20) }, new[] { 9.6, 10, 10.4, 8.8, 6.4 }));
            r.Hind(Pt(-16, -12), Pt(4 + k1 * 6, -18 - k1 * 4), far: false);
            r.Fore(Pt(13, -15), Pt(22, -27), far: false, bend: -1);
            r.HeadSide(Pt(27, -26), 32, false, earsBack: 20);
        }

        static Point Lerp(Point a, Point b, double k) => new Point(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k);
        static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
    }
}
