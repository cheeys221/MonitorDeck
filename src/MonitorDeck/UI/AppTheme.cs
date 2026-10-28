using System;
using System.Windows;
using System.Windows.Media;
using MonitorDeck.Core;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Dark or light look for the settings app, menus and glass panels. "Follow Windows" uses the
    /// app mode chosen in Windows Settings › Personalization › Colors.
    /// </summary>
    public static class AppTheme
    {
        static string _choice = "Dark";
        static bool _hooked;

        public static bool IsLight { get; private set; }
        public static event Action Changed;

        // Text and tint colors for glass panels, menus and flyouts.
        public static Color GlassTint => IsLight ? Color.FromArgb(0xB8, 0xF3, 0xF4, 0xF8) : Color.FromArgb(0xA8, 0x1A, 0x1C, 0x24);
        public static Brush Text => IsLight ? Frozen(Color.FromRgb(0x16, 0x18, 0x1F)) : Frozen(Color.FromRgb(0xF2, 0xF4, 0xF8));
        public static Brush Dim => IsLight ? Frozen(Color.FromRgb(0x55, 0x5C, 0x6C)) : Frozen(Color.FromRgb(0xA0, 0xA7, 0xB8));
        public static Brush Hover => IsLight ? Frozen(Color.FromArgb(0x18, 0, 0, 0)) : Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        public static Brush Accent => Frozen(Color.FromRgb(0x4C, 0x9E, 0xFF));

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static void Apply(string choice)
        {
            _choice = choice ?? "Dark";
            if (!_hooked)
            {
                _hooked = true;
                Microsoft.Win32.SystemEvents.UserPreferenceChanged += (s, e) =>
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => { if (_choice == "Follow Windows") Update(); }));
            }
            Update();
        }

        static bool WindowsUsesLight()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
            }
            catch { return false; }
        }

        static void Update()
        {
            bool light = _choice == "Light" || (_choice == "Follow Windows" && WindowsUsesLight());
            IsLight = light;
            var r = Application.Current.Resources;
            void Set(string key, string dark, string lightColor) => r[key] = Frozen((Color)ColorConverter.ConvertFromString(light ? lightColor : dark));
            Set("BgBrush", "#16181F", "#F3F4F7");
            Set("SidebarBrush", "#121419", "#E9EBF0");
            Set("SurfaceBrush", "#1E212A", "#FFFFFF");
            Set("SurfaceRaisedBrush", "#252934", "#F1F3F7");
            Set("SurfaceHoverBrush", "#2C303C", "#E6E9EF");
            Set("InputBrush", "#13151B", "#FFFFFF");
            Set("StrokeBrush", "#2F3442", "#D6DAE2");
            Set("StrokeHoverBrush", "#454C5E", "#B8BECB");
            Set("TextBrush", "#EEF0F5", "#16181F");
            Set("TextDimBrush", "#A0A7B8", "#5A6172");
            Set("AccentSoftBrush", "#263A5C", "#D6E6FF");
            // Menus and glass panels
            r["MenuTextBrush"] = Text;
            r["MenuDimBrush"] = Dim;
            r["MenuHoverBrush"] = light ? Frozen(Color.FromArgb(0x26, 0x2F, 0x6F, 0xDB)) : Frozen(Color.FromArgb(0x33, 0x4C, 0x9E, 0xFF));
            Changed?.Invoke();
        }
    }
}
