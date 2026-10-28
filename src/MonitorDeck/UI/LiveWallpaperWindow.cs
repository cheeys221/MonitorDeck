using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Live wallpaper for one monitor: a looping video or an animated scene, placed inside the desktop
    /// layer that sits between the normal wallpaper and the desktop icons.
    /// </summary>
    public sealed class LiveWallpaperWindow : Window
    {
        const int GWL_STYLE = -16;
        const long WS_CHILD = 0x40000000, WS_POPUP = 0x80000000;

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref POINT p);

        readonly Storyboard _story = new Storyboard();
        readonly Grid _root = new Grid { ClipToBounds = true };
        readonly WallpaperExtras _s;
        readonly Random _rng = new Random();
        MediaElement _video;
        double _w, _h;

        public LiveWallpaperWindow(WallpaperExtras s, MonitorInfo m, IntPtr host)
        {
            _s = s;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Background = Brushes.Black;
            Content = _root;
            Left = -30000;
            Top = -30000;
            Width = 10;
            Height = 10;
            Title = "MonitorDeck live wallpaper";
            Timeline.SetDesiredFrameRate(_story, 30); // smooth enough, and easier on the battery

            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            // Turn it into a child of the desktop layer, then size it to this monitor.
            long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr((style | WS_CHILD) & ~WS_POPUP));
            SetParent(hwnd, host);
            var tl = new POINT(m.Bounds.Left, m.Bounds.Top);
            ScreenToClient(host, ref tl);
            Show();
            Win32.SetWindowPos(hwnd, IntPtr.Zero, tl.X, tl.Y, m.Bounds.Width, m.Bounds.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);

            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            _w = m.Bounds.Width / dpi;
            _h = m.Bounds.Height / dpi;
            Build();
        }

        Color C1 => Parse(_s.LiveColor1, Color.FromRgb(0x4C, 0x9E, 0xFF));
        Color C2 => Parse(_s.LiveColor2, Color.FromRgb(0x9B, 0x6B, 0xFF));
        static Color Parse(string s, Color fallback) { try { return (Color)ColorConverter.ConvertFromString(s); } catch { return fallback; } }
        static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        double R(double min, double max) => min + _rng.NextDouble() * (max - min);

        void Build()
        {
            switch (_s.LiveKind)
            {
                case "Video file": BuildVideo(); return;
                case "Floating bubbles": BuildBubbles(); break;
                case "Starfield": BuildStars(); break;
                case "Gradient waves": BuildWaves(); break;
                default: BuildAurora(); break;
            }
            _story.Begin(_root, true);
        }

        void Animate(DependencyObject target, string property, double from, double to, double seconds, bool reverse = true, double delay = 0)
        {
            var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
            {
                AutoReverse = reverse,
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromSeconds(delay),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, new PropertyPath(property));
            _story.Children.Add(a);
        }

        // ---- scenes (all drawn from scratch with shapes and gradients) ----

        void BuildAurora()
        {
            _root.Background = new SolidColorBrush(Color.FromRgb(0x07, 0x09, 0x14));
            var canvas = new Canvas();
            var colors = new[] { C1, C2, Color.FromRgb(0x2E, 0xE6, 0xB0), C1 };
            for (int i = 0; i < 4; i++)
            {
                double size = Math.Max(_w, _h) * R(0.55, 0.85);
                var blob = new Ellipse
                {
                    Width = size,
                    Height = size * 0.6,
                    Fill = new RadialGradientBrush(WithAlpha(colors[i], 0xA0), WithAlpha(colors[i], 0)),
                    Effect = new BlurEffect { Radius = 80 },
                    Opacity = 0.75,
                };
                var tt = new TranslateTransform(R(-0.2, 0.6) * _w, R(-0.2, 0.5) * _h);
                blob.RenderTransform = tt;
                canvas.Children.Add(blob);
                Animate(tt, "X", tt.X, tt.X + R(-0.3, 0.3) * _w, R(18, 30));
                Animate(tt, "Y", tt.Y, tt.Y + R(-0.2, 0.2) * _h, R(14, 26));
                Animate(blob, "Opacity", 0.45, 0.85, R(8, 14));
            }
            _root.Children.Add(canvas);
        }

        void BuildBubbles()
        {
            _root.Background = new LinearGradientBrush(Color.FromRgb(0x0B, 0x10, 0x22), Color.FromRgb(0x1A, 0x10, 0x2A), 90);
            var canvas = new Canvas();
            for (int i = 0; i < 34; i++)
            {
                double size = R(14, 90);
                var c = i % 2 == 0 ? C1 : C2;
                var bubble = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = new RadialGradientBrush(WithAlpha(c, 0x10), WithAlpha(c, 0x55)) { GradientOrigin = new Point(0.35, 0.3) },
                    Stroke = new SolidColorBrush(WithAlpha(Colors.White, 0x30)),
                    StrokeThickness = 1,
                };
                Canvas.SetLeft(bubble, R(0, _w));
                var tt = new TranslateTransform(0, 0);
                bubble.RenderTransform = tt;
                Canvas.SetTop(bubble, _h);
                canvas.Children.Add(bubble);
                double secs = R(20, 45);
                Animate(tt, "Y", 0, -_h - size - 20, secs, reverse: false, delay: -R(0, secs));
                Animate(tt, "X", -R(10, 40), R(10, 40), R(4, 8));
            }
            _root.Children.Add(canvas);
        }

        void BuildStars()
        {
            _root.Background = new RadialGradientBrush(Color.FromRgb(0x10, 0x14, 0x2C), Color.FromRgb(0x02, 0x03, 0x08)) { Center = new Point(0.5, 0.6), RadiusX = 0.9, RadiusY = 0.9 };
            var canvas = new Canvas();
            var drift = new TranslateTransform();
            canvas.RenderTransform = drift;
            for (int i = 0; i < 260; i++)
            {
                double size = R(0.8, 2.6);
                var star = new Ellipse { Width = size, Height = size, Fill = new SolidColorBrush(i % 9 == 0 ? C1 : Colors.White), Opacity = R(0.3, 1) };
                Canvas.SetLeft(star, R(-40, _w + 40));
                Canvas.SetTop(star, R(-40, _h + 40));
                canvas.Children.Add(star);
                if (i % 3 == 0) Animate(star, "Opacity", 0.15, 1, R(1.5, 5), delay: -R(0, 5));
            }
            _root.Children.Add(canvas);
            Animate(drift, "X", -30, 30, 60);
            Animate(drift, "Y", -15, 15, 45);
        }

        void BuildWaves()
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            var s1 = new GradientStop(C1, 0);
            var s2 = new GradientStop(Color.FromRgb(0x10, 0x12, 0x20), 0.5);
            var s3 = new GradientStop(C2, 1);
            brush.GradientStops.Add(s1);
            brush.GradientStops.Add(s2);
            brush.GradientStops.Add(s3);
            _root.Background = brush;
            Animate(s2, "Offset", 0.2, 0.8, 16);
            Animate(s1, "Offset", -0.3, 0.15, 21);
            Animate(s3, "Offset", 0.85, 1.3, 19);
            // Soft wave bands on top.
            var canvas = new Canvas();
            for (int i = 0; i < 3; i++)
            {
                var wave = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse($"M0,{_h * 0.6} C{_w * 0.25},{_h * 0.45} {_w * 0.5},{_h * 0.75} {_w},{_h * 0.55} L{_w},{_h} L0,{_h} Z"),
                    Fill = new SolidColorBrush(WithAlpha(Colors.White, (byte)(0x0C + i * 4))),
                };
                var tt = new TranslateTransform(0, i * 40);
                wave.RenderTransform = tt;
                canvas.Children.Add(wave);
                Animate(tt, "Y", i * 40 - 30, i * 40 + 30, R(9, 15));
            }
            _root.Children.Add(canvas);
        }

        void BuildVideo()
        {
            _root.Background = Brushes.Black;
            if (string.IsNullOrWhiteSpace(_s.LiveVideo) || !File.Exists(_s.LiveVideo))
            {
                _root.Children.Add(new TextBlock { Text = "Choose a video for your live wallpaper in MonitorDeck › Wallpaper", Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 16 });
                return;
            }
            _video = new MediaElement
            {
                Source = new Uri(_s.LiveVideo),
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.UniformToFill,
                IsMuted = _s.LiveMuted,
                Volume = _s.LiveMuted ? 0 : 0.5,
            };
            _video.MediaEnded += (s, e) => { _video.Position = TimeSpan.Zero; _video.Play(); };
            _root.Children.Add(_video);
            _video.Play();
        }

        public void SetPaused(bool paused)
        {
            if (_video != null) { if (paused) _video.Pause(); else _video.Play(); return; }
            if (paused) _story.Pause(_root); else _story.Resume(_root);
        }

        protected override void OnClosed(EventArgs e)
        {
            try { _story.Stop(_root); } catch { }
            _video?.Close();
            base.OnClosed(e);
        }
    }
}
