using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MonitorDeck.Core;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Press a hotkey, type what you want ("move to monitor 2", "dim", "notepad", "taskbar settings"),
    /// press Enter. Window actions apply to the window that was active before the palette opened.
    /// </summary>
    public sealed class CommandPalette : GlassPanel
    {
        static CommandPalette _open;

        sealed class Entry
        {
            public string Title, Subtitle, Glyph, Keywords;
            public ImageSource Icon;
            public Action Run;
        }

        static readonly (string Page, string Name)[] SettingsPages =
        {
            ("PageMonitors", "Monitors"), ("PageHotkeys", "Hotkeys"), ("PageWindows", "Window management"), ("PageWallpaper", "Wallpaper"),
            ("PageFading", "Monitor fading"), ("PageTaskbars", "Taskbars"), ("PageStart", "Start menu"), ("PageWidgets", "Desktop widgets"),
            ("PageScenes", "Scenes"), ("PageTools", "Tools"), ("PageLook", "Look & feel"), ("PageMouse", "Mouse"), ("PageTriggers", "Triggers"), ("PageGeneral", "General"),
        };

        readonly Engine _engine;
        readonly IntPtr _target;
        readonly TextBox _box = new TextBox { FontSize = 16, Padding = new Thickness(22, 10, 12, 10) };
        readonly StackPanel _list = new StackPanel();
        readonly List<Entry> _all = new List<Entry>();
        List<(Border Row, Entry Entry)> _shown = new List<(Border, Entry)>();
        int _selected;

        public static void Toggle(Engine engine, IntPtr target)
        {
            if (_open != null) { _open.CloseAnimated(); return; }
            var p = new CommandPalette(engine, target);
            _open = p;
            p.Closed += (s, e) => _open = null;
            p.ShowCentered(Monitors.FromCursor(), 0.22);
            p._box.Focus();
        }

        CommandPalette(Engine engine, IntPtr target)
        {
            _engine = engine;
            _target = target;
            Title = "MonitorDeck command palette";

            var root = new StackPanel { Width = 620, Margin = new Thickness(14) };
            var boxHost = new Grid();
            boxHost.Children.Add(_box);
            var icon = Glyph("", 16, AppTheme.Accent);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new Thickness(13, 0, 0, 0);
            icon.IsHitTestVisible = false;
            boxHost.Children.Add(icon);
            var hint = Label("Type a command, app or setting…", 16, AppTheme.Dim);
            hint.Margin = new Thickness(40, 0, 0, 0);
            hint.IsHitTestVisible = false;
            boxHost.Children.Add(hint);
            root.Children.Add(boxHost);
            _list.Margin = new Thickness(0, 10, 0, 0);
            root.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;

            BuildEntries();
            _box.TextChanged += (s, e) => { hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Filter(); };
            _box.PreviewKeyDown += OnKey;
            Filter();
        }

        void BuildEntries()
        {
            foreach (var a in _engine.Actions.All)
            {
                var action = a;
                _all.Add(new Entry
                {
                    Title = a.Name,
                    Subtitle = a.Category + (a.NeedsWindow ? " · applies to the active window" : ""),
                    Glyph = a.NeedsWindow ? "" : "",
                    Keywords = a.Category + " " + a.Id,
                    Run = () => _engine.RunAction(action.Id, "", _target),
                });
            }
            foreach (var (page, name) in SettingsPages)
            {
                var p = page;
                _all.Add(new Entry { Title = name + " settings", Subtitle = "Open MonitorDeck settings", Glyph = Menus.Settings, Keywords = "settings options preferences", Run = () => _engine.ShowSettings(p) });
            }
            foreach (var sc in _engine.Settings.Pro.Scenes)
            {
                var name = sc.Name;
                _all.Add(new Entry { Title = "Scene: " + name, Subtitle = "Apply this scene", Glyph = "", Keywords = "scene mode", Run = () => _engine.Scenes.Apply(name) });
            }
            foreach (var script in Scripts.List())
            {
                var name = script;
                _all.Add(new Entry { Title = "Script: " + name, Subtitle = "Run your script", Glyph = "", Keywords = "script run", Run = () => Scripts.Run(name) });
            }
            foreach (var app in Shell.Apps())
            {
                var id = app.Id;
                _all.Add(new Entry { Title = app.Name, Subtitle = "App", Keywords = "open launch run", Run = () => Shell.Open(id), Icon = null, Glyph = null });
            }
        }

        void Filter()
        {
            var q = _box.Text.Trim();
            var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            IEnumerable<Entry> hits = _all;
            if (words.Length > 0)
                hits = _all.Where(e => words.All(w => (e.Title + " " + e.Keywords).IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0))
                           .OrderBy(e => e.Title.StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 0 : e.Title.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 ? 1 : 2)
                           .ThenBy(e => e.Subtitle == "App" ? 1 : 0)
                           .ThenBy(e => e.Title.Length);
            else hits = _all.Where(e => e.Subtitle != "App");

            _list.Children.Clear();
            _shown = new List<(Border, Entry)>();
            foreach (var e in hits.Take(9))
            {
                var entry = e;
                if (entry.Subtitle == "App" && entry.Icon == null)
                {
                    var app = Shell.Apps().FirstOrDefault(a => a.Name == entry.Title);
                    entry.Icon = app == null ? null : Shell.Icon(app.Id, 32);
                }
                var row = StartMenu.Row(entry.Icon, entry.Title, entry.Icon == null ? entry.Glyph : null, entry.Subtitle);
                var host = Tile(row, () => RunEntry(entry), new Thickness(12, 7, 12, 7));
                _list.Children.Add(host);
                _shown.Add((host, entry));
            }
            if (_shown.Count == 0)
            {
                var none = Label("No matches", 13, AppTheme.Dim);
                none.Margin = new Thickness(12, 8, 0, 6);
                _list.Children.Add(none);
            }
            _selected = 0;
            Highlight();
        }

        void Highlight()
        {
            for (int i = 0; i < _shown.Count; i++)
                _shown[i].Row.Background = i == _selected ? AppTheme.Hover : Brushes.Transparent;
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (_shown.Count == 0) return;
            if (e.Key == Key.Down) { _selected = (_selected + 1) % _shown.Count; Highlight(); e.Handled = true; }
            else if (e.Key == Key.Up) { _selected = (_selected - 1 + _shown.Count) % _shown.Count; Highlight(); e.Handled = true; }
            else if (e.Key == Key.Enter) { RunEntry(_shown[_selected].Entry); e.Handled = true; }
        }

        void RunEntry(Entry e)
        {
            CloseAnimated();
            // Give focus back to the original window first so window actions land on it.
            if (_target != IntPtr.Zero) WindowUtil.Activate(_target);
            Dispatcher.BeginInvoke(new Action(() => e.Run()), System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}
