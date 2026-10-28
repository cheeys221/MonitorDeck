using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Applies a scene: everything it lists, in a sensible order. Things set to "Leave as is" aren't touched.
    /// Scenes can run from a hotkey, the tray menu, the command palette, or a trigger (e.g. when a game starts).
    /// </summary>
    public sealed class SceneManager
    {
        readonly Engine _e;
        public string LastScene { get; private set; } = "";

        public SceneManager(Engine e) { _e = e; }

        public SceneConfig Find(string name) =>
            _e.Settings.Pro.Scenes.FirstOrDefault(s => string.Equals(s.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

        public void Apply(string name)
        {
            var s = Find(name);
            if (s == null) { Log.Info("No scene named " + name); return; }
            Apply(s);
        }

        public void Apply(SceneConfig s)
        {
            LastScene = s.Name;
            try
            {
                if (s.MinimizeOthers)
                    foreach (var h in WindowUtil.GetAppWindows(false)) if (!Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_SHOWMINNOACTIVE);

                // Appearance first, so apps open into the new look.
                if (s.Theme == "Light") WindowsTheme.Set(true);
                else if (s.Theme == "Dark") WindowsTheme.Set(false);
                if (!string.IsNullOrWhiteSpace(s.Wallpaper) && System.IO.File.Exists(s.Wallpaper)) WallpaperManager.SetImageEverywhere(s.Wallpaper);
                if (!string.IsNullOrWhiteSpace(s.WidgetPage)) _e.Widgets.ShowPage(s.WidgetPage);
                if (s.Fading == "On" && !_e.Fader.IsOn) _e.Fader.Toggle();
                else if (s.Fading == "Off" && _e.Fader.IsOn) _e.Fader.Toggle();
                if (s.Brightness >= 0)
                {
                    int b = Math.Clamp(s.Brightness, 0, 100);
                    Task.Run(() => { foreach (var sc in Brightness.Read().Where(x => x.Supported)) Brightness.Set(sc, b); });
                }
                if (!string.IsNullOrWhiteSpace(s.PowerPlan)) { var plan = s.PowerPlan; Task.Run(() => PowerPlans.Activate(plan)); }
                if (!string.IsNullOrWhiteSpace(s.AudioDevice)) AudioCenter.SetDefaultByName(s.AudioDevice);
                if (s.FocusMode == "On") _e.Focus.Start();
                else if (s.FocusMode == "Off") _e.Focus.Stop();

                // Then open apps, and finally put windows in place (give the apps a moment to open).
                foreach (var app in s.Apps) Shell.Open(app);
                if (!string.IsNullOrWhiteSpace(s.WindowLayout))
                {
                    var layout = s.WindowLayout;
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(s.Apps.Count > 0 ? 4 : 0.2) };
                    t.Tick += (o, e) => { t.Stop(); _e.RestoreWindowLayout(layout); };
                    t.Start();
                }
                _e.Notify($"Scene \"{s.Name}\" applied.");
            }
            catch (Exception ex) { Log.Error(ex, "Scene " + s.Name); }
        }
    }
}
