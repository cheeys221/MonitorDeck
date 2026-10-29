using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// MonitorDeck's own Start menu: search, pinned apps, every installed app, recent files and power buttons.
    /// </summary>
    public sealed class StartMenu : GlassPanel
    {
        static StartMenu _open;
        static readonly object ToggleKey = new object();
        readonly Engine _engine;
        readonly StartMenuSettings _s;
        readonly TextBox _search;
        readonly ContentControl _body = new ContentControl();
        readonly List<(FrameworkElement Row, Action Run)> _results = new List<(FrameworkElement, Action)>();
        int _selected;

        static readonly string[] DefaultPinNames = { "File Explorer", "Settings", "Microsoft Edge", "Google Chrome", "Firefox", "Notepad", "Calculator", "Photos", "Terminal", "Paint", "Microsoft Store", "Snipping Tool" };

        /// <summary>Opens the Start menu next to a taskbar's Start button, or closes it if it's open.</summary>
        public static void Toggle(Engine engine, RECT? anchor, string edge)
        {
            if (_open != null) { _open.CloseAnimated(); return; }
            if (PopupToggle.JustClosed(ToggleKey)) return; // the click on Start already closed it
            var menu = new StartMenu(engine);
            _open = menu;
            menu.Closed += (s, e) => { _open = null; PopupToggle.Closed(ToggleKey); };
            if (anchor is RECT r) menu.ShowNear(r, edge);
            else
            {
                var m = Monitors.FromCursor();
                menu.ShowAtPixels((w, h) => (m.WorkArea.Left + 12, m.WorkArea.Bottom - h - 12));
            }
            menu._search.Focus();
        }

        StartMenu(Engine engine)
        {
            _engine = engine;
            _s = engine.Settings.StartMenu;
            Title = "MonitorDeck Start";

            var root = new DockPanel { Width = 600, Margin = new Thickness(22, 20, 22, 0) };

            // Search box
            _search = new TextBox
            {
                FontSize = 14,
                Padding = new Thickness(18, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 16),
            };
            var searchHost = new Grid();
            searchHost.Children.Add(_search);
            var lens = Glyph("", 14, AppTheme.Dim);
            lens.HorizontalAlignment = HorizontalAlignment.Left;
            lens.Margin = new Thickness(12, 0, 0, 16);
            lens.IsHitTestVisible = false;
            searchHost.Children.Add(lens);
            var hint = Label("Search apps and recent files", 14, AppTheme.Dim);
            hint.Margin = new Thickness(36, 0, 0, 16);
            hint.IsHitTestVisible = false;
            searchHost.Children.Add(hint);
            _search.TextChanged += (s, e) =>
            {
                hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_search.Text.Length == 0) ShowHome(); else ShowSearch(_search.Text);
            };
            _search.PreviewKeyDown += OnSearchKey;
            DockPanel.SetDock(searchHost, Dock.Top);
            root.Children.Add(searchHost);

            // Footer: user and power buttons
            var footer = BuildFooter();
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            _body.Height = 470;
            root.Children.Add(_body);
            Content = root;
            ShowHome();
        }

        // ---------------- pages ----------------

        void ShowHome()
        {
            var stack = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
            var all = Tile(Row(null, "All apps", "", rightGlyph: true), ShowAllApps, new Thickness(10, 4, 8, 4));
            DockPanel.SetDock(all, Dock.Right);
            head.Children.Add(all);
            head.Children.Add(Label("Pinned", 14, null, FontWeights.SemiBold));
            stack.Children.Add(head);

            var grid = new WrapPanel();
            foreach (var target in PinnedTargets().Take(18))
            {
                var t = target;
                var tile = new StackPanel { Width = 84 };
                var icon = new Image { Source = Shell.Icon(t, 48), Width = 32, Height = 32, Margin = new Thickness(0, 4, 0, 6) };
                tile.Children.Add(icon);
                var name = Label(Shell.DisplayName(t), 12);
                name.HorizontalAlignment = HorizontalAlignment.Center;
                name.MaxWidth = 80;
                tile.Children.Add(name);
                var host = Tile(tile, () => Launch(t), new Thickness(4, 8, 4, 8));
                host.Margin = new Thickness(6, 2, 6, 6);
                host.MouseRightButtonUp += (s, e) => { ItemMenu(t, pinned: true); e.Handled = true; };
                grid.Children.Add(host);
            }
            stack.Children.Add(grid);

            if (_s.ShowRecent)
            {
                stack.Children.Add(Spacer(14));
                var rhead = Label("Recent", 14, null, FontWeights.SemiBold);
                rhead.Margin = new Thickness(4, 0, 0, 6);
                stack.Children.Add(rhead);
                var recent = new UniformGrid2(2);
                foreach (var r in Shell.Recent(6))
                {
                    var item = r;
                    var row = Row(Shell.Icon(item.Target, 32), item.Name, null, item.When.ToString("g"));
                    var host = Tile(row, () => { Shell.Open(item.Target); CloseAnimated(); });
                    host.MouseRightButtonUp += (s, e) =>
                    {
                        var menu = Menus.New();
                        menu.Items.Add(Menus.Item("Open", Menus.NewWindow, () => { Shell.Open(item.Target); CloseAnimated(); }));
                        menu.Items.Add(Menus.Item("Show in folder", "", () => { Shell.ShowInFolder(item.Target); CloseAnimated(); }));
                        menu.IsOpen = true;
                        e.Handled = true;
                    };
                    recent.Add(host);
                }
                stack.Children.Add(recent.Root);
            }
            _body.Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        void ShowAllApps()
        {
            var stack = new StackPanel();
            var back = Tile(Row(null, "Back", ""), ShowHome, new Thickness(8, 4, 10, 4));
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.Margin = new Thickness(0, 0, 0, 8);
            stack.Children.Add(back);
            char last = '\0';
            foreach (var app in Shell.Apps())
            {
                char letter = char.ToUpperInvariant(app.Name.FirstOrDefault(char.IsLetterOrDigit));
                if (!char.IsLetter(letter)) letter = '#';
                if (letter != last)
                {
                    last = letter;
                    var l = Label(letter.ToString(), 13, AppTheme.Accent, FontWeights.SemiBold);
                    l.Margin = new Thickness(10, 10, 0, 2);
                    stack.Children.Add(l);
                }
                var a = app;
                var host = Tile(Row(Shell.Icon(a.Id, 32), a.Name), () => Launch(a.Id), new Thickness(10, 5, 10, 5));
                host.MouseRightButtonUp += (s, e) => { ItemMenu(a.Id, pinned: _s.Pinned.Contains(a.Id)); e.Handled = true; };
                stack.Children.Add(host);
            }
            _body.Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        void ShowSearch(string query)
        {
            _results.Clear();
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool Match(string s) => words.All(w => s.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0);
            int Score(string s) => s.StartsWith(query, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1;

            var stack = new StackPanel();
            var apps = Shell.Apps().Where(a => Match(a.Name)).OrderBy(a => Score(a.Name)).ThenBy(a => a.Name.Length).Take(8).ToList();
            if (apps.Count > 0) stack.Children.Add(Section("Apps"));
            foreach (var a in apps)
            {
                var app = a;
                AddResult(stack, Row(Shell.Icon(app.Id, 32), app.Name, null, "App"), () => Launch(app.Id));
            }
            var files = Shell.Recent(60).Where(r => Match(r.Name)).Take(6).ToList();
            if (files.Count > 0) stack.Children.Add(Section("Recent files"));
            foreach (var f in files)
            {
                var file = f;
                AddResult(stack, Row(Shell.Icon(file.Target, 32), file.Name, null, System.IO.Path.GetDirectoryName(file.Target)), () => { Shell.Open(file.Target); CloseAnimated(); });
            }
            if (_results.Count == 0)
            {
                var none = Label($"Nothing found for \"{query}\"", 13, AppTheme.Dim);
                none.Margin = new Thickness(8, 20, 0, 0);
                stack.Children.Add(none);
            }
            _selected = 0;
            Highlight();
            _body.Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        void AddResult(Panel stack, FrameworkElement row, Action run)
        {
            var host = Tile(row, run, new Thickness(10, 6, 10, 6));
            stack.Children.Add(host);
            _results.Add((host, run));
        }

        void Highlight()
        {
            for (int i = 0; i < _results.Count; i++)
                ((Border)_results[i].Row).Background = i == _selected ? AppTheme.Hover : Brushes.Transparent;
        }

        void OnSearchKey(object sender, KeyEventArgs e)
        {
            if (_results.Count == 0) { if (e.Key == Key.Enter && _search.Text.Length == 0) e.Handled = true; return; }
            if (e.Key == Key.Down) { _selected = (_selected + 1) % _results.Count; Highlight(); e.Handled = true; }
            else if (e.Key == Key.Up) { _selected = (_selected - 1 + _results.Count) % _results.Count; Highlight(); e.Handled = true; }
            else if (e.Key == Key.Enter) { _results[_selected].Run(); e.Handled = true; }
        }

        // ---------------- pieces ----------------

        IEnumerable<string> PinnedTargets()
        {
            if (_s.Pinned.Count > 0) return _s.Pinned;
            var apps = Shell.Apps();
            return DefaultPinNames.Select(n => apps.FirstOrDefault(a => string.Equals(a.Name, n, StringComparison.OrdinalIgnoreCase)))
                                  .Where(a => a != null).Select(a => a.Id);
        }

        void Launch(string target)
        {
            Shell.Open(target);
            CloseAnimated();
        }

        void ItemMenu(string target, bool pinned)
        {
            var menu = Menus.New(Menus.Header(Shell.Icon(target, 32), Shell.DisplayName(target), null));
            menu.Items.Add(Menus.Item("Open", Menus.NewWindow, () => Launch(target)));
            menu.Items.Add(Menus.Item(pinned ? "Unpin from Start" : "Pin to Start", pinned ? Menus.Unpin : Menus.Pinned, () =>
            {
                if (_s.Pinned.Count == 0) foreach (var p in PinnedTargets().ToList()) _s.Pinned.Add(p); // keep the defaults when editing
                if (pinned) _s.Pinned.Remove(target); else if (!_s.Pinned.Contains(target)) _s.Pinned.Add(target);
                _engine.Save();
                ShowHome();
            }));
            var path = System.IO.File.Exists(target) ? target : null;
            if (path != null)
            {
                menu.Items.Add(Menus.Item("Pin to taskbar", Menus.Pinned, () => _engine.Taskbars.Pin(path)));
                menu.Items.Add(Menus.Item("Open file location", "", () => { Shell.ShowInFolder(path); CloseAnimated(); }));
            }
            CloseOnDeactivate = false;
            menu.Closed += (s, e) => { CloseOnDeactivate = true; Activate(); };
            menu.IsOpen = true;
        }

        FrameworkElement BuildFooter()
        {
            var bar = new DockPanel { Margin = new Thickness(-22, 12, -22, 0), Height = 60 };
            var line = new Border { Height = 1, Background = AppTheme.Hover };
            DockPanel.SetDock(line, Dock.Top);
            bar.Children.Add(line);

            var inner = new DockPanel { Margin = new Thickness(26, 0, 22, 0) };
            var power = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (_s.ShowPowerButtons)
            {
                power.Children.Add(PowerButton("", "Lock", () => Win32.LockWorkStation()));
                power.Children.Add(PowerButton("", "Sleep", () => SetSuspendState(false, false, false)));
                power.Children.Add(PowerButton("", "Sign out", () => ExitWindowsEx(0, 0)));
                power.Children.Add(PowerButton("", "Restart", () => RunShutdown("/r /t 0")));
                power.Children.Add(PowerButton("", "Shut down", () => RunShutdown("/s /hybrid /t 0")));
            }
            DockPanel.SetDock(power, Dock.Right);
            inner.Children.Add(power);

            var user = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var avatar = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = AppTheme.Accent, Child = Glyph("", 15, Brushes.White) };
            user.Children.Add(avatar);
            var name = Label(Environment.UserName, 13, null, FontWeights.SemiBold);
            name.Margin = new Thickness(10, 0, 0, 0);
            user.Children.Add(name);
            var userTile = Tile(user, () => { Shell.Open("ms-settings:yourinfo"); CloseAnimated(); }, new Thickness(6, 4, 12, 4));
            userTile.HorizontalAlignment = HorizontalAlignment.Left;
            inner.Children.Add(userTile);
            bar.Children.Add(inner);
            return bar;
        }

        FrameworkElement PowerButton(string glyph, string tip, Action run)
        {
            var b = Tile(Glyph(glyph, 15), () => { CloseAnimated(); run(); }, new Thickness(10));
            b.ToolTip = tip;
            b.Margin = new Thickness(2, 0, 0, 0);
            return b;
        }

        static void RunShutdown(string args)
        {
            try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false }); }
            catch (Exception ex) { Log.Error(ex, "shutdown " + args); }
        }

        [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
        [DllImport("user32.dll")] static extern bool ExitWindowsEx(uint flags, uint reason);

        static FrameworkElement Spacer(double h) => new Border { Height = h };

        static TextBlock Section(string text)
        {
            var t = Label(text, 12, AppTheme.Dim, FontWeights.SemiBold);
            t.Margin = new Thickness(10, 10, 0, 4);
            return t;
        }

        /// <summary>Icon + title (+ optional subtitle or trailing glyph) in one row.</summary>
        internal static FrameworkElement Row(ImageSource icon, string title, string glyph = null, string subtitle = null, bool rightGlyph = false)
        {
            var row = new DockPanel();
            if (icon != null)
            {
                var img = new Image { Source = icon, Width = 24, Height = 24, Margin = new Thickness(0, 0, 12, 0) };
                DockPanel.SetDock(img, Dock.Left);
                row.Children.Add(img);
            }
            else if (glyph != null && !rightGlyph)
            {
                var g = Glyph(glyph, 12);
                g.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(g, Dock.Left);
                row.Children.Add(g);
            }
            if (glyph != null && rightGlyph)
            {
                var g = Glyph(glyph, 10, AppTheme.Dim);
                g.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(g, Dock.Right);
                row.Children.Add(g);
            }
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Label(title, 13));
            if (!string.IsNullOrEmpty(subtitle)) text.Children.Add(Label(subtitle, 11, AppTheme.Dim));
            row.Children.Add(text);
            return row;
        }

        /// <summary>Two equal columns that wrap.</summary>
        sealed class UniformGrid2
        {
            public readonly System.Windows.Controls.Primitives.UniformGrid Root;
            public UniformGrid2(int cols) { Root = new System.Windows.Controls.Primitives.UniformGrid { Columns = cols }; }
            public void Add(UIElement e) => Root.Children.Add(e);
        }
    }
}
