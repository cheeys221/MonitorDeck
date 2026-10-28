using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Media;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Xml.Linq;
using MonitorDeck.Core;

namespace MonitorDeck.UI.Widgets
{
    /// <summary>A small round icon button used inside widgets.</summary>
    static class WidgetButtons
    {
        public static Border Make(string glyph, double size, Brush fore, Action click, string tip = null)
        {
            var g = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size * 0.42, Foreground = fore, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Brushes.Transparent, Child = g, Cursor = Cursors.Hand, ToolTip = tip };
            var hover = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            b.MouseEnter += (s, e) => b.Background = hover;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonDown += (s, e) => e.Handled = true; // don't start a widget drag
            b.MouseLeftButtonUp += (s, e) => { click(); e.Handled = true; };
            return b;
        }
    }

    // ======================= Media player =======================

    sealed class MediaView : WidgetView
    {
        Image _art;
        Border _artFrame;
        TextBlock _title, _artist, _play, _idle;
        StackPanel _body;
        bool _busy;

        protected override void Build()
        {
            var root = new Grid { MinWidth = 300 };
            _body = new StackPanel { Orientation = Orientation.Horizontal };
            _art = new Image { Stretch = Stretch.UniformToFill };
            _artFrame = new Border { Width = 84, Height = 84, CornerRadius = new CornerRadius(10), Background = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 0, 14, 0) };
            _artFrame.Child = _art;
            _art.Clip = new RectangleGeometry(new Rect(0, 0, 84, 84), 10, 10);
            _body.Children.Add(_artFrame);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 190 };
            _title = Text("", 15, null, FontWeights.SemiBold);
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            _artist = Text("", 12.5, Dim);
            _artist.TextTrimming = TextTrimming.CharacterEllipsis;
            info.Children.Add(_title);
            info.Children.Add(_artist);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-6, 8, 0, 0) };
            buttons.Children.Add(WidgetButtons.Make("", 34, Fore, () => { MediaControl.Previous(); Soon(); }, "Previous"));
            var play = WidgetButtons.Make("", 40, Fore, () => { MediaControl.PlayPause(); Soon(); }, "Play / pause");
            play.Background = AccentBrush;
            _play = (TextBlock)play.Child;
            _play.Foreground = Brushes.White;
            play.MouseLeave += (s, e) => play.Background = AccentBrush;
            buttons.Children.Add(play);
            buttons.Children.Add(WidgetButtons.Make("", 34, Fore, () => { MediaControl.Next(); Soon(); }, "Next"));
            info.Children.Add(buttons);
            _body.Children.Add(info);
            root.Children.Add(_body);
            _idle = Text("Nothing playing", 14, Dim);
            _idle.VerticalAlignment = VerticalAlignment.Center;
            root.Children.Add(_idle);
            Root = root;
        }

        void Soon() => Task.Delay(400).ContinueWith(_ => Application.Current.Dispatcher.BeginInvoke(new Action(() => _ = Refresh())));

        public override void Tick(SystemStats s, DateTime now) { if (!_busy) _ = Refresh(); }

        async Task Refresh()
        {
            _busy = true;
            try
            {
                var np = await MediaControl.GetAsync();
                _body.Visibility = np == null ? Visibility.Hidden : Visibility.Visible;
                _idle.Visibility = np == null ? Visibility.Visible : Visibility.Collapsed;
                if (np == null) return;
                _title.Text = np.Title;
                _artist.Text = np.Artist;
                _art.Source = np.Art;
                _play.Text = np.Playing ? "" : "";
            }
            finally { _busy = false; }
        }
    }

    // ======================= To-do list =======================

    sealed class TodoView : WidgetView
    {
        const string Done = "[x] ";
        StackPanel _list;
        TextBox _add;
        public override bool NeedsFocus => true;

        protected override void Build()
        {
            var stack = new StackPanel { Width = C.Width > 0 ? C.Width : 260 };
            stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "To do" : C.Title));
            _list = new StackPanel { Margin = new Thickness(0, 8, 0, 6) };
            stack.Children.Add(_list);
            _add = new TextBox
            {
                Background = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                Foreground = Fore,
                CaretBrush = Fore,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 13,
                Template = PlainBox(),
            };
            var addHost = new Grid();
            addHost.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)) });
            addHost.Children.Add(_add);
            var hint = Text("+ Add a task", 13, Dim);
            hint.Margin = new Thickness(9, 6, 0, 6);
            hint.IsHitTestVisible = false;
            addHost.Children.Add(hint);
            _add.TextChanged += (s, e) => hint.Visibility = _add.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _add.PreviewMouseLeftButtonDown += (s, e) => { Window.GetWindow(_add)?.Activate(); };
            _add.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(_add.Text)) return;
                C.Items.Add(_add.Text.Trim());
                _add.Text = "";
                M.SavePositions();
                Render();
            };
            stack.Children.Add(addHost);
            Root = stack;
            Render();
        }

        static ControlTemplate PlainBox()
        {
            var t = new ControlTemplate(typeof(TextBox));
            t.VisualTree = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
            return t;
        }

        void Render()
        {
            _list.Children.Clear();
            foreach (var raw in C.Items.ToList())
            {
                var item = raw;
                bool done = item.StartsWith(Done);
                string text = done ? item.Substring(Done.Length) : item;
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent };
                var check = WidgetButtons.Make(done ? "" : "", 26, done ? AccentBrush : Dim, () =>
                {
                    int i = C.Items.IndexOf(item);
                    if (i < 0) return;
                    C.Items[i] = done ? text : Done + text;
                    M.SavePositions();
                    Render();
                }, done ? "Mark as not done" : "Mark as done");
                DockPanel.SetDock(check, Dock.Left);
                row.Children.Add(check);
                var label = Text(text, 13.5, done ? Dim : Fore);
                label.VerticalAlignment = VerticalAlignment.Center;
                label.TextWrapping = TextWrapping.Wrap;
                label.Margin = new Thickness(6, 0, 0, 0);
                if (done) label.TextDecorations = TextDecorations.Strikethrough;
                row.Children.Add(label);
                row.MouseRightButtonUp += (s, e) =>
                {
                    var menu = Menus.New();
                    menu.Items.Add(Menus.Danger("Delete task", "", () => { C.Items.Remove(item); M.SavePositions(); Render(); }));
                    menu.Items.Add(Menus.Item("Clear finished tasks", "", () =>
                    {
                        foreach (var d in C.Items.Where(x => x.StartsWith(Done)).ToList()) C.Items.Remove(d);
                        M.SavePositions();
                        Render();
                    }));
                    menu.IsOpen = true;
                    e.Handled = true;
                };
                _list.Children.Add(row);
            }
            if (C.Items.Count == 0) _list.Children.Add(Text("All done!", 13, Dim));
        }
    }

    // ======================= Clipboard history =======================

    sealed class ClipboardView : WidgetView
    {
        StackPanel _list;

        protected override void Build()
        {
            var stack = new StackPanel { Width = C.Width > 0 ? C.Width : 280 };
            var head = new DockPanel();
            var clear = WidgetButtons.Make("", 26, Dim, () => { M.ClipboardHistory.Clear(); Render(); }, "Clear history");
            DockPanel.SetDock(clear, Dock.Right);
            head.Children.Add(clear);
            head.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "Clipboard" : C.Title));
            stack.Children.Add(head);
            _list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            stack.Children.Add(_list);
            Root = stack;
            M.ClipboardChanged += Render;
            Render();
        }

        void Render()
        {
            _list.Children.Clear();
            foreach (var text in M.ClipboardHistory.Take(8))
            {
                var value = text;
                var oneLine = value.Replace("\r", " ").Replace("\n", " ").Trim();
                var t = Text(oneLine, 12.5, Fore, null, new FontFamily("Segoe UI"));
                t.TextTrimming = TextTrimming.CharacterEllipsis;
                var b = new Border { Child = t, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = value.Length > 400 ? value.Substring(0, 400) + "…" : value, Margin = new Thickness(0, 1, 0, 1) };
                var hover = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                b.MouseEnter += (s, e) => b.Background = hover;
                b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
                b.MouseLeftButtonDown += (s, e) => e.Handled = true;
                b.MouseLeftButtonUp += (s, e) =>
                {
                    try { Clipboard.SetText(value); } catch { }
                    b.Background = Frozen(Color.FromArgb(0x55, AccentColor.R, AccentColor.G, AccentColor.B));
                    e.Handled = true;
                };
                _list.Children.Add(b);
            }
            if (_list.Children.Count == 0)
            {
                var none = Text("Copy some text and it shows up here. Click an item to copy it again.", 12, Dim, null, new FontFamily("Segoe UI"));
                none.TextWrapping = TextWrapping.Wrap;
                _list.Children.Add(none);
            }
        }

        public override void Dispose() => M.ClipboardChanged -= Render;
    }

    // ======================= Temperatures & GPU =======================

    sealed class TempsView : WidgetView
    {
        TextBlock _cpuTemp, _gpu, _note;
        Ring _gpuRing;
        DateTime _next;
        bool _busy;

        protected override void Build()
        {
            var stack = new StackPanel { MinWidth = 240 };
            stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "Temperatures & GPU" : C.Title));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
            var temp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 22, 0) };
            _cpuTemp = Text("…", 38, null, FontWeights.Light);
            temp.Children.Add(_cpuTemp);
            temp.Children.Add(Caption("System temp"));
            row.Children.Add(temp);
            _gpuRing = new Ring(this, 86, "GPU");
            row.Children.Add(_gpuRing.Root);
            stack.Children.Add(row);
            _note = Text("", 11, Dim, null, new FontFamily("Segoe UI"));
            _note.TextWrapping = TextWrapping.Wrap;
            _note.MaxWidth = 240;
            stack.Children.Add(_note);
            _gpu = _gpuRing.Value;
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            if (_busy || now < _next) return;
            _next = now.AddSeconds(3);
            _busy = true;
            Task.Run(() => (Temp: ReadTemp(), Gpu: ReadGpu())).ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                _busy = false;
                if (t.IsFaulted) return;
                var (temp, gpu) = t.Result;
                _cpuTemp.Text = temp is double c ? $"{c:0}°C" : "—";
                _note.Text = temp == null ? "This PC doesn't share its temperature sensors with Windows." : "";
                _gpuRing.Set((gpu ?? 0) / 100);
                _gpu.Text = gpu is double g ? $"{g:0}%" : "—";
            })));
        }

        /// <summary>Reads a WMI property through Properties_ (direct late-bound names fail under .NET).</summary>
        static object Prop(dynamic obj, string name) => obj.Properties_.Item(name).Value;

        static dynamic Wmi(string ns)
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator"));
            return locator.ConnectServer(".", ns);
        }

        /// <summary>Highest "thermal zone" reading Windows exposes (°C), or null.</summary>
        static double? ReadTemp()
        {
            try
            {
                double best = double.MinValue;
                foreach (dynamic z in Wmi("root\\cimv2").ExecQuery("SELECT Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
                {
                    double k = Convert.ToDouble(Prop(z, "Temperature"));
                    if (k > 200) best = Math.Max(best, k - 273.15);
                }
                return best > -100 ? best : null;
            }
            catch { return null; }
        }

        /// <summary>Busiest GPU 3D engine use (%), or null.</summary>
        static double? ReadGpu()
        {
            try
            {
                double sum = 0;
                bool any = false;
                foreach (dynamic e in Wmi("root\\cimv2").ExecQuery("SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine"))
                {
                    string name = Prop(e, "Name") as string;
                    if (name == null || !name.Contains("engtype_3D")) continue;
                    sum += Convert.ToDouble(Prop(e, "UtilizationPercentage"));
                    any = true;
                }
                return any ? Math.Min(100, sum) : null;
            }
            catch (Exception ex) { Log.Error(ex, "GPU usage"); return null; }
        }
    }

    // ======================= News feed =======================

    sealed class NewsView : WidgetView
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        StackPanel _list;
        DateTime _next;
        bool _busy;

        protected override void Build()
        {
            var stack = new StackPanel { Width = C.Width > 0 ? C.Width : 320 };
            stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "News" : C.Title));
            _list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            _list.Children.Add(Text("Loading…", 12.5, Dim));
            stack.Children.Add(_list);
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            if (!_busy && now >= _next) _ = Load();
        }

        public override void AddMenuItems(ContextMenu menu) => menu.Items.Add(Menus.Item("Refresh", "", () => _next = DateTime.MinValue));

        async Task Load()
        {
            _busy = true;
            _next = DateTime.Now.AddMinutes(20);
            try
            {
                if (!Uri.TryCreate(C.Text?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                {
                    Show(new List<(string, string)>(), "Set a feed address (RSS or Atom) in the widget settings.");
                    return;
                }
                var xml = XDocument.Parse(await Http.GetStringAsync(uri));
                XNamespace atom = "http://www.w3.org/2005/Atom";
                var items = xml.Descendants("item").Select(i => ((string)i.Element("title"), (string)i.Element("link")))
                    .Concat(xml.Descendants(atom + "entry").Select(e => ((string)e.Element(atom + "title"), (string)e.Elements(atom + "link").FirstOrDefault()?.Attribute("href"))))
                    .Where(x => !string.IsNullOrWhiteSpace(x.Item1)).Take(6).ToList();
                Show(items, items.Count == 0 ? "No stories in this feed." : null);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "News feed");
                Show(new List<(string, string)>(), "Couldn't load the feed.");
                _next = DateTime.Now.AddMinutes(5);
            }
            finally { _busy = false; }
        }

        void Show(List<(string Title, string Link)> items, string message)
        {
            _list.Children.Clear();
            if (message != null) { var m = Text(message, 12.5, Dim); m.TextWrapping = TextWrapping.Wrap; _list.Children.Add(m); }
            foreach (var (title, link) in items)
            {
                var url = link;
                var t = Text(System.Net.WebUtility.HtmlDecode(title.Trim()), 13, Fore, null, new FontFamily("Segoe UI"));
                t.TextWrapping = TextWrapping.Wrap;
                t.MaxHeight = 38;
                t.TextTrimming = TextTrimming.WordEllipsis;
                var dot = new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), Background = AccentBrush, Margin = new Thickness(0, 7, 9, 0), VerticalAlignment = VerticalAlignment.Top };
                var row = new DockPanel();
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(t);
                var b = new Border { Child = row, Padding = new Thickness(6, 5, 6, 5), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand };
                var hover = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                b.MouseEnter += (s, e) => b.Background = hover;
                b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
                b.MouseLeftButtonDown += (s, e) => e.Handled = true;
                b.MouseLeftButtonUp += (s, e) =>
                {
                    if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
                        try { Process.Start(new ProcessStartInfo(u.ToString()) { UseShellExecute = true }); } catch { }
                    e.Handled = true;
                };
                _list.Children.Add(b);
            }
        }
    }

    // ======================= Timer & stopwatch =======================

    sealed class TimerView : WidgetView
    {
        TextBlock _display, _mode;
        TextBlock _startGlyph;
        readonly Stopwatch _watch = new Stopwatch();
        bool _stopwatch, _rang;
        TimeSpan Duration => TimeSpan.FromMinutes(double.TryParse(C.Text, out var m) && m > 0 ? Math.Min(m, 24 * 60) : 25);

        protected override void Build()
        {
            _stopwatch = C.Style == "Stopwatch";
            var stack = new StackPanel { MinWidth = 220 };
            var head = new DockPanel();
            _mode = Caption(_stopwatch ? "Stopwatch" : "Timer");
            var swap = WidgetButtons.Make("", 26, Dim, () => { _stopwatch = !_stopwatch; C.Style = _stopwatch ? "Stopwatch" : "Timer"; Reset(); }, "Switch timer / stopwatch");
            DockPanel.SetDock(swap, Dock.Right);
            head.Children.Add(swap);
            head.Children.Add(_mode);
            stack.Children.Add(head);
            _display = Text("", 48, null, FontWeights.Light);
            _display.HorizontalAlignment = HorizontalAlignment.Center;
            _display.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
            stack.Children.Add(_display);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var start = WidgetButtons.Make("", 42, Brushes.White, Toggle, "Start / pause");
            start.Background = AccentBrush;
            start.MouseLeave += (s, e) => start.Background = AccentBrush;
            _startGlyph = (TextBlock)start.Child;
            buttons.Children.Add(start);
            buttons.Children.Add(WidgetButtons.Make("", 36, Fore, Reset, "Reset"));
            stack.Children.Add(buttons);
            Root = stack;
            Show();
        }

        void Toggle()
        {
            if (_watch.IsRunning) _watch.Stop(); else { if (!_stopwatch && _watch.Elapsed >= Duration) Reset(); _watch.Start(); }
            _startGlyph.Text = _watch.IsRunning ? "" : "";
            Show();
        }

        void Reset()
        {
            _watch.Reset();
            _rang = false;
            _startGlyph.Text = "";
            _mode.Text = (_stopwatch ? "Stopwatch" : "Timer").ToUpperInvariant();
            _display.BeginAnimation(UIElement.OpacityProperty, null);
            Show();
        }

        void Show()
        {
            var t = _stopwatch ? _watch.Elapsed : Duration - _watch.Elapsed;
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            _display.Text = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
            if (!_stopwatch && _watch.IsRunning && _watch.Elapsed >= Duration && !_rang)
            {
                _rang = true;
                _watch.Stop();
                _startGlyph.Text = "";
                SystemSounds.Exclamation.Play();
                _display.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(500)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(6) });
            }
        }

        public override void Tick(SystemStats s, DateTime now) => Show();
    }

    // ======================= Folder box =======================

    /// <summary>
    /// A labeled box on the desktop that shows a folder's files. Drop files on it to move them in (copy if
    /// they're on another drive); double-click a file to open it.
    /// </summary>
    sealed class FolderBoxView : WidgetView
    {
        WrapPanel _grid;
        System.IO.FileSystemWatcher _watch;
        string Folder => string.IsNullOrWhiteSpace(C.Path) ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Box") : C.Path;

        protected override void Build()
        {
            try { System.IO.Directory.CreateDirectory(Folder); } catch { }
            var dock = new DockPanel { MinWidth = 220, MinHeight = 120 };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var open = WidgetButtons.Make("", 24, Dim, () => Shell.Open(Folder), "Open the folder");
            DockPanel.SetDock(open, Dock.Right);
            head.Children.Add(open);
            head.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? System.IO.Path.GetFileName(Folder) : C.Title));
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);
            _grid = new WrapPanel();
            dock.Children.Add(new ScrollViewer { Content = _grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Root = dock;
            Render();
            dock.Loaded += (s, e) =>
            {
                var w = Window.GetWindow(dock);
                if (w == null) return;
                w.Drop -= OnDrop;
                w.Drop += OnDrop;
            };
            try
            {
                _watch = new System.IO.FileSystemWatcher(Folder) { EnableRaisingEvents = true };
                void Changed() => Application.Current?.Dispatcher.BeginInvoke(new Action(Render));
                _watch.Created += (s, e) => Changed();
                _watch.Deleted += (s, e) => Changed();
                _watch.Renamed += (s, e) => Changed();
            }
            catch { }
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            foreach (var f in files)
            {
                try
                {
                    var dest = System.IO.Path.Combine(Folder, System.IO.Path.GetFileName(f.TrimEnd('\\')));
                    if (string.Equals(System.IO.Path.GetFullPath(f), System.IO.Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase) || System.IO.File.Exists(dest) || System.IO.Directory.Exists(dest)) continue;
                    bool sameDrive = string.Equals(System.IO.Path.GetPathRoot(f), System.IO.Path.GetPathRoot(Folder), StringComparison.OrdinalIgnoreCase);
                    if (System.IO.Directory.Exists(f)) { if (sameDrive) System.IO.Directory.Move(f, dest); }
                    else if (sameDrive) System.IO.File.Move(f, dest);
                    else System.IO.File.Copy(f, dest);
                }
                catch (Exception ex) { Log.Error(ex, "Folder box drop"); }
            }
            Render();
        }

        void Render()
        {
            _grid.Children.Clear();
            string[] entries;
            try { entries = System.IO.Directory.GetFileSystemEntries(Folder).OrderBy(x => !System.IO.Directory.Exists(x)).ThenBy(x => x).Take(80).ToArray(); }
            catch { entries = Array.Empty<string>(); }
            foreach (var path in entries)
            {
                var p = path;
                var stack = new StackPanel { Width = 74 };
                var icon = Shell.Icon(p, 48);
                if (icon != null) stack.Children.Add(new Image { Source = icon, Width = 34, Height = 34, HorizontalAlignment = HorizontalAlignment.Center });
                var name = Text(System.IO.Path.GetFileNameWithoutExtension(p.TrimEnd('\\')), 11.5, Fore, null, new FontFamily("Segoe UI"));
                name.TextAlignment = TextAlignment.Center;
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.Margin = new Thickness(0, 4, 0, 0);
                stack.Children.Add(name);
                var tile = new Border { Child = stack, Padding = new Thickness(2, 6, 2, 6), Margin = new Thickness(2), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = p };
                var hover = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                tile.MouseEnter += (s, e) => tile.Background = hover;
                tile.MouseLeave += (s, e) => tile.Background = Brushes.Transparent;
                tile.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) { Shell.Open(p); e.Handled = true; } };
                tile.MouseRightButtonUp += (s, e) =>
                {
                    var menu = Menus.New(Menus.Header(icon, System.IO.Path.GetFileName(p), null));
                    menu.Items.Add(Menus.Item("Open", Menus.NewWindow, () => Shell.Open(p)));
                    menu.Items.Add(Menus.Item("Show in folder", "", () => Shell.ShowInFolder(p)));
                    menu.IsOpen = true;
                    e.Handled = true;
                };
                _grid.Children.Add(tile);
            }
            if (entries.Length == 0)
            {
                var hint = Text("Drop files here to keep them in this box", 12.5, Dim, null, new FontFamily("Segoe UI"));
                hint.Margin = new Thickness(4, 10, 4, 10);
                _grid.Children.Add(hint);
            }
        }

        public override void FitToBox()
        {
            base.FitToBox();
            Root.Height = double.NaN;
        }

        public override void Dispose() => _watch?.Dispose();
    }

    // ======================= World clock =======================

    sealed class WorldClockView : WidgetView
    {
        StackPanel _rows;

        protected override void Build()
        {
            var stack = new StackPanel { MinWidth = 250 };
            stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "World clock" : C.Title));
            _rows = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            stack.Children.Add(_rows);
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            _rows.Children.Clear();
            foreach (var id in C.Items)
            {
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(id);
                    var t = TimeZoneInfo.ConvertTime(now, tz);
                    var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
                    var time = Text(C.Use24Hour ? t.ToString("HH:mm") : t.ToString("h:mm tt"), 22, null, FontWeights.Light);
                    DockPanel.SetDock(time, Dock.Right);
                    time.Margin = new Thickness(16, 0, 0, 0);
                    row.Children.Add(time);
                    var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    var name = Text(UI.ClockFlyout.CityName(tz), 13.5, null, FontWeights.SemiBold);
                    name.TextTrimming = TextTrimming.CharacterEllipsis;
                    name.MaxWidth = 170;
                    left.Children.Add(name);
                    double diff = (t - now).TotalHours;
                    string day = t.Date == now.Date ? "Today" : t.Date > now.Date ? "Tomorrow" : "Yesterday";
                    left.Children.Add(Text($"{day}, {(diff >= 0 ? "+" : "")}{diff:0.#} hrs", 11.5, Dim, null, new FontFamily("Segoe UI")));
                    row.Children.Add(left);
                    _rows.Children.Add(row);
                }
                catch { }
            }
            if (_rows.Children.Count == 0) _rows.Children.Add(Text("Add cities in the widget settings", 12.5, Dim));
        }
    }
}
