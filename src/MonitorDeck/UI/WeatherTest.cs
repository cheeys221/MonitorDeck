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
    /// <summary>
    /// Test builds only: runs the weather on a made-up desktop (two overlapping windows, a taskbar, three icons)
    /// off-screen and saves moments of it as a contact sheet. Partway through, the front window is dragged
    /// sideways, to see the snow and leaves on it shaken off. Nothing is shown and no real window is used.
    /// </summary>
    public static class WeatherTest
    {
        public static void Run(string dir, string mode, bool inFront)
        {
            Directory.CreateDirectory(dir);
            var screen = new RECT(0, 0, 1920, 1080);
            var sim = new WeatherSim { Mode = mode, Amount = 0.7, WindSetting = 0.35, PileUp = true, Screens = new List<RECT> { screen } };
            var bar = new RECT(0, 1032, 1920, 1080);
            var icons = new List<RECT> { new RECT(24, 24, 100, 110), new RECT(24, 130, 100, 216), new RECT(24, 236, 100, 322) };
            RECT back = new RECT(260, 300, 1120, 820), front = new RECT(880, 520, 1560, 960), widget = new RECT(1620, 140, 1860, 330);
            double[] shots = { 5, 17.9, 19.3, 20.6, 26.4, 40 };
            var frames = new List<(double T, BitmapSource B)>();
            double t = 0;
            const double dt = 1 / 60.0;
            int next = 0;
            while (next < shots.Length)
            {
                if (t >= 26 && front.Left == 880) front = new RECT(880 - 300, 520, 1560 - 300, 960); // drag the front window
                // The pointer: from 18 s to 21 s it sweeps left to right along the top of the back window, through its snow.
                double k = Math.Clamp((t - 18) / 3, 0, 1);
                sim.SetCursor(t < 18 ? 1400 : 300 + 780 * k, t < 18 ? 120 : back.Top - 3, dt);
                if ((int)(t / dt) % 6 == 0)
                    sim.SetSurfaces(Weather.BuildSurfaces(new List<(string, RECT)> { ("w:front", front), ("w:back", back), ("w:widget", widget) }, new List<(string, RECT)> { ("bar", bar) }, icons,
                        new List<(RECT, RECT)> { (screen, new RECT(0, 0, 1920, 1032)) }));
                sim.Step(dt);
                t += dt;
                if (t >= shots[next]) { frames.Add((t, Render(sim, screen, bar, icons, back, front, widget, inFront))); next++; }
            }
            Save(frames, Path.Combine(dir, "weather-" + mode.Replace(" ", "") + (inFront ? "-front" : "") + ".png"));
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);

        /// <summary>
        /// A short live check of the real layers (snow, behind windows): at points where the desktop shows, the
        /// screen must not turn black (the layer must be see-through) and the point must still belong to the
        /// desktop, not to MonitorDeck (clicks must go through). Reads single pixel values only; no pictures.
        /// </summary>
        public static void Live(string dir, int seconds, bool front, Action done)
        {
            Directory.CreateDirectory(dir);
            var mon = MonitorDeck.Core.Monitors.GetAll().First(m => m.IsPrimary).Bounds;
            var pts = new List<(int X, int Y)>();
            for (int i = 0; i < 6; i++) for (int j = 0; j < 4; j++) pts.Add((mon.Left + mon.Width * (i * 2 + 1) / 12, mon.Top + (mon.Height - 60) * (j * 2 + 1) / 8));
            bool Desktop(int x, int y)
            {
                var h = Win32.WindowFromPoint(new POINT { X = x, Y = y });
                var root = Win32.GetAncestor(h, 2);
                var c = MonitorDeck.Core.WindowUtil.GetClass(root);
                return c == "Progman" || c == "WorkerW";
            }
            var dc = GetDC(IntPtr.Zero);
            var desk = front ? pts : pts.Where(p => Desktop(p.X, p.Y)).ToList();
            IntPtr Under(int x, int y) => Win32.GetAncestor(Win32.WindowFromPoint(new POINT { X = x, Y = y }), 2);
            var owners = desk.Select(p => Under(p.X, p.Y)).ToList();
            var before = desk.Select(p => GetPixel(dc, p.X, p.Y)).ToList();
            var cpu0 = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime; var wall0 = DateTime.UtcNow;
            var w = new Weather();
            w.Configure(new MonitorDeck.Core.WeatherSettings { Mode = "Snow", Amount = 60, Wind = 30, Pile = true, BehindWindows = !front });
            System.Threading.Tasks.Task.Run(() =>
            {
                System.Threading.Thread.Sleep(seconds * 1000 / 2);
                var during = desk.Select(p => GetPixel(dc, p.X, p.Y)).ToList();
                int black = 0, ours = 0;
                string example = "";
                for (int i = 0; i < desk.Count; i++)
                {
                    if ((during[i] & 0xFFFFFF) == 0 && (before[i] & 0xFFFFFF) != 0) black++;
                    var now = Under(desk[i].X, desk[i].Y);
                    if (now != owners[i])
                    {
                        ours++;
                        if (example == "")
                            example = $"was '{MonitorDeck.Core.WindowUtil.GetTitle(owners[i])}' now '{MonitorDeck.Core.WindowUtil.GetTitle(now)}' own={MonitorDeck.Core.WindowUtil.IsOwn(now)} exStyle=0x{Win32.GetExStyle(now):X}";
                    }
                }
                System.Threading.Thread.Sleep(seconds * 1000 / 2);
                ReleaseDC(IntPtr.Zero, dc);
                double cpu = (System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalSeconds / (DateTime.UtcNow - wall0).TotalSeconds / Environment.ProcessorCount * 100;
                File.WriteAllText(Path.Combine(dir, "weather-live.txt"),
                    $"mode: {(front ? "in front" : "behind")}\npoints checked: {desk.Count} of {pts.Count}\nturned black: {black}\npoints now under another window (clicks blocked): {ours}\n{example}\nprocessor use: {cpu:0.0}% of the whole PC ({Environment.ProcessorCount} cores)\n");
                w.Dispose();
                done();
            });
        }

        static BitmapSource Render(WeatherSim sim, RECT screen, RECT bar, List<RECT> icons, RECT back, RECT front, RECT widget, bool inFront)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(38, 58, 92), Color.FromRgb(18, 24, 40), 90), null, new Rect(0, 0, screen.Width, screen.Height));
                foreach (var ic in icons) dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(90, 150, 230)), null, new Rect(ic.Left + 14, ic.Top + 6, 48, 48), 6, 6);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(200, 60, 70, 96)), null, new Rect(widget.Left, widget.Top, widget.Width, widget.Height), 12, 12);
                dc.DrawText(new FormattedText("12:34", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 54, Brushes.White, 1), new Point(widget.Left + 50, widget.Top + 50));
                if (!inFront) WeatherArt.Draw(dc, sim, screen); // weather on the desktop layer, behind windows
                foreach (var w in new[] { back, front })
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(236, 238, 244)), new Pen(new SolidColorBrush(Color.FromRgb(120, 124, 136)), 1), new Rect(w.Left, w.Top, w.Width, w.Height));
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(210, 214, 224)), null, new Rect(w.Left, w.Top, w.Width, 34));
                }
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(235, 26, 28, 36)), null, new Rect(bar.Left, bar.Top, bar.Width, bar.Height));
                if (inFront) WeatherArt.Draw(dc, sim, screen);
                // The pointer, as a small arrow with its tip at the cursor position.
                if (!double.IsNaN(sim.CursorX))
                {
                    var arrow = Geometry.Parse("M 0,0 L 0,22 L 6,17 L 10,26 L 14,24 L 10,16 L 17,16 Z").Clone();
                    arrow.Transform = new TranslateTransform(sim.CursorX, sim.CursorY);
                    dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1.5), arrow);
                }
            }
            var rtb = new RenderTargetBitmap(screen.Width, screen.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        static void Save(List<(double T, BitmapSource B)> frames, string file)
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
            var rtb = new RenderTargetBitmap(tw * 3, th * 2, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var f = File.Create(file);
            enc.Save(f);
        }
    }
}
#endif
