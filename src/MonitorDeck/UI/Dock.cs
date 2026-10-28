using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// A dock of app icons at an edge of the main screen. Icons grow as the mouse passes over them; a dot shows
    /// apps that are open. Drop apps or files on it to add them. It can tuck away until you touch the edge.
    /// </summary>
    public sealed class DockBar : PixelWindow
    {
        readonly Engine _e;
        readonly DockSettings _s;
        readonly MonitorInfo _m;
        readonly StackPanel _row = new StackPanel();
        readonly Border _plate = new Border();
        readonly List<(FrameworkElement Tile, ScaleTransform Scale, string Target, FrameworkElement Dot)> _icons = new List<(FrameworkElement, ScaleTransform, string, FrameworkElement)>();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        bool _hidden;
        int _away;

        bool Vertical => _s.Edge == "Left" || _s.Edge == "Right";
        double Size => Math.Clamp(_s.IconSize, 24, 96);

        public DockBar(Engine e, DockSettings s)
        {
            _e = e;
            _s = s;
            _m = Monitors.GetAll().FirstOrDefault(x => x.IsPrimary) ?? Monitors.FromCursor();
            AllowsTransparency = true;
            Topmost = true;
            Background = Brushes.Transparent;
            AllowDrop = true;
            Title = "MonitorDeck dock";

            _row.Orientation = Vertical ? Orientation.Vertical : Orientation.Horizontal;
            _plate.Child = _row;
            _plate.CornerRadius = new CornerRadius(18);
            _plate.Padding = new Thickness(10);
            _plate.Background = new LinearGradientBrush(Color.FromArgb(0xB8, 0x2A, 0x2E, 0x3A), Color.FromArgb(0xB8, 0x1C, 0x1F, 0x28), 90);
            _plate.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
            _plate.BorderThickness = new Thickness(1);
            _plate.HorizontalAlignment = _s.Edge == "Left" ? HorizontalAlignment.Left : _s.Edge == "Right" ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            _plate.VerticalAlignment = _s.Edge == "Top" ? VerticalAlignment.Top : _s.Edge == "Bottom" ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            _plate.Margin = new Thickness(8);
            Content = new Grid { Children = { _plate } };
            CreateHandle(0);

            MouseMove += (s2, ev) => Magnify(ev.GetPosition(_row));
            MouseLeave += (s2, ev) => Magnify(null);
            Drop += (s2, ev) =>
            {
                if (ev.Data.GetData(DataFormats.FileDrop) is string[] files)
                    foreach (var f in files) if (!_s.Items.Contains(f)) _s.Items.Add(f);
                _e.Save();
                Fill();
            };
            _timer.Tick += (s2, ev) => Watch();
            Fill();
        }

        public void ShowDock()
        {
            Place(false);
            _timer.Start();
        }

        void Fill()
        {
            _row.Children.Clear();
            _icons.Clear();
            foreach (var target in _s.Items.ToList())
            {
                var t = target;
                var img = new Image { Source = Shell.Icon(t, 64) ?? TaskbarWindow.FileIcon(t), Width = Size, Height = Size };
                var dot = new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Brushes.White, Opacity = 0.85, Visibility = Visibility.Hidden, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
                var stack = new StackPanel();
                stack.Children.Add(img);
                stack.Children.Add(dot);
                var st = new ScaleTransform(1, 1);
                var tile = new Border { Child = stack, Margin = new Thickness(5, 2, 5, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = Shell.DisplayName(t), RenderTransform = st };
                tile.RenderTransformOrigin = _s.Edge switch { "Top" => new Point(0.5, 0), "Left" => new Point(0, 0.5), "Right" => new Point(1, 0.5), _ => new Point(0.5, 1) };
                tile.MouseLeftButtonUp += (s2, ev) => Open(t);
                tile.MouseRightButtonUp += (s2, ev) =>
                {
                    var menu = Menus.New(Menus.Header(Shell.Icon(t, 32), Shell.DisplayName(t), "Dock"));
                    menu.Items.Add(Menus.Item("Open", Menus.NewWindow, () => Shell.Open(t)));
                    menu.Items.Add(Menus.Item("Dock settings", Menus.Settings, () => _e.ShowSettings("PageTools")));
                    menu.Items.Add(Menus.Danger("Remove from dock", Menus.Unpin, () => { _s.Items.Remove(t); _e.Save(); Fill(); }));
                    menu.IsOpen = true;
                    ev.Handled = true;
                };
                _row.Children.Add(tile);
                _icons.Add((tile, st, t, dot));
            }
            if (_s.Items.Count == 0)
                _row.Children.Add(new TextBlock { Text = "Drop apps here", Foreground = Brushes.White, Opacity = 0.7, Margin = new Thickness(12, 10, 12, 10), FontSize = 13 });
            UpdateRunning();
            if (IsVisible) Place(_hidden);
        }

        void Open(string target)
        {
            // Switch to the app if it's already open, otherwise start it.
            var running = WindowUtil.GetAppWindows(false).FirstOrDefault(h => Same(WindowUtil.GetProcessPath(h), target));
            if (running != IntPtr.Zero) { if (Win32.IsIconic(running)) Win32.ShowWindow(running, Win32.SW_RESTORE); WindowUtil.Activate(running); }
            else Shell.Open(target);
            Bounce(target);
        }

        static bool Same(string exe, string target) =>
            !string.IsNullOrEmpty(exe) && (string.Equals(exe, target, StringComparison.OrdinalIgnoreCase)
            || (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && string.Equals(exe, Shell.ResolveLink(target), StringComparison.OrdinalIgnoreCase)));

        void Bounce(string target)
        {
            var icon = _icons.FirstOrDefault(i => i.Target == target);
            if (icon.Tile == null || !_e.Settings.Taskbar.Animations) return;
            var tt = new TranslateTransform();
            ((StackPanel)((Border)icon.Tile).Child).RenderTransform = tt;
            double d = _s.Edge == "Top" ? 12 : _s.Edge == "Left" ? 12 : _s.Edge == "Right" ? -12 : -12;
            var a = new DoubleAnimation(0, d, TimeSpan.FromMilliseconds(180)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2), EasingFunction = new SineEase() };
            tt.BeginAnimation(Vertical ? TranslateTransform.XProperty : TranslateTransform.YProperty, a);
        }

        void UpdateRunning()
        {
            if (!_s.ShowRunning) return;
            var paths = WindowUtil.GetAppWindows(false).Select(WindowUtil.GetProcessPath).Where(p => !string.IsNullOrEmpty(p)).ToList();
            foreach (var i in _icons) i.Dot.Visibility = paths.Any(p => Same(p, i.Target)) ? Visibility.Visible : Visibility.Hidden;
        }

        /// <summary>Icons near the mouse grow, like a wave.</summary>
        void Magnify(Point? mouse)
        {
            foreach (var (tile, st, _, _) in _icons)
            {
                double target = 1;
                if (_s.Magnify && mouse is Point m)
                {
                    var c = tile.TranslatePoint(new Point(tile.ActualWidth / 2, tile.ActualHeight / 2), _row);
                    double d = Vertical ? Math.Abs(m.Y - c.Y) : Math.Abs(m.X - c.X);
                    target = 1 + 0.6 * Math.Max(0, 1 - d / (Size * 2.2));
                }
                var a = new DoubleAnimation(target, TimeSpan.FromMilliseconds(90));
                st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
        }

        void Place(bool hidden)
        {
            _hidden = hidden;
            double scale = Win32.ScaleForMonitor(_m.Handle);
            var b = _m.Bounds;
            _row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // Room for the magnified icons on the inner side.
            double grow = _s.Magnify ? Size * 0.7 : 0;
            int along = (int)Math.Ceiling((Vertical ? _row.DesiredSize.Height : _row.DesiredSize.Width) * scale + 40 * scale + (_s.Magnify ? Size * scale : 0));
            int across = (int)Math.Ceiling(((Vertical ? _row.DesiredSize.Width : _row.DesiredSize.Height) + 36 + grow) * scale);
            if (hidden) across = 3;
            RECT r = _s.Edge switch
            {
                "Top" => RECT.FromXYWH(b.Left + (b.Width - along) / 2, b.Top, along, across),
                "Left" => RECT.FromXYWH(b.Left, b.Top + (b.Height - along) / 2, across, along),
                "Right" => RECT.FromXYWH(b.Right - across, b.Top + (b.Height - along) / 2, across, along),
                _ => RECT.FromXYWH(b.Left + (b.Width - along) / 2, b.Bottom - across, along, across),
            };
            _plate.Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
            PlaceAt(r);
        }

        void Watch()
        {
            if (++_away % 10 == 0) UpdateRunning();
            if (!_s.AutoHide) return;
            Win32.GetCursorPos(out var p);
            Win32.GetWindowRect(Hwnd, out var r);
            bool inside = r.Contains(p.X, p.Y);
            if (_hidden && inside) { Place(false); return; }
            if (!_hidden && !inside) { if (++_awayTicks >= 8) { _awayTicks = 0; Place(true); } }
            else _awayTicks = 0;
        }

        int _awayTicks;

        protected override void OnClosed(EventArgs e)
        {
            _timer.Stop();
            base.OnClosed(e);
        }
    }
}
