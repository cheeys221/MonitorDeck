using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Per-monitor wallpapers. We draw one big image covering every monitor (each part with its own
    /// picture, fit mode and background color) and hand it to Windows in "span" mode.
    /// </summary>
    public sealed class WallpaperManager
    {
        static readonly string[] Extensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };

        readonly DispatcherTimer _timer = new DispatcherTimer();
        readonly Dictionary<string, string> _current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> _sequence = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Random _random = new Random();
        WallpaperSettings _settings;
        bool _flip, _busy;

        public string LastError { get; private set; }

        public WallpaperManager()
        {
            _timer.Tick += (s, e) => Apply(true);
        }

        public void Configure(WallpaperSettings s)
        {
            _settings = s;
            _timer.Stop();
            if (s.Enabled && s.IntervalMinutes > 0)
            {
                _timer.Interval = TimeSpan.FromMinutes(s.IntervalMinutes);
                _timer.Start();
            }
        }

        public static void EnsureMonitors(WallpaperSettings s, List<MonitorInfo> monitors)
        {
            foreach (var m in monitors)
                if (!s.Monitors.Any(x => string.Equals(x.DeviceName, m.DeviceName, StringComparison.OrdinalIgnoreCase)))
                    s.Monitors.Add(new MonitorWallpaper { DeviceName = m.DeviceName });
        }

        sealed class Slot
        {
            public Rectangle Dest;
            public string Image;
            public Color Background;
            public Color? Background2;
            public int GradientAngle;
            public string Fit;
            public string ColorMode;
            public bool NoUpscale;
        }

        Slot MakeSlot(MonitorWallpaper cfg, MonitorInfo m, RECT v, string image) => new Slot
        {
            Dest = new Rectangle(m.Bounds.Left - v.Left, m.Bounds.Top - v.Top, m.Bounds.Width, m.Bounds.Height),
            Image = image,
            Background = ParseColor(cfg.Color),
            Background2 = string.IsNullOrWhiteSpace(cfg.Color2) ? null : ParseColor(cfg.Color2),
            GradientAngle = cfg.GradientAngle,
            Fit = cfg.Fit,
            ColorMode = cfg.ColorMode,
            NoUpscale = cfg.NoUpscale,
        };

        /// <param name="advance">True picks the next image from folders; false keeps the current ones.</param>
        public async void Apply(bool advance)
        {
            if (_settings == null || !_settings.Enabled || _busy) return;
            _busy = true;
            try
            {
                var monitors = Monitors.GetAll();
                EnsureMonitors(_settings, monitors);
                var v = Monitors.VirtualBounds(monitors);

                MonitorWallpaper ConfigFor(MonitorInfo m) =>
                    _settings.Monitors.First(x => string.Equals(x.DeviceName, m.DeviceName, StringComparison.OrdinalIgnoreCase));

                var slots = new List<Slot>();
                if (_settings.Mode == WallpaperSettings.ModeSame)
                {
                    // The main monitor's settings (and one picked picture) for every screen.
                    var main = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
                    var cfg = ConfigFor(main);
                    var image = PickImage(cfg, advance);
                    foreach (var m in monitors) slots.Add(MakeSlot(cfg, m, v, image));
                }
                else
                {
                    foreach (var m in monitors)
                    {
                        var cfg = ConfigFor(m);
                        slots.Add(MakeSlot(cfg, m, v, PickImage(cfg, advance)));
                    }
                }

                string span = _settings.Mode == WallpaperSettings.ModeSpan ? PickSpanImage(advance) : null;
                _flip = !_flip;
                string output = Path.Combine(AppPaths.DataDir, _flip ? "wallpaper-a.jpg" : "wallpaper-b.jpg");

                await Task.Run(() => Compose(v.Width, v.Height, slots, span, output));

                var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
                try
                {
                    dw.SetPosition(DesktopWallpaperPosition.Span);
                    dw.SetWallpaper(null, output);
                }
                finally { Marshal.ReleaseComObject(dw); }
                LastError = null;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Log.Error(ex, "Wallpaper");
            }
            finally { _busy = false; }
        }

        string PickSpanImage(bool advance)
        {
            var p = _settings.SpanImagePath;
            if (File.Exists(p)) return p;
            if (Directory.Exists(p)) return PickFromFolder("__span__", p, advance);
            return null;
        }

        string PickImage(MonitorWallpaper cfg, bool advance)
        {
            switch (cfg.Source)
            {
                case "Image": return File.Exists(cfg.Path) ? cfg.Path : null;
                case "Folder": return Directory.Exists(cfg.Path) ? PickFromFolder(cfg.DeviceName, cfg.Path, advance) : null;
                default: return null;
            }
        }

        string PickFromFolder(string key, string folder, bool advance)
        {
            if (!advance && _current.TryGetValue(key, out var existing) && File.Exists(existing) &&
                existing.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                return existing;

            var files = Directory.EnumerateFiles(folder, "*", _settings.IncludeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (files.Count == 0) return null;

            string pick;
            if (_settings.Shuffle)
            {
                do pick = files[_random.Next(files.Count)];
                while (files.Count > 1 && _current.TryGetValue(key, out var cur) && cur == pick);
            }
            else
            {
                _sequence.TryGetValue(key, out int i);
                pick = files[i % files.Count];
                _sequence[key] = i + 1;
            }
            _current[key] = pick;
            return pick;
        }

        static Color ParseColor(string s)
        {
            try { return ColorTranslator.FromHtml(s); } catch { return Color.FromArgb(30, 34, 48); }
        }

        static void Compose(int width, int height, List<Slot> slots, string spanImage, string output)
        {
            using var bmp = new Bitmap(Math.Max(1, width), Math.Max(1, height), PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.Clear(Color.Black);

                foreach (var s in slots)
                {
                    g.SetClip(s.Dest);
                    if (s.Background2 is Color c2)
                        using (var brush = new LinearGradientBrush(s.Dest, s.Background, c2, s.GradientAngle)) g.FillRectangle(brush, s.Dest);
                    else
                        using (var brush = new SolidBrush(s.Background)) g.FillRectangle(brush, s.Dest);
                    if (spanImage == null && s.Image != null)
                    {
                        using var img = LoadImage(s.Image);
                        if (img != null) DrawFitted(g, img, s.Dest, s.Fit, s.ColorMode, s.NoUpscale);
                    }
                    g.ResetClip();
                }

                if (spanImage != null)
                {
                    var first = slots.FirstOrDefault();
                    using var img = LoadImage(spanImage);
                    if (img != null) DrawFitted(g, img, new Rectangle(0, 0, width, height), "Fill", first?.ColorMode, false);
                }
            }

            var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
            bmp.Save(output, jpeg, parameters);
        }

        static Image LoadImage(string path)
        {
            try
            {
                // Copy into memory so the file isn't locked while it's the wallpaper source.
                var img = Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));
                const int orientationTag = 0x0112;
                if (img.PropertyIdList.Contains(orientationTag))
                {
                    var v = img.GetPropertyItem(orientationTag).Value;
                    var flip = v != null && v.Length > 0 ? v[0] switch
                    {
                        3 => RotateFlipType.Rotate180FlipNone,
                        6 => RotateFlipType.Rotate90FlipNone,
                        8 => RotateFlipType.Rotate270FlipNone,
                        _ => RotateFlipType.RotateNoneFlipNone,
                    } : RotateFlipType.RotateNoneFlipNone;
                    if (flip != RotateFlipType.RotateNoneFlipNone) img.RotateFlip(flip);
                }
                return img;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Loading image " + path);
                return null;
            }
        }

        static ImageAttributes ColorAttributes(string mode)
        {
            float[][] m = mode switch
            {
                "Grayscale" => new[]
                {
                    new[] { 0.299f, 0.299f, 0.299f, 0, 0 }, new[] { 0.587f, 0.587f, 0.587f, 0, 0 },
                    new[] { 0.114f, 0.114f, 0.114f, 0, 0 }, new float[] { 0, 0, 0, 1, 0 }, new float[] { 0, 0, 0, 0, 1 },
                },
                "Sepia" => new[]
                {
                    new[] { 0.393f, 0.349f, 0.272f, 0, 0 }, new[] { 0.769f, 0.686f, 0.534f, 0, 0 },
                    new[] { 0.189f, 0.168f, 0.131f, 0, 0 }, new float[] { 0, 0, 0, 1, 0 }, new float[] { 0, 0, 0, 0, 1 },
                },
                "Inverted" => new[]
                {
                    new float[] { -1, 0, 0, 0, 0 }, new float[] { 0, -1, 0, 0, 0 }, new float[] { 0, 0, -1, 0, 0 },
                    new float[] { 0, 0, 0, 1, 0 }, new float[] { 1, 1, 1, 0, 1 },
                },
                _ => null,
            };
            if (m == null) return null;
            var attrs = new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix(m));
            return attrs;
        }

        static void DrawFitted(Graphics g, Image img, Rectangle d, string fit, string colorMode, bool noUpscale)
        {
            int iw = img.Width, ih = img.Height;
            using var attrs = ColorAttributes(colorMode);
            void Draw(Rectangle r)
            {
                if (attrs == null) g.DrawImage(img, r);
                else g.DrawImage(img, r, 0, 0, iw, ih, GraphicsUnit.Pixel, attrs);
            }

            // "Don't enlarge small pictures": anything smaller than the screen is just centered.
            if (noUpscale && fit != "Tile" && iw <= d.Width && ih <= d.Height) fit = "Center";

            switch (fit)
            {
                case "Stretch":
                    Draw(d);
                    break;
                case "Center":
                    Draw(new Rectangle(d.X + (d.Width - iw) / 2, d.Y + (d.Height - ih) / 2, iw, ih));
                    break;
                case "Tile":
                    for (int y = d.Top; y < d.Bottom; y += ih)
                        for (int x = d.Left; x < d.Right; x += iw)
                            Draw(new Rectangle(x, y, iw, ih));
                    break;
                default:
                    double sx = (double)d.Width / iw, sy = (double)d.Height / ih;
                    double scale = fit switch
                    {
                        "Fit" => Math.Min(sx, sy),
                        "Fit width" => sx,
                        "Fit height" => sy,
                        _ => Math.Max(sx, sy), // Fill
                    };
                    int w = (int)Math.Round(iw * scale), h = (int)Math.Round(ih * scale);
                    Draw(new Rectangle(d.X + (d.Width - w) / 2, d.Y + (d.Height - h) / 2, w, h));
                    break;
            }
        }

        /// <summary>Puts one picture on every monitor, filling each screen (used by daily and time-of-day wallpapers).</summary>
        public static void SetImageEverywhere(string path)
        {
            try
            {
                var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
                try
                {
                    dw.SetPosition(DesktopWallpaperPosition.Fill);
                    dw.SetWallpaper(null, path);
                }
                finally { Marshal.ReleaseComObject(dw); }
            }
            catch (Exception ex) { Log.Error(ex, "Set wallpaper " + path); }
        }

        // ---- Windows' IDesktopWallpaper COM interface (only the methods we use, in vtable order) ----

        [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDesktopWallpaper
        {
            void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
            [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
            uint GetMonitorDevicePathCount();
            RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
            void SetBackgroundColor(uint color);
            uint GetBackgroundColor();
            void SetPosition(DesktopWallpaperPosition position);
            DesktopWallpaperPosition GetPosition();
        }

        [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
        class DesktopWallpaperClass { }

        enum DesktopWallpaperPosition { Center = 0, Tile = 1, Stretch = 2, Fit = 3, Fill = 4, Span = 5 }
    }
}
