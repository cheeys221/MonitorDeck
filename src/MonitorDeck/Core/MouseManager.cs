using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Cursor helpers: wrap around the outer screen edges, stop the cursor snagging where monitors of
    /// different sizes don't line up, lock it to a monitor or window, and jump between monitors.
    /// A low-level mouse hook sees where the cursor is *trying* to go (even past a screen edge).
    /// </summary>
    public sealed class MouseManager : IDisposable
    {
        readonly LowLevelMouseProc _proc;
        readonly DispatcherTimer _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        IntPtr _hook;
        MouseSettings _settings;
        List<MonitorInfo> _monitors = new List<MonitorInfo>();
        RECT? _lock;
        string _lockKind;

        public bool IsLocked => _lock != null;

        public MouseManager()
        {
            _proc = HookProc;
            _clipTimer.Tick += (s, e) =>
            {
                // Windows releases cursor clipping on some events (focus changes); keep it applied.
                if (_lock is RECT r) Win32.ClipCursor(ref r);
            };
        }

        public void Configure(MouseSettings s)
        {
            _settings = s;
            RefreshMonitors();
            bool needHook = s.WrapHorizontal || s.WrapVertical || s.PreventSnagging;
            if (needHook && _hook == IntPtr.Zero)
                _hook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _proc, Win32.GetModuleHandle(null), 0);
            else if (!needHook && _hook != IntPtr.Zero)
            {
                Win32.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        public void RefreshMonitors() => _monitors = Monitors.GetAll();

        void SetLock(RECT? r, string kind)
        {
            _lock = r;
            _lockKind = kind;
            if (r is RECT rect) { Win32.ClipCursor(ref rect); _clipTimer.Start(); }
            else { Win32.ClipCursor(IntPtr.Zero); _clipTimer.Stop(); }
        }

        public void ToggleLock()
        {
            if (_lock != null) { SetLock(null, null); return; }
            var m = Monitors.FromCursor();
            if (m != null) SetLock(m.Bounds, "monitor");
        }

        public void ToggleLockToWindow(IntPtr h)
        {
            if (_lock != null) { SetLock(null, null); return; }
            if (h != IntPtr.Zero) SetLock(WindowUtil.GetFrame(h), "window");
        }

        public void MoveToNextMonitor()
        {
            var all = Monitors.GetAll();
            if (all.Count < 2) return;
            var next = Monitors.Next(Monitors.FromCursor(all), all, +1);
            if (_lock != null) SetLock(null, null);
            Win32.SetCursorPos(next.Bounds.Left + next.Bounds.Width / 2, next.Bounds.Top + next.Bounds.Height / 2);
        }

        public void MoveToPrimaryMonitor()
        {
            var m = Monitors.GetAll().FirstOrDefault(x => x.IsPrimary);
            if (m == null) return;
            if (_lock != null) SetLock(null, null);
            Win32.SetCursorPos(m.Bounds.Left + m.Bounds.Width / 2, m.Bounds.Top + m.Bounds.Height / 2);
        }

        public static void MoveToWindowCenter(IntPtr h)
        {
            var f = WindowUtil.GetFrame(h);
            Win32.SetCursorPos(f.Left + f.Width / 2, f.Top + f.Height / 2);
        }

        MonitorInfo At(int x, int y) => _monitors.FirstOrDefault(m => m.Bounds.Contains(x, y));

        IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0 && wParam.ToInt32() == Win32.WM_MOUSEMOVE && _settings != null && _lock == null && HandleMove(lParam))
                    return new IntPtr(1); // we moved the cursor ourselves
            }
            catch { }
            return Win32.CallNextHookEx(_hook, code, wParam, lParam);
        }

        bool HandleMove(IntPtr lParam)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if ((info.flags & Win32.LLMHF_INJECTED) != 0) return false; // ignore programmatic moves (including ours)
            var p = info.pt;
            if (At(p.X, p.Y) != null) return false; // still on a screen: nothing to do
            if (ShareManager.ControllingRemote || ShareManager.ClaimsEdge(p.X, p.Y)) return false; // crossing to the other PC

            Win32.GetCursorPos(out var cur);
            var m = At(cur.X, cur.Y);
            if (m == null) return false;
            var b = m.Bounds;
            int dx = p.X < b.Left ? -1 : p.X >= b.Right ? 1 : 0;
            int dy = p.Y < b.Top ? -1 : p.Y >= b.Bottom ? 1 : 0;

            // 1) Unsnag: a monitor sits beyond this edge, just not at this height/width. Hop onto it.
            if (_settings.PreventSnagging)
            {
                if (dx != 0)
                {
                    var n = _monitors.Where(o => o != m && (dx > 0 ? Math.Abs(o.Bounds.Left - b.Right) <= 1 : Math.Abs(o.Bounds.Right - b.Left) <= 1))
                                     .OrderBy(o => Distance(p.Y, o.Bounds.Top, o.Bounds.Bottom)).FirstOrDefault();
                    if (n != null)
                    {
                        Win32.SetCursorPos(dx > 0 ? n.Bounds.Left : n.Bounds.Right - 1, Math.Clamp(p.Y, n.Bounds.Top, n.Bounds.Bottom - 1));
                        return true;
                    }
                }
                if (dy != 0)
                {
                    var n = _monitors.Where(o => o != m && (dy > 0 ? Math.Abs(o.Bounds.Top - b.Bottom) <= 1 : Math.Abs(o.Bounds.Bottom - b.Top) <= 1))
                                     .OrderBy(o => Distance(p.X, o.Bounds.Left, o.Bounds.Right)).FirstOrDefault();
                    if (n != null)
                    {
                        Win32.SetCursorPos(Math.Clamp(p.X, n.Bounds.Left, n.Bounds.Right - 1), dy > 0 ? n.Bounds.Top : n.Bounds.Bottom - 1);
                        return true;
                    }
                }
            }

            // 2) Wrap: nothing beyond this edge at all. Come back on the far side. Not while dragging.
            if ((Win32.GetAsyncKeyState(Win32.VK_LBUTTON) & 0x8000) != 0) return false;
            if (_settings.WrapHorizontal && dx != 0)
            {
                var row = _monitors.Where(o => cur.Y >= o.Bounds.Top && cur.Y < o.Bounds.Bottom).ToList();
                if (row.Count > 0)
                {
                    Win32.SetCursorPos(dx < 0 ? row.Max(o => o.Bounds.Right) - 2 : row.Min(o => o.Bounds.Left) + 1, cur.Y);
                    return true;
                }
            }
            if (_settings.WrapVertical && dy != 0)
            {
                var col = _monitors.Where(o => cur.X >= o.Bounds.Left && cur.X < o.Bounds.Right).ToList();
                if (col.Count > 0)
                {
                    Win32.SetCursorPos(cur.X, dy < 0 ? col.Max(o => o.Bounds.Bottom) - 2 : col.Min(o => o.Bounds.Top) + 1);
                    return true;
                }
            }
            return false;
        }

        static int Distance(int v, int lo, int hi) => v < lo ? lo - v : v >= hi ? v - hi + 1 : 0;

        public void Dispose()
        {
            if (_hook != IntPtr.Zero) { Win32.UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
            if (_lock != null) SetLock(null, null);
        }
    }
}
