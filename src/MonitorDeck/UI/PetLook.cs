using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace MonitorDeck.UI
{
    /// <summary>The kinds of desktop pet: three drawn ones, and any picture you give it.</summary>
    public enum PetKind { Cat, Chinchilla, Hamster, Picture, Dog, Fox, Bunny, GuineaPig, Hedgehog }

    /// <summary>How a coat is marked: plain, a lighter belly, tabby stripes, patches (calico, panda), darker "points" (Siamese), or dark socks and ears with a pale belly (fox).</summary>
    public enum Marking { None, Belly, Stripes, Patches, Points, Socks }

    /// <summary>Which part of the body a shape is (so a skin can color ears, legs and tail differently). Spines: a hedgehog's quills (the pattern color).</summary>
    public enum PartRole { Body, Head, Muzzle, Ear, Leg, Tail, Spines, Paw }

    public static class PetKinds
    {
        /// <summary>A kind from its name in settings ("Guinea pig" as well as "GuineaPig"); a cat if it isn't known.</summary>
        public static PetKind Parse(string s) => Enum.TryParse<PetKind>((s ?? "").Replace(" ", ""), true, out var k) ? k : PetKind.Cat;
        /// <summary>Kinds drawn on the cat's four-legged rig.</summary>
        public static bool Quadruped(PetKind k) => k is PetKind.Cat or PetKind.Dog or PetKind.Fox;
    }

    /// <summary>
    /// A pet's skin: its fur, belly, marking colors and style, eyes, inner ears and nose, turned into the brushes and
    /// pens the drawing uses. Light coats get a soft dark outline instead of the light rim dark coats get.
    /// </summary>
    public sealed class PetLook
    {
        public string Id, Name;
        public Color Fur, Belly, Pattern, Pattern2, Eye, EarInner, Nose;
        public Marking Marking;

        public Brush Near, Far, PointsNear, PointsFar, EarBrush, NoseBrush, Iris, PatternBrush, Pattern2Brush;
        public Brush MuzzleNear, Gloss, CastShadow, Blush, NoseShine, SpineNear, SpineFar, Tongue, SockNear, SockFar;
        Color[] _sockStops;
        public Pen Rim, Seam, Whisker, ClosedEye, EdgeShade, Line, EarFur, FurFlick, QuillTip;
        public bool Dark;
        Color[] _nearStops, _pointStops, _muzzleStops;
        Color _farTop, _farBottom, _pointsFarTop, _pointsFarBottom;
        static readonly double[] StopAt = { 0, 0.35, 0.78, 1 };

        public PetLook(string name, Color fur, Color belly, Color pattern, Color pattern2, Marking marking, Color eye, Color ear, Color nose)
        {
            Name = name; Fur = fur; Belly = belly; Pattern = pattern; Pattern2 = pattern2; Marking = marking; Eye = eye; EarInner = ear; Nose = nose;
            Id = $"{name}|{fur}|{belly}|{pattern}|{pattern2}|{marking}|{eye}|{ear}|{nose}";
            Build();
        }

        static Color Mix(Color a, Color b, double k) => Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));
        static readonly Color White = Colors.White, Black = Color.FromRgb(6, 6, 8);
        public static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;

        static Brush Frozen(Brush b) { b.Freeze(); return b; }
        static Pen Pen(Color c, double w) { var p = new System.Windows.Media.Pen(new SolidColorBrush(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }

        static Color[] Stops(Color main, Color bottom) =>
            new[] { Mix(main, White, Luma(main) < 0.3 ? 0.2 : 0.16), main, Mix(main, bottom, 0.6), bottom };

        static Brush Coat(Color[] stops)
        {
            var g = new GradientStopCollection();
            for (int i = 0; i < stops.Length; i++) g.Add(new GradientStop(stops[i], StopAt[i]));
            return Frozen(new LinearGradientBrush(g, 90));
        }

        static Color Along(Color[] stops, double v)
        {
            for (int i = 1; i < StopAt.Length; i++)
                if (v <= StopAt[i]) return Mix(stops[i - 1], stops[i], (v - StopAt[i - 1]) / (StopAt[i] - StopAt[i - 1]));
            return stops[^1];
        }

        /// <summary>The coat color of a part at a height within it (0 top, 1 bottom), for the fur tufts round its edge.</summary>
        public Color CoatAt(PartRole role, bool far, double v)
        {
            v = Math.Clamp(v, 0, 1);
            bool points = UsesPoints(role);
            if (far) return points ? Mix(_pointsFarTop, _pointsFarBottom, v) : Mix(_farTop, _farBottom, v);
            if (Marking == Marking.Socks && role == PartRole.Leg) return Along(_sockStops, v);
            if (points) return Along(_pointStops, v);
            return Along(role == PartRole.Muzzle ? _muzzleStops : _nearStops, v);
        }

        void Build()
        {
            double l = Luma(Fur);
            var bottom = Marking is Marking.Belly or Marking.Patches or Marking.Socks ? Belly : Mix(Fur, Black, 0.38);
            Dark = l < 0.33;
            _nearStops = Stops(Fur, bottom);
            Near = Coat(_nearStops);
            _farTop = Mix(Fur, Black, 0.35); _farBottom = Mix(Fur, Black, 0.6);
            Far = Frozen(new LinearGradientBrush(_farTop, _farBottom, 90));
            _pointStops = Stops(Pattern, Mix(Pattern, Black, 0.3));
            PointsNear = Coat(_pointStops);
            _pointsFarTop = Mix(Pattern, Black, 0.3); _pointsFarBottom = Mix(Pattern, Black, 0.55);
            PointsFar = Frozen(new LinearGradientBrush(_pointsFarTop, _pointsFarBottom, 90));
            // A paler muzzle and chin (toward the belly color, or just a touch lighter on plain coats).
            bool bellied = Marking is Marking.Belly or Marking.Patches or Marking.Socks;
            var muzzle = bellied ? Mix(Fur, Belly, 0.6) : Mix(Fur, White, Dark ? 0.07 : 0.12);
            _muzzleStops = Stops(muzzle, bellied ? Belly : Mix(muzzle, Black, 0.2));
            MuzzleNear = Coat(_muzzleStops);
            // Volume: a soft light from above-front, and the edges turning away into shadow.
            Gloss = Frozen(new RadialGradientBrush(new GradientStopCollection
            {
                new GradientStop(Dark ? Color.FromArgb(70, 190, 200, 235) : Color.FromArgb(52, 255, 255, 255), 0),
                new GradientStop(Dark ? Color.FromArgb(0, 190, 200, 235) : Color.FromArgb(0, 255, 255, 255), 0.5),
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.72),
                new GradientStop(Color.FromArgb(Dark ? (byte)70 : (byte)55, 0, 0, 0), 1),
            }) { GradientOrigin = new Point(0.42, 0.18), Center = new Point(0.48, 0.38), RadiusX = 0.7, RadiusY = 0.78 });
            EdgeShade = Pen(Color.FromArgb(Dark ? (byte)55 : (byte)26, 0, 0, 0), 3.4);
            CastShadow = Frozen(new SolidColorBrush(Color.FromArgb(Dark ? (byte)85 : (byte)48, 0, 0, 0)));
            Blush = Frozen(new RadialGradientBrush(Color.FromArgb(120, 255, 120, 150), Color.FromArgb(0, 255, 120, 150)));
            NoseShine = Frozen(new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)));
            EarBrush = Frozen(new LinearGradientBrush(EarInner, Mix(EarInner, Black, 0.55), 90));
            NoseBrush = Frozen(new SolidColorBrush(Nose));
            Iris = Frozen(new RadialGradientBrush(new GradientStopCollection
            {
                new GradientStop(Mix(Eye, White, 0.55), 0), new GradientStop(Eye, 0.55), new GradientStop(Mix(Eye, Black, 0.45), 1),
            }));
            PatternBrush = Frozen(new SolidColorBrush(Color.FromArgb(Marking == Marking.Stripes ? (byte)165 : (byte)225, Pattern.R, Pattern.G, Pattern.B)));
            Pattern2Brush = Frozen(new SolidColorBrush(Color.FromArgb(235, Pattern2.R, Pattern2.G, Pattern2.B)));
            // Dark coats: a light rim so they show on dark wallpapers. Light coats: a soft dark outline instead.
            var dark = Mix(Fur, Black, 0.6);
            Rim = l < 0.33 ? Pen(Color.FromArgb(120, 168, 176, 205), 2.6) : Pen(Color.FromArgb(150, dark.R, dark.G, dark.B), 2.2);
            Seam = l < 0.33 ? Pen(Color.FromArgb(38, 160, 166, 190), 0.9) : Pen(Color.FromArgb(70, dark.R, dark.G, dark.B), 0.8);
            Whisker = l < 0.45 ? Pen(Color.FromArgb(110, 225, 228, 240), 0.55) : Pen(Color.FromArgb(150, 70, 66, 70), 0.5);
            ClosedEye = Pen(l < 0.4 ? Mix(Eye, White, 0.2) : Mix(Fur, Black, 0.7), 1.1);
            var ink = Mix(Fur, Black, 0.72);
            Line = Dark ? Pen(Color.FromArgb(120, 150, 156, 182), 0.6) : Pen(Color.FromArgb(190, ink.R, ink.G, ink.B), 0.6);
            EarFur = Dark ? Pen(Color.FromArgb(110, 175, 178, 195), 0.45) : Pen(Color.FromArgb(200, 255, 255, 255), 0.5);
            FurFlick = Dark ? Pen(Color.FromArgb(55, 170, 178, 210), 0.5) : Pen(Color.FromArgb(60, ink.R, ink.G, ink.B), 0.5);
            // Hedgehog quills: the pattern color, darker at the roots, with pale tips.
            SpineNear = Coat(Stops(Mix(Pattern, White, 0.1), Mix(Pattern, Black, 0.35)));
            SpineFar = Frozen(new LinearGradientBrush(Mix(Pattern, Black, 0.3), Mix(Pattern, Black, 0.55), 90));
            QuillTip = Pen(Color.FromArgb(200, Mix(Belly, White, 0.4).R, Mix(Belly, White, 0.4).G, Mix(Belly, White, 0.4).B), 0.7);
            Tongue = Frozen(new LinearGradientBrush(Color.FromRgb(246, 128, 150), Color.FromRgb(214, 82, 108), 90));
            // Socks: the leg starts the coat color at the hip and turns dark below the knee.
            _sockStops = new[] { Fur, Fur, Mix(Pattern, Fur, 0.15), Pattern };
            SockNear = Coat(_sockStops);
            SockFar = Frozen(new LinearGradientBrush(new GradientStopCollection { new GradientStop(_farTop, 0), new GradientStop(_farTop, 0.35), new GradientStop(_pointsFarTop, 0.78), new GradientStop(_pointsFarBottom, 1) }, 90));
        }

        bool UsesPoints(PartRole role) =>
            Marking == Marking.Points ? role is PartRole.Ear or PartRole.Leg or PartRole.Paw or PartRole.Tail or PartRole.Muzzle
            : Marking == Marking.Socks && role is PartRole.Ear or PartRole.Paw;

        public Brush NearFor(PartRole role) => role == PartRole.Spines ? SpineNear : Marking == Marking.Socks && role == PartRole.Leg ? SockNear : UsesPoints(role) ? PointsNear
            : role == PartRole.Muzzle ? MuzzleNear : Near;
        public Brush FarFor(PartRole role) => role == PartRole.Spines ? SpineFar : Marking == Marking.Socks && role == PartRole.Leg ? SockFar : UsesPoints(role) ? PointsFar : Far;

        /// <summary>Stripes or patches painted onto one near part (clipped to it, so they follow its shape).</summary>
        public void PaintPattern(DrawingContext dc, Geometry g, PartRole role, int index)
        {
            if (Marking is not (Marking.Stripes or Marking.Patches)) return;
            if (role is PartRole.Ear or PartRole.Muzzle or PartRole.Spines or PartRole.Paw) return;
            var b = g.Bounds;
            if (b.IsEmpty || b.Width < 1) return;
            dc.PushClip(g);
            if (Marking == Marking.Stripes)
            {
                if (role == PartRole.Head)
                {
                    // Tabby "M" on the forehead: three tapering strokes.
                    for (int i = -1; i <= 1; i++)
                    {
                        var p0 = new Point(b.Left + b.Width * (0.5 + i * 0.17), b.Top - 1);
                        var p1 = new Point(b.Left + b.Width * (0.47 + i * 0.12), b.Top + b.Height * 0.34);
                        dc.DrawGeometry(PatternBrush, null, Taper(p0, new Point((p0.X + p1.X) / 2 + i * 0.8, (p0.Y + p1.Y) / 2), p1, 1.5, 0.2));
                    }
                }
                else if (b.Height > b.Width * 1.15)
                {
                    // A tall part (a leg, a sitting chest, a hanging tail): bands across it, curving round.
                    double gap = role == PartRole.Body ? 8.5 : 6.5, w = role == PartRole.Body ? 2.6 : 1.8;
                    for (double y = b.Top + gap * 0.7; y < b.Bottom - 2; y += gap)
                        dc.DrawGeometry(PatternBrush, null, Taper(new Point(b.Left - 1, y), new Point(b.Left + b.Width * 0.5, y + 2.2), new Point(b.Right + 1, y + 0.6), w, w * 0.45));
                }
                else
                {
                    // A long part (a walking body, a tail out behind): stripes down from the back, tapering off toward the belly.
                    double gap = role == PartRole.Body ? 8.5 : 6, w = role == PartRole.Body ? 3.0 : 2.0;
                    double reach = role == PartRole.Body ? 0.68 : 1.1;
                    int n = 0;
                    for (double x = b.Left + gap * 0.6; x < b.Right - 1; x += gap, n++)
                    {
                        var p0 = new Point(x + 1.5, b.Top - 2);
                        var p1 = new Point(x - 2.5 + (n % 2) * 1.2, b.Top + b.Height * reach * (n % 3 == 1 ? 0.8 : 1));
                        dc.DrawGeometry(PatternBrush, null, Taper(p0, new Point((p0.X + p1.X) / 2 + 1.6, (p0.Y + p1.Y) / 2), p1, w, 0.25));
                    }
                }
            }
            else
            {
                // Patches: a few soft blobs placed by the part's own shape, so they move with it from frame to frame.
                var rnd = new Random(index * 7919 + (int)role * 104729 + Id.Length);
                int n = role == PartRole.Body ? 3 : role == PartRole.Head ? 2 : 1;
                for (int i = 0; i < n; i++)
                {
                    var c = new Point(b.Left + b.Width * (0.15 + rnd.NextDouble() * 0.7), b.Top + b.Height * (0.05 + rnd.NextDouble() * 0.55));
                    double rx = b.Width * (0.18 + rnd.NextDouble() * 0.16), ry = b.Height * (0.22 + rnd.NextDouble() * 0.2);
                    dc.DrawEllipse(i % 2 == 0 ? PatternBrush : Pattern2Brush, null, c, rx, ry);
                }
            }
            dc.Pop();
        }

        /// <summary>A brush-stroke shape along a curve from a (through c) to e, its width going from w0 to w1.</summary>
        public static Geometry Taper(Point a, Point c, Point e, double w0, double w1)
        {
            const int n = 8;
            var l = new Point[n + 1]; var r = new Point[n + 1];
            for (int i = 0; i <= n; i++)
            {
                double t = (double)i / n, mt = 1 - t;
                var p = new Point(mt * mt * a.X + 2 * mt * t * c.X + t * t * e.X, mt * mt * a.Y + 2 * mt * t * c.Y + t * t * e.Y);
                var d = new Vector(2 * mt * (c.X - a.X) + 2 * t * (e.X - c.X), 2 * mt * (c.Y - a.Y) + 2 * t * (e.Y - c.Y));
                if (d.Length < 1e-6) d = new Vector(1, 0);
                d.Normalize();
                var nv = new Vector(-d.Y, d.X) * ((w0 + (w1 - w0) * t) / 2);
                l[i] = p + nv; r[i] = p - nv;
            }
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(l[0], true, true);
                ctx.PolyLineTo(l.Skip(1).ToList(), true, true);
                ctx.PolyLineTo(r.Reverse().ToList(), true, true);
            }
            g.Freeze();
            return g;
        }

        // ---------------- the built-in skins ----------------

        static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        static readonly Color CatEar = C("#704654"), PinkEar = C("#D9A0A8"), PinkNose = C("#E294A2"), DarkNose = C("#603A46"), DogNose = C("#1E1A1C");

        static readonly Dictionary<PetKind, PetLook[]> Builtin = new Dictionary<PetKind, PetLook[]>
        {
            [PetKind.Cat] = new[]
            {
                new PetLook("Black", C("#1E1E26"), C("#1E1E26"), C("#000000"), C("#000000"), Marking.None, C("#C4E23C"), CatEar, DarkNose),
                new PetLook("Orange tabby", C("#D98430"), C("#F4CC94"), C("#93501A"), C("#93501A"), Marking.Stripes, C("#E0B030"), C("#C9787E"), PinkNose),
                new PetLook("Grey tabby", C("#8C9098"), C("#D2D4D8"), C("#46484E"), C("#46484E"), Marking.Stripes, C("#8CC040"), C("#B98A94"), C("#9A6C76")),
                new PetLook("Calico", C("#F3EFE7"), C("#FFFFFF"), C("#D98A3A"), C("#2C2624"), Marking.Patches, C("#D8A830"), PinkEar, PinkNose),
                new PetLook("Siamese", C("#EFE3CE"), C("#F7F0E4"), C("#4A3329"), C("#4A3329"), Marking.Points, C("#5AA8EA"), C("#5A4038"), C("#3E2C26")),
                new PetLook("Snow white", C("#F5F5F7"), C("#FFFFFF"), C("#DDDDE2"), C("#DDDDE2"), Marking.None, C("#6CB2F2"), PinkEar, PinkNose),
            },
            [PetKind.Chinchilla] = new[]
            {
                new PetLook("Standard grey", C("#8E929A"), C("#EAEAEC"), C("#5E6168"), C("#5E6168"), Marking.Belly, C("#1C1C22"), PinkEar, C("#C88A94")),
                new PetLook("Beige", C("#D9C4A6"), C("#F5EDE0"), C("#B49E80"), C("#B49E80"), Marking.Belly, C("#7A2833"), PinkEar, PinkNose),
                new PetLook("Black velvet", C("#2C2C32"), C("#DCDCE0"), C("#18181C"), C("#18181C"), Marking.Belly, C("#1C1C22"), C("#8A6670"), C("#8A6670")),
                new PetLook("White", C("#F3F3F5"), C("#FFFFFF"), C("#D6D6DC"), C("#D6D6DC"), Marking.None, C("#24242A"), PinkEar, PinkNose),
            },
            [PetKind.Hamster] = new[]
            {
                new PetLook("Golden", C("#DA9C54"), C("#F7E8CF"), C("#B0743A"), C("#B0743A"), Marking.Belly, C("#141418"), PinkEar, PinkNose),
                new PetLook("Panda", C("#F4F2EE"), C("#FFFFFF"), C("#2A2726"), C("#2A2726"), Marking.Patches, C("#141418"), PinkEar, PinkNose),
                new PetLook("Cinnamon", C("#C47440"), C("#F2DBC0"), C("#9A5428"), C("#9A5428"), Marking.Belly, C("#8C2A32"), PinkEar, PinkNose),
                new PetLook("Grey dwarf", C("#8E9096"), C("#ECEAE6"), C("#4C4E54"), C("#4C4E54"), Marking.Belly, C("#141418"), PinkEar, PinkNose),
                new PetLook("Snow white", C("#F8F5EF"), C("#FFFFFF"), C("#E2DED6"), C("#E2DED6"), Marking.None, C("#A0283A"), PinkEar, PinkNose),
            },
            [PetKind.Dog] = new[]
            {
                new PetLook("Golden", C("#D9A456"), C("#F3DDB0"), C("#B07A36"), C("#B07A36"), Marking.Belly, C("#6B3E1E"), C("#C98C70"), DogNose),
                new PetLook("Black lab", C("#26242C"), C("#26242C"), C("#000000"), C("#000000"), Marking.None, C("#7A4A22"), C("#5A3A40"), C("#121214")),
                new PetLook("Chocolate", C("#6E4430"), C("#8A5A40"), C("#4A2C1E"), C("#4A2C1E"), Marking.None, C("#B0802E"), C("#8A5A50"), C("#3E2620")),
                new PetLook("Dalmatian", C("#F7F6F2"), C("#FFFFFF"), C("#1E1E22"), C("#1E1E22"), Marking.Patches, C("#4A2E1E"), PinkEar, DogNose),
                new PetLook("Husky", C("#6E747E"), C("#F2F2F4"), C("#3E424A"), C("#3E424A"), Marking.Belly, C("#6CB2F2"), C("#C9A0A6"), DogNose),
                new PetLook("Beagle", C("#F6F2EA"), C("#FFFFFF"), C("#B8702E"), C("#2A2220"), Marking.Patches, C("#4A2E1E"), C("#C98C70"), DogNose),
            },
            [PetKind.Fox] = new[]
            {
                new PetLook("Red fox", C("#D8662A"), C("#F6F0E8"), C("#2A1E1A"), C("#2A1E1A"), Marking.Socks, C("#E0A030"), C("#F0E4D8"), DogNose),
                new PetLook("Arctic", C("#F2F2F4"), C("#FFFFFF"), C("#D8D8DE"), C("#D8D8DE"), Marking.None, C("#8A5A2A"), C("#E8D0D4"), DogNose),
                new PetLook("Silver", C("#3A3A42"), C("#CFCFD6"), C("#18181C"), C("#18181C"), Marking.Socks, C("#E0A030"), C("#8A8A94"), DogNose),
                new PetLook("Fennec", C("#E8CFA0"), C("#FBF4E6"), C("#C9A774"), C("#C9A774"), Marking.Belly, C("#3A2A1E"), C("#F2C9B8"), DogNose),
            },
            [PetKind.Bunny] = new[]
            {
                new PetLook("Brown", C("#8C6A4C"), C("#F2E6D6"), C("#6A4E36"), C("#6A4E36"), Marking.Belly, C("#2A1E18"), C("#E8B0B0"), C("#D08A98")),
                new PetLook("White", C("#F6F4F0"), C("#FFFFFF"), C("#E2DED6"), C("#E2DED6"), Marking.None, C("#C0283A"), PinkEar, PinkNose),
                new PetLook("Grey", C("#8E8E96"), C("#E6E6EA"), C("#5E5E66"), C("#5E5E66"), Marking.Belly, C("#1C1C22"), PinkEar, C("#C88A94")),
                new PetLook("Dutch", C("#F7F6F2"), C("#FFFFFF"), C("#2A2828"), C("#2A2828"), Marking.Patches, C("#1C1C22"), PinkEar, PinkNose),
                new PetLook("Black", C("#2A2A30"), C("#3A3A42"), C("#141418"), C("#141418"), Marking.None, C("#4A3020"), C("#8A6670"), C("#8A6670")),
            },
            [PetKind.GuineaPig] = new[]
            {
                new PetLook("Tricolor", C("#F6F2EA"), C("#FFFFFF"), C("#D8843A"), C("#2A2220"), Marking.Patches, C("#141418"), PinkEar, PinkNose),
                new PetLook("Ginger", C("#D48A44"), C("#F0D6B0"), C("#A8642A"), C("#A8642A"), Marking.Belly, C("#141418"), PinkEar, PinkNose),
                new PetLook("Cream", C("#EFDDB8"), C("#FAF0DE"), C("#D6C094"), C("#D6C094"), Marking.None, C("#8C2A32"), PinkEar, PinkNose),
                new PetLook("Black and white", C("#F7F6F2"), C("#FFFFFF"), C("#24242A"), C("#24242A"), Marking.Patches, C("#141418"), PinkEar, PinkNose),
                new PetLook("Chocolate", C("#6A4432"), C("#8A5E48"), C("#4A2C20"), C("#4A2C20"), Marking.None, C("#141418"), C("#B08080"), C("#8A5A5A")),
            },
            [PetKind.Hedgehog] = new[]
            {
                // For hedgehogs the fur is the face and belly, the pattern the quills, and the belly color their tips.
                new PetLook("Classic", C("#E8D6B8"), C("#F6EEDF"), C("#5E4A3A"), C("#5E4A3A"), Marking.None, C("#141418"), PinkEar, C("#2A2224")),
                new PetLook("Snowflake", C("#F6F2EA"), C("#FFFFFF"), C("#B8B2AA"), C("#B8B2AA"), Marking.None, C("#141418"), PinkEar, C("#3A3234")),
                new PetLook("Cinnamon", C("#EBD2B4"), C("#FBF0E0"), C("#A06A42"), C("#A06A42"), Marking.None, C("#7A2830"), PinkEar, C("#8A5A5A")),
                new PetLook("Chocolate", C("#D9C2A2"), C("#E8DCC8"), C("#3E2E26"), C("#3E2E26"), Marking.None, C("#141418"), PinkEar, C("#2A2224")),
            },
        };

        public static IReadOnlyList<string> SkinNames(PetKind kind) =>
            Builtin.TryGetValue(kind, out var list) ? list.Select(l => l.Name).Concat(new[] { "Custom" }).ToList() : new List<string>();

        public static PetLook Default(PetKind kind) => Builtin.TryGetValue(kind, out var list) ? list[0] : Builtin[PetKind.Cat][0];

        /// <summary>A built-in skin by name, or the custom one made from these colors.</summary>
        public static PetLook For(PetKind kind, string skin, string fur, string belly, string pattern, string pattern2, string marking, string eye)
        {
            if (Builtin.TryGetValue(kind, out var list))
            {
                var found = list.FirstOrDefault(l => l.Name == skin);
                if (found != null) return found;
            }
            if (skin != "Custom") return Default(kind);
            Color Parse(string s, Color fallback) { try { return string.IsNullOrWhiteSpace(s) ? fallback : (Color)ColorConverter.ConvertFromString(s); } catch { return fallback; } }
            var d = Default(kind);
            var f = Parse(fur, d.Fur);
            bool rodent = !PetKinds.Quadruped(kind);
            var nose = kind is PetKind.Dog or PetKind.Fox or PetKind.Hedgehog ? DogNose : Luma(f) < 0.3 ? DarkNose : PinkNose;
            return new PetLook("Custom", f, Parse(belly, d.Belly), Parse(pattern, d.Pattern), Parse(pattern2, Parse(pattern, d.Pattern2)),
                Enum.TryParse<Marking>(marking, out var m) ? m : Marking.None, Parse(eye, d.Eye),
                Luma(f) < 0.3 && !rodent ? CatEar : PinkEar, nose);
        }
    }
}
