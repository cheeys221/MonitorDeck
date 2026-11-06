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
        public enum Act { Sit, Walk, Groom, Stretch, Sleep, Crouch, Jump, Fall, Land, Climb, Swat, Held, Purr, Kick, Carry }

        public Act State = Act.Fall;
        public double X, Y, Vx, Vy;
        public int Face = 1;
        public double T, Clock;         // seconds in this state, seconds alive
        public double Scale = 1;        // size (1 = about 56 px long)
        public double Activity = 0.5;
        public bool MaySwat = true;
        public double LookX = double.NaN, LookY;
        public double Awake;            // seconds since its last nap

        // What kind of pet it is, its skin, and (for picture pets) its picture.
        PetKind _kind = PetKind.Cat;
        public PetKind Kind { get => _kind; set { _kind = value; Spec = PetSpec.For(value); } }
        public PetSpec Spec { get; private set; } = PetSpec.For(PetKind.Cat);
        public PetLook Look;
        public string Picture;

        // Where it stands: a surface key and the distance from that surface's owner's left edge.
        public string Key;
        double _dx, _len, _targetX, _jumpX, _jumpY;
        Act _after;                     // what to do on arriving (a walk to a window side)
        string _sideKey; bool _sideLeft; // the window it's climbing or swatting
        bool _swatted;
        string _dropThrough;            // hopping down into an app: the edge it jumped from doesn't catch it
        double _grabDx, _grabDy;
        readonly List<(double T, double X, double Y)> _drag = new List<(double, double, double)>();
        readonly Random _r;

        public List<WeatherSim.Surface> Surfaces = new List<WeatherSim.Surface>();
        public List<(string Key, RECT R, bool CanNudge)> Windows = new List<(string, RECT, bool)>();
        public List<RECT> Screens = new List<RECT>();
        /// <summary>
        /// Small things inside app windows it can bat at: words, buttons, pictures ("e:" keys). Their tops are also among
        /// the <see cref="Surfaces"/> when they're wide enough to walk on (type 4: inside an app).
        /// </summary>
        public List<(string Key, RECT R)> Bits = new List<(string, RECT)>();
        /// <summary>Asked to push a window by (dx, dy) pixels, or (for an "e:" key) to knock that bit of an app about.</summary>
        public Action<string, int, int> Nudge;
        /// <summary>A note of each decision (for the off-screen test).</summary>
        public Action<string> Note;
        /// <summary>Asked to make a sound: "meow", "mrrp", "purr" (start), "purr-stop".</summary>
        public Action<string> Sound;

        // The pointer as prey: allowed or not, how long it's been still, and where the cat is pulling it (null = not holding it).
        public bool MayPlay = true;
        public double CursorStill;
        public System.Windows.Point? Hold;
        bool _pounce;
        double _lastPlay = -40;

        // Someone in front of the screen (from the camera), if the camera is on.
        public bool Watching;            // the camera is on
        public bool PersonHere;
        public double PersonX, PersonSize;
        double _seenAt = -999, _goneAt = -999;

        const double G = 2400;

        public CatBrain(int seed = 0) { _r = seed == 0 ? new Random() : new Random(seed); }

        double Rnd(double a, double b) => a + _r.NextDouble() * (b - a);
        double Half => Spec.Half * Scale;

        // ---------------- other pets ----------------

        /// <summary>The other pets (kept up to date by DesktopPet), so it doesn't walk through them.</summary>
        public List<CatBrain> Others = new List<CatBrain>();

        /// <summary>How close two pets on the same edge may stand (nose to tail, with a little gap).</summary>
        double RoomWith(CatBrain o) => (Half + o.Half) * 0.8;

        /// <summary>Another pet standing on the same edge, overlapping this one or about to (ahead, in direction <paramref name="dir"/>; 0 = either way).</summary>
        CatBrain Crowding(int dir, double margin)
        {
            if (Key == null) return null;
            foreach (var o in Others)
            {
                if (o == this || o.Key != Key || !o.OnSomething || Math.Abs(o.Y - Y) > 6) continue;
                double dx = o.X - X, room = RoomWith(o) + margin;
                if (dir == 0 ? Math.Abs(dx) < room : dx * dir > 2 && dx * dir < room) return o;
            }
            return null;
        }

        /// <summary>
        /// Walking into another pet: it stops to look at it for a moment, or turns round and goes the other way.
        /// Returns true if it changed what it's doing.
        /// </summary>
        bool MeetAhead(int dir, double step, WeatherSim.Surface seg)
        {
            var o = Crowding(dir, step + 2);
            if (o == null) return false;
            _after = Act.Walk; // whatever it was walking off to do, it's off
            if (_r.NextDouble() < 0.45)
            {
                Face = o.X >= X ? 1 : -1;
                Note?.Invoke("stopped for another pet");
                Go(Act.Sit, Rnd(1.2, 2.6));
            }
            else
            {
                double lo = seg.X0 + Half, hi = seg.X1 - Half;
                double to = Math.Clamp(X - dir * Rnd(90, 220) * Scale, Math.Min(lo, hi), Math.Max(lo, hi));
                if (Math.Abs(to - X) < 12) { Go(Act.Sit, Rnd(1.2, 2.6)); return true; } // nowhere to go: wait
                _targetX = to;
                Face = -dir;
                Go(Act.Walk);
            }
            return true;
        }

        /// <summary>Sitting on top of another pet (it landed there, or the other walked up): shuffles along to give it room.</summary>
        bool MakeRoom()
        {
            var o = Crowding(0, -RoomWith(this) * 0.25);
            var seg = Seg();
            if (o == null || seg == null) return false;
            double lo = seg.X0 + Half, hi = seg.X1 - Half;
            int dir = X < o.X || (X == o.X && GetHashCode() < o.GetHashCode()) ? -1 : 1;
            double need = RoomWith(o) * 1.15;
            double to = Math.Clamp(o.X + dir * need, Math.Min(lo, hi), Math.Max(lo, hi));
            if (Math.Abs(to - X) < 10) to = Math.Clamp(o.X - dir * need, Math.Min(lo, hi), Math.Max(lo, hi)); // no room that side
            if (Math.Abs(to - X) < 10) return false;
            _targetX = to;
            _after = Act.Walk;
            Go(Act.Walk);
            return true;
        }
        bool OnSomething => State is Act.Sit or Act.Walk or Act.Groom or Act.Stretch or Act.Sleep or Act.Crouch or Act.Land or Act.Swat or Act.Purr or Act.Kick or Act.Carry;

        void Go(Act a, double len = 0)
        {
            if (State == Act.Purr && a != Act.Purr) Sound?.Invoke("purr-stop");
            if (State is Act.Kick or Act.Carry && a is not (Act.Kick or Act.Carry)) LetGo(quietly: true);
            State = a; T = 0; _len = len;
            Note?.Invoke(a.ToString());
        }

        // ---------------- the pointer as prey ----------------

        /// <summary>Lets go of the pointer (the person moved it themselves, or the game is over).</summary>
        public void LetGo(bool quietly = false)
        {
            bool had = Hold != null;
            Hold = null;
            _pounce = false;
            if (!quietly && had && State is Act.Kick or Act.Carry) Go(Act.Sit, Rnd(1.5, 3));
        }

        // ---------------- someone in front of the screen ----------------

        /// <summary>What the camera saw just now.</summary>
        public void See(bool here, double x, double size)
        {
            if (here)
            {
                PersonX = PersonHere ? PersonX * 0.6 + x * 0.4 : x;
                PersonSize = size;
                _seenAt = Clock;
                if (!PersonHere)
                {
                    PersonHere = true;
                    if (Clock - _goneAt > 45 && Clock > 3) Greet();
                }
            }
            else if (PersonHere && Clock - _seenAt > 5) { PersonHere = false; _goneAt = Clock; Note?.Invoke("you went away"); }
        }

        /// <summary>You're back: a hello meow (and a stretch first if it was asleep), then it sits and looks at you.</summary>
        void Greet()
        {
            Note?.Invoke("greets you");
            Sound?.Invoke("meow");
            if (State == Act.Sleep) { Awake = 0; Go(Act.Stretch, 1.6); }
            else if (State is Act.Sit or Act.Groom or Act.Walk or Act.Land) Go(Act.Sit, Rnd(3, 5));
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

        /// <summary>The window the cat is on or climbing ("w:" + handle), or null when it's on a taskbar, the ground, in the air or held.</summary>
        public string ZKey => State == Act.Climb ? _sideKey : OnSomething && Key != null && (Key.StartsWith("w:") || Key.StartsWith("e:")) ? WindowOf(Key) : null;

        /// <summary>The window ("w:" + handle) a surface belongs to: itself for a window top, its app window for something inside one.</summary>
        public static string WindowOf(string key)
        {
            if (key == null || !key.StartsWith("e:")) return key;
            int end = key.IndexOf(':', 2);
            return end > 2 ? "w:" + key.Substring(2, end - 2) : null;
        }

        /// <summary>A window or a bit of an app it's walking up to (to climb or swat).</summary>
        (string Key, RECT R, bool CanNudge) Target(string key)
        {
            var w = Windows.FirstOrDefault(v => v.Key == key);
            if (w.Key != null) return w;
            var b = Bits.FirstOrDefault(v => v.Key == key);
            return b.Key != null ? (b.Key, b.R, true) : default;
        }

        void StandOn(WeatherSim.Surface s, double x)
        {
            Key = s.Key;
            X = Math.Clamp(x, s.X0, s.X1);
            Y = s.Y;
            _dx = X - s.Anchor;
            Vx = Vy = 0;
            _dropThrough = null;
        }

        // ---------------- the mouse ----------------

        public void Grab(double cx, double cy)
        {
            LetGo(quietly: true);
            _grabDx = X - cx; _grabDy = Y - cy;
            // Where it was standing, so a click (petting it) can put it straight back there.
            _heldFrom = OnSomething ? Key : null;
            _heldAt = new System.Windows.Point(X, Y);
            Key = null;
            _drag.Clear();
            Go(Act.Held);
            if (_r.NextDouble() < 0.4) Sound?.Invoke("meow");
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
            // Petted (clicked without being moved): it stays right where it was, on the taskbar, window or ground, and
            // purrs. (Falling from there would start exactly on that edge, which doesn't count as landing on it.)
            if (click && _heldFrom != null && Math.Abs(X - _heldAt.X) < 8 && Math.Abs(Y - _heldAt.Y) < 8)
            {
                var seg = Surfaces.FirstOrDefault(s => s.Key == _heldFrom && _heldAt.X >= s.X0 - 4 && _heldAt.X <= s.X1 + 4);
                if (seg != null)
                {
                    StandOn(seg, _heldAt.X);
                    _heldFrom = null;
                    StartPurr();
                    return;
                }
            }
            _heldFrom = null;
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
        string _heldFrom;
        System.Windows.Point _heldAt;

        /// <summary>Clicked without being moved: it purrs (after landing, if it was picked up).</summary>
        public void Pet()
        {
            if (OnSomething) StartPurr();
            else _purrNext = true;
        }

        void StartPurr()
        {
            Go(Act.Purr, Rnd(2.5, 4));
            Sound?.Invoke("purr");
            if (_r.NextDouble() < 0.35) Sound?.Invoke("mrrp");
        }

        // ---------------- each frame ----------------

        public void Step(double dt)
        {
            dt = Math.Min(dt, 0.05);
            Clock += dt; T += dt;
            if (State != Act.Sleep) Awake += dt;
            // Sitting about on top of another pet: shuffle along to give it room (a sleeping pet is left in peace).
            // (One that's only just lain down shuffles over too, so two never doze off on top of each other.)
            if (Others.Count > 0 && ((State is Act.Sit or Act.Groom or Act.Stretch && T > 0.6) || (State == Act.Sleep && T > 0.3 && T < 1.0)) && MakeRoom()) return;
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
                    Y -= Spec.Climb * Scale * dt;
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
                    double step = Spec.Walk * Scale * dt;
                    // Another pet in the way (unless it's walking off to give room, which means it's leaving).
                    if (Math.Abs(target - X) > step && MeetAhead(target > X ? 1 : -1, step, seg)) break;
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
                    if (T >= _len)
                    {
                        if (_pounce)
                        {
                            // Leap so its front paws meet the pointer where it is now.
                            if (double.IsNaN(LookX)) { _pounce = false; Go(Act.Sit, 1); break; }
                            Face = LookX >= X ? 1 : -1;
                            Arc(LookX - Spec.Paws.X * Scale * Face, LookY - Spec.Paws.Y * Scale);
                        }
                        Go(Act.Jump); Key = null;
                    }
                    break;
                case Act.Kick:
                {
                    // On its side hugging the pointer, bunny-kicking it with the back feet.
                    double jig = Math.Sin(T * 34) * 5 * Scale;
                    Hold = new System.Windows.Point(X + Spec.Hug.X * Scale * Face + jig * 0.4, Y + Spec.Hug.Y * Scale + jig);
                    if (T >= _len)
                    {
                        // Then carry it off in its mouth, the other way.
                        Face = -Face;
                        var seg = Seg();
                        double away = Rnd(170, 280) * Scale * Face;
                        _targetX = seg == null ? X : Math.Clamp(X + away, seg.X0 + Half, seg.X1 - Half);
                        Go(Act.Carry, 2.2);
                    }
                    break;
                }
                case Act.Carry:
                {
                    var seg = Seg();
                    if (seg == null) { Fall(); break; }
                    double step = Spec.Carry * Scale * dt;
                    // Carrying the pointer into another pet: it drops it there.
                    if (Math.Abs(_targetX - X) > step && Crowding(_targetX > X ? 1 : -1, step + 2) != null) _targetX = X;
                    if (Math.Abs(_targetX - X) > step) { Face = _targetX > X ? 1 : -1; X += Face * step; _dx = X - seg.Anchor; }
                    Hold = new System.Windows.Point(X + Spec.Mouth.X * Scale * Face, Y + Spec.Mouth.Y * Scale);
                    if (Math.Abs(_targetX - X) <= step || T >= _len)
                    {
                        // Drops it and acts like nothing happened.
                        Note?.Invoke("let go of your pointer");
                        LetGo(quietly: true);
                        Go(Act.Groom, Rnd(2.5, 4));
                    }
                    break;
                }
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
            // Pouncing: grab the pointer if the front paws reach it (then keep it in the paws for the rest of the flight).
            if (_pounce)
            {
                var paws = new System.Windows.Point(X + Spec.Paws.X * Scale * Face, Y + Spec.Paws.Y * Scale);
                if (Hold == null && !double.IsNaN(LookX) && Math.Abs(paws.X - LookX) < 46 * Scale && Math.Abs(paws.Y - LookY) < 46 * Scale)
                {
                    Note?.Invoke("caught your pointer");
                    Sound?.Invoke("mrrp");
                    Hold = paws;
                }
                else if (Hold != null) Hold = paws;
            }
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
                    // Must come down onto it from above; starting exactly on its edge counts (set down or let go right on it).
                    if (X < s.X0 || X > s.X1 || oy > s.Y || Y < s.Y || s.Key == _dropThrough) continue;
                    StandOn(s, X);
                    Note?.Invoke("landed on " + s.Key);
                    if (_pounce && Hold != null) { _pounce = false; Go(Act.Kick, Rnd(1.3, 2.0)); }
                    else if (_pounce) { _pounce = false; Go(Act.Sit, Rnd(1.5, 2.5)); Note?.Invoke("missed your pointer"); }
                    else if (_purrNext) { _purrNext = false; StartPurr(); }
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
            var w = Target(_sideKey);
            if (next == Act.Climb && w.Key != null && !w.Key.StartsWith("e:")) { Face = _sideLeft ? 1 : -1; X = _sideLeft ? w.R.Left - 2 : w.R.Right + 2; Y = Math.Min(Y, w.R.Bottom - 2) - Spec.Reach * Scale; Key = null; Go(Act.Climb); return; } // reaches its front paws up the side (its back paws stay down)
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
                // Naps more when it's been up a while, and when nobody's been at the screen for a couple of minutes.
                ((8 + (Awake > 90 ? 25 : 0) + (Watching && !PersonHere && Clock - _goneAt > 120 ? 30 : 0)) / lively, () => Go(Act.Sleep, Rnd(15, 45) / lively)),
                // A little meow or chirp now and then (more when someone's there to hear it).
                (Watching && PersonHere ? 4 : 2, () => { Sound?.Invoke(_r.NextDouble() < 0.5 ? "mrrp" : "meow"); Go(Act.Sit, Rnd(2, 4)); }),
            };
            // Hunting the pointer: if it's been sitting still nearby, stalk it, wiggle, and pounce.
            if (MayPlay && Clock - _lastPlay > 75 && !double.IsNaN(LookX) && CursorStill > 0.8)
            {
                double pdx = LookX - X, pdy = LookY - Y;
                if (Math.Abs(pdx) < 320 * Scale && Math.Abs(pdx) > 30 * Scale && pdy < 5 && pdy > -240 * Scale)
                    options.Add((14 * lively, () =>
                    {
                        _lastPlay = Clock;
                        _pounce = true;
                        Face = pdx >= 0 ? 1 : -1;
                        Note?.Invoke("stalking your pointer");
                        Go(Act.Crouch, Rnd(0.6, 1.1));
                    }));
            }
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
                    else
                    {
                        if (s.Type == 4 && s.Y > Y && WindowOf(s.Key) == WindowOf(Key)) _dropThrough = Key;
                        Launch(x, s.Y);
                    }
                }));
            // Climbing up the side of a window that's too tall to jump onto.
            var climbs = !Spec.Climbs ? new List<((string Key, RECT R, bool CanNudge) W, bool Left)>() : Sides(seg, w => w.R.Top < Y - 150 * Scale && w.R.Bottom >= Y - 30 * Scale && w.R.Top > Y - 1400);
            if (climbs.Count > 0)
                options.Add((8 * lively, () => WalkToSide(climbs[_r.Next(climbs.Count)], Act.Climb)));
            // Swatting a window next to it.
            if (MaySwat && Spec.Swats)
            {
                var swats = Sides(seg, w => w.CanNudge && w.R.Top < Y - 22 * Scale && w.R.Bottom > Y - 20 * Scale);
                if (swats.Count > 0)
                    options.Add((7 * lively, () => WalkToSide(swats[_r.Next(swats.Count)], Act.Swat)));
                // Batting at a word, button or picture in an app, right at paw height beside it.
                var bats = BitSides(seg);
                if (bats.Count > 0)
                    options.Add((12 * lively, () => WalkToSide(bats[_r.Next(bats.Count)], Act.Swat)));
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
                if (dy < -Spec.JumpUp * Scale || dy > 900 || Math.Abs(dy) < 12) continue;
                double x = Math.Clamp(X, s.X0 + Half, s.X1 - Half);
                // Down into the app it's on (from its top, or from one message to the one below): hop straight down.
                bool inside = s.Type == 4 && WindowOf(s.Key) is string host && host == WindowOf(from.Key);
                if (inside && dy > 0 && Math.Abs(x - X) < Half) x = Math.Clamp(X + Rnd(-1, 1) * 90 * Scale, s.X0 + Half, s.X1 - Half);
                else if (dy > 0)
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
                if (dist > Spec.JumpFar * Scale + Math.Max(0, dy) * 0.4) continue;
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

        /// <summary>Bits of apps it could walk up beside and bat: at paw height (just above what it stands on), within this edge.</summary>
        List<((string Key, RECT R, bool CanNudge) W, bool Left)> BitSides(WeatherSim.Surface seg)
        {
            var list = new List<((string, RECT, bool), bool)>();
            foreach (var b in Bits)
            {
                if (b.R.Bottom < Y - 34 * Scale || b.R.Top > Y - 8 * Scale || b.R.Bottom > Y + 4) continue;
                double lx = b.R.Left - Half * 0.8, rx = b.R.Right + Half * 0.8;
                if (lx >= seg.X0 + Half * 0.5 && lx <= seg.X1 - Half * 0.3) list.Add(((b.Key, b.R, true), true));
                if (rx <= seg.X1 - Half * 0.5 && rx >= seg.X0 + Half * 0.3) list.Add(((b.Key, b.R, true), false));
            }
            return list;
        }

        void WalkToSide(((string Key, RECT R, bool CanNudge) W, bool Left) side, Act then)
        {
            _sideKey = side.W.Key;
            _sideLeft = side.Left;
            _targetX = side.Left ? side.W.R.Left - Half * 0.8 : side.W.R.Right + Half * 0.8;
            _after = then;
            Note?.Invoke((then == Act.Climb ? "going to climb " : side.W.Key.StartsWith("e:") ? "going to bat at " : "going to swat ") + side.W.Key);
            Go(Act.Walk);
        }

        /// <summary>Crouches, then leaps on a curve that lands at (x, y).</summary>
        void Launch(double x, double y)
        {
            Arc(x, y);
            Go(Act.Crouch, 0.35);
        }

        /// <summary>Sets the take-off speed for a leap that comes down at (x, y).</summary>
        void Arc(double x, double y)
        {
            double dx = x - X, dy = y - Y;
            double t = 0.42 + Math.Abs(dx) / 1500 + Math.Max(0, -dy) / 900;
            Vx = dx / t;
            Vy = (dy - 0.5 * G * t * t) / t;
            Face = dx >= 0 ? 1 : -1;
        }
    }
}

namespace MonitorDeck.UI
{
    /// <summary>
    /// What a kind of pet can do, and its sizes: how long it is (half-length), how fast it walks, carries and climbs,
    /// how high and far it can jump, whether it climbs walls and swats windows, and where its paws and mouth are when
    /// it has the pointer (in pet units from its feet, facing right; y up is negative).
    /// </summary>
    public sealed class PetSpec
    {
        public double Half, Walk, Carry, Climb, JumpUp, JumpFar, Reach;
        public bool Climbs, Swats;
        public System.Windows.Point Paws, Hug, Mouth;

        public static PetSpec For(PetKind kind) => kind switch
        {
            // Chinchillas are superb jumpers but don't climb walls or swat; they snatch and nibble the pointer.
            PetKind.Chinchilla => new PetSpec { Half = 22, Walk = 62, Carry = 95, Climb = 0, JumpUp = 330, JumpFar = 480, Reach = 30, Climbs = false, Swats = false,
                                                Paws = new(20, -18), Hug = new(14, -21), Mouth = new(27, -24) },
            // Hamsters scurry, only manage little hops, and climb slowly.
            PetKind.Hamster => new PetSpec { Half = 15, Walk = 58, Carry = 85, Climb = 55, JumpUp = 70, JumpFar = 170, Reach = 18, Climbs = true, Swats = false,
                                             Paws = new(13, -10), Hug = new(11, -15), Mouth = new(20, -13) },
            // Dogs are bigger and quicker, don't climb walls, and paw at windows; they grab the pointer in their mouth.
            PetKind.Dog => new PetSpec { Half = 30, Walk = 88, Carry = 125, Climb = 0, JumpUp = 200, JumpFar = 360, Reach = 38, Climbs = false, Swats = true,
                                         Paws = new(36, -30), Hug = new(20, -24), Mouth = new(50, -40) },
            // Foxes are springy pouncers and can scramble up walls.
            PetKind.Fox => new PetSpec { Half = 28, Walk = 82, Carry = 120, Climb = 90, JumpUp = 270, JumpFar = 440, Reach = 36, Climbs = true, Swats = true,
                                         Paws = new(34, -30), Hug = new(18, -24), Mouth = new(48, -40) },
            // Bunnies hop, jump well, don't climb or swat.
            PetKind.Bunny => new PetSpec { Half = 22, Walk = 72, Carry = 100, Climb = 0, JumpUp = 260, JumpFar = 420, Reach = 28, Climbs = false, Swats = false,
                                           Paws = new(20, -17), Hug = new(14, -20), Mouth = new(27, -22) },
            // Guinea pigs waddle and barely jump.
            PetKind.GuineaPig => new PetSpec { Half = 20, Walk = 52, Carry = 80, Climb = 0, JumpUp = 60, JumpFar = 140, Reach = 20, Climbs = false, Swats = false,
                                               Paws = new(17, -10), Hug = new(13, -14), Mouth = new(25, -11) },
            // Hedgehogs trundle slowly and stay on the ground.
            PetKind.Hedgehog => new PetSpec { Half = 18, Walk = 45, Carry = 70, Climb = 0, JumpUp = 40, JumpFar = 110, Reach = 18, Climbs = false, Swats = false,
                                              Paws = new(15, -8), Hug = new(11, -11), Mouth = new(22, -8) },
            // Cats (and picture pets, which act like cats).
            _ => new PetSpec { Half = 28, Walk = 75, Carry = 110, Climb = 110, JumpUp = 230, JumpFar = 380, Reach = 36, Climbs = true, Swats = true,
                               Paws = new(34, -30), Hug = new(18, -24), Mouth = new(45, -41) },
        };
    }
}
