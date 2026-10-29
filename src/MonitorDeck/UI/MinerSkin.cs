using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonitorDeck.Core;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Lets the miner in the "Minecraft" close effect wear a character skin picture the user picks: the standard
    /// 64×64 layout (classic or slim arms, with the outer layer for hats, jackets and sleeves) or the older 64×32 one,
    /// also at higher resolutions (128×128 and so on). MonitorDeck ships no skins; this only reads the user's file.
    ///
    /// The miner is seen from the side, facing right, so each part shows its left-hand side (the right arm and leg are
    /// behind the body, showing their inner side, in shade).
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        string _minerSkin = "";

        /// <summary>Uses a new skin file for the miner right away (empty = the built-in miner).</summary>
        public void SetMinerSkin(string path) => _minerSkin = path ?? "";

        /// <summary>The side views of each body part, ready to draw (pixels, pointing the way the miner faces).</summary>
        public sealed class SkinParts
        {
            public BitmapSource Head, Body, FrontArm, BackArm, FrontLeg, BackLeg;
            public bool Slim;
        }

        static string _cachedPath;
        static DateTime _cachedTime;
        static SkinParts _cached;

        /// <summary>Reads a skin file (cached until it changes). Null if there's none or it isn't a skin.</summary>
        static SkinParts LoadSkin(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                var time = File.GetLastWriteTimeUtc(path);
                if (path == _cachedPath && time == _cachedTime) return _cached;
                var parts = ReadSkin(path, out _);
                _cachedPath = path; _cachedTime = time; _cached = parts;
                return parts;
            }
            catch (Exception ex) { Log.Error(ex, "Miner skin"); return null; }
        }

        /// <summary>Checks a picture is a usable skin; <paramref name="problem"/> says why not.</summary>
        public static bool IsSkin(string path, out string problem)
        {
            try { return ReadSkin(path, out problem) != null; }
            catch (Exception ex) { problem = ex.Message; return false; }
        }

        static SkinParts ReadSkin(string path, out string problem)
        {
            problem = null;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            BitmapSource src = img.Format == PixelFormats.Bgra32 ? img : new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            if (w < 64 || w % 64 != 0 || (h != w && h != w / 2))
            {
                problem = $"That picture is {w}×{h}. A skin is 64×64 or 64×32 (or a bigger multiple, like 128×128).";
                return null;
            }
            int k = w / 64;
            bool legacy = h == w / 2;
            var px = new byte[w * h * 4];
            src.CopyPixels(px, w * 4, 0);

            byte A(int x, int y) => px[((y * k) * w + x * k) * 4 + 3];
            // Slim (3-pixel) arms leave the last column of the right arm's back empty.
            bool slim = false;
            if (!legacy)
            {
                slim = true;
                for (int y = 20; y < 32 && slim; y++) if (A(55, y) != 0) slim = false;
            }

            // Cuts out a w×h face (skin pixels), puts the outer layer on top, mirrors it if asked and shades it.
            BitmapSource Face(int x, int y, int fw, int fh, int ovx, int ovy, bool mirror, double shade)
            {
                int ow = fw * k, oh = fh * k;
                var o = new byte[ow * oh * 4];
                for (int j = 0; j < oh; j++)
                    for (int i = 0; i < ow; i++)
                    {
                        int si = (y * k + j) * w + x * k + i;
                        double b = px[si * 4], g = px[si * 4 + 1], r = px[si * 4 + 2], a = px[si * 4 + 3];
                        if (a == 0) { b = g = r = 40; a = 255; } // holes in the base layer: show as dark, not see-through
                        if (ovx >= 0)
                        {
                            int oi = (ovy * k + j) * w + ovx * k + i;
                            double oa = px[oi * 4 + 3] / 255.0;
                            b = b * (1 - oa) + px[oi * 4] * oa; g = g * (1 - oa) + px[oi * 4 + 1] * oa; r = r * (1 - oa) + px[oi * 4 + 2] * oa;
                        }
                        int di = (j * ow + (mirror ? ow - 1 - i : i)) * 4;
                        o[di] = (byte)(b * shade); o[di + 1] = (byte)(g * shade); o[di + 2] = (byte)(r * shade); o[di + 3] = 255;
                    }
                var bmp = BitmapSource.Create(ow, oh, 96, 96, PixelFormats.Bgra32, null, o, ow * 4);
                bmp.Freeze();
                return bmp;
            }

            // Side faces sit next to the front face in the skin, so they're mirrored to put the front on the right.
            const double back = 0.7;
            int armIn = slim ? 47 : 48;
            var parts = new SkinParts
            {
                Slim = slim,
                Head = Face(16, 8, 8, 8, 48, 8, true, 1),
                Body = Face(28, 20, 4, 12, legacy ? -1 : 28, 36, true, 1),
                BackArm = Face(armIn, 20, 4, 12, legacy ? -1 : armIn, 36, true, back),
                BackLeg = Face(8, 20, 4, 12, legacy ? -1 : 8, 36, true, back),
            };
            if (legacy)
            {
                // Old skins have no left arm or leg: the game mirrors the right ones.
                parts.FrontArm = Face(40, 20, 4, 12, -1, -1, false, 1);
                parts.FrontLeg = Face(0, 20, 4, 12, -1, -1, false, 1);
            }
            else
            {
                int armOut = slim ? 39 : 40, sleeveOut = slim ? 55 : 56;
                parts.FrontArm = Face(armOut, 52, 4, 12, sleeveOut, 52, true, 1);
                parts.FrontLeg = Face(24, 52, 4, 12, 8, 52, true, 1);
            }
            return parts;
        }

        /// <summary>The miner built from a skin's pictures instead of coloured boxes (same size, joints and pickaxe).</summary>
        static Canvas BuildFromSkin(double u, SkinParts s, out RotateTransform frontArm, out RotateTransform backArm, out RotateTransform frontLeg, out RotateTransform backLeg, out ScaleTransform flip)
        {
            double W = 30 * u, H = 34 * u, ox = 15 * u, oy = 33 * u;
            var fig = new Canvas { Width = W, Height = H, IsHitTestVisible = false, Visibility = Visibility.Hidden };
            void Pic(Canvas parent, BitmapSource b, double x0, double y0, double x1, double y1)
            {
                var im = new Image { Source = b, Stretch = Stretch.Fill, Width = (x1 - x0) * u + 0.5, Height = (y1 - y0) * u + 0.5 };
                RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.NearestNeighbor);
                Canvas.SetLeft(im, ox + x0 * u); Canvas.SetTop(im, oy + y0 * u);
                parent.Children.Add(im);
            }
            Canvas Limb(double py, out RotateTransform rot)
            {
                var c = new Canvas { Width = W, Height = H };
                rot = new RotateTransform(0, ox, oy + py * u);
                c.RenderTransform = rot;
                fig.Children.Add(c);
                return c;
            }
            Pic(Limb(-12, out backLeg), s.BackLeg, -2, -12, 2, 0);
            Pic(Limb(-22, out backArm), s.BackArm, -2, -24, 2, -12);
            Pic(fig, s.Body, -2, -24, 2, -12);
            Pic(fig, s.Head, -4, -32, 4, -24);
            Pic(Limb(-12, out frontLeg), s.FrontLeg, -2, -12, 2, 0);
            var fa = Limb(-22, out frontArm);
            var pick = new Image { Source = PickaxeSprite(), Stretch = Stretch.Fill, Width = 16 * 0.9 * u, Height = 16 * 0.9 * u };
            RenderOptions.SetBitmapScalingMode(pick, BitmapScalingMode.NearestNeighbor);
            Canvas.SetLeft(pick, ox - 3.5 * 0.9 * u); Canvas.SetTop(pick, oy - 12.4 * u - 12.5 * 0.9 * u);
            fa.Children.Add(pick);
            Pic(fa, s.FrontArm, -2, -24, 2, -12);
            flip = new ScaleTransform(1, 1, ox, 0);
            fig.RenderTransform = flip;
            return fig;
        }
    }
}
