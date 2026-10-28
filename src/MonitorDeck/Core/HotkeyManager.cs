using System;
using System.Collections.Generic;
using System.Windows.Interop;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>Registers system-wide hotkeys on a hidden message window.</summary>
    public sealed class HotkeyManager : IDisposable
    {
        readonly HwndSource _source;
        readonly Dictionary<int, HotkeyBinding> _registered = new Dictionary<int, HotkeyBinding>();
        int _nextId = 1;

        public event Action<HotkeyBinding> Pressed;

        public HotkeyManager()
        {
            var p = new HwndSourceParameters("MonitorDeck.Hotkeys")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ParentWindow = new IntPtr(-3), // HWND_MESSAGE: invisible, message-only window
            };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
        }

        /// <summary>Registers the enabled bindings. Returns the ones Windows refused (already taken).</summary>
        public List<string> Register(IEnumerable<HotkeyBinding> bindings)
        {
            UnregisterAll();
            var failed = new List<string>();
            foreach (var b in bindings)
            {
                if (!b.Enabled || b.Key == 0 || string.IsNullOrEmpty(b.ActionId)) continue;
                int id = _nextId++;
                if (Win32.RegisterHotKey(_source.Handle, id, b.Modifiers | Win32.MOD_NOREPEAT, b.Key))
                    _registered[id] = b;
                else
                    failed.Add(b.Display);
            }
            return failed;
        }

        public void UnregisterAll()
        {
            foreach (var id in _registered.Keys) Win32.UnregisterHotKey(_source.Handle, id);
            _registered.Clear();
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32.WM_HOTKEY && _registered.TryGetValue(wParam.ToInt32(), out var b))
            {
                handled = true;
                Pressed?.Invoke(b);
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            UnregisterAll();
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }
    }
}
