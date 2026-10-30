using System.Collections.Generic;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI.Widgets
{
    /// <summary>
    /// The window that hosts one desktop widget. "On the desktop" widgets are owned by the desktop window,
    /// which keeps them just above the wallpaper and visible after Show desktop (Win+D).
    /// </summary>
    public sealed class WidgetWindow : Window
    {
        const int GWLP_HWNDPARENT = -8, WM_WINDOWPOSCHANGING = 0x46, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        const uint SWP_NOZORDER = 0x4;
        static readonly IntPtr HWND_BOTTOM = new IntPtr(1);

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);

        readonly WidgetManager _manager;
        readonly Grid _outer = new Grid();
        readonly Border _card = new Border();
        readonly Border _shadow = new Border();
        WidgetView _view;
        IntPtr _hwnd;
        Point? _pressAt;

        public WidgetConfig Config { get; }
        public IntPtr Hwnd => _hwnd;
        bool OnDesktop => Config.Layer != "Always on top";

        /// <summary>
        /// Frosted-glass widgets are ordinary windows with Windows' acrylic blur behind them and Windows'
        /// own rounded corners and shadow. Other widgets are per-pixel transparent windows that draw
        /// their own rounded card and shadow. A window can't switch between the two after it's created.
        /// </summary>
        public bool Glass { get; }
        public static bool WantsGlass(WidgetConfig c) => c.Blur && c.Opacity > 0 && Theme.TransparencyEnabled && !IsWebType(c);

        /// <summary>
        /// A web page widget hosts a real browser window, which can't draw inside a see-through window,
        /// so it gets an ordinary solid window with Windows' own rounded corners and shadow.
        /// </summary>
        public bool IsWeb { get; }
        public static bool IsWebType(WidgetConfig c) => c.Type == WidgetConfig.Web;

        public WidgetWindow(WidgetManager manager, WidgetConfig config)
        {
            _manager = manager;
            Config = config;
            Glass = WantsGlass(config);
            IsWeb = IsWebType(config);
            Title = IsWeb ? "MonitorDeck web widget" : "MonitorDeck widget";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize; // resized by dragging any edge (see WM_NCHITTEST below)
            MinWidth = IsWeb ? 220 : 80;
            MinHeight = IsWeb ? 160 : 50;
            AllowsTransparency = !IsWeb;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -20000;
            Top = -20000;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Content = _outer;
            AllowDrop = true;

            _outer.Children.Add(_shadow);
            _outer.Children.Add(_card);

            SourceInitialized += (s, e) => OnSourceInitialized();
            ContentRendered += (s, e) => PlaceInitially();

            MouseLeftButtonDown += (s, e) => { if (!e.Handled) _pressAt = e.GetPosition(this); };
            MouseLeftButtonUp += (s, e) => _pressAt = null;
            MouseMove += OnMouseMove;
            MouseRightButtonUp += (s, e) => { if (!e.Handled) { ShowMenu(); e.Handled = true; } };
            PreviewMouseWheel += OnWheel;
            if (IsWeb) Config.PropertyChanged += OnWebLockChanged;
            Rebuild();
        }

        // ---------------- building ----------------

        public void Rebuild()
        {
            var old = _view;
            _view = WidgetView.Create(Config, _manager, old); // a web page takes over the old browser
            old?.Dispose();
            Topmost = !OnDesktop;

            var bg = Parse(Config.Background, Color.FromRgb(0x1B, 0x1D, 0x24));
            byte alpha = (byte)Math.Round(Math.Clamp(Config.Opacity, 0, 100) * 2.55);
            double corner = Math.Clamp(Config.Corner, 0, 60);
            bool glass = Glass;

            if (IsWeb)
            {
                RebuildWeb(bg);
                return;
            }

            _card.CornerRadius = new CornerRadius(glass ? 0 : corner);
            _card.Padding = _view.Padding;
            // Glass: fully clear so the blur shows through (Windows draws the tint, border and corners).
            // (Alpha 1 rather than 0 so the whole card still catches the mouse.)
            _card.Background = glass ? new SolidColorBrush(Color.FromArgb(1, bg.R, bg.G, bg.B)) : new SolidColorBrush(Color.FromArgb(alpha, bg.R, bg.G, bg.B));
            _card.BorderBrush = new LinearGradientBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF), 90);
            _card.BorderThickness = new Thickness(glass || alpha < 8 ? 0 : 1);

            // Soft shadow for non-glass widgets (Windows gives glass widgets its own shadow).
            _shadow.Visibility = glass || alpha < 30 ? Visibility.Collapsed : Visibility.Visible;
            _shadow.CornerRadius = new CornerRadius(corner);
            _shadow.Background = Brushes.Black;
            _shadow.Opacity = 0.35 * alpha / 255.0;
            _shadow.Effect = new BlurEffect { Radius = 18 };
            _shadow.RenderTransform = new TranslateTransform(0, 4);
            _outer.Margin = glass ? new Thickness(0) : new Thickness(14, 10, 14, 18);

            double s = Math.Clamp(Config.Scale, 40, 300) / 100.0;
            bool box = _sizing || (Config.BoxWidth > 0 && Config.BoxHeight > 0);
            if (box)
            {
                // Resized widget: the box decides the size. Text-style widgets fill it (text re-wraps, the size
                // setting still sets the text size); the rest scale their whole layout to fit.
                FrameworkElement content = _view.Root;
                if (WidgetView.Flowing(Config.Type))
                {
                    _view.FitToBox();
                    _view.Root.LayoutTransform = new ScaleTransform(s, s);
                }
                else content = new Viewbox { Child = _view.Root, Stretch = Stretch.Uniform };
                _card.Child = content;
                _card.ClipToBounds = true;
                _outer.LayoutTransform = Transform.Identity;
                if (!_sizing)
                {
                    SizeToContent = SizeToContent.Manual;
                    var m = _outer.Margin;
                    Width = Config.BoxWidth + m.Left + m.Right;
                    Height = Config.BoxHeight + m.Top + m.Bottom;
                }
            }
            else
            {
                _card.Child = _view.Root;
                _card.ClipToBounds = false;
                _outer.LayoutTransform = new ScaleTransform(s, s);
                SizeToContent = SizeToContent.WidthAndHeight;
            }

            ApplyLayer();
            ApplyBackdrop();
            Tick(_manager.Stats, DateTime.Now);
        }

        /// <summary>Web widgets get Windows' acrylic blur behind a tint (they're ordinary windows, so this can change on the fly).</summary>
        bool WebGlass => Config.Blur && Config.Opacity < 100 && Theme.TransparencyEnabled;

        /// <summary>Web page widget: always a box you size; the size setting zooms the page instead of the window.</summary>
        void RebuildWeb(Color bg)
        {
            if (Config.BoxWidth <= 0 || Config.BoxHeight <= 0) { Config.BoxWidth = 420; Config.BoxHeight = 600; }
            // Web widgets made by 0.19.0 were solid grey; move them to the dark frosted-glass look.
            if (Config.Background == "#1E212A" && Config.Opacity == 100 && !Config.Blur)
            {
                Config.Background = WidgetConfig.WebGlassTint;
                Config.Opacity = WidgetConfig.WebGlassOpacity;
                Config.Blur = true;
                bg = Parse(Config.Background, bg);
            }
            bool glass = WebGlass;
            var solid = new SolidColorBrush(Color.FromRgb(bg.R, bg.G, bg.B));
            Background = glass ? Brushes.Transparent : solid;
            _card.Background = glass ? Brushes.Transparent : solid;
            if (_hwnd != IntPtr.Zero && HwndSource.FromHwnd(_hwnd) is HwndSource src && src.CompositionTarget != null)
                src.CompositionTarget.BackgroundColor = glass ? Colors.Transparent : Color.FromRgb(bg.R, bg.G, bg.B);
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0, GlassFrameThickness = new Thickness(-1), CornerRadius = new CornerRadius(0),
                ResizeBorderThickness = new Thickness(Config.Locked ? 0 : 7), UseAeroCaptionButtons = false,
            });
            _card.CornerRadius = new CornerRadius(0);
            _card.BorderThickness = new Thickness(0);
            _card.Padding = _view.Padding;
            _card.ClipToBounds = true;
            _shadow.Visibility = Visibility.Collapsed;
            _outer.Margin = new Thickness(0);
            _outer.LayoutTransform = Transform.Identity;
            _view.FitToBox();
            _card.Child = _view.Root;
            if (!_sizing)
            {
                SizeToContent = SizeToContent.Manual;
                Width = Config.BoxWidth;
                Height = Config.BoxHeight;
            }
            ApplyLayer();
            ApplyBackdrop();
        }

        // ---------------- resizing from any edge or corner ----------------

        const int WM_NCHITTEST = 0x84, WM_ENTERSIZEMOVE = 0x231, WM_EXITSIZEMOVE = 0x232;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        bool _sizing;

        /// <summary>Which edge or corner (if any) the mouse is on, so Windows shows the resize cursor and does the resizing.</summary>
        int EdgeAt(int x, int y)
        {
            if (Config.Locked || _card.ActualWidth <= 0) return 0;
            var tl = _card.PointToScreen(new Point(0, 0));
            var br = _card.PointToScreen(new Point(_card.ActualWidth, _card.ActualHeight));
            int band = (int)Math.Round(7 * VisualTreeHelper.GetDpi(this).DpiScaleX);
            bool left = x < tl.X + band, right = x > br.X - band, top = y < tl.Y + band, bottom = y > br.Y - band;
            if (top && left) return HTTOPLEFT;
            if (top && right) return HTTOPRIGHT;
            if (bottom && left) return HTBOTTOMLEFT;
            if (bottom && right) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            return 0;
        }

        /// <summary>The first resize switches the widget from "fit the content" to a box you control.</summary>
        void BeginSizing()
        {
            if (_sizing) return;
            bool hadBox = Config.BoxWidth > 0 && Config.BoxHeight > 0;
            _sizing = true;
            if (hadBox) return;
            double s = Math.Clamp(Config.Scale, 40, 300) / 100.0;
            var m = _outer.Margin;
            double w = _card.ActualWidth * s, h = _card.ActualHeight * s;
            SizeToContent = SizeToContent.Manual;
            Width = w + m.Left + m.Right;
            Height = h + m.Top + m.Bottom;
            Rebuild();
        }

        void EndSizing()
        {
            if (!_sizing) return;
            _sizing = false;
            // Remember the box and where the window ended up (dragging the left or top edge moves it).
            Win32.GetWindowRect(_hwnd, out var r);
            Config.X = r.Left;
            Config.Y = r.Top;
            Config.BoxWidth = (int)Math.Round(_card.ActualWidth);
            Config.BoxHeight = (int)Math.Round(_card.ActualHeight);
            _manager.SavePositions();
        }

        /// <summary>Grows or shrinks the widget's box (or, when it fits its content, its size) by a factor.</summary>
        void ResizeBy(double factor)
        {
            if (Config.BoxWidth > 0 && Config.BoxHeight > 0)
            {
                Config.BoxWidth = (int)Math.Round(Math.Clamp(Config.BoxWidth * factor, 60, 3000));
                Config.BoxHeight = (int)Math.Round(Math.Clamp(Config.BoxHeight * factor, 40, 2000));
            }
            else Config.Scale = (int)Math.Clamp(Math.Round(Config.Scale * factor / 5) * 5, 40, 300);
            _manager.SavePositions();
        }

        static Color Parse(string s, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(s); } catch { return fallback; }
        }

        public void Tick(SystemStats stats, DateTime now)
        {
            try { _view?.Tick(stats, now); } catch (Exception ex) { Log.Error(ex, "Widget " + Config.Type); }
        }

        // ---------------- native window setup ----------------

        void OnSourceInitialized()
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32.SetExStyle(_hwnd, Win32.GetExStyle(_hwnd) | Win32.WS_EX_TOOLWINDOW);
            // A sizing frame lets Windows do the resizing (no frame is drawn: the window is see-through).
            SetWindowLongPtr(_hwnd, Win32.GWL_STYLE, new IntPtr(Win32.GetStyle(_hwnd) | 0x40000 /* WS_THICKFRAME */));
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            if (IsWeb) RebuildWeb(Parse(Config.Background, Color.FromRgb(0x10, 0x11, 0x14)));
            ApplyLayer();
            ApplyBackdrop();
        }

        void ApplyLayer()
        {
            if (_hwnd == IntPtr.Zero) return;
            if (OnDesktop)
            {
                var desktop = Win32.FindWindow("Progman", null);
                SetWindowLongPtr(_hwnd, GWLP_HWNDPARENT, desktop);
                Win32.SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            }
            else SetWindowLongPtr(_hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        }

        void ApplyBackdrop()
        {
            if (_hwnd == IntPtr.Zero) return;
            if (IsWeb)
            {
                Theme.SetCorners(_hwnd, Config.Corner <= 0 ? 1 : Config.Corner < 6 ? 3 : 2);
                // A faint dark edge instead of Windows' light one.
                var tint = Parse(Config.Background, Color.FromRgb(0x10, 0x11, 0x14));
                Theme.SetBorderColor(_hwnd, 0x00302C2A);
                if (WebGlass) Theme.SetBackdrop(_hwnd, Theme.Backdrop.Acrylic, (byte)Math.Round(Math.Clamp(Config.Opacity, 1, 100) * 2.55), tint.R, tint.G, tint.B);
                else Theme.SetBackdrop(_hwnd, Theme.Backdrop.None, 0, 0, 0, 0);
                return;
            }
            if (!Glass) return;
            var bg = Parse(Config.Background, Color.FromRgb(0x1B, 0x1D, 0x24));
            // The tint strength comes from the opacity setting; low values are more see-through.
            byte alpha = (byte)Math.Round(Math.Clamp(Config.Opacity, 1, 100) * 2.55);
            Theme.SetBackdrop(_hwnd, Theme.Backdrop.Acrylic, alpha, bg.R, bg.G, bg.B);
            // Windows 11 rounds the window and adds a soft shadow and hairline border.
            int corner = Config.Corner <= 0 ? 1 /* square */ : Config.Corner < 6 ? 3 /* small */ : 2 /* round */;
            Theme.SetCorners(_hwnd, corner);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Desktop widgets always stay at the very bottom, right above the wallpaper.
            if (msg == WM_WINDOWPOSCHANGING && OnDesktop)
            {
                var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                if ((pos.flags & SWP_NOZORDER) == 0)
                {
                    pos.hwndInsertAfter = HWND_BOTTOM;
                    Marshal.StructureToPtr(pos, lParam, false);
                }
            }
            if (msg == WM_NCHITTEST)
            {
                long lp = lParam.ToInt64();
                int edge = EdgeAt((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                if (edge != 0) { handled = true; return new IntPtr(edge); }
            }
            if (msg == WM_ENTERSIZEMOVE) BeginSizing();
            if (msg == WM_EXITSIZEMOVE) EndSizing();
            // Only the sticky note needs keyboard focus; everything else stays out of the way.
            // Clicking an edge (to resize) never takes focus, so the first drag always resizes.
            int hit = (int)(lParam.ToInt64() & 0xFFFF);
            if (msg == WM_MOUSEACTIVATE && (!_view.NeedsFocus || (hit >= HTLEFT && hit <= HTBOTTOMRIGHT)))
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        }

        // ---------------- position ----------------

        /// <summary>Test builds: leave the window where it is (off-screen) instead of placing it.</summary>
        internal bool StayPut { get; set; }

        void PlaceInitially()
        {
            if (_hwnd == IntPtr.Zero || StayPut) return;
            Win32.GetWindowRect(_hwnd, out var r);
            int x, y;
            if (Config.X is int cx && Config.Y is int cy && IsOnScreen(cx, cy, r.Width, r.Height)) { x = cx; y = cy; }
            else
            {
                (x, y) = _manager.FindFreeSpot(this, r.Width, r.Height);
                Config.X = x;
                Config.Y = y;
                _manager.SavePositions();
            }
            Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            if (_manager.Animations)
            {
                _outer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
        }

        static bool IsOnScreen(int x, int y, int w, int h)
        {
            foreach (var m in Monitors.GetAll())
            {
                var b = m.Bounds;
                // At least a 40px corner of the widget must be on some monitor.
                if (x + Math.Min(w, 40) > b.Left && x < b.Right - 20 && y + Math.Min(h, 40) > b.Top && y < b.Bottom - 20) return true;
            }
            return false;
        }

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_pressAt is not Point start || e.LeftButton != MouseButtonState.Pressed || Config.Locked) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            _pressAt = null;
            try { DragMove(); } catch { }
            Win32.GetWindowRect(_hwnd, out var r);
            Config.X = r.Left;
            Config.Y = r.Top;
            _manager.SavePositions();
            if (OnDesktop) ApplyLayer();
        }

        void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            ResizeBy(e.Delta > 0 ? 1.1 : 1 / 1.1);
            e.Handled = true;
        }

        // ---------------- menu ----------------

        void ShowMenu()
        {
            var menu = Menus.New(Menus.Header(AppIcon.CreateImageSource(32), Config.Type, string.IsNullOrWhiteSpace(Config.Title) ? "Desktop widget" : Config.Title));
            _view.AddMenuItems(menu);
            menu.Items.Add(Menus.Item("Edit widget", Menus.Settings, () => _manager.Edit(Config)));
            menu.Items.Add(Menus.Toggle("Lock position", Menus.Lock, Config.Locked, () => { Config.Locked = !Config.Locked; _manager.SavePositions(); }));
            menu.Items.Add(Menus.Toggle("Always on top", Menus.Pin, !OnDesktop, () => Config.Layer = OnDesktop ? "Always on top" : "On the desktop"));
            menu.Items.Add(Menus.Item("Bigger", "\uE8A3", () => ResizeBy(1.1), "Ctrl+Wheel"));
            menu.Items.Add(Menus.Item("Smaller", "\uE71F", () => ResizeBy(1 / 1.1)));
            if (Config.BoxWidth > 0 && Config.BoxHeight > 0 && !IsWeb)
                menu.Items.Add(Menus.Item("Fit to content", "\uE9A6", () => { Config.BoxWidth = 0; Config.BoxHeight = 0; _manager.SavePositions(); }));
            menu.Items.Add(Menus.Line());
            menu.Items.Add(Menus.Item("Add another widget", "", () => _manager.Engine.ShowSettings("PageWidgets")));
            menu.Items.Add(Menus.Danger("Remove widget", "", () => _manager.Remove(Config)));
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        /// <summary>Show-on-hover: appear smoothly.</summary>
        public void FadeIn()
        {
            if (!IsVisible) Show();
            _outer.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(_manager.Animations ? 220 : 0)));
            IsHitTestVisible = true;
        }

        /// <summary>Show-on-hover: disappear smoothly (the window stays, invisible and click-through).</summary>
        public void FadeOut()
        {
            IsHitTestVisible = false;
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(_manager.Animations ? 300 : 0));
            a.Completed += (s, e) => { if (_outer.Opacity < 0.01) Hide(); };
            _outer.BeginAnimation(OpacityProperty, a);
        }

        /// <summary>Web widgets: Windows' frame handles the resize edges, so switch them off while locked.</summary>
        void OnWebLockChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(WidgetConfig.Locked) || WindowChrome.GetWindowChrome(this) is not WindowChrome chrome) return;
            chrome.ResizeBorderThickness = new Thickness(Config.Locked ? 0 : 7);
        }

        protected override void OnClosed(EventArgs e)
        {
            if (IsWeb) Config.PropertyChanged -= OnWebLockChanged;
            _view?.Dispose();
            base.OnClosed(e);
        }
    }
}
