using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace MonitorDeck.UI
{
    /// <summary>The kinds of desktop pet: three drawn ones, and any picture you give it.</summary>
    public enum PetKind { Cat, Chinchilla, Hamster, Picture }

    /// <summary>How a coat is marked: plain, a lighter belly, tabby stripes, patches (calico, panda), or darker "points" (Siamese).</summary>
    public enum Marking { None, Belly, Stripes, Patches, Points }

    /// <summary>Which part of the body a shape is (so a skin can color ears, legs and tail differently).</summary>
    public enum PartRole { Body, Head, Muzzle, Ear, Leg, Tail }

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
        public Brush MuzzleNear, Gloss, CastShadow, Blush, NoseShine;
        public Pen Rim, Seam, Whisker, ClosedEye, EdgeShade, Line, EarFur, FurFlick;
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
            bool points = Marking == Marking.Points && role is PartRole.Ear or PartRole.Leg or PartRole.Tail or PartRole.Muzzle;
            if (far) return points ? Mix(_pointsFarTop, _pointsFarBottom, v) : Mix(_farTop, _farBottom, v);
            if (points) return Along(_pointStops, v);
            return Along(role == PartRole.Muzzle ? _muzzleStops : _nearStops, v);
        }

        void Build()
        {
            double l = Luma(Fur);
            var bottom = Marking is Marking.Belly or Marking.Patches ? Belly : Mix(Fur, Black, 0.38);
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
            bool bellied = Marking is Marking.Belly or Marking.Patches;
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
        }

        public Brush NearFor(PartRole role) => Marking == Marking.Points && role is PartRole.Ear or PartRole.Leg or PartRole.Tail or PartRole.Muzzle ? PointsNear
            : role == PartRole.Muzzle ? MuzzleNear : Near;
        public Brush FarFor(PartRole role) => Marking == Marking.Points && role is PartRole.Ear or PartRole.Leg or PartRole.Tail or PartRole.Muzzle ? PointsFar : Far;

        /// <summary>Stripes or patches painted onto one near part (clipped to it, so they follow its shape).</summary>
        public void PaintPattern(DrawingContext dc, Geometry g, PartRole role, int index)
        {
            if (Marking is not (Marking.Stripes or Marking.Patches)) return;
            if (role is PartRole.Ear or PartRole.Muzzle) return;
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
        static readonly Color CatEar = C("#704654"), PinkEar = C("#D9A0A8"), PinkNose = C("#E294A2"), DarkNose = C("#603A46");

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
            bool rodent = kind != PetKind.Cat;
            return new PetLook("Custom", f, Parse(belly, d.Belly), Parse(pattern, d.Pattern), Parse(pattern2, Parse(pattern, d.Pattern2)),
                Enum.TryParse<Marking>(marking, out var m) ? m : Marking.None, Parse(eye, d.Eye),
                Luma(f) < 0.3 && !rodent ? CatEar : PinkEar, Luma(f) < 0.3 ? DarkNose : PinkNose);
        }
    }
}
