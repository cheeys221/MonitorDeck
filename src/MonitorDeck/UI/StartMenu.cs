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
            var hint = Label(_s.SearchFiles ? "Search apps, settings and files" : "Search apps and recent files", 14, AppTheme.Dim);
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
            if (_s.ShowPlaces)
            {
                // Places on the right (your folders, This PC, Control Panel…), like the classic Start menu.
                var outer = new DockPanel();
                var places = BuildPlaces();
                DockPanel.SetDock(places, Dock.Right);
                outer.Children.Add(places);
                outer.Children.Add(root);
                Content = outer;
            }
            else Content = root;
            ShowHome();

            if (_s.SearchFiles)
            {
                FileIndex.Warm();
                Action again = () => Dispatcher.BeginInvoke(new Action(() => { if (_search.Text.Length > 0 && IsVisible) ShowSearch(_search.Text); }));
                FileIndex.Updated += again;
                Closed += (s, e) => FileIndex.Updated -= again;
            }
            _hoverOpen.Tick += (s, e) => { _hoverOpen.Stop(); var a = _pendingOpen; _pendingOpen = null; a?.Invoke(); };
            Closed += (s, e) => { _hoverOpen.Stop(); CloseCascades(0); };
            // While a cascading menu is open, clicking into it mustn't count as leaving the Start menu; leaving
            // for another app still closes everything.
            Deactivated += (s, e) =>
            {
                if (_levels.Count == 0) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var fg = Win32.GetForegroundWindow();
                    if (fg != IntPtr.Zero && !WindowUtil.IsOwn(fg)) { CloseCascades(0); CloseAnimated(); }
                }), System.Windows.Threading.DispatcherPriority.Background);
            };
        }

        // ---------------- places and cascading menus ----------------

        sealed class Place
        {
            public string Name, Glyph, Target;
            /// <summary>A folder whose contents open as a cascading menu (or null).</summary>
            public string Folder;
            /// <summary>Cascades to the drives (This PC).</summary>
            public bool Drives;
            public Action Run;
        }

        readonly List<(Border Row, Place Place)> _places = new List<(Border, Place)>();
        int _placeSel = -1;

        static List<Place> Places()
        {
            string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
            string user = F(Environment.SpecialFolder.UserProfile);
            var list = new List<Place>
            {
                new Place { Name = Environment.UserName, Glyph = "", Target = user, Folder = user },
                new Place { Name = "Documents", Glyph = "", Target = F(Environment.SpecialFolder.MyDocuments), Folder = F(Environment.SpecialFolder.MyDocuments) },
                new Place { Name = "Downloads", Glyph = "", Target = KnownFolders.Downloads, Folder = KnownFolders.Downloads },
                new Place { Name = "Pictures", Glyph = "", Target = F(Environment.SpecialFolder.MyPictures), Folder = F(Environment.SpecialFolder.MyPictures) },
                new Place { Name = "Music", Glyph = "", Target = F(Environment.SpecialFolder.MyMusic), Folder = F(Environment.SpecialFolder.MyMusic) },
                new Place { Name = "Videos", Glyph = "", Target = F(Environment.SpecialFolder.MyVideos), Folder = F(Environment.SpecialFolder.MyVideos) },
                new Place { Name = "This PC", Glyph = "", Target = "shell:MyComputerFolder", Drives = true },
                new Place { Name = "Network", Glyph = "", Target = "shell:NetworkPlacesFolder" },
                new Place { Name = "Control Panel", Glyph = "", Target = "control" },
                new Place { Name = "Settings", Glyph = "", Target = "ms-settings:" },
                new Place { Name = "Devices and Printers", Glyph = "", Target = "shell:::{A8A91A66-3A7D-4424-8D24-04E180695C7A}" },
                new Place { Name = "Run…", Glyph = "", Run = RunDialog },
            };
            return list.Where(p => p.Folder == null || System.IO.Directory.Exists(p.Folder)).ToList();
        }

        FrameworkElement BuildPlaces()
        {
            var col = new StackPanel { Width = 200, Margin = new Thickness(10, 20, 14, 16) };
            var head = Label("Places", 12, AppTheme.Dim, FontWeights.SemiBold);
            head.Margin = new Thickness(10, 6, 0, 8);
            col.Children.Add(head);
            foreach (var p in Places())
            {
                var place = p;
                var row = new DockPanel();
                var g = Glyph(place.Glyph, 14);
                g.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(g, Dock.Left);
                row.Children.Add(g);
                bool cascades = place.Folder != null || place.Drives;
                if (cascades)
                {
                    var arrow = Glyph("", 9, AppTheme.Dim);
                    DockPanel.SetDock(arrow, Dock.Right);
                    row.Children.Add(arrow);
                }
                row.Children.Add(Label(place.Name, 13));
                Border tile = null;
                tile = Tile(row, () => RunPlace(place), new Thickness(10, 7, 10, 7));
                tile.MouseEnter += (s, e) =>
                {
                    SelectPlace(_places.FindIndex(x => x.Row == tile), keyboard: false);
                    if (cascades) Later(() => OpenPlaceCascade(place, tile, keyboard: false));
                    else Later(() => CloseCascades(0));
                };
                tile.MouseLeave += (s, e) => { if (_pendingOpen != null) _hoverOpen.Stop(); };
                _places.Add((tile, place));
                col.Children.Add(tile);
            }
            return new Border { BorderThickness = new Thickness(1, 0, 0, 0), BorderBrush = AppTheme.Hover, Margin = new Thickness(0, 0, 0, 0), Child = col };
        }

        void RunPlace(Place p)
        {
            CloseCascades(0);
            if (p.Run != null) p.Run();
            else RunTarget(p.Target);
            CloseAnimated();
        }

        void OpenPlaceCascade(Place p, FrameworkElement anchor, bool keyboard) =>
            OpenCascade(anchor, 0, p.Drives ? DriveItems() : FolderItems(p.Folder), keyboard);

        /// <summary>Runs something after a short hover (so moving across rows doesn't flash menus open).</summary>
        void Later(Action a)
        {
            _hoverOpen.Stop();
            _pendingOpen = a;
            _hoverOpen.Start();
        }

        readonly System.Windows.Threading.DispatcherTimer _hoverOpen = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        Action _pendingOpen;

        sealed class CItem { public string Name, Path; public bool Folder, Header; }
        sealed class Level { public System.Windows.Controls.Primitives.Popup Popup; public readonly List<(Border Row, CItem Item)> Rows = new List<(Border, CItem)>(); public int Sel = -1; }
        readonly List<Level> _levels = new List<Level>();

        static List<CItem> FolderItems(string dir)
        {
            var list = new List<CItem> { new CItem { Name = "Open " + (System.IO.Path.GetFileName(dir.TrimEnd('\\')) is { Length: > 0 } n ? n : dir), Path = dir, Folder = true, Header = true } };
            const int max = 150;
            bool Visible(string p)
            {
                try { return (System.IO.File.GetAttributes(p) & (System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System)) == 0; }
                catch { return false; }
            }
            try
            {
                var dirs = System.IO.Directory.EnumerateDirectories(dir).Where(Visible).OrderBy(d => System.IO.Path.GetFileName(d), StringComparer.CurrentCultureIgnoreCase).ToList();
                var files = System.IO.Directory.EnumerateFiles(dir).Where(Visible).OrderBy(f => System.IO.Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase).ToList();
                foreach (var d in dirs.Take(max)) list.Add(new CItem { Name = System.IO.Path.GetFileName(d), Path = d, Folder = true });
                foreach (var f in files.Take(Math.Max(0, max - dirs.Count)))
                {
                    var name = System.IO.Path.GetFileName(f);
                    if (name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) name = System.IO.Path.GetFileNameWithoutExtension(f);
                    list.Add(new CItem { Name = name, Path = f });
                }
                if (dirs.Count + files.Count > max) list.Add(new CItem { Name = $"More… ({dirs.Count + files.Count} items)", Path = dir, Folder = true, Header = true });
            }
            catch { }
            return list;
        }

        static List<CItem> DriveItems()
        {
            var list = new List<CItem> { new CItem { Name = "Open This PC", Path = "shell:MyComputerFolder", Folder = true, Header = true } };
            foreach (var d in System.IO.DriveInfo.GetDrives())
            {
                string label = "";
                try { if (d.IsReady) label = d.VolumeLabel; } catch { }
                if (string.IsNullOrWhiteSpace(label)) label = d.DriveType == System.IO.DriveType.Removable ? "USB drive" : d.DriveType == System.IO.DriveType.Network ? "Network drive" : "Local disk";
                list.Add(new CItem { Name = $"{label} ({d.Name.TrimEnd('\\')})", Path = d.Name, Folder = true });
            }
            return list;
        }

        /// <summary>
        /// Opens a cascading menu of a folder's contents beside a row. Folders in it cascade further when hovered (or
        /// with the arrow keys); clicking a folder opens it, clicking a file opens the file.
        /// </summary>
        void OpenCascade(FrameworkElement anchor, int depth, List<CItem> items, bool keyboard)
        {
            CloseCascades(depth);
            var level = new Level();
            var list = new StackPanel { Margin = new Thickness(4) };
            foreach (var it in items)
            {
                var item = it;
                var row = new DockPanel();
                if (item.Header) row.Children.Add(Label(item.Name, 12.5, null, FontWeights.SemiBold));
                else
                {
                    FrameworkElement icon = item.Folder ? Glyph("", 13, AppTheme.Accent) : null;
                    if (!item.Folder) { var src = Shell.Icon(item.Path, 16); if (src != null) icon = new Image { Source = src, Width = 16, Height = 16 }; }
                    icon ??= Glyph("", 13);
                    icon.Margin = new Thickness(0, 0, 10, 0);
                    DockPanel.SetDock(icon, Dock.Left);
                    row.Children.Add(icon);
                    if (item.Folder)
                    {
                        var arrow = Glyph("", 9, AppTheme.Dim);
                        arrow.Margin = new Thickness(10, 0, 0, 0);
                        DockPanel.SetDock(arrow, Dock.Right);
                        row.Children.Add(arrow);
                    }
                    var name = Label(item.Name, 12.5);
                    name.TextTrimming = TextTrimming.CharacterEllipsis;
                    row.Children.Add(name);
                }
                Border tile = null;
                tile = Tile(row, () => RunCItem(item), new Thickness(8, 5, 8, 5));
                tile.MouseEnter += (s, e) =>
                {
                    SelectRow(level, level.Rows.FindIndex(x => x.Row == tile), scroll: false);
                    int d = _levels.IndexOf(level);
                    if (item.Folder && !item.Header) Later(() => OpenCascade(tile, d + 1, item.Path.StartsWith("shell:") ? new List<CItem>() : FolderItems(item.Path), keyboard: false));
                    else Later(() => CloseCascades(d + 1));
                };
                level.Rows.Add((tile, item));
                list.Children.Add(tile);
            }
            if (items.Count <= 1)
            {
                var empty = Label("This folder is empty", 12, AppTheme.Dim);
                empty.Margin = new Thickness(10, 4, 10, 6);
                list.Children.Add(empty);
            }
            var tint = AppTheme.GlassTint;
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF6, tint.R, tint.G, tint.B)),
                BorderBrush = AppTheme.Hover,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                MinWidth = 220,
                MaxWidth = 340,
                Child = new ScrollViewer { Content = list, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            };
            System.Windows.Documents.TextElement.SetForeground(border, AppTheme.Text);
            level.Popup = new System.Windows.Controls.Primitives.Popup
            {
                PlacementTarget = anchor,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Right,
                HorizontalOffset = 4,
                VerticalOffset = -5,
                AllowsTransparency = true,
                StaysOpen = true,
                PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade,
                Child = border,
            };
            _levels.Add(level);
            CloseOnDeactivate = false;
            level.Popup.IsOpen = true;
            if (keyboard && level.Rows.Count > 0) SelectRow(level, 0, scroll: true);
        }

        void RunCItem(CItem item)
        {
            CloseCascades(0);
            if (item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) RunTarget(item.Path);
            else Shell.Open(item.Path);
            CloseAnimated();
        }

        /// <summary>Closes the cascading menus from this depth on.</summary>
        void CloseCascades(int depth)
        {
            while (_levels.Count > depth)
            {
                var l = _levels[^1];
                _levels.RemoveAt(_levels.Count - 1);
                l.Popup.IsOpen = false;
            }
            if (_levels.Count == 0) CloseOnDeactivate = true;
        }

        static void SelectRow(Level level, int i, bool scroll)
        {
            if (level.Sel >= 0 && level.Sel < level.Rows.Count) level.Rows[level.Sel].Row.Background = Brushes.Transparent;
            level.Sel = i;
            if (i < 0 || i >= level.Rows.Count) return;
            level.Rows[i].Row.Background = AppTheme.Hover;
            if (scroll) level.Rows[i].Row.BringIntoView();
        }

        void SelectPlace(int i, bool keyboard)
        {
            if (_placeSel >= 0 && _placeSel < _places.Count) _places[_placeSel].Row.Background = Brushes.Transparent;
            _placeSel = i;
            if (keyboard && i >= 0 && i < _places.Count) _places[i].Row.Background = AppTheme.Hover;
        }

        /// <summary>Arrow keys in the cascading menus: up/down to move, right to open a folder, left to go back, Enter to open.</summary>
        bool CascadeKey(Key k)
        {
            var top = _levels[^1];
            int n = top.Rows.Count;
            switch (k)
            {
                case Key.Down: if (n > 0) SelectRow(top, (top.Sel + 1) % n, scroll: true); return true;
                case Key.Up: if (n > 0) SelectRow(top, top.Sel <= 0 ? n - 1 : top.Sel - 1, scroll: true); return true;
                case Key.Left: CloseCascades(_levels.Count - 1); return true;
                case Key.Right:
                    if (top.Sel >= 0 && top.Rows[top.Sel].Item is { Folder: true, Header: false } f && !f.Path.StartsWith("shell:"))
                        OpenCascade(top.Rows[top.Sel].Row, _levels.Count, FolderItems(f.Path), keyboard: true);
                    return true;
                case Key.Enter: if (top.Sel >= 0) RunCItem(top.Rows[top.Sel].Item); return true;
            }
            return false;
        }

        /// <summary>Arrow keys on the places column (when the search box is empty).</summary>
        bool PlacesKey(Key k)
        {
            int n = _places.Count;
            switch (k)
            {
                case Key.Down: SelectPlace(_placeSel < 0 ? 0 : (_placeSel + 1) % n, keyboard: true); return true;
                case Key.Up: SelectPlace(_placeSel <= 0 ? n - 1 : _placeSel - 1, keyboard: true); return true;
                case Key.Right:
                case Key.Enter:
                    if (_placeSel < 0) return false;
                    var (row, place) = _places[_placeSel];
                    if (k == Key.Right && (place.Folder != null || place.Drives)) OpenPlaceCascade(place, row, keyboard: true);
                    else if (k == Key.Enter) RunPlace(place);
                    return true;
            }
            return false;
        }

        /// <summary>Starts something by name: a settings page, a Control Panel tool, a shell: folder or a program.</summary>
        static void RunTarget(string target)
        {
            try
            {
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = true });
                else Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error(ex, "Run " + target); }
        }

        /// <summary>Windows' Run box.</summary>
        static void RunDialog()
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                shell.FileRun();
            }
            catch (Exception ex) { Log.Error(ex, "Run dialog"); }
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
            if (_s.SearchSettings)
            {
                var settings = SettingsCatalog.Find(query, 5);
                if (settings.Count > 0) stack.Children.Add(Section("Settings"));
                foreach (var it in settings)
                {
                    var item = it;
                    AddResult(stack, Row(null, item.Name, item.Classic ? "" : "", item.Classic ? "Control Panel" : "Settings"), () => { RunTarget(item.Target); CloseAnimated(); });
                }
            }
            if (_s.SearchFiles)
            {
                if (!FileIndex.Ready)
                {
                    var wait = Label("Looking through your files…", 12, AppTheme.Dim);
                    wait.Margin = new Thickness(10, 10, 0, 4);
                    stack.Children.Add(wait);
                }
                else
                {
                    var found = FileIndex.Find(query, 8);
                    if (found.Count > 0) stack.Children.Add(Section("Files and folders"));
                    foreach (var f in found)
                    {
                        var entry = f;
                        var icon = entry.Folder ? null : Shell.Icon(entry.Path, 32);
                        AddResult(stack, Row(icon, entry.Name, icon == null ? "" : null, System.IO.Path.GetDirectoryName(entry.Path)), () => { Shell.Open(entry.Path); CloseAnimated(); });
                    }
                }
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
            // A cascading menu that's open takes the arrow keys; with nothing typed, so does the places column.
            if (_levels.Count > 0 && CascadeKey(e.Key)) { e.Handled = true; return; }
            if (_search.Text.Length == 0 && _places.Count > 0 && PlacesKey(e.Key)) { e.Handled = true; return; }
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
