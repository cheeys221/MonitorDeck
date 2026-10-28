using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Cursor helpers for presenting and finding the pointer: a soft ring that follows the cursor,
    /// ripples where you click, and a big pulse when you shake the mouse.
    /// </summary>
    public sealed class CursorEffects : IDisposable
    {
        sealed class Layer : PixelWindow
        {
            public readonly Ellipse Ring = new Ellipse { StrokeThickness = 3 };
            public Layer()
            {
                AllowsTransparency = true;
                Topmost = true;
                Background = Brushes.Transparent;
                Content = Ring;
                CreateHandle(0x20 /* click-through */);
            }
        }

        readonly DispatcherTimer _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        CursorSettings _s;
        Layer _halo;
        Color _color;
        bool _left, _right;
        readonly List<(DateTime When, int X)> _moves = new List<(DateTime, int)>();
        DateTime _lastShake;

        public CursorEffects() { _poll.Tick += (s, e) => Tick(); }

        public void Configure(CursorSettings s)
        {
            _s = s;
            try { _color = (Color)ColorConverter.ConvertFromString(s.Color); } catch { _color = Color.FromRgb(0xFF, 0xD4, 0x3B); }
            bool any = s.Highlight || s.ClickRipples || s.ShakeToFind;
            if (!s.Highlight) { _halo?.Close(); _halo = null; }
            if (any) _poll.Start(); else _poll.Stop();
        }

        void Tick()
        {
            Win32.GetCursorPos(out var p);
            double scale = Win32.ScaleForMonitor(Win32.MonitorFromPoint(p, Win32.MONITOR_DEFAULTTONEAREST));

            if (_s.Highlight)
            {
                if (_halo == null)
                {
                    _halo = new Layer();
                    _halo.Ring.Stroke = new SolidColorBrush(Color.FromArgb(0xD0, _color.R, _color.G, _color.B));
                    _halo.Ring.Fill = new SolidColorBrush(Color.FromArgb(0x30, _color.R, _color.G, _color.B));
                }
                int r = (int)(26 * scale);
                _halo.PlaceAt(new RECT(p.X - r, p.Y - r, p.X + r, p.Y + r));
            }

            if (_s.ClickRipples)
            {
                bool l = (Win32.GetAsyncKeyState(0x01) & 0x8000) != 0, rr = (Win32.GetAsyncKeyState(0x02) & 0x8000) != 0;
                if (l && !_left) Ripple(p, scale, _color);
                if (rr && !_right) Ripple(p, scale, Color.FromRgb(0x4C, 0x9E, 0xFF));
                _left = l; _right = rr;
            }

            if (_s.ShakeToFind) DetectShake(p, scale);
        }

        static void Ripple(POINT p, double scale, Color c)
        {
            var w = new Layer();
            w.Ring.Stroke = new SolidColorBrush(c);
            int r = (int)(40 * scale);
            w.PlaceAt(new RECT(p.X - r, p.Y - r, p.X + r, p.Y + r));
            var st = new ScaleTransform(0.2, 0.2);
            w.Ring.RenderTransformOrigin = new Point(0.5, 0.5);
            w.Ring.RenderTransform = st;
            var grow = new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(420));
            fade.Completed += (s, e) => w.Close();
            st.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            w.Ring.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        void DetectShake(POINT p, double scale)
        {
            var now = DateTime.Now;
            _moves.Add((now, p.X));
            _moves.RemoveAll(m => (now - m.When).TotalMilliseconds > 600);
            if ((now - _lastShake).TotalSeconds < 1.5 || _moves.Count < 6) return;
            // Count left/right direction changes over big enough moves.
            int flips = 0, dir = 0;
            for (int i = 1; i < _moves.Count; i++)
            {
                int dx = _moves[i].X - _moves[i - 1].X;
                if (Math.Abs(dx) < 6 * scale) continue;
                int d = Math.Sign(dx);
                if (dir != 0 && d != dir) flips++;
                dir = d;
            }
            if (flips < 4) return;
            _lastShake = now;
            _moves.Clear();
            var w = new Layer();
            w.Ring.Stroke = new SolidColorBrush(_color);
            w.Ring.StrokeThickness = 6;
            w.Ring.Fill = new SolidColorBrush(Color.FromArgb(0x40, _color.R, _color.G, _color.B));
            int r = (int)(110 * scale);
            w.PlaceAt(new RECT(p.X - r, p.Y - r, p.X + r, p.Y + r));
            var st = new ScaleTransform(1, 1);
            w.Ring.RenderTransformOrigin = new Point(0.5, 0.5);
            w.Ring.RenderTransform = st;
            var shrink = new DoubleAnimation(1, 0.15, TimeSpan.FromMilliseconds(700)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            shrink.Completed += (s, e) => w.Close();
            st.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        }

        public void Dispose()
        {
            _poll.Stop();
            _halo?.Close();
            _halo = null;
        }
    }
}
