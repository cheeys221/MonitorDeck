using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorDeck.UI
{
    /// <summary>MonitorDeck's own icon (two overlapping screens), drawn in code. Shared with the installer.</summary>
    public static class AppIcon
    {
        static Icon _cached;

        /// <summary>Draws the icon at any size (designed on a 64px grid).</summary>
        public static Bitmap Render(int size)
        {
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(System.Drawing.Color.Transparent);
            g.ScaleTransform(size / 64f, size / 64f);
            using var back = new SolidBrush(System.Drawing.Color.FromArgb(255, 64, 98, 214));
            using var front = new SolidBrush(System.Drawing.Color.FromArgb(255, 96, 184, 255));
            using var screen = new SolidBrush(System.Drawing.Color.FromArgb(255, 20, 26, 44));
            using var stand = new SolidBrush(System.Drawing.Color.FromArgb(255, 200, 212, 235));
            FillRound(g, back, new RectangleF(3, 8, 38, 28), 6);
            FillRound(g, screen, new RectangleF(7, 12, 30, 20), 3);
            FillRound(g, front, new RectangleF(21, 22, 40, 29), 6);
            FillRound(g, screen, new RectangleF(25, 26, 32, 21), 3);
            g.FillRectangle(stand, 37, 51, 8, 6);
            FillRound(g, stand, new RectangleF(30, 56, 22, 5), 2);
            return bmp;
        }

        public static Icon Create()
        {
            if (_cached != null) return _cached;
            using var bmp = Render(64);
            _cached = Icon.FromHandle(bmp.GetHicon());
            return _cached;
        }

        public static ImageSource CreateImageSource(int size = 128)
        {
            using var bmp = Render(size);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            ms.Position = 0;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }

        /// <summary>Writes a multi-size .ico (PNG-compressed entries) for the exe files.</summary>
        public static void WriteIco(string path)
        {
            var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
            var images = new List<byte[]>();
            foreach (var s in sizes)
            {
                using var bmp = Render(s);
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                images.Add(ms.ToArray());
            }

            using var fs = File.Create(path);
            using var w = new BinaryWriter(fs);
            w.Write((short)0);            // reserved
            w.Write((short)1);            // type: icon
            w.Write((short)sizes.Length); // count
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0);   // palette
                w.Write((byte)0);   // reserved
                w.Write((short)1);  // planes
                w.Write((short)32); // bits per pixel
                w.Write(images[i].Length);
                w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
        }

        static void FillRound(Graphics g, System.Drawing.Brush b, RectangleF r, float radius)
        {
            using var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(b, path);
        }
    }
}
