using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using MonitorDeck.Core;

namespace MonitorDeck.UI.Widgets
{
    /// <summary>The content of one widget. Each kind of widget is a subclass.</summary>
    public abstract class WidgetView : IDisposable
    {
        protected static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        protected static readonly FontFamily Symbols = new FontFamily("Segoe UI Symbol");

        protected WidgetConfig C { get; private set; }
        protected WidgetManager M { get; private set; }
        protected Brush Fore { get; private set; }
        protected Brush Dim { get; private set; }
        protected Brush AccentBrush { get; private set; }
        protected Color AccentColor { get; private set; }
        protected FontFamily Font { get; private set; }

        public FrameworkElement Root { get; protected set; }
        public virtual Thickness Padding => new Thickness(18, 14, 18, 16);
        public virtual bool NeedsFocus => false;

        /// <summary>Builds the view for a widget. A web page passes its browser on from <paramref name="previous"/>, so redraws don't reload the page.</summary>
        public static WidgetView Create(WidgetConfig c, WidgetManager m, WidgetView previous = null)
        {
            WidgetView v = c.Type switch
            {
                WidgetConfig.Web => new WebPageView(previous as WebPageView),
                WidgetConfig.Calendar => new CalendarView(),
                WidgetConfig.SystemMonitor => new SystemView(),
                WidgetConfig.Disks => new DisksView(),
                WidgetConfig.Network => new NetworkView(),
                WidgetConfig.Battery => new BatteryView(),
                WidgetConfig.Note => new NoteView(),
                WidgetConfig.Launcher => new LauncherView(),
                WidgetConfig.Countdown => new CountdownView(),
                WidgetConfig.Photo => new PhotoView(),
                WidgetConfig.Weather => new WeatherView(),
                WidgetConfig.Custom => new CustomView(),
                WidgetConfig.Media => new MediaView(),
                WidgetConfig.Todo => new TodoView(),
                WidgetConfig.Clipboard => new ClipboardView(),
                WidgetConfig.Temps => new TempsView(),
                WidgetConfig.News => new NewsView(),
                WidgetConfig.Timer => new TimerView(),
                WidgetConfig.WorldClock => new WorldClockView(),
                WidgetConfig.FolderBox => new FolderBoxView(),
                WidgetConfig.StatusBoard => new StatusBoardView(),
                _ => c.Style == "Analog" ? new AnalogClockView() : new ClockView(),
            };
            v.C = c;
            v.M = m;
            var fore = ParseColor(c.Foreground, Colors.White);
            v.Fore = Frozen(fore);
            v.Dim = Frozen(Color.FromArgb(0xA8, fore.R, fore.G, fore.B));
            v.AccentColor = ParseColor(c.Accent, Color.FromRgb(0x4C, 0x9E, 0xFF));
            v.AccentBrush = Frozen(v.AccentColor);
            try { v.Font = new FontFamily(string.IsNullOrWhiteSpace(c.Font) ? "Segoe UI Variable Display" : c.Font + ", Segoe UI"); }
            catch { v.Font = new FontFamily("Segoe UI"); }
            v.Build();
            return v;
        }

        protected abstract void Build();

        /// <summary>
        /// Widgets that fill a resized box (text re-wraps, photo fills). All the others keep their layout and
        /// scale up or down to fit the box.
        /// </summary>
        public static bool Flowing(string type) => type == WidgetConfig.Note || type == WidgetConfig.Custom || type == WidgetConfig.Todo
            || type == WidgetConfig.Clipboard || type == WidgetConfig.News || type == WidgetConfig.Photo || type == WidgetConfig.Launcher
            || type == WidgetConfig.FolderBox || type == WidgetConfig.StatusBoard || type == WidgetConfig.Web;

        /// <summary>Lets the content stretch to the box the widget was resized to.</summary>
        public virtual void FitToBox()
        {
            Root.Width = double.NaN;
            Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        public virtual void Tick(SystemStats s, DateTime now) { }
        public virtual void AddMenuItems(ContextMenu menu) { }
        public virtual void Dispose() { }

        // ---- small helpers ----

        protected static Color ParseColor(string s, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(s); } catch { return fallback; }
        }

        protected static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        protected TextBlock Text(string text, double size, Brush brush = null, FontWeight? weight = null, FontFamily font = null) => new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = brush ?? Fore,
            FontWeight = weight ?? FontWeights.Normal,
            FontFamily = font ?? Font,
        };

        protected TextBlock Caption(string text) => Text(text.ToUpperInvariant(), 11, Dim, FontWeights.SemiBold, new FontFamily("Segoe UI"));

        protected TextBlock Glyph(string glyph, double size, Brush brush = null) => new TextBlock
        {
            Text = glyph,
            FontFamily = Icons,
            FontSize = size,
            Foreground = brush ?? Fore,
            VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>A thin rounded progress bar.</summary>
        protected (Border Track, Border Fill) Bar(double width, double height = 6)
        {
            var fill = new Border { Background = AccentBrush, CornerRadius = new CornerRadius(height / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            var track = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(height / 2),
                Background = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                Child = fill,
            };
            return (track, fill);
        }

        protected void SetBar((Border Track, Border Fill) bar, double fraction)
        {
            double w = bar.Track.Width * Math.Clamp(fraction, 0, 1);
            if (M.Animations)
                bar.Fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(w, TimeSpan.FromMilliseconds(500)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            else bar.Fill.Width = w;
        }

        /// <summary>Line chart of recent values (0..max).</summary>
        protected static void Sparkline(Polyline line, Polygon area, IList<double> values, double w, double h, double max)
        {
            var pts = new PointCollection();
            if (values.Count > 1)
            {
                max = Math.Max(max, 1e-9);
                for (int i = 0; i < values.Count; i++)
                    pts.Add(new Point(w * i / 59.0 + (60 - values.Count) * w / 59.0, h - h * Math.Clamp(values[i] / max, 0, 1)));
            }
            line.Points = pts;
            if (area != null)
            {
                var poly = new PointCollection(pts);
                if (pts.Count > 0) { poly.Add(new Point(pts[pts.Count - 1].X, h)); poly.Add(new Point(pts[0].X, h)); }
                area.Points = poly;
            }
        }

        protected (Canvas Canvas, Polyline Line, Polygon Area) Chart(double w, double h, Color color)
        {
            var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true };
            var area = new Polygon { Fill = new LinearGradientBrush(Color.FromArgb(0x70, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B), 90) };
            var line = new Polyline { Stroke = Frozen(color), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
            canvas.Children.Add(area);
            canvas.Children.Add(line);
            return (canvas, line, area);
        }

        /// <summary>A circular gauge (0..1) with a label inside.</summary>
        protected sealed class Ring
        {
            readonly System.Windows.Shapes.Path _arc = new System.Windows.Shapes.Path { StrokeThickness = 7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            readonly double _size;
            public Grid Root { get; } = new Grid();
            public TextBlock Value { get; }
            double _shown;

            public Ring(WidgetView v, double size, string caption)
            {
                _size = size;
                Root.Width = Root.Height = size;
                Root.Children.Add(new Ellipse { Stroke = Frozen(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)), StrokeThickness = 7, Margin = new Thickness(3.5) });
                _arc.Stroke = new LinearGradientBrush(v.AccentColor, Color.FromRgb((byte)Math.Min(255, v.AccentColor.R + 90), (byte)Math.Max(0, v.AccentColor.G - 30), 255), 45);
                Root.Children.Add(_arc);
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                Value = v.Text("0%", size * 0.22, null, FontWeights.SemiBold);
                Value.HorizontalAlignment = HorizontalAlignment.Center;
                stack.Children.Add(Value);
                var cap = v.Caption(caption);
                cap.HorizontalAlignment = HorizontalAlignment.Center;
                cap.FontSize = 10;
                stack.Children.Add(cap);
                Root.Children.Add(stack);
            }

            public void Set(double fraction)
            {
                fraction = Math.Clamp(fraction, 0, 0.9999);
                // Ease the arc toward the new value so it glides instead of jumping.
                _shown += (fraction - _shown) * 0.6;
                double r = _size / 2 - 3.5, c = _size / 2;
                double a = _shown * 2 * Math.PI;
                var end = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
                var fig = new PathFigure { StartPoint = new Point(c, c - r) };
                fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, _shown > 0.5, SweepDirection.Clockwise, true));
                _arc.Data = _shown < 0.002 ? null : new PathGeometry(new[] { fig });
            }
        }
    }

    // ======================= Clock =======================

    sealed class ClockView : WidgetView
    {
        TextBlock _time, _seconds, _ampm, _date;

        protected override void Build()
        {
            var stack = new StackPanel();
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            _time = Text("", 58, null, FontWeights.Light);
            _seconds = Text("", 26, AccentBrush, FontWeights.Normal);
            _seconds.VerticalAlignment = VerticalAlignment.Bottom;
            _seconds.Margin = new Thickness(1, 0, 0, 11);
            _ampm = Text("", 18, Dim, FontWeights.SemiBold);
            _ampm.VerticalAlignment = VerticalAlignment.Bottom;
            _ampm.Margin = new Thickness(8, 0, 0, 13);
            row.Children.Add(_time);
            if (C.ShowSeconds) row.Children.Add(_seconds);
            if (!Units.Hour24) row.Children.Add(_ampm);
            _date = Text("", 15, Dim);
            _date.HorizontalAlignment = HorizontalAlignment.Center;
            _date.Margin = new Thickness(0, -6, 0, 0);
            stack.Children.Add(row);
            stack.Children.Add(_date);
            if (!string.IsNullOrWhiteSpace(C.Title))
            {
                var t = Caption(C.Title);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.Margin = new Thickness(0, 6, 0, 0);
                stack.Children.Add(t);
            }
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            _time.Text = Units.ClockFace(now);
            _seconds.Text = ":" + now.ToString("ss");
            _ampm.Text = Units.AmPmOf(now);
            _date.Text = now.ToString("dddd, d MMMM");
        }
    }

    sealed class AnalogClockView : WidgetView
    {
        const double Size = 170;
        readonly RotateTransform _hour = new RotateTransform(), _minute = new RotateTransform(), _second = new RotateTransform();
        TextBlock _date;

        protected override void Build()
        {
            double c = Size / 2;
            var canvas = new Canvas { Width = Size, Height = Size };
            canvas.Children.Add(new Ellipse { Width = Size, Height = Size, Stroke = Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), StrokeThickness = 1.5 });
            for (int i = 0; i < 60; i++)
            {
                bool major = i % 5 == 0;
                double a = i * Math.PI / 30, r1 = c - (major ? 14 : 8), r2 = c - 4;
                canvas.Children.Add(new Line
                {
                    X1 = c + r1 * Math.Sin(a), Y1 = c - r1 * Math.Cos(a),
                    X2 = c + r2 * Math.Sin(a), Y2 = c - r2 * Math.Cos(a),
                    Stroke = major ? Fore : Dim, StrokeThickness = major ? 2.5 : 1, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    Opacity = major ? 1 : 0.5,
                });
            }
            _date = Text("", 12, Dim, FontWeights.SemiBold);
            _date.Width = Size;
            _date.TextAlignment = TextAlignment.Center;
            Canvas.SetTop(_date, c + 26);
            canvas.Children.Add(_date);

            Line Hand(double length, double thickness, Brush brush, RotateTransform rt, double tail = 10)
            {
                var l = new Line { X1 = c, Y1 = c + tail, X2 = c, Y2 = c - length, Stroke = brush, StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = rt };
                rt.CenterX = c;
                rt.CenterY = c;
                canvas.Children.Add(l);
                return l;
            }
            Hand(c * 0.5, 5, Fore, _hour);
            Hand(c * 0.74, 3.5, Fore, _minute);
            if (C.ShowSeconds) Hand(c * 0.82, 1.5, AccentBrush, _second, 18);
            canvas.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = AccentBrush, Margin = new Thickness(c - 4.5, c - 4.5, 0, 0) });
            Root = canvas;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            _hour.Angle = (now.Hour % 12 + now.Minute / 60.0) * 30;
            _minute.Angle = (now.Minute + now.Second / 60.0) * 6;
            double target = now.Second * 6;
            if (M.Animations && target != 0)
                _second.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(260)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 } });
            else { _second.BeginAnimation(RotateTransform.AngleProperty, null); _second.Angle = target; }
            _date.Text = now.ToString("ddd d").ToUpperInvariant();
        }
    }

    // ======================= Calendar =======================

    sealed class CalendarView : WidgetView
    {
        DateTime _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        DateTime _builtFor;
        readonly StackPanel _stack = new StackPanel();

        protected override void Build() { Root = _stack; Render(); }

        void Render()
        {
            _builtFor = DateTime.Today;
            _stack.Children.Clear();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var next = NavButton("", 1);
            var prev = NavButton("", -1);
            DockPanel.SetDock(next, Dock.Right);
            DockPanel.SetDock(prev, Dock.Right);
            header.Children.Add(next);
            header.Children.Add(prev);
            header.Children.Add(Text(_month.ToString("MMMM yyyy"), 17, null, FontWeights.SemiBold));
            _stack.Children.Add(header);

            var grid = new UniformGrid { Columns = 7 };
            var culture = CultureInfo.CurrentCulture;
            int first = (int)culture.DateTimeFormat.FirstDayOfWeek;
            for (int i = 0; i < 7; i++)
            {
                var d = Text(culture.DateTimeFormat.GetShortestDayName((DayOfWeek)((first + i) % 7)), 11, Dim, FontWeights.SemiBold, new FontFamily("Segoe UI"));
                d.HorizontalAlignment = HorizontalAlignment.Center;
                d.Margin = new Thickness(0, 0, 0, 4);
                grid.Children.Add(d);
            }
            int offset = ((int)_month.DayOfWeek - first + 7) % 7;
            var start = _month.AddDays(-offset);
            for (int i = 0; i < 42; i++)
            {
                var day = start.AddDays(i);
                bool today = day == DateTime.Today, inMonth = day.Month == _month.Month;
                var t = Text(day.Day.ToString(), 13, today ? Brushes.White : inMonth ? Fore : Dim, today ? FontWeights.SemiBold : FontWeights.Normal, new FontFamily("Segoe UI"));
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.VerticalAlignment = VerticalAlignment.Center;
                if (!inMonth) t.Opacity = 0.45;
                grid.Children.Add(new Border
                {
                    Width = 30, Height = 28,
                    CornerRadius = new CornerRadius(14),
                    Background = today ? AccentBrush : Brushes.Transparent,
                    Child = t,
                });
            }
            _stack.Children.Add(grid);
        }

        Border NavButton(string glyph, int delta)
        {
            var b = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = Glyph(glyph, 11, Dim) };
            ((TextBlock)b.Child).HorizontalAlignment = HorizontalAlignment.Center;
            b.MouseEnter += (s, e) => b.Background = Frozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonDown += (s, e) => e.Handled = true;
            b.MouseLeftButtonUp += (s, e) => { _month = _month.AddMonths(delta); Render(); e.Handled = true; };
            return b;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            if (_builtFor != DateTime.Today) { _month = new DateTime(now.Year, now.Month, 1); Render(); }
        }

        public override void AddMenuItems(ContextMenu menu)
        {
            menu.Items.Add(Menus.Item("Back to this month", "", () => { _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); Render(); }));
        }
    }

    // ======================= System monitor =======================

    sealed class SystemView : WidgetView
    {
        Ring _cpu, _ram;
        TextBlock _detail;
        (Canvas Canvas, Polyline Line, Polygon Area) _cpuChart, _ramChart;

        protected override void Build()
        {
            var stack = new StackPanel();
            stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "System" : C.Title));
            var rings = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 10) };
            _cpu = new Ring(this, 92, "CPU");
            _ram = new Ring(this, 92, "Memory");
            _ram.Root.Margin = new Thickness(18, 0, 0, 0);
            rings.Children.Add(_cpu.Root);
            rings.Children.Add(_ram.Root);
            stack.Children.Add(rings);
            var charts = new Grid { Width = 202, Height = 40 };
            _ramChart = Chart(202, 40, Color.FromRgb(0xB0, 0x7C, 0xFF));
            _cpuChart = Chart(202, 40, AccentColor);
            charts.Children.Add(_ramChart.Canvas);
            charts.Children.Add(_cpuChart.Canvas);
            stack.Children.Add(charts);
            _detail = Text("", 11.5, Dim, null, new FontFamily("Segoe UI"));
            _detail.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(_detail);
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            _cpu.Set(s.Cpu / 100);
            _cpu.Value.Text = $"{s.Cpu:0}%";
            _ram.Set(s.Ram / 100);
            _ram.Value.Text = $"{s.Ram:0}%";
            Sparkline(_cpuChart.Line, _cpuChart.Area, s.CpuHistory, 202, 40, 100);
            Sparkline(_ramChart.Line, _ramChart.Area, s.RamHistory, 202, 40, 100);
            _detail.Text = $"{s.RamUsedGb:0.0} of {s.RamTotalGb:0} GB  ·  up {SystemStats.Uptime()}";
        }
    }

    // ======================= Disks =======================

    sealed class DisksView : WidgetView
    {
        readonly StackPanel _list = new StackPanel();
        DateTime _last;

        protected override void Build()
        {
            var stack = new StackPanel { MinWidth = 220 };
            stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "Storage" : C.Title));
            _list.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(_list);
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            if ((now - _last).TotalSeconds < 30 && _list.Children.Count > 0) return;
            _last = now;
            _list.Children.Clear();
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable)))
            {
                try
                {
                    double total = d.TotalSize / 1073741824.0, free = d.AvailableFreeSpace / 1073741824.0;
                    var row = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
                    var top = new DockPanel();
                    var right = Text($"{free:0} GB free", 11.5, Dim, null, new FontFamily("Segoe UI"));
                    DockPanel.SetDock(right, Dock.Right);
                    top.Children.Add(right);
                    string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local disk" : d.VolumeLabel;
                    top.Children.Add(Text($"{d.Name.TrimEnd('\\')}  {label}", 13, null, FontWeights.SemiBold, new FontFamily("Segoe UI")));
                    row.Children.Add(top);
                    var bar = Bar(220, 7);
                    bar.Track.Margin = new Thickness(0, 5, 0, 0);
                    double used = total > 0 ? (total - free) / total : 0;
                    if (used > 0.9) bar.Fill.Background = Frozen(Color.FromRgb(0xFF, 0x6B, 0x6B));
                    row.Children.Add(bar.Track);
                    SetBar(bar, used);
                    _list.Children.Add(row);
                }
                catch { }
            }
        }
    }

    // ======================= Network =======================

    sealed class NetworkView : WidgetView
    {
        TextBlock _down, _up;
        (Canvas Canvas, Polyline Line, Polygon Area) _downChart, _upChart;

        protected override void Build()
        {
            var stack = new StackPanel();
            stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "Network" : C.Title));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
            row.Children.Add(Stat("", out _down, AccentBrush));
            var upPanel = Stat("", out _up, Frozen(Color.FromRgb(0xB0, 0x7C, 0xFF)));
            upPanel.Margin = new Thickness(20, 0, 0, 0);
            row.Children.Add(upPanel);
            stack.Children.Add(row);
            var charts = new Grid { Width = 230, Height = 44 };
            _upChart = Chart(230, 44, Color.FromRgb(0xB0, 0x7C, 0xFF));
            _downChart = Chart(230, 44, AccentColor);
            charts.Children.Add(_upChart.Canvas);
            charts.Children.Add(_downChart.Canvas);
            stack.Children.Add(charts);
            Root = stack;
        }

        StackPanel Stat(string glyph, out TextBlock value, Brush color)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(Glyph(glyph, 16, color));
            value = Text("—", 18, null, FontWeights.SemiBold);
            value.Margin = new Thickness(6, 0, 0, 0);
            value.MinWidth = 90;
            p.Children.Add(value);
            return p;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            _down.Text = SystemStats.Speed(s.Down);
            _up.Text = SystemStats.Speed(s.Up);
            double max = Math.Max(s.DownHistory.DefaultIfEmpty(0).Max(), s.UpHistory.DefaultIfEmpty(0).Max()) * 1.15;
            Sparkline(_downChart.Line, _downChart.Area, s.DownHistory, 230, 44, Math.Max(max, 16 * 1024));
            Sparkline(_upChart.Line, _upChart.Area, s.UpHistory, 230, 44, Math.Max(max, 16 * 1024));
        }
    }

    // ======================= Battery =======================

    sealed class BatteryView : WidgetView
    {
        TextBlock _percent, _state, _glyph;
        (Border Track, Border Fill) _bar;

        protected override void Build()
        {
            var stack = new StackPanel { MinWidth = 200 };
            stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? "Battery" : C.Title));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
            _glyph = Glyph("", 26, AccentBrush);
            _percent = Text("", 40, null, FontWeights.Light);
            _percent.Margin = new Thickness(10, 0, 0, 0);
            row.Children.Add(_glyph);
            row.Children.Add(_percent);
            stack.Children.Add(row);
            _bar = Bar(200, 8);
            stack.Children.Add(_bar.Track);
            _state = Text("", 12, Dim, null, new FontFamily("Segoe UI"));
            _state.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(_state);
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            var b = SystemStats.Battery();
            if (!b.HasBattery)
            {
                _percent.Text = "AC";
                _glyph.Text = "";
                _state.Text = "This PC runs on mains power";
                SetBar(_bar, 1);
                return;
            }
            _percent.Text = $"{b.Percent:0}%";
            _glyph.Text = ((char)((b.Charging ? 0xE85A : 0xE850) + (int)Math.Round(b.Percent / 10))).ToString();
            _state.Text = b.Charging ? "Charging" : b.Left is TimeSpan t ? $"{(int)t.TotalHours}h {t.Minutes}m left" : "On battery";
            _bar.Fill.Background = b.Percent < 20 && !b.Charging ? Frozen(Color.FromRgb(0xFF, 0x6B, 0x6B)) : AccentBrush;
            SetBar(_bar, b.Percent / 100);
        }
    }

    // ======================= Sticky note =======================

    sealed class NoteView : WidgetView
    {
        TextBlock _view;
        TextBox _edit;
        public override bool NeedsFocus => true;

        protected override void Build()
        {
            var stack = new StackPanel { Width = Math.Max(160, C.Width > 0 ? C.Width : 230) };
            if (!string.IsNullOrWhiteSpace(C.Title))
            {
                var t = Text(C.Title, C.FontSize + 3, null, FontWeights.Bold);
                t.Margin = new Thickness(0, 0, 0, 6);
                stack.Children.Add(t);
            }
            var host = new Grid { MinHeight = 120 };
            _view = Text(C.Text, C.FontSize);
            _view.TextWrapping = TextWrapping.Wrap;
            _edit = new TextBox
            {
                Text = C.Text,
                FontSize = C.FontSize,
                FontFamily = Font,
                Foreground = Fore,
                CaretBrush = Fore,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
                Padding = new Thickness(-2, 0, 0, 0),
                Template = PlainTextBoxTemplate(),
            };
            host.Children.Add(_view);
            host.Children.Add(_edit);
            stack.Children.Add(host);
            host.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) { StartEditing(); e.Handled = true; } };
            _edit.LostKeyboardFocus += (s, e) => StopEditing();
            _edit.KeyDown += (s, e) => { if (e.Key == Key.Escape) StopEditing(); };
            Root = stack;
        }

        static ControlTemplate PlainTextBoxTemplate()
        {
            var t = new ControlTemplate(typeof(TextBox));
            var sv = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
            t.VisualTree = sv;
            return t;
        }

        void StartEditing()
        {
            _edit.Text = C.Text;
            _view.Visibility = Visibility.Collapsed;
            _edit.Visibility = Visibility.Visible;
            var w = Window.GetWindow(_edit);
            w?.Activate();
            _edit.Focus();
            _edit.CaretIndex = _edit.Text.Length;
        }

        void StopEditing()
        {
            if (_edit.Visibility != Visibility.Visible) return;
            C.Text = _edit.Text;
            _view.Text = C.Text;
            _edit.Visibility = Visibility.Collapsed;
            _view.Visibility = Visibility.Visible;
            M.SavePositions();
        }

        public override void AddMenuItems(ContextMenu menu) => menu.Items.Add(Menus.Item("Edit note", "", StartEditing, "Double-click"));
    }

    // ======================= App launcher =======================

    sealed class LauncherView : WidgetView
    {
        WrapPanel _grid;

        public override void FitToBox()
        {
            base.FitToBox();
            _grid.MaxWidth = double.PositiveInfinity; // let the icons spread across the box
        }

        protected override void Build()
        {
            var stack = new StackPanel();
            if (!string.IsNullOrWhiteSpace(C.Title)) stack.Children.Add(Caption(C.Title));
            _grid = new WrapPanel { MaxWidth = 4 * 76, Margin = new Thickness(0, 6, 0, 0) };
            stack.Children.Add(_grid);
            Render();
            Root = stack;
            stack.Loaded += (s, e) =>
            {
                var w = Window.GetWindow(stack);
                if (w == null) return;
                w.Drop -= OnDrop;
                w.Drop += OnDrop;
            };
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                foreach (var f in files) if (!C.Items.Contains(f)) C.Items.Add(f);
            M.SavePositions();
            Render();
        }

        void Render()
        {
            _grid.Children.Clear();
            if (C.Items.Count == 0)
            {
                var hint = Text("Drop apps, files or folders here", 13, Dim, null, new FontFamily("Segoe UI"));
                hint.Margin = new Thickness(4, 10, 4, 10);
                _grid.Children.Add(hint);
                return;
            }
            foreach (var item in C.Items.ToList()) _grid.Children.Add(Tile(item));
        }

        FrameworkElement Tile(string target)
        {
            bool web = target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            var icon = web ? null : TaskbarWindow.FileIcon(target);
            var stack = new StackPanel { Width = 72 };
            if (icon != null) stack.Children.Add(new Image { Source = icon, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center });
            else
            {
                var g = Glyph(web ? "" : Directory.Exists(target) ? "" : "", 28, AccentBrush);
                g.HorizontalAlignment = HorizontalAlignment.Center;
                stack.Children.Add(g);
            }
            string name = web ? new Uri(target).Host.Replace("www.", "") : System.IO.Path.GetFileNameWithoutExtension(target.TrimEnd('\\'));
            if (string.IsNullOrEmpty(name)) name = target;
            var label = Text(name, 11.5, null, null, new FontFamily("Segoe UI"));
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.TextAlignment = TextAlignment.Center;
            label.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(label);
            var tile = new Border
            {
                Child = stack,
                Padding = new Thickness(2, 8, 2, 6),
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(10),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = target,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1),
            };
            var hover = Frozen(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            tile.MouseEnter += (s, e) => tile.Background = hover;
            tile.MouseLeave += (s, e) => { tile.Background = Brushes.Transparent; Squish(tile, 1); };
            tile.PreviewMouseLeftButtonDown += (s, e) => Squish(tile, 0.92);
            tile.MouseLeftButtonUp += (s, e) =>
            {
                Squish(tile, 1);
                try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
                catch (Exception ex) { Log.Error(ex, "Launcher " + target); }
            };
            tile.MouseRightButtonUp += (s, e) =>
            {
                var menu = Menus.New(Menus.Header(icon, name, target));
                menu.Items.Add(Menus.Item("Open", Menus.NewWindow, () => { try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { } }));
                menu.Items.Add(Menus.Danger("Remove from launcher", "", () => { C.Items.Remove(target); M.SavePositions(); Render(); }));
                menu.IsOpen = true;
                e.Handled = true;
            };
            return tile;
        }

        void Squish(Border b, double to)
        {
            if (!M.Animations || b.RenderTransform is not ScaleTransform st) return;
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to < 1 ? 90 : 260)) { EasingFunction = to < 1 ? null : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
    }

    // ======================= Countdown =======================

    sealed class CountdownView : WidgetView
    {
        TextBlock _days, _rest, _when;

        protected override void Build()
        {
            var stack = new StackPanel { MinWidth = 200 };
            var title = Caption(string.IsNullOrWhiteSpace(C.Title) ? "Countdown" : C.Title);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(title);
            _days = Text("", 56, AccentBrush, FontWeights.SemiBold);
            _days.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(_days);
            _rest = Text("", 15, null, null);
            _rest.HorizontalAlignment = HorizontalAlignment.Center;
            _rest.Margin = new Thickness(0, -6, 0, 0);
            stack.Children.Add(_rest);
            _when = Text(C.Target.ToString("dddd d MMMM yyyy"), 11.5, Dim, null, new FontFamily("Segoe UI"));
            _when.HorizontalAlignment = HorizontalAlignment.Center;
            _when.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(_when);
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            var left = C.Target - now;
            if (left <= TimeSpan.Zero)
            {
                _days.Text = "Today!";
                _rest.Text = "The wait is over";
                return;
            }
            _days.Text = ((int)left.TotalDays).ToString();
            _rest.Text = $"{((int)left.TotalDays == 1 ? "day" : "days")}  ·  {left.Hours:00}:{left.Minutes:00}:{left.Seconds:00}";
        }
    }

    // ======================= Photo frame =======================

    sealed class PhotoView : WidgetView
    {
        Border _frame;

        public override void FitToBox()
        {
            _frame.Width = double.NaN;
            _frame.Height = double.NaN; // the picture fills the whole box
        }
        List<string> _files = new List<string>();
        int _index = -1;
        DateTime _next;
        public override Thickness Padding => new Thickness(0);

        protected override void Build()
        {
            double w = C.Width > 0 ? C.Width : 300;
            _frame = new Border
            {
                Width = w,
                Height = w * 0.68,
                CornerRadius = new CornerRadius(Math.Clamp(C.Corner, 0, 60)),
                Background = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            };
            if (Directory.Exists(C.Path))
            {
                var exts = new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff" };
                try { _files = Directory.EnumerateFiles(C.Path).Where(f => exts.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f).ToList(); }
                catch { }
            }
            else if (File.Exists(C.Path)) _files.Add(C.Path);

            if (_files.Count == 0)
            {
                var hint = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                var g = Glyph("", 34, Dim);
                g.HorizontalAlignment = HorizontalAlignment.Center;
                hint.Children.Add(g);
                hint.Children.Add(Text("Pick a photo or folder in the widget settings", 12, Dim, null, new FontFamily("Segoe UI")));
                _frame.Child = hint;
            }
            Root = _frame;
            Show(0);
        }

        void Show(int step)
        {
            if (_files.Count == 0) return;
            _index = (_index + step + _files.Count) % _files.Count;
            if (_index < 0) _index = 0;
            try
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.UriSource = new Uri(_files[_index]);
                img.DecodePixelWidth = 900;
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.EndInit();
                img.Freeze();
                var brush = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
                _frame.Background = brush;
                if (M.Animations)
                    _frame.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(600)));
            }
            catch (Exception ex) { Log.Error(ex, "Photo " + _files[_index]); }
            _next = DateTime.Now.AddSeconds(15);
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            if (_files.Count > 1 && now >= _next) Show(1);
        }

        public override void AddMenuItems(ContextMenu menu)
        {
            if (_files.Count > 1)
            {
                menu.Items.Add(Menus.Item("Next photo", "", () => Show(1)));
                menu.Items.Add(Menus.Item("Previous photo", "", () => Show(-1)));
            }
        }
    }

    // ======================= Weather =======================

    sealed class WeatherView : WidgetView
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        TextBlock _temp, _desc, _place, _icon, _extra;
        StackPanel _forecast;
        DateTime _nextFetch;
        bool _busy;

        protected override void Build()
        {
            var stack = new StackPanel { MinWidth = 240 };
            _place = Caption(string.IsNullOrWhiteSpace(C.Text) ? "Weather" : C.Text);
            stack.Children.Add(_place);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            _icon = Text("", 44, AccentBrush, null, Symbols);
            _icon.VerticalAlignment = VerticalAlignment.Center;
            _temp = Text("…", 46, null, FontWeights.Light);
            _temp.Margin = new Thickness(10, 0, 0, 0);
            row.Children.Add(_icon);
            row.Children.Add(_temp);
            stack.Children.Add(row);
            _desc = Text("Loading weather", 14);
            stack.Children.Add(_desc);
            _extra = Text("", 11.5, Dim, null, new FontFamily("Segoe UI"));
            _extra.Margin = new Thickness(0, 2, 0, 8);
            stack.Children.Add(_extra);
            _forecast = new StackPanel { Orientation = Orientation.Horizontal };
            stack.Children.Add(_forecast);
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            if (now >= _nextFetch && !_busy) _ = Fetch();
        }

        public override void AddMenuItems(ContextMenu menu) => menu.Items.Add(Menus.Item("Refresh weather", "", () => { _nextFetch = DateTime.MinValue; }));

        async Task Fetch()
        {
            _busy = true;
            _nextFetch = DateTime.Now.AddMinutes(30);
            try
            {
                string city = string.IsNullOrWhiteSpace(C.Text) ? "London" : C.Text.Trim();
                using var geo = JsonDocument.Parse(await Http.GetStringAsync(
                    "https://geocoding-api.open-meteo.com/v1/search?count=1&name=" + Uri.EscapeDataString(city)));
                if (!geo.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
                {
                    _desc.Text = $"Couldn't find \"{city}\"";
                    _temp.Text = "—";
                    return;
                }
                var place = results[0];
                double lat = place.GetProperty("latitude").GetDouble(), lon = place.GetProperty("longitude").GetDouble();
                _place.Text = place.GetProperty("name").GetString()?.ToUpperInvariant() ?? city.ToUpperInvariant();

                bool metric = !Units.Fahrenheit; // follows the °C / °F setting
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
                    "&daily=weather_code,temperature_2m_max,temperature_2m_min&forecast_days=4&timezone=auto{2}",
                    lat, lon, metric ? "" : "&temperature_unit=fahrenheit&wind_speed_unit=mph");
                using var wx = JsonDocument.Parse(await Http.GetStringAsync(url));
                var cur = wx.RootElement.GetProperty("current");
                int code = cur.GetProperty("weather_code").GetInt32();
                bool day = cur.TryGetProperty("is_day", out var d) && d.GetInt32() == 1;
                _temp.Text = $"{cur.GetProperty("temperature_2m").GetDouble():0}°{(metric ? "C" : "F")}";
                (_desc.Text, _icon.Text) = Describe(code, day);
                _extra.Text = $"Feels {cur.GetProperty("apparent_temperature").GetDouble():0}°  ·  Humidity {cur.GetProperty("relative_humidity_2m").GetDouble():0}%  ·  Wind {cur.GetProperty("wind_speed_10m").GetDouble():0} {(metric ? "km/h" : "mph")}";

                var daily = wx.RootElement.GetProperty("daily");
                var dates = daily.GetProperty("time");
                _forecast.Children.Clear();
                for (int i = 1; i < dates.GetArrayLength(); i++)
                {
                    var col = new StackPanel { Width = 64 };
                    var date = DateTime.Parse(dates[i].GetString(), CultureInfo.InvariantCulture);
                    var name = Caption(date.ToString("ddd"));
                    name.HorizontalAlignment = HorizontalAlignment.Center;
                    col.Children.Add(name);
                    var ic = Text(Describe(daily.GetProperty("weather_code")[i].GetInt32(), true).Glyph, 20, AccentBrush, null, Symbols);
                    ic.HorizontalAlignment = HorizontalAlignment.Center;
                    col.Children.Add(ic);
                    var t = Text($"{daily.GetProperty("temperature_2m_max")[i].GetDouble():0}° / {daily.GetProperty("temperature_2m_min")[i].GetDouble():0}°", 12, Dim, null, new FontFamily("Segoe UI"));
                    t.HorizontalAlignment = HorizontalAlignment.Center;
                    col.Children.Add(t);
                    _forecast.Children.Add(col);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Weather");
                _desc.Text = "Couldn't load the weather";
                _nextFetch = DateTime.Now.AddMinutes(5);
            }
            finally { _busy = false; }
        }

        /// <summary>WMO weather codes to words and a symbol.</summary>
        static (string Text, string Glyph) Describe(int code, bool day) => code switch
        {
            0 => ("Clear", day ? "☀" : "☾"),
            1 or 2 => ("Partly cloudy", day ? "⛅" : "☁"),
            3 => ("Cloudy", "☁"),
            45 or 48 => ("Fog", "≈"),
            >= 51 and <= 57 => ("Drizzle", "☂"),
            >= 61 and <= 67 => ("Rain", "☔"),
            >= 71 and <= 77 => ("Snow", "❄"),
            >= 80 and <= 82 => ("Showers", "☔"),
            85 or 86 => ("Snow showers", "❄"),
            >= 95 => ("Thunderstorm", "⚡"),
            _ => ("—", "☁"),
        };
    }

    // ======================= Custom text =======================

    sealed class CustomView : WidgetView
    {
        TextBlock _text;

        protected override void Build()
        {
            _text = Text("", Math.Clamp(C.FontSize, 8, 200));
            _text.TextWrapping = TextWrapping.Wrap;
            _text.TextAlignment = C.Align switch { "Left" => TextAlignment.Left, "Right" => TextAlignment.Right, _ => TextAlignment.Center };
            if (C.Width > 0) _text.Width = C.Width;
            var stack = new StackPanel();
            if (!string.IsNullOrWhiteSpace(C.Title))
            {
                var cap = Caption(C.Title);
                cap.HorizontalAlignment = C.Align switch { "Left" => HorizontalAlignment.Left, "Right" => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
                cap.Margin = new Thickness(0, 0, 0, 4);
                stack.Children.Add(cap);
            }
            stack.Children.Add(_text);
            Root = stack;
        }

        public override void Tick(SystemStats s, DateTime now) => _text.Text = s.Expand(C.Text);
    }

    // ======================= Status board =======================

    /// <summary>
    /// Shows the health of anything you can check with a script: a server, a website, a backup. The script (from
    /// your scripts folder) prints JSON like
    /// {"title":"My server","status":"ok","summary":"All good","link":"http://...",
    ///  "rows":[{"label":"Web","value":"Running","status":"ok"}],
    ///  "bars":[{"label":"Disk","value":0.42,"text":"42 GB of 100 GB"}],
    ///  "note":"Checked 12:01"}
    /// status is ok, warn or error. Anything that isn't JSON is shown as plain text.
    /// </summary>
    sealed class StatusBoardView : WidgetView
    {
        static readonly Color Ok = Color.FromRgb(0x3D, 0xDC, 0x84), Warn = Color.FromRgb(0xF5, 0xB9, 0x47), Bad = Color.FromRgb(0xFF, 0x5A, 0x5A), Unknown = Color.FromRgb(0x8A, 0x8F, 0x9C);
        readonly StackPanel _stack = new StackPanel { MinWidth = 250 };
        readonly Grid _host = new Grid { Background = Brushes.Transparent };
        string _lastOutput, _link;
        bool _boxed;      // resized to a box: fill it
        double _gapA, _gapB;          // extra space between rows (A: status rows, B: bars and note) when the box is taller than the content
        int _rowCount, _barCount;     // how many items share that space
        int _cols = 1;                // 2 = status rows on the left, bars on the right (wide boxes)
        bool _inline;                 // each bar on one line: label, bar, value (short boxes)
        double _colW, _barW = 250;    // two-column layout: left column width, bar width
        FrameworkElement _headEl, _rowsEl, _barsEl;
        Size _fitted;

        protected override void Build()
        {
            _host.Children.Add(_stack);
            Root = _host;
            Render("");
            // The first real render doesn't know the width yet; redo it once laid out so the bars line up.
            _stack.SizeChanged += (s, e) => { if (!_boxed && Math.Abs(e.NewSize.Width - _width) > 4 && _stack.Children.Count > 3) Render(_lastOutput ?? ""); };
            _host.SizeChanged += (s, e) => { if (_boxed) Fit(); };
            _host.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2 && !string.IsNullOrEmpty(_link)) { OpenLink(); e.Handled = true; } };
        }

        public override void Tick(SystemStats s, DateTime now)
        {
            var output = Scripts.Output(C.Text ?? "");
            if (output == _lastOutput) return;
            _lastOutput = output;
            if (_boxed) Fit(true); else Render(output);
        }

        /// <summary>Resized widget: the whole board grows to fill the box, whatever its shape.</summary>
        public override void FitToBox()
        {
            _boxed = true;
            _host.HorizontalAlignment = HorizontalAlignment.Stretch;
            _host.VerticalAlignment = VerticalAlignment.Stretch;
            _stack.HorizontalAlignment = HorizontalAlignment.Left;
            _stack.VerticalAlignment = VerticalAlignment.Top;
            _stack.MinWidth = 0;
        }

        /// <summary>
        /// Text size follows the box's tighter side; the rest of the width goes to the rows and bars, and the rest
        /// of the height is shared out as space between rows. So any aspect ratio is filled, not letterboxed.
        /// </summary>
        void Fit(bool force = false)
        {
            double w = _host.ActualWidth, h = _host.ActualHeight;
            if (w < 20 || h < 20) return;
            if (!force && Math.Abs(w - _fitted.Width) < 1 && Math.Abs(h - _fitted.Height) < 1) return;
            _fitted = new Size(w, h);

            // Try each layout at its natural size; keep whichever lets the text be biggest
            // (a later one only wins if it's clearly bigger, so the layout doesn't flip-flop).
            var one = Natural(1, false);
            if (one.Size.Width < 1 || one.Size.Height < 1) return;
            var best = one;
            bool bestTwo = false, bestInline = false;
            double bestScale = Math.Min(w / one.Size.Width, h / one.Size.Height);
            foreach (var (cols, inl) in new[] { (1, true), (2, false) })
            {
                var c = Natural(cols, inl);
                if (c.Size.Width < 1 || c.Size.Height < 1 || (cols == 2 && (c.Rows == 0 || c.Bars == 0))) continue;
                double sc = Math.Min(w / c.Size.Width, h / c.Size.Height);
                if (sc > bestScale * 1.08) { best = c; bestScale = sc; bestTwo = cols == 2; bestInline = inl; }
            }
            bool useTwo = bestTwo;
            var n = best;
            _inline = bestInline;

            // A little room to spare, so screen rounding never clips the last line or cuts a label short.
            double scale = Math.Clamp(Math.Min(w / n.Size.Width, h / n.Size.Height) * 0.96, 0.3, 6);
            double innerW = w / scale, innerH = h / scale * 0.98;
            _cols = useTwo ? 2 : 1;
            _width = innerW;
            if (_cols == 1)
            {
                int slots = n.Rows + n.Bars;
                _gapA = _gapB = slots > 0 ? Math.Clamp((innerH - n.Size.Height) / (slots + 1), 0, 40) : 0;
            }
            else
            {
                // Spare width is split between the columns; spare height spreads out each column's items.
                double extraW = Math.Max(0, innerW - n.Size.Width);
                _colW = n.RowsW + extraW / 2;
                _barW = innerW - _colW - ColGap;
                double avail = innerH - n.HeadH - 10;
                _gapA = Math.Clamp((avail - n.RowsH) / Math.Max(1, n.Rows), 0, 40);
                _gapB = Math.Clamp((avail - n.BarsH) / Math.Max(1, n.Bars), 0, 40);
            }
            Render(_lastOutput ?? "");
            _stack.Width = innerW;
            _stack.LayoutTransform = new ScaleTransform(scale, scale);
        }

        const double ColGap = 28;

        /// <summary>Lays the board out one way with no stretching and measures it.</summary>
        (Size Size, double HeadH, double RowsW, double RowsH, double BarsH, int Rows, int Bars) Natural(int cols, bool inline)
        {
            _cols = cols;
            _inline = inline;
            _gapA = _gapB = 0;
            _width = 0;
            _colW = 0;
            _barW = 250;
            _stack.Width = double.NaN;
            _stack.LayoutTransform = Transform.Identity;
            Render(_lastOutput ?? "");
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            _stack.Measure(inf);
            return (_stack.DesiredSize,
                _headEl?.DesiredSize.Height ?? 0,
                _rowsEl?.DesiredSize.Width ?? 0, _rowsEl?.DesiredSize.Height ?? 0,
                _barsEl?.DesiredSize.Height ?? 0,
                _rowCount, _barCount);
        }

        /// <summary>How wide wrapped text (summary, notes, messages) may get.</summary>
        double WrapWidth => _boxed && _width > 60 ? _width - 20 : 300;

        public override void AddMenuItems(ContextMenu menu)
        {
            menu.Items.Add(Menus.Item("Check now", "", () => { Scripts.Refresh(C.Text ?? ""); _lastOutput = null; }));
            if (!string.IsNullOrEmpty(_link)) menu.Items.Add(Menus.Item("Open " + _link, "", OpenLink));
        }

        void OpenLink()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_link) { UseShellExecute = true }); } catch { }
        }

        static Color StatusColor(string s) => (s ?? "").Trim().ToLowerInvariant() switch
        {
            "ok" or "good" or "up" or "green" => Ok,
            "warn" or "warning" or "yellow" => Warn,
            "error" or "bad" or "down" or "red" or "fail" or "failed" => Bad,
            _ => Unknown,
        };

        Ellipse Dot(string status, double size) => new Ellipse
        {
            Width = size, Height = size, Fill = Frozen(StatusColor(status)), VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = StatusColor(status), BlurRadius = size, ShadowDepth = 0, Opacity = 0.7 },
        };

        static string Str(System.Text.Json.JsonElement e, string name) =>
            e.ValueKind == System.Text.Json.JsonValueKind.Object && e.TryGetProperty(name, out var v)
                ? v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : v.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined ? null : v.ToString()
                : null;

        double _width;

        void Render(string output)
        {
            // Bars span the widget: use the width the rows needed last time (or, in a box, the width Fit chose).
            if (!_boxed && _stack.ActualWidth > 0) _width = _stack.ActualWidth;
            _rowCount = _barCount = 0;
            _headEl = _rowsEl = _barsEl = null;
            int cols = _boxed ? _cols : 1;
            _stack.Children.Clear();
            var ui = new FontFamily("Segoe UI");
            System.Text.Json.JsonDocument doc = null;
            try { if (output.TrimStart().StartsWith("{")) doc = System.Text.Json.JsonDocument.Parse(output); } catch { }
            try
            {
                if (doc == null)
                {
                    _link = null;
                    _stack.Children.Add(Caption(string.IsNullOrWhiteSpace(C.Title) ? (C.Text ?? "Status") : C.Title));
                    var msg = string.IsNullOrWhiteSpace(output) || output == "…" ? "Checking…" : output;
                    var t = Text(msg, 13, Dim, null, ui);
                    t.TextWrapping = TextWrapping.Wrap;
                    t.MaxWidth = WrapWidth;
                    t.Margin = new Thickness(0, 6, 0, 0);
                    _stack.Children.Add(t);
                    return;
                }
                var root = doc.RootElement;
                _link = Str(root, "link");

                // Header: status light, title, summary.
                var head = new DockPanel();
                var light = Dot(Str(root, "status"), 12);
                light.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(light, Dock.Left);
                head.Children.Add(light);
                var titles = new StackPanel();
                titles.Children.Add(Text(!string.IsNullOrWhiteSpace(C.Title) ? C.Title : Str(root, "title") ?? "Status", 17, null, FontWeights.SemiBold));
                var summary = Str(root, "summary");
                if (!string.IsNullOrEmpty(summary))
                {
                    var st = Text(summary, 12, Frozen(StatusColor(Str(root, "status")) == Unknown ? ((SolidColorBrush)Dim).Color : StatusColor(Str(root, "status"))), FontWeights.SemiBold, ui);
                    st.TextWrapping = TextWrapping.Wrap;
                    st.MaxWidth = WrapWidth;
                    titles.Children.Add(st);
                }
                head.Children.Add(titles);
                _stack.Children.Add(head);
                _headEl = head;

                var list = new StackPanel();
                var barsPanel = new StackPanel();
                double barWidth = cols == 2 ? Math.Max(120, _barW) : Math.Max(250, _width);

                // Rows: dot, label, value.
                if (root.TryGetProperty("rows", out var rows) && rows.ValueKind == System.Text.Json.JsonValueKind.Array && rows.GetArrayLength() > 0)
                {
                    foreach (var r in rows.EnumerateArray())
                    {
                        var row = new DockPanel { Margin = new Thickness(0, 3 + _gapA / 2, 0, 3 + _gapA / 2) }; _rowCount++;
                        var dot = Dot(Str(r, "status"), 7);
                        dot.Margin = new Thickness(2, 0, 9, 0);
                        DockPanel.SetDock(dot, Dock.Left);
                        row.Children.Add(dot);
                        var value = Text(Str(r, "value") ?? "", 12, Dim, null, ui);
                        value.Margin = new Thickness(14, 0, 0, 0);
                        DockPanel.SetDock(value, Dock.Right);
                        row.Children.Add(value);
                        var label = Text(Str(r, "label") ?? "", 12.5, null, null, ui);
                        label.TextTrimming = TextTrimming.CharacterEllipsis;
                        row.Children.Add(label);
                        list.Children.Add(row);
                    }
                }

                // Bars: label + text on top, bar below.
                if (root.TryGetProperty("bars", out var bars) && bars.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var b in bars.EnumerateArray())
                    {
                        if (_boxed && _inline && cols == 1)
                        {
                            // Compact: label, bar and value on one line.
                            _barCount++;
                            var line = new DockPanel { Margin = new Thickness(0, (_barCount == 1 ? 10 : 6) + _gapB, 0, 0) };
                            var lab = Text(Str(b, "label") ?? "", 12.5, null, FontWeights.SemiBold, ui);
                            lab.Width = 92;
                            DockPanel.SetDock(lab, Dock.Left);
                            line.Children.Add(lab);
                            var val = Text(Str(b, "text") ?? "", 11.5, Dim, null, ui);
                            val.Width = 96;
                            val.TextAlignment = TextAlignment.Right;
                            DockPanel.SetDock(val, Dock.Right);
                            line.Children.Add(val);
                            var ib = Bar(Math.Max(60, barWidth - 188), 6);
                            ib.Track.VerticalAlignment = VerticalAlignment.Center;
                            double.TryParse(Str(b, "value"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ifrac);
                            var ibs = Str(b, "status");
                            if (ibs != null) ib.Fill.Background = Frozen(StatusColor(ibs));
                            else if (ifrac > 0.9) ib.Fill.Background = Frozen(Bad);
                            line.Children.Add(ib.Track);
                            SetBar(ib, ifrac);
                            barsPanel.Children.Add(line);
                            continue;
                        }
                        var item = new StackPanel { Margin = new Thickness(0, (_barCount == 0 && cols == 2 ? 3 : 9) + _gapB, 0, 0) }; _barCount++;
                        var top = new DockPanel();
                        var right = Text(Str(b, "text") ?? "", 11.5, Dim, null, ui);
                        DockPanel.SetDock(right, Dock.Right);
                        top.Children.Add(right);
                        top.Children.Add(Text(Str(b, "label") ?? "", 12.5, null, FontWeights.SemiBold, ui));
                        item.Children.Add(top);
                        var bar = Bar(barWidth, 6);
                        bar.Track.Margin = new Thickness(0, 5, 0, 0);
                        double.TryParse(Str(b, "value"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var frac);
                        var bs = Str(b, "status");
                        if (bs != null) bar.Fill.Background = Frozen(StatusColor(bs));
                        else if (frac > 0.9) bar.Fill.Background = Frozen(Bad);
                        item.Children.Add(bar.Track);
                        SetBar(bar, frac);
                        barsPanel.Children.Add(item);
                    }
                }

                var note = Str(root, "note");
                if (!string.IsNullOrEmpty(note))
                {
                    var n = Text(note, 10.5, Dim, null, ui);
                    n.Margin = new Thickness(0, 10 + _gapB, 0, 0); _barCount++;
                    n.TextWrapping = TextWrapping.Wrap;
                    n.MaxWidth = cols == 2 ? barWidth : WrapWidth;
                    barsPanel.Children.Add(n);
                }

                _rowsEl = list;
                _barsEl = barsPanel;
                if (cols == 2)
                {
                    // Wide box: status rows on the left, bars and note on the right.
                    var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = _colW > 0 ? new GridLength(_colW) : GridLength.Auto });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ColGap) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(barsPanel, 2);
                    grid.Children.Add(list);
                    grid.Children.Add(barsPanel);
                    _stack.Children.Add(grid);
                }
                else
                {
                    if (list.Children.Count > 0) { list.Margin = new Thickness(0, 10 + _gapA, 0, 0); _stack.Children.Add(list); }
                    _stack.Children.Add(barsPanel);
                }
            }
            finally { doc?.Dispose(); }
        }
    }
}
