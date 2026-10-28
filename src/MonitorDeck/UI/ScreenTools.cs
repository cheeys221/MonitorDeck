using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>Screenshots, text grab, GIF recording, eyedropper, magnifier and ruler.</summary>
    public static class ScreenTools
    {
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

        /// <summary>Copies part of the screen (pixels), including see-through windows.</summary>
        public static BitmapSource Capture(RECT r)
        {
            // Plain GDI: .NET's CopyFromScreen refuses the "include see-through windows" flag.
            int w = Math.Max(1, r.Width), h = Math.Max(1, r.Height);
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, w, h);
            var old = SelectObject(mem, bmp);
            try
            {
                BitBlt(mem, 0, 0, w, h, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT);
                SelectObject(mem, old);
                var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                DeleteObject(bmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        public enum Mode { Screenshot, TextGrab, Gif }

        /// <summary>Lets you drag out an area on any monitor, then runs the tool on it.</summary>
        public static void Start(Engine e, Mode mode)
        {
            var overlays = new List<RegionOverlay>();
            void CloseAll() { foreach (var o in overlays) o.Close(); }
            foreach (var m in Monitors.GetAll())
            {
                var o = new RegionOverlay(m, mode == Mode.Gif ? null : Capture(m.Bounds), mode);
                o.Done += rect =>
                {
                    CloseAll();
                    if (rect is not RECT r || r.Width < 4 || r.Height < 4) return;
                    switch (mode)
                    {
                        case Mode.Screenshot: new ScreenshotEditor(e, o.Frozen != null ? Crop(o.Frozen, m.Bounds, r) : Capture(r)).Show(); break;
                        case Mode.TextGrab: _ = GrabText(o.Frozen != null ? Crop(o.Frozen, m.Bounds, r) : Capture(r)); break;
                        case Mode.Gif: new GifRecorder(e, r).Start(); break;
                    }
                };
                o.Cancelled += CloseAll;
                overlays.Add(o);
            }
            foreach (var o in overlays) o.PlaceAt(o.Monitor.Bounds);
            overlays.FirstOrDefault(o => o.Monitor.Handle == Monitors.FromCursor().Handle)?.Activate();
        }

        static BitmapSource Crop(BitmapSource full, RECT monitor, RECT r)
        {
            var c = new CroppedBitmap(full, new Int32Rect(r.Left - monitor.Left, r.Top - monitor.Top, Math.Min(r.Width, full.PixelWidth), Math.Min(r.Height, full.PixelHeight)));
            c.Freeze();
            return c;
        }

        // ---------------- text grab (Windows' built-in text recognition) ----------------

        public static async Task GrabText(BitmapSource image)
        {
            try
            {
                var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
                if (engine == null) { Toast.Show("", "Text recognition isn't available for your language"); return; }
                // OCR works better on bigger text: enlarge small captures.
                BitmapSource src = image;
                if (image.PixelHeight < 600) { var t = new TransformedBitmap(image, new ScaleTransform(2, 2)); t.Freeze(); src = t; }
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(src));
                using var ms = new MemoryStream();
                png.Save(ms);
                using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await ras.WriteAsync(ms.ToArray().AsBuffer());
                ras.Seek(0);
                var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
                using var bmp = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
                var result = await engine.RecognizeAsync(bmp);
                var text = string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
                if (string.IsNullOrWhiteSpace(text)) { Toast.Show("", "No text found there"); return; }
                Clipboard.SetText(text);
                Toast.Show("", $"Copied {result.Lines.Count} line{(result.Lines.Count == 1 ? "" : "s")} of text");
            }
            catch (Exception ex) { Log.Error(ex, "Text grab"); Toast.Show("", "Couldn't read text from that area"); }
        }

        static Windows.Storage.Streams.IBuffer AsBuffer(this byte[] data)
        {
            var writer = new Windows.Storage.Streams.DataWriter();
            writer.WriteBytes(data);
            return writer.DetachBuffer();
        }

        public static string SaveFolder(Engine e)
        {
            var dir = e.Settings.Pro.Tools.CaptureFolder;
            if (string.IsNullOrWhiteSpace(dir)) dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MonitorDeck");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Full-screen layer on one monitor where you drag out an area. Esc or right-click cancels.</summary>
    sealed class RegionOverlay : PixelWindow
    {
        public event Action<RECT?> Done;
        public event Action Cancelled;
        public MonitorInfo Monitor { get; }
        public BitmapSource Frozen { get; }
        readonly Canvas _canvas = new Canvas();
        readonly Rectangle _sel = new Rectangle { Stroke = new SolidColorBrush(Color.FromRgb(0x4C, 0x9E, 0xFF)), StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(0x22, 0x4C, 0x9E, 0xFF)), Visibility = Visibility.Collapsed };
        readonly TextBlock _size = new TextBlock { Foreground = Brushes.White, FontSize = 12, Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), Padding = new Thickness(6, 2, 6, 2), Visibility = Visibility.Collapsed };
        Point? _start;

        public RegionOverlay(MonitorInfo m, BitmapSource frozen, ScreenTools.Mode mode)
        {
            Monitor = m;
            Frozen = frozen;
            AllowsTransparency = true;
            Topmost = true;
            Cursor = Cursors.Cross;
            Background = new SolidColorBrush(Color.FromArgb(frozen == null ? (byte)0x50 : (byte)0, 0, 0, 0));
            var grid = new Grid();
            if (frozen != null) grid.Children.Add(new Image { Source = frozen, Stretch = Stretch.Fill });
            grid.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(frozen == null ? (byte)0 : (byte)0x55, 0, 0, 0)) });
            string hint = mode == ScreenTools.Mode.TextGrab ? "Drag over the text you want to copy" : mode == ScreenTools.Mode.Gif ? "Drag out the area to record" : "Drag out an area to capture";
            grid.Children.Add(new Border
            {
                Child = new TextBlock { Text = hint + "  ·  Esc to cancel", Foreground = Brushes.White, FontSize = 14 },
                Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x16, 0x18, 0x1F)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 8, 14, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 24, 0, 0),
                IsHitTestVisible = false,
            });
            _canvas.Children.Add(_sel);
            _canvas.Children.Add(_size);
            grid.Children.Add(_canvas);
            Content = grid;
            CreateHandle(0);
            MouseLeftButtonDown += (s, e) => { _start = e.GetPosition(_canvas); CaptureMouse(); };
            MouseMove += (s, e) => { if (_start != null) Draw(e.GetPosition(_canvas)); };
            MouseLeftButtonUp += (s, e) =>
            {
                if (_start is not Point a) return;
                ReleaseMouseCapture();
                var b = e.GetPosition(_canvas);
                _start = null;
                double k = (double)Monitor.Bounds.Width / Math.Max(1, ActualWidth);
                int x1 = (int)Math.Round(Math.Min(a.X, b.X) * k), y1 = (int)Math.Round(Math.Min(a.Y, b.Y) * k);
                int x2 = (int)Math.Round(Math.Max(a.X, b.X) * k), y2 = (int)Math.Round(Math.Max(a.Y, b.Y) * k);
                Done?.Invoke(new RECT(Monitor.Bounds.Left + x1, Monitor.Bounds.Top + y1, Monitor.Bounds.Left + x2, Monitor.Bounds.Top + y2));
            };
            MouseRightButtonUp += (s, e) => Cancelled?.Invoke();
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Cancelled?.Invoke(); };
            ShowActivated = true;
        }

        void Draw(Point b)
        {
            var a = _start.Value;
            _sel.Visibility = _size.Visibility = Visibility.Visible;
            Canvas.SetLeft(_sel, Math.Min(a.X, b.X)); Canvas.SetTop(_sel, Math.Min(a.Y, b.Y));
            _sel.Width = Math.Abs(a.X - b.X); _sel.Height = Math.Abs(a.Y - b.Y);
            double k = (double)Monitor.Bounds.Width / Math.Max(1, ActualWidth);
            _size.Text = $"{Math.Round(_sel.Width * k)} × {Math.Round(_sel.Height * k)}";
            Canvas.SetLeft(_size, Math.Min(a.X, b.X)); Canvas.SetTop(_size, Math.Max(0, Math.Min(a.Y, b.Y) - 24));
        }
    }

    /// <summary>Marks up a screenshot: pen, arrow, box, highlight, blur and text; then copy or save.</summary>
    sealed class ScreenshotEditor : Window
    {
        enum Tool { Pen, Arrow, Box, Highlight, Blur, Text }
        readonly Engine _e;
        readonly BitmapSource _image;
        readonly Canvas _canvas = new Canvas { ClipToBounds = true };
        readonly Stack<UIElement> _undo = new Stack<UIElement>();
        Tool _tool = Tool.Arrow;
        Color _color = Color.FromRgb(0xFF, 0x4D, 0x4D);
        Point _down;
        UIElement _drawing;
        Polyline _pen;

        public ScreenshotEditor(Engine e, BitmapSource image)
        {
            _e = e;
            _image = image;
            Title = "MonitorDeck screenshot";
            Style = (Style)Application.Current.FindResource(typeof(Window));
            Width = Math.Min(1200, image.PixelWidth + 60);
            Height = Math.Min(860, image.PixelHeight + 140);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            SourceInitialized += (s, ev) => { if (!AppTheme.IsLight) Theme.ApplyDarkTitleBar(this); };

            var dock = new DockPanel();
            var bar = new WrapPanel { Margin = new Thickness(12, 10, 12, 10) };
            void ToolButton(Tool t, string glyph, string tip)
            {
                var b = new Button { Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15 }, ToolTip = tip, Margin = new Thickness(0, 0, 6, 0), MinWidth = 40 };
                b.Click += (s, ev) => { _tool = t; foreach (var x in bar.Children.OfType<Button>()) x.Opacity = 0.75; b.Opacity = 1; };
                if (t == _tool) b.Opacity = 1; else b.Opacity = 0.75;
                bar.Children.Add(b);
            }
            ToolButton(Tool.Arrow, "", "Arrow");
            ToolButton(Tool.Box, "", "Box");
            ToolButton(Tool.Pen, "", "Pen");
            ToolButton(Tool.Highlight, "", "Highlighter");
            ToolButton(Tool.Blur, "", "Blur (hide private info)");
            ToolButton(Tool.Text, "", "Text");
            bar.Children.Add(new Border { Width = 14 });
            foreach (var hex in new[] { "#FF4D4D", "#FFB547", "#F5D547", "#3DDC84", "#4C9EFF", "#9B6BFF", "#FFFFFF", "#111111" })
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                var sw = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(c), Margin = new Thickness(0, 5, 6, 0), Cursor = Cursors.Hand, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
                sw.MouseLeftButtonUp += (s, ev) => _color = c;
                bar.Children.Add(sw);
            }
            bar.Children.Add(new Border { Width = 14 });
            var undo = new Button { Content = "Undo", Margin = new Thickness(0, 0, 6, 0) };
            undo.Click += (s, ev) => { if (_undo.Count > 0) _canvas.Children.Remove(_undo.Pop()); };
            var copy = new Button { Content = "Copy", Margin = new Thickness(0, 0, 6, 0), Style = (Style)Application.Current.FindResource("AccentButton") };
            copy.Click += (s, ev) => { Clipboard.SetImage(Render()); Toast.Show("", "Screenshot copied"); };
            var save = new Button { Content = "Save", Margin = new Thickness(0, 0, 6, 0) };
            save.Click += (s, ev) => SaveImage();
            bar.Children.Add(undo); bar.Children.Add(copy); bar.Children.Add(save);
            DockPanel.SetDock(bar, Dock.Top);
            dock.Children.Add(bar);

            _canvas.Width = image.PixelWidth;
            _canvas.Height = image.PixelHeight;
            _canvas.Background = new ImageBrush(image);
            _canvas.Cursor = Cursors.Cross;
            var view = new Viewbox { Child = _canvas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(12, 0, 12, 12) };
            dock.Children.Add(view);
            Content = dock;

            _canvas.MouseLeftButtonDown += Down;
            _canvas.MouseMove += Move;
            _canvas.MouseLeftButtonUp += (s, ev) => { _drawing = null; _pen = null; _canvas.ReleaseMouseCapture(); };
            KeyDown += (s, ev) =>
            {
                if (ev.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && _undo.Count > 0) _canvas.Children.Remove(_undo.Pop());
                if (ev.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && !(Keyboard.FocusedElement is TextBox)) { Clipboard.SetImage(Render()); Toast.Show("", "Screenshot copied"); }
                if (ev.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) SaveImage();
            };
            // Copy straight away, so a quick capture is already on the clipboard.
            Loaded += (s, ev) => { try { Clipboard.SetImage(image); } catch { } };
        }

        void Add(UIElement el) { _canvas.Children.Add(el); _undo.Push(el); }

        void Down(object sender, MouseButtonEventArgs ev)
        {
            _down = ev.GetPosition(_canvas);
            var brush = new SolidColorBrush(_color);
            switch (_tool)
            {
                case Tool.Pen:
                case Tool.Highlight:
                    _pen = new Polyline { Stroke = _tool == Tool.Highlight ? new SolidColorBrush(Color.FromArgb(0x70, _color.R, _color.G, _color.B)) : brush, StrokeThickness = _tool == Tool.Highlight ? 18 : 4, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    _pen.Points.Add(_down);
                    Add(_pen);
                    break;
                case Tool.Arrow:
                    _drawing = new System.Windows.Shapes.Path { Stroke = brush, Fill = brush, StrokeThickness = 4, StrokeLineJoin = PenLineJoin.Round, StrokeEndLineCap = PenLineCap.Round };
                    Add(_drawing);
                    break;
                case Tool.Box:
                    _drawing = new Rectangle { Stroke = brush, StrokeThickness = 4, RadiusX = 4, RadiusY = 4 };
                    Canvas.SetLeft(_drawing, _down.X); Canvas.SetTop(_drawing, _down.Y);
                    Add(_drawing);
                    break;
                case Tool.Blur:
                    _drawing = new Rectangle { Stroke = Brushes.White, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } };
                    Canvas.SetLeft(_drawing, _down.X); Canvas.SetTop(_drawing, _down.Y);
                    _canvas.Children.Add(_drawing);
                    break;
                case Tool.Text:
                    var box = new TextBox { Foreground = brush, Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 24, FontWeight = FontWeights.SemiBold, MinWidth = 60, AcceptsReturn = true };
                    Canvas.SetLeft(box, _down.X); Canvas.SetTop(box, _down.Y);
                    Add(box);
                    Dispatcher.BeginInvoke(new Action(() => box.Focus()), DispatcherPriority.Input);
                    return;
            }
            _canvas.CaptureMouse();
        }

        void Move(object sender, MouseEventArgs ev)
        {
            if (ev.LeftButton != MouseButtonState.Pressed) return;
            var p = ev.GetPosition(_canvas);
            if (_pen != null) { _pen.Points.Add(p); return; }
            if (_drawing is Rectangle r)
            {
                Canvas.SetLeft(r, Math.Min(_down.X, p.X)); Canvas.SetTop(r, Math.Min(_down.Y, p.Y));
                r.Width = Math.Abs(p.X - _down.X); r.Height = Math.Abs(p.Y - _down.Y);
                if (_tool == Tool.Blur && ev.LeftButton == MouseButtonState.Pressed) return;
            }
            if (_drawing is System.Windows.Shapes.Path path)
            {
                // Line plus an arrowhead pointing at the end.
                double ang = Math.Atan2(p.Y - _down.Y, p.X - _down.X), len = 18;
                var h1 = new Point(p.X - len * Math.Cos(ang - 0.45), p.Y - len * Math.Sin(ang - 0.45));
                var h2 = new Point(p.X - len * Math.Cos(ang + 0.45), p.Y - len * Math.Sin(ang + 0.45));
                path.Data = Geometry.Parse(FormattableString.Invariant($"M{_down.X},{_down.Y} L{p.X},{p.Y} M{p.X},{p.Y} L{h1.X},{h1.Y} L{h2.X},{h2.Y} Z"));
            }
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            // Finish a blur: replace the dashed outline with a pixelated copy of that part of the picture.
            if (_tool == Tool.Blur && _drawing is Rectangle r && r.Width > 3 && r.Height > 3)
            {
                _canvas.Children.Remove(r);
                int x = (int)Canvas.GetLeft(r), y = (int)Canvas.GetTop(r), w = (int)r.Width, h = (int)r.Height;
                x = Math.Clamp(x, 0, _image.PixelWidth - 1); y = Math.Clamp(y, 0, _image.PixelHeight - 1);
                w = Math.Min(w, _image.PixelWidth - x); h = Math.Min(h, _image.PixelHeight - y);
                if (w > 2 && h > 2)
                {
                    var crop = new CroppedBitmap(_image, new Int32Rect(x, y, w, h));
                    var small = new TransformedBitmap(crop, new ScaleTransform(Math.Max(0.02, 8.0 / w), Math.Max(0.02, 8.0 / h)));
                    var img = new Image { Source = small, Width = w, Height = h, Stretch = Stretch.Fill };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                    Canvas.SetLeft(img, x); Canvas.SetTop(img, y);
                    Add(img);
                }
                _drawing = null;
            }
            base.OnPreviewMouseLeftButtonUp(e);
        }

        BitmapSource Render()
        {
            Keyboard.ClearFocus();
            _canvas.Measure(new Size(_canvas.Width, _canvas.Height));
            _canvas.Arrange(new Rect(0, 0, _canvas.Width, _canvas.Height));
            var rtb = new RenderTargetBitmap(_image.PixelWidth, _image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(_canvas);
            rtb.Freeze();
            return rtb;
        }

        void SaveImage()
        {
            var file = System.IO.Path.Combine(ScreenTools.SaveFolder(_e), $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png");
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(Render()));
            using (var fs = File.Create(file)) enc.Save(fs);
            Shell.ShowInFolder(file);
        }
    }

    /// <summary>Records an area of the screen to an animated GIF (up to 60 seconds).</summary>
    sealed class GifRecorder : GlassPanel
    {
        readonly Engine _e;
        readonly RECT _area;
        readonly DispatcherTimer _clock = new DispatcherTimer();
        readonly System.Diagnostics.Stopwatch _elapsed = new System.Diagnostics.Stopwatch();
        readonly List<Task<byte[]>> _frames = new List<Task<byte[]>>();
        readonly TextBlock _time = Label("00:00", 14, null, FontWeights.SemiBold);
        int _delayCs;
        bool _stopping;

        public GifRecorder(Engine e, RECT area)
        {
            _e = e;
            _area = area;
            CloseOnDeactivate = false;
            Title = "MonitorDeck recorder";
            int fps = Math.Clamp(e.Settings.Pro.Tools.GifFps, 5, 30);
            _delayCs = (int)Math.Round(100.0 / fps);
            _clock.Interval = TimeSpan.FromMilliseconds(1000.0 / fps);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 8, 10, 8) };
            row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = Brushes.Red, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(_time);
            var stop = new Button { Content = "Stop", Margin = new Thickness(14, 0, 0, 0), Style = (Style)Application.Current.FindResource("AccentButton") };
            stop.Click += (s, ev) => Stop();
            row.Children.Add(stop);
            Content = row;
            _clock.Tick += (s, ev) => Frame();
        }

        public void Start()
        {
            // The little Stop bar sits just outside the recorded area, so it doesn't end up in the GIF.
            ShowAtPixels((w, h) => (_area.Left, _area.Top - h - 8 >= 0 ? _area.Top - h - 8 : _area.Bottom + 8), activate: false);
            _elapsed.Start();
            _clock.Start();
        }

        void Frame()
        {
            if (_elapsed.Elapsed.TotalSeconds >= 60) { Stop(); return; }
            _time.Text = _elapsed.Elapsed.ToString(@"mm\:ss");
            var shot = ScreenTools.Capture(_area);
            // Encode on a background thread so recording stays smooth.
            _frames.Add(Task.Run(() =>
            {
                var enc = new GifBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(shot));
                using var ms = new MemoryStream();
                enc.Save(ms);
                return ms.ToArray();
            }));
        }

        async void Stop()
        {
            if (_stopping) return;
            _stopping = true;
            _clock.Stop();
            _time.Text = "Saving…";
            try
            {
                var frames = await Task.WhenAll(_frames);
                var file = System.IO.Path.Combine(ScreenTools.SaveFolder(_e), $"Recording {DateTime.Now:yyyy-MM-dd HHmmss}.gif");
                await Task.Run(() => File.WriteAllBytes(file, GifWriter.Combine(frames, _area.Width, _area.Height, _delayCs)));
                Shell.ShowInFolder(file);
                Toast.Show("", "Recording saved");
            }
            catch (Exception ex) { Log.Error(ex, "GIF"); Toast.Show("", "Couldn't save the recording"); }
            Close();
        }
    }

    /// <summary>Joins single-picture GIFs into one looping animated GIF.</summary>
    static class GifWriter
    {
        public static byte[] Combine(IReadOnlyList<byte[]> frames, int width, int height, int delayCs)
        {
            using var o = new MemoryStream();
            void W(params byte[] b) => o.Write(b, 0, b.Length);
            void U16(int v) => W((byte)(v & 0xFF), (byte)(v >> 8));
            W((byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a');
            U16(width); U16(height);
            W(0x70, 0, 0); // no global palette: each frame brings its own
            // Loop forever (NETSCAPE2.0 application extension).
            W(0x21, 0xFF, 0x0B); W(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0")); W(0x03, 0x01, 0x00, 0x00, 0x00);
            foreach (var f in frames)
            {
                int p = 6;
                int packed = f[p + 4];
                p += 7;
                byte[] global = null;
                if ((packed & 0x80) != 0) { int size = 3 * (1 << ((packed & 7) + 1)); global = f.Skip(p).Take(size).ToArray(); p += size; }
                while (p < f.Length)
                {
                    byte b = f[p];
                    if (b == 0x21) { p += 2; while (p < f.Length && f[p] != 0) p += f[p] + 1; p++; continue; } // skip the frame's own extensions
                    if (b != 0x2C) break;
                    // Frame timing.
                    W(0x21, 0xF9, 0x04, 0x04 /* keep previous */, (byte)(delayCs & 0xFF), (byte)(delayCs >> 8), 0x00, 0x00);
                    var desc = f.Skip(p).Take(10).ToArray();
                    p += 10;
                    if (global != null && (desc[9] & 0x80) == 0)
                    {
                        // Move the frame's palette next to the frame.
                        desc[9] = (byte)(0x80 | (packed & 7));
                        o.Write(desc, 0, 10);
                        o.Write(global, 0, global.Length);
                    }
                    else
                    {
                        o.Write(desc, 0, 10);
                        if ((desc[9] & 0x80) != 0) { int size = 3 * (1 << ((desc[9] & 7) + 1)); o.Write(f, p, size); p += size; }
                    }
                    int start = p;
                    p++; // LZW code size
                    while (p < f.Length && f[p] != 0) p += f[p] + 1;
                    p++;
                    o.Write(f, start, p - start);
                    break;
                }
            }
            W(0x3B);
            return o.ToArray();
        }
    }

    /// <summary>
    /// A zoom bubble that follows the mouse. Eyedropper: click copies the color under the cursor.
    /// Magnifier: a bigger zoom; click or Esc closes. Both close with Esc.
    /// </summary>
    sealed class ZoomLens : GlassPanel
    {
        readonly bool _picker;
        readonly Image _zoom = new Image { Stretch = Stretch.Fill };
        readonly TextBlock _info = Label("", 13, null, FontWeights.SemiBold);
        readonly Border _swatch = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        readonly int _span, _sizePx;
        bool _wasDown = true;
        Color _color;
        Action<string> _picked;
        ClickShield _shield;

        public static void Open(bool picker) => new ZoomLens(picker).Begin();

        /// <summary>
        /// Lets you pick a color anywhere on any screen and hands it back (#RRGGBB), or null if you pressed Esc.
        /// A see-through shield catches the click so it doesn't press anything in the app underneath.
        /// </summary>
        public static void Pick(Action<string> picked)
        {
            var lens = new ZoomLens(true) { _picked = picked, _shield = new ClickShield() };
            lens._shield.MouseLeftButtonDown += (s, e) => { e.Handled = true; if (lens._timer.IsEnabled) { lens._wasDown = true; lens.SafeUpdate(); lens.Finish(true); } };
            lens._shield.MouseRightButtonDown += (s, e) => { e.Handled = true; if (lens._timer.IsEnabled) lens.Finish(false); };
            lens._shield.Cover();
            lens.Begin();
        }

        /// <summary>A nearly invisible window over every monitor that swallows the pick click. It's left out of screen captures so it never tints the colors.</summary>
        sealed class ClickShield : PixelWindow
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
            const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

            public ClickShield()
            {
                AllowsTransparency = true;
                Topmost = true;
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
                Cursor = Cursors.Cross;
                CreateHandle(0);
                SetWindowDisplayAffinity(Hwnd, WDA_EXCLUDEFROMCAPTURE);
            }

            public void Cover() => PlaceAt(Win32.VirtualScreen());

            /// <summary>Closes once the mouse button is released, so the release doesn't land on another app either.</summary>
            public void CloseAfterRelease()
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                var until = DateTime.Now.AddSeconds(3);
                t.Tick += (s, e) =>
                {
                    if ((Win32.GetAsyncKeyState(0x01) & 0x8000) != 0 && DateTime.Now < until) return;
                    t.Stop();
                    Close();
                };
                t.Start();
            }
        }

        ZoomLens(bool picker)
        {
            _picker = picker;
            CloseOnDeactivate = false;
            Title = picker ? "MonitorDeck eyedropper" : "MonitorDeck magnifier";
            _span = picker ? 15 : 60;
            _sizePx = picker ? 165 : 300;
            RenderOptions.SetBitmapScalingMode(_zoom, BitmapScalingMode.NearestNeighbor);
            var grid = new Grid { Width = _sizePx, Height = _sizePx };
            grid.Children.Add(_zoom);
            if (picker)
            {
                double cell = (double)_sizePx / _span;
                grid.Children.Add(new Rectangle { Width = cell + 2, Height = cell + 2, Stroke = Brushes.White, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            }
            var stack = new StackPanel { Margin = new Thickness(10) };
            stack.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = grid });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            if (picker) row.Children.Add(_swatch);
            row.Children.Add(_info);
            stack.Children.Add(row);
            Content = stack;
            _timer.Tick += (s, e) => SafeUpdate();
        }

        void Begin()
        {
            ShowAtPixels((w, h) => (0, 0), activate: false);
            Win32.SetExStyle(Hwnd, Win32.GetExStyle(Hwnd) | Win32.WS_EX_NOACTIVATE | 0x20 /* click-through */);
            _timer.Start();
            SafeUpdate();
        }

        /// <summary>A failed frame (e.g. the screen is locked for a moment) just waits for the next one.</summary>
        void SafeUpdate()
        {
            try { Update(); } catch { }
        }

        void Update()
        {
            Win32.GetCursorPos(out var p);
            if ((Win32.GetAsyncKeyState(0x1B) & 0x8000) != 0) { Finish(false); return; }
            bool down = (Win32.GetAsyncKeyState(0x01) & 0x8000) != 0;
            if (down && !_wasDown) { Finish(true); return; }
            _wasDown = down;

            int half = _span / 2;
            var shot = ScreenTools.Capture(new RECT(p.X - half, p.Y - half, p.X - half + _span, p.Y - half + _span));
            _zoom.Source = shot;
            var px = new byte[4];
            new CroppedBitmap(shot, new Int32Rect(half, half, 1, 1)).CopyPixels(px, 4, 0);
            _color = Color.FromRgb(px[2], px[1], px[0]);
            _swatch.Background = new SolidColorBrush(_color);
            _info.Text = !_picker ? "Magnifier  ·  click or Esc to close"
                : $"#{_color.R:X2}{_color.G:X2}{_color.B:X2}   ·   " + (_picked != null ? "click to pick, Esc to cancel" : "click to copy");

            // Sit beside the cursor, flipping sides near screen edges.
            var mon = Monitors.FromPoint(p.X, p.Y).Bounds;
            Win32.GetWindowRect(Hwnd, out var r);
            int x = p.X + 24, y = p.Y + 24;
            if (x + r.Width > mon.Right) x = p.X - r.Width - 24;
            if (y + r.Height > mon.Bottom) y = p.Y - r.Height - 24;
            Win32.SetWindowPos(Hwnd, Win32.HWND_TOPMOST, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        }

        void Finish(bool clicked)
        {
            _timer.Stop();
            _shield?.CloseAfterRelease();
            if (_picked != null)
            {
                Close();
                _picked(clicked ? $"#{_color.R:X2}{_color.G:X2}{_color.B:X2}" : null);
                return;
            }
            if (clicked && _picker)
            {
                var hex = $"#{_color.R:X2}{_color.G:X2}{_color.B:X2}";
                try { Clipboard.SetText(hex); } catch { }
                Toast.Show("", "Copied " + hex);
            }
            Close();
        }
    }

    /// <summary>Measure anything on screen: drag from one point to another. Esc or right-click closes.</summary>
    sealed class ScreenRuler : PixelWindow
    {
        readonly Canvas _c = new Canvas();
        readonly Line _line = new Line { Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x3B)), StrokeThickness = 2 };
        readonly Rectangle _box = new Rectangle { Stroke = new SolidColorBrush(Color.FromArgb(0xA0, 0x4C, 0x9E, 0xFF)), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } };
        readonly TextBlock _label = new TextBlock { Foreground = Brushes.White, FontSize = 13, Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x16, 0x18, 0x1F)), Padding = new Thickness(8, 4, 8, 4) };
        readonly MonitorInfo _m;
        Point? _a;

        public static void Open()
        {
            var m = Monitors.FromCursor();
            var r = new ScreenRuler(m);
            r.PlaceAt(m.Bounds);
            r.Activate();
        }

        ScreenRuler(MonitorInfo m)
        {
            _m = m;
            AllowsTransparency = true;
            Topmost = true;
            Cursor = Cursors.Cross;
            Background = new SolidColorBrush(Color.FromArgb(0x18, 0, 0, 0));
            _c.Children.Add(_box);
            _c.Children.Add(_line);
            _c.Children.Add(_label);
            _label.Text = "Drag to measure  ·  Esc to close";
            Canvas.SetLeft(_label, 20); Canvas.SetTop(_label, 20);
            Content = _c;
            CreateHandle(0);
            ShowActivated = true;
            MouseLeftButtonDown += (s, e) => { _a = e.GetPosition(_c); CaptureMouse(); };
            MouseMove += (s, e) => { if (_a != null) Draw(e.GetPosition(_c)); };
            MouseLeftButtonUp += (s, e) => { ReleaseMouseCapture(); _a = null; };
            MouseRightButtonUp += (s, e) => Close();
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
        }

        void Draw(Point b)
        {
            var a = _a.Value;
            double k = (double)_m.Bounds.Width / Math.Max(1, ActualWidth);
            _line.X1 = a.X; _line.Y1 = a.Y; _line.X2 = b.X; _line.Y2 = b.Y;
            Canvas.SetLeft(_box, Math.Min(a.X, b.X)); Canvas.SetTop(_box, Math.Min(a.Y, b.Y));
            _box.Width = Math.Abs(b.X - a.X); _box.Height = Math.Abs(b.Y - a.Y);
            double dx = Math.Abs(b.X - a.X) * k, dy = Math.Abs(b.Y - a.Y) * k;
            _label.Text = $"{Math.Round(Math.Sqrt(dx * dx + dy * dy))} px   ·   {Math.Round(dx)} × {Math.Round(dy)}";
            Canvas.SetLeft(_label, b.X + 14); Canvas.SetTop(_label, b.Y + 14);
        }
    }
}
