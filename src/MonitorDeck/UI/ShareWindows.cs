using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// An almost invisible window over one monitor. While this PC's mouse drives the other PC it sits under the
    /// parked pointer and hides it. When files are dragged to the edge it briefly becomes a drop target, which
    /// is how we learn which files are being dragged; anything actually dropped on it is refused.
    /// </summary>
    public sealed class ShareCover : PixelWindow
    {
        Action<string[]> _onFiles;

        public ShareCover()
        {
            Title = "MonitorDeck share";
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // 1/255: invisible, but still under the mouse
            Topmost = true;
            AllowDrop = true;
            Content = new Grid();
            CreateHandle(0);
            DragEnter += OnDrag;
            DragOver += OnDrag;
            Drop += (s, e) => { e.Effects = DragDropEffects.None; e.Handled = true; };
        }

        /// <summary>Covers a monitor and hides the pointer over it.</summary>
        public void HidePointer(RECT monitor)
        {
            _onFiles = null;
            Cursor = Cursors.None;
            PlaceAt(monitor);
        }

        /// <summary>Covers a monitor and waits for a file drag to pass over it.</summary>
        public void CatchFiles(RECT monitor, Action<string[]> onFiles)
        {
            _onFiles = onFiles;
            Cursor = Cursors.Arrow;
            PlaceAt(monitor);
        }

        public void Off()
        {
            _onFiles = null;
            if (!IsClosed && IsVisible) Hide();
        }

        void OnDrag(object sender, DragEventArgs e)
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            if (_onFiles == null) return;
            string[] files = null;
            try { if (e.Data.GetDataPresent(DataFormats.FileDrop)) files = e.Data.GetData(DataFormats.FileDrop) as string[]; } catch { }
            if (files == null || files.Length == 0) return;
            var done = _onFiles;
            _onFiles = null;
            done(files);
        }
    }

    /// <summary>A small label that follows the pointer while files from the other PC are being carried over.</summary>
    public sealed class ShareGhost : PixelWindow
    {
        readonly TextBlock _text = new TextBlock { Foreground = Brushes.White, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        readonly DispatcherTimer _follow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        int _w = 300, _h = 40;

        public ShareGhost()
        {
            Title = "MonitorDeck share files";
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            IsHitTestVisible = false;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 12, 0) };
            row.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            row.Children.Add(_text);
            Content = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x22, 0x2A)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = row,
            };
            CreateHandle(Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED); // clicks go straight through
            _follow.Tick += (s, e) => Place();
        }

        public void Start(string text)
        {
            _text.Text = text;
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            _w = (int)Math.Min(520 * dpi, Math.Max(200 * dpi, (text.Length * 7.5 + 70) * dpi));
            _h = (int)(40 * dpi);
            Place();
            _follow.Start();
        }

        void Place()
        {
            Win32.GetCursorPos(out var p);
            PlaceAt(RECT.FromXYWH(p.X + 18, p.Y + 22, _w, _h));
        }

        public void Stop()
        {
            _follow.Stop();
            if (!IsClosed && IsVisible) Hide();
        }
    }
}
