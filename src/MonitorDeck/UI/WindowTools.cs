using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    // ======================= Picture-in-picture =======================

    /// <summary>
    /// A live mini view of another window, always on top. Drag to move, drag an edge to resize, scroll to change
    /// see-through, double-click to jump to the real window, right-click for options.
    /// </summary>
    public sealed class PipWindow : Window
    {
        static readonly List<PipWindow> Open = new List<PipWindow>();
        readonly IntPtr _source;
        readonly DispatcherTimer _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        IntPtr _hwnd, _thumb;
        byte _opacity;

        public static void Toggle(IntPtr source, int opacityPercent)
        {
            source = WindowUtil.ResolveTarget(source);
            if (source == IntPtr.Zero || WindowUtil.IsOwn(source)) return;
            var existing = Open.FirstOrDefault(p => p._source == source);
            if (existing != null) { existing.Close(); return; }
            new PipWindow(source, opacityPercent).Show();
        }

        PipWindow(IntPtr source, int opacityPercent)
        {
            _source = source;
            _opacity = (byte)Math.Round(Math.Clamp(opacityPercent, 30, 100) * 2.55);
            Title = "MonitorDeck picture-in-picture";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x16));
            MinWidth = 120;
            MinHeight = 70;
            WindowStartupLocation = WindowStartupLocation.Manual;

            // Start in the corner of the source's monitor at a quarter of the screen's width, keeping the window's shape.
            var mon = Monitors.FromWindow(source);
            var frame = WindowUtil.GetFrame(source);
            double scale = Win32.ScaleForMonitor(mon.Handle);
            double w = mon.WorkArea.Width / 4.0 / scale, h = w * Math.Max(0.2, (double)frame.Height / Math.Max(1, frame.Width));
            Width = w; Height = h;
            Left = (mon.WorkArea.Right - 24) / scale - w;
            Top = (mon.WorkArea.Bottom - 24) / scale - h;

            Content = new Grid { Background = Brushes.Transparent, ToolTip = WindowUtil.GetTitle(source) };
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Win32.SetExStyle(_hwnd, Win32.GetExStyle(_hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE);
                Theme.SetCorners(_hwnd, 2);
                HwndSource.FromHwnd(_hwnd).AddHook(Hook);
                if (Win32.DwmRegisterThumbnail(_hwnd, _source, out _thumb) == 0) UpdateThumb();
            };
            SizeChanged += (s, e) => UpdateThumb();
            MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { WindowUtil.Activate(_source); return; }
                try { DragMove(); } catch { }
            };
            MouseWheel += (s, e) => { _opacity = (byte)Math.Clamp(_opacity + (e.Delta > 0 ? 20 : -20), 60, 255); UpdateThumb(); };
            MouseRightButtonUp += (s, e) =>
            {
                var menu = Menus.New(Menus.Header(null, "Picture-in-picture", WindowUtil.GetTitle(_source)));
                menu.Items.Add(Menus.Item("Go to window", Menus.NewWindow, () => WindowUtil.Activate(_source), "Double-click"));
                menu.Items.Add(Menus.Item("More see-through", "", () => { _opacity = (byte)Math.Max(60, _opacity - 40); UpdateThumb(); }, "Scroll"));
                menu.Items.Add(Menus.Item("Less see-through", "", () => { _opacity = (byte)Math.Min(255, _opacity + 40); UpdateThumb(); }));
                menu.Items.Add(Menus.Line());
                menu.Items.Add(Menus.Danger("Close picture-in-picture", Menus.Close, Close));
                menu.IsOpen = true;
            };
            _watch.Tick += (s, e) => { if (!Win32.IsWindow(_source)) Close(); else UpdateThumb(); };
            _watch.Start();
            Open.Add(this);
        }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            // Resize from the edges (the window has no visible frame).
            if (msg == 0x84 /* WM_NCHITTEST */)
            {
                long lp = l.ToInt64();
                int x = (short)(lp & 0xFFFF), y = (short)((lp >> 16) & 0xFFFF);
                Win32.GetWindowRect(_hwnd, out var r);
                int b = 8;
                bool left = x < r.Left + b, right = x >= r.Right - b, top = y < r.Top + b, bottom = y >= r.Bottom - b;
                int hit = top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 : left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 0;
                if (hit != 0) { handled = true; return new IntPtr(hit); }
            }
            return IntPtr.Zero;
        }

        void UpdateThumb()
        {
            if (_thumb == IntPtr.Zero) return;
            Win32.GetClientRect(_hwnd, out var c);
            Win32.DwmQueryThumbnailSourceSize(_thumb, out var size);
            var box = new RECT(0, 0, c.Width, c.Height);
            if (size.x > 0 && size.y > 0)
            {
                double k = Math.Min((double)c.Width / size.x, (double)c.Height / size.y);
                int w = (int)(size.x * k), h = (int)(size.y * k);
                box = RECT.FromXYWH((c.Width - w) / 2, (c.Height - h) / 2, w, h);
            }
            var props = new DWM_THUMBNAIL_PROPERTIES { dwFlags = 0x1 | 0x4 | 0x8 | 0x10, rcDestination = box, opacity = _opacity, fVisible = true, fSourceClientAreaOnly = false };
            Win32.DwmUpdateThumbnailProperties(_thumb, ref props);
        }

        protected override void OnClosed(EventArgs e)
        {
            _watch.Stop();
            if (_thumb != IntPtr.Zero) Win32.DwmUnregisterThumbnail(_thumb);
            Open.Remove(this);
            base.OnClosed(e);
        }
    }

    // ======================= Per-app window rules =======================

    /// <summary>Applies each app's rule (always on top, see-through, no title bar) when its windows open.</summary>
    public sealed class WindowRulesManager
    {
        WindowLookSettings _s;
        readonly HashSet<IntPtr> _done = new HashSet<IntPtr>();

        public void Configure(WindowLookSettings s)
        {
            _s = s;
            _done.Clear();
            if (s.RulesEnabled) foreach (var h in WindowUtil.GetAppWindows(false)) Apply(h);
        }

        public void OnShown(IntPtr h)
        {
            if (_s?.RulesEnabled != true) return;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            t.Tick += (o, e) => { t.Stop(); Apply(h); };
            t.Start();
        }

        public void OnDestroyed(IntPtr h) => _done.Remove(h);

        void Apply(IntPtr h)
        {
            if (_done.Contains(h) || !WindowUtil.IsAppWindow(h) || WindowUtil.IsOwn(h)) return;
            var proc = WindowUtil.GetProcessName(h);
            var rule = _s.Rules.FirstOrDefault(r => r.Enabled && string.Equals(r.Process?.Trim().Replace(".exe", ""), proc, StringComparison.OrdinalIgnoreCase));
            if (rule == null) return;
            _done.Add(h);
            if (rule.AlwaysOnTop) Win32.SetWindowPos(h, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            if (rule.Opacity > 0 && rule.Opacity < 100)
            {
                Win32.SetExStyle(h, Win32.GetExStyle(h) | Win32.WS_EX_LAYERED);
                Win32.SetLayeredWindowAttributes(h, 0, (byte)Math.Round(Math.Clamp(rule.Opacity, 20, 100) * 2.55), Win32.LWA_ALPHA);
            }
            if (rule.HideTitleBar)
            {
                long style = Win32.GetStyle(h);
                Win32.SetWindowLongPtr(h, Win32.GWL_STYLE, new IntPtr(style & ~Win32.WS_CAPTION));
                Win32.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);
            }
        }
    }

    // ======================= Active window border =======================

    /// <summary>A colored outline around the window you're using. Clicks pass through it.</summary>
    public sealed class ActiveBorder
    {
        sealed class Outline : PixelWindow
        {
            public readonly Border Ring = new Border { CornerRadius = new CornerRadius(9) };
            public Outline()
            {
                AllowsTransparency = true;
                Topmost = true;
                Background = Brushes.Transparent;
                Content = Ring;
                CreateHandle(0x20 /* click-through */);
            }
        }

        Outline _w;
        WindowLookSettings _s;
        IntPtr _target;

        public bool NeedsLocationTracking => _s?.ActiveBorder == true;

        public void Configure(WindowLookSettings s)
        {
            _s = s;
            if (!s.ActiveBorder) { _w?.Close(); _w = null; return; }
            _w ??= new Outline();
            Color c;
            try { c = (Color)ColorConverter.ConvertFromString(s.BorderColor); } catch { c = Color.FromRgb(0x4C, 0x9E, 0xFF); }
            _w.Ring.BorderBrush = new SolidColorBrush(c);
            _w.Ring.BorderThickness = new Thickness(Math.Clamp(s.BorderThickness, 1, 12));
            OnForeground(Win32.GetForegroundWindow());
        }

        public void OnForeground(IntPtr h)
        {
            if (_w == null) return;
            _target = h;
            Update();
        }

        public void OnLocationChanged(IntPtr h) { if (_w != null && h == _target) Update(); }

        void Update()
        {
            var h = _target;
            bool show = h != IntPtr.Zero && WindowUtil.IsAppWindow(h) && !WindowUtil.IsOwn(h) && !Win32.IsIconic(h)
                        && !WindowUtil.IsFullscreen(h, Monitors.FromWindow(h));
            if (!show) { if (_w.IsVisible) _w.Hide(); return; }
            var f = WindowUtil.GetFrame(h);
            int t = (int)Math.Round(Math.Clamp(_s.BorderThickness, 1, 12) * Win32.ScaleForMonitor(Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST)));
            _w.Ring.CornerRadius = new CornerRadius(Win32.IsZoomed(h) ? 0 : 9);
            _w.PlaceAt(new RECT(f.Left - t, f.Top - t, f.Right + t, f.Bottom + t));
        }

        public void Dispose() { _w?.Close(); _w = null; }
    }

    // ======================= Window tabs =======================

    /// <summary>
    /// Groups windows under a shared tab strip: they share one spot on screen and you switch between them
    /// with the tabs. ("Tab with previous window" groups the active window with the one before it.)
    /// </summary>
    public sealed class TabGroups
    {
        sealed class Group
        {
            public readonly List<IntPtr> Members = new List<IntPtr>();
            public IntPtr Active;
            public TabStrip Strip;
        }

        sealed class TabStrip : PixelWindow
        {
            public readonly StackPanel Tabs = new StackPanel { Orientation = Orientation.Horizontal };
            public TabStrip()
            {
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                Content = Tabs;
                CreateHandle(0);
            }
        }

        readonly List<Group> _groups = new List<Group>();
        IntPtr _previous, _current;

        public bool Any => _groups.Count > 0;

        public void OnForeground(IntPtr h)
        {
            if (!WindowUtil.IsAppWindow(h) || WindowUtil.IsOwn(h)) return;
            if (h != _current) { _previous = _current; _current = h; }
            var g = _groups.FirstOrDefault(x => x.Members.Contains(h));
            if (g != null && g.Active != h) Switch(g, h);
        }

        /// <summary>Puts the active window in a tab group with the window used before it.</summary>
        public void TabWithPrevious(IntPtr h)
        {
            h = WindowUtil.ResolveTarget(h);
            var other = _previous;
            if (h == IntPtr.Zero || other == IntPtr.Zero || other == h || !Win32.IsWindow(other)) { Toast.Show("", "Use another window first, then come back"); return; }
            var g = _groups.FirstOrDefault(x => x.Members.Contains(other)) ?? _groups.FirstOrDefault(x => x.Members.Contains(h));
            if (g == null) { g = new Group(); _groups.Add(g); g.Strip = new TabStrip(); }
            foreach (var w in new[] { other, h }) if (!g.Members.Contains(w)) g.Members.Add(w);
            Switch(g, h);
        }

        public void Ungroup(IntPtr h)
        {
            var g = _groups.FirstOrDefault(x => x.Members.Contains(h));
            if (g == null) return;
            Remove(g, h);
        }

        public void OnDestroyed(IntPtr h)
        {
            var g = _groups.FirstOrDefault(x => x.Members.Contains(h));
            if (g != null) Remove(g, h);
        }

        public void OnLocationChanged(IntPtr h)
        {
            var g = _groups.FirstOrDefault(x => x.Active == h);
            if (g != null) PlaceStrip(g);
        }

        void Remove(Group g, IntPtr h)
        {
            g.Members.Remove(h);
            if (Win32.IsWindow(h) && Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_SHOWNOACTIVATE);
            if (g.Members.Count < 2)
            {
                foreach (var m in g.Members) if (Win32.IsIconic(m)) Win32.ShowWindow(m, Win32.SW_SHOWNOACTIVATE);
                g.Strip.Close();
                _groups.Remove(g);
                return;
            }
            if (g.Active == h) Switch(g, g.Members[0]);
            else Render(g);
        }

        void Switch(Group g, IntPtr to)
        {
            var from = g.Active;
            if (from != IntPtr.Zero && from != to && Win32.IsWindow(from))
            {
                // The new tab takes the old one's place and size; the old one tucks away.
                var frame = WindowUtil.GetFrame(from);
                bool max = Win32.IsZoomed(from);
                if (Win32.IsIconic(to)) Win32.ShowWindow(to, Win32.SW_RESTORE);
                if (max) Win32.ShowWindow(to, Win32.SW_MAXIMIZE); else WindowUtil.SetFrame(to, frame);
                Win32.ShowWindow(from, Win32.SW_SHOWMINNOACTIVE);
            }
            g.Active = to;
            WindowUtil.Activate(to);
            Render(g);
        }

        void Render(Group g)
        {
            g.Strip.Tabs.Children.Clear();
            foreach (var m in g.Members.ToList())
            {
                var member = m;
                bool active = m == g.Active;
                var title = new TextBlock { Text = WindowUtil.GetTitle(m), MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xC8, 0xCC, 0xD6)), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                var tab = new Border
                {
                    Child = title,
                    Padding = new Thickness(12, 5, 12, 5),
                    Margin = new Thickness(0, 0, 3, 0),
                    CornerRadius = new CornerRadius(8, 8, 0, 0),
                    Background = new SolidColorBrush(active ? Color.FromRgb(0x2F, 0x6F, 0xDB) : Color.FromArgb(0xE0, 0x24, 0x27, 0x31)),
                    Cursor = Cursors.Hand,
                    ToolTip = "Click to switch · right-click to take it out of the group",
                };
                tab.MouseLeftButtonUp += (s, e) => Switch(g, member);
                tab.MouseRightButtonUp += (s, e) => Remove(g, member);
                g.Strip.Tabs.Children.Add(tab);
            }
            PlaceStrip(g);
        }

        void PlaceStrip(Group g)
        {
            if (!Win32.IsWindow(g.Active) || Win32.IsIconic(g.Active)) { g.Strip.Hide(); return; }
            var f = WindowUtil.GetFrame(g.Active);
            var mon = Monitors.FromWindow(g.Active);
            double scale = Win32.ScaleForMonitor(mon.Handle);
            g.Strip.Tabs.UpdateLayout();
            g.Strip.Tabs.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            int w = (int)Math.Ceiling(g.Strip.Tabs.DesiredSize.Width * scale), h = (int)Math.Ceiling(g.Strip.Tabs.DesiredSize.Height * scale);
            // Above the window if there's room, otherwise just inside its top edge (to the right of the window icon).
            int y = f.Top - h >= mon.WorkArea.Top ? f.Top - h : f.Top;
            int x = f.Top - h >= mon.WorkArea.Top ? f.Left + (int)(12 * scale) : f.Left + (int)(160 * scale);
            // Keep the strip just above its window in the stacking order.
            Win32.SetWindowLongPtr(g.Strip.Hwnd, -8 /* owner */, g.Active);
            g.Strip.PlaceAt(new RECT(x, y, x + w, y + h));
        }

        public void Dispose()
        {
            foreach (var g in _groups.ToList())
            {
                foreach (var m in g.Members) if (Win32.IsWindow(m) && Win32.IsIconic(m)) Win32.ShowWindow(m, Win32.SW_SHOWNOACTIVATE);
                g.Strip.Close();
            }
            _groups.Clear();
        }
    }
}
