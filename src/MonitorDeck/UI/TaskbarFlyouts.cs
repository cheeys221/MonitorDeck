using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>A see-through dark layer over a whole screen (software dimming). Clicks pass through.</summary>
    public sealed class DimLayer : PixelWindow
    {
        public DimLayer(double strength)
        {
            AllowsTransparency = true;
            Topmost = true;
            Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Math.Clamp(strength, 0, 0.9)), 0, 0, 0));
            CreateHandle(0x20 /* WS_EX_TRANSPARENT */);
        }
    }

    /// <summary>Current weather and the next few days (opens from the taskbar's weather button).</summary>
    public sealed class WeatherFlyout : GlassPanel
    {
        static readonly FontFamily Symbols = new FontFamily("Segoe UI Symbol");
        readonly Engine _engine;
        readonly StackPanel _root = new StackPanel { Width = 340, Margin = new Thickness(20, 16, 20, 14) };

        public WeatherFlyout(Engine engine, WeatherReport report)
        {
            _engine = engine;
            Title = "MonitorDeck weather";
            Content = _root;
            Show(report);
            Loaded += async (s, e) =>
            {
                // Freshen up in the background (the bar may be showing something a few minutes old).
                try
                {
                    var fresh = await WeatherService.GetAsync(engine.Settings.Taskbar.WeatherCity, Units.Fahrenheit, force: true);
                    if (fresh != null) Show(fresh);
                }
                catch { }
            };
        }

        void Show(WeatherReport r)
        {
            _root.Children.Clear();
            if (r == null)
            {
                _root.Children.Add(Label("Weather", 15, null, FontWeights.SemiBold));
                var msg = Label(string.IsNullOrWhiteSpace(_engine.Settings.Taskbar.WeatherCity)
                    ? "Set your city in MonitorDeck settings (Taskbars › Weather), or allow apps to use your location in Windows Settings › Privacy › Location."
                    : $"Couldn't find \"{_engine.Settings.Taskbar.WeatherCity}\". Check the city name in Taskbars settings.", 12.5, AppTheme.Dim);
                msg.TextWrapping = TextWrapping.Wrap;
                msg.Margin = new Thickness(0, 8, 0, 8);
                _root.Children.Add(msg);
                _root.Children.Add(SettingsLink());
                return;
            }
            var (desc, glyph) = r.Now;
            var place = Label(r.Place.ToUpperInvariant(), 11, AppTheme.Dim, FontWeights.SemiBold);
            _root.Children.Add(place);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            var icon = Label(glyph, 40, AppTheme.Accent);
            icon.FontFamily = Symbols;
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
            var temp = Label($"{r.Temp:0}{r.Unit}", 42, null, FontWeights.Light);
            temp.Margin = new Thickness(12, 0, 0, 0);
            row.Children.Add(temp);
            _root.Children.Add(row);
            _root.Children.Add(Label(desc, 15, null, FontWeights.SemiBold));
            var extra = Label($"Feels {r.Feels:0}°  ·  Humidity {r.Humidity:0}%  ·  Wind {r.Wind:0} {r.WindUnit}", 12, AppTheme.Dim);
            extra.Margin = new Thickness(0, 2, 0, 12);
            _root.Children.Add(extra);

            var days = new UniformGrid { Columns = Math.Max(1, Math.Min(4, r.Days.Count - 1)) };
            foreach (var d in r.Days.Skip(1).Take(4))
            {
                var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                var name = Label(d.Day.ToString("ddd", CultureInfo.CurrentCulture), 11.5, AppTheme.Dim, FontWeights.SemiBold);
                name.HorizontalAlignment = HorizontalAlignment.Center;
                col.Children.Add(name);
                var g = Label(WeatherService.Describe(d.Code, true).Glyph, 22, AppTheme.Accent);
                g.FontFamily = Symbols;
                g.HorizontalAlignment = HorizontalAlignment.Center;
                g.Margin = new Thickness(0, 2, 0, 2);
                col.Children.Add(g);
                var hl = Label($"{d.Max:0}° / {d.Min:0}°", 12);
                hl.HorizontalAlignment = HorizontalAlignment.Center;
                col.Children.Add(hl);
                days.Children.Add(col);
            }
            _root.Children.Add(days);
            var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var link = SettingsLink();
            DockPanel.SetDock(link, Dock.Right);
            foot.Children.Add(link);
            var when = Label("Updated " + Units.Time(r.Fetched) + "  ·  Open-Meteo", 11, AppTheme.Dim);
            when.VerticalAlignment = VerticalAlignment.Center;
            foot.Children.Add(when);
            _root.Children.Add(foot);
        }

        FrameworkElement SettingsLink()
        {
            var t = Tile(Label("Change city", 12, AppTheme.Accent), () => { CloseAnimated(); _engine.ShowSettings("PageTaskbars", "WeatherCityBox"); }, new Thickness(8, 4, 8, 4));
            t.HorizontalAlignment = HorizontalAlignment.Left;
            return t;
        }
    }

    /// <summary>Calendar and world clocks (opens from the taskbar clock).</summary>
    public sealed class ClockFlyout : GlassPanel
    {
        readonly TaskbarSettings _s;
        readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly TextBlock _time = Label("", 34, null, FontWeights.Light);
        readonly TextBlock _date = Label("", 13, AppTheme.Dim);
        readonly StackPanel _clocks = new StackPanel();
        readonly StackPanel _calendar = new StackPanel();
        DateTime _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        public ClockFlyout(TaskbarSettings s)
        {
            _s = s;
            Title = "MonitorDeck calendar";
            var root = new StackPanel { Width = 330, Margin = new Thickness(20, 16, 20, 14) };
            root.Children.Add(_time);
            root.Children.Add(_date);
            _calendar.Margin = new Thickness(0, 14, 0, 0);
            root.Children.Add(_calendar);
            if (s.WorldClocks.Count > 0)
            {
                root.Children.Add(new Border { Height = 1, Background = AppTheme.Hover, Margin = new Thickness(0, 12, 0, 8) });
                root.Children.Add(_clocks);
            }
            var notes = Tile(StartMenu.Row(null, "Notifications", ""), () => { CloseAnimated(); Win32.PressKeys(0x5B, (byte)'N'); }, new Thickness(8, 6, 8, 6));
            notes.Margin = new Thickness(-8, 8, 0, 0);
            notes.HorizontalAlignment = HorizontalAlignment.Left;
            root.Children.Add(notes);
            Content = root;
            RenderCalendar();
            Update();
            _tick.Tick += (s2, e) => Update();
            _tick.Start();
            Closed += (s2, e) => _tick.Stop();
        }

        void Update()
        {
            var now = DateTime.Now;
            _time.Text = Units.Time(now, true);
            _date.Text = now.ToString("D");
            _clocks.Children.Clear();
            foreach (var id in _s.WorldClocks)
            {
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(id);
                    var t = TimeZoneInfo.ConvertTime(now, tz);
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                    var right = Label(Units.Time(t), 15, null, FontWeights.SemiBold);
                    DockPanel.SetDock(right, Dock.Right);
                    row.Children.Add(right);
                    var diff = (t - now).TotalHours;
                    string day = t.Date == now.Date ? "Today" : t.Date > now.Date ? "Tomorrow" : "Yesterday";
                    var left = new StackPanel();
                    left.Children.Add(Label(CityName(tz), 13));
                    left.Children.Add(Label($"{day}, {(diff >= 0 ? "+" : "")}{diff:0.#}h", 11, AppTheme.Dim));
                    row.Children.Add(left);
                    _clocks.Children.Add(row);
                }
                catch { }
            }
        }

        /// <summary>"(UTC+09:00) Osaka, Sapporo, Tokyo" → "Osaka, Sapporo, Tokyo".</summary>
        internal static string CityName(TimeZoneInfo tz)
        {
            var n = tz.DisplayName;
            int i = n.IndexOf(')');
            return i > 0 && i + 2 < n.Length ? n.Substring(i + 2) : n;
        }

        void RenderCalendar()
        {
            _calendar.Children.Clear();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var next = Tile(Glyph("", 11), () => { _month = _month.AddMonths(1); RenderCalendar(); }, new Thickness(8, 6, 8, 6));
            var prev = Tile(Glyph("", 11), () => { _month = _month.AddMonths(-1); RenderCalendar(); }, new Thickness(8, 6, 8, 6));
            DockPanel.SetDock(next, Dock.Right);
            DockPanel.SetDock(prev, Dock.Right);
            head.Children.Add(next);
            head.Children.Add(prev);
            head.Children.Add(Label(_month.ToString("MMMM yyyy"), 14, null, FontWeights.SemiBold));
            _calendar.Children.Add(head);

            var grid = new UniformGrid { Columns = 7 };
            var fmt = CultureInfo.CurrentCulture.DateTimeFormat;
            int first = (int)fmt.FirstDayOfWeek;
            for (int i = 0; i < 7; i++)
            {
                var d = Label(fmt.GetShortestDayName((DayOfWeek)((first + i) % 7)), 11, AppTheme.Dim, FontWeights.SemiBold);
                d.HorizontalAlignment = HorizontalAlignment.Center;
                grid.Children.Add(d);
            }
            var start = _month.AddDays(-(((int)_month.DayOfWeek - first + 7) % 7));
            for (int i = 0; i < 42; i++)
            {
                var day = start.AddDays(i);
                bool today = day == DateTime.Today;
                var t = Label(day.Day.ToString(), 13, today ? Brushes.White : day.Month == _month.Month ? AppTheme.Text : AppTheme.Dim, today ? FontWeights.SemiBold : FontWeights.Normal);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                grid.Children.Add(new Border { Height = 34, Width = 34, CornerRadius = new CornerRadius(17), Background = today ? AppTheme.Accent : Brushes.Transparent, Child = t, Opacity = day.Month == _month.Month ? 1 : 0.5 });
            }
            _calendar.Children.Add(grid);
        }
    }

    /// <summary>Brightness sliders for each monitor plus a software dim for all of them.</summary>
    public sealed class BrightnessFlyout : GlassPanel
    {
        readonly StackPanel _list = new StackPanel();

        public BrightnessFlyout()
        {
            Title = "MonitorDeck brightness";
            var root = new StackPanel { Width = 320, Margin = new Thickness(18, 14, 18, 16) };
            root.Children.Add(Label("Brightness", 15, null, FontWeights.SemiBold));
            _list.Margin = new Thickness(0, 8, 0, 0);
            _list.Children.Add(Label("Checking your monitors…", 12, AppTheme.Dim));
            root.Children.Add(_list);

            root.Children.Add(new Border { Height = 1, Background = AppTheme.Hover, Margin = new Thickness(0, 12, 0, 10) });
            root.Children.Add(Label("Extra dim (all screens)", 12, AppTheme.Dim));
            var dim = SliderRow("", Brightness.Dim, 0, 80, v => Brightness.Dim = (int)v);
            root.Children.Add(dim);
            Content = root;
            Loaded += async (s, e) =>
            {
                var screens = await Task.Run(Brightness.Read);
                _list.Children.Clear();
                foreach (var sc in screens)
                {
                    var screen = sc;
                    _list.Children.Add(Label(screen.Name, 12, AppTheme.Dim));
                    if (!screen.Supported)
                    {
                        var no = Label("Doesn't support brightness control (turn on DDC/CI in the monitor's menu)", 11, AppTheme.Dim);
                        no.TextWrapping = TextWrapping.Wrap;
                        no.Margin = new Thickness(0, 2, 0, 10);
                        _list.Children.Add(no);
                        continue;
                    }
                    _list.Children.Add(SliderRow("", screen.Value, 0, 100, v => Brightness.Set(screen, (int)v)));
                }
            };
        }

        static FrameworkElement SliderRow(string glyph, double value, double min, double max, Action<double> changed)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 10) };
            var g = Glyph(glyph, 15);
            g.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(g, Dock.Left);
            row.Children.Add(g);
            var label = Label($"{value:0}", 12);
            label.Width = 30;
            label.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(label, Dock.Right);
            row.Children.Add(label);
            var slider = new Slider { Minimum = min, Maximum = max, Value = value, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
            // Apply after a short pause so dragging doesn't flood the monitor with commands.
            var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            debounce.Tick += (s, e) => { debounce.Stop(); changed(slider.Value); };
            slider.ValueChanged += (s, e) => { label.Text = $"{slider.Value:0}"; debounce.Stop(); debounce.Start(); };
            row.Children.Add(slider);
            return row;
        }
    }

    /// <summary>Quick resolution / refresh rate / orientation switcher for one monitor.</summary>
    public sealed class ResolutionFlyout : GlassPanel
    {
        readonly Engine _engine;

        public ResolutionFlyout(Engine engine, MonitorInfo m)
        {
            _engine = engine;
            Title = "MonitorDeck display";
            var root = new StackPanel { Width = 300, Margin = new Thickness(18, 14, 18, 16) };
            root.Children.Add(Label("Display", 15, null, FontWeights.SemiBold));
            root.Children.Add(Label(m.Label, 12, AppTheme.Dim));

            var current = DisplayConfig.Capture().FirstOrDefault(c => c.DeviceName == m.DeviceName);
            var modes = DisplayConfig.GetModes(m.DeviceName);
            var resolutions = modes.Select(x => (x.W, x.H)).Distinct().OrderByDescending(x => x.W * x.H).ToList();

            var res = new ComboBox { Margin = new Thickness(0, 4, 0, 10) };
            foreach (var r in resolutions) res.Items.Add($"{r.W} × {r.H}");
            var rate = new ComboBox { Margin = new Thickness(0, 4, 0, 10) };
            var orient = new ComboBox { Margin = new Thickness(0, 4, 0, 14), ItemsSource = DisplayConfig.OrientationNames };

            void FillRates()
            {
                rate.Items.Clear();
                if (res.SelectedIndex < 0) return;
                var r = resolutions[res.SelectedIndex];
                foreach (var hz in modes.Where(x => x.W == r.W && x.H == r.H).Select(x => x.Hz).Distinct().OrderByDescending(x => x)) rate.Items.Add($"{hz} Hz");
                rate.SelectedItem = current != null && rate.Items.Contains($"{current.Frequency} Hz") ? $"{current.Frequency} Hz" : (rate.Items.Count > 0 ? rate.Items[0] : null);
            }
            res.SelectionChanged += (s, e) => FillRates();
            if (current != null) res.SelectedIndex = resolutions.FindIndex(r => r.W == current.Width && r.H == current.Height);
            if (res.SelectedIndex < 0 && res.Items.Count > 0) res.SelectedIndex = 0;
            orient.SelectedIndex = current != null ? Math.Clamp(current.Orientation, 0, 3) : 0;

            root.Children.Add(Label("Resolution", 12, AppTheme.Dim));
            root.Children.Add(res);
            root.Children.Add(Label("Refresh rate", 12, AppTheme.Dim));
            root.Children.Add(rate);
            root.Children.Add(Label("Orientation", 12, AppTheme.Dim));
            root.Children.Add(orient);
            var apply = new Button { Content = "Apply", HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)Application.Current.FindResource("AccentButton") };
            apply.Click += (s, e) =>
            {
                if (current == null || res.SelectedIndex < 0) return;
                var r = resolutions[res.SelectedIndex];
                int.TryParse((rate.SelectedItem as string)?.Replace(" Hz", ""), out int hz);
                var all = DisplayConfig.Capture();
                var mine = all.First(c => c.DeviceName == m.DeviceName);
                mine.Width = r.W; mine.Height = r.H;
                if (hz > 0) mine.Frequency = hz;
                int newOrient = Math.Max(0, orient.SelectedIndex);
                // Turning a screen sideways swaps its width and height.
                if ((newOrient % 2) != (current.Orientation % 2)) (mine.Width, mine.Height) = (mine.Height, mine.Width);
                mine.Orientation = newOrient;
                CloseOnDeactivate = false;
                Close();
                _engine.ApplyDisplaySettingsWithConfirm(() => DisplayConfig.Apply(all), null);
            };
            root.Children.Add(apply);

            // Input source (HDMI, DisplayPort...) over DDC/CI. The monitor then shows that device instead.
            root.Children.Add(Label("Input", 12, AppTheme.Dim));
            ((FrameworkElement)root.Children[root.Children.Count - 1]).Margin = new Thickness(0, 14, 0, 4);
            var inputs = new WrapPanel();
            foreach (var (name, code) in Brightness.Inputs)
            {
                var c = code;
                var tile = Tile(Label(name, 12), () =>
                {
                    if (MessageBox.Show($"Switch {m.Label} to {name}? It will show that device instead of this PC.", "MonitorDeck", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                        Brightness.SetInput(m, c);
                }, new Thickness(10, 5, 10, 5));
                tile.Margin = new Thickness(0, 0, 6, 6);
                tile.Background = AppTheme.Hover;
                inputs.Children.Add(tile);
            }
            root.Children.Add(inputs);
            Content = root;
        }
    }
}
