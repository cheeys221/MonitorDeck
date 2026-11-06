#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>Test builds only: the desktop cat off-screen — a sheet of every pose, and a long run on a made-up desktop.</summary>
    public static class CatTest
    {
        public static void Run(string dir)
        {
            Directory.CreateDirectory(dir);
            Poses(Path.Combine(dir, "cat-poses.png"));
            Species(PetKind.Chinchilla, Path.Combine(dir, "chinchilla-poses.png"));
            Species(PetKind.Hamster, Path.Combine(dir, "hamster-poses.png"));
            foreach (var k in new[] { PetKind.Dog, PetKind.Fox, PetKind.Bunny, PetKind.GuineaPig, PetKind.Hedgehog }) Species(k, Path.Combine(dir, k.ToString().ToLowerInvariant() + "-poses.png"));
            Skins(Path.Combine(dir, "skins.png"));
            PicturePet(dir);
            Life(dir);
            File.WriteAllLines(Path.Combine(dir, "crowd.txt"), new[] { Crowd(false), Crowd(true) });
            File.WriteAllText(Path.Combine(dir, "pet-click.txt"), PetClick());
            foreach (var k in new[] { PetKind.Dog, PetKind.Fox, PetKind.Bunny, PetKind.Chinchilla, PetKind.Hamster, PetKind.GuineaPig, PetKind.Hedgehog }) Counts(dir, k);
        }

        /// <summary>One row per move for a chinchilla or a hamster, six moments across each.</summary>
        static void Species(PetKind kind, string file)
        {
            var rows = new (CatBrain.Act Act, double Span, bool Once)[]
            {
                (CatBrain.Act.Walk, 0.72, false), (CatBrain.Act.Sit, 3.0, false), (CatBrain.Act.Groom, 0.8, false), (CatBrain.Act.Purr, 1.0, false),
                (CatBrain.Act.Sleep, 3.4, false), (CatBrain.Act.Stretch, 1.6, true), (CatBrain.Act.Crouch, 0.24, false), (CatBrain.Act.Jump, 0, true),
                (CatBrain.Act.Climb, 0.7, false), (CatBrain.Act.Held, 2.0, false), (CatBrain.Act.Kick, 0.19, false),
            };
            const int cw = 230, ch = 210;
            var look = PetLook.Default(kind);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int r = 0; r < rows.Length; r++)
                    for (int i = 0; i < 6; i++)
                    {
                        var (act, span, once) = rows[r];
                        var cell = new Rect(i * cw, r * ch, cw, ch);
                        dc.DrawRectangle(i % 2 == 0 ? new SolidColorBrush(Color.FromRgb(36, 46, 70)) : new SolidColorBrush(Color.FromRgb(214, 220, 230)), null, cell);
                        var pet = new CatBrain(1) { State = act, Kind = kind, Look = look, Scale = 2.6, Face = 1, Vx = 600 };
                        pet.Clock = 1 + (once ? 0 : span * i / 6.0) + 0.01;
                        pet.T = once ? span * i / 6.0 + 0.01 : 1;
                        if (act == CatBrain.Act.Jump) pet.Vy = new[] { -1100, -500, -100, 150, 500, 1000 }[i];
                        pet.LookX = cell.Right; pet.LookY = cell.Top + 40;
                        double fx = cell.Left + cw / 2.0, fy = cell.Top + ch - 40;
                        if (act == CatBrain.Act.Climb) { fx = cell.Left + cw / 2.0 + 30; fy = cell.Top + 50; }
                        if (act == CatBrain.Act.Held) fy = cell.Top + ch - 20;
                        pet.X = fx; pet.Y = fy;
                        PetArt.Draw(dc, pet, new Point(fx, fy));
                        dc.DrawText(new FormattedText($"{kind} {act} {i + 1}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, i % 2 == 0 ? Brushes.Yellow : Brushes.DarkRed, 1), cell.TopLeft + new Vector(6, 4));
                    }
            Save(dv, 6 * cw, rows.Length * ch, file);
        }

        /// <summary>Every built-in skin of every kind, sitting and walking, plus a custom one.</summary>
        static void Skins(string file)
        {
            var list = new List<(PetKind Kind, PetLook Look)>();
            foreach (var k in new[] { PetKind.Cat, PetKind.Dog, PetKind.Fox, PetKind.Bunny, PetKind.Chinchilla, PetKind.Hamster, PetKind.GuineaPig, PetKind.Hedgehog })
                foreach (var name in PetLook.SkinNames(k).Where(n => n != "Custom")) list.Add((k, PetLook.For(k, name, null, null, null, null, null, null)));
            list.Add((PetKind.Cat, PetLook.For(PetKind.Cat, "Custom", "#6A4FB0", "#E9DDFB", "#2E1F5C", "#F2B840", "Stripes", "#40E0C0")));
            const int cw = 260, ch = 200, cols = 4;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < list.Count; i++)
                    for (int j = 0; j < 2; j++)
                    {
                        int slot = i * 2 + j;
                        var cell = new Rect(slot % cols * cw, slot / cols * ch, cw, ch);
                        bool dark = slot / cols % 2 == 0;
                        dc.DrawRectangle(dark ? new SolidColorBrush(Color.FromRgb(40, 50, 74)) : new SolidColorBrush(Color.FromRgb(222, 226, 234)), null, cell);
                        var (kind, look) = list[i];
                        var pet = new CatBrain(1) { State = j == 0 ? CatBrain.Act.Sit : CatBrain.Act.Walk, Kind = kind, Look = look, Scale = 2.2, Face = 1, Clock = 1.2, T = 1 };
                        var feet = new Point(cell.Left + cw / 2.0, cell.Top + ch - 30);
                        pet.X = feet.X; pet.Y = feet.Y;
                        PetArt.Draw(dc, pet, feet);
                        dc.DrawText(new FormattedText($"{kind}: {look.Name}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, dark ? Brushes.Yellow : Brushes.DarkRed, 1), cell.TopLeft + new Vector(6, 4));
                    }
            Save(dv, cols * cw, (list.Count * 2 + cols - 1) / cols * ch, file);
        }

        /// <summary>A picture pet made from a little drawn test picture, in several states.</summary>
        static void PicturePet(string dir)
        {
            var art = new DrawingVisual();
            using (var dc = art.RenderOpen())
            {
                dc.DrawEllipse(new RadialGradientBrush(Color.FromRgb(120, 220, 140), Color.FromRgb(40, 150, 70)), new Pen(Brushes.DarkGreen, 4), new Point(100, 110), 90, 80);
                dc.DrawEllipse(Brushes.White, null, new Point(130, 90), 18, 20); dc.DrawEllipse(Brushes.Black, null, new Point(135, 92), 8, 10);
                dc.DrawEllipse(Brushes.White, null, new Point(80, 90), 18, 20); dc.DrawEllipse(Brushes.Black, null, new Point(85, 92), 8, 10);
            }
            var rtb = new RenderTargetBitmap(200, 200, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(art);
            var path = Path.Combine(dir, "test-picture.png");
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var f = File.Create(path)) enc.Save(f);
            var acts = new[] { CatBrain.Act.Sit, CatBrain.Act.Walk, CatBrain.Act.Sleep, CatBrain.Act.Jump, CatBrain.Act.Climb, CatBrain.Act.Held };
            const int cw = 240, ch = 220;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < acts.Length; i++)
                {
                    var cell = new Rect(i * cw, 0, cw, ch);
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(36, 46, 70)), null, cell);
                    var pet = new CatBrain(1) { State = acts[i], Kind = PetKind.Picture, Picture = path, Scale = 2, Face = 1, Clock = 1.3, T = 1, Vx = 500, Vy = -400 };
                    var feet = new Point(cell.Left + cw / 2.0, acts[i] == CatBrain.Act.Climb ? cell.Top + 60 : cell.Top + ch - 30);
                    pet.X = feet.X; pet.Y = feet.Y;
                    PetArt.Draw(dc, pet, feet);
                    dc.DrawText(new FormattedText(acts[i].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Yellow, 1), cell.TopLeft + new Vector(6, 4));
                }
            Save(dv, acts.Length * cw, ch, Path.Combine(dir, "picture-pet.png"));
        }

        /// <summary>Ten minutes of a chinchilla's or hamster's life on the made-up desktop: what it chose to do.</summary>
        static void Counts(string dir, PetKind kind)
        {
            var screen = new RECT(0, 0, 1920, 1080);
            var bar = new RECT(0, 1032, 1920, 1080);
            var rects = new Dictionary<string, RECT> { ["w:small"] = new RECT(1500, 640, 1850, 800), ["w:short"] = new RECT(180, 700, 760, 1000), ["w:tall"] = new RECT(880, 260, 1380, 1020) };
            var pet = new CatBrain(11) { Kind = kind, Scale = 1.6, Activity = 0.9, X = 400, Y = 100 };
            var notes = new List<string>();
            pet.Note = n => notes.Add(n);
            double curX = 640, curY = 990, still = 0;
            for (int i = 0; i < 600 * 60; i++)
            {
                if (i % 3 == 0)
                {
                    var wins = rects.Select(kv => (kv.Key, kv.Value)).ToList();
                    pet.Screens = new List<RECT> { screen };
                    pet.Surfaces = Weather.BuildSurfaces(wins, new List<(string, RECT)> { ("bar", bar) }, new List<RECT>(), new List<(RECT, RECT)> { (screen, new RECT(0, 0, 1920, 1032)) });
                    pet.Windows = wins.Select(w => (w.Key, w.Value, true)).ToList();
                    pet.Resync();
                }
                pet.LookX = curX; pet.LookY = curY; pet.CursorStill = still += 1 / 60.0;
                pet.Step(1 / 60.0);
                if (pet.Hold is Point held) { curX = held.X; curY = held.Y; }
            }
            var counts = notes.GroupBy(n => n.StartsWith("landed on") ? "landed" : n.StartsWith("jumping to") ? "jump" : n.StartsWith("going to climb") ? "climb" : n.StartsWith("going to swat") ? "swat" : n).Select(g => $"{g.Key}: {g.Count()}");
            File.WriteAllLines(Path.Combine(dir, $"{kind}-life.txt"), counts);
        }

        static void Poses(string file)
        {
            // One row per animation, six moments across it (cycles by Clock, one-shots by T, leaps by speed).
            var rows = new (CatBrain.Act Act, double Span, bool Once)[]
            {
                (CatBrain.Act.Walk, 0.72, false), (CatBrain.Act.Sit, 3.0, false), (CatBrain.Act.Groom, 0.8, false), (CatBrain.Act.Purr, 1.0, false),
                (CatBrain.Act.Sleep, 3.4, false), (CatBrain.Act.Stretch, 1.6, true), (CatBrain.Act.Crouch, 0.24, false), (CatBrain.Act.Jump, 0, true),
                (CatBrain.Act.Climb, 0.7, false), (CatBrain.Act.Swat, 1.0, true), (CatBrain.Act.Held, 2.0, false), (CatBrain.Act.Kick, 0.19, false),
            };
            const int cw = 270, ch = 270;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int r = 0; r < rows.Length; r++)
                    for (int i = 0; i < 6; i++)
                    {
                        var (act, span, once) = rows[r];
                        var cell = new Rect(i * cw, r * ch, cw, ch);
                        dc.DrawRectangle(i % 2 == 0 ? new SolidColorBrush(Color.FromRgb(36, 46, 70)) : new SolidColorBrush(Color.FromRgb(214, 220, 230)), null, cell);
                        var cat = new CatBrain(1) { State = act, Scale = 2.6, Face = 1, Vx = 600 };
                        cat.Clock = 1 + (once ? 0 : span * i / 6.0) + 0.01;
                        cat.T = once ? span * i / 6.0 + 0.01 : 1;
                        if (act == CatBrain.Act.Jump) cat.Vy = new[] { -1100, -500, -100, 150, 500, 1000 }[i];
                        cat.LookX = cell.Right; cat.LookY = cell.Top + 40;
                        double fx = cell.Left + cw / 2.0 - 10, fy = cell.Top + ch - 50;
                        if (act == CatBrain.Act.Climb) { fx = cell.Left + cw / 2.0 + 40; fy = cell.Top + 70; }
                        if (act == CatBrain.Act.Held) fy = cell.Top + ch - 30;
                        cat.X = fx; cat.Y = fy;
                        PetArt.Draw(dc, cat, new Point(fx, fy));
                        dc.DrawText(new FormattedText($"{act} {i + 1}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, i % 2 == 0 ? Brushes.Yellow : Brushes.DarkRed, 1), cell.TopLeft + new Vector(6, 4));
                    }
            Save(dv, 6 * cw, rows.Length * ch, file);
        }

        static void Life(string dir)
        {
            var screen = new RECT(0, 0, 1920, 1080);
            var bar = new RECT(0, 1032, 1920, 1080);
            var rects = new Dictionary<string, RECT>
            {
                ["w:small"] = new RECT(1500, 640, 1850, 800),
                ["w:short"] = new RECT(180, 700, 760, 1000),
                ["w:tall"] = new RECT(880, 260, 1380, 1020),
            };
            var cat = new CatBrain(7) { Scale = 1.6, Activity = 0.9, X = 400, Y = 100, Watching = true };
            double curX = 640, curY = 990, still = 0; // a pointer resting near the taskbar
            var notes = new List<string>();
            cat.Note = n => notes.Add($"{cat.Clock,6:0.0}s  {n}");
            cat.Nudge = (k, dx, dy) => { if (rects.TryGetValue(k, out var r)) rects[k] = new RECT(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy); notes.Add($"{cat.Clock,6:0.0}s  ** nudged {k} by {dx},{dy}"); };
            const double dt = 1 / 60.0;
            var frames = new List<(double T, BitmapSource B)>();
            var hunt = new List<(double T, BitmapSource B)>();
            double huntStart = -1;
            int total = 600 * 60;
            for (int i = 0; i < total; i++)
            {
                if (i % 3 == 0)
                {
                    var wins = rects.OrderBy(kv => kv.Key == "w:small" ? 0 : kv.Key == "w:tall" ? 1 : 2).Select(kv => (kv.Key, kv.Value)).ToList();
                    cat.Screens = new List<RECT> { screen };
                    cat.Surfaces = Weather.BuildSurfaces(wins, new List<(string, RECT)> { ("bar", bar) }, new List<RECT>(), new List<(RECT, RECT)> { (screen, new RECT(0, 0, 1920, 1032)) });
                    cat.Windows = wins.Select(w => (w.Key, w.Value, true)).ToList();
                    cat.Resync();
                }
                // The pointer: still, except when the cat has it (it goes where the cat pulls it). Someone sits down at 3 minutes and leaves at 6.
                cat.LookX = curX; cat.LookY = curY; cat.CursorStill = still += dt;
                if (i % 20 == 0) cat.See(cat.Clock > 180 && cat.Clock < 360, 0.2, 0.3);
                cat.Step(dt);
                if (cat.Hold is Point held) { curX = held.X; curY = held.Y; }
                if (i % (total / 12) == total / 24) frames.Add((cat.Clock, Scene(cat, rects, bar, screen)));
                // The first hunt, moment by moment.
                if (huntStart < 0 && notes.Skip(Math.Max(0, notes.Count - 3)).Any(n => n.EndsWith("stalking your pointer"))) huntStart = cat.Clock;
                if (huntStart >= 0 && hunt.Count < 12 && cat.Clock >= huntStart + 0.1 + hunt.Count * 0.45) hunt.Add((cat.Clock, Scene(cat, rects, bar, screen)));
            }
            if (hunt.Count > 0) Sheet(hunt, Path.Combine(dir, "cat-hunt.png"));
            var counts = notes.Select(n => n.Substring(8)).GroupBy(n => n.StartsWith("landed on") ? "landed" : n.StartsWith("jumping to") ? "jump" : n.StartsWith("going to climb") ? "climb" : n.StartsWith("going to swat") ? "swat" : n.StartsWith("** nudged") ? "nudged a window" : n)
                .Select(g => $"{g.Key}: {g.Count()}");
            File.WriteAllLines(Path.Combine(dir, "cat-life.txt"), new[] { "counts:" }.Concat(counts).Concat(new[] { "", "log:" }).Concat(notes.Take(400)));
            Sheet(frames, Path.Combine(dir, "cat-life.png"));
        }

        /// <summary>
        /// Five pets living together for ten minutes on the made-up desktop: how long two of them stand overlapping on
        /// the same edge, and how often one walks right through another (with and without their personal space).
        /// </summary>
        public static string Crowd(bool avoid)
        {
            var screen = new RECT(0, 0, 1920, 1080);
            var bar = new RECT(0, 1032, 1920, 1080);
            var rects = new Dictionary<string, RECT> { ["w:small"] = new RECT(1500, 640, 1850, 800), ["w:short"] = new RECT(180, 700, 760, 1000), ["w:tall"] = new RECT(880, 260, 1380, 1020) };
            var kinds = new[] { PetKind.Cat, PetKind.Dog, PetKind.Hamster, PetKind.Bunny, PetKind.Fox };
            var pets = kinds.Select((k, i) => new CatBrain(31 + i) { Kind = k, Scale = 1.5, Activity = 0.9, X = 300 + i * 260, Y = 100, MayPlay = false }).ToList();
            int met = 0;
            foreach (var p in pets) p.Note = n => { if (n == "stopped for another pet") met++; };
            bool Grounded(CatBrain p) => p.State is not (CatBrain.Act.Jump or CatBrain.Act.Fall or CatBrain.Act.Held or CatBrain.Act.Climb);
            var lastSide = new Dictionary<(int, int), int>();
            var causes = new Dictionary<string, int>();
            int overlapFrames = 0, throughs = 0, frames = 600 * 60;
            for (int f = 0; f < frames; f++)
            {
                if (f % 3 == 0)
                {
                    var wins = rects.Select(kv => (kv.Key, kv.Value)).ToList();
                    var surfaces = Weather.BuildSurfaces(wins, new List<(string, RECT)> { ("bar", bar) }, new List<RECT>(), new List<(RECT, RECT)> { (screen, new RECT(0, 0, 1920, 1032)) });
                    foreach (var p in pets) { p.Screens = new List<RECT> { screen }; p.Surfaces = surfaces; p.Windows = wins.Select(w => (w.Key, w.Value, true)).ToList(); p.Resync(); }
                }
                foreach (var p in pets) { p.Others = avoid ? pets : new List<CatBrain>(); p.Step(1 / 60.0); }
                for (int a = 0; a < pets.Count; a++)
                    for (int b = a + 1; b < pets.Count; b++)
                    {
                        var A = pets[a]; var B = pets[b];
                        bool together = Grounded(A) && Grounded(B) && A.Key != null && A.Key == B.Key && Math.Abs(A.Y - B.Y) < 6;
                        if (!together) { lastSide.Remove((a, b)); continue; }
                        double dx = B.X - A.X, room = (A.Spec.Half * A.Scale + B.Spec.Half * B.Scale) * 0.6;
                        if (Math.Abs(dx) < room)
                        {
                            overlapFrames++;
                            var why = string.Join("+", new[] { A.State.ToString(), B.State.ToString() }.OrderBy(s => s)) + " on " + A.Key;
                            causes[why] = causes.TryGetValue(why, out var c) ? c + 1 : 1;
                        }
                        int side = Math.Sign(dx);
                        if (side != 0 && lastSide.TryGetValue((a, b), out var was) && was != side) throughs++;
                        if (side != 0) lastSide[(a, b)] = side;
                    }
            }
            return $"{(avoid ? "with" : "without")} personal space: overlapping {overlapFrames / 60.0:0} pet-pair seconds, walked through another {throughs} times, stopped for another pet {met} times"
                + (avoid ? "\n  overlaps: " + string.Join(", ", causes.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key} {kv.Value / 60.0:0.0}s")) : "");
        }

        /// <summary>
        /// Petting a pet on the taskbar (a click without moving it), and letting go of one right where it stood:
        /// both should stay on the taskbar, not drop behind it to the screen's bottom.
        /// </summary>
        public static string PetClick()
        {
            var screen = new RECT(0, 0, 1920, 1080);
            var bar = new RECT(0, 1032, 1920, 1080);
            var surfaces = Weather.BuildSurfaces(new List<(string, RECT)>(), new List<(string, RECT)> { ("bar", bar) }, new List<RECT>(), new List<(RECT, RECT)> { (screen, new RECT(0, 0, 1920, 1032)) });
            string Try(bool click)
            {
                var pet = new CatBrain(5) { Scale = 1.5, X = 900, Y = 0, Screens = new List<RECT> { screen }, Surfaces = surfaces };
                for (int i = 0; i < 240 && pet.Key != "bar"; i++) pet.Step(1 / 60.0); // drop it onto the taskbar
                for (int i = 0; i < 30; i++) pet.Step(1 / 60.0);
                double y0 = pet.Y;
                pet.Grab(pet.X, pet.Y - 30);
                pet.HoldAt(pet.X, pet.Y - 30 - pet.Y + pet.Y); // not moved
                pet.Step(1 / 60.0);
                pet.Release(click);
                for (int i = 0; i < 120; i++) pet.Step(1 / 60.0);
                return $"{(click ? "petted" : "let go in place")}: on {pet.Key ?? "nothing"}, {pet.State}, feet at {pet.Y:0} (taskbar top {y0:0})";
            }
            return Try(true) + "\n" + Try(false);
        }

        static void Sheet(List<(double T, BitmapSource B)> frames, string file)
        {
            const double k = 0.5;
            int tw = (int)(1920 * k), th = (int)(1080 * k);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < frames.Count; i++)
                {
                    var r = new Rect(i % 3 * tw, i / 3 * th, tw, th);
                    dc.DrawImage(frames[i].B, r);
                    dc.DrawText(new FormattedText($"{frames[i].T:0.0}s", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 16, Brushes.Yellow, 1), r.TopLeft + new Vector(6, 4));
                }
            Save(dv, tw * 3, th * 4, file);
        }

        static BitmapSource Scene(CatBrain cat, Dictionary<string, RECT> rects, RECT bar, RECT screen)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(70, 96, 140), Color.FromRgb(30, 40, 64), 90), null, new Rect(0, 0, screen.Width, screen.Height));
                foreach (var key in new[] { "w:short", "w:tall", "w:small" })
                {
                    var w = rects[key];
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(236, 238, 244)), new Pen(new SolidColorBrush(Color.FromRgb(120, 124, 136)), 1), new Rect(w.Left, w.Top, w.Width, w.Height));
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(210, 214, 224)), null, new Rect(w.Left, w.Top, w.Width, 34));
                }
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(235, 26, 28, 36)), null, new Rect(bar.Left, bar.Top, bar.Width, bar.Height));
                PetArt.Draw(dc, cat, new Point(cat.X, cat.Y));
                var arrow = Geometry.Parse("M 0,0 L 0,22 L 6,17 L 10,26 L 14,24 L 10,16 L 17,16 Z").Clone();
                arrow.Transform = new TranslateTransform(cat.LookX, cat.LookY);
                dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1.5), arrow);
                dc.DrawText(new FormattedText(cat.State.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 28, Brushes.Yellow, 1), new Point(cat.X - 30, cat.Y - 150));
            }
            var rtb = new RenderTargetBitmap(screen.Width, screen.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        static void Save(DrawingVisual dv, int w, int h, string file)
        {
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var f = File.Create(file);
            enc.Save(f);
        }
    }
}
#endif
