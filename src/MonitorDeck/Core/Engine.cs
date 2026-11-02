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
        public SceneManager Scenes { get; }
        public PowerAutoSwitch PowerAuto { get; } = new PowerAutoSwitch();
        public ThemeScheduler ThemeSchedule { get; } = new ThemeScheduler();
        public UI.WindowRulesManager Rules { get; } = new UI.WindowRulesManager();
        public UI.ActiveBorder Border { get; } = new UI.ActiveBorder();
        public UI.MinimizeEffects MinimizeFx { get; private set; }
        public UI.TabGroups Tabs { get; } = new UI.TabGroups();
        public KeyboardHub Keyboard { get; }
        public UI.ClipboardManager Clipboard { get; }
        public NightLight NightLight { get; } = new NightLight();
        public UI.CursorEffects Cursor { get; } = new UI.CursorEffects();
        public UI.Weather Weather { get; } = new UI.Weather();
        public UI.DesktopPet Pet { get; } = new UI.DesktopPet();
        public FocusMode Focus { get; }
        public SettingsSync Sync { get; }
        /// <summary>Sharing the mouse, keyboard, clipboard and dragged files with another PC.</summary>
        public ShareManager Share { get; }
        UI.DockBar _dock;

        /// <summary>A short on-screen message.</summary>
        public void Notify(string text) => UI.Toast.Show("", text);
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
            Scenes = new SceneManager(this);
            Keyboard = new KeyboardHub(this);
            Clipboard = new UI.ClipboardManager(this);
            Focus = new FocusMode(this);
            Sync = new SettingsSync(this);
            Share = new ShareManager(this);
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
                Border.OnForeground(h);
                Tabs.OnForeground(h);
                Focus.Block(h);
                Fader.OnForeground(h);
                TitleBar.OnForeground(h);
                Taskbars.OnForeground(h);
                Triggers.OnFocused(h);
            });
            Events.MoveSizeStart += h => Safe(() => { MinimizeFx.OnMoveSizeStart(h); Zones.OnMoveSizeStart(h); Snapper.OnMoveSizeStart(h); TitleBar.OnMoveSizeStart(h); });
            Events.MoveSizeEnd += h => Safe(() =>
            {
                MinimizeFx.OnMoveSizeEnd(h);
                // A drop into a snap-layout zone wins over edge snapping.
                if (!Zones.OnMoveSizeEnd(h)) Snapper.OnMoveSizeEnd(h);
                Memory.Remember(h);
                TitleBar.OnMoveSizeEnd(h);
                Fader.OnForeground(Win32.GetForegroundWindow());
                Taskbars.RequestRefresh();
            });
            MinimizeFx = new UI.MinimizeEffects(this);
            Events.MinimizeStart += h => Safe(() => MinimizeFx.OnMinimizeStart(h));
            Events.MinimizeChanged += h => Safe(() => { TitleBar.OnForeground(Win32.GetForegroundWindow()); Taskbars.RequestRefresh(); });
            Events.Shown += h => Safe(() => { Taskbars.OnWindowShown(h); Memory.OnShown(h); Rules.OnShown(h); Focus.Block(h); Triggers.OnShown(h); Taskbars.RequestRefresh(); });
            Events.Hidden += h => Safe(() => { MinimizeFx.OnWindowGone(h); Taskbars.RequestRefresh(); });
            Events.OwnGone += h => Safe(() => MinimizeFx.OnWindowGone(h));
            Events.Destroyed += h => Safe(() => { MinimizeFx.OnWindowGone(h); MinimizeFx.Forget(h); Memory.OnDestroyed(h); Rules.OnDestroyed(h); Tabs.OnDestroyed(h); Triggers.OnDestroyed(h); Taskbars.RequestRefresh(); });
            Events.NameChanged += h => Safe(() => Taskbars.RequestRefresh());
            Events.LocationChanged += h => Safe(() => { TitleBar.OnLocationChanged(h); Fader.OnLocationChanged(h); Border.OnLocationChanged(h); Tabs.OnLocationChanged(h); });

            _tray = new TrayIcon(this);
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;

            ApplySettings();
            if (Settings.Wallpaper.Enabled) Wallpaper.Apply(false);
            Triggers.OnGlobalEvent(TriggerRule.WhenAppStarts);
            // Offer settings saved on another PC (sync folder) once everything is up.
            var syncCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            syncCheck.Tick += (s, e) => { syncCheck.Stop(); Safe(Sync.CheckForNewer); };
            syncCheck.Start();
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
            StartupManager.ApplyPriority(Settings.Priority);
            UI.AppTheme.Apply(Settings.General.Theme);
            Units.Configure(Settings.General);
            ResumeHotkeys();
            Zones.Configure(Settings.Zones);
            Memory.Configure(Settings.WindowMemory);
            AltTab.Configure(Settings.Switcher);
            WallpaperExtras.Configure(Settings.WallpaperExtras);
            Updater.Configure(Settings.General);
            ApplyPro();
            Snapper.Settings = Settings.Snap;
            Fader.Configure(Settings.Fade);
            Wallpaper.Configure(Settings.Wallpaper);
            Mouse.Configure(Settings.Mouse);
            Safe(() => Share.Configure(Settings.Share));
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
            ("share", Settings.Share, () => Share.Configure(Settings.Share)),
            ("titlebar", Settings.TitleBar, () => { TitleBar.Configure(Settings.TitleBar); UpdateLocationTracking(); }),
            ("taskbar", Settings.Taskbar, null), // handled field by field below
            ("widgets", Settings.Widgets, () => Widgets.Refresh()),
            ("zones", Settings.Zones, () => Zones.Configure(Settings.Zones)),
            ("switcher", Settings.Switcher, () => AltTab.Configure(Settings.Switcher)),
            ("memory", Settings.WindowMemory, () => Memory.Configure(Settings.WindowMemory)),
            ("wallpaperExtras", Settings.WallpaperExtras, () => WallpaperExtras.Configure(Settings.WallpaperExtras)),
            ("theme", Settings.General.Theme, () => UI.AppTheme.Apply(Settings.General.Theme)),
            // °C/°F and 12/24-hour: redraw widgets and re-run status scripts so everything switches at once.
            ("units", new { Settings.General.TemperatureUnit, Settings.General.ClockFormat }, () => { Units.Configure(Settings.General); Scripts.RefreshAll(); Widgets.Refresh(); }),
            ("updates", new { Settings.General.AutoUpdate, Settings.General.UpdateRepo }, () => Updater.Configure(Settings.General)),
            ("startup", Settings.StartWithWindows, () => StartupManager.Set(Settings.StartWithWindows)),
            ("priority", Settings.Priority, () => StartupManager.ApplyPriority(Settings.Priority)),
            ("triggers", new { Settings.TriggersEnabled, Settings.Triggers }, () => Triggers.Prime()),
            ("power", Settings.Pro.Power, () => PowerAuto.Configure(Settings.Pro.Power)),
            ("themeSchedule", Settings.Pro.ThemeSchedule, () => ThemeSchedule.Configure(Settings.Pro.ThemeSchedule)),
            ("windowLook", Settings.Pro.Windows, () => { Rules.Configure(Settings.Pro.Windows); Border.Configure(Settings.Pro.Windows); MinimizeFx.Configure(Settings.Pro.Windows); UpdateLocationTracking(); }),
            ("keyboard", new { Settings.Pro.Expander, Settings.Pro.Remap, Settings.StartMenu.Enabled, Settings.StartMenu.WinKey }, () => Keyboard.Configure(Settings.Pro.Expander, Settings.Pro.Remap, Settings.StartMenu)),
            ("clipboard", new { Settings.Pro.Clipboard.Enabled, Settings.Pro.Clipboard.Remember, Settings.Pro.Clipboard.MaxItems }, () => Clipboard.Configure(Settings.Pro.Clipboard)),
            ("nightLight", Settings.Pro.NightLight, () => NightLight.Configure(Settings.Pro.NightLight)),
            ("cursor", Settings.Pro.Cursor, () => Cursor.Configure(Settings.Pro.Cursor)),
            ("weather", Settings.Pro.Weather, () => Weather.Configure(Settings.Pro.Weather)),
            ("pet", Settings.Pro.Pet, () => Pet.Configure(Settings.Pro.Pet)),
            ("dock", Settings.Pro.Dock, ConfigureDock),
            ("scripts", Settings.Pro.Scripts, () => Scripts.Settings = Settings.Pro.Scripts),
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
        static readonly HashSet<string> TaskbarRefreshOnly = new HashSet<string> { "GroupByApp", "OnlyThisMonitor", "WindowsOn", "OnlyCurrentDesktop" };
        static readonly HashSet<string> TaskbarLookOnly = new HashSet<string> { "Style", "Opacity", "TintColor" };
        static readonly HashSet<string> PinRebuild = new HashSet<string> { "PinnedApps", "IconGroupsOn", "IconGroupMode", "IconGroups" };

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
            if (!perMonitor && changed.All(c => TaskbarReadOnUse.Contains(c) || TaskbarRefreshOnly.Contains(c) || TaskbarLookOnly.Contains(c) || PinRebuild.Contains(c)))
            {
                Safe(() =>
                {
                    if (changed.Any(TaskbarLookOnly.Contains)) Taskbars.UpdateLook();
                    if (changed.Any(PinRebuild.Contains)) Taskbars.RebuildPinned();
                    Taskbars.RequestRefresh();
                });
                return;
            }
            Safe(() => Taskbars.Configure(Settings.Taskbar));
        }

        public void Save()
        {
            try { SettingsStore.Save(Settings); Sync?.Push(); }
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
            Events.SetLocationTracking(TitleBar.IsOn || Fader.NeedsLocationTracking || Border.NeedsLocationTracking || Tabs.Any);

        /// <summary>Starts or stops the "pro" features to match the settings.</summary>
        void ApplyPro()
        {
            var p = Settings.Pro;
            Scripts.Settings = p.Scripts;
            Safe(() => PowerAuto.Configure(p.Power));
            Safe(() => ThemeSchedule.Configure(p.ThemeSchedule));
            Safe(() => Rules.Configure(p.Windows));
            Safe(() => Border.Configure(p.Windows));
            Safe(() => MinimizeFx?.Configure(p.Windows));
            Safe(() => Keyboard.Configure(p.Expander, p.Remap, Settings.StartMenu));
            Safe(() => Clipboard.Configure(p.Clipboard));
            Safe(() => NightLight.Configure(p.NightLight));
            Safe(() => Cursor.Configure(p.Cursor));
            Safe(() => Weather.Configure(p.Weather));
            Safe(() => Pet.Configure(p.Pet));
            Safe(ConfigureDock);
            if (Events != null) UpdateLocationTracking();
        }

        void ConfigureDock()
        {
            _dock?.Close();
            _dock = null;
            if (!Settings.Pro.Dock.Enabled) return;
            _dock = new UI.DockBar(this, Settings.Pro.Dock);
            _dock.ShowDock();
        }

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
                Share.RefreshMonitors();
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
        public void ShowSettings(string page = null, string focus = null)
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
            if (focus != null) _main.FocusSetting(focus);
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
            Safe(() => Share.Dispose()); // first, so the pointer is never left parked on this PC
            Safe(() => Taskbars.Dispose());
            Safe(() => Widgets.Dispose());
            Safe(() => AltTab.Dispose());
            Safe(() => NightLight.Dispose()); // put normal screen colors back
            Safe(() => Cursor.Dispose());
            Safe(() => Weather.Dispose());
            Safe(() => Pet.Dispose());
            Safe(() => Keyboard.Dispose());
            Safe(() => Clipboard.Dispose());
            Safe(() => Tabs.Dispose());
            Safe(() => Border.Dispose());
            Safe(() => MinimizeFx?.Dispose()); // puts Windows' own minimize animation back
            Safe(() => Focus.Stop());
            Safe(() => _dock?.Close());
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
