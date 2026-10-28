using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Remembers where each app's window was when it closed and puts it back there the next time the app
    /// opens its first window (same monitor, position, size, and whether it was maximized).
    /// </summary>
    public sealed class WindowMemory
    {
        readonly Engine _engine;
        readonly Dictionary<IntPtr, (string Process, RememberedPlace Place)> _live = new Dictionary<IntPtr, (string, RememberedPlace)>();
        readonly DispatcherTimer _sample = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        readonly DispatcherTimer _save = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        WindowMemorySettings _s;

        public WindowMemory(Engine engine)
        {
            _engine = engine;
            _sample.Tick += (s, e) => Remember(Win32.GetForegroundWindow());
            _save.Tick += (s, e) => { _save.Stop(); _engine.Save(); };
        }

        public void Configure(WindowMemorySettings s)
        {
            _s = s;
            if (s.Enabled) _sample.Start(); else { _sample.Stop(); _live.Clear(); }
        }

        bool Excluded(string process) =>
            string.IsNullOrEmpty(process) || (_s.ExcludedProcesses ?? "").Split(',', ';').Any(p => string.Equals(p.Trim(), process, StringComparison.OrdinalIgnoreCase));

        /// <summary>Notes where a window is right now (called on focus, move and every few seconds).</summary>
        public void Remember(IntPtr h)
        {
            if (_s?.Enabled != true || !WindowUtil.IsAppWindow(h) || WindowUtil.IsOwn(h) || Win32.IsIconic(h)) return;
            var proc = WindowUtil.GetProcessName(h);
            if (Excluded(proc)) return;
            var place = new RememberedPlace { Maximized = Win32.IsZoomed(h) };
            var r = place.Maximized ? Monitors.FromWindow(h).WorkArea : WindowUtil.GetFrame(h);
            place.Left = r.Left; place.Top = r.Top; place.Right = r.Right; place.Bottom = r.Bottom;
            _live[h] = (proc, place);
        }

        /// <summary>A window closed: keep its last place for next time.</summary>
        public void OnDestroyed(IntPtr h)
        {
            if (_s?.Enabled != true || !_live.TryGetValue(h, out var info)) return;
            _live.Remove(h);
            _s.Places[info.Process] = info.Place;
            _save.Stop();
            _save.Start();
        }

        /// <summary>A window appeared: if it's the app's first window, put it where it was last time.</summary>
        public void OnShown(IntPtr h)
        {
            if (_s?.Enabled != true) return;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (!WindowUtil.IsAppWindow(h) || WindowUtil.IsOwn(h)) return;
                var proc = WindowUtil.GetProcessName(h);
                if (Excluded(proc) || !_s.Places.TryGetValue(proc, out var place)) return;
                // Only the first window, so opening a second document doesn't stack on the first.
                if (WindowUtil.GetAppWindows(false).Count(w => w != h && WindowUtil.GetProcessName(w) == proc) > 0) return;
                var r = new RECT(place.Left, place.Top, place.Right, place.Bottom);
                if (r.Width < 80 || r.Height < 60 || !Monitors.GetAll().Any(m => m.Bounds.Contains(r.Left + r.Width / 2, r.Top + 20))) return;
                if (Win32.IsZoomed(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
                WindowUtil.SetFrame(h, r);
                if (place.Maximized) Win32.ShowWindow(h, Win32.SW_MAXIMIZE);
                Remember(h);
            };
            t.Start();
        }

        public void Forget(string process)
        {
            if (_s?.Places.Remove(process) == true) _engine.Save();
        }
    }
}
