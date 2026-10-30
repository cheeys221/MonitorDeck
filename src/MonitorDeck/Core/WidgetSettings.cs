using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MonitorDeck.Core
{
    public sealed class WidgetSettings
    {
        public static readonly string[] Corners = { "Top left", "Top right", "Bottom left", "Bottom right" };

        public bool Enabled { get; set; } = true;
        public ObservableCollection<WidgetConfig> Items { get; set; } = new ObservableCollection<WidgetConfig>();
        /// <summary>Named sets of widgets ("Work", "Gaming"); a widget with no page shows on every page.</summary>
        public ObservableCollection<string> Pages { get; set; } = new ObservableCollection<string>();
        public string CurrentPage { get; set; } = "";
        /// <summary>Keep widgets hidden until the mouse goes into a screen corner.</summary>
        public bool ShowOnHover { get; set; }
        public string HoverCorner { get; set; } = "Top right";
    }

    /// <summary>One desktop widget: what it shows, where it sits and how it looks.</summary>
    public sealed class WidgetConfig : Observable
    {
        public const string Clock = "Clock", Calendar = "Calendar", SystemMonitor = "System monitor", Disks = "Disk space",
            Network = "Network speed", Battery = "Battery", Note = "Sticky note", Launcher = "App launcher",
            Countdown = "Countdown", Photo = "Photo frame", Weather = "Weather", Custom = "Custom text",
            Media = "Media player", Todo = "To-do list", Clipboard = "Clipboard history", Temps = "Temperatures & GPU",
            News = "News feed", Timer = "Timer & stopwatch", WorldClock = "World clock", FolderBox = "Folder box", StatusBoard = "Status board",
            Web = "Web page";

        public static readonly string[] Types = { Clock, Calendar, SystemMonitor, Disks, Network, Battery, Note, Launcher, Countdown, Photo, Weather,
            Media, Todo, Clipboard, Temps, News, Timer, WorldClock, FolderBox, StatusBoard, Web, Custom };
        /// <summary>Dark frosted glass for web page widgets.</summary>
        public const string WebGlassTint = "#0C0D10";
        public const int WebGlassOpacity = 72;
        public static readonly string[] Layers = { "On the desktop", "Always on top" };
        public static readonly string[] ClockStyles = { "Digital", "Analog" };
        public static readonly string[] Alignments = { "Left", "Center", "Right" };

        string _type = Clock, _title = "", _text = "", _path = "", _style = "Digital", _layer = "On the desktop";
        string _background = "#1B1D24", _foreground = "#FFFFFF", _accent = "#4C9EFF", _align = "Center", _font = "Segoe UI Variable Display";
        int _opacity = 40, _corner = 18, _scale = 100, _fontSize = 28, _width = 0;
        bool _locked, _blur = true, _showSeconds, _visible = true, _use24h;
        DateTime _target = DateTime.Today.AddDays(30);

        string _page = "";
        int _boxW, _boxH;
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        /// <summary>Size you dragged the widget to (0 = fit its content automatically).</summary>
        public int BoxWidth { get => _boxW; set => Set(ref _boxW, value); }
        public int BoxHeight { get => _boxH; set => Set(ref _boxH, value); }
        /// <summary>Which widget page this belongs to ("" = every page).</summary>
        public string Page { get => _page; set => Set(ref _page, value ?? ""); }
        public string Type { get => _type; set { if (Set(ref _type, value)) Raise(nameof(Display)); } }
        /// <summary>Optional heading (countdown event name, note title, launcher name, weather city label...).</summary>
        public string Title { get => _title; set { if (Set(ref _title, value)) Raise(nameof(Display)); } }
        /// <summary>Note text, custom-widget template, or weather city.</summary>
        public string Text { get => _text; set => Set(ref _text, value); }
        /// <summary>Photo file or folder.</summary>
        public string Path { get => _path; set => Set(ref _path, value); }
        public string Style { get => _style; set => Set(ref _style, value); }
        public string Layer { get => _layer; set => Set(ref _layer, value); }
        public string Background { get => _background; set => Set(ref _background, value); }
        public string Foreground { get => _foreground; set => Set(ref _foreground, value); }
        public string Accent { get => _accent; set => Set(ref _accent, value); }
        public string Align { get => _align; set => Set(ref _align, value); }
        public string Font { get => _font; set => Set(ref _font, value); }
        /// <summary>Background strength, 0–100.</summary>
        public int Opacity { get => _opacity; set => Set(ref _opacity, value); }
        public int Corner { get => _corner; set => Set(ref _corner, value); }
        /// <summary>Overall size in percent.</summary>
        public int Scale { get => _scale; set => Set(ref _scale, value); }
        public int FontSize { get => _fontSize; set => Set(ref _fontSize, value); }
        /// <summary>Fixed width for text widgets (0 = fit the text).</summary>
        public int Width { get => _width; set => Set(ref _width, value); }
        public bool Locked { get => _locked; set => Set(ref _locked, value); }
        /// <summary>Frosted-glass background.</summary>
        public bool Blur { get => _blur; set => Set(ref _blur, value); }
        public bool ShowSeconds { get => _showSeconds; set => Set(ref _showSeconds, value); }
        public bool Use24Hour { get => _use24h; set => Set(ref _use24h, value); }
        public bool Visible { get => _visible; set => Set(ref _visible, value); }
        public DateTime Target { get => _target; set => Set(ref _target, value); }
        /// <summary>Apps, files or web links shown by the launcher widget.</summary>
        public ObservableCollection<string> Items { get; set; } = new ObservableCollection<string>();

        /// <summary>Screen position in physical pixels (null = not placed yet).</summary>
        public int? X { get; set; }
        public int? Y { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public string Display => string.IsNullOrWhiteSpace(Title) ? Type : $"{Type} — {Title}";

        /// <summary>Sensible starting values for each kind of widget.</summary>
        public static WidgetConfig Create(string type)
        {
            var w = new WidgetConfig { Type = type };
            switch (type)
            {
                case Note: w.Background = "#F5D547"; w.Foreground = "#2B2410"; w.Opacity = 95; w.Blur = false; w.Text = "Double-click to edit me"; w.FontSize = 15; w.Font = "Segoe Print"; w.Corner = 6; break;
                case Countdown: w.Title = "Vacation"; break;
                case Weather: w.Text = "London"; break;
                case Launcher: w.Title = "Apps"; break;
                case Custom: w.Text = "{time}\n{date:dddd, d MMMM}\nCPU {cpu}  ·  RAM {ram}"; w.FontSize = 22; break;
                case Photo: w.Corner = 14; break;
                case Todo: w.Title = "To do"; w.Items.Add("Try MonitorDeck widgets"); break;
                case News: w.Title = "News"; w.Text = "https://feeds.bbci.co.uk/news/rss.xml"; break;
                case Timer: w.Text = "25"; break;
                case StatusBoard: w.Text = "Example - status board"; Scripts.EnsureStatusExample(); break;
                case FolderBox:
                    w.Title = "Box";
                    w.Path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Box " + DateTime.Now.ToString("HHmmss"));
                    w.BoxWidth = 320; w.BoxHeight = 220;
                    break;
                case Web:
                    w.Title = "ChatGPT"; w.Text = "https://chatgpt.com/";
                    w.Background = WebGlassTint; w.Opacity = WebGlassOpacity; w.Blur = true; w.Corner = 12;
                    w.BoxWidth = 420; w.BoxHeight = 600;
                    break;
                case WorldClock: w.Items.Add("GMT Standard Time"); w.Items.Add("Eastern Standard Time"); w.Items.Add("Tokyo Standard Time"); break;
            }
            return w;
        }
    }
}
