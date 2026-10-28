using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>A short message that pops up near the bottom of the screen (mic muted, scene applied, ...).</summary>
    public sealed class Toast : GlassPanel
    {
        static Toast _current;

        public static void Show(string glyph, string text, double seconds = 1.6)
        {
            _current?.Close();
            var t = new Toast(glyph, text) { CloseOnDeactivate = false };
            _current = t;
            var m = Monitors.FromCursor();
            t.ShowAtPixels((w, h) => (m.WorkArea.Left + (m.WorkArea.Width - w) / 2, m.WorkArea.Bottom - h - 90), activate: false);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (s, e) => { timer.Stop(); t.CloseAnimated(); };
            timer.Start();
        }

        Toast(string glyph, string text)
        {
            Title = "MonitorDeck message";
            ShowActivated = false;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 14, 24, 14) };
            if (!string.IsNullOrEmpty(glyph)) { var g = Glyph(glyph, 20, AppTheme.Accent); g.Margin = new Thickness(0, 0, 14, 0); row.Children.Add(g); }
            row.Children.Add(Label(text, 15, null, FontWeights.SemiBold));
            Content = row;
            SourceInitialized += (s, e) => Win32.SetExStyle(Hwnd, Win32.GetExStyle(Hwnd) | Win32.WS_EX_NOACTIVATE | 0x20 /* click-through */);
        }
    }

    /// <summary>Sound output, master and per-app volume, and the microphone.</summary>
    public sealed class AudioFlyout : GlassPanel
    {
        readonly StackPanel _devices = new StackPanel(), _apps = new StackPanel(), _mic = new StackPanel();
        readonly Slider _master = new Slider { Minimum = 0, Maximum = 100, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };

        public AudioFlyout()
        {
            Title = "MonitorDeck sound";
            var root = new StackPanel { Width = 340, Margin = new Thickness(18, 14, 18, 16) };
            root.Children.Add(Label("Sound", 15, null, FontWeights.SemiBold));
            root.Children.Add(Caption("Output"));
            root.Children.Add(_devices);
            var masterRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var g = Glyph("", 16); g.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(g, Dock.Left); masterRow.Children.Add(g);
            masterRow.Children.Add(_master);
            root.Children.Add(masterRow);
            root.Children.Add(Caption("Apps"));
            root.Children.Add(new ScrollViewer { Content = _apps, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            root.Children.Add(Caption("Microphone"));
            root.Children.Add(_mic);
            Content = root;

            _master.Value = Math.Round(AudioCenter.MasterVolume * 100);
            _master.ValueChanged += (s, e) => AudioCenter.MasterVolume = (float)(_master.Value / 100);
            Fill();
        }

        static TextBlock Caption(string text)
        {
            var t = Label(text.ToUpperInvariant(), 11, AppTheme.Dim, FontWeights.SemiBold);
            t.Margin = new Thickness(0, 14, 0, 4);
            return t;
        }

        void Fill()
        {
            _devices.Children.Clear();
            foreach (var d in AudioCenter.Outputs())
            {
                var dev = d;
                var row = StartMenu.Row(null, d.Name, d.IsDefault ? "" : "");
                var tile = Tile(row, () => { AudioCenter.SetDefault(dev.Id); Fill(); }, new Thickness(8, 6, 8, 6));
                if (d.IsDefault) tile.Background = AppTheme.Hover;
                _devices.Children.Add(tile);
            }
            if (_devices.Children.Count == 0) _devices.Children.Add(Label("No sound outputs found", 12, AppTheme.Dim));

            _apps.Children.Clear();
            foreach (var a in AudioCenter.Sessions())
            {
                var app = a;
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var icon = string.IsNullOrEmpty(a.ExePath) ? null : Shell.Icon(a.ExePath, 32);
                FrameworkElement lead = icon != null ? new Image { Source = icon, Width = 20, Height = 20 } : (FrameworkElement)Glyph("", 14);
                lead.Margin = new Thickness(0, 0, 10, 0);
                lead.ToolTip = a.Name;
                DockPanel.SetDock(lead, Dock.Left);
                row.Children.Add(lead);
                var mute = Tile(Glyph(a.Muted ? "" : "", 13, a.Muted ? AppTheme.Accent : AppTheme.Dim), null, new Thickness(6));
                mute.ToolTip = a.Muted ? "Unmute" : "Mute";
                mute.MouseLeftButtonUp += (s, e) => { AudioCenter.SetAppMute(app, !app.Muted); app.Muted = !app.Muted; ((TextBlock)mute.Child).Text = app.Muted ? "" : ""; };
                DockPanel.SetDock(mute, Dock.Right);
                row.Children.Add(mute);
                var slider = new Slider { Minimum = 0, Maximum = 100, Value = Math.Round(a.Volume * 100), VerticalAlignment = VerticalAlignment.Center, ToolTip = a.Name };
                slider.ValueChanged += (s, e) => AudioCenter.SetAppVolume(app, (float)(slider.Value / 100));
                row.Children.Add(slider);
                _apps.Children.Add(row);
            }
            if (_apps.Children.Count == 0) _apps.Children.Add(Label("No apps are playing sound", 12, AppTheme.Dim));

            _mic.Children.Clear();
            foreach (var d in AudioCenter.Inputs())
            {
                var dev = d;
                var tile = Tile(StartMenu.Row(null, d.Name, d.IsDefault ? "" : ""), () => { AudioCenter.SetDefault(dev.Id); Fill(); }, new Thickness(8, 6, 8, 6));
                if (d.IsDefault) tile.Background = AppTheme.Hover;
                _mic.Children.Add(tile);
            }
            var muted = AudioCenter.MicMuted;
            if (muted != null)
            {
                var toggle = Tile(StartMenu.Row(null, muted.Value ? "Microphone is muted (click to unmute)" : "Mute microphone", muted.Value ? "" : ""), () => { AudioCenter.ToggleMic(); Fill(); }, new Thickness(8, 6, 8, 6));
                _mic.Children.Add(toggle);
            }
        }
    }

    /// <summary>Quick toggles: Wi-Fi, Bluetooth, dark mode, power plan, night light, focus.</summary>
    public sealed class QuickTogglesFlyout : GlassPanel
    {
        readonly Engine _e;
        readonly WrapPanel _grid = new WrapPanel { Width = 330 };
        readonly TextBlock _plan = Label("", 12, AppTheme.Dim);

        public QuickTogglesFlyout(Engine e)
        {
            _e = e;
            Title = "MonitorDeck quick settings";
            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
            root.Children.Add(Label("Quick settings", 15, null, FontWeights.SemiBold));
            _grid.Margin = new Thickness(0, 10, 0, 6);
            root.Children.Add(_grid);
            root.Children.Add(_plan);
            Content = root;
            Loaded += async (s, ev) => await Fill();
        }

        async Task Fill()
        {
            _grid.Children.Clear();
            var wifi = await Radios.GetAsync(Windows.Devices.Radios.RadioKind.WiFi);
            var bt = await Radios.GetAsync(Windows.Devices.Radios.RadioKind.Bluetooth);
            if (wifi != null) Add("", "Wi-Fi", wifi.Value, async () => { await Radios.SetAsync(Windows.Devices.Radios.RadioKind.WiFi, !wifi.Value); await Fill(); });
            if (bt != null) Add("", "Bluetooth", bt.Value, async () => { await Radios.SetAsync(Windows.Devices.Radios.RadioKind.Bluetooth, !bt.Value); await Fill(); });
            bool light = WindowsTheme.AppsLight;
            Add("", "Dark mode", !light, async () => { WindowsTheme.Set(!light ? true : false); await Task.Delay(300); await Fill(); });
            Add("", "Night light", _e.NightLight.IsOn, async () => { _e.NightLight.Toggle(); await Fill(); });
            Add("", "Focus", _e.Focus.IsRunning, async () => { if (_e.Focus.IsRunning) _e.Focus.Stop(); else _e.Focus.Start(); await Fill(); });
            Add("", "Power plan", false, async () => { var name = await Task.Run(PowerPlans.Cycle); _plan.Text = "Power plan: " + name; });
            Add("", "Notifications", false, () => { Shell.Open("ms-settings:notifications"); CloseAnimated(); return Task.CompletedTask; });
            Add("", "Mic mute", AudioCenter.MicMuted == true, async () => { AudioCenter.ToggleMic(); await Fill(); });
            var plan = await Task.Run(PowerPlans.ActiveName);
            if (_plan.Text.Length == 0 && plan.Length > 0) _plan.Text = "Power plan: " + plan;
        }

        void Add(string glyph, string name, bool on, Func<Task> click)
        {
            var stack = new StackPanel { Width = 92 };
            var g = Glyph(glyph, 18, on ? Brushes.White : AppTheme.Text);
            g.Margin = new Thickness(0, 4, 0, 6);
            stack.Children.Add(g);
            var t = Label(name, 11.5, on ? Brushes.White : AppTheme.Text);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(t);
            var tile = Tile(stack, async () => await click(), new Thickness(4, 10, 4, 10));
            tile.Margin = new Thickness(0, 0, 8, 8);
            if (on) { tile.Background = AppTheme.Accent; tile.MouseLeave += (s, e) => tile.Background = AppTheme.Accent; }
            else tile.Background = AppTheme.Hover;
            _grid.Children.Add(tile);
        }
    }
}
