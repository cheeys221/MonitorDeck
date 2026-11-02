using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Replaces Alt+Tab while switched on. Hold Alt and press Tab (Shift+Tab goes back) to pick a window;
    /// letting go of Alt switches to it, Esc cancels. Windows' own Alt+Tab still works in admin windows.
    /// </summary>
    public sealed class AltTabHook : IDisposable
    {
        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const int VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_SHIFT = 0x10, VK_MENU = 0x12, VK_LMENU = 0xA4, VK_RMENU = 0xA5;
        const uint LLKHF_ALTDOWN = 0x20, LLKHF_INJECTED = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

        readonly Engine _engine;
        readonly LowLevelMouseProc _proc; // same signature as the keyboard hook procedure
        IntPtr _hook;
        WindowSwitcher _switcher;

        public AltTabHook(Engine engine)
        {
            _engine = engine;
            _proc = HookProc;
        }

        public void Configure(SwitcherSettings s)
        {
            if (s.Enabled && _hook == IntPtr.Zero)
                _hook = Win32.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Win32.GetModuleHandle(null), 0);
            else if (!s.Enabled) Dispose();
        }

        IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && !ShareManager.ControllingRemote) // keys meant for the other PC
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                int msg = wParam.ToInt32();
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN, up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                bool injected = (k.flags & LLKHF_INJECTED) != 0;

                if (!injected && down && k.vkCode == VK_TAB && (k.flags & LLKHF_ALTDOWN) != 0)
                {
                    bool back = (Win32.GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                    Dispatch(() => Step(back ? -1 : 1));
                    return new IntPtr(1); // swallow: Windows' switcher won't open
                }
                if (_switcher != null)
                {
                    if (down && k.vkCode == VK_ESCAPE) { Dispatch(() => Finish(false)); return new IntPtr(1); }
                    if (up && (k.vkCode == VK_MENU || k.vkCode == VK_LMENU || k.vkCode == VK_RMENU))
                    {
                        // A dummy key stops the Alt release from opening the active app's menu bar.
                        Win32.keybd_event(0xFF, 0, 0, UIntPtr.Zero);
                        Win32.keybd_event(0xFF, 0, Win32.KEYEVENTF_KEYUP, UIntPtr.Zero);
                        Dispatch(() => Finish(true));
                    }
                }
            }
            return Win32.CallNextHookEx(_hook, code, wParam, lParam);
        }

        static void Dispatch(Action a) => Application.Current?.Dispatcher.BeginInvoke(a, DispatcherPriority.Send);

        void Step(int direction)
        {
            if (_switcher == null)
            {
                _switcher = new WindowSwitcher(_engine.Settings.Switcher);
                if (!_switcher.HasWindows) { _switcher.Close(); _switcher = null; return; }
                _switcher.Closed += (s, e) => _switcher = null;
                _switcher.Open(direction);
            }
            else _switcher.Move(direction);
        }

        void Finish(bool switchTo)
        {
            var sw = _switcher;
            _switcher = null;
            sw?.Finish(switchTo);
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero) Win32.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            _switcher?.Finish(false);
            _switcher = null;
        }
    }

    /// <summary>The grid of windows shown while Alt is held (with live previews).</summary>
    public sealed class WindowSwitcher : Window
    {
        const double TileW = 230, TileH = 176, ThumbH = 128, Pad = 10;
        readonly List<IntPtr> _windows;
        readonly List<Border> _tiles = new List<Border>();
        readonly List<IntPtr> _thumbs = new List<IntPtr>();
        readonly SwitcherSettings _s;
        readonly MonitorInfo _monitor;
        IntPtr _hwnd;
        int _index;

        public bool HasWindows => _windows.Count > 0;

        public WindowSwitcher(SwitcherSettings s)
        {
            _s = s;
            _monitor = Monitors.FromCursor();
            _windows = WindowUtil.GetAppWindows(false)
                .Where(h => !s.OnlyCurrentMonitor || Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST) == _monitor.Handle)
                .Take(24).ToList();

            Title = "MonitorDeck switcher";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -20000;
            Top = -20000;
            Background = new SolidColorBrush(AppTheme.IsLight ? Color.FromRgb(0xEE, 0xF0, 0xF4) : Color.FromRgb(0x1E, 0x20, 0x29));
            Foreground = AppTheme.Text;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            int perRow = Math.Clamp((int)Math.Ceiling(Math.Sqrt(_windows.Count * 1.6)), 1, 6);
            var grid = new WrapPanel { Width = perRow * (TileW + Pad), Margin = new Thickness(Pad) };
            foreach (var h in _windows)
            {
                var head = new DockPanel { Margin = new Thickness(8, 6, 8, 0) };
                var icon = IconFor(h);
                if (icon != null)
                {
                    var img = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) };
                    DockPanel.SetDock(img, Dock.Left);
                    head.Children.Add(img);
                }
                head.Children.Add(new TextBlock { Text = WindowUtil.GetTitle(h), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var body = new StackPanel();
                body.Children.Add(head);
                var thumbArea = new Border { Height = ThumbH, Margin = new Thickness(8, 6, 8, 8) };
                if (!_s.ShowPreviews || icon == null)
                    thumbArea.Child = icon == null ? null : new Image { Source = icon, Width = 48, Height = 48 };
                body.Children.Add(thumbArea);
                var tile = new Border
                {
                    Width = TileW,
                    Height = TileH,
                    Margin = new Thickness(Pad / 2),
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(2),
                    BorderBrush = Brushes.Transparent,
                    Background = AppTheme.Hover,
                    Child = body,
                };
                var target = h;
                tile.MouseLeftButtonUp += (s, e) => { _index = _windows.IndexOf(target); Finish(true); };
                _tiles.Add(tile);
                grid.Children.Add(tile);
            }
            Content = grid;
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Win32.SetExStyle(_hwnd, Win32.GetExStyle(_hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE);
                Theme.SetCorners(_hwnd, 2);
                if (!AppTheme.IsLight) Theme.ApplyDarkTitleBar(this);
            };
        }

        static ImageSource IconFor(IntPtr h)
        {
            try
            {
                var hicon = WindowUtil.GetIconHandle(h);
                if (hicon != IntPtr.Zero)
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(hicon, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src;
                }
            }
            catch { }
            var path = WindowUtil.GetProcessPath(h);
            return string.IsNullOrEmpty(path) ? null : Shell.Icon(path, 32);
        }

        public void Open(int direction)
        {
            // Start on the window you were using before the current one, like Windows does.
            _index = _windows.Count > 1 ? (direction > 0 ? 1 : _windows.Count - 1) : 0;
            Show();
            UpdateLayout();
            Win32.GetWindowRect(_hwnd, out var r);
            var w = _monitor.WorkArea;
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, w.Left + (w.Width - r.Width) / 2, w.Top + (w.Height - r.Height) / 2, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            if (_s.ShowPreviews) Dispatcher.BeginInvoke(new Action(AddThumbnails), DispatcherPriority.Loaded);
            Select();
        }

        void AddThumbnails()
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            for (int i = 0; i < _windows.Count; i++)
            {
                if (Win32.DwmRegisterThumbnail(_hwnd, _windows[i], out var thumb) != 0) { _thumbs.Add(IntPtr.Zero); continue; }
                _thumbs.Add(thumb);
                var area = (FrameworkElement)((StackPanel)_tiles[i].Child).Children[1];
                var tl = area.TranslatePoint(new Point(0, 0), this);
                var box = new RECT((int)(tl.X * dpi), (int)(tl.Y * dpi), (int)((tl.X + area.ActualWidth) * dpi), (int)((tl.Y + area.ActualHeight) * dpi));
                // Keep the window's shape inside the box.
                Win32.DwmQueryThumbnailSourceSize(thumb, out var size);
                if (size.x > 0 && size.y > 0)
                {
                    double k = Math.Min((double)box.Width / size.x, (double)box.Height / size.y);
                    int w = (int)(size.x * k), h = (int)(size.y * k);
                    box = RECT.FromXYWH(box.Left + (box.Width - w) / 2, box.Top + (box.Height - h) / 2, w, h);
                }
                var props = new DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = 0x1 | 0x8 | 0x10, // destination, visible, client-area-only
                    rcDestination = box,
                    fVisible = true,
                    fSourceClientAreaOnly = false,
                };
                Win32.DwmUpdateThumbnailProperties(thumb, ref props);
            }
        }

        public void Move(int direction)
        {
            if (_windows.Count == 0) return;
            _index = (_index + direction + _windows.Count) % _windows.Count;
            Select();
        }

        void Select()
        {
            for (int i = 0; i < _tiles.Count; i++)
            {
                _tiles[i].BorderBrush = i == _index ? AppTheme.Accent : Brushes.Transparent;
                _tiles[i].Background = i == _index ? AppTheme.Hover : Brushes.Transparent;
            }
        }

        public void Finish(bool switchTo)
        {
            var target = switchTo && _index >= 0 && _index < _windows.Count ? _windows[_index] : IntPtr.Zero;
            foreach (var t in _thumbs) if (t != IntPtr.Zero) Win32.DwmUnregisterThumbnail(t);
            _thumbs.Clear();
            Close();
            if (target != IntPtr.Zero)
            {
                if (Win32.IsIconic(target)) Win32.ShowWindow(target, Win32.SW_RESTORE);
                WindowUtil.Activate(target);
            }
        }
    }
}
