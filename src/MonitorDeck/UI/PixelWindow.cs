using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// A borderless helper window that is positioned in physical pixels (fade overlays, taskbars,
    /// title bar buttons). It never takes focus and never shows in Alt+Tab.
    /// </summary>
    public class PixelWindow : Window
    {
        RECT? _target;
        public IntPtr Hwnd { get; private set; }

        /// <summary>True once the window has closed; a closed WPF window can never be shown again.</summary>
        public bool IsClosed { get; private set; }

        public PixelWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;
            Width = 1;
            Height = 1;
        }

        /// <summary>Creates the native window. Call after setting AllowsTransparency etc.</summary>
        protected void CreateHandle(long extraExStyle)
        {
            Hwnd = new WindowInteropHelper(this).EnsureHandle();
            Win32.SetExStyle(Hwnd, Win32.GetExStyle(Hwnd) | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | extraExStyle);
            HwndSource.FromHwnd(Hwnd)?.AddHook(WndProc);
        }

        /// <summary>False while the window must stay hidden (e.g. a taskbar out of the way of a full-screen app):
        /// it still learns where it belongs, but placing it won't show it.</summary>
        protected virtual bool MayShow => true;

        public void PlaceAt(RECT r)
        {
            // Late callbacks (timers, queued app bar notices) may still ask a closed window to move.
            if (IsClosed) return;
            _target = r;
            if (!IsVisible)
            {
                if (!MayShow) return;
                Show();
            }
            ApplyPlacement();
        }

        void ApplyPlacement()
        {
            if (IsClosed || _target is not RECT r || Hwnd == IntPtr.Zero) return;
            if (!MayShow && !Win32.IsWindowVisible(Hwnd)) return;
            Win32.SetWindowPos(Hwnd, Topmost ? Win32.HWND_TOPMOST : IntPtr.Zero, r.Left, r.Top, r.Width, r.Height,
                Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW | (Topmost ? 0 : Win32.SWP_NOZORDER));
        }

        protected override void OnClosed(EventArgs e)
        {
            IsClosed = true;
            base.OnClosed(e);
        }

        protected virtual IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Moving onto a monitor with a different scale makes WPF resize us; put our exact size back.
            if (msg == Win32.WM_DPICHANGED)
                Dispatcher.BeginInvoke(new Action(ApplyPlacement), DispatcherPriority.Background);
            return IntPtr.Zero;
        }
    }
}
