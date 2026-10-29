using System;
using System.Collections.Generic;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Listens to system-wide window events (focus changes, moves, new windows...).
    /// Callbacks arrive on the UI thread because the hooks are out-of-context.
    /// </summary>
    public sealed class WinEventWatcher : IDisposable
    {
        readonly WinEventProc _proc;
        readonly List<IntPtr> _hooks = new List<IntPtr>();
        IntPtr _locationHook;

        public event Action<IntPtr> Foreground;
        public event Action<IntPtr> MoveSizeStart;
        public event Action<IntPtr> MoveSizeEnd;
        public event Action<IntPtr> MinimizeChanged;
        /// <summary>A window has just started minimizing (before MinimizeChanged).</summary>
        public event Action<IntPtr> MinimizeStart;
        public event Action<IntPtr> Shown;
        public event Action<IntPtr> Hidden;
        public event Action<IntPtr> Destroyed;
        public event Action<IntPtr> NameChanged;
        public event Action<IntPtr> LocationChanged;
        /// <summary>One of MonitorDeck's own windows hid or closed (the hooks above skip our own windows).</summary>
        public event Action<IntPtr> OwnGone;
        readonly WinEventProc _ownProc;

        public WinEventWatcher()
        {
            _proc = Callback; // keep the delegate alive for the lifetime of the hooks
            Hook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, false);
            Hook(Win32.EVENT_SYSTEM_MOVESIZESTART, Win32.EVENT_SYSTEM_MOVESIZEEND, false);
            Hook(Win32.EVENT_SYSTEM_MINIMIZESTART, Win32.EVENT_SYSTEM_MINIMIZEEND, false);
            Hook(Win32.EVENT_OBJECT_DESTROY, Win32.EVENT_OBJECT_HIDE, true);
            Hook(Win32.EVENT_OBJECT_NAMECHANGE, Win32.EVENT_OBJECT_NAMECHANGE, true);
            Hook(Win32.EVENT_OBJECT_CLOAKED, Win32.EVENT_OBJECT_UNCLOAKED, true);
            // Our own windows closing or hiding, so effects can play on MonitorDeck's windows too.
            _ownProc = (hook, evt, hwnd, idObject, idChild, thread, time) => { if (hwnd != IntPtr.Zero && idObject == 0 && idChild == 0 && evt != Win32.EVENT_OBJECT_SHOW) try { OwnGone?.Invoke(hwnd); } catch (Exception ex) { Log.Error(ex, "Own window gone"); } };
            var own = Win32.SetWinEventHook(Win32.EVENT_OBJECT_DESTROY, Win32.EVENT_OBJECT_HIDE, IntPtr.Zero, _ownProc, (uint)Environment.ProcessId, 0, Win32.WINEVENT_OUTOFCONTEXT);
            if (own != IntPtr.Zero) _hooks.Add(own);
        }

        void Hook(uint min, uint max, bool skipOwn)
        {
            var h = Win32.SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0,
                Win32.WINEVENT_OUTOFCONTEXT | (skipOwn ? Win32.WINEVENT_SKIPOWNPROCESS : 0));
            if (h != IntPtr.Zero) _hooks.Add(h);
        }

        /// <summary>Location events are very chatty, so they are only hooked while something needs them.</summary>
        public void SetLocationTracking(bool on)
        {
            if (on && _locationHook == IntPtr.Zero)
                _locationHook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_LOCATIONCHANGE, Win32.EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _proc, 0, 0,
                    Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
            else if (!on && _locationHook != IntPtr.Zero)
            {
                Win32.UnhookWinEvent(_locationHook);
                _locationHook = IntPtr.Zero;
            }
        }

        void Callback(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                switch (evt)
                {
                    case Win32.EVENT_SYSTEM_FOREGROUND: Foreground?.Invoke(hwnd); return;
                    case Win32.EVENT_SYSTEM_MOVESIZESTART: MoveSizeStart?.Invoke(hwnd); return;
                    case Win32.EVENT_SYSTEM_MOVESIZEEND: MoveSizeEnd?.Invoke(hwnd); return;
                    case Win32.EVENT_SYSTEM_MINIMIZESTART: MinimizeStart?.Invoke(hwnd); MinimizeChanged?.Invoke(hwnd); return;
                    case Win32.EVENT_SYSTEM_MINIMIZEEND: MinimizeChanged?.Invoke(hwnd); return;
                }

                // Object events: only care about whole windows, not their parts.
                if (idObject != 0 || idChild != 0) return;
                switch (evt)
                {
                    case Win32.EVENT_OBJECT_SHOW:
                    case Win32.EVENT_OBJECT_UNCLOAKED: Shown?.Invoke(hwnd); break;
                    case Win32.EVENT_OBJECT_HIDE:
                    case Win32.EVENT_OBJECT_CLOAKED: Hidden?.Invoke(hwnd); break;
                    case Win32.EVENT_OBJECT_DESTROY: Destroyed?.Invoke(hwnd); break;
                    case Win32.EVENT_OBJECT_NAMECHANGE: NameChanged?.Invoke(hwnd); break;
                    case Win32.EVENT_OBJECT_LOCATIONCHANGE: LocationChanged?.Invoke(hwnd); break;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "WinEvent " + evt.ToString("X"));
            }
        }

        public void Dispose()
        {
            SetLocationTracking(false);
            foreach (var h in _hooks) Win32.UnhookWinEvent(h);
            _hooks.Clear();
        }
    }
}
