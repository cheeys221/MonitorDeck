using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MonitorDeck.Core
{
    // ======================= Power plans =======================

    /// <summary>Windows power plans (Balanced, High performance, ...), through Windows' own powercfg tool.</summary>
    public static class PowerPlans
    {
        public sealed class Plan { public Guid Id; public string Name; public bool Active; public override string ToString() => Name; }

        static string Run(string args)
        {
            var psi = new ProcessStartInfo("powercfg.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
            using var p = Process.Start(psi);
            string text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return text;
        }

        public static List<Plan> List()
        {
            var list = new List<Plan>();
            try
            {
                foreach (Match m in Regex.Matches(Run("/list"), @"([0-9a-fA-F\-]{36})\s+\(([^)]+)\)(\s*\*)?"))
                    list.Add(new Plan { Id = Guid.Parse(m.Groups[1].Value), Name = m.Groups[2].Value.Trim(), Active = m.Groups[3].Success });
            }
            catch (Exception ex) { Log.Error(ex, "Power plans"); }
            return list;
        }

        public static string ActiveName() => List().FirstOrDefault(p => p.Active)?.Name ?? "";

        public static void Activate(string name)
        {
            var plan = List().FirstOrDefault(p => string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (plan == null) return;
            try { Run("/setactive " + plan.Id); } catch (Exception ex) { Log.Error(ex, "Set power plan"); }
        }

        /// <summary>Switches to the next plan in the list (for a hotkey).</summary>
        public static string Cycle()
        {
            var list = List();
            if (list.Count == 0) return "";
            int i = list.FindIndex(p => p.Active);
            var next = list[(i + 1) % list.Count];
            Activate(next.Name);
            return next.Name;
        }
    }

    /// <summary>Picks a power plan automatically when the laptop goes on or off battery.</summary>
    public sealed class PowerAutoSwitch
    {
        PowerSettings _s;
        bool _hooked;

        public void Configure(PowerSettings s)
        {
            _s = s;
            if (!_hooked)
            {
                _hooked = true;
                SystemEvents.PowerModeChanged += (o, e) => { if (e.Mode == PowerModes.StatusChange) Apply(); };
            }
            Apply();
        }

        void Apply()
        {
            if (_s?.AutoSwitch != true) return;
            bool battery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
            string plan = battery ? _s.OnBattery : _s.PluggedIn;
            if (!string.IsNullOrWhiteSpace(plan) && !string.Equals(plan, PowerPlans.ActiveName(), StringComparison.OrdinalIgnoreCase))
                Task.Run(() => PowerPlans.Activate(plan));
        }
    }

    // ======================= Windows light / dark =======================

    public static class WindowsTheme
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);

        public static bool AppsLight
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("AppsUseLightTheme") is int v && v == 1; }
        }

        /// <summary>Switches Windows (and/or apps) to light or dark, like Settings › Personalization › Colors.</summary>
        public static void Set(bool light, bool apps = true, bool system = true)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (apps) k.SetValue("AppsUseLightTheme", light ? 1 : 0, RegistryValueKind.DWord);
                    if (system) k.SetValue("SystemUsesLightTheme", light ? 1 : 0, RegistryValueKind.DWord);
                }
                // Tell running apps (and Explorer) the colors changed.
                SendMessageTimeout(new IntPtr(0xFFFF), 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "ImmersiveColorSet", 0x2, 2000, out _);
            }
            catch (Exception ex) { Log.Error(ex, "Set Windows theme"); }
        }

        public static void Toggle() => Set(!AppsLight);
    }

    /// <summary>Switches light/dark (and wallpaper) at the times you pick.</summary>
    public sealed class ThemeScheduler
    {
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        ThemeScheduleSettings _s;
        bool? _applied;

        public ThemeScheduler() { _timer.Tick += (o, e) => Check(); }

        public void Configure(ThemeScheduleSettings s)
        {
            _s = s;
            _applied = null;
            if (s.Enabled) { _timer.Start(); Check(); } else _timer.Stop();
        }

        internal static TimeSpan ParseTime(string s, TimeSpan fallback) =>
            TimeSpan.TryParse(s, out var t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1) ? t : fallback;

        void Check()
        {
            if (_s?.Enabled != true) return;
            var now = DateTime.Now.TimeOfDay;
            var light = ParseTime(_s.LightAt, new TimeSpan(7, 0, 0));
            var dark = ParseTime(_s.DarkAt, new TimeSpan(19, 30, 0));
            bool isLight = light < dark ? now >= light && now < dark : !(now >= dark && now < light);
            if (_applied == isLight) return;
            _applied = isLight;
            WindowsTheme.Set(isLight, _s.SwitchApps, _s.SwitchSystem);
            var wall = isLight ? _s.LightWallpaper : _s.DarkWallpaper;
            if (!string.IsNullOrWhiteSpace(wall) && System.IO.File.Exists(wall)) WallpaperManager.SetImageEverywhere(wall);
        }
    }

    // ======================= Quick toggles =======================

    /// <summary>Wi-Fi and Bluetooth on/off (through Windows' radio controls).</summary>
    public static class Radios
    {
        public static async Task<bool?> GetAsync(Windows.Devices.Radios.RadioKind kind)
        {
            try
            {
                var radios = await Windows.Devices.Radios.Radio.GetRadiosAsync();
                var r = radios.FirstOrDefault(x => x.Kind == kind);
                return r == null ? null : r.State == Windows.Devices.Radios.RadioState.On;
            }
            catch { return null; }
        }

        public static async Task<bool> SetAsync(Windows.Devices.Radios.RadioKind kind, bool on)
        {
            try
            {
                await Windows.Devices.Radios.Radio.RequestAccessAsync();
                var radios = await Windows.Devices.Radios.Radio.GetRadiosAsync();
                bool any = false;
                foreach (var r in radios.Where(x => x.Kind == kind))
                {
                    await r.SetStateAsync(on ? Windows.Devices.Radios.RadioState.On : Windows.Devices.Radios.RadioState.Off);
                    any = true;
                }
                return any;
            }
            catch (Exception ex) { Log.Error(ex, "Radio " + kind); return false; }
        }

        public static async void Toggle(Windows.Devices.Radios.RadioKind kind)
        {
            var now = await GetAsync(kind);
            if (now != null) await SetAsync(kind, !now.Value);
        }
    }
}
