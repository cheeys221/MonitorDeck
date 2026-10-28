using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Native;
using MonitorDeck.UI;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Snap layouts: while a window is being dragged, show zones on the monitor under the mouse;
    /// drop the window on a zone to fit it there.
    /// </summary>
    public sealed class ZoneManager
    {
        readonly DispatcherTimer _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        ZoneSettings _s;
        IntPtr _dragging;
        RECT _startFrame;
        bool _armed;
        ZoneOverlay _overlay;
        MonitorInfo _overlayMonitor;

        /// <summary>True while a zone drop just happened (so edge snapping stays out of the way).</summary>
        public bool Handled { get; private set; }

        public ZoneManager()
        {
            _poll.Tick += (s, e) => Track();
        }

        public void Configure(ZoneSettings s)
        {
            _s = s;
            if (!s.Enabled) Stop();
        }

        public void OnMoveSizeStart(IntPtr h)
        {
            Handled = false;
            if (_s?.Enabled != true || !WindowUtil.IsAppWindow(h)) return;
            _dragging = h;
            _startFrame = WindowUtil.GetFrame(h);
            _armed = false;
            _poll.Start();
        }

        /// <summary>Returns true when the window was dropped into a zone.</summary>
        public bool OnMoveSizeEnd(IntPtr h)
        {
            if (h != _dragging) return false;
            var zone = _overlay?.HoveredZone;
            Stop();
            if (zone is not RECT target) return false;
            Handled = true;
            // Let Windows finish its own snap (it may maximize at the top edge), then place the window.
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (Win32.IsZoomed(h) || Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
                WindowUtil.SetFrame(h, target);
            };
            t.Start();
            return true;
        }

        void Track()
        {
            if (_dragging == IntPtr.Zero) return;
            // Only moves (not resizes) show zones.
            var frame = WindowUtil.GetFrame(_dragging);
            bool moving = Math.Abs(frame.Width - _startFrame.Width) < 4 && Math.Abs(frame.Height - _startFrame.Height) < 4
                          || Win32.IsZoomed(_dragging);
            if (!moving) { HideOverlay(); return; }

            Win32.GetCursorPos(out var p);
            var mon = Monitors.FromPoint(p.X, p.Y);
            bool ctrl = (Win32.GetAsyncKeyState(0x11) & 0x8000) != 0;
            switch (_s.Trigger)
            {
                case ZoneSettings.TriggerCtrl: _armed = ctrl; break;
                case ZoneSettings.TriggerAlways: _armed = true; break;
                default:
                    // Near the top edge turns zones on; they stay on while the mouse is over them.
                    if (p.Y <= mon.Bounds.Top + 24) _armed = true;
                    else if (_armed && _overlay?.ZoneAt(p) == null && p.Y > mon.Bounds.Top + mon.Bounds.Height / 2) _armed = false;
                    break;
            }
            if (!_armed) { HideOverlay(); return; }

            if (_overlay == null || _overlayMonitor?.Handle != mon.Handle)
            {
                HideOverlay();
                _overlayMonitor = mon;
                _overlay = new ZoneOverlay(mon, Zones(mon));
                _overlay.PlaceAt(mon.WorkArea);
            }
            _overlay.Hover(p);
        }

        public List<RECT> Zones(MonitorInfo m)
        {
            string layout = _s.MonitorLayouts.TryGetValue(m.DeviceName ?? "", out var l) && !string.IsNullOrEmpty(l) ? l : _s.Layout;
            return ZoneLayouts.Build(layout, m.WorkArea, Math.Clamp(_s.Gap, 0, 40), Math.Clamp(_s.GridColumns, 1, 8), Math.Clamp(_s.GridRows, 1, 6));
        }

        void HideOverlay()
        {
            _overlay?.Close();
            _overlay = null;
            _overlayMonitor = null;
        }

        void Stop()
        {
            _poll.Stop();
            _dragging = IntPtr.Zero;
            HideOverlay();
        }
    }

    public static class ZoneLayouts
    {
        /// <summary>Zone rectangles (pixels) for a layout inside a work area.</summary>
        public static List<RECT> Build(string layout, RECT work, int gap, int cols, int rows)
        {
            bool portrait = work.Height > work.Width;
            var list = new List<RECT>();
            void Split(params double[] parts)
            {
                double total = parts.Sum(), at = 0;
                foreach (var part in parts)
                {
                    double a = at / total, b = (at + part) / total;
                    at += part;
                    list.Add(portrait ? Cell(work, 0, a, 1, b, gap) : Cell(work, a, 0, b, 1, gap));
                }
            }
            switch (layout)
            {
                case "Thirds": Split(1, 1, 1); break;
                case "Quarters": cols = 2; rows = 2; goto case "Grid";
                case "Two thirds + one third": Split(2, 1); break;
                case "One third + two thirds": Split(1, 2); break;
                case "Center focus": Split(1, 2, 1); break;
                case "Grid":
                    for (int r = 0; r < rows; r++)
                        for (int c = 0; c < cols; c++)
                            list.Add(Cell(work, (double)c / cols, (double)r / rows, (double)(c + 1) / cols, (double)(r + 1) / rows, gap));
                    break;
                default: Split(1, 1); break;
            }
            return list;
        }

        static RECT Cell(RECT w, double x1, double y1, double x2, double y2, int gap)
        {
            int half = gap / 2;
            int l = w.Left + (int)Math.Round(w.Width * x1) + (x1 <= 0 ? gap : half);
            int t = w.Top + (int)Math.Round(w.Height * y1) + (y1 <= 0 ? gap : half);
            int r = w.Left + (int)Math.Round(w.Width * x2) - (x2 >= 1 ? gap : half);
            int b = w.Top + (int)Math.Round(w.Height * y2) - (y2 >= 1 ? gap : half);
            return new RECT(l, t, r, b);
        }
    }

    /// <summary>The see-through layer that draws the zones. Clicks pass straight through it.</summary>
    sealed class ZoneOverlay : PixelWindow
    {
        readonly List<RECT> _zones;
        readonly List<Border> _tiles = new List<Border>();
        readonly MonitorInfo _monitor;
        public RECT? HoveredZone { get; private set; }

        public ZoneOverlay(MonitorInfo m, List<RECT> zones)
        {
            _monitor = m;
            _zones = zones;
            AllowsTransparency = true;
            Topmost = true;
            Background = Brushes.Transparent;
            var canvas = new Canvas();
            double scale = Win32.ScaleForMonitor(m.Handle);
            int i = 1;
            foreach (var z in zones)
            {
                var label = new TextBlock
                {
                    Text = (i++).ToString(),
                    FontSize = 28,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var tile = new Border
                {
                    Width = z.Width / scale,
                    Height = z.Height / scale,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(0x30, 0x20, 0x24, 0x30)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(2),
                    Child = label,
                };
                Canvas.SetLeft(tile, (z.Left - m.WorkArea.Left) / scale);
                Canvas.SetTop(tile, (z.Top - m.WorkArea.Top) / scale);
                canvas.Children.Add(tile);
                _tiles.Add(tile);
            }
            Content = canvas;
            CreateHandle(0x20 /* WS_EX_TRANSPARENT */);
        }

        public RECT? ZoneAt(POINT p)
        {
            foreach (var z in _zones) if (z.Contains(p.X, p.Y)) return z;
            return null;
        }

        public void Hover(POINT p)
        {
            HoveredZone = ZoneAt(p);
            for (int i = 0; i < _zones.Count; i++)
            {
                bool on = HoveredZone is RECT h && h.SameAs(_zones[i]);
                _tiles[i].Background = new SolidColorBrush(on ? Color.FromArgb(0x70, 0x4C, 0x9E, 0xFF) : Color.FromArgb(0x30, 0x20, 0x24, 0x30));
                _tiles[i].BorderBrush = new SolidColorBrush(on ? Color.FromRgb(0x6B, 0xB0, 0xFF) : Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF));
            }
        }
    }
}
