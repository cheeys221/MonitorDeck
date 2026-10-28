using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using MonitorDeck.Native;
using MonitorDeck.UI;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Dims parts of the screen so the work you're focused on stands out. Three modes: monitors you're not
    /// using, everything except the active window, or every monitor except the main one.
    /// </summary>
    public sealed class MonitorFader
    {
        readonly List<(MonitorInfo Monitor, FadeWindow Window)> _windows = new List<(MonitorInfo, FadeWindow)>();
        FadeSettings _settings;
        bool _on;
        IntPtr _activeWindow;

        public bool IsOn => _on;
        public bool NeedsLocationTracking => _on && _settings?.Mode == FadeSettings.ModeExceptWindow;

        public void Configure(FadeSettings s)
        {
            _settings = s;
            _on = s.Enabled;
            Rebuild();
        }

        public void Toggle()
        {
            _on = !_on;
            Rebuild();
            App.CurrentEngine?.UpdateLocationTracking();
        }

        public void Rebuild()
        {
            foreach (var (_, w) in _windows) w.Close();
            _windows.Clear();
            if (!_on || _settings == null) return;

            Color color;
            try { color = (Color)ColorConverter.ConvertFromString(_settings.Color); } catch { color = Colors.Black; }
            foreach (var m in Monitors.GetAll())
            {
                var w = new FadeWindow(color);
                w.PlaceAt(m.Bounds);
                _windows.Add((m, w));
            }
            Update(Win32.GetForegroundWindow());
        }

        public void OnForeground(IntPtr h)
        {
            if (_on) Update(h);
        }

        public void OnLocationChanged(IntPtr h)
        {
            if (NeedsLocationTracking && h == _activeWindow) Update(h);
        }

        void Update(IntPtr h)
        {
            bool usable = h != IntPtr.Zero && !WindowUtil.IsShell(h) && !WindowUtil.IsOwn(h);
            IntPtr activeMonitor;
            if (usable) activeMonitor = Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST);
            else
            {
                Win32.GetCursorPos(out var p);
                activeMonitor = Win32.MonitorFromPoint(p, Win32.MONITOR_DEFAULTTONEAREST);
            }
            _activeWindow = usable ? WindowUtil.ResolveTarget(h) : IntPtr.Zero;

            // Monitors showing a full-screen app (game, video) are left alone.
            var fullscreenMonitors = new HashSet<IntPtr>();
            if (_settings.SkipFullscreen)
                foreach (var w in WindowUtil.GetAppWindows(false))
                {
                    var m = Monitors.FromWindow(w, _windows.Select(x => x.Monitor).ToList());
                    if (m != null && WindowUtil.IsFullscreen(w, m)) fullscreenMonitors.Add(m.Handle);
                }

            double level = Math.Clamp(_settings.Level, 0, 95) / 100.0;
            RECT? hole = null;
            if (_settings.Mode == FadeSettings.ModeExceptWindow && _activeWindow != IntPtr.Zero && !Win32.IsIconic(_activeWindow))
                hole = WindowUtil.GetFrame(_activeWindow);

            foreach (var (m, w) in _windows)
            {
                double target = _settings.Mode switch
                {
                    FadeSettings.ModeNonPrimary => m.IsPrimary ? 0 : level,
                    FadeSettings.ModeExceptWindow => level,
                    _ => m.Handle == activeMonitor ? 0 : level,
                };
                if (fullscreenMonitors.Contains(m.Handle)) target = 0;
                w.SetHole(hole, m.Bounds);
                w.FadeTo(target);
            }
        }
    }

    public sealed class FadeWindow : PixelWindow
    {
        readonly Path _shape = new Path();
        readonly Color _color;

        public FadeWindow(Color color)
        {
            _color = color;
            Title = "MonitorDeck fade";
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Opacity = 0;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            _shape.Fill = new SolidColorBrush(color);
            Content = _shape;
            CreateHandle(Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED); // clicks pass straight through
            SizeChanged += (s, e) => { if (_lastHole == null) SetHole(null, default); };
        }

        RECT? _lastHole;

        /// <summary>Cuts a see-through hole (in screen pixels) where the active window is.</summary>
        public void SetHole(RECT? hole, RECT monitor)
        {
            _lastHole = hole;
            var full = new RectangleGeometry(new Rect(0, 0, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)));
            if (hole is not RECT h || h.Right <= monitor.Left || h.Left >= monitor.Right || h.Bottom <= monitor.Top || h.Top >= monitor.Bottom)
            {
                _shape.Data = full;
                return;
            }
            double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var cut = new RectangleGeometry(new Rect((h.Left - monitor.Left) / s, (h.Top - monitor.Top) / s, h.Width / s, h.Height / s), 8 / s, 8 / s);
            _shape.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, cut);
        }

        public void FadeTo(double opacity) =>
            BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(220)));
    }
}
