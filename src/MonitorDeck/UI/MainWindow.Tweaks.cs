using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using MonitorDeck.Core;

namespace MonitorDeck.UI
{
    /// <summary>Taskbar style presets, full right-click menus, and Windows' accent color.</summary>
    public partial class MainWindow
    {
        // ---------------- taskbar style presets ----------------

        void TaskbarPreset_Click(object sender, RoutedEventArgs e)
        {
            var name = (sender as FrameworkElement)?.Tag as string;
            var t = _engine.Settings.Taskbar;
            void Look(string style, string tint, int opacity, string align, string start, int size, int scale, int spacing, bool segments = false, bool startLeft = false)
            {
                t.Style = style; t.TintColor = tint; t.Opacity = opacity; t.Alignment = align; t.IconsOnly = true;
                t.StartIcon = start; t.Size = size; t.IconScale = scale; t.IconSpacing = spacing; t.Segments = segments; t.StartOnLeft = startLeft;
            }
            switch (name)
            {
                case "Windows 11": Look("Acrylic", "#1C1D22", 75, "Center", "Tiles", 48, 100, 4); break;
                case "Windows 10": Look("Acrylic", "#202020", 85, "Left", "Tiles", 40, 100, 2); break;
                case "Windows 8": Look("Transparent", "#1E3A5F", 72, "Left", "Tiles", 40, 100, 2); break;
                case "Windows 7": Look("Blur", "#2A4A6E", 40, "Left", "Circle", 40, 110, 4); break;
                case "Segments": Look("Transparent", "#20232B", 82, "Center", "Tiles", 48, 100, 4, segments: true, startLeft: true); name = "floating segments"; break;
                default: return;
            }
            DataContext = null;
            DataContext = _engine.Settings;
            ApplyNow();
            SetStatus($"Taskbar set to the {name} style.");
        }

        // ---------------- full right-click menus ----------------

        void ClassicMenusBox_Loaded(object sender, RoutedEventArgs e) => ClassicMenusBox.IsChecked = ShellTweaks.ClassicContextMenus;

        void ClassicMenus_Click(object sender, RoutedEventArgs e)
        {
            bool on = ClassicMenusBox.IsChecked == true;
            ShellTweaks.ClassicContextMenus = on;
            ClassicMenusBox.IsChecked = ShellTweaks.ClassicContextMenus;
            SetStatus(on ? "Full right-click menus are on. Restart File Explorer to see them." : "Back to Windows 11's right-click menus. Restart File Explorer to see the change.");
        }

        async void RestartExplorer_Click(object sender, RoutedEventArgs e)
        {
            SetStatus("Restarting File Explorer…");
            await Task.Run(ShellTweaks.RestartExplorer);
            // Windows' taskbar comes back with Explorer; give it a moment, then put MonitorDeck's taskbars back in charge.
            await Task.Delay(2500);
            try { _engine.Taskbars?.Rebuild(); } catch (Exception ex) { Log.Error(ex, "Taskbars after Explorer restart"); }
            SetStatus("File Explorer restarted.");
        }

        // ---------------- accent color ----------------

        void AccentApply_Click(object sender, RoutedEventArgs e)
        {
            var w = _engine.Settings.Pro.Windows;
            Color c;
            try { c = (Color)ColorConverter.ConvertFromString(w.WindowsAccent); }
            catch { SetStatus("That accent color isn't a color (try #3FA37C)."); return; }
            // Keep Windows' own color the first time, so it can be put back.
            if (string.IsNullOrEmpty(w.AccentBackup)) w.AccentBackup = ShellTweaks.BackupAccent();
            ShellTweaks.SetAccent(c, w.AccentTitleBars);
            _engine.Save();
            SetStatus("Windows' accent color changed.");
        }

        void AccentRestore_Click(object sender, RoutedEventArgs e)
        {
            var w = _engine.Settings.Pro.Windows;
            if (string.IsNullOrEmpty(w.AccentBackup)) { SetStatus("MonitorDeck hasn't changed Windows' accent color."); return; }
            ShellTweaks.RestoreAccent(w.AccentBackup);
            w.AccentBackup = "";
            _engine.Save();
            SetStatus("Windows' own accent color is back.");
        }
    }
}
