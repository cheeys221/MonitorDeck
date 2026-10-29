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
            var acts = new[] { CatBrain.Act.Sit, CatBrain.Act.Walk, CatBrain.Act.Groom, CatBrain.Act.Stretch, CatBrain.Act.Sleep, CatBrain.Act.Crouch,
                               CatBrain.Act.Jump, CatBrain.Act.Climb, CatBrain.Act.Swat, CatBrain.Act.Held, CatBrain.Act.Purr, CatBrain.Act.Walk };
            const int cw = 300, ch = 260;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int row = 0; row < 2; row++)
                    for (int i = 0; i < acts.Length; i++)
                    {
                        var cell = new Rect(i % 6 * cw, (row * 2 + i / 6) * ch, cw, ch);
                        dc.DrawRectangle(row == 0 ? new SolidColorBrush(Color.FromRgb(32, 40, 60)) : new SolidColorBrush(Color.FromRgb(232, 236, 242)), null, cell);
                        var cat = new CatBrain(1) { State = acts[i], Scale = 3, Face = 1, Vx = 600, Vy = -300, Clock = 1.3 + i * 0.37, T = acts[i] == CatBrain.Act.Swat ? 0.3 : 0.9 };
                        if (i == 11) { cat.Clock = 1.55; cat.LookX = cell.Left + 280; cat.LookY = cell.Top; }
                        cat.X = cell.Left + cw / 2.0; cat.Y = cell.Top + ch - 40;
                        if (acts[i] == CatBrain.Act.Climb) cat.X = cell.Left + cw / 2.0 + 60;
                        if (acts[i] == CatBrain.Act.Held) cat.Y = cell.Top + ch - 20;
                        CatArt.Draw(dc, cat, new Point(cat.X, cat.Y));
                        dc.DrawText(new FormattedText(acts[i].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, row == 0 ? Brushes.Yellow : Brushes.DarkRed, 1), cell.TopLeft + new Vector(6, 4));
                    }
            Save(dv, 6 * cw, 4 * ch, file);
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
            var cat = new CatBrain(7) { Scale = 1.6, Activity = 0.9, X = 400, Y = 100 };
            var notes = new List<string>();
            cat.Note = n => notes.Add($"{cat.Clock,6:0.0}s  {n}");
            cat.Nudge = (k, dx, dy) => { if (rects.TryGetValue(k, out var r)) rects[k] = new RECT(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy); notes.Add($"{cat.Clock,6:0.0}s  ** nudged {k} by {dx},{dy}"); };
            const double dt = 1 / 60.0;
            var frames = new List<(double T, BitmapSource B)>();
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
                cat.Step(dt);
                if (i % (total / 12) == total / 24) frames.Add((cat.Clock, Scene(cat, rects, bar, screen)));
            }
            var counts = notes.Select(n => n.Substring(8)).GroupBy(n => n.StartsWith("landed on") ? "landed" : n.StartsWith("jumping to") ? "jump" : n.StartsWith("going to climb") ? "climb" : n.StartsWith("going to swat") ? "swat" : n.StartsWith("** nudged") ? "nudged a window" : n)
                .Select(g => $"{g.Key}: {g.Count()}");
            File.WriteAllLines(Path.Combine(dir, "cat-life.txt"), new[] { "counts:" }.Concat(counts).Concat(new[] { "", "log:" }).Concat(notes.Take(400)));
            const double k = 0.5;
            int tw = (int)(1920 * k), th = (int)(1080 * k);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < frames.Count; i++)
                {
                    var r = new Rect(i % 3 * tw, i / 3 * th, tw, th);
                    dc.DrawImage(frames[i].B, r);
                    dc.DrawText(new FormattedText($"{frames[i].T:0}s", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 16, Brushes.Yellow, 1), r.TopLeft + new Vector(6, 4));
                }
            Save(dv, tw * 3, th * 4, Path.Combine(dir, "cat-life.png"));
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
