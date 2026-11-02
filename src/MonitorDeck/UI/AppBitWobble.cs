using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// A pet batted at a word, button or picture in an app: a copy of it jiggles for a moment where it is, over a patch
    /// of the app's own background, then disappears. It's only a picture on top; the app itself is never touched.
    /// </summary>
    sealed class AppBitWobble : Window
    {
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);

        /// <summary>A snapshot of one bit of an app and the color around it.</summary>
        public sealed class Shot
        {
            public BitmapSource Image;
            public Color Background;
            public RECT R;
        }

        const int Pad = 18;
        readonly Shot _shot;
        readonly int _dir;
        readonly Canvas _view;
        double _t;
        DispatcherTimer _timer;

        public IntPtr Hwnd { get; private set; }

        /// <summary>
        /// Takes a picture of the window (as the app draws it, so pets or other windows in front don't get in) and cuts
        /// the bit out. Null if the app can't be pictured (some draw nothing for PrintWindow).
        /// </summary>
        public static Shot Capture(IntPtr host, RECT r)
        {
            if (!Win32.GetWindowRect(host, out var wr) || wr.Width <= 0 || wr.Height <= 0 || wr.Width > 8000 || wr.Height > 8000) return null;
            using var bmp = new System.Drawing.Bitmap(wr.Width, wr.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                var dc = g.GetHdc();
                try { if (!PrintWindow(host, dc, 2 /* PW_RENDERFULLCONTENT */)) return null; }
                finally { g.ReleaseHdc(dc); }
            }
            var crop = new System.Drawing.Rectangle(r.Left - wr.Left, r.Top - wr.Top, r.Width, r.Height);
            crop.Intersect(new System.Drawing.Rectangle(0, 0, wr.Width, wr.Height));
            if (crop.Width < 4 || crop.Height < 4) return null;

            // The app's background: the most common color just around the bit.
            var counts = new Dictionary<int, int>();
            void Sample(int x, int y)
            {
                if (x < 0 || y < 0 || x >= wr.Width || y >= wr.Height) return;
                int c = bmp.GetPixel(x, y).ToArgb() | unchecked((int)0xFF000000);
                counts[c] = counts.TryGetValue(c, out var n) ? n + 1 : 1;
            }
            for (int x = crop.Left - 2; x < crop.Right + 2; x += 2) { Sample(x, crop.Top - 2); Sample(x, crop.Bottom + 1); }
            for (int y = crop.Top; y < crop.Bottom; y += 2) { Sample(crop.Left - 2, y); Sample(crop.Right + 1, y); }
            var bg = counts.Count == 0 ? System.Drawing.Color.Black : System.Drawing.Color.FromArgb(counts.OrderByDescending(kv => kv.Value).First().Key);

            using var part = bmp.Clone(crop, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            // A blank picture means the app didn't draw for us: better no wobble than a black box.
            bool any = false;
            for (int y = 0; y < part.Height && !any; y += 3)
                for (int x = 0; x < part.Width && !any; x += 3)
                {
                    var p = part.GetPixel(x, y);
                    if (p.A > 0 && (p.R | p.G | p.B) != 0) any = true;
                }
            if (!any) return null;
            var data = part.LockBits(new System.Drawing.Rectangle(0, 0, part.Width, part.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            BitmapSource src;
            try { src = BitmapSource.Create(part.Width, part.Height, 96, 96, PixelFormats.Bgra32, null, data.Scan0, data.Stride * part.Height, data.Stride); }
            finally { part.UnlockBits(data); }
            // Opaque: what PrintWindow gives can have an empty alpha channel.
            var opaque = new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            return new Shot
            {
                Image = opaque,
                Background = Color.FromRgb(bg.R, bg.G, bg.B),
                R = new RECT(wr.Left + crop.Left, wr.Top + crop.Top, wr.Left + crop.Right, wr.Top + crop.Bottom),
            };
        }

        public AppBitWobble(Shot shot, int dir)
        {
            _shot = shot;
            _dir = dir >= 0 ? 1 : -1;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000; Top = -32000; Width = 1; Height = 1;
            Title = "MonitorDeck pet effect";
            _view = new Canvas(this);
            Content = _view;
        }

        /// <summary>Shows it just above the app's window (under the pets) and plays the jiggle.</summary>
        public void Play(IntPtr host, IntPtr above, Action done)
        {
            Hwnd = new WindowInteropHelper(this).EnsureHandle();
            Win32.SetExStyle(Hwnd, Win32.GetExStyle(Hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | 0x20 /* WS_EX_TRANSPARENT: clicks go through */);
            var r = _shot.R;
            Show();
            Win32.SetWindowPos(Hwnd, above == IntPtr.Zero ? IntPtr.Zero /* HWND_TOP */ : above, r.Left - Pad, r.Top - Pad, r.Width + Pad * 2, r.Height + Pad * 2, Win32.SWP_NOACTIVATE);
            var started = DateTime.UtcNow;
            Win32.GetWindowRect(host, out var hostAt);
            _timer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
            _timer.Tick += (s, e) =>
            {
                _t = (DateTime.UtcNow - started).TotalSeconds;
                _view.InvalidateVisual();
                // Gone at once if the app moves or is clicked: a copy left behind would look like the app glitching.
                Win32.GetWindowRect(host, out var now);
                bool moved = now.Left != hostAt.Left || now.Top != hostAt.Top || now.Width != hostAt.Width || now.Height != hostAt.Height;
                bool pressed = (Win32.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Win32.GetAsyncKeyState(0x02) & 0x8000) != 0;
                if (_t > 0.8 || !Win32.IsWindow(host) || moved || pressed) { _timer.Stop(); Close(); done?.Invoke(); }
            };
            _timer.Start();
        }

        sealed class Canvas : FrameworkElement
        {
            readonly AppBitWobble _w;
            public Canvas(AppBitWobble w) => _w = w;

            protected override void OnRender(DrawingContext dc)
            {
                var r = _w._shot.R;
                double fw = r.Width + Pad * 2, fh = r.Height + Pad * 2;
                if (ActualWidth <= 0 || fw <= 0) return;
                double sx = ActualWidth / fw, sy = ActualHeight / fh;
                var hole = new Rect(Pad * sx - 0.5, Pad * sy - 0.5, r.Width * sx + 1, r.Height * sy + 1);
                // Fade the patch out at the very end so the real one is back without a jump.
                double t = _w._t, fade = t > 0.65 ? Math.Max(0, 1 - (t - 0.65) / 0.15) : 1;
                dc.PushOpacity(fade);
                dc.DrawRectangle(new SolidColorBrush(_w._shot.Background), null, hole);
                // Knocked sideways, springing back with a little tilt.
                double k = Math.Exp(-4.5 * t), amp = Math.Min(14, r.Width * 0.15) + 4;
                double dx = _w._dir * amp * k * Math.Sin(t * 22 + 0.3), angle = _w._dir * 5 * k * Math.Sin(t * 22 + 1.1);
                var img = new Rect(Pad * sx, Pad * sy, r.Width * sx, r.Height * sy);
                dc.PushTransform(new TranslateTransform(dx * sx, -Math.Abs(dx) * 0.15 * sy));
                dc.PushTransform(new RotateTransform(angle, img.Left + img.Width / 2, img.Bottom));
                dc.DrawImage(_w._shot.Image, img);
                dc.Pop(); dc.Pop(); dc.Pop();
            }
        }
    }
}
