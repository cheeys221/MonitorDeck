using System;
using System.Linq;
using System.Windows;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Minimize animations that bend the window's picture point by point on its way into the taskbar button:
    /// a swirling vortex, a waving flag, an elastic stretch, a jelly jump, a poster rolling up, and a coin spin.
    /// Restoring plays the same thing backwards (t runs from 1 to 0).
    /// </summary>
    public sealed partial class MinimizeEffects
    {
        static readonly string[] WarpStyles = { "Vortex", "Wave", "Elastic", "Jelly", "Roll up", "Spin" };

        /// <summary>Draws one frame of a bending style; false if the style isn't one of them.</summary>
        bool WarpFrame(Anim a, double t)
        {
            if (!WarpStyles.Contains(a.Style)) return false;
            var v = a.Visible;
            double W = v.Width, H = v.Height;
            var c0 = new Point(v.Left + W / 2.0, v.Top + H / 2.0);
            var T = Center(a.To);
            double icon = Math.Max(24, Math.Min(a.To.Width, a.To.Height) * 0.8);
            double small = icon / Math.Max(W, H);
            double fadeEnd = t < 0.86 ? 1 : 1 - (t - 0.86) / 0.14;
            Func<double, double, Point> f;
            switch (a.Style)
            {
                case "Vortex":
                {
                    // Spins into a whirlpool (the middle turns most) while it shrinks into the button.
                    double e = EaseInOut(t);
                    var c = Lerp(c0, T, e);
                    double s = 1 + (small - 1) * e, maxR = 0.5 * Math.Sqrt(W * W + H * H);
                    f = (u, vv) =>
                    {
                        double dx = (u - 0.5) * W, dy = (vv - 0.5) * H;
                        double rho = Math.Sqrt(dx * dx + dy * dy) / maxR;
                        double th = e * Math.PI * 3.2 * (1.25 - rho);
                        double cs = Math.Cos(th), sn = Math.Sin(th);
                        return new Point(c.X + (dx * cs - dy * sn) * s, c.Y + (dx * sn + dy * cs) * s);
                    };
                    break;
                }
                case "Wave":
                {
                    // Ripples like a flag in the wind while it sails in an arc into the button.
                    double e = EaseInOut(t);
                    var ctrl = new Point((c0.X + T.X) / 2, Math.Min(c0.Y, T.Y) - H * 0.35);
                    var c = Bezier(c0, ctrl, T, e);
                    double s = 1 + (small - 1) * e, amp = H * 0.11 * Math.Sin(Math.PI * Math.Min(1, t * 1.3));
                    f = (u, vv) =>
                    {
                        double ph = 2 * Math.PI * (1.4 * u - 2.6 * t);
                        double dx = (u - 0.5) * W - amp * 0.25 * Math.Cos(ph) * u, dy = (vv - 0.5) * H + amp * Math.Sin(ph) * (0.25 + 0.75 * u);
                        return new Point(c.X + dx * s, c.Y + dy * s);
                    };
                    break;
                }
                case "Elastic":
                {
                    // Like taffy: the parts nearest the button leave first, the rest stretch after them and snap in.
                    double maxD = new[] { new Point(v.Left, v.Top), new Point(v.Right, v.Top), new Point(v.Left, v.Bottom), new Point(v.Right, v.Bottom) }
                        .Max(q => (q - T).Length);
                    f = (u, vv) =>
                    {
                        var P = new Point(v.Left + u * W, v.Top + vv * H);
                        var Q = new Point(T.X + (u - 0.5) * icon, T.Y + (vv - 0.5) * icon * 0.75);
                        double delay = (P - T).Length / Math.Max(1, maxD) * 0.45;
                        double k = Clamp01((t - delay) / 0.55);
                        const double c1 = 1.70158, c3 = c1 + 1;
                        double ease = c3 * k * k * k - c1 * k * k; // pulls back a touch, then shoots in
                        return new Point(P.X + (Q.X - P.X) * ease, P.Y + (Q.Y - P.Y) * ease);
                    };
                    break;
                }
                case "Jelly":
                {
                    // Squashes down, then jumps in a wobbly arc into the button.
                    double q = t < 0.22 ? Math.Sin(Math.PI * t / 0.22) * 0.2 : 0;
                    double j = EaseInOut(Clamp01((t - 0.18) / 0.82));
                    var ctrl = new Point((c0.X + T.X) / 2, Math.Min(c0.Y, T.Y) - H * 0.55);
                    var c = Bezier(c0, ctrl, T, j);
                    double s = 1 + (small - 1) * j, stretch = 1 + 0.28 * Math.Sin(Math.PI * j), wob = Math.Sin(Math.PI * j) * 0.05;
                    f = (u, vv) =>
                    {
                        // Squash about the bottom edge first.
                        double dx = (u - 0.5) * W * (1 + q * 0.6), dy = (vv - 0.5) * H;
                        dy = H / 2 - (H / 2 - dy) * (1 - q);
                        dx += Math.Sin(vv * Math.PI * 2 + t * 34) * W * wob;
                        return new Point(c.X + dx * s / stretch, c.Y + dy * s * stretch);
                    };
                    break;
                }
                case "Roll up":
                {
                    // Rolls up from the top like a poster, then the roll flies into the button.
                    double R = Math.Clamp(H * 0.09, 18, 64), F = Math.Max(W, H) * 1.2;
                    double rollY = v.Top + H * EaseInOut(Clamp01(t / 0.62));
                    double e2 = EaseInOut(Clamp01((t - 0.62) / 0.38));
                    var tube = new Point(c0.X, v.Bottom);
                    var c = Lerp(tube, T, e2);
                    double sx = 1 + (icon / W - 1) * e2, sy = 1 + (Math.Min(1, icon / (2 * R)) - 1) * e2;
                    f = (u, vv) =>
                    {
                        double x = v.Left + u * W, y = v.Top + vv * H;
                        if (y < rollY)
                        {
                            double th = (rollY - y) / R, z = R * (1 - Math.Cos(th));
                            y = rollY - R * Math.Sin(th);
                            x = c0.X + (x - c0.X) * F / Math.Max(1, F - z); // the near side of the roll looks a little wider
                        }
                        if (e2 <= 0) return new Point(x, y);
                        return new Point(c.X + (x - tube.X) * sx, c.Y + (y - tube.Y) * sy);
                    };
                    break;
                }
                default: // Spin
                {
                    // Spins like a tossed coin while it shrinks into the button.
                    double e = EaseInOut(t);
                    var c = Lerp(c0, T, e);
                    double s = 1 + (small - 1) * e, phi = e * Math.PI * 4, F = Math.Max(W, H) * 2 * s + 1;
                    double cs = Math.Cos(phi), sn = Math.Sin(phi);
                    f = (u, vv) =>
                    {
                        double dx = (u - 0.5) * W * s, dy = (vv - 0.5) * H * s;
                        double k = F / Math.Max(1, F - dx * sn);
                        return new Point(c.X + dx * cs * k, c.Y + dy * k);
                    };
                    break;
                }
            }
            var m = a.Mesh;
            var o = a.Origin;
            for (int r = 0; r <= m.Rows; r++)
            {
                double vv = (double)r / m.Rows;
                for (int col = 0; col <= MeshView.Cols; col++)
                {
                    var p = f((double)col / MeshView.Cols, vv);
                    m.SetPoint(r, col, p.X - o.X, p.Y - o.Y);
                }
            }
            m.Commit(fadeEnd);
            return true;
        }

        static Point Lerp(Point a, Point b, double e) => new Point(a.X + (b.X - a.X) * e, a.Y + (b.Y - a.Y) * e);

        static Point Bezier(Point a, Point c, Point b, double k)
        {
            double q = 1 - k;
            return new Point(q * q * a.X + 2 * q * k * c.X + k * k * b.X, q * q * a.Y + 2 * q * k * c.Y + k * k * b.Y);
        }
    }
}
