using System;
using System.Collections.Generic;
using System.Linq;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The physics behind the desktop weather, in screen pixels and seconds. Raindrops, snowflakes and leaves fall
    /// under gravity with drag and a gusty wind, and hit "surfaces": the exposed top edges of windows, the taskbars,
    /// desktop icons and the bottom of each screen. Rain splashes; snow piles up in a height map per surface that
    /// slumps to a natural slope, melts slowly, moves with its window and falls off when the window is shaken, closed
    /// or covered; leaves settle and get blown off again by gusts.
    /// Nothing here touches the screen, so it can be tested off-screen.
    /// </summary>
    public sealed class WeatherSim
    {
        public enum Kind : byte { Rain, Snow, Leaf, Splash, Clump }

        public sealed class Particle
        {
            public Kind Kind;
            public double X, Y, Vx, Vy, Size, Rot, Spin, Ph, Age, Life = double.MaxValue, Depth;
            public int Look;
            public bool Resting;
            public string Key;       // the surface it rests on
            public double Dx;        // where on that surface (from its owner's left edge)
            public double RestUntil;
        }

        /// <summary>A flat edge things can land on: part of the top of something (the rest may be covered).</summary>
        public sealed class Surface
        {
            public string Key;
            public double Anchor;    // the owner's left edge (snow and leaves are kept relative to it)
            public double Width;     // the owner's full width
            public double X0, X1, Y; // this exposed piece
            public byte Type;        // 0 window, 1 taskbar, 2 icon, 3 ground
        }

        public sealed class Pile
        {
            public double Anchor, Y;
            public double[] H;
            public byte Type;
        }

        public const double Bin = 3;
        public readonly List<Particle> Particles = new List<Particle>();
        public List<Surface> Surfaces { get; private set; } = new List<Surface>();
        public readonly Dictionary<string, Pile> Piles = new Dictionary<string, Pile>();
        public List<RECT> Screens = new List<RECT>();

        public string Mode = "Off";
        public double Amount = 0.5, WindSetting = 0.3;
        public bool PileUp = true;
        public double Time, Wind;
        readonly Random _r = new Random();
        double _rainAcc, _snowAcc, _leafAcc;

        bool Rains => Mode.Contains("Rain");
        bool Snows => Mode.Contains("Snow");
        bool Leaves => Mode.Contains("eaves");
        double Rnd(double a, double b) => a + _r.NextDouble() * (b - a);

        // ---------------- surfaces ----------------

        /// <summary>
        /// Takes the latest surfaces. Snow and leaves on a surface that moved go with it; a sharp move shakes some
        /// off; a surface that's gone (closed, minimized, covered) drops what was on it.
        /// </summary>
        public void SetSurfaces(List<Surface> now)
        {
            var byKey = now.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var key in Piles.Keys.ToList())
            {
                var pile = Piles[key];
                if (!byKey.TryGetValue(key, out var segs)) { DropPile(pile, 1.0, 0, 0); Piles.Remove(key); continue; }
                var first = segs[0];
                double dx = first.Anchor - pile.Anchor, dy = first.Y - pile.Y;
                if (Math.Abs(dx) + Math.Abs(dy) > 28) { DropPile(pile, 0.45, dx * 8, dy * 8); for (int i = 0; i < pile.H.Length; i++) pile.H[i] *= 0.5; } // shaken
                pile.Anchor = first.Anchor;
                pile.Y = first.Y;
                int n = Math.Max(1, (int)Math.Ceiling(first.Width / Bin));
                if (n != pile.H.Length) Array.Resize(ref pile.H, n);
                // Bins that are now covered lose their snow.
                for (int i = 0; i < pile.H.Length; i++)
                {
                    if (pile.H[i] <= 0) continue;
                    double x = pile.Anchor + (i + 0.5) * Bin;
                    if (!segs.Any(s => x >= s.X0 && x <= s.X1)) { if (pile.H[i] > 3 && _r.NextDouble() < 0.3) Clump(x, pile.Y - pile.H[i], 0, 0); pile.H[i] = 0; }
                }
            }
            foreach (var p in Particles)
            {
                if (!p.Resting) continue;
                if (!byKey.TryGetValue(p.Key, out var segs)) { Fall(p, 0, 0); continue; }
                double x = segs[0].Anchor + p.Dx;
                var seg = segs.FirstOrDefault(s => x >= s.X0 && x <= s.X1);
                if (seg == null) { Fall(p, 0, 0); continue; }
                double dx = x - p.X, dy = seg.Y - p.Size * 0.25 - Height(seg.Key, x) - p.Y;
                if (Math.Abs(dx) + Math.Abs(dy) > 28) { Fall(p, dx * 8, dy * 8 - 120); continue; } // shaken off
                p.X = x;
                p.Y += dy;
            }
            Surfaces = now;
        }

        void Fall(Particle p, double vx, double vy)
        {
            p.Resting = false;
            p.Key = null;
            p.Vx = Math.Clamp(vx, -900, 900);
            p.Vy = Math.Clamp(vy, -600, 600);
        }

        /// <summary>Drops a share of a pile as falling clumps of snow (pushed along with how the window moved).</summary>
        void DropPile(Pile pile, double share, double vx, double vy)
        {
            int made = 0;
            for (int i = 0; i < pile.H.Length && made < 90; i++)
            {
                if (pile.H[i] < 2.5 || _r.NextDouble() > share * 0.6) continue;
                Clump(pile.Anchor + (i + 0.5) * Bin, pile.Y - pile.H[i] * 0.6, vx + Rnd(-60, 60), vy + Rnd(-80, 0));
                made++;
            }
        }

        void Clump(double x, double y, double vx, double vy)
        {
            if (Particles.Count > 4000) return;
            Particles.Add(new Particle { Kind = Kind.Clump, X = x, Y = y, Vx = vx, Vy = vy, Size = Rnd(2, 4.5), Depth = 1, Life = 6 });
        }

        public double Height(string key, double x)
        {
            if (key == null || !Piles.TryGetValue(key, out var pile)) return 0;
            int i = (int)((x - pile.Anchor) / Bin);
            return i >= 0 && i < pile.H.Length ? pile.H[i] : 0;
        }

        // ---------------- time step ----------------

        public void Step(double dt)
        {
            dt = Math.Min(dt, 0.05);
            Time += dt;
            // Wind: a slow swell plus the odd gust.
            double gust = Math.Pow(Math.Max(0, Math.Sin(Time * 0.21) * Math.Sin(Time * 0.077 + 1.3)), 3);
            Wind = WindSetting * (170 * (0.55 + 0.45 * Math.Sin(Time * 0.11)) + 420 * gust) + 12 * Math.Sin(Time * 0.9);

            Spawn(dt);
            for (int i = Particles.Count - 1; i >= 0; i--)
            {
                var p = Particles[i];
                p.Age += dt;
                if (p.Age > p.Life || !Update(p, dt)) Particles.RemoveAt(i);
            }
            SettlePiles(dt);
            Interact(dt);
            // Gusts lift resting leaves now and then.
            if (gust > 0.35 && Leaves)
                foreach (var p in Particles)
                    if (p.Resting && p.Kind == Kind.Leaf && _r.NextDouble() < dt * gust * 0.8) Fall(p, Wind * 0.6, -Rnd(120, 260));
        }

        // ---------------- the mouse ----------------

        public double CursorX = double.NaN, CursorY, CursorVx, CursorVy;

        /// <summary>Where the pointer is now (screen pixels); its speed is worked out from the last position.</summary>
        public void SetCursor(double x, double y, double dt)
        {
            if (!double.IsNaN(CursorX) && dt > 0)
            {
                double vx = (x - CursorX) / dt, vy = (y - CursorY) / dt;
                CursorVx = CursorVx * 0.4 + Math.Clamp(vx, -6000, 6000) * 0.6;
                CursorVy = CursorVy * 0.4 + Math.Clamp(vy, -6000, 6000) * 0.6;
            }
            CursorX = x;
            CursorY = y;
        }

        /// <summary>
        /// The pointer as a physical thing: it pushes falling snow and leaves aside (and drags them along when it's
        /// moving), rain splashes off it like a tiny umbrella, it kicks up resting leaves, and moving it through a
        /// snow pile ploughs a channel, throwing clumps and banking snow up ahead of it.
        /// </summary>
        void Interact(double dt)
        {
            if (double.IsNaN(CursorX)) return;
            double cx = CursorX, cy = CursorY, speed = Math.Sqrt(CursorVx * CursorVx + CursorVy * CursorVy);
            int count = Particles.Count;
            for (int i = 0; i < count; i++)
            {
                var p = Particles[i];
                double dx = p.X - cx, dy = p.Y - cy, d = Math.Sqrt(dx * dx + dy * dy);
                if (d > 90) continue;
                double ax = d < 0.5 ? 0 : dx / d, ay = d < 0.5 ? -1 : dy / d;
                switch (p.Kind)
                {
                    case Kind.Rain:
                        // The pointer's tip and arrow shelter a small patch: drops splash off its top.
                        if (!p.Resting && p.Vy > 0 && dx > -3 && dx < 14 && dy > -10 && dy < 4)
                        {
                            for (int k = 0; k < 3 && Particles.Count < 4500; k++)
                                Particles.Add(new Particle { Kind = Kind.Splash, X = p.X, Y = cy - 2, Vx = CursorVx * 0.3 + Rnd(-110, 110), Vy = -Rnd(100, 220) + Math.Min(0, CursorVy * 0.3), Size = 1.5, Life = Rnd(0.18, 0.3), Depth = 1 });
                            p.Life = 0;
                        }
                        break;
                    case Kind.Snow:
                    case Kind.Clump:
                    case Kind.Leaf:
                        if (p.Resting)
                        {
                            if (p.Kind == Kind.Leaf && d < 42 && speed > 60)
                                Fall(p, CursorVx * 0.7 + ax * 160, -Rnd(150, 320) + Math.Min(0, CursorVy * 0.4)); // kicked up
                            break;
                        }
                        double R = p.Kind == Kind.Leaf ? 85 : 70;
                        if (d >= R) break;
                        double f = 1 - d / R;
                        // Pushed out of the way, and swept along with the pointer when it moves.
                        p.Vx += (ax * 520 + CursorVx * 0.9) * f * dt * 7;
                        p.Vy += (ay * 520 + CursorVy * 0.9) * f * dt * 7;
                        p.Vx = Math.Clamp(p.Vx, -1600, 1600);
                        p.Vy = Math.Clamp(p.Vy, -1200, 1600);
                        if (p.Kind == Kind.Leaf) p.Spin += (CursorVx >= 0 ? 1 : -1) * f * 400 * dt;
                        break;
                }
            }

            // Ploughing through snow piles.
            if (speed < 40) return;
            foreach (var pile in Piles.Values)
            {
                if (cy > pile.Y + 6 || cy < pile.Y - 40) continue;
                int c = (int)((cx - pile.Anchor) / Bin);
                if (c < -6 || c > pile.H.Length + 6) continue;
                double allowed = Math.Max(0, pile.Y - cy - 2); // snow can't stay above the pointer's tip
                int dir = CursorVx >= 0 ? 1 : -1;
                int thrown = 0;
                for (int i = Math.Max(0, c - 5); i <= Math.Min(pile.H.Length - 1, c + 5); i++)
                {
                    double edge = Math.Abs(i - c) / 6.0;
                    double limit = allowed + edge * edge * 14; // a rounded channel
                    if (pile.H[i] <= limit) continue;
                    double excess = pile.H[i] - limit;
                    pile.H[i] = limit;
                    // Some banks up ahead of the pointer, the rest flies.
                    int ahead = i + dir * 7;
                    if (ahead >= 0 && ahead < pile.H.Length) pile.H[ahead] += excess * 0.35;
                    for (double e = excess * 0.65; e > 1.5 && thrown < 14; e -= 3, thrown++)
                        Clump(pile.Anchor + (i + 0.5) * Bin, pile.Y - limit - 2, CursorVx * 0.6 + Rnd(-90, 90), -Rnd(120, 300) + Math.Min(0, CursorVy * 0.4));
                }
            }
        }

        void Spawn(double dt)
        {
            if (Screens.Count == 0) return;
            double width = Screens.Sum(s => (double)s.Width) / 1000.0;
            int falling = Particles.Count(p => !p.Resting);
            if (Rains) _rainAcc += dt * width * 900 * Amount;
            if (Snows) _snowAcc += dt * width * 130 * Amount;
            if (Leaves) _leafAcc += dt * width * 5 * Amount;
            while (_rainAcc >= 1) { _rainAcc--; if (falling < 2600) Add(Kind.Rain); }
            while (_snowAcc >= 1) { _snowAcc--; if (falling < 2600) Add(Kind.Snow); }
            while (_leafAcc >= 1) { _leafAcc--; if (Particles.Count(p => p.Kind == Kind.Leaf) < 160) Add(Kind.Leaf); }
        }

        void Add(Kind k)
        {
            // Pick a screen by width, and start far enough upwind that the wind blows things across all of it.
            double total = Screens.Sum(s => (double)s.Width), pick = _r.NextDouble() * total;
            var scr = Screens[0];
            foreach (var s in Screens) { if (pick < s.Width) { scr = s; break; } pick -= s.Width; }
            double fallSpeed = k == Kind.Rain ? 1300 : k == Kind.Snow ? 80 : 100;
            double drift = Wind * scr.Height / fallSpeed * (k == Kind.Rain ? 1.1 : 0.8);
            double x = scr.Left + Rnd(Math.Min(0, -drift), scr.Width + Math.Max(0, -drift));
            var p = new Particle { Kind = k, X = x, Y = scr.Top - Rnd(10, 60), Depth = Rnd(0, 1), Ph = Rnd(0, Math.PI * 2) };
            switch (k)
            {
                case Kind.Rain: p.Size = 14 + p.Depth * 16; p.Vy = Rnd(900, 1300); p.Vx = Wind; break;
                case Kind.Snow: p.Size = 1.2 + p.Depth * 3.2; p.Vy = Rnd(40, 80); p.Vx = Wind * 0.7; break;
                default: p.Size = Rnd(24, 42); p.Look = _r.Next(6); p.Vy = 60; p.Rot = Rnd(0, 360); p.Spin = Rnd(-120, 120); p.Vx = Wind * 0.5; break;
            }
            Particles.Add(p);
        }

        /// <summary>Moves one particle; false when it's finished.</summary>
        bool Update(Particle p, double dt)
        {
            if (p.Resting)
            {
                if (p.Kind == Kind.Leaf)
                {
                    p.Rot += (Math.Round(p.Rot / 180) * 180 - p.Rot) * Math.Min(1, dt * 4); // lie flat
                    if (Time > p.RestUntil) p.Life = p.Age + 1.5; // fade away after a while
                }
                return true;
            }
            double ox = p.X, oy = p.Y;
            switch (p.Kind)
            {
                case Kind.Rain:
                    p.Vx += (Wind * 1.15 - p.Vx) * Math.Min(1, dt * 4);
                    p.Vy = Math.Min(p.Vy + 2600 * dt, 1250 + p.Depth * 500);
                    break;
                case Kind.Snow:
                {
                    double flutter = Math.Sin(Time * 1.6 + p.Ph) * 28 + Math.Sin(Time * 0.7 + p.Ph * 2) * 14;
                    p.Vx += (Wind * 0.75 + flutter - p.Vx) * Math.Min(1, dt * 1.6);
                    double term = 45 + p.Size * 16;
                    p.Vy += (term - p.Vy) * Math.Min(1, dt * 2);
                    break;
                }
                case Kind.Leaf:
                {
                    // A falling leaf sways and glides side to side, slowing as it swings up at each end.
                    double sw = Math.Sin(p.Age * 2.3 + p.Ph);
                    p.Vx += (Wind * 0.85 + Math.Cos(p.Age * 2.3 + p.Ph) * 110 - p.Vx) * Math.Min(1, dt * 2.5);
                    p.Vy += (85 + 55 * sw * sw - 30 * sw - p.Vy) * Math.Min(1, dt * 2.5);
                    p.Rot += (p.Spin + Math.Cos(p.Age * 2.3 + p.Ph) * 90) * dt;
                    break;
                }
                case Kind.Splash:
                    p.Vy += 1500 * dt;
                    break;
                case Kind.Clump:
                    p.Vy += 1400 * dt;
                    p.Vx *= 1 - Math.Min(1, dt * 1.5);
                    break;
            }
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
            if (p.Kind == Kind.Splash) return true;

            // Did it cross a surface on the way down?
            if (p.Vy > 0)
                foreach (var s in Surfaces)
                {
                    if (p.X < s.X0 || p.X > s.X1) continue;
                    double top = s.Y - Height(s.Key, p.X);
                    if (oy > top || p.Y < top) continue;
                    if (Hit(p, s, top)) return p.Kind == Kind.Leaf;
                }
            // Gone off the bottom or far to the side.
            return Screens.Any(s => p.X > s.Left - 400 && p.X < s.Right + 400 && p.Y < s.Bottom + 40);
        }

        /// <summary>Lands a particle on a surface; true if it stops here (else it carries on past).</summary>
        bool Hit(Particle p, Surface s, double top)
        {
            switch (p.Kind)
            {
                case Kind.Rain:
                    // A splash: a few droplets bounce up and out.
                    int n = _r.Next(2, 5);
                    for (int i = 0; i < n && Particles.Count < 4500; i++)
                        Particles.Add(new Particle { Kind = Kind.Splash, X = p.X, Y = top - 1, Vx = p.Vx * 0.15 + Rnd(-90, 90), Vy = -Rnd(120, 260), Size = Rnd(1, 2), Life = Rnd(0.18, 0.32), Depth = p.Depth });
                    return true;
                case Kind.Snow:
                case Kind.Clump:
                    if (p.Kind == Kind.Snow && _r.NextDouble() < 0.12) return false; // some drift past
                    if (PileUp) AddSnow(s, p.X, p.Kind == Kind.Clump ? p.Size * 2 : 1.2 + p.Size * 0.7);
                    return true;
                default: // leaf
                    if (!PileUp || _r.NextDouble() < 0.15) return false; // brushes past
                    p.Resting = true;
                    p.Key = s.Key;
                    p.Dx = p.X - s.Anchor;
                    p.Y = top - p.Size * 0.25;
                    p.Vx = p.Vy = 0;
                    p.RestUntil = Time + Rnd(25, 45);
                    if (Particles.Count(q => q.Resting) > 170) // too many: the oldest goes
                        Particles.Where(q => q.Resting).OrderBy(q => q.RestUntil).First().Life = 0;
                    return true;
            }
        }

        void AddSnow(Surface s, double x, double amount)
        {
            if (!Piles.TryGetValue(s.Key, out var pile))
                Piles[s.Key] = pile = new Pile { Anchor = s.Anchor, Y = s.Y, H = new double[Math.Max(1, (int)Math.Ceiling(s.Width / Bin))], Type = s.Type };
            int i = (int)((x - pile.Anchor) / Bin);
            if (i < 0 || i >= pile.H.Length) return;
            pile.H[i] += amount * 0.6;
            if (i > 0) pile.H[i - 1] += amount * 0.2;
            if (i + 1 < pile.H.Length) pile.H[i + 1] += amount * 0.2;
        }

        /// <summary>Snow slumps to a natural slope, spills off open ends, and slowly melts (fast once it stops snowing).</summary>
        void SettlePiles(double dt)
        {
            double melt = Snows ? 0.02 : 0.9;
            foreach (var kv in Piles.ToList())
            {
                var pile = kv.Value;
                var h = pile.H;
                double cap = pile.Type == 2 ? 12 : pile.Type == 3 ? 34 : 26;
                const double slope = 2.4;
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 0; i + 1 < h.Length; i++)
                    {
                        double d = h[i] - h[i + 1];
                        if (Math.Abs(d) <= slope) continue;
                        double move = (Math.Abs(d) - slope) * 0.5 * Math.Sign(d);
                        h[i] -= move;
                        h[i + 1] += move;
                    }
                // Snow at an open end slides off the edge now and then.
                foreach (int end in new[] { 0, h.Length - 1 })
                    if (h[end] > 3.5 && _r.NextDouble() < dt * 1.5)
                    {
                        h[end] -= 2;
                        Clump(pile.Anchor + (end + 0.5) * Bin + (end == 0 ? -2 : 2), pile.Y - h[end], end == 0 ? -40 : 40, 0);
                    }
                bool any = false;
                for (int i = 0; i < h.Length; i++)
                {
                    h[i] = Math.Clamp(h[i] - melt * dt, 0, cap);
                    if (h[i] > 0) any = true;
                }
                if (!any && !Snows) Piles.Remove(kv.Key);
            }
        }
    }
}
