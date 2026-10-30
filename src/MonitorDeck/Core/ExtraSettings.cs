using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace MonitorDeck.Core
{
    /// <summary>MonitorDeck's own Start menu.</summary>
    public sealed class StartMenuSettings
    {
        public bool Enabled { get; set; }
        public bool ShowRecent { get; set; } = true;
        public bool ShowPowerButtons { get; set; } = true;
        /// <summary>Pressing the Windows key on its own opens this Start menu instead of Windows' Start (key combinations like Win+E still work).</summary>
        public bool WinKey { get; set; } = true;
        /// <summary>A column of system places (your folders, This PC, Control Panel…) that open in one click, with folders opening as cascading menus.</summary>
        public bool ShowPlaces { get; set; } = true;
        /// <summary>Search also finds files and folders in your user folders.</summary>
        public bool SearchFiles { get; set; } = true;
        /// <summary>Search also finds Windows settings and Control Panel tools.</summary>
        public bool SearchSettings { get; set; } = true;
        public ObservableCollection<string> Pinned { get; set; } = new ObservableCollection<string>();
    }

    /// <summary>Drag a window into zones (snap layouts).</summary>
    public sealed class ZoneSettings
    {
        public const string TriggerTopEdge = "Drag the window to the top of the screen";
        public const string TriggerCtrl = "Hold Ctrl while dragging";
        public const string TriggerAlways = "Always while dragging";
        public static readonly string[] Triggers = { TriggerTopEdge, TriggerCtrl, TriggerAlways };
        public static readonly string[] Layouts = { "Halves", "Thirds", "Quarters", "Two thirds + one third", "One third + two thirds", "Center focus", "Grid" };

        public bool Enabled { get; set; }
        public string Trigger { get; set; } = TriggerTopEdge;
        public string Layout { get; set; } = "Halves";
        /// <summary>Per-monitor layout overrides (device name → layout name).</summary>
        public Dictionary<string, string> MonitorLayouts { get; set; } = new Dictionary<string, string>();
        public int GridColumns { get; set; } = 3;
        public int GridRows { get; set; } = 2;
        public int Gap { get; set; } = 8;
    }

    /// <summary>Alt+Tab replacement.</summary>
    public sealed class SwitcherSettings
    {
        public bool Enabled { get; set; }
        public bool OnlyCurrentMonitor { get; set; }
        public bool ShowPreviews { get; set; } = true;
    }

    /// <summary>Re-open apps where they were last closed.</summary>
    public sealed class WindowMemorySettings
    {
        public bool Enabled { get; set; }
        public string ExcludedProcesses { get; set; } = "";
        public Dictionary<string, RememberedPlace> Places { get; set; } = new Dictionary<string, RememberedPlace>();
    }

    public sealed class RememberedPlace
    {
        public int Left { get; set; }
        public int Top { get; set; }
        public int Right { get; set; }
        public int Bottom { get; set; }
        public bool Maximized { get; set; }
    }

    /// <summary>Look-related taskbar settings that can be saved as a theme or set per monitor.</summary>
    public sealed class TaskbarLook : Observable
    {
        string _name = "", _device = "";
        public string Name { get => _name; set => Set(ref _name, value); }
        /// <summary>For per-monitor overrides: the monitor's device name.</summary>
        public string DeviceName { get => _device; set => Set(ref _device, value); }
        public string Edge { get; set; } = "Bottom";
        public int Size { get; set; }
        public string Style { get; set; } = "Acrylic";
        public int Opacity { get; set; } = 80;
        public string TintColor { get; set; } = "#1B1D24";
        public string Alignment { get; set; } = "Left";
        public bool IconsOnly { get; set; }
        public int IconScale { get; set; } = 100;
        public int IconSpacing { get; set; } = 4;
        public int ButtonWidth { get; set; } = 190;
        public string StartIcon { get; set; } = "Tiles";
        public bool AutoHide { get; set; }

        [JsonIgnore] public string Display => string.IsNullOrWhiteSpace(Name) ? DeviceName : Name;

        public static TaskbarLook From(TaskbarSettings s, string name) => new TaskbarLook
        {
            Name = name, Edge = s.Edge, Size = s.Size, Style = s.Style, Opacity = s.Opacity, TintColor = s.TintColor,
            Alignment = s.Alignment, IconsOnly = s.IconsOnly, IconScale = s.IconScale, IconSpacing = s.IconSpacing,
            ButtonWidth = s.ButtonWidth, StartIcon = s.StartIcon, AutoHide = s.AutoHide,
        };

        public void ApplyTo(TaskbarSettings s)
        {
            s.Edge = Edge; s.Size = Size; s.Style = Style; s.Opacity = Opacity; s.TintColor = TintColor;
            s.Alignment = Alignment; s.IconsOnly = IconsOnly; s.IconScale = IconScale; s.IconSpacing = IconSpacing;
            s.ButtonWidth = ButtonWidth; s.StartIcon = StartIcon; s.AutoHide = AutoHide;
        }
    }

    /// <summary>Extra wallpaper sources: daily picture, time of day, live (animated) wallpaper.</summary>
    public sealed class WallpaperExtras : Observable
    {
        public static readonly string[] LiveKinds = { "Video file", "Aurora", "Floating bubbles", "Starfield", "Gradient waves" };

        string _morning = "", _day = "", _evening = "", _night = "", _video = "";
        public bool DailyEnabled { get; set; }
        /// <summary>Market code for the daily picture, e.g. en-US.</summary>
        public string DailyMarket { get; set; } = "en-US";

        public bool ScheduleEnabled { get; set; }
        public string MorningImage { get => _morning; set => Set(ref _morning, value); }
        public string DayImage { get => _day; set => Set(ref _day, value); }
        public string EveningImage { get => _evening; set => Set(ref _evening, value); }
        public string NightImage { get => _night; set => Set(ref _night, value); }
        public int MorningHour { get; set; } = 6;
        public int DayHour { get; set; } = 10;
        public int EveningHour { get; set; } = 17;
        public int NightHour { get; set; } = 21;

        public bool LiveEnabled { get; set; }
        public string LiveKind { get; set; } = "Aurora";
        public string LiveVideo { get => _video; set => Set(ref _video, value); }
        public bool LivePauseFullscreen { get; set; } = true;
        public bool LivePauseOnBattery { get; set; } = true;
        public bool LiveMuted { get; set; } = true;
        public string LiveColor1 { get; set; } = "#4C9EFF";
        public string LiveColor2 { get; set; } = "#9B6BFF";
    }

    /// <summary>App-wide look and maintenance options.</summary>
    public sealed class GeneralExtras
    {
        public static readonly string[] Themes = { "Dark", "Light", "Follow Windows" };
        public string Theme { get; set; } = "Dark";
        /// <summary>"Automatic", "°C" or "°F" (see <see cref="Units"/>).</summary>
        public string TemperatureUnit { get; set; } = "Automatic";
        /// <summary>"Automatic", "12-hour" or "24-hour".</summary>
        public string ClockFormat { get; set; } = "Automatic";
        public bool CommandPalette { get; set; } = true;
        public bool AutoUpdate { get; set; }
        /// <summary>GitHub repository ("owner/name") whose releases contain MonitorDeckSetup.exe.</summary>
        public string UpdateRepo { get; set; } = "";
        public DateTime LastUpdateCheck { get; set; }
        public string SkippedVersion { get; set; } = "";
    }
}
