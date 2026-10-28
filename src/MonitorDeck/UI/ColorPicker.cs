using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// A color wheel popup: drag on the wheel for the color, use the slider for brightness, or type a hex code.
    /// Changes are reported live; clicking away keeps the color, Esc puts the original back.
    /// </summary>
    public sealed class ColorPicker : GlassPanel
    {
        const int WheelSize = 220;
        static WriteableBitmap _wheel;
        static readonly string[] Presets =
        {
            "#FFFFFF", "#C8CCD6", "#6B7280", "#1B1D24", "#000000", "#FF5A5A", "#FF9F43", "#F5D547",
            "#3DDC84", "#2EC4B6", "#4C9EFF", "#2F6FDB", "#9B6BFF", "#FF6BC1",
        };

        readonly Action<string> _changed;
        readonly string _original;
        readonly Ellipse _marker = new Ellipse { Width = 16, Height = 16, Stroke = Brushes.White, StrokeThickness = 2.5, IsHitTestVisible = false };
        readonly Canvas _wheelHost = new Canvas { Width = WheelSize, Height = WheelSize };
        readonly Slider _value = new Slider { Minimum = 0, Maximum = 1, Width = WheelSize, Margin = new Thickness(0, 14, 0, 0) };
        readonly Border _valueTrack = new Border { Height = 10, CornerRadius = new CornerRadius(5), Width = WheelSize, Margin = new Thickness(0, 14, 0, -24), IsHitTestVisible = false };
        readonly Border _newSwatch = new Border { Width = 44, Height = 30, CornerRadius = new CornerRadius(0, 8, 8, 0) };
        readonly TextBox _hex = new TextBox { Width = 110, FontFamily = new FontFamily("Consolas"), FontSize = 14 };
        double _h, _s, _v = 1;
        bool _busy, _cancelled;

        /// <param name="initial">Current color as text (#RRGGBB).</param>
        /// <param name="changed">Called with the new color (#RRGGBB) whenever it changes.</param>
        public ColorPicker(string initial, Action<string> changed)
        {
            _changed = changed;
            _original = initial;
            Title = "MonitorDeck color";
            var start = Parse(initial) ?? Color.FromRgb(0x4C, 0x9E, 0xFF);
            (_h, _s, _v) = ToHsv(start);

            var root = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            root.Children.Add(Label("Pick a color", 14, null, FontWeights.SemiBold));

            // Wheel
            _wheelHost.Margin = new Thickness(0, 12, 0, 0);
            _wheelHost.Children.Add(new Image { Source = Wheel(), Width = WheelSize, Height = WheelSize });
            // Darkens the wheel to match the brightness slider.
            _shade = new Ellipse { Width = WheelSize, Height = WheelSize, Fill = Brushes.Black, IsHitTestVisible = false };
            _wheelHost.Children.Add(_shade);
            _wheelHost.Children.Add(_marker);
            _wheelHost.Background = Brushes.Transparent;
            _wheelHost.Cursor = Cursors.Cross;
            _wheelHost.MouseLeftButtonDown += (s, e) => { _wheelHost.CaptureMouse(); PickAt(e.GetPosition(_wheelHost)); e.Handled = true; };
            _wheelHost.MouseMove += (s, e) => { if (_wheelHost.IsMouseCaptured) PickAt(e.GetPosition(_wheelHost)); };
            _wheelHost.MouseLeftButtonUp += (s, e) => _wheelHost.ReleaseMouseCapture();
            root.Children.Add(_wheelHost);

            // Brightness
            var valueGrid = new Grid();
            valueGrid.Children.Add(_valueTrack);
            valueGrid.Children.Add(_value);
            _value.ValueChanged += (s, e) => { if (_busy) return; _v = _value.Value; Update(true); };
            root.Children.Add(Label("Brightness", 11, AppTheme.Dim));
            ((FrameworkElement)root.Children[root.Children.Count - 1]).Margin = new Thickness(0, 10, 0, 0);
            root.Children.Add(valueGrid);

            // Before / after + hex
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            var oldSwatch = new Border { Width = 44, Height = 30, CornerRadius = new CornerRadius(8, 0, 0, 8), Background = new SolidColorBrush(start), ToolTip = "Original (click to go back)", Cursor = Cursors.Hand };
            oldSwatch.MouseLeftButtonUp += (s, e) => { (_h, _s, _v) = ToHsv(start); Update(true); };
            row.Children.Add(oldSwatch);
            row.Children.Add(_newSwatch);
            _hex.Margin = new Thickness(12, 0, 0, 0);
            _hex.VerticalContentAlignment = VerticalAlignment.Center;
            _hex.TextChanged += (s, e) =>
            {
                if (_busy) return;
                var c = Parse(_hex.Text.Trim());
                if (c == null) return;
                (_h, _s, _v) = ToHsv(c.Value);
                Update(true, fromHex: true);
            };
            row.Children.Add(_hex);
            var dropper = new Button
            {
                Content = Glyph("", 15),
                Width = 34, Height = 30, Padding = new Thickness(0),
                Margin = new Thickness(8, 0, 0, 0),
                ToolTip = "Pick a color from anywhere on your screens",
            };
            System.Windows.Automation.AutomationProperties.SetName(dropper, "Pick from screen");
            dropper.Click += (s, e) => PickFromScreen();
            row.Children.Add(dropper);
            root.Children.Add(row);

            // Presets
            var presets = new WrapPanel { Width = WheelSize, Margin = new Thickness(0, 12, 0, 0) };
            foreach (var p in Presets)
            {
                var c = Parse(p).Value;
                var b = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 9, 8), Background = new SolidColorBrush(c), Cursor = Cursors.Hand, ToolTip = p, BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x80)) };
                b.MouseLeftButtonUp += (s, e) => { (_h, _s, _v) = ToHsv(c); Update(true); };
                presets.Children.Add(b);
            }
            root.Children.Add(presets);

            var done = new Button { Content = "Done", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90, Margin = new Thickness(0, 4, 0, 0), Style = (Style)Application.Current.FindResource("AccentButton") };
            done.Click += (s, e) => CloseAnimated();
            root.Children.Add(done);
            Content = root;

            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { _cancelled = true; _changed(_original); } };
            Update(false);
        }

        readonly Ellipse _shade;

        /// <summary>Hides the wheel, lets you click any pixel on any monitor, then comes back with that color.</summary>
        void PickFromScreen()
        {
            CloseOnDeactivate = false;
            Hide();
            ZoomLens.Pick(hex =>
            {
                Show();
                Core.WindowUtil.Activate(Hwnd);
                // Re-arm closing on focus loss once we're back in front.
                Dispatcher.BeginInvoke(new Action(() => CloseOnDeactivate = true), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var c = Parse(hex);
                if (c == null) return;
                (_h, _s, _v) = ToHsv(c.Value);
                Update(true);
            });
        }

        void PickAt(Point p)
        {
            double r = WheelSize / 2.0, dx = p.X - r, dy = p.Y - r;
            double dist = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / r);
            _h = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
            _s = dist;
            if (_v < 0.05) _v = 1; // picking on a black wheel would do nothing visible
            Update(true);
        }

        void Update(bool notify, bool fromHex = false)
        {
            _busy = true;
            var c = FromHsv(_h, _s, _v);
            string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            double r = WheelSize / 2.0, a = _h * Math.PI / 180;
            Canvas.SetLeft(_marker, r + Math.Cos(a) * _s * r - 8);
            Canvas.SetTop(_marker, r + Math.Sin(a) * _s * r - 8);
            _marker.Fill = new SolidColorBrush(c);
            // Dim the wheel with the brightness, but only partly, so the colors stay visible even for black.
            _shade.Opacity = (1 - _v) * 0.6;
            _value.Value = _v;
            var full = FromHsv(_h, _s, 1);
            _valueTrack.Background = new LinearGradientBrush(Colors.Black, full, 0);
            _newSwatch.Background = new SolidColorBrush(c);
            if (!fromHex) _hex.Text = hex;
            _busy = false;
            if (notify && !_cancelled) _changed(hex);
        }

        // ---- color math ----

        static Color? Parse(string s)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(s)) return null;
                if (!s.StartsWith("#")) s = "#" + s;
                if (s.Length != 7 && s.Length != 9) return null;
                var c = (Color)ColorConverter.ConvertFromString(s);
                return Color.FromRgb(c.R, c.G, c.B);
            }
            catch { return null; }
        }

        static (double H, double S, double V) ToHsv(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            double h = 0;
            if (d > 0)
            {
                if (max == r) h = 60 * (((g - b) / d) % 6);
                else if (max == g) h = 60 * ((b - r) / d + 2);
                else h = 60 * ((r - g) / d + 4);
            }
            if (h < 0) h += 360;
            return (h, max == 0 ? 0 : d / max, max);
        }

        static Color FromHsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            double r, g, b;
            if (h < 60) (r, g, b) = (c, x, 0);
            else if (h < 120) (r, g, b) = (x, c, 0);
            else if (h < 180) (r, g, b) = (0, c, x);
            else if (h < 240) (r, g, b) = (0, x, c);
            else if (h < 300) (r, g, b) = (x, 0, c);
            else (r, g, b) = (c, 0, x);
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        /// <summary>The hue/saturation disc (drawn once, then reused).</summary>
        static WriteableBitmap Wheel()
        {
            if (_wheel != null) return _wheel;
            int size = WheelSize * 2; // drawn at 2x so it stays crisp on high-DPI screens
            var bmp = new WriteableBitmap(size, size, 192, 192, PixelFormats.Bgra32, null);
            var px = new byte[size * size * 4];
            double r = size / 2.0;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    double dx = x - r + 0.5, dy = y - r + 0.5, dist = Math.Sqrt(dx * dx + dy * dy);
                    int i = (y * size + x) * 4;
                    if (dist > r) continue;
                    double h = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
                    var c = FromHsv(h, dist / r, 1);
                    double edge = Math.Clamp(r - dist, 0, 1); // soft edge
                    px[i] = (byte)(c.B * edge); px[i + 1] = (byte)(c.G * edge); px[i + 2] = (byte)(c.R * edge); px[i + 3] = (byte)(255 * edge);
                }
            bmp.WritePixels(new Int32Rect(0, 0, size, size), px, size * 4, 0);
            bmp.Freeze();
            _wheel = bmp;
            return bmp;
        }

        /// <summary>Opens the picker under an element (e.g. a color swatch).</summary>
        public static void Open(FrameworkElement anchor, string current, Action<string> changed)
        {
            var picker = new ColorPicker(current, changed);
            var tl = anchor.PointToScreen(new Point(0, 0));
            var br = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
            picker.ShowNear(new RECT((int)tl.X, (int)tl.Y, (int)br.X, (int)br.Y), "Top");
        }
    }
}
