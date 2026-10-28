using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Native;
using MonitorDeck.UI;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Pomodoro-style focus: a timer pill at the top of the screen, other monitors dimmed, chosen apps
    /// minimized if they open, widgets hidden. Then a break. Stop it any time from the pill.
    /// </summary>
    public sealed class FocusMode
    {
        readonly Engine _e;
        readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        DateTime _ends;
        bool _onBreak, _turnedFadeOn, _hidWidgets;
        FocusPill _pill;

        public bool IsRunning { get; private set; }

        public FocusMode(Engine e)
        {
            _e = e;
            _tick.Tick += (s, ev) => Tick();
        }

        FocusSettings S => _e.Settings.Pro.Focus;

        public void Toggle() { if (IsRunning) Stop(); else Start(); }

        public void Start()
        {
            if (IsRunning && !_onBreak) return;
            IsRunning = true;
            _onBreak = false;
            _ends = DateTime.Now.AddMinutes(Math.Clamp(S.Minutes, 1, 240));
            if (S.DimOtherMonitors && !_e.Fader.IsOn) { _e.Fader.Toggle(); _turnedFadeOn = true; }
            if (S.HideWidgets) { _e.Widgets.SetHidden(true); _hidWidgets = true; }
            foreach (var h in WindowUtil.GetAppWindows(false)) Block(h);
            _pill ??= new FocusPill(this);
            _pill.ShowPill();
            _tick.Start();
            Tick();
            Toast.Show("", $"Focus for {Math.Clamp(S.Minutes, 1, 240)} minutes");
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;
            _tick.Stop();
            Restore();
            _pill?.Close();
            _pill = null;
        }

        void Restore()
        {
            if (_turnedFadeOn && _e.Fader.IsOn) _e.Fader.Toggle();
            _turnedFadeOn = false;
            if (_hidWidgets) _e.Widgets.SetHidden(false);
            _hidWidgets = false;
        }

        void Tick()
        {
            var left = _ends - DateTime.Now;
            if (left <= TimeSpan.Zero)
            {
                if (!_onBreak)
                {
                    // Focus done: take a break.
                    _onBreak = true;
                    Restore();
                    System.Media.SystemSounds.Asterisk.Play();
                    _ends = DateTime.Now.AddMinutes(Math.Clamp(S.BreakMinutes, 1, 60));
                    Toast.Show("", "Nice work! Time for a break", 3);
                }
                else
                {
                    System.Media.SystemSounds.Asterisk.Play();
                    Toast.Show("", "Break's over", 3);
                    Stop();
                    return;
                }
                left = _ends - DateTime.Now;
            }
            _pill?.Set((_onBreak ? "Break  " : "Focus  ") + left.ToString(@"mm\:ss"), _onBreak);
        }

        /// <summary>Minimizes an app from the "blocked while focusing" list.</summary>
        public void Block(IntPtr h)
        {
            if (!IsRunning || _onBreak || string.IsNullOrWhiteSpace(S.BlockedApps) || !WindowUtil.IsAppWindow(h)) return;
            var proc = WindowUtil.GetProcessName(h);
            if (!S.BlockedApps.Split(',', ';').Any(p => string.Equals(p.Trim().Replace(".exe", ""), proc, StringComparison.OrdinalIgnoreCase))) return;
            Win32.ShowWindow(h, Win32.SW_MINIMIZE);
            Toast.Show("", $"{proc} is paused while you focus");
        }
    }

    /// <summary>The small timer at the top of the main screen while focus mode runs.</summary>
    sealed class FocusPill : GlassPanel
    {
        readonly TextBlock _text = Label("", 14, null, FontWeights.SemiBold);

        public FocusPill(FocusMode f)
        {
            CloseOnDeactivate = false;
            Title = "MonitorDeck focus";
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 8, 10, 8) };
            var g = Glyph("", 15, AppTheme.Accent); g.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(g);
            row.Children.Add(_text);
            var stop = Tile(Glyph("", 12), f.Stop, new Thickness(8));
            stop.ToolTip = "Stop focusing";
            stop.Margin = new Thickness(10, 0, 0, 0);
            row.Children.Add(stop);
            Content = row;
        }

        public void ShowPill()
        {
            var m = Monitors.GetAll().FirstOrDefault(x => x.IsPrimary) ?? Monitors.FromCursor();
            ShowAtPixels((w, h) => (m.WorkArea.Left + (m.WorkArea.Width - w) / 2, m.WorkArea.Top + 10), activate: false);
            Win32.SetExStyle(Hwnd, Win32.GetExStyle(Hwnd) | Win32.WS_EX_NOACTIVATE);
        }

        public void Set(string text, bool onBreak)
        {
            _text.Text = text;
            _text.Foreground = onBreak ? new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x84)) : AppTheme.Text;
        }
    }
}
