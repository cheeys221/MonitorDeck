using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Makes taskbar buttons toggle their menus: one click opens, the next click closes.
    /// A pop-up closes itself as soon as the mouse goes down outside it, and the button that opened it counts as
    /// outside, so without this the same click would close the menu on the way down and open it again on the way up.
    /// </summary>
    public static class PopupToggle
    {
        static object _key;
        static DateTime _at;
        static bool _byPress;

        /// <summary>Call when a pop-up opened from <paramref name="key"/> (usually its button) closes.</summary>
        public static void Closed(object key)
        {
            _key = key;
            _at = DateTime.UtcNow;
            _byPress = (Win32.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Win32.GetAsyncKeyState(0x02) & 0x8000) != 0;
        }

        /// <summary>
        /// True if the pop-up from <paramref name="key"/> was closed by the press of the click being handled now,
        /// so that click should stop there instead of opening it again. Counts once.
        /// </summary>
        public static bool JustClosed(object key)
        {
            // Some pop-ups close as the press goes down (button still held), others as it's let go, a moment
            // before the button's own click runs: count either.
            double ms = (DateTime.UtcNow - _at).TotalMilliseconds;
            bool yes = key != null && Equals(key, _key) && (_byPress ? ms < 1500 : ms < 350);
            if (yes) _key = null;
            return yes;
        }
    }

    /// <summary>
    /// A frosted-glass popup window with Windows 11 rounded corners. Used by the Start menu, command
    /// palette, window switcher and the taskbar's flyouts. Closes when it loses focus or Esc is pressed.
    /// </summary>
    public class GlassPanel : Window
    {
        protected IntPtr Hwnd { get; private set; }
        public bool CloseOnDeactivate { get; set; } = true;
        bool _closing;

        public GlassPanel()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -20000;
            Top = -20000;
            Foreground = AppTheme.Text;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 13;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            // Alpha 1 keeps the whole panel clickable while the blur shows through.
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

            SourceInitialized += (s, e) =>
            {
                Hwnd = new WindowInteropHelper(this).Handle;
                Win32.SetExStyle(Hwnd, Win32.GetExStyle(Hwnd) | Win32.WS_EX_TOOLWINDOW);
                var tint = AppTheme.GlassTint;
                if (Theme.TransparencyEnabled) Theme.SetBackdrop(Hwnd, Theme.Backdrop.Acrylic, tint.A, tint.R, tint.G, tint.B);
                else Background = new SolidColorBrush(Color.FromRgb(tint.R, tint.G, tint.B));
                Theme.SetCorners(Hwnd, 2);
            };
            // Close when focus moves elsewhere, but only after the panel really had focus: Windows can
            // briefly "activate" a window it then refuses to bring to the front, which used to close
            // the panel the instant it opened.
            Activated += (s, e) => { if (Win32.GetForegroundWindow() == Hwnd) _hadFocus = true; };
            Deactivated += (s, e) => { if (CloseOnDeactivate && _hadFocus) CloseAnimated(); };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { CloseAnimated(); e.Handled = true; } };
            _watch.Tick += (s, e) => Watch();
            Closed += (s, e) => _watch.Stop();
        }

        bool _hadFocus, _mouseWasDown = true;
        readonly System.Windows.Threading.DispatcherTimer _watch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };

        /// <summary>Backup for when Windows wouldn't give the panel focus: close on a click outside it.</summary>
        void Watch()
        {
            if (!CloseOnDeactivate || Hwnd == IntPtr.Zero) return;
            if (!_hadFocus && Win32.GetForegroundWindow() == Hwnd) _hadFocus = true;
            bool down = (Win32.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Win32.GetAsyncKeyState(0x02) & 0x8000) != 0;
            if (down && !_mouseWasDown)
            {
                Win32.GetCursorPos(out var p);
                Win32.GetWindowRect(Hwnd, out var r);
                // Clicks on our own windows (the taskbar button that opened it, menus) don't count.
                var under = Win32.WindowFromPoint(p);
                bool ours = under != IntPtr.Zero && WindowUtil.IsOwn(under);
                if (!r.Contains(p.X, p.Y) && !ours) CloseAnimated();
            }
            _mouseWasDown = down;
        }

        /// <summary>Shows the panel and places its top-left corner at a screen point (pixels).</summary>
        Func<int, int, (int X, int Y)> _keepPlaced;
        bool _sizeHooked, _needsReplace;

        /// <summary>Puts the panel back where its placement says it belongs for its current size.</summary>
        void Replace()
        {
            if (_keepPlaced == null || Hwnd == IntPtr.Zero || _closing) return;
            Win32.GetWindowRect(Hwnd, out var r);
            var (nx, ny) = _keepPlaced(r.Width, r.Height);
            if (nx == r.Left && ny == r.Top) return;
            Win32.SetWindowPos(Hwnd, IntPtr.Zero, nx, ny, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            // Keep WPF's idea of the position in step so its next resize starts from the right spot.
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                var m = src.CompositionTarget.TransformFromDevice;
                var p = m.Transform(new Point(nx, ny));
                Left = p.X;
                Top = p.Y;
            }
        }

        /// <param name="keepPlaced">Re-run <paramref name="place"/> whenever the panel's size changes (content that loads
        /// after opening), so it stays attached to its button instead of growing off the screen.</param>
        public void ShowAtPixels(Func<int, int, (int X, int Y)> place, bool activate = true, bool keepPlaced = false)
        {
            _keepPlaced = keepPlaced ? place : null;
            if (keepPlaced && !_sizeHooked)
            {
                _sizeHooked = true;
                // Run after WPF has finished resizing (it places see-through windows itself as part of that),
                // otherwise our move gets undone.
                SizeChanged += (s, e) => Dispatcher.BeginInvoke(new Action(Replace), System.Windows.Threading.DispatcherPriority.Background);
                LayoutUpdated += (s, e) => { if (_needsReplace) { _needsReplace = false; Dispatcher.BeginInvoke(new Action(Replace), System.Windows.Threading.DispatcherPriority.Background); } };
            }
            ShowActivated = activate;
            Show();
            UpdateLayout();
            Win32.GetWindowRect(Hwnd, out var r);
            var (x, y) = place(r.Width, r.Height);
            Win32.SetWindowPos(Hwnd, Win32.HWND_TOPMOST, x, y, 0, 0, Win32.SWP_NOSIZE | (activate ? 0 : Win32.SWP_NOACTIVATE));
            if (activate)
            {
                Activate();
                WindowUtil.Activate(Hwnd); // falls back to borrowing the active app's input queue if Windows refuses
            }
            _watch.Start();
            PlayOpen();
        }

        /// <summary>Opens next to a rectangle (e.g. a taskbar button) on the side away from the screen edge.</summary>
        public void ShowNear(RECT anchor, string edge, bool activate = true)
        {
            var mon = Monitors.FromPoint(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2);
            // Stay inside the usable area: above (or beside) the taskbar, never under it or off the screen.
            var work = mon.WorkArea.Width > 0 && mon.WorkArea.Height > 0 ? mon.WorkArea : mon.Bounds;
            ShowAtPixels((w, h) =>
            {
                int gap = 8;
                int x, y;
                switch (edge)
                {
                    case "Top": x = anchor.Left + anchor.Width / 2 - w / 2; y = anchor.Bottom + gap; break;
                    case "Left": x = anchor.Right + gap; y = anchor.Top + anchor.Height / 2 - h / 2; break;
                    case "Right": x = anchor.Left - w - gap; y = anchor.Top + anchor.Height / 2 - h / 2; break;
                    default: x = anchor.Left + anchor.Width / 2 - w / 2; y = anchor.Top - h - gap; break;
                }
                x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - w - gap));
                y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - h - gap));
                return (x, y);
            }, activate, keepPlaced: true);
        }

        /// <summary>Opens centered on a monitor, a little above the middle.</summary>
        public void ShowCentered(MonitorInfo m, double fromTop = 0.25, bool activate = true)
        {
            ShowAtPixels((w, h) => (m.WorkArea.Left + (m.WorkArea.Width - w) / 2, m.WorkArea.Top + (int)((m.WorkArea.Height - h) * fromTop)), activate, keepPlaced: true);
        }

        void PlayOpen()
        {
            if (Content is not FrameworkElement root) return;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            var tt = new TranslateTransform();
            root.RenderTransform = tt;
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        }

        public void CloseAnimated()
        {
            if (_closing) return;
            _closing = true;
            if (Content is FrameworkElement root)
            {
                var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(110));
                a.Completed += (s, e) => Close();
                root.BeginAnimation(OpacityProperty, a);
            }
            else Close();
        }

        // ---- small builders shared by the panels ----

        protected static System.Windows.Controls.TextBlock Label(string text, double size = 13, Brush brush = null, FontWeight? weight = null) => new System.Windows.Controls.TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = brush ?? AppTheme.Text,
            FontWeight = weight ?? FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        protected static System.Windows.Controls.TextBlock Glyph(string glyph, double size = 16, Brush brush = null) => new System.Windows.Controls.TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = size,
            Foreground = brush ?? AppTheme.Text,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        /// <summary>A clickable rounded tile with a hover glow.</summary>
        protected static System.Windows.Controls.Border Tile(UIElement child, Action click, Thickness? padding = null)
        {
            var b = new System.Windows.Controls.Border
            {
                Child = child,
                CornerRadius = new CornerRadius(8),
                Padding = padding ?? new Thickness(10, 8, 10, 8),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
            };
            b.MouseEnter += (s, e) => b.Background = AppTheme.Hover;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => { click?.Invoke(); e.Handled = true; };
            return b;
        }
    }
}
