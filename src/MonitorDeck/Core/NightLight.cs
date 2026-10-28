using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Warmer (less blue) screen colors, per monitor, on a schedule or all day. Works by adjusting each
    /// monitor's color curve, so it also affects screenshots taken by other apps. Turning it off restores
    /// the normal colors.
    /// </summary>
    public sealed class NightLight : IDisposable
    {
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDC(string driver, string device, string output, IntPtr init);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);

        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        NightLightSettings _s;
        bool? _manual;
        readonly HashSet<string> _warmed = new HashSet<string>();

        /// <summary>True while the warm colors are showing.</summary>
        public bool IsOn { get; private set; }

        public NightLight() { _timer.Tick += (s, e) => Update(); }

        public void Configure(NightLightSettings s)
        {
            _s = s;
            _manual = null;
            if (s.Enabled) _timer.Start(); else _timer.Stop();
            Update(force: true);
        }

        /// <summary>Quick toggle (until the schedule next changes).</summary>
        public void Toggle()
        {
            _manual = !IsOn;
            Update(force: true);
        }

        bool Scheduled()
        {
            if (_s?.Enabled != true) return false;
            if (_s.AllDay) return true;
            var now = DateTime.Now.TimeOfDay;
            var from = ThemeScheduler.ParseTime(_s.From, new TimeSpan(20, 30, 0));
            var to = ThemeScheduler.ParseTime(_s.To, new TimeSpan(7, 0, 0));
            return from <= to ? now >= from && now < to : now >= from || now < to;
        }

        bool _lastScheduled;

        void Update(bool force = false)
        {
            bool scheduled = Scheduled();
            if (scheduled != _lastScheduled) { _lastScheduled = scheduled; _manual = null; force = true; } // schedule changed: drop the manual override
            bool on = _manual ?? scheduled;
            if (!force && on == IsOn) return;
            IsOn = on;
            foreach (var m in Monitors.GetAll())
            {
                int warmth = on ? (_s.MonitorWarmth.TryGetValue(m.DeviceName ?? "", out var w) ? w : _s.Warmth) : 0;
                Apply(m.DeviceName, warmth);
            }
        }

        void Apply(string device, int warmth)
        {
            warmth = Math.Clamp(warmth, 0, 100);
            if (warmth == 0 && !_warmed.Contains(device)) return; // never touched: leave it alone
            // Less blue and a little less green = warmer. (Windows limits how far the curve may go.)
            double r = 1.0, g = 1.0 - 0.22 * warmth / 100, b = 1.0 - 0.5 * warmth / 100;
            var ramp = new ushort[3 * 256];
            for (int i = 0; i < 256; i++)
            {
                ramp[i] = (ushort)Math.Min(65535, i * 256 * r);
                ramp[256 + i] = (ushort)Math.Min(65535, i * 256 * g);
                ramp[512 + i] = (ushort)Math.Min(65535, i * 256 * b);
            }
            var dc = CreateDC("DISPLAY", device, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return;
            try { if (SetDeviceGammaRamp(dc, ramp)) { if (warmth > 0) _warmed.Add(device); else _warmed.Remove(device); } }
            finally { DeleteDC(dc); }
        }

        public void Dispose()
        {
            _timer.Stop();
            foreach (var d in new List<string>(_warmed)) Apply(d, 0);
            IsOn = false;
        }
    }
}
