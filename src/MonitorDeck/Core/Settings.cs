using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    public sealed class AppSettings
    {
        public int Version { get; set; } = 5;
        public bool StartWithWindows { get; set; }
        /// <summary>"Normal", "Above normal" or "High" (see <see cref="StartupManager.ApplyPriority"/>).</summary>
        public string Priority { get; set; } = "Normal";
        /// <summary>Master switch for all hotkeys (keeps them, just stops listening).</summary>
        public bool HotkeysEnabled { get; set; } = true;
        public bool TriggersEnabled { get; set; } = true;
        public ObservableCollection<HotkeyBinding> Hotkeys { get; set; } = HotkeyBinding.Defaults();
        public SnapSettings Snap { get; set; } = new SnapSettings();
        public FadeSettings Fade { get; set; } = new FadeSettings();
        public WallpaperSettings Wallpaper { get; set; } = new WallpaperSettings();
        public MouseSettings Mouse { get; set; } = new MouseSettings();
        public TitleBarSettings TitleBar { get; set; } = new TitleBarSettings();
        public TaskbarSettings Taskbar { get; set; } = new TaskbarSettings();
        public WidgetSettings Widgets { get; set; } = new WidgetSettings();
        public StartMenuSettings StartMenu { get; set; } = new StartMenuSettings();
        public ZoneSettings Zones { get; set; } = new ZoneSettings();
        public SwitcherSettings Switcher { get; set; } = new SwitcherSettings();
        public WindowMemorySettings WindowMemory { get; set; } = new WindowMemorySettings();
        public WallpaperExtras WallpaperExtras { get; set; } = new WallpaperExtras();
        public GeneralExtras General { get; set; } = new GeneralExtras();
        public ProSettings Pro { get; set; } = new ProSettings();
        public ShareSettings Share { get; set; } = new ShareSettings();
        public ObservableCollection<WindowProfile> WindowProfiles { get; set; } = new ObservableCollection<WindowProfile>();
        public ObservableCollection<DisplayProfile> DisplayProfiles { get; set; } = new ObservableCollection<DisplayProfile>();
        public ObservableCollection<TriggerRule> Triggers { get; set; } = new ObservableCollection<TriggerRule>();
    }

    public sealed class HotkeyBinding : Observable
    {
        string _actionId = "";
        uint _modifiers;
        uint _key;
        string _argument = "";
        bool _enabled = true;

        public string ActionId { get => _actionId; set => Set(ref _actionId, value); }
        public uint Modifiers { get => _modifiers; set { if (Set(ref _modifiers, value)) Raise(nameof(Display)); } }
        public uint Key { get => _key; set { if (Set(ref _key, value)) Raise(nameof(Display)); } }
        public string Argument { get => _argument; set => Set(ref _argument, value); }
        public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

        [JsonIgnore] public string Display => Format(Modifiers, Key);

        public static string Format(uint mods, uint vk)
        {
            if (vk == 0) return "(not set)";
            var parts = new List<string>();
            if ((mods & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((mods & Win32.MOD_ALT) != 0) parts.Add("Alt");
            if ((mods & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((mods & Win32.MOD_WIN) != 0) parts.Add("Win");
            parts.Add(KeyName(vk));
            return string.Join(" + ", parts);
        }

        static string KeyName(uint vk)
        {
            var k = KeyInterop.KeyFromVirtualKey((int)vk);
            if (k >= System.Windows.Input.Key.D0 && k <= System.Windows.Input.Key.D9) return ((int)(k - System.Windows.Input.Key.D0)).ToString();
            switch (k)
            {
                case System.Windows.Input.Key.PageUp: return "PageUp";
                case System.Windows.Input.Key.PageDown: return "PageDown";
                case System.Windows.Input.Key.OemPlus: return "=";
                case System.Windows.Input.Key.OemMinus: return "-";
                case System.Windows.Input.Key.OemComma: return ",";
                case System.Windows.Input.Key.OemPeriod: return ".";
                case System.Windows.Input.Key.Oem4: return "[";
                case System.Windows.Input.Key.Oem6: return "]";
                default: return k.ToString();
            }
        }

        static HotkeyBinding H(string id, uint mods, System.Windows.Input.Key key) =>
            new HotkeyBinding { ActionId = id, Modifiers = mods, Key = (uint)KeyInterop.VirtualKeyFromKey(key) };

        public static ObservableCollection<HotkeyBinding> Defaults()
        {
            const uint CA = Win32.MOD_CONTROL | Win32.MOD_ALT;
            const uint CAS = CA | Win32.MOD_SHIFT;
            return new ObservableCollection<HotkeyBinding>
            {
                H("win.next-monitor", CA, System.Windows.Input.Key.Right),
                H("win.prev-monitor", CA, System.Windows.Input.Key.Left),
                H("win.maximize-toggle", CA, System.Windows.Input.Key.Up),
                H("win.minimize", CA, System.Windows.Input.Key.Down),
                H("win.left-half", CAS, System.Windows.Input.Key.Left),
                H("win.right-half", CAS, System.Windows.Input.Key.Right),
                H("win.center", CA, System.Windows.Input.Key.C),
                H("win.span", CA, System.Windows.Input.Key.S),
                H("win.topmost", CA, System.Windows.Input.Key.T),
                H("win.transparency", CA, System.Windows.Input.Key.O),
                H("fade.toggle", CA, System.Windows.Input.Key.F),
                H("wallpaper.next", CA, System.Windows.Input.Key.W),
                H("mouse.lock-toggle", CA, System.Windows.Input.Key.L),
                H("mouse.next-monitor", CA, System.Windows.Input.Key.M),
                H("palette.open", CA, System.Windows.Input.Key.P),
                H("tools.screenshot", CAS, System.Windows.Input.Key.S),
                H("tools.textgrab", CAS, System.Windows.Input.Key.T),
                H("tools.eyedropper", CAS, System.Windows.Input.Key.C),
                H("clipboard.open", CA, System.Windows.Input.Key.V),
                H("audio.mic-toggle", CAS, System.Windows.Input.Key.M),
                H("win.pip", CAS, System.Windows.Input.Key.P),
            };
        }
    }

    public sealed class SnapSettings
    {
        public bool Enabled { get; set; } = true;
        public int Distance { get; set; } = 16;
        public bool SnapToWindows { get; set; } = true;
        /// <summary>Holding Shift while letting go of a window skips snapping.</summary>
        public bool ShiftSkips { get; set; } = true;
        public string ExcludedProcesses { get; set; } = "";
    }

    public sealed class FadeSettings
    {
        public const string ModeInactive = "Monitors I'm not using";
        public const string ModeExceptWindow = "Everything except the active window";
        public const string ModeNonPrimary = "Every monitor except the main one";
        public static readonly string[] Modes = { ModeInactive, ModeExceptWindow, ModeNonPrimary };

        public bool Enabled { get; set; }
        public int Level { get; set; } = 60;
        public string Mode { get; set; } = ModeInactive;
        public string Color { get; set; } = "#000000";
        /// <summary>Never dim a monitor that is showing a full-screen app (games, video).</summary>
        public bool SkipFullscreen { get; set; } = true;
    }

    public sealed class WallpaperSettings : Observable
    {
        public const string ModePerMonitor = "Different on each monitor";
        public const string ModeSame = "Same on every monitor";
        public const string ModeSpan = "One image across all monitors";
        public static readonly string[] Modes = { ModePerMonitor, ModeSame, ModeSpan };

        string _spanImagePath = "";
        public bool Enabled { get; set; }
        public string Mode { get; set; } = ModePerMonitor;
        public int IntervalMinutes { get; set; } = 30;
        public bool Shuffle { get; set; } = true;
        public bool IncludeSubfolders { get; set; }
        /// <summary>Old setting, migrated into Mode.</summary>
        public bool? SpanSingleImage { get; set; }
        public string SpanImagePath { get => _spanImagePath; set => Set(ref _spanImagePath, value); }
        public ObservableCollection<MonitorWallpaper> Monitors { get; set; } = new ObservableCollection<MonitorWallpaper>();
    }

    public sealed class MonitorWallpaper : Observable
    {
        string _source = "Color", _path = "", _color = "#1E2230", _color2 = "", _fit = "Fill", _colorMode = "Normal", _label = "";
        int _angle = 90;
        bool _noUpscale;
        public string DeviceName { get; set; } = "";
        /// <summary>Color, Image or Folder.</summary>
        public string Source { get => _source; set => Set(ref _source, value); }
        public string Path { get => _path; set => Set(ref _path, value); }
        public string Color { get => _color; set => Set(ref _color, value); }
        /// <summary>Optional second color: makes the background a gradient.</summary>
        public string Color2 { get => _color2; set => Set(ref _color2, value); }
        public int GradientAngle { get => _angle; set => Set(ref _angle, value); }
        /// <summary>Fill, Fit, Stretch, Center, Tile, Fit width or Fit height.</summary>
        public string Fit { get => _fit; set => Set(ref _fit, value); }
        /// <summary>Normal, Grayscale, Sepia or Inverted.</summary>
        public string ColorMode { get => _colorMode; set => Set(ref _colorMode, value); }
        /// <summary>Don't enlarge pictures smaller than the screen.</summary>
        public bool NoUpscale { get => _noUpscale; set => Set(ref _noUpscale, value); }
        [JsonIgnore] public string Label { get => _label; set => Set(ref _label, value); }
    }

    public sealed class MouseSettings
    {
        public bool WrapHorizontal { get; set; }
        public bool WrapVertical { get; set; }
        /// <summary>Stops the cursor getting stuck where monitors of different sizes don't line up.</summary>
        public bool PreventSnagging { get; set; } = true;
    }

    public sealed class TitleBarSettings
    {
        public bool Enabled { get; set; }
        /// <summary>Comma separated process names that never get the extra buttons.</summary>
        public string ExcludedProcesses { get; set; } = "";
        public int MinWindowWidth { get; set; } = 420;
        public ObservableCollection<ActionSlot> Buttons { get; set; } = new ObservableCollection<ActionSlot>
        {
            new ActionSlot { ActionId = "win.prev-monitor" },
            new ActionSlot { ActionId = "win.next-monitor" },
            new ActionSlot { ActionId = "win.span" },
            new ActionSlot { ActionId = "win.topmost" },
        };
    }

    /// <summary>A single bindable action choice (used for title bar buttons).</summary>
    public sealed class ActionSlot : Observable
    {
        string _actionId = "win.next-monitor";
        public string ActionId { get => _actionId; set => Set(ref _actionId, value); }
    }

    public sealed class TaskbarSettings : Observable
    {
        public static readonly string[] Edges = { "Bottom", "Top", "Left", "Right" };
        public static readonly string[] Styles = { "Acrylic", "Blur", "Transparent", "Solid" };
        public static readonly string[] StartIcons = { "Tiles", "Dots", "MonitorDeck", "Circle", "Text", "Custom image", "Hidden" };
        public static readonly string[] StartActions = { "Open Windows Start", "Run a program" };
        public static readonly string[] Alignments = { "Left", "Center" };
        public static readonly string[] MiddleClickActions = { "Move to next monitor", "Close window", "Open new window", "Nothing" };

        string _startImagePath = "";

        public bool Enabled { get; set; }
        /// <summary>Hide Windows' own taskbars while ours are showing.</summary>
        public bool ReplaceWindowsTaskbars { get; set; } = true;
        /// <summary>Also put a MonitorDeck taskbar on the main monitor (replacing the main Windows taskbar).</summary>
        public bool IncludePrimary { get; set; }

        // Look
        public string Edge { get; set; } = "Bottom";
        /// <summary>Thickness in DIPs; 0 = automatic.</summary>
        public int Size { get; set; }
        public string Style { get; set; } = "Acrylic";
        public int Opacity { get; set; } = 80;
        public string TintColor { get; set; } = "#1B1D24";
        public string Alignment { get; set; } = "Left";
        public bool IconsOnly { get; set; }

        // Start button
        public string StartIcon { get; set; } = "Tiles";
        public string StartText { get; set; } = "Start";
        public string StartImagePath { get => _startImagePath; set => Set(ref _startImagePath, value); }
        public string StartAction { get; set; } = "Open Windows Start";
        public string StartCommand { get; set; } = "";

        // Behavior
        /// <summary>Old setting, replaced by <see cref="WindowsOn"/>.</summary>
        public bool OnlyThisMonitor { get; set; } = true;
        public static readonly string[] WindowsOnChoices = { "All taskbars", "Main taskbar and the one where it's open", "Only the taskbar where it's open" };
        /// <summary>Which taskbars show a window's button (like Windows' "Show taskbar apps on").</summary>
        public string WindowsOn { get; set; } = "All taskbars";
        public bool GroupByApp { get; set; }
        public bool AutoHide { get; set; }
        /// <summary>With auto-hide: stay showing, and only slide away while a maximized window covers the bar.</summary>
        public bool AutoHideWhenMaximized { get; set; }
        /// <summary>See-through normally, solid while a window is maximized on that monitor.</summary>
        public bool DynamicTranslucency { get; set; }
        /// <summary>Draw the bar as separate floating pieces (Start and apps, tray and clock) instead of one strip.</summary>
        public bool Segments { get; set; }
        /// <summary>With centered buttons, keep the Start button at the start of the bar.</summary>
        public bool StartOnLeft { get; set; }
        public bool HideForFullscreen { get; set; } = true;
        public bool ShowPreviews { get; set; } = true;
        public bool ShowClock { get; set; } = true;
        public bool ShowSeconds { get; set; }
        /// <summary>App icons from the notification area (behind the ^ button).</summary>
        public bool ShowTray { get; set; } = true;
        /// <summary>Show every tray icon on the bar instead of tucking them behind ^.</summary>
        public bool ShowAllTrayIcons { get; set; }
        /// <summary>Icon size in percent (60–200).</summary>
        public int IconScale { get; set; } = 100;
        /// <summary>Gap between taskbar buttons, in pixels at 100% scale.</summary>
        public int IconSpacing { get; set; } = 4;
        /// <summary>Width of buttons that show window titles.</summary>
        public int ButtonWidth { get; set; } = 190;
        /// <summary>Smooth hover, open/close, auto-hide and new-window animations.</summary>
        public bool Animations { get; set; } = true;
        /// <summary>Tray icons the user dragged onto the bar, in order (see TaskbarManager.TrayKey).</summary>
        public List<string> PromotedTrayIcons { get; set; } = new List<string>();
        /// <summary>Network, volume and battery status icons.</summary>
        public bool ShowSystemIcons { get; set; } = true;
        public bool ShowDesktopButton { get; set; } = true;
        public string MiddleClick { get; set; } = "Move to next monitor";
        public ObservableCollection<string> PinnedApps { get; set; } = new ObservableCollection<string>();
        /// <summary>Show pinned icons in groups: one icon per group that pops out a bar of its apps.</summary>
        public bool IconGroupsOn { get; set; }
        /// <summary>IconGrouping.Auto (sorted by kind of app) or IconGrouping.Custom (the groups below).</summary>
        public string IconGroupMode { get; set; } = IconGrouping.Auto;
        public ObservableCollection<IconGroup> IconGroups { get; set; } = new ObservableCollection<IconGroup>();

        // Extra taskbar buttons and flyouts
        public bool ShowMedia { get; set; } = true;
        public bool ShowDesktops { get; set; }
        public bool ShowBrightness { get; set; }
        public bool ShowResolution { get; set; }
        public bool ShowQuickToggles { get; set; } = true;
        /// <summary>Weather (icon, temperature, conditions) at the far left of the bar.</summary>
        public bool ShowWeather { get; set; }
        /// <summary>City for the weather; empty = Windows' location (if apps may use it).</summary>
        public string WeatherCity { get; set; } = "";
        /// <summary>Recent files for each app on its right-click menu.</summary>
        public bool JumpLists { get; set; } = true;
        /// <summary>Only show windows on the current virtual desktop.</summary>
        public bool OnlyCurrentDesktop { get; set; } = true;
        /// <summary>Clicking the clock opens MonitorDeck's calendar instead of Windows'.</summary>
        public bool ClockFlyout { get; set; } = true;
        public ObservableCollection<string> WorldClocks { get; set; } = new ObservableCollection<string>();

        // Different look on each monitor, and saved looks ("themes")
        public bool PerMonitor { get; set; }
        public ObservableCollection<TaskbarLook> MonitorLooks { get; set; } = new ObservableCollection<TaskbarLook>();
        public ObservableCollection<TaskbarLook> Themes { get; set; } = new ObservableCollection<TaskbarLook>();

        /// <summary>A copy of these settings with one monitor's own look applied (shares the lists).</summary>
        public TaskbarSettings ForMonitor(string deviceName)
        {
            if (!PerMonitor) return this;
            TaskbarLook look = null;
            foreach (var l in MonitorLooks) if (string.Equals(l.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) look = l;
            if (look == null) return this;
            var copy = (TaskbarSettings)MemberwiseClone();
            look.ApplyTo(copy);
            return copy;
        }

        /// <summary>Old setting, migrated into Edge.</summary>
        public bool? DockTop { get; set; }

        [JsonIgnore] public bool IsVertical => Edge == "Left" || Edge == "Right";
    }

    public sealed class WindowProfile
    {
        public string Name { get; set; } = "";
        public DateTime Created { get; set; } = DateTime.Now;
        public List<SavedWindow> Windows { get; set; } = new List<SavedWindow>();
        [JsonIgnore] public string Summary => $"{Name}   ·   {Windows.Count} windows   ·   saved {Created:g}";
    }

    public sealed class SavedWindow
    {
        public string ProcessName { get; set; } = "";
        public string ClassName { get; set; } = "";
        public string Title { get; set; } = "";
        public int ShowCmd { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public int Right { get; set; }
        public int Bottom { get; set; }
    }

    public sealed class DisplayProfile
    {
        public string Name { get; set; } = "";
        public DateTime Created { get; set; } = DateTime.Now;
        public List<DisplayModeSetting> Displays { get; set; } = new List<DisplayModeSetting>();
        [JsonIgnore] public string Summary =>
            $"{Name}   ·   " + string.Join(", ", Displays.Select(d => $"{d.Width}×{d.Height}{(d.Primary ? "*" : "")}")) + $"   ·   saved {Created:g}";
    }

    public sealed class DisplayModeSetting
    {
        public string DeviceName { get; set; } = "";
        public string FriendlyName { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public int Frequency { get; set; }
        public int BitsPerPel { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Orientation { get; set; }
        public bool Primary { get; set; }

        public DisplayModeSetting Clone() => (DisplayModeSetting)MemberwiseClone();
    }

    public sealed class TriggerRule : Observable
    {
        public const string WhenOpened = "Window opened";
        public const string WhenFocused = "Window focused";
        public const string WhenClosed = "Window closed";
        public const string WhenAppStarts = "MonitorDeck starts";
        public const string WhenUnlocked = "Desktop unlocked";
        public const string WhenMonitorsChange = "Monitor connected/removed";
        public static readonly string[] Events = { WhenOpened, WhenFocused, WhenClosed, WhenAppStarts, WhenUnlocked, WhenMonitorsChange };

        string _when = WhenOpened, _process = "", _title = "", _class = "", _actionId = "win.next-monitor", _argument = "";
        bool _enabled = true;

        public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
        public string When { get => _when; set => Set(ref _when, value); }
        public string ProcessName { get => _process; set => Set(ref _process, value); }
        public string TitleContains { get => _title; set => Set(ref _title, value); }
        public string ClassName { get => _class; set => Set(ref _class, value); }
        public string ActionId { get => _actionId; set => Set(ref _actionId, value); }
        public string Argument { get => _argument; set => Set(ref _argument, value); }
    }

    public static class SettingsStore
    {
        static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        public static AppSettings Load()
        {
            var path = AppPaths.SettingsFile;
            try
            {
                if (File.Exists(path))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options);
                    if (s != null) return Normalize(s);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Loading settings");
                try { File.Copy(path, path + ".broken", true); } catch { }
            }
            return new AppSettings();
        }

        public static void Save(AppSettings s)
        {
            var path = AppPaths.SettingsFile;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, Options));
            File.Move(tmp, path, true);
        }

        static AppSettings Normalize(AppSettings s)
        {
            s.Hotkeys ??= HotkeyBinding.Defaults();
            s.Snap ??= new SnapSettings();
            s.Fade ??= new FadeSettings();
            s.Wallpaper ??= new WallpaperSettings();
            s.Wallpaper.Monitors ??= new ObservableCollection<MonitorWallpaper>();
            s.Mouse ??= new MouseSettings();
            s.TitleBar ??= new TitleBarSettings();
            s.TitleBar.Buttons ??= new ObservableCollection<ActionSlot>();
            s.Widgets ??= new WidgetSettings();
            s.Widgets.Items ??= new System.Collections.ObjectModel.ObservableCollection<WidgetConfig>();
            foreach (var w in s.Widgets.Items) w.Items ??= new System.Collections.ObjectModel.ObservableCollection<string>();
            s.Taskbar ??= new TaskbarSettings();
            s.Taskbar.PinnedApps ??= new ObservableCollection<string>();
            s.Taskbar.IconGroups ??= new ObservableCollection<IconGroup>();
            foreach (var g in s.Taskbar.IconGroups) g.Apps ??= new ObservableCollection<string>();
            if (!IconGrouping.Modes.Contains(s.Taskbar.IconGroupMode)) s.Taskbar.IconGroupMode = IconGrouping.Auto;
            s.Taskbar.PromotedTrayIcons ??= new List<string>();
            s.Taskbar.WorldClocks ??= new ObservableCollection<string>();
            s.Taskbar.MonitorLooks ??= new ObservableCollection<TaskbarLook>();
            s.Taskbar.Themes ??= new ObservableCollection<TaskbarLook>();
            s.StartMenu ??= new StartMenuSettings();
            s.StartMenu.Pinned ??= new ObservableCollection<string>();
            s.Zones ??= new ZoneSettings();
            s.Zones.MonitorLayouts ??= new Dictionary<string, string>();
            s.Switcher ??= new SwitcherSettings();
            s.WindowMemory ??= new WindowMemorySettings();
            s.WindowMemory.Places ??= new Dictionary<string, RememberedPlace>();
            s.WallpaperExtras ??= new WallpaperExtras();
            s.General ??= new GeneralExtras();
            s.Pro ??= new ProSettings();
            s.Pro.Normalize();
            s.Share ??= new ShareSettings();
            s.Share.Normalize();
            s.Widgets.Pages ??= new ObservableCollection<string>();
            if (s.Taskbar.IconScale < 60 || s.Taskbar.IconScale > 200) s.Taskbar.IconScale = 100;
            s.Taskbar.IconSpacing = Math.Clamp(s.Taskbar.IconSpacing, 0, 40);
            if (s.Taskbar.ButtonWidth < 100 || s.Taskbar.ButtonWidth > 400) s.Taskbar.ButtonWidth = 190;

            // Version 2 added the command palette hotkey (Ctrl+Alt+P).
            if (s.Version < 2)
            {
                if (!s.Hotkeys.Any(h => h.ActionId == "palette.open"))
                    s.Hotkeys.Add(new HotkeyBinding { ActionId = "palette.open", Modifiers = Win32.MOD_CONTROL | Win32.MOD_ALT, Key = 0x50 });
                s.Version = 2;
            }

            // Version 3 added shortcuts for the screen tools, clipboard history and mic mute.
            if (s.Version < 3)
            {
                const uint cas = Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_SHIFT;
                void Add(string id, uint mods, uint key) { if (!s.Hotkeys.Any(h => h.ActionId == id) && !s.Hotkeys.Any(h => h.Modifiers == mods && h.Key == key)) s.Hotkeys.Add(new HotkeyBinding { ActionId = id, Modifiers = mods, Key = key }); }
                Add("tools.screenshot", cas, 0x53);       // Ctrl+Alt+Shift+S
                Add("tools.textgrab", cas, 0x54);         // Ctrl+Alt+Shift+T
                Add("tools.eyedropper", cas, 0x43);       // Ctrl+Alt+Shift+C
                Add("clipboard.open", Win32.MOD_CONTROL | Win32.MOD_ALT, 0x56); // Ctrl+Alt+V
                Add("audio.mic-toggle", cas, 0x4D);       // Ctrl+Alt+Shift+M
                Add("win.pip", cas, 0x50);                // Ctrl+Alt+Shift+P
                s.Version = 3;
            }

            // Version 4: windows show on every monitor's taskbar, not just the one they're on.
            if (s.Version < 4)
            {
                s.Taskbar.WindowsOn = "All taskbars";
                s.Version = 4;
            }

            // Version 5 added the weather on the taskbar (switched on when upgrading, since it was asked for).
            if (s.Version < 5)
            {
                s.Taskbar.ShowWeather = true;
                s.Version = 5;
            }

            // Migrate older settings files.
            if (s.Taskbar.DockTop == true) s.Taskbar.Edge = "Top";
            s.Taskbar.DockTop = null;
            if (s.Wallpaper.SpanSingleImage == true) s.Wallpaper.Mode = WallpaperSettings.ModeSpan;
            s.Wallpaper.SpanSingleImage = null;
            if (!TaskbarSettings.Edges.Contains(s.Taskbar.Edge)) s.Taskbar.Edge = "Bottom";
            if (!FadeSettings.Modes.Contains(s.Fade.Mode)) s.Fade.Mode = FadeSettings.ModeInactive;
            if (!WallpaperSettings.Modes.Contains(s.Wallpaper.Mode)) s.Wallpaper.Mode = WallpaperSettings.ModePerMonitor;
            s.WindowProfiles ??= new ObservableCollection<WindowProfile>();
            s.DisplayProfiles ??= new ObservableCollection<DisplayProfile>();
            s.Triggers ??= new ObservableCollection<TriggerRule>();
            return s;
        }
    }
}
