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
            Life(dir);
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
                        CatArt.Draw(dc, cat, new Point(fx, fy));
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
                CatArt.Draw(dc, cat, new Point(cat.X, cat.Y));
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
