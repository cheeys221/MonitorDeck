#if DEBUG
using System;
using System.Collections.Generic;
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
    /// Test builds only: draws close and minimize effects off-screen, with a made-up sample window, into contact
    /// sheets (12 moments each). Nothing is shown on screen and no real window is touched. Shader-based looks
    /// (Ink in water, Wasted, Burn away…) can't be drawn this way, so those show without their shader.
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        public static void RenderTest(string dir, string kind, string[] styles)
        {
            Directory.CreateDirectory(dir);
            var mon = Monitors.GetAll().First(m => m.IsPrimary).Bounds;
            var pic = SamplePicture(900, 600);
            int left = mon.Left + (mon.Width - 900) / 2, top = mon.Top + (mon.Height - 600) / 2 - 60;
            var r = new RECT(left, top, left + 900, top + 600);
            foreach (var style in styles)
            {
                if (kind == "close" && ShaderStyles.Contains(style))
                    File.AppendAllText(Path.Combine(dir, "shaders.txt"), $"{style}: {(Shader(style) != null ? "compiled" : "FAILED to compile")}\n");
                var fx = new MinimizeEffects(null);
                fx._overlay = new FxOverlay();
                fx._overlay.Offscreen(mon);
                var frames = new List<(double T, BitmapSource B)>();
                if (kind == "close")
                {
                    var p = new Primed { Picture = pic, Rect = r, Hit = new Point(r.Right - 20, r.Top + 15), At = DateTime.Now };
                    var a = new CloseAnim { Style = style, Duration = CloseDuration(style) };
                    var frame = fx.MakeClose(a, p, style, MeltRoom(r));
                    for (int i = 0; i < 12; i++) { double t = i / 11.0 * 0.97; frame(t, t * a.Duration / 1000); frames.Add((t, fx._overlay.Snapshot())); }
                }
                else
                {
                    int cx = mon.Left + mon.Width / 2;
                    var anim = new Anim { Style = style, Visible = r, From = r, To = new RECT(cx - 22, mon.Bottom - 48, cx + 22, mon.Bottom - 4), Origin = fx._overlay.Origin };
                    anim.Mesh = fx._overlay.AddMesh(pic);
                    for (int i = 0; i < 12; i++) { double t = i / 11.0; fx.FrameAt(anim, t); frames.Add((t, fx._overlay.Snapshot())); }
                }
                SaveSheet(frames, Path.Combine(dir, kind + "-" + style.Replace(" ", "").Replace(".", "") + ".png"), mon);
            }
        }

        static void SaveSheet(List<(double T, BitmapSource B)> frames, string file, RECT mon)
        {
            double k = 0.25;
            int tw = (int)(mon.Width * k), th = (int)(mon.Height * k);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bg = new SolidColorBrush(Color.FromRgb(32, 36, 48));
                for (int i = 0; i < frames.Count; i++)
                {
                    var rect = new Rect(i % 4 * tw, i / 4 * th, tw, th);
                    dc.DrawRectangle(bg, new Pen(Brushes.Black, 1), rect);
                    dc.DrawImage(frames[i].B, rect);
                    dc.DrawText(new FormattedText($"t={frames[i].T:0.00}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Yellow, 1), rect.TopLeft + new Vector(4, 2));
                }
            }
            var rtb = new RenderTargetBitmap(tw * 4, th * 3, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var f = File.Create(file);
            enc.Save(f);
        }

        /// <summary>A made-up window to animate: title bar, colorful content and some text.</summary>
        static BitmapSource SamplePicture(int w, int h)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(92, 70, 220), Color.FromRgb(40, 140, 230), 30), null, new Rect(0, 0, w, h));
                var bubble = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
                var rnd = new Random(7);
                for (int i = 0; i < 14; i++) { double s = rnd.Next(30, 110); dc.DrawEllipse(bubble, null, new Point(rnd.Next(0, w), rnd.Next(40, h)), s / 2, s / 2); }
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, 34));
                dc.DrawText(new FormattedText("Sample window", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13, Brushes.Black, 1), new Point(12, 8));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(232, 17, 35)), null, new Rect(w - 46, 0, 46, 34));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(255, 214, 0)), null, new Rect(50, 70, 150, 80));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(255, 90, 70)), null, new Rect(w - 220, h - 140, 150, 90));
                dc.DrawText(new FormattedText("Close me!", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 54, Brushes.White, 1), new Point(w / 2 - 120, h / 2 - 40));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }
}
#endif
