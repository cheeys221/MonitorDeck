using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Hides Windows' own taskbars while MonitorDeck's replace them, and puts everything back exactly
    /// as it was afterwards. The user's original auto-hide setting is written to disk first so it can
    /// be restored even if MonitorDeck crashes or is force-closed.
    /// </summary>
    public sealed class NativeTaskbars
    {
        static string MarkerPath => Path.Combine(AppPaths.DataDir, "taskbar-state.txt");

        // Windows 11 ignores ShowWindow(SW_HIDE) on its taskbars; SetWindowPos with the hide/show flags works.
        const uint SWP_HIDEWINDOW = 0x80;
        static void HideBar(IntPtr h) => Win32.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
            SWP_HIDEWINDOW | Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        static void ShowBar(IntPtr h) => Win32.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
            Win32.SWP_SHOWWINDOW | Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);

        bool _active;
        bool _hidePrimary;
        bool _hideSecondary;
        int _originalState;

        public bool IsActive => _active;

        // Skips MonitorDeck's own tray-host window, which shares the class name.
        static IntPtr Primary() => TrayHost.FindExplorerTray();

        static List<IntPtr> Secondaries()
        {
            var list = new List<IntPtr>();
            IntPtr h = IntPtr.Zero;
            while ((h = Win32.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(h);
            return list;
        }

        static int GetState()
        {
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Primary() };
            return (int)Win32.SHAppBarMessage(Win32.ABM_GETSTATE, ref abd).ToUInt32();
        }

        static void SetState(int state)
        {
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Primary(), lParam = new IntPtr(state) };
            Win32.SHAppBarMessage(Win32.ABM_SETSTATE, ref abd);
        }

        /// <summary>The user's auto-hide setting before MonitorDeck touched anything.</summary>
        public bool UserAutoHide => ((_active ? _originalState : GetState()) & Win32.ABS_AUTOHIDE) != 0;

        /// <summary>Where Windows' secondary taskbars sit (their rect stays valid while hidden).</summary>
        public static List<(IntPtr Monitor, RECT Rect)> SecondaryRects()
        {
            var list = new List<(IntPtr, RECT)>();
            foreach (var h in Secondaries())
            {
                Win32.GetWindowRect(h, out var r);
                list.Add((Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST), r));
            }
            return list;
        }

        public static bool IsWindowsTaskbar(IntPtr h)
        {
            if (WindowUtil.IsOwn(h)) return false;
            var c = WindowUtil.GetClass(h);
            return c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd";
        }

        /// <param name="hidePrimary">Also hide the main taskbar (when MonitorDeck has its own bar there).</param>
        /// <param name="autoHide">
        /// Put Windows' taskbars in auto-hide so they stop reserving screen space. Needed whenever
        /// MonitorDeck's bars don't simply sit where Windows' bars were.
        /// </param>
        public void Hide(bool hideSecondary, bool hidePrimary, bool autoHide)
        {
            if (!hideSecondary && !hidePrimary) { Restore(); return; }
            if (!_active)
            {
                _originalState = GetState();
                try { File.WriteAllText(MarkerPath, _originalState.ToString()); } catch { }
                _active = true;
            }
            _hideSecondary = hideSecondary;
            _hidePrimary = hidePrimary;

            int want = autoHide ? (_originalState | Win32.ABS_AUTOHIDE) : _originalState;
            if (GetState() != want) SetState(want);
            Enforce();
        }

        /// <summary>Re-hides taskbars that Windows brought back (it does this after Explorer restarts, etc.).</summary>
        public void Enforce()
        {
            if (!_active) return;
            foreach (var h in Secondaries())
            {
                if (_hideSecondary && Win32.IsWindowVisible(h)) HideBar(h);
                else if (!_hideSecondary && !Win32.IsWindowVisible(h)) ShowBar(h);
            }
            var p = Primary();
            if (p == IntPtr.Zero) return;
            if (_hidePrimary && Win32.IsWindowVisible(p)) HideBar(p);
            else if (!_hidePrimary && !Win32.IsWindowVisible(p)) ShowBar(p);
        }

        public void Restore()
        {
            if (!_active) return;
            ShowAndReset(_originalState);
            _active = false;
            try { File.Delete(MarkerPath); } catch { }
        }

        /// <summary>Call at startup: undoes a hide left behind by a crash or forced close.</summary>
        public static void RecoverAfterCrash()
        {
            try
            {
                if (!File.Exists(MarkerPath)) return;
                int.TryParse(File.ReadAllText(MarkerPath).Trim(), out int state);
                ShowAndReset(state);
                File.Delete(MarkerPath);
                Log.Info("Restored Windows taskbars left hidden by a previous session.");
            }
            catch (Exception ex) { Log.Error(ex, "Taskbar recovery"); }
        }

        static void ShowAndReset(int state)
        {
            foreach (var h in Secondaries()) ShowBar(h);
            var p = Primary();
            if (p != IntPtr.Zero) ShowBar(p);
            // Flip the state and back so Explorer recalculates every monitor's usable area.
            SetState(state ^ Win32.ABS_AUTOHIDE);
            SetState(state);
        }
    }
}
