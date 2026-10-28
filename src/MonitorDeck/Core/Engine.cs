using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using MonitorDeck.Native;
using MonitorDeck.UI;

namespace MonitorDeck.Core
{
    /// <summary>Owns every feature and wires them to system events. Lives for the whole app session.</summary>
    public sealed class Engine : IDisposable
    {
        public const string QuickLayoutName = "Quick layout";

        readonly DispatcherTimer _displayChangeDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        TrayIcon _tray;
        MainWindow _main;

        public AppSettings Settings { get; private set; }
        public ActionCatalog Actions { get; }
        public HotkeyManager Hotkeys { get; private set; }
        public WinEventWatcher Events { get; private set; }
        public EdgeSnapper Snapper { get; } = new EdgeSnapper();
        public MonitorFader Fader { get; } = new MonitorFader();
        public WallpaperManager Wallpaper { get; } = new WallpaperManager();
        public MouseManager Mouse { get; } = new MouseManager();
        public TitleBarButtons TitleBar { get; }
        public TaskbarManager Taskbars { get; }
        public UI.Widgets.WidgetManager Widgets { get; }
        public TriggerEngine Triggers { get; }
        public ZoneManager Zones { get; } = new ZoneManager();
        public WindowMemory Memory { get; }
        public UI.AltTabHook AltTab { get; }
        public WallpaperExtrasManager WallpaperExtras { get; }
        public Updater Updater { get; }
        public List<string> LastHotkeyFailures { get; private set; } = new List<string>();

        public Engine()
        {
            Settings = SettingsStore.Load();
            Actions = new ActionCatalog(this);
            TitleBar = new TitleBarButtons(this);
            Taskbars = new TaskbarManager(this);
            Widgets = new UI.Widgets.WidgetManager(this);
            Memory = new WindowMemory(this);
            AltTab = new UI.AltTabHook(this);
            WallpaperExtras = new WallpaperExtrasManager(this);
            Updater = new Updater(this);
            Triggers = new TriggerEngine(this);
            _displayChangeDebounce.Tick += (s, e) => { _displayChangeDebounce.Stop(); OnDisplaysChanged(); };
        }

        public void Start()
        {
            // If a previous run crashed while Windows' taskbars were hidden, bring them back first.
            NativeTaskbars.RecoverAfterCrash();
            Menus.EnableGlass();
            _monitorCount = Monitors.GetAll().Count;

            Hotkeys = new HotkeyManager();
            Hotkeys.Pressed += b => RunAction(b.ActionId, b.Argument, Win32.GetForegroundWindow());

            Events = new WinEventWatcher();
            Events.Foreground += h => Safe(() =>
            {
                Memory.Remember(h);
                WallpaperExtras.OnForeground(h);
                Fader.OnForeground(h);
                TitleBar.OnForeground(h);
                Taskbars.OnForeground(h);
                Triggers.OnFocused(h);
            });
            Events.MoveSizeStart += h => Safe(() => { Zones.OnMoveSizeStart(h); Snapper.OnMoveSizeStart(h); TitleBar.OnMoveSizeStart(h); });
            Events.MoveSizeEnd += h => Safe(() =>
            {
                // A drop into a snap-layout zone wins over edge snapping.
                if (!Zones.OnMoveSizeEnd(h)) Snapper.OnMoveSizeEnd(h);
                Memory.Remember(h);
                TitleBar.OnMoveSizeEnd(h);
                Fader.OnForeground(Win32.GetForegroundWindow());
                Taskbars.RequestRefresh();
            });
            Events.MinimizeChanged += h => Safe(() => { TitleBar.OnForeground(Win32.GetForegroundWindow()); Taskbars.RequestRefresh(); });
            Events.Shown += h => Safe(() => { Taskbars.OnWindowShown(h); Memory.OnShown(h); Triggers.OnShown(h); Taskbars.RequestRefresh(); });
            Events.Hidden += h => Safe(() => Taskbars.RequestRefresh());
            Events.Destroyed += h => Safe(() => { Memory.OnDestroyed(h); Triggers.OnDestroyed(h); Taskbars.RequestRefresh(); });
            Events.NameChanged += h => Safe(() => Taskbars.RequestRefresh());
            Events.LocationChanged += h => Safe(() => { TitleBar.OnLocationChanged(h); Fader.OnLocationChanged(h); });

            _tray = new TrayIcon(this);
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;

            ApplySettings();
            if (Settings.Wallpaper.Enabled) Wallpaper.Apply(false);
            Triggers.OnGlobalEvent(TriggerRule.WhenAppStarts);
        }

        int _monitorCount;

        void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => Safe(() => Triggers.OnGlobalEvent(TriggerRule.WhenUnlocked))));
        }

        static void Safe(Action a)
        {
            try { a(); } catch (Exception ex) { Log.Error(ex, "Event handler"); }
        }

        /// <summary>Pushes the current settings into every feature.</summary>
        public void ApplySettings()
        {
            UI.AppTheme.Apply(Settings.General.Theme);
            ResumeHotkeys();
            Zones.Configure(Settings.Zones);
            Memory.Configure(Settings.WindowMemory);
            AltTab.Configure(Settings.Switcher);
            WallpaperExtras.Configure(Settings.WallpaperExtras);
            Updater.Configure(Settings.General);
            Snapper.Settings = Settings.Snap;
            Fader.Configure(Settings.Fade);
            Wallpaper.Configure(Settings.Wallpaper);
            Mouse.Configure(Settings.Mouse);
            TitleBar.Configure(Settings.TitleBar);
            UpdateLocationTracking();
            Taskbars.Configure(Settings.Taskbar);
            Widgets.Configure(Settings.Widgets);
            Triggers.Prime();
            StartupManager.Set(Settings.StartWithWindows);
            MarkApplied();
        }

        // ---------------- live changes ----------------

        static readonly System.Text.Json.JsonSerializerOptions SnapshotOptions = new System.Text.Json.JsonSerializerOptions();
        readonly Dictionary<string, string> _applied = new Dictionary<string, string>();

        /// <summary>Each part of the settings, with the feature it belongs to, so only what changed gets re-applied.</summary>
        IEnumerable<(string Name, object Part, Action Apply)> Sections() => new (string, object, Action)[]
        {
            ("hotkeys", new { Settings.HotkeysEnabled, Settings.Hotkeys }, ResumeHotkeys),
            ("snap", Settings.Snap, () => Snapper.Settings = Settings.Snap),
            ("fade", Settings.Fade, () => Fader.Configure(Settings.Fade)),
            ("wallpaper", Settings.Wallpaper, () => { Wallpaper.Configure(Settings.Wallpaper); if (Settings.Wallpaper.Enabled) Wallpaper.Apply(false); }),
            ("mouse", Settings.Mouse, () => Mouse.Configure(Settings.Mouse)),
            ("titlebar", Settings.TitleBar, () => { TitleBar.Configure(Settings.TitleBar); UpdateLocationTracking(); }),
            ("taskbar", Settings.Taskbar, null), // handled field by field below
            ("widgets", Settings.Widgets, () => Widgets.Refresh()),
            ("zones", Settings.Zones, () => Zones.Configure(Settings.Zones)),
            ("switcher", Settings.Switcher, () => AltTab.Configure(Settings.Switcher)),
            ("memory", Settings.WindowMemory, () => Memory.Configure(Settings.WindowMemory)),
            ("wallpaperExtras", Settings.WallpaperExtras, () => WallpaperExtras.Configure(Settings.WallpaperExtras)),
            ("theme", Settings.General.Theme, () => UI.AppTheme.Apply(Settings.General.Theme)),
            ("updates", new { Settings.General.AutoUpdate, Settings.General.UpdateRepo }, () => Updater.Configure(Settings.General)),
            ("startup", Settings.StartWithWindows, () => StartupManager.Set(Settings.StartWithWindows)),
            ("triggers", new { Settings.TriggersEnabled, Settings.Triggers }, () => Triggers.Prime()),
        };

        static string Snap(object o)
        {
            try { return System.Text.Json.JsonSerializer.Serialize(o, SnapshotOptions); } catch { return Guid.NewGuid().ToString(); }
        }

        /// <summary>Remembers the current settings as "applied" (after a full apply).</summary>
        public void MarkApplied()
        {
            _applied.Clear();
            foreach (var (name, part, _) in Sections()) _applied[name] = Snap(part);
            _appliedTaskbar = TaskbarFields();
        }

        Dictionary<string, string> _appliedTaskbar = new Dictionary<string, string>();

        Dictionary<string, string> TaskbarFields()
        {
            var d = new Dictionary<string, string>();
            using var doc = System.Text.Json.JsonDocument.Parse(Snap(Settings.Taskbar));
            foreach (var p in doc.RootElement.EnumerateObject()) d[p.Name] = p.Value.GetRawText();
            return d;
        }

        // Taskbar settings that are read when they're used, so changing them needs no rebuild.
        static readonly HashSet<string> TaskbarReadOnUse = new HashSet<string>
        {
            "WorldClocks", "JumpLists", "ClockFlyout", "Themes", "PromotedTrayIcons", "MiddleClick", "ShowPreviews", "StartAction", "StartCommand",
        };
        static readonly HashSet<string> TaskbarRefreshOnly = new HashSet<string> { "GroupByApp", "OnlyThisMonitor", "OnlyCurrentDesktop" };
        static readonly HashSet<string> TaskbarLookOnly = new HashSet<string> { "Style", "Opacity", "TintColor" };

        /// <summary>
        /// Applies whatever changed since the last apply, one feature at a time. Returns true if anything changed.
        /// Called while the settings window is open, so edits take effect as you make them.
        /// </summary>
        public bool ApplyChanges()
        {
            bool any = false;
            foreach (var (name, part, apply) in Sections())
            {
                string now = Snap(part);
                if (_applied.TryGetValue(name, out var before) && before == now) continue;
                _applied[name] = now;
                any = true;
                if (name == "taskbar") ApplyTaskbarChanges();
                else Safe(apply);
            }
            if (any) Save();
            return any;
        }

        void ApplyTaskbarChanges()
        {
            var now = TaskbarFields();
            var changed = now.Where(kv => !_appliedTaskbar.TryGetValue(kv.Key, out var v) || v != kv.Value).Select(kv => kv.Key).ToList();
            _appliedTaskbar = now;
            if (changed.Count == 0 || changed.All(TaskbarReadOnUse.Contains)) return;
            // Bars with their own per-monitor look hold a copy of the settings, so those need a rebuild.
            bool perMonitor = Settings.Taskbar.PerMonitor && Settings.Taskbar.MonitorLooks.Count > 0;
            if (!perMonitor && changed.All(c => TaskbarReadOnUse.Contains(c) || TaskbarRefreshOnly.Contains(c) || TaskbarLookOnly.Contains(c) || c == "PinnedApps"))
            {
                Safe(() =>
                {
                    if (changed.Any(TaskbarLookOnly.Contains)) Taskbars.UpdateLook();
                    if (changed.Contains("PinnedApps")) Taskbars.RebuildPinned();
                    Taskbars.RequestRefresh();
                });
                return;
            }
            Safe(() => Taskbars.Configure(Settings.Taskbar));
        }

        public void Save()
        {
            try { SettingsStore.Save(Settings); }
            catch (Exception ex) { Log.Error(ex, "Saving settings"); MessageBox.Show("Couldn't save settings: " + ex.Message, "MonitorDeck"); }
        }

        public void ReloadSettings()
        {
            Settings = SettingsStore.Load();
            ApplySettings();
        }

        public void SuspendHotkeys() => Hotkeys.UnregisterAll();

        public void ResumeHotkeys()
        {
            if (Settings.HotkeysEnabled) LastHotkeyFailures = Hotkeys.Register(Settings.Hotkeys);
            else { Hotkeys.UnregisterAll(); LastHotkeyFailures = new List<string>(); }
            if (LastHotkeyFailures.Count > 0) Log.Info("Hotkeys already used by another app: " + string.Join(", ", LastHotkeyFailures));
        }

        /// <summary>Window-move events are chatty, so only listen while a feature needs them.</summary>
        public void UpdateLocationTracking() =>
            Events.SetLocationTracking(TitleBar.IsOn || Fader.NeedsLocationTracking);

        // ---- quick on/off switches (hotkey functions) ----

        public void ToggleSnapping()
        {
            Settings.Snap.Enabled = !Settings.Snap.Enabled;
            _tray?.Notify("Window snapping " + (Settings.Snap.Enabled ? "on" : "off"));
        }

        public void ToggleTriggers()
        {
            Settings.TriggersEnabled = !Settings.TriggersEnabled;
            _tray?.Notify("Triggers " + (Settings.TriggersEnabled ? "on" : "off"));
        }

        public void ToggleTitleBarButtons()
        {
            Settings.TitleBar.Enabled = !Settings.TitleBar.Enabled;
            TitleBar.Configure(Settings.TitleBar);
            UpdateLocationTracking();
        }

        public void ToggleTaskbars() => Taskbars.Toggle();

        /// <summary>Opens MonitorDeck's Start menu (next to the Start button on the mouse's monitor, if there is one).</summary>
        public void OpenStartMenu() => Taskbars.OpenStartMenuFromCursor();

        public void OpenCommandPalette(IntPtr target)
        {
            if (!Settings.General.CommandPalette) return;
            UI.CommandPalette.Toggle(this, WindowUtil.ResolveTarget(target));
        }

        public void RunAction(string id, string argument, IntPtr hwnd)
        {
            try { Actions.Run(id, argument, hwnd); }
            catch (Exception ex) { Log.Error(ex, "Action " + id); }
        }

        void OnSystemDisplaySettingsChanged(object sender, EventArgs e)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                _displayChangeDebounce.Stop();
                _displayChangeDebounce.Start();
            }));
        }

        void OnDisplaysChanged()
        {
            Safe(() =>
            {
                Mouse.RefreshMonitors();
                Fader.Rebuild();
                Taskbars.Rebuild();
                Widgets.Rebuild();
                if (Settings.Wallpaper.Enabled) Wallpaper.Apply(false);
                _main?.RefreshMonitors();
                int count = Monitors.GetAll().Count;
                if (count != _monitorCount)
                {
                    _monitorCount = count;
                    Triggers.OnGlobalEvent(TriggerRule.WhenMonitorsChange);
                }
            });
        }

        // ---- Things the tray menu, hotkeys and settings window share ----

        /// <param name="page">Optional page to open, e.g. "PageTaskbars".</param>
        public void ShowSettings(string page = null)
        {
            if (_main == null)
            {
                _main = new MainWindow(this);
                _main.Closed += (s, e) => _main = null;
            }
            _main.Show();
            if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
            _main.Activate();
            if (page != null) _main.Navigate(page);
        }

        public void IdentifyMonitors() => IdentifyOverlay.ShowAll();

        public void SaveWindowLayout(string name)
        {
            name = string.IsNullOrWhiteSpace(name) ? QuickLayoutName : name.Trim();
            var profile = WindowProfiles.Capture(name);
            var existing = Settings.WindowProfiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null) Settings.WindowProfiles[Settings.WindowProfiles.IndexOf(existing)] = profile;
            else Settings.WindowProfiles.Add(profile);
            Save();
            _tray?.Notify($"Saved window layout \"{name}\" ({profile.Windows.Count} windows).");
        }

        public void RestoreWindowLayout(string name)
        {
            name = string.IsNullOrWhiteSpace(name) ? QuickLayoutName : name.Trim();
            var profile = Settings.WindowProfiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (profile == null) { _tray?.Notify($"No window layout named \"{name}\"."); return; }
            WindowProfiles.Restore(profile);
        }

        public void ApplyDisplayProfile(string name)
        {
            var profile = Settings.DisplayProfiles.FirstOrDefault(p => string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (profile == null) { _tray?.Notify($"No display profile named \"{name}\"."); return; }
            ApplyDisplaySettingsWithConfirm(() => DisplayConfig.Apply(profile.Displays), _main);
        }

        /// <summary>Applies a display change and undoes it unless the user confirms within 15 seconds.</summary>
        public void ApplyDisplaySettingsWithConfirm(Func<string> change, Window owner)
        {
            var before = DisplayConfig.Capture();
            string error = change();
            if (error != null)
            {
                MessageBox.Show(error, "MonitorDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
                DisplayConfig.Apply(before);
                return;
            }
            var dialog = new KeepSettingsDialog();
            if (owner != null && owner.IsVisible) dialog.Owner = owner;
            dialog.ShowDialog();
            if (!dialog.Kept) DisplayConfig.Apply(before);
        }

        public void Exit()
        {
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            Safe(() => Taskbars.Dispose());
            Safe(() => Widgets.Dispose());
            Safe(() => AltTab.Dispose());
            Safe(() => WallpaperExtras.Dispose());
            Safe(() => Fader.Configure(new FadeSettings()));
            Safe(() => TitleBar.Close());
            Safe(() => Mouse.Dispose());
            Safe(() => Events?.Dispose());
            Safe(() => Hotkeys?.Dispose());
            Safe(() => _tray?.Dispose());
        }
    }
}
