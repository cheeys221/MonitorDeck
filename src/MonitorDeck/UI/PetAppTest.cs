#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Test builds only (--pet-app-test &lt;folder&gt;): pets inside apps. A cat lives ten minutes in a made-up chat app
    /// (drawn off-screen), then the real open apps are read (nothing is clicked or shown) to see what a pet would find.
    /// </summary>
    static class PetAppTest
    {
        public static void Run(string dir)
        {
            Directory.CreateDirectory(dir);
            var log = new List<string>();
            try { Sim(dir, log); } catch (Exception ex) { log.Add("SIM ERROR " + ex); }
            try { Live(dir, log); } catch (Exception ex) { log.Add("LIVE ERROR " + ex); }
            File.WriteAllLines(Path.Combine(dir, "pet-app-test.txt"), log);
        }

        static void Sim(string dir, List<string> log)
        {
            var screen = new RECT(0, 0, 1920, 1080);
            var bar = new RECT(0, 1032, 1920, 1080);
            var app = new RECT(420, 140, 1420, 980);
            var wins = new List<(string Key, RECT R)> { ("w:100", app) };
            // Eight messages, each a row with a name and a line of text, like a chat.
            var rows = new List<(string Key, RECT R)>();
            var bits = new List<(string Key, RECT R)>();
            for (int i = 0; i < 8; i++)
            {
                int top = 220 + i * 92;
                rows.Add(($"e:100:row{i}", new RECT(app.Left + 70, top, app.Right - 30, top + 88)));
                bits.Add(($"e:100:name{i}", new RECT(app.Left + 130, top + 8, app.Left + 130 + 90 + i * 9, top + 28)));
                bits.Add(($"e:100:text{i}", new RECT(app.Left + 130, top + 40, app.Left + 130 + 260 + (i * 53) % 300, top + 60)));
            }
            var cat = new CatBrain(11) { Scale = 1.3, Activity = 0.9, X = 900, Y = 100, MayPlay = false };
            var notes = new List<string>();
            int batted = 0, nudgedWindow = 0;
            cat.Note = n => notes.Add($"{cat.Clock,6:0.0}s  {n}");
            cat.Nudge = (k, dx, dy) => { if (k.StartsWith("e:")) batted++; else nudgedWindow++; notes.Add($"{cat.Clock,6:0.0}s  ** batted {k} ({dx})"); };
            var frames = new List<(double T, BitmapSource B)>();
            const double dt = 1 / 60.0;
            int total = 600 * 60;
            double inside = 0;
            for (int i = 0; i < total; i++)
            {
                if (i % 3 == 0)
                {
                    var surfaces = Weather.BuildSurfaces(wins, new List<(string, RECT)> { ("bar", bar) }, new List<RECT>(), new List<(RECT, RECT)> { (screen, new RECT(0, 0, 1920, 1032)) });
                    foreach (var r in rows) Weather.AddExposedEdge(surfaces, r.Key, r.R, 4, new List<RECT> { bar });
                    foreach (var b in bits) Weather.AddExposedEdge(surfaces, b.Key, b.R, 4, new List<RECT> { bar });
                    cat.Screens = new List<RECT> { screen };
                    cat.Surfaces = surfaces;
                    cat.Bits = bits;
                    cat.Windows = wins.Select(w => (w.Key, w.R, true)).ToList();
                    cat.Resync();
                }
                cat.Step(dt);
                if (cat.Key != null && cat.Key.StartsWith("e:")) inside += dt;
                // The z-order key must name the app window while the cat's inside it.
                if (cat.Key != null && cat.Key.StartsWith("e:") && cat.ZKey != null && cat.ZKey != "w:100") log.Add("BAD ZKey " + cat.ZKey);
                if (i % (total / 12) == total / 24) frames.Add((cat.Clock, Scene(cat, app, rows, bits, bar, screen)));
            }
            var counts = notes.Select(n => n.Substring(8))
                .GroupBy(n => n.StartsWith("landed on e:") ? "landed inside the app" : n.StartsWith("landed on") ? "landed elsewhere" : n.StartsWith("jumping to e:") ? "jump inside the app" : n.StartsWith("jumping to") ? "jump elsewhere" : n.StartsWith("going to bat at") ? "going to bat" : n.StartsWith("** batted") ? "batted" : n.StartsWith("going to") ? n.Substring(0, n.IndexOf(' ', 9)) : n)
                .Select(g => $"  {g.Key}: {g.Count()}");
            log.Add("SIMULATED CHAT APP, 10 minutes");
            log.Add($"  time inside the app: {inside:0}s of 600s; bats at app bits: {batted}; windows nudged: {nudgedWindow}");
            log.AddRange(counts);
            log.Add("  first notes:");
            log.AddRange(notes.Take(60).Select(n => "    " + n));
            Sheet(frames, Path.Combine(dir, "pet-app-life.png"));
        }

        static BitmapSource Scene(CatBrain cat, RECT app, List<(string Key, RECT R)> rows, List<(string Key, RECT R)> bits, RECT bar, RECT screen)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(40, 56, 90)), null, new Rect(0, 0, screen.Width, screen.Height));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(49, 51, 56)), null, new Rect(app.Left, app.Top, app.Width, app.Height));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(30, 31, 34)), null, new Rect(app.Left, app.Top, app.Width, 34));
                foreach (var r in rows) dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(88, 101, 242)), null, new Point(app.Left + 100, r.R.Top + 22), 16, 16);
                foreach (var b in bits) dc.DrawRectangle(new SolidColorBrush(b.Key.Contains("name") ? Color.FromRgb(242, 243, 245) : Color.FromRgb(180, 186, 194)), null, new Rect(b.R.Left, b.R.Top + 4, b.R.Width, b.R.Height - 8));
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(235, 26, 28, 36)), null, new Rect(bar.Left, bar.Top, bar.Width, bar.Height));
                PetArt.Draw(dc, cat, new Point(cat.X, cat.Y));
                dc.DrawText(new FormattedText(cat.State + " " + (cat.Key ?? ""), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24, Brushes.Yellow, 1), new Point(cat.X - 30, cat.Y - 120));
            }
            var rtb = new RenderTargetBitmap(screen.Width, screen.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        static void Sheet(List<(double T, BitmapSource B)> frames, string file)
        {
            if (frames.Count == 0) return;
            const int cols = 4; const double s = 0.25;
            int w = (int)(1920 * s), h = (int)(1080 * s), rowsN = (frames.Count + cols - 1) / cols;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < frames.Count; i++)
                {
                    var cell = new Rect(i % cols * w, i / cols * h, w, h);
                    dc.DrawImage(frames[i].B, cell);
                    dc.DrawText(new FormattedText($"{frames[i].T:0}s", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.White, 1), cell.TopLeft + new Vector(4, 2));
                }
            var rtb = new RenderTargetBitmap(cols * w, rowsN * h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(file);
            enc.Save(fs);
        }

        /// <summary>Reads the real open apps (front-most four) as the pets would, and pictures one small bit of the first readable one.</summary>
        static void Live(string dir, List<string> log)
        {
            log.Add("");
            log.Add("YOUR OPEN APPS (read only)");
            var (wins, _) = Weather.ScanWindows();
            int n = 0; bool pictured = false;
            foreach (var (key, r) in wins)
            {
                var h = new IntPtr(long.Parse(key.Substring(2)));
                if (WindowUtil.IsOwn(h) || !WindowUtil.IsAppWindow(h)) continue;
                if (++n > 4) break;
                var title = WindowUtil.GetTitle(h);
                title = title.Length > 30 ? title.Substring(0, 30) : title;
                // Chromium apps (Discord, Chrome) only explain themselves once asked, so ask twice.
                AppUiScanner.Scan(h);
                System.Threading.Thread.Sleep(1500);
                var sw = Stopwatch.StartNew();
                var items = AppUiScanner.Scan(h);
                log.Add($"  {WindowUtil.GetProcessName(h)} '{title}' {r.Width}x{r.Height}: {items.Count(i => i.Ledge)} ledges, {items.Count(i => i.Bit)} bits, read in {sw.ElapsedMilliseconds} ms");
                foreach (var it in items.Where(i => i.Ledge).Take(4)) log.Add($"     ledge {it.R.Left},{it.R.Top} {it.R.Width}x{it.R.Height}");
                if (!pictured)
                {
                    // A small one (an icon or button), not someone's message.
                    var small = items.Where(i => i.Bit && i.R.Width <= 40 && i.R.Height <= 40).FirstOrDefault();
                    if (small != null)
                    {
                        var sw2 = Stopwatch.StartNew();
                        var shot = AppBitWobble.Capture(h, small.R);
                        log.Add($"     picture of a {small.R.Width}x{small.R.Height} bit: {(shot == null ? "none (app draws nothing for it)" : "ok, background " + shot.Background)} in {sw2.ElapsedMilliseconds} ms");
                        if (shot != null)
                        {
                            var enc = new PngBitmapEncoder();
                            enc.Frames.Add(BitmapFrame.Create(shot.Image));
                            using var fs = File.Create(Path.Combine(dir, "bit.png"));
                            enc.Save(fs);
                            pictured = true;
                        }
                    }
                }
            }
        }
    }
}
#endif
