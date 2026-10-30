using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows.Threading;
using MonitorDeck.Core;

namespace MonitorDeck.UI.Widgets
{
    /// <summary>Creates, updates and removes desktop widgets. Edits made in Settings show up live.</summary>
    public sealed class WidgetManager : IDisposable
    {
        readonly Dictionary<WidgetConfig, WidgetWindow> _windows = new Dictionary<WidgetConfig, WidgetWindow>();
        readonly HashSet<WidgetConfig> _dirty = new HashSet<WidgetConfig>();
        readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly DispatcherTimer _rebuild = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        readonly DispatcherTimer _save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        WidgetSettings _settings;

        public Engine Engine { get; }
        public SystemStats Stats { get; } = new SystemStats();
        public bool Animations => Engine.Settings.Taskbar.Animations;

        /// <summary>Asks the settings window to show this widget.</summary>
        public event Action<WidgetConfig> EditRequested;

        public WidgetManager(Engine engine)
        {
            Engine = engine;
            _tick.Tick += (s, e) => Tick();
            _rebuild.Tick += (s, e) => { _rebuild.Stop(); RebuildDirty(); };
            _save.Tick += (s, e) => { _save.Stop(); Engine.Save(); };
            _hover.Tick += (s, e) => HoverTick();
        }

        public void Configure(WidgetSettings settings)
        {
            if (_settings != null)
            {
                _settings.Items.CollectionChanged -= OnItemsChanged;
                foreach (var c in _settings.Items) c.PropertyChanged -= OnConfigChanged;
            }
            CloseAll();
            _settings = settings;
            _settings.Items.CollectionChanged += OnItemsChanged;
            foreach (var c in _settings.Items) c.PropertyChanged += OnConfigChanged;
            Sync();
        }

        /// <summary>Applies page / show-on-hover / on-off changes without recreating widgets that stay.</summary>
        public void Refresh() => Sync();

        /// <summary>Re-creates every widget (after monitors change).</summary>
        public void Rebuild()
        {
            CloseAll();
            Sync();
        }

        // ---------------- pages, show/hide, show on hover ----------------

        bool _userHidden, _revealed;
        DateTime _keepUntil;
        readonly DispatcherTimer _hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

        bool OnCurrentPage(WidgetConfig c) =>
            string.IsNullOrEmpty(c.Page) || _settings.Pages.Count == 0 || string.Equals(c.Page, _settings.CurrentPage, StringComparison.OrdinalIgnoreCase)
            || !_settings.Pages.Contains(_settings.CurrentPage ?? "");

        public void NextPage()
        {
            if (_settings == null || _settings.Pages.Count == 0) return;
            int i = _settings.Pages.IndexOf(_settings.CurrentPage ?? "");
            _settings.CurrentPage = _settings.Pages[(i + 1) % _settings.Pages.Count];
            Sync();
            SavePositions();
        }

        public void ShowPage(string page)
        {
            if (_settings == null) return;
            _settings.CurrentPage = page ?? "";
            Sync();
            SavePositions();
        }

        /// <summary>Hides or shows all widgets (used by focus mode).</summary>
        public void SetHidden(bool hidden)
        {
            if (_userHidden == hidden) return;
            _userHidden = hidden;
            Sync();
        }

        public void ToggleVisible()
        {
            _userHidden = !_userHidden;
            if (!_userHidden) _keepUntil = DateTime.Now.AddSeconds(4); // also reveal hover-mode widgets briefly
            Sync();
        }

        /// <summary>Show-on-hover: widgets appear while the mouse is in the chosen screen corner (and over them).</summary>
        void HoverTick()
        {
            if (_settings?.ShowOnHover != true) { _hover.Stop(); return; }
            Native.Win32.GetCursorPos(out var p);
            bool inCorner = Monitors.GetAll().Any(m =>
            {
                var b = m.Bounds;
                const int zone = 6;
                return _settings.HoverCorner switch
                {
                    "Top left" => p.X <= b.Left + zone && p.Y <= b.Top + zone && b.Contains(p.X, p.Y),
                    "Bottom left" => p.X <= b.Left + zone && p.Y >= b.Bottom - zone - 1 && b.Contains(p.X, p.Y),
                    "Bottom right" => p.X >= b.Right - zone - 1 && p.Y >= b.Bottom - zone - 1 && b.Contains(p.X, p.Y),
                    _ => p.X >= b.Right - zone - 1 && p.Y <= b.Top + zone && b.Contains(p.X, p.Y),
                };
            });
            bool overWidget = _windows.Values.Any(w => w.IsVisible && w.Hwnd != IntPtr.Zero && Native.Win32.GetWindowRect(w.Hwnd, out var r) && r.Contains(p.X, p.Y));
            if (inCorner || overWidget) _keepUntil = DateTime.Now.AddSeconds(1.5);
            SetRevealed(DateTime.Now < _keepUntil);
        }

        void SetRevealed(bool show)
        {
            if (show == _revealed) return;
            _revealed = show;
            foreach (var w in _windows.Values)
            {
                if (show) w.FadeIn(); else w.FadeOut();
            }
        }

        // ---------------- clipboard history (kept in memory only, never saved to disk) ----------------

        System.Windows.Interop.HwndSource _clipWindow;
        public List<string> ClipboardHistory { get; } = new List<string>();
        public event Action ClipboardChanged;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr h);

        void EnsureClipboardWatch(bool wanted)
        {
            if (wanted && _clipWindow == null)
            {
                var p = new System.Windows.Interop.HwndSourceParameters("MonitorDeck.Clipboard") { Width = 0, Height = 0, ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ };
                _clipWindow = new System.Windows.Interop.HwndSource(p);
                _clipWindow.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg == 0x031D /* WM_CLIPBOARDUPDATE */) OnClipboard();
                    return IntPtr.Zero;
                });
                AddClipboardFormatListener(_clipWindow.Handle);
            }
            else if (!wanted && _clipWindow != null)
            {
                RemoveClipboardFormatListener(_clipWindow.Handle);
                _clipWindow.Dispose();
                _clipWindow = null;
                ClipboardHistory.Clear();
            }
        }

        void OnClipboard()
        {
            try
            {
                if (!System.Windows.Clipboard.ContainsText()) return;
                var text = System.Windows.Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text)) return;
                ClipboardHistory.Remove(text);
                ClipboardHistory.Insert(0, text);
                if (ClipboardHistory.Count > 25) ClipboardHistory.RemoveAt(ClipboardHistory.Count - 1);
                ClipboardChanged?.Invoke();
            }
            catch { /* another app may be holding the clipboard */ }
        }

        void Sync()
        {
            bool on = _settings?.Enabled == true && !_userHidden;
            var wanted = on ? _settings.Items.Where(c => c.Visible && OnCurrentPage(c)).ToList() : new List<WidgetConfig>();
            EnsureClipboardWatch(_settings?.Enabled == true && _settings.Items.Any(c => c.Visible && c.Type == WidgetConfig.Clipboard));
            foreach (var gone in _windows.Keys.Where(c => !wanted.Contains(c)).ToList())
            {
                _windows[gone].Close();
                _windows.Remove(gone);
            }
            foreach (var c in wanted.Where(c => !_windows.ContainsKey(c)))
            {
                try
                {
                    var w = new WidgetWindow(this, c);
                    _windows[c] = w;
                    w.Show();
                }
                catch (Exception ex) { Log.Error(ex, "Creating widget " + c.Type); }
            }
            if (_windows.Count > 0) { Stats.Sample(); _tick.Start(); } else _tick.Stop();

            if (_settings?.ShowOnHover == true && _windows.Count > 0)
            {
                // Start hidden (unless just revealed) and watch the corner.
                bool show = DateTime.Now < _keepUntil;
                _revealed = !show;
                SetRevealed(show);
                _hover.Start();
            }
            else
            {
                _hover.Stop();
                if (!_revealed) { _revealed = true; foreach (var w in _windows.Values) w.FadeIn(); }
            }
        }

        void Tick()
        {
            Stats.Sample();
            var now = DateTime.Now;
            foreach (var w in _windows.Values) w.Tick(Stats, now);
        }

        void OnItemsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null) foreach (WidgetConfig c in e.OldItems) c.PropertyChanged -= OnConfigChanged;
            if (e.NewItems != null) foreach (WidgetConfig c in e.NewItems) c.PropertyChanged += OnConfigChanged;
            Sync();
        }

        void OnConfigChanged(object sender, PropertyChangedEventArgs e)
        {
            if (sender is not WidgetConfig c) return;
            if (e.PropertyName == nameof(WidgetConfig.Visible) || e.PropertyName == nameof(WidgetConfig.Locked) || e.PropertyName == nameof(WidgetConfig.Page)) { Sync(); return; }
            // Typing in Settings changes things quickly; redraw a moment after the last change.
            _dirty.Add(c);
            _rebuild.Stop();
            _rebuild.Start();
        }

        void RebuildDirty()
        {
            foreach (var c in _dirty)
            {
                if (!_windows.TryGetValue(c, out var w)) continue;
                if (w.Glass == WidgetWindow.WantsGlass(c) && w.IsWeb == WidgetWindow.IsWebType(c)) { w.Rebuild(); continue; }
                // Switching glass on or off (or to or from a web page) needs a fresh window.
                w.Close();
                _windows.Remove(c);
            }
            _dirty.Clear();
            Sync();
        }

        /// <summary>
        /// Where to put a new widget: the first gap, going down then left from the top-right corner
        /// of the main monitor, that doesn't cover another widget.
        /// </summary>
        public (int X, int Y) FindFreeSpot(WidgetWindow self, int w, int h)
        {
            var mons = Monitors.GetAll();
            var area = (mons.Find(m => m.IsPrimary) ?? mons[0]).WorkArea;
            var taken = new List<Native.RECT>();
            foreach (var other in _windows.Values)
            {
                if (other == self || other.Hwnd == IntPtr.Zero || other.Config.X == null) continue;
                Native.Win32.GetWindowRect(other.Hwnd, out var r);
                taken.Add(r);
            }
            const int gap = 16, step = 24;
            for (int x = area.Right - w - 32; x >= area.Left; x -= step)
                for (int y = area.Top + 32; y + h <= area.Bottom; y += step)
                {
                    bool clash = taken.Any(t => x < t.Right + gap && x + w + gap > t.Left && y < t.Bottom + gap && y + h + gap > t.Top);
                    if (!clash) return (x, y);
                }
            return (area.Right - w - 32, area.Top + 32);
        }

        /// <summary>Saves soon (widgets call this after being moved or edited in place).</summary>
        public void SavePositions()
        {
            _save.Stop();
            _save.Start();
        }

        public WidgetConfig Add(string type)
        {
            var c = WidgetConfig.Create(type);
            if (_settings == null) return c;
            _settings.Enabled = true;
            _settings.Items.Add(c);
            SavePositions();
            return c;
        }

        public void Remove(WidgetConfig c)
        {
            _settings?.Items.Remove(c);
            SavePositions();
        }

        public void Edit(WidgetConfig c)
        {
            Engine.ShowSettings("PageWidgets");
            EditRequested?.Invoke(c);
        }

        void CloseAll()
        {
            foreach (var w in _windows.Values.ToList()) w.Close();
            _windows.Clear();
            _tick.Stop();
        }

        public void Dispose()
        {
            if (_save.IsEnabled) { _save.Stop(); Engine.Save(); }
            _hover.Stop();
            EnsureClipboardWatch(false);
            CloseAll();
        }
    }
}
