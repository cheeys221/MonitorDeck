using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace MonitorDeck.Core
{
    /// <summary>Something a hotkey, trigger, tray menu or title bar button can run.</summary>
    public sealed class AppAction
    {
        public AppAction(string id, string category, string name, Action<IntPtr, string> run, bool needsWindow, string argumentHint = null)
        {
            Id = id; Category = category; Name = name; Run = run; NeedsWindow = needsWindow; ArgumentHint = argumentHint;
        }

        public string Id { get; }
        public string Category { get; }
        public string Name { get; }
        public bool NeedsWindow { get; }
        public string ArgumentHint { get; }
        public Action<IntPtr, string> Run { get; }
        public string DisplayName => $"{Category}: {Name}";
        public override string ToString() => DisplayName;
    }

    public sealed class ActionCatalog
    {
        readonly Dictionary<string, AppAction> _byId;
        public IReadOnlyList<AppAction> All { get; }

        public ActionCatalog(Engine e)
        {
            var l = new List<AppAction>();
            void W(string id, string name, Action<IntPtr> run) => l.Add(new AppAction(id, "Window", name, (h, _) => run(h), true));
            void G(string id, string category, string name, Action<string> run, string hint = null) =>
                l.Add(new AppAction(id, category, name, (_, arg) => run(arg), false, hint));

            W("win.next-monitor", "Move to next monitor", WindowOps.MoveToNextMonitor);
            W("win.prev-monitor", "Move to previous monitor", WindowOps.MoveToPreviousMonitor);
            W("win.next-monitor-max", "Move to next monitor and maximize", WindowOps.MoveToNextMonitorAndMaximize);
            W("win.primary-monitor", "Move to main monitor", WindowOps.MoveToPrimaryMonitor);
            for (int i = 1; i <= 6; i++)
            {
                int n = i;
                W($"win.monitor-{n}", $"Move to monitor {n}", h => WindowOps.MoveToMonitorNumber(h, n));
            }
            W("win.span", "Span across all monitors (toggle)", WindowOps.ToggleSpan);
            W("win.maximize-toggle", "Maximize / restore", WindowOps.ToggleMaximize);
            W("win.minimize", "Minimize", WindowOps.Minimize);
            W("win.close", "Close", WindowOps.Close);
            W("win.center", "Center on monitor", WindowOps.Center);
            W("win.topmost", "Always on top (toggle)", WindowOps.ToggleTopmost);
            W("win.transparency", "Cycle transparency", WindowOps.CycleTransparency);
            W("win.left-half", "Snap to left half", h => WindowOps.SnapFraction(h, 0, 0, 0.5, 1));
            W("win.right-half", "Snap to right half", h => WindowOps.SnapFraction(h, 0.5, 0, 0.5, 1));
            W("win.top-half", "Snap to top half", h => WindowOps.SnapFraction(h, 0, 0, 1, 0.5));
            W("win.bottom-half", "Snap to bottom half", h => WindowOps.SnapFraction(h, 0, 0.5, 1, 0.5));
            W("win.top-left", "Snap to top-left quarter", h => WindowOps.SnapFraction(h, 0, 0, 0.5, 0.5));
            W("win.top-right", "Snap to top-right quarter", h => WindowOps.SnapFraction(h, 0.5, 0, 0.5, 0.5));
            W("win.bottom-left", "Snap to bottom-left quarter", h => WindowOps.SnapFraction(h, 0, 0.5, 0.5, 0.5));
            W("win.bottom-right", "Snap to bottom-right quarter", h => WindowOps.SnapFraction(h, 0.5, 0.5, 0.5, 0.5));
            W("win.left-third", "Snap to left third", h => WindowOps.SnapFraction(h, 0, 0, 1 / 3.0, 1));
            W("win.middle-third", "Snap to middle third", h => WindowOps.SnapFraction(h, 1 / 3.0, 0, 1 / 3.0, 1));
            W("win.right-third", "Snap to right third", h => WindowOps.SnapFraction(h, 2 / 3.0, 0, 1 / 3.0, 1));
            W("win.left-two-thirds", "Snap to left two-thirds", h => WindowOps.SnapFraction(h, 0, 0, 2 / 3.0, 1));
            W("win.right-two-thirds", "Snap to right two-thirds", h => WindowOps.SnapFraction(h, 1 / 3.0, 0, 2 / 3.0, 1));
            W("win.almost-maximize", "Almost maximize (90%)", h => WindowOps.SnapFraction(h, 0.05, 0.05, 0.9, 0.9));
            W("win.minimize-others", "Minimize other windows on this monitor", WindowOps.MinimizeOthersOnMonitor);
            W("win.rollup", "Roll up to title bar (toggle)", WindowOps.ToggleRollup);
            W("win.send-back", "Send to back", WindowOps.SendToBack);
            l.Add(new AppAction("win.set-position", "Window", "Set position and size", WindowOps.SetPosition, true, "x, y, width, height (pixels or %), e.g. 0, 0, 50%, 100%"));
            void W2(string id, string category, string name, Action<IntPtr> run) => l.Add(new AppAction(id, category, name, (h, _) => run(h), true));
            W2("mouse.center-window", "Mouse", "Move cursor to center of active window", MouseManager.MoveToWindowCenter);
            W2("mouse.lock-window", "Mouse", "Lock cursor to active window (toggle)", h => e.Mouse.ToggleLockToWindow(h));

            G("monitor.minimize-all", "Monitor", "Minimize all windows on the mouse's monitor", _ => WindowOps.MinimizeAllOnCursorMonitor());
            G("monitor.gather", "Monitor", "Gather all windows onto the mouse's monitor", _ => WindowOps.GatherAllToCursorMonitor());
            G("monitor.identify", "Monitor", "Identify monitors", _ => e.IdentifyMonitors());
            G("mouse.next-monitor", "Mouse", "Jump cursor to next monitor", _ => e.Mouse.MoveToNextMonitor());
            G("mouse.lock-toggle", "Mouse", "Lock cursor to current monitor (toggle)", _ => e.Mouse.ToggleLock());
            G("mouse.primary", "Mouse", "Jump cursor to main monitor", _ => e.Mouse.MoveToPrimaryMonitor());
            G("fade.toggle", "Fading", "Turn monitor fading on/off", _ => e.Fader.Toggle());
            G("toggle.taskbars", "MonitorDeck", "Turn taskbars on/off", _ => e.ToggleTaskbars());
            G("toggle.snapping", "MonitorDeck", "Turn window snapping on/off", _ => e.ToggleSnapping());
            G("toggle.titlebar", "MonitorDeck", "Turn title bar buttons on/off", _ => e.ToggleTitleBarButtons());
            G("toggle.triggers", "MonitorDeck", "Turn triggers on/off", _ => e.ToggleTriggers());
            G("system.lock", "System", "Lock the computer", _ => Native.Win32.LockWorkStation());
            G("wallpaper.next", "Wallpaper", "Next wallpaper", _ => e.Wallpaper.Apply(true));
            G("wallpaper.reload", "Wallpaper", "Re-apply wallpaper", _ => e.Wallpaper.Apply(false));
            G("profile.window.save", "Layouts", "Save window layout", name => e.SaveWindowLayout(name), "Layout name (blank = Quick layout)");
            G("profile.window.restore", "Layouts", "Restore window layout", name => e.RestoreWindowLayout(name), "Layout name (blank = Quick layout)");
            G("profile.display.apply", "Displays", "Apply display profile", name => e.ApplyDisplayProfile(name), "Display profile name");
            G("run.command", "Launch", "Run a program, file or URL", RunCommand, "e.g. notepad.exe or https://example.com");
            G("app.settings", "MonitorDeck", "Open settings", _ => e.ShowSettings());
            l.Add(new AppAction("palette.open", "MonitorDeck", "Open the command palette", (h, _) => e.OpenCommandPalette(h), false));
            G("start.open", "MonitorDeck", "Open the MonitorDeck Start menu", _ => e.OpenStartMenu());
            G("desktop.next", "Desktops", "Switch to the next virtual desktop", _ => VirtualDesktops.Step(1));
            G("desktop.prev", "Desktops", "Switch to the previous virtual desktop", _ => VirtualDesktops.Step(-1));
            G("desktop.new", "Desktops", "Create a new virtual desktop", _ => VirtualDesktops.Create());
            G("desktop.go", "Desktops", "Switch to desktop number", arg => { if (int.TryParse(arg, out int n)) VirtualDesktops.SwitchTo(n - 1); }, "Desktop number, e.g. 2");
            G("media.playpause", "Media", "Play / pause", _ => MediaControl.PlayPause());
            G("media.next", "Media", "Next track", _ => MediaControl.Next());
            G("media.prev", "Media", "Previous track", _ => MediaControl.Previous());
            G("brightness.up", "Displays", "Brightness up (all monitors)", _ => Brightness.StepAll(10));
            G("brightness.down", "Displays", "Brightness down (all monitors)", _ => Brightness.StepAll(-10));
            G("widgets.next-page", "Widgets", "Next widget page", _ => e.Widgets.NextPage());
            G("widgets.toggle", "Widgets", "Show / hide desktop widgets", _ => e.Widgets.ToggleVisible());
            G("wallpaper.daily", "Wallpaper", "Get today's daily wallpaper", _ => e.WallpaperExtras.RefreshDaily(true));
            G("app.check-updates", "MonitorDeck", "Check for updates", _ => e.Updater.Check(true));

            // Scenes and scripts
            G("scene.apply", "Scenes", "Apply a scene", name => e.Scenes.Apply(name), "Scene name");
            G("script.run", "Scripts", "Run a script", name => Scripts.Run(name), "Script name (file name without the extension)");

            // Windows
            W2("win.pip", "Window", "Picture-in-picture (toggle)", h => UI.PipWindow.Toggle(h, e.Settings.Pro.Windows.PipOpacity));
            W2("win.tab-with-previous", "Window", "Put in a tab group with the previous window", h => e.Tabs.TabWithPrevious(h));
            W2("win.untab", "Window", "Take out of its tab group", h => e.Tabs.Ungroup(h));

            // Sound
            G("audio.next-output", "Sound", "Switch to the next speakers / headphones", _ => { var n = AudioCenter.CycleOutput(); if (n.Length > 0) UI.Toast.Show("", n); });
            G("audio.mic-toggle", "Sound", "Mute / unmute the microphone", _ =>
            {
                var m = AudioCenter.ToggleMic();
                if (m != null) UI.Toast.Show(m.Value ? "" : "", m.Value ? "Microphone muted" : "Microphone on");
            });
            G("audio.open", "Sound", "Open the sound panel", _ => { var f = new UI.AudioFlyout(); f.ShowCentered(Monitors.FromCursor(), 0.3); });

            // System
            G("system.dark-toggle", "System", "Switch Windows between light and dark", _ => WindowsTheme.Toggle());
            G("system.wifi-toggle", "System", "Wi-Fi on / off", _ => Radios.Toggle(Windows.Devices.Radios.RadioKind.WiFi));
            G("system.bluetooth-toggle", "System", "Bluetooth on / off", _ => Radios.Toggle(Windows.Devices.Radios.RadioKind.Bluetooth));
            G("system.power-plan-next", "System", "Switch to the next power plan", _ => { var n = PowerPlans.Cycle(); if (n.Length > 0) UI.Toast.Show("", "Power plan: " + n); });
            G("system.power-plan", "System", "Use a power plan", name => PowerPlans.Activate(name), "Power plan name, e.g. Balanced");
            G("quick.open", "System", "Open quick settings", _ => { var f = new UI.QuickTogglesFlyout(e); f.ShowCentered(Monitors.FromCursor(), 0.3); });
            G("nightlight.toggle", "Displays", "Night light on / off", _ => e.NightLight.Toggle());
            G("monitor.input", "Displays", "Switch a monitor's input", arg =>
            {
                // "2:HDMI 1" = monitor 2 to HDMI 1
                var parts = (arg ?? "").Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int n)) return;
                var mon = Monitors.GetAll().FirstOrDefault(x => x.Number == n);
                var input = Brightness.Inputs.FirstOrDefault(x => string.Equals(x.Name, parts[1].Trim(), StringComparison.OrdinalIgnoreCase));
                if (mon != null && input.Name != null) Brightness.SetInput(mon, input.Code);
            }, "Monitor number and input, e.g. 2:HDMI 1");

            // Focus
            G("focus.toggle", "Focus", "Start / stop focus mode", _ => e.Focus.Toggle());

            // Screen tools
            G("tools.screenshot", "Tools", "Screenshot an area (with markup)", _ => UI.ScreenTools.Start(e, UI.ScreenTools.Mode.Screenshot));
            G("tools.textgrab", "Tools", "Copy text from an area of the screen", _ => UI.ScreenTools.Start(e, UI.ScreenTools.Mode.TextGrab));
            G("tools.gif", "Tools", "Record an area to a GIF", _ => UI.ScreenTools.Start(e, UI.ScreenTools.Mode.Gif));
            G("tools.eyedropper", "Tools", "Pick a color from the screen", _ => UI.ZoomLens.Open(true));
            G("tools.magnifier", "Tools", "Magnifier", _ => UI.ZoomLens.Open(false));
            G("tools.ruler", "Tools", "Measure on screen (ruler)", _ => UI.ScreenRuler.Open());

            // Clipboard
            l.Add(new AppAction("clipboard.open", "Clipboard", "Open clipboard history", (h, _) => e.Clipboard.Open(h), false));
            l.Add(new AppAction("clipboard.paste-plain", "Clipboard", "Paste as plain text", (h, _) => e.Clipboard.PastePlain(WindowUtil.ResolveTarget(h)), false));

            All = l;
            _byId = l.ToDictionary(a => a.Id);
        }

        public AppAction Get(string id) => id != null && _byId.TryGetValue(id, out var a) ? a : null;

        public void Run(string id, string argument, IntPtr hwnd)
        {
            var a = Get(id);
            if (a == null) return;
            if (a.NeedsWindow)
            {
                hwnd = WindowUtil.ResolveTarget(hwnd);
                if (hwnd == IntPtr.Zero) return;
            }
            a.Run(hwnd, argument ?? "");
        }

        static void RunCommand(string arg)
        {
            if (string.IsNullOrWhiteSpace(arg)) return;
            // "start" understands programs, documents, folders and URLs.
            Process.Start(new ProcessStartInfo("cmd.exe", "/c start \"\" " + arg) { CreateNoWindow = true, UseShellExecute = false });
        }
    }
}
