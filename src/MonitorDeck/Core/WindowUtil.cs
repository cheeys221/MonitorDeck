using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>Helpers for reading and positioning top-level windows of any app.</summary>
    public static class WindowUtil
    {
        static readonly uint OwnPid = (uint)Environment.ProcessId;
        static readonly Dictionary<uint, string> ProcessNames = new Dictionary<uint, string>();

        public static string GetTitle(IntPtr h)
        {
            int n = Win32.GetWindowTextLength(h);
            if (n <= 0) return "";
            var sb = new StringBuilder(n + 1);
            Win32.GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetClass(IntPtr h)
        {
            var sb = new StringBuilder(256);
            Win32.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static uint GetPid(IntPtr h)
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            return pid;
        }

        /// <summary>Process name without ".exe", e.g. "notepad".</summary>
        public static string GetProcessName(IntPtr h)
        {
            uint pid = GetPid(h);
            if (pid == 0) return "";
            if (ProcessNames.Count > 400) ProcessNames.Clear();
            if (ProcessNames.TryGetValue(pid, out var cached)) return cached;
            string name = "";
            try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { }
            ProcessNames[pid] = name;
            return name;
        }

        public static void ForgetProcessCache() => ProcessNames.Clear();

        /// <summary>Full path of the program that owns the window, or null.</summary>
        public static string GetProcessPath(IntPtr h)
        {
            uint pid = GetPid(h);
            if (pid == 0) return null;
            var handle = Win32.OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Win32.QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { Win32.CloseHandle(handle); }
        }

        /// <summary>True when the window covers its whole monitor (games, full-screen video).</summary>
        public static bool IsFullscreen(IntPtr h, MonitorInfo m)
        {
            if (m == null || Win32.IsIconic(h)) return false;
            Win32.GetWindowRect(h, out var r);
            if (!(r.Left <= m.Bounds.Left && r.Top <= m.Bounds.Top && r.Right >= m.Bounds.Right && r.Bottom >= m.Bounds.Bottom)) return false;
            // Covering the screen with no title bar is full screen. Some apps (Windows' own video and photo apps,
            // some games) keep their title-bar style while full screen, so those count too, as long as they're
            // not simply maximized (a maximized window overlaps the screen edges by its invisible borders).
            return (Win32.GetStyle(h) & Win32.WS_CAPTION) != Win32.WS_CAPTION || !Win32.IsZoomed(h);
        }

        public static bool IsOwn(IntPtr h) => GetPid(h) == OwnPid;

        public static bool IsShell(IntPtr h)
        {
            if (h == IntPtr.Zero || h == Win32.GetShellWindow()) return true;
            var c = GetClass(h);
            return c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd";
        }

        public static bool IsCloaked(IntPtr h) =>
            Win32.DwmGetWindowAttribute(h, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

        /// <summary>True for windows a person would think of as an "app window" (what Alt+Tab shows).</summary>
        public static bool IsAppWindow(IntPtr h)
        {
            if (h == IntPtr.Zero || !Win32.IsWindowVisible(h) || IsCloaked(h)) return false;
            long ex = Win32.GetExStyle(h);
            bool appWindow = (ex & Win32.WS_EX_APPWINDOW) != 0;
            if ((ex & Win32.WS_EX_TOOLWINDOW) != 0 && !appWindow) return false;
            if ((ex & Win32.WS_EX_NOACTIVATE) != 0 && !appWindow) return false;
            if (Win32.GetWindow(h, Win32.GW_OWNER) != IntPtr.Zero && !appWindow) return false;
            if (Win32.GetWindowTextLength(h) == 0) return false;
            return !IsShell(h);
        }

        /// <summary>App windows in z-order (top first).</summary>
        public static List<IntPtr> GetAppWindows(bool includeOwn)
        {
            var list = new List<IntPtr>();
            Win32.EnumWindows((h, l) =>
            {
                if (IsAppWindow(h) && (includeOwn || !IsOwn(h))) list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>App windows that live on another virtual desktop (hidden by the shell, not closed).</summary>
        public static List<IntPtr> GetOtherDesktopWindows()
        {
            var list = new List<IntPtr>();
            Win32.EnumWindows((h, l) =>
            {
                if (Win32.IsWindowVisible(h) && !IsOwn(h)
                    && Win32.DwmGetWindowAttribute(h, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked == 2 /* DWM_CLOAKED_SHELL */)
                {
                    long ex = Win32.GetExStyle(h);
                    bool appWindow = (ex & Win32.WS_EX_APPWINDOW) != 0;
                    if (((ex & Win32.WS_EX_TOOLWINDOW) == 0 || appWindow) && (Win32.GetWindow(h, Win32.GW_OWNER) == IntPtr.Zero || appWindow)
                        && Win32.GetWindowTextLength(h) > 0 && !IsShell(h))
                        list.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>The visible frame (without the invisible resize borders Windows 10/11 add).</summary>
        public static RECT GetFrame(IntPtr h)
        {
            if (Win32.DwmGetWindowAttribute(h, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) == 0 && r.Width > 0)
                return r;
            Win32.GetWindowRect(h, out r);
            return r;
        }

        /// <summary>Moves/resizes a window so its visible frame matches the target exactly.</summary>
        public static void SetFrame(IntPtr h, RECT target)
        {
            // Twice: the first move can land on a monitor with a different DPI, which makes
            // the app rescale itself; the second pass corrects the size.
            for (int pass = 0; pass < 2; pass++)
            {
                Win32.GetWindowRect(h, out var win);
                var frame = GetFrame(h);
                int l = frame.Left - win.Left, t = frame.Top - win.Top, r = win.Right - frame.Right, b = win.Bottom - frame.Bottom;
                Win32.SetWindowPos(h, IntPtr.Zero, target.Left - l, target.Top - t, target.Width + l + r, target.Height + t + b,
                    Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
                if (GetFrame(h).SameAs(target)) break;
            }
        }

        /// <summary>Turns any handle into the top-level window an action should apply to, or zero.</summary>
        public static IntPtr ResolveTarget(IntPtr h)
        {
            if (h == IntPtr.Zero) return IntPtr.Zero;
            var root = Win32.GetAncestor(h, Win32.GA_ROOT);
            if (root != IntPtr.Zero) h = root;
            if (!Win32.IsWindow(h) || IsShell(h)) return IntPtr.Zero;
            return h;
        }

        public static void Activate(IntPtr h)
        {
            if (Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
            if (Win32.SetForegroundWindow(h) && Win32.GetForegroundWindow() == h) return;

            // Fallback: briefly attach to the foreground thread's input so Windows lets us switch.
            var fg = Win32.GetForegroundWindow();
            uint fgThread = Win32.GetWindowThreadProcessId(fg, out _);
            uint me = Win32.GetCurrentThreadId();
            if (fgThread != 0 && fgThread != me)
            {
                Win32.AttachThreadInput(me, fgThread, true);
                Win32.BringWindowToTop(h);
                Win32.SetForegroundWindow(h);
                Win32.AttachThreadInput(me, fgThread, false);
            }
        }

        public static IntPtr GetIconHandle(IntPtr h)
        {
            foreach (int type in new[] { Win32.ICON_SMALL2, Win32.ICON_SMALL, Win32.ICON_BIG })
            {
                Win32.SendMessageTimeout(h, Win32.WM_GETICON, new IntPtr(type), IntPtr.Zero, Win32.SMTO_ABORTIFHUNG, 80, out var icon);
                if (icon != IntPtr.Zero) return icon;
            }
            var cls = Win32.GetClassLongPtr(h, Win32.GCLP_HICONSM);
            if (cls == IntPtr.Zero) cls = Win32.GetClassLongPtr(h, Win32.GCLP_HICON);
            return cls;
        }
    }
}
