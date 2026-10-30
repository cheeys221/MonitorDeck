using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace MonitorDeck.Core
{
    // ======================= Scenes =======================

    /// <summary>A whole setup applied at once: apps, layout, wallpaper, widgets, fading, brightness, power, theme.</summary>
    public sealed class SceneConfig : Observable
    {
        public static readonly string[] OnOff = { "Leave as is", "On", "Off" };
        public static readonly string[] Themes = { "Leave as is", "Light", "Dark" };

        string _name = "New scene", _layout = "", _wallpaper = "", _page = "", _fade = "Leave as is", _plan = "", _theme = "Leave as is", _audio = "", _focus = "Leave as is";
        int _brightness = -1;
        bool _minimizeOthers;

        public string Name { get => _name; set => Set(ref _name, value); }
        /// <summary>Apps, files or links to open.</summary>
        public ObservableCollection<string> Apps { get; set; } = new ObservableCollection<string>();
        /// <summary>A saved window layout to restore.</summary>
        public string WindowLayout { get => _layout; set => Set(ref _layout, value); }
        public string Wallpaper { get => _wallpaper; set => Set(ref _wallpaper, value); }
        public string WidgetPage { get => _page; set => Set(ref _page, value); }
        public string Fading { get => _fade; set => Set(ref _fade, value); }
        /// <summary>0–100, or -1 to leave it.</summary>
        public int Brightness { get => _brightness; set => Set(ref _brightness, value); }
        public string PowerPlan { get => _plan; set => Set(ref _plan, value); }
        public string Theme { get => _theme; set => Set(ref _theme, value); }
        public string AudioDevice { get => _audio; set => Set(ref _audio, value); }
        public string FocusMode { get => _focus; set => Set(ref _focus, value); }
        public bool MinimizeOthers { get => _minimizeOthers; set => Set(ref _minimizeOthers, value); }
        public override string ToString() => Name;
    }

    // ======================= Windows =======================

    /// <summary>Automatic settings for one app's windows.</summary>
    public sealed class WindowRule : Observable
    {
        string _process = "";
        int _opacity = 100;
        bool _enabled = true, _top, _noTitle;
        public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
        /// <summary>Process name, like "notepad".</summary>
        public string Process { get => _process; set => Set(ref _process, value); }
        public int Opacity { get => _opacity; set => Set(ref _opacity, value); }
        public bool AlwaysOnTop { get => _top; set => Set(ref _top, value); }
        public bool HideTitleBar { get => _noTitle; set => Set(ref _noTitle, value); }
    }

    public sealed class WindowLookSettings
    {
        /// <summary>A colored outline around the window you're using.</summary>
        public bool ActiveBorder { get; set; }
        public string BorderColor { get; set; } = "#4C9EFF";
        public int BorderThickness { get; set; } = 3;
        public bool RulesEnabled { get; set; } = true;
        public ObservableCollection<WindowRule> Rules { get; set; } = new ObservableCollection<WindowRule>();
        /// <summary>Picture-in-picture window opacity (30–100).</summary>
        public int PipOpacity { get; set; } = 100;
        /// <summary>Animation when a window is minimized (see <see cref="UI.MinimizeEffects"/>).</summary>
        public string MinimizeEffect { get; set; } = "Off";
        /// <summary>Animation speed in percent (50 = half as fast, 200 = twice as fast).</summary>
        public int MinimizeSpeed { get; set; } = 100;
        /// <summary>Effect when a window is closed (see <see cref="UI.MinimizeEffects.CloseStyles"/>).</summary>
        public string CloseEffect { get; set; } = "Off";
        /// <summary>Close effect speed in percent.</summary>
        public int CloseSpeed { get; set; } = 100;
        /// <summary>A character skin picture (64×64 or 64×32) for the miner in the "Minecraft" close effect; empty = the built-in miner.</summary>
        public string MinerSkin { get; set; } = "";
        /// <summary>The miner's pickaxe: Wood, Stone, Iron, Gold or Diamond.</summary>
        public string PickaxeMaterial { get; set; } = "Iron";
        /// <summary>Pickaxe size in percent.</summary>
        public int PickaxeSize { get; set; } = 100;
        /// <summary>A picture of the user's to use as the pickaxe (handle at the bottom left); empty = the built-in one.</summary>
        public string PickaxePicture { get; set; } = "";
        /// <summary>Extra turn of the pickaxe in the hand, in degrees (positive = clockwise).</summary>
        public int PickaxeAngle { get; set; }
        /// <summary>Moves the pickaxe in the hand, in the miner's own pixels (positive = forward / down).</summary>
        public int PickaxeX { get; set; }
        public int PickaxeY { get; set; }
        /// <summary>The accent color to give Windows (#RRGGBB), applied with the Apply button.</summary>
        public string WindowsAccent { get; set; } = "#3FA37C";
        /// <summary>Also color window title bars with the accent.</summary>
        public bool AccentTitleBars { get; set; }
        /// <summary>Windows' own accent settings from before MonitorDeck changed them (to put back).</summary>
        public string AccentBackup { get; set; } = "";
        /// <summary>Windows jiggle like jelly while you drag them.</summary>
        public bool WobblyWindows { get; set; }
        /// <summary>How much they jiggle, 0 (firm) to 100 (very).</summary>
        public int Wobbliness { get; set; } = 50;
    }

    // ======================= Look =======================

    /// <summary>Switch Windows between light and dark (and wallpapers) at set times.</summary>
    public sealed class ThemeScheduleSettings : Observable
    {
        string _lightWall = "", _darkWall = "";
        public bool Enabled { get; set; }
        public string LightAt { get; set; } = "07:00";
        public string DarkAt { get; set; } = "19:30";
        public bool SwitchApps { get; set; } = true;
        public bool SwitchSystem { get; set; } = true;
        public string LightWallpaper { get => _lightWall; set => Set(ref _lightWall, value); }
        public string DarkWallpaper { get => _darkWall; set => Set(ref _darkWall, value); }
    }

    /// <summary>Warmer screen colors in the evening, per monitor.</summary>
    public sealed class NightLightSettings
    {
        public bool Enabled { get; set; }
        /// <summary>0 (off) to 100 (very warm).</summary>
        public int Warmth { get; set; } = 45;
        public bool AllDay { get; set; }
        public string From { get; set; } = "20:30";
        public string To { get; set; } = "07:00";
        /// <summary>Per-monitor warmth overrides (device name → 0–100).</summary>
        public Dictionary<string, int> MonitorWarmth { get; set; } = new Dictionary<string, int>();
    }

    /// <summary>Desktop pets (cats, chinchillas, hamsters and picture pets) that walk, nap, climb and jump between windows.</summary>
    public sealed class PetSettings
    {
        /// <summary>Show the pets at all.</summary>
        public bool Enabled { get; set; }
        /// <summary>Meows, chirps, squeaks and purrs.</summary>
        public bool Sounds { get; set; } = true;
        public int Volume { get; set; } = 40;
        /// <summary>Lets the pets notice you through the camera (checked on this PC only; nothing is saved or sent).</summary>
        public bool UseCamera { get; set; }
        /// <summary>The pets, each with its own look and personality.</summary>
        public ObservableCollection<PetConfig> Pets { get; set; } = new ObservableCollection<PetConfig>();

        // From before there could be several pets (the first cat's settings); read once to make that cat.
        public int Size { get; set; } = 100;
        public int Activity { get; set; } = 50;
        public bool SwatWindows { get; set; } = true;
        public bool PlayWithPointer { get; set; } = true;
    }

    /// <summary>One desktop pet: what it is, what it looks like, and how it behaves.</summary>
    public sealed class PetConfig : Observable
    {
        public static readonly string[] Kinds = { "Cat", "Dog", "Fox", "Bunny", "Chinchilla", "Hamster", "Guinea pig", "Hedgehog", "Picture" };
        public static readonly string[] Voices = { "Cat", "Dog", "Fox", "Bunny", "Chinchilla", "Hamster", "Guinea pig", "Hedgehog", "None" };
        public static readonly string[] Markings = { "None", "Belly", "Stripes", "Patches", "Points", "Socks" };

        string _id = Guid.NewGuid().ToString("N"), _name = "Shadow", _species = "Cat", _skin = "Black", _voice = "Cat";
        string _fur = "#808080", _belly = "#E0E0E0", _pattern = "#404040", _pattern2 = "#202020", _marking = "Belly", _eyes = "#C4E23C", _picture = "";
        bool _show = true, _swat = true, _hunt = true, _explore = true;
        int _size = 100, _activity = 50;

        public string Id { get => _id; set => Set(ref _id, value); }
        public string Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Label)); } }
        public string Species { get => _species; set { if (Set(ref _species, value)) Raise(nameof(Label)); } }
        /// <summary>A built-in skin's name, or "Custom" (then the colors below are used).</summary>
        public string Skin { get => _skin; set { if (Set(ref _skin, value)) Raise(nameof(Label)); } }
        public string Voice { get => _voice; set => Set(ref _voice, value); }
        public bool Show { get => _show; set { if (Set(ref _show, value)) Raise(nameof(Label)); } }
        public int Size { get => _size; set => Set(ref _size, value); }
        public int Activity { get => _activity; set => Set(ref _activity, value); }
        public bool SwatWindows { get => _swat; set => Set(ref _swat, value); }
        public bool PlayWithPointer { get => _hunt; set => Set(ref _hunt, value); }
        /// <summary>Climbs into app windows: walks along messages and bats at words, buttons and pictures (just for show; it never clicks).</summary>
        public bool ExploreApps { get => _explore; set => Set(ref _explore, value); }
        // Custom skin colors (#RRGGBB) and marking style.
        public string Fur { get => _fur; set => Set(ref _fur, value); }
        public string Belly { get => _belly; set => Set(ref _belly, value); }
        public string Pattern { get => _pattern; set => Set(ref _pattern, value); }
        public string Pattern2 { get => _pattern2; set => Set(ref _pattern2, value); }
        public string Marking { get => _marking; set => Set(ref _marking, value); }
        public string Eyes { get => _eyes; set => Set(ref _eyes, value); }
        /// <summary>The image of a picture pet (a copy kept in MonitorDeck's data folder).</summary>
        public string Picture { get => _picture; set => Set(ref _picture, value); }

        [JsonIgnore] public string Label => $"{Name} — {(Species == "Picture" ? "picture pet" : Species.ToLowerInvariant())}{(Species == "Picture" ? "" : ", " + Skin.ToLowerInvariant())}{(Show ? "" : " (hidden)")}";

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
            if (Array.IndexOf(Kinds, Species) < 0) Species = "Cat";
            if (Array.IndexOf(Voices, Voice) < 0) Voice = Species == "Picture" ? "None" : Species;
            if (Array.IndexOf(Markings, Marking) < 0) Marking = "None";
            Name = string.IsNullOrWhiteSpace(Name) ? Species : Name.Trim();
            if (Name.Length > 40) Name = Name.Substring(0, 40);
            Size = Math.Clamp(Size, 50, 250);
            Activity = Math.Clamp(Activity, 0, 100);
            Skin ??= "Custom";
            Picture ??= "";
        }
    }

    /// <summary>Rain, snow or falling leaves drawn over the desktop, landing on windows, the taskbar and icons.</summary>
    public sealed class WeatherSettings
    {
        public static readonly string[] Modes = { "Off", "Rain", "Snow", "Leaves", "Rain and leaves", "Snow and leaves" };
        public string Mode { get; set; } = "Off";
        /// <summary>How heavy it is, 5–100.</summary>
        public int Amount { get; set; } = 50;
        /// <summary>How windy, 0–100.</summary>
        public int Wind { get; set; } = 30;
        /// <summary>Snow builds up and leaves settle on things.</summary>
        public bool Pile { get; set; } = true;
        /// <summary>Only on the desktop, behind windows and widgets (off: in front of everything).</summary>
        public bool BehindWindows { get; set; }
    }

    public sealed class CursorSettings
    {
        public bool Highlight { get; set; }
        public bool ClickRipples { get; set; }
        public bool ShakeToFind { get; set; }
        public string Color { get; set; } = "#FFD43B";
    }

    // ======================= Productivity =======================

    public sealed class ClipboardSettings
    {
        public bool Enabled { get; set; }
        /// <summary>Keep history after restarting (saved in MonitorDeck's folder).</summary>
        public bool Remember { get; set; }
        public int MaxItems { get; set; } = 50;
        public List<string> Pinned { get; set; } = new List<string>();
    }

    public sealed class TextSnippet : Observable
    {
        string _trigger = ";", _text = "";
        public string Trigger { get => _trigger; set => Set(ref _trigger, value); }
        public string Text { get => _text; set => Set(ref _text, value); }
    }

    public sealed class ExpanderSettings
    {
        public bool Enabled { get; set; }
        public ObservableCollection<TextSnippet> Snippets { get; set; } = new ObservableCollection<TextSnippet>();
    }

    public sealed class KeyRemap : Observable
    {
        string _from = "", _to = "";
        public string From { get => _from; set => Set(ref _from, value); }
        public string To { get => _to; set => Set(ref _to, value); }
    }

    public sealed class RemapSettings
    {
        public static readonly string[] KeyNames =
        {
            "CapsLock", "LeftCtrl", "RightCtrl", "LeftAlt", "RightAlt", "LeftWin", "RightWin", "LeftShift", "RightShift", "Escape", "Tab",
            "Enter", "Backspace", "Delete", "Insert", "Home", "End", "PageUp", "PageDown", "Up", "Down", "Left", "Right", "Space",
            "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "F13", "F14", "F15", "F16",
            "PrintScreen", "ScrollLock", "Pause", "Apps", "VolumeUp", "VolumeDown", "VolumeMute", "MediaPlayPause", "MediaNext", "MediaPrevious", "Nothing",
        };
        public bool Enabled { get; set; }
        public ObservableCollection<KeyRemap> Keys { get; set; } = new ObservableCollection<KeyRemap>();
        /// <summary>Hold Caps Lock: arrows snap windows, 1–9 move to monitor, Space opens the command palette.</summary>
        public bool CapsLayer { get; set; }
    }

    public sealed class FocusSettings
    {
        public int Minutes { get; set; } = 25;
        public int BreakMinutes { get; set; } = 5;
        /// <summary>Process names minimized while focusing (comma separated).</summary>
        public string BlockedApps { get; set; } = "";
        public bool DimOtherMonitors { get; set; } = true;
        public bool HideWidgets { get; set; }
    }

    // ======================= Hardware =======================

    public sealed class PowerSettings
    {
        public bool AutoSwitch { get; set; }
        public string OnBattery { get; set; } = "";
        public string PluggedIn { get; set; } = "";
    }

    // ======================= Dock =======================

    public sealed class DockSettings
    {
        public static readonly string[] Edges = { "Bottom", "Left", "Right", "Top" };
        public bool Enabled { get; set; }
        public string Edge { get; set; } = "Bottom";
        public int IconSize { get; set; } = 48;
        public bool Magnify { get; set; } = true;
        public bool AutoHide { get; set; } = true;
        public bool ShowRunning { get; set; } = true;
        public ObservableCollection<string> Items { get; set; } = new ObservableCollection<string>();
    }

    // ======================= Scripts, sync, tools =======================

    public sealed class ScriptSettings
    {
        public bool Enabled { get; set; } = true;
        public string Folder { get; set; } = Path.Combine(AppPaths.DataDir, "Scripts");
    }

    public sealed class SyncSettings
    {
        public bool Enabled { get; set; }
        /// <summary>A folder that another program keeps in sync (OneDrive, Dropbox, a USB drive...).</summary>
        public string Folder { get; set; } = "";
        public DateTime LastSync { get; set; }
    }

    public sealed class ToolsSettings
    {
        public string CaptureFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MonitorDeck");
        public int GifFps { get; set; } = 12;
    }

    /// <summary>Everything added in the "ultimate" batch, grouped so it's easy to find in settings.json.</summary>
    public sealed class ProSettings
    {
        public ObservableCollection<SceneConfig> Scenes { get; set; } = new ObservableCollection<SceneConfig>();
        public WindowLookSettings Windows { get; set; } = new WindowLookSettings();
        public ThemeScheduleSettings ThemeSchedule { get; set; } = new ThemeScheduleSettings();
        public NightLightSettings NightLight { get; set; } = new NightLightSettings();
        public CursorSettings Cursor { get; set; } = new CursorSettings();
        public WeatherSettings Weather { get; set; } = new WeatherSettings();
        public PetSettings Pet { get; set; } = new PetSettings();
        public ClipboardSettings Clipboard { get; set; } = new ClipboardSettings();
        public ExpanderSettings Expander { get; set; } = new ExpanderSettings();
        public RemapSettings Remap { get; set; } = new RemapSettings();
        public FocusSettings Focus { get; set; } = new FocusSettings();
        public PowerSettings Power { get; set; } = new PowerSettings();
        public DockSettings Dock { get; set; } = new DockSettings();
        public ScriptSettings Scripts { get; set; } = new ScriptSettings();
        public SyncSettings Sync { get; set; } = new SyncSettings();
        public ToolsSettings Tools { get; set; } = new ToolsSettings();

        /// <summary>Fills in anything missing (older settings files).</summary>
        public void Normalize()
        {
            Scenes ??= new ObservableCollection<SceneConfig>();
            foreach (var s in Scenes) s.Apps ??= new ObservableCollection<string>();
            Windows ??= new WindowLookSettings();
            Windows.Rules ??= new ObservableCollection<WindowRule>();
            ThemeSchedule ??= new ThemeScheduleSettings();
            NightLight ??= new NightLightSettings();
            NightLight.MonitorWarmth ??= new Dictionary<string, int>();
            Cursor ??= new CursorSettings();
            Weather ??= new WeatherSettings();
            Pet ??= new PetSettings();
            Pet.Volume = Math.Clamp(Pet.Volume, 0, 100);
            Pet.Pets ??= new ObservableCollection<PetConfig>();
            // The single cat from before becomes the first pet, keeping its settings.
            if (Pet.Pets.Count == 0)
                Pet.Pets.Add(new PetConfig { Name = "Shadow", Species = "Cat", Skin = "Black", Voice = "Cat", Size = Pet.Size, Activity = Pet.Activity, SwatWindows = Pet.SwatWindows, PlayWithPointer = Pet.PlayWithPointer });
            foreach (var p in Pet.Pets.ToList()) { if (p == null) Pet.Pets.Remove(p); else p.Normalize(); }
            while (Pet.Pets.Count > 12) Pet.Pets.RemoveAt(Pet.Pets.Count - 1);
            if (Array.IndexOf(WeatherSettings.Modes, Weather.Mode) < 0) Weather.Mode = "Off";
            Weather.Amount = Math.Clamp(Weather.Amount, 5, 100);
            Weather.Wind = Math.Clamp(Weather.Wind, 0, 100);
            Clipboard ??= new ClipboardSettings();
            Clipboard.Pinned ??= new List<string>();
            Expander ??= new ExpanderSettings();
            Expander.Snippets ??= new ObservableCollection<TextSnippet>();
            Remap ??= new RemapSettings();
            Remap.Keys ??= new ObservableCollection<KeyRemap>();
            Focus ??= new FocusSettings();
            Power ??= new PowerSettings();
            Dock ??= new DockSettings();
            Dock.Items ??= new ObservableCollection<string>();
            Scripts ??= new ScriptSettings();
            if (string.IsNullOrWhiteSpace(Scripts.Folder)) Scripts.Folder = Path.Combine(AppPaths.DataDir, "Scripts");
            Sync ??= new SyncSettings();
            Tools ??= new ToolsSettings();
        }
    }
}
