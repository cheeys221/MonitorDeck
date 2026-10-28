using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Small floating button strip that sits in the active window's title bar, next to the
    /// minimize/maximize/close buttons.
    /// </summary>
    public sealed class TitleBarButtons
    {
        readonly Engine _engine;
        TitleBarSettings _settings;
        TitleBarStrip _strip;
        IntPtr _target;
        bool _moving;

        public TitleBarButtons(Engine engine) { _engine = engine; }

        public bool IsOn => _strip != null;

        public void Configure(TitleBarSettings s)
        {
            _settings = s;
            Close();
            var ids = s.Buttons.Select(b => b.ActionId).Where(id => _engine.Actions.Get(id) != null).Take(6).ToList();
            if (!s.Enabled || ids.Count == 0) return;
            _strip = new TitleBarStrip(this, ids.Select(id => _engine.Actions.Get(id)).ToList());
            Track(Win32.GetForegroundWindow());
        }

        public void Close()
        {
            _strip?.Close();
            _strip = null;
            _target = IntPtr.Zero;
        }

        public void OnForeground(IntPtr h)
        {
            if (_strip == null || h == _strip.Hwnd) return;
            Track(h);
        }

        public void OnLocationChanged(IntPtr h)
        {
            if (_strip != null && h == _target && !_moving) Position();
        }

        public void OnMoveSizeStart(IntPtr h)
        {
            if (_strip == null || h != _target) return;
            _moving = true;
            _strip.Hide();
        }

        public void OnMoveSizeEnd(IntPtr h)
        {
            _moving = false;
            if (_strip != null) Track(Win32.GetForegroundWindow());
        }

        void Track(IntPtr h)
        {
            h = WindowUtil.ResolveTarget(h);
            if (!Eligible(h))
            {
                _target = IntPtr.Zero;
                _strip.Hide();
                return;
            }
            _target = h;
            Position();
        }

        bool Eligible(IntPtr h)
        {
            if (h == IntPtr.Zero || !WindowUtil.IsAppWindow(h) || WindowUtil.IsOwn(h) || Win32.IsIconic(h)) return false;
            long style = Win32.GetStyle(h);
            if ((style & Win32.WS_CAPTION) != Win32.WS_CAPTION || (style & Win32.WS_MAXIMIZEBOX) == 0) return false;

            var excluded = (_settings.ExcludedProcesses ?? "")
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase));
            var process = WindowUtil.GetProcessName(h);
            if (excluded.Any(x => string.Equals(x, process, StringComparison.OrdinalIgnoreCase))) return false;

            // Skip full-screen windows (games, videos) and windows too narrow to fit the buttons.
            var m = Monitors.FromWindow(h);
            var f = WindowUtil.GetFrame(h);
            if (m != null && WindowUtil.IsFullscreen(h, m)) return false;
            double s = Win32.GetDpiForWindow(h) / 96.0;
            if (f.Width < Math.Max(200, _settings.MinWindowWidth) * (s > 0 ? s : 1)) return false;
            return true;
        }

        void Position()
        {
            if (_target == IntPtr.Zero || !Win32.IsWindow(_target) || Win32.IsIconic(_target)) { _strip.Hide(); return; }
            var f = WindowUtil.GetFrame(_target);
            double s = Win32.GetDpiForWindow(_target) / 96.0;
            if (s <= 0) s = 1;

            int w = (int)Math.Round(_strip.WidthDip * s);
            int h = (int)Math.Round(TitleBarStrip.HeightDip * s);
            int captionButtons = (int)Math.Round(140 * s);
            int x = f.Right - captionButtons - w - (int)Math.Round(8 * s);
            int y = f.Top + (int)Math.Round((Win32.IsZoomed(_target) ? 3 : 5) * s);
            if (x < f.Left + 120 * s) { _strip.Hide(); return; }
            _strip.PlaceAt(RECT.FromXYWH(x, y, w, h));
        }

        public void Run(string actionId)
        {
            if (_target == IntPtr.Zero) return;
            var target = _target;
            _engine.RunAction(actionId, null, target);
            WindowUtil.Activate(target);
            Track(target);
        }

        public bool TargetIsTopmost => _target != IntPtr.Zero && WindowOps.IsTopmost(_target);
    }

    public sealed class TitleBarStrip : PixelWindow
    {
        public const double HeightDip = 24, ButtonDip = 28;
        public double WidthDip { get; }
        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        /// <summary>Icon for each kind of action; anything else gets a generic "run" icon.</summary>
        static string GlyphFor(string id) => id switch
        {
            "win.prev-monitor" => "",
            "win.next-monitor" => "",
            "win.next-monitor-max" => "",
            "win.span" => "",
            "win.topmost" => "",
            "win.maximize-toggle" => "",
            "win.minimize" => "",
            "win.close" => "",
            "win.rollup" => "",
            "win.transparency" => "",
            _ when id.StartsWith("win.left") || id.StartsWith("win.top-left") || id.StartsWith("win.bottom-left") => "",
            _ when id.StartsWith("win.right") || id.StartsWith("win.top-right") || id.StartsWith("win.bottom-right") => "",
            _ when id.StartsWith("win.monitor-") => id.Substring("win.monitor-".Length),
            _ => "",
        };

        public TitleBarStrip(TitleBarButtons owner, System.Collections.Generic.List<AppAction> actions)
        {
            Title = "MonitorDeck title bar buttons";
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            WidthDip = actions.Count * ButtonDip + 4;

            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var a in actions) panel.Children.Add(MakeButton(owner, GlyphFor(a.Id), a.Name, a.Id));
            Content = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x26, 0x29, 0x33)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = panel,
            };
            CreateHandle(0);
        }

        static UIElement MakeButton(TitleBarButtons owner, string glyph, string tip, string actionId)
        {
            var normal = Brushes.Transparent;
            var hover = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
            bool digit = glyph.Length == 1 && char.IsDigit(glyph[0]);
            var b = new Border
            {
                Width = ButtonDip,
                Background = normal,
                CornerRadius = new CornerRadius(5),
                ToolTip = tip,
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = digit ? new FontFamily("Segoe UI") : IconFont,
                    FontSize = digit ? 12 : 11,
                    FontWeight = digit ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            b.MouseEnter += (s, e) => b.Background = hover;
            b.MouseLeave += (s, e) => b.Background = normal;
            b.MouseLeftButtonUp += (s, e) => owner.Run(actionId);
            return b;
        }
    }
}
