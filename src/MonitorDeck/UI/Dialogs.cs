using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>Big numbers on each screen so you can tell which monitor is which.</summary>
    public sealed class IdentifyOverlay : PixelWindow
    {
        static readonly List<IdentifyOverlay> Open = new List<IdentifyOverlay>();

        public static void ShowAll()
        {
            foreach (var w in Open.ToArray()) w.Close();
            Open.Clear();
            foreach (var m in Monitors.GetAll())
            {
                var w = new IdentifyOverlay(m);
                double s = Win32.ScaleForMonitor(m.Handle);
                int size = (int)(220 * s);
                w.PlaceAt(RECT.FromXYWH(m.Bounds.Left + (m.Bounds.Width - size) / 2, m.Bounds.Top + (m.Bounds.Height - size) / 2, size, size));
                Open.Add(w);
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                foreach (var w in Open.ToArray()) w.Close();
                Open.Clear();
            };
            timer.Start();
        }

        IdentifyOverlay(MonitorInfo m)
        {
            Title = "Identify";
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            Content = new Border
            {
                CornerRadius = new CornerRadius(24),
                Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x1B, 0x1D, 0x24)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x60, 0xB8, 0xFF)),
                BorderThickness = new Thickness(3),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = m.Number.ToString(), FontSize = 110, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = $"{m.Bounds.Width} × {m.Bounds.Height}{(m.IsPrimary ? "  ·  primary" : "")}", FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC0, 0xD0)), HorizontalAlignment = HorizontalAlignment.Center },
                    },
                },
            };
            CreateHandle(Win32.WS_EX_TRANSPARENT);
        }
    }

    /// <summary>"Keep these display settings?" with an automatic undo countdown.</summary>
    public sealed class KeepSettingsDialog : Window
    {
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly TextBlock _message;
        int _secondsLeft = 15;

        public bool Kept { get; private set; }

        public KeepSettingsDialog()
        {
            Title = "MonitorDeck";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = true;
            Style = (Style)Application.Current.TryFindResource(typeof(Window));

            _message = new TextBlock { Margin = new Thickness(0, 6, 0, 20), Opacity = 0.75 };
            var keep = new Button { Content = "Keep changes", MinWidth = 120, IsDefault = true, Style = (Style)Application.Current.TryFindResource("AccentButton") };
            var revert = new Button { Content = "Revert", MinWidth = 100, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            keep.Click += (s, e) => { Kept = true; Close(); };
            revert.Click += (s, e) => Close();

            Content = new StackPanel
            {
                Margin = new Thickness(28, 24, 28, 24),
                Children =
                {
                    new TextBlock { Text = "Keep these display settings?", FontSize = 18, FontWeight = FontWeights.SemiBold },
                    _message,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { keep, revert } },
                },
            };

            UpdateText();
            _timer.Tick += (s, e) =>
            {
                _secondsLeft--;
                UpdateText();
                if (_secondsLeft <= 0) Close();
            };
            Loaded += (s, e) => _timer.Start();
            Closed += (s, e) => _timer.Stop();
            SourceInitialized += (s, e) => Theme.ApplyDarkTitleBar(this);
        }

        void UpdateText() => _message.Text = $"Reverting to your previous settings in {_secondsLeft} seconds.";
    }
}
