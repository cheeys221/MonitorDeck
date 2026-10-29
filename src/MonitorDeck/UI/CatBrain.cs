using System;
using System.Collections.Generic;
using System.Linq;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// What the desktop cat is doing and where it is, in screen pixels (y grows downwards; X, Y is where its feet
    /// touch). It stands on the same surfaces the weather lands on (window tops, taskbars, screen bottoms), and
    /// decides by itself to walk, sit, groom, stretch, nap, jump to another window, climb up the side of a tall
    /// window, or walk up to a window and swat it. You can pick it up and throw it; it lands on its feet.
    /// Nothing here touches the screen, so it can be tested off-screen.
    /// </summary>
    public sealed class CatBrain
    {
        public enum Act { Sit, Walk, Groom, Stretch, Sleep, Crouch, Jump, Fall, Land, Climb, Swat, Held, Purr }

        public Act State = Act.Fall;
        public double X, Y, Vx, Vy;
        public int Face = 1;
        public double T, Clock;         // seconds in this state, seconds alive
        public double Scale = 1;        // size (1 = about 56 px long)
        public double Activity = 0.5;
        public bool MaySwat = true;
        public double LookX = double.NaN, LookY;
        public double Awake;            // seconds since its last nap

        // Where it stands: a surface key and the distance from that surface's owner's left edge.
        public string Key;
        double _dx, _len, _targetX, _jumpX, _jumpY;
        Act _after;                     // what to do on arriving (a walk to a window side)
        string _sideKey; bool _sideLeft; // the window it's climbing or swatting
        bool _swatted;
        double _grabDx, _grabDy;
        readonly List<(double T, double X, double Y)> _drag = new List<(double, double, double)>();
        readonly Random _r;

        public List<WeatherSim.Surface> Surfaces = new List<WeatherSim.Surface>();
        public List<(string Key, RECT R, bool CanNudge)> Windows = new List<(string, RECT, bool)>();
        public List<RECT> Screens = new List<RECT>();
        /// <summary>Asked to push a window by (dx, dy) pixels.</summary>
        public Action<string, int, int> Nudge;
        /// <summary>A note of each decision (for the off-screen test).</summary>
        public Action<string> Note;

        const double G = 2400;

        public CatBrain(int seed = 0) { _r = seed == 0 ? new Random() : new Random(seed); }

        double Rnd(double a, double b) => a + _r.NextDouble() * (b - a);
        double Half => 28 * Scale;
        bool OnSomething => State is Act.Sit or Act.Walk or Act.Groom or Act.Stretch or Act.Sleep or Act.Crouch or Act.Land or Act.Swat or Act.Purr;

        void Go(Act a, double len = 0)
        {
            State = a; T = 0; _len = len;
            Note?.Invoke(a.ToString());
        }

        // ---------------- the world changes ----------------

        /// <summary>After the surfaces are refreshed: stay on (and move with) the one it's standing on, or fall.</summary>
        public void Resync()
        {
            if (State == Act.Climb)
            {
                var w = Windows.FirstOrDefault(v => v.Key == _sideKey);
                if (w.Key == null) { Go(Act.Fall); Vx = Vy = 0; return; }
                X = _sideLeft ? w.R.Left - 2 : w.R.Right + 2;
                if (Y > w.R.Bottom + 45 * Scale) { Go(Act.Fall); Vx = Vy = 0; } // the window moved up out of reach
                return;
            }
            if (!OnSomething || Key == null) return;
            var segs = Surfaces.Where(s => s.Key == Key).ToList();
            if (segs.Count == 0) { Fall(); return; }
            double x = segs[0].Anchor + _dx;
            var seg = segs.FirstOrDefault(s => x >= s.X0 - 4 && x <= s.X1 + 4);
            if (seg == null) { Fall(); return; }
            if (Math.Abs(seg.Y - Y) > 40 * Scale + 30 || Math.Abs(x - X) > 60) { if (State == Act.Sleep) Note?.Invoke("woken up by a move"); }
            X = Math.Clamp(x, seg.X0, seg.X1);
            Y = seg.Y;
        }

        void Fall()
        {
            Key = null;
            Go(Act.Fall);
            Vx = 0; Vy = 0;
        }

        WeatherSim.Surface Seg() => Key == null ? null : Surfaces.FirstOrDefault(s => s.Key == Key && X >= s.X0 - 4 && X <= s.X1 + 4);

        void StandOn(WeatherSim.Surface s, double x)
        {
            Key = s.Key;
            X = Math.Clamp(x, s.X0, s.X1);
            Y = s.Y;
            _dx = X - s.Anchor;
            Vx = Vy = 0;
        }

        // ---------------- the mouse ----------------

        public void Grab(double cx, double cy)
        {
            _grabDx = X - cx; _grabDy = Y - cy;
            Key = null;
            _drag.Clear();
            Go(Act.Held);
        }

        public void HoldAt(double cx, double cy)
        {
            if (State != Act.Held) return;
            X = cx + _grabDx; Y = cy + _grabDy;
            _drag.Add((Clock, X, Y));
            _drag.RemoveAll(d => Clock - d.T > 0.12);
        }

        public void Release(bool click)
        {
            if (State != Act.Held) return;
            if (_drag.Count >= 2)
            {
                var a = _drag[0]; var b = _drag[^1];
                double dt = Math.Max(0.016, b.T - a.T);
                Vx = Math.Clamp((b.X - a.X) / dt, -2500, 2500);
                Vy = Math.Clamp((b.Y - a.Y) / dt, -2500, 2500);
            }
            else Vx = Vy = 0;
            if (Math.Abs(Vx) > 30) Face = Vx > 0 ? 1 : -1;
            Go(Act.Fall);
            _purrNext = click;
        }

        bool _purrNext;

        /// <summary>Clicked without being moved: it purrs (after landing, if it was picked up).</summary>
        public void Pet()
        {
            if (OnSomething) Go(Act.Purr, Rnd(2.5, 4));
            else _purrNext = true;
        }

        // ---------------- each frame ----------------

        public void Step(double dt)
        {
            dt = Math.Min(dt, 0.05);
            Clock += dt; T += dt;
            if (State != Act.Sleep) Awake += dt;
            switch (State)
            {
                case Act.Held:
                    break;
                case Act.Jump:
                case Act.Fall:
                    Fly(dt);
                    break;
                case Act.Climb:
                {
                    var w = Windows.FirstOrDefault(v => v.Key == _sideKey);
                    if (w.Key == null) { Fall(); break; }
                    Y -= 110 * Scale * dt;
                    if (Y <= w.R.Top + 3)
                    {
                        // Over the top: hop onto it if that part of the top is free.
                        double x = _sideLeft ? w.R.Left + Half * 0.9 : w.R.Right - Half * 0.9;
                        var top = Surfaces.FirstOrDefault(s => s.Key == w.Key && x >= s.X0 && x <= s.X1);
                        if (top != null) { StandOn(top, x); Go(Act.Land, 0.25); }
                        else { Fall(); Vx = _sideLeft ? -120 : 120; }
                    }
                    break;
                }
                case Act.Walk:
                {
                    var seg = Seg();
                    if (seg == null) { Fall(); break; }
                    double lo = seg.X0 + Half * 0.6, hi = seg.X1 - Half * 0.6;
                    double target = Math.Clamp(_targetX, Math.Min(lo, hi), Math.Max(lo, hi));
                    if (_after != Act.Walk) target = _targetX; // walking right up to a window's side
                    double step = 75 * Scale * dt;
                    if (Math.Abs(target - X) <= step)
                    {
                        X = target;
                        _dx = X - seg.Anchor;
                        Arrive();
                    }
                    else
                    {
                        Face = target > X ? 1 : -1;
                        X += Face * step;
                        _dx = X - seg.Anchor;
                    }
                    break;
                }
                case Act.Crouch:
                    if (T >= _len) { Go(Act.Jump); Key = null; }
                    break;
                case Act.Swat:
                    if (!_swatted && T >= 0.45)
                    {
                        _swatted = true;
                        Nudge?.Invoke(_sideKey, Face * (int)Rnd(10, 24), (int)Rnd(-3, 3));
                    }
                    if (T >= _len)
                    {
                        if (_r.NextDouble() < 0.3) { _swatted = false; Go(Act.Swat, 1.0); } // one more for good measure
                        else Decide();
                    }
                    break;
                case Act.Sleep:
                    if (T >= _len) { Awake = 0; Go(Act.Stretch, 1.6); }
                    break;
                default: // Sit, Groom, Stretch, Land, Purr
                    if (T >= _len) Decide();
                    break;
            }
        }

        void Fly(double dt)
        {
            double oy = Y;
            Vy += G * dt;
            X += Vx * dt;
            Y += Vy * dt;
            if (Math.Abs(Vx) > 20) Face = Vx > 0 ? 1 : -1;
            // Bump off the sides of the screens.
            if (Screens.Count > 0)
            {
                double minX = Screens.Min(s => (double)s.Left) + Half, maxX = Screens.Max(s => (double)s.Right) - Half;
                if (X < minX) { X = minX; Vx = Math.Abs(Vx) * 0.3; }
                if (X > maxX) { X = maxX; Vx = -Math.Abs(Vx) * 0.3; }
            }
            if (Vy > 0)
                foreach (var s in Surfaces.OrderBy(s => s.Y))
                {
                    if (X < s.X0 || X > s.X1 || oy >= s.Y || Y < s.Y) continue; // must come down onto it from above (not start on it)
                    StandOn(s, X);
                    Note?.Invoke("landed on " + s.Key);
                    if (_purrNext) { _purrNext = false; Go(Act.Purr, Rnd(2.5, 4)); }
                    else Go(Act.Land, 0.3);
                    return;
                }
            // Fell past everything: put it on the nearest screen's bottom.
            if (Screens.Count > 0 && Y > Screens.Max(s => (double)s.Bottom) + 200)
            {
                var g = Surfaces.Where(s => s.Type == 3).OrderBy(s => Math.Abs((s.X0 + s.X1) / 2 - X)).FirstOrDefault();
                if (g != null) { StandOn(g, Math.Clamp(X, g.X0, g.X1)); Go(Act.Land, 0.3); }
            }
        }

        void Arrive()
        {
            var next = _after;
            _after = Act.Walk;
            if (next == Act.Jump) { Launch(_jumpX, _jumpY); return; }
            var w = Windows.FirstOrDefault(v => v.Key == _sideKey);
            if (next == Act.Climb && w.Key != null) { Face = _sideLeft ? 1 : -1; X = _sideLeft ? w.R.Left - 2 : w.R.Right + 2; Y = Math.Min(Y, w.R.Bottom - 2); Key = null; Go(Act.Climb); return; } // reaches up to grab its bottom edge
            if (next == Act.Swat && w.Key != null) { Face = _sideLeft ? 1 : -1; _swatted = false; Go(Act.Swat, 1.0); return; }
            Decide();
        }

        // ---------------- deciding what to do next ----------------

        void Decide()
        {
            var seg = Seg();
            if (seg == null) { Fall(); return; }
            double lively = 0.4 + Activity * 1.2;
            var options = new List<(double W, Action Do)>
            {
                (14, () => Go(Act.Sit, Rnd(2, 6) / lively)),
                (9, () => Go(Act.Groom, Rnd(2.5, 4.5))),
                (4, () => Go(Act.Stretch, 1.6)),
                ((8 + (Awake > 90 ? 25 : 0)) / lively, () => Go(Act.Sleep, Rnd(15, 45) / lively)),
            };
            // A stroll somewhere else along this edge.
            if (seg.X1 - seg.X0 > Half * 4)
                options.Add((26 * lively, () =>
                {
                    double lo = seg.X0 + Half, hi = seg.X1 - Half;
                    _targetX = Rnd(lo, hi);
                    if (Math.Abs(_targetX - X) < 40) _targetX = X + (X - lo > hi - X ? -1 : 1) * Math.Min(160, (hi - lo) / 2);
                    _after = Act.Walk;
                    Go(Act.Walk);
                }));
            // A jump to another window or the taskbar.
            var jumps = JumpTargets(seg);
            if (jumps.Count > 0)
                options.Add((16 * lively, () =>
                {
                    var (s, x) = jumps[_r.Next(jumps.Count)];
                    Note?.Invoke("jumping to " + s.Key);
                    if (s.Y > Y && (x < seg.X0 || x > seg.X1))
                    {
                        // Down off this edge: walk to the edge first, then hop down.
                        _jumpX = x; _jumpY = s.Y;
                        _targetX = x < seg.X0 ? seg.X0 + Half * 0.35 : seg.X1 - Half * 0.35;
                        _after = Act.Jump;
                        Go(Act.Walk);
                    }
                    else Launch(x, s.Y);
                }));
            // Climbing up the side of a window that's too tall to jump onto.
            var climbs = Sides(seg, w => w.R.Top < Y - 150 * Scale && w.R.Bottom >= Y - 30 * Scale && w.R.Top > Y - 1400);
            if (climbs.Count > 0)
                options.Add((8 * lively, () => WalkToSide(climbs[_r.Next(climbs.Count)], Act.Climb)));
            // Swatting a window next to it.
            if (MaySwat)
            {
                var swats = Sides(seg, w => w.CanNudge && w.R.Top < Y - 22 * Scale && w.R.Bottom > Y - 20 * Scale);
                if (swats.Count > 0)
                    options.Add((7 * lively, () => WalkToSide(swats[_r.Next(swats.Count)], Act.Swat)));
            }
            double total = options.Sum(o => o.W), pick = _r.NextDouble() * total;
            foreach (var o in options) { if (pick < o.W) { o.Do(); return; } pick -= o.W; }
            options[0].Do();
        }

        /// <summary>Surfaces it can jump to from here: not too high, not too far, wide enough to land on.</summary>
        List<(WeatherSim.Surface S, double X)> JumpTargets(WeatherSim.Surface from)
        {
            var list = new List<(WeatherSim.Surface, double)>();
            foreach (var s in Surfaces)
            {
                if (s == from || s.Type == 2 || s.X1 - s.X0 < Half * 2.2) continue;
                // The bottom of a screen under a taskbar can't be reached (it'd land on the taskbar).
                if (s.Type == 3 && Surfaces.Any(b => b.Type == 1 && b.X0 < s.X1 && b.X1 > s.X0)) continue;
                double dy = s.Y - Y;
                if (dy < -230 * Scale || dy > 900 || Math.Abs(dy) < 12) continue;
                double x = Math.Clamp(X, s.X0 + Half, s.X1 - Half);
                if (dy > 0)
                {
                    // Going down: aim past the edge of what it's standing on, or it'd just land back on it.
                    double left = from.X0 - Half * 1.3, right = from.X1 + Half * 1.3;
                    if (x > left && x < right)
                    {
                        var options = new List<double>();
                        if (left >= s.X0 + Half * 0.5) options.Add(Math.Clamp(left, s.X0 + Half * 0.5, s.X1 - Half * 0.5));
                        if (right <= s.X1 - Half * 0.5) options.Add(Math.Clamp(right, s.X0 + Half * 0.5, s.X1 - Half * 0.5));
                        if (options.Count == 0) continue;
                        x = options.OrderBy(o => Math.Abs(o - X)).First();
                    }
                }
                double dist = Math.Abs(x - X);
                if (dist > 380 * Scale + Math.Max(0, dy) * 0.4) continue;
                if (dist < 30 && dy < 0) x = Math.Clamp(X + Rnd(-1, 1) * 60, s.X0 + Half, s.X1 - Half);
                list.Add((s, x));
            }
            return list;
        }

        /// <summary>Window sides it can walk up to along the edge it's on.</summary>
        List<((string Key, RECT R, bool CanNudge) W, bool Left)> Sides(WeatherSim.Surface seg, Func<(string Key, RECT R, bool CanNudge), bool> ok)
        {
            var list = new List<((string, RECT, bool), bool)>();
            foreach (var w in Windows)
            {
                if (w.Key == Key || !ok(w)) continue;
                double lx = w.R.Left - Half * 0.8, rx = w.R.Right + Half * 0.8;
                if (lx >= seg.X0 + Half * 0.5 && lx <= seg.X1) list.Add((w, true));
                if (rx <= seg.X1 - Half * 0.5 && rx >= seg.X0) list.Add((w, false));
            }
            return list;
        }

        void WalkToSide(((string Key, RECT R, bool CanNudge) W, bool Left) side, Act then)
        {
            _sideKey = side.W.Key;
            _sideLeft = side.Left;
            _targetX = side.Left ? side.W.R.Left - Half * 0.8 : side.W.R.Right + Half * 0.8;
            _after = then;
            Note?.Invoke((then == Act.Climb ? "going to climb " : "going to swat ") + side.W.Key);
            Go(Act.Walk);
        }

        /// <summary>Crouches, then leaps on a curve that lands at (x, y).</summary>
        void Launch(double x, double y)
        {
            double dx = x - X, dy = y - Y;
            double t = 0.42 + Math.Abs(dx) / 1500 + Math.Max(0, -dy) / 900;
            Vx = dx / t;
            Vy = (dy - 0.5 * G * t * t) / t;
            Face = dx >= 0 ? 1 : -1;
            Go(Act.Crouch, 0.35);
        }
    }
}
