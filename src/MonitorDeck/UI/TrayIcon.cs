using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonitorDeck.Core;
using WinForms = System.Windows.Forms;

namespace MonitorDeck.UI
{
    /// <summary>The notification-area icon and its menu.</summary>
    public sealed class TrayIcon : IDisposable
    {
        readonly Engine _engine;
        readonly WinForms.NotifyIcon _icon;
        System.Windows.Controls.ContextMenu _menu;

        public TrayIcon(Engine engine)
        {
            _engine = engine;
            _icon = new WinForms.NotifyIcon
            {
                Icon = AppIcon.Create(),
                Text = "MonitorDeck",
                Visible = true,
            };
            _icon.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) _engine.ShowSettings(); };
            _icon.MouseUp += (s, e) => { if (e.Button == WinForms.MouseButtons.Right) ShowMenu(); };
        }

        void ShowMenu()
        {
            if (_menu?.IsOpen == true) { _menu.IsOpen = false; return; }
            var version = typeof(TrayIcon).Assembly.GetName().Version;
            _menu = Menus.New(Menus.Header(AppIcon.CreateImageSource(32), "MonitorDeck", $"Version {version.Major}.{version.Minor}.{version.Build}"));
            var m = _menu.Items;

            m.Add(Menus.Item("Open settings", Menus.Home, () => _engine.ShowSettings()));
            m.Add(Menus.Line());

            var layouts = Menus.Submenu("Window layouts", Menus.Layouts);
            layouts.Items.Add(Menus.Item($"Save as \"{Engine.QuickLayoutName}\"", Menus.Save, () => _engine.SaveWindowLayout(null)));
            if (_engine.Settings.WindowProfiles.Count > 0) layouts.Items.Add(Menus.Line());
            foreach (var p in _engine.Settings.WindowProfiles.ToList())
            {
                var name = p.Name;
                layouts.Items.Add(Menus.Item("Restore " + name, Menus.Undo, () => _engine.RestoreWindowLayout(name)));
            }
            m.Add(layouts);

            var displays = Menus.Submenu("Display profiles", Menus.Display);
            displays.IsEnabled = _engine.Settings.DisplayProfiles.Count > 0;
            foreach (var p in _engine.Settings.DisplayProfiles.ToList())
            {
                var name = p.Name;
                displays.Items.Add(Menus.Item(name, Menus.Monitor, () => _engine.ApplyDisplayProfile(name)));
            }
            if (displays.Items.Count == 0) displays.Items.Add(new System.Windows.Controls.MenuItem { Header = "None saved", IsEnabled = false });
            m.Add(displays);

            if (_engine.Settings.Pro.Scenes.Count > 0)
            {
                var scenes = Menus.Submenu("Scenes", "");
                foreach (var sc in _engine.Settings.Pro.Scenes.ToList())
                {
                    var name = sc.Name;
                    scenes.Items.Add(Menus.Item(name, "", () => _engine.Scenes.Apply(name)));
                }
                m.Add(scenes);
            }

            var tools = Menus.Submenu("Screen tools", "");
            tools.Items.Add(Menus.Item("Screenshot", "", () => ScreenTools.Start(_engine, ScreenTools.Mode.Screenshot), "Ctrl+Alt+Shift+S"));
            tools.Items.Add(Menus.Item("Copy text from screen", "", () => ScreenTools.Start(_engine, ScreenTools.Mode.TextGrab), "Ctrl+Alt+Shift+T"));
            tools.Items.Add(Menus.Item("Record a GIF", "", () => ScreenTools.Start(_engine, ScreenTools.Mode.Gif)));
            tools.Items.Add(Menus.Item("Color picker", "", () => ZoomLens.Open(true), "Ctrl+Alt+Shift+C"));
            tools.Items.Add(Menus.Item("Magnifier", "", () => ZoomLens.Open(false)));
            tools.Items.Add(Menus.Item("Ruler", "", ScreenRuler.Open));
            m.Add(tools);
            m.Add(Menus.Toggle("Focus mode", "", _engine.Focus.IsRunning, () => _engine.Focus.Toggle()));
            m.Add(Menus.Toggle("Night light", "", _engine.NightLight.IsOn, () => _engine.NightLight.Toggle()));

            var widgets = Menus.Submenu("Add a desktop widget", "");
            foreach (var type in Core.WidgetConfig.Types)
            {
                var t = type;
                widgets.Items.Add(Menus.Item(t, null, () => _engine.Widgets.Add(t)));
            }
            m.Add(widgets);

            var wallpaper = Menus.Item("Next wallpaper", Menus.Picture, () => _engine.Wallpaper.Apply(true));
            wallpaper.IsEnabled = _engine.Settings.Wallpaper.Enabled;
            m.Add(wallpaper);
            m.Add(Menus.Item("Identify monitors", Menus.Info, () => _engine.IdentifyMonitors()));
            m.Add(Menus.Line());
            m.Add(Menus.Toggle("Monitor fading", Menus.Brightness, _engine.Fader.IsOn, () => _engine.Fader.Toggle()));
            m.Add(Menus.Toggle("Lock mouse to this monitor", Menus.Lock, _engine.Mouse.IsLocked, () => _engine.Mouse.ToggleLock()));
            m.Add(Menus.Toggle("MonitorDeck taskbars", Menus.Hide, _engine.Taskbars.IsActive, () =>
            {
                if (_engine.Settings.Taskbar.Enabled) _engine.ToggleTaskbars();
                else _engine.ShowSettings("PageTaskbars");
            }));
            m.Add(Menus.Line());
            m.Add(Menus.Danger("Exit MonitorDeck", Menus.Power, () => _engine.Exit()));

            Menus.ShowAtCursor(_menu);
        }

        public void Notify(string text)
        {
            _icon.ShowBalloonTip(2500, "MonitorDeck", text, WinForms.ToolTipIcon.None);
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            if (_menu != null) _menu.IsOpen = false;
        }
    }

}
