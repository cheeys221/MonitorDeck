using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Owns MonitorDeck's taskbars: one per monitor (optionally including the main one), hides Windows'
    /// own taskbars while they run, keeps button order stable, tracks flashing windows and previews.
    /// </summary>
    public sealed class TaskbarManager : IDisposable
    {
        readonly Engine _engine;
        readonly List<TaskbarWindow> _bars = new List<TaskbarWindow>();
        readonly DispatcherTimer _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        readonly DispatcherTimer _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly DispatcherTimer _previewShow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        readonly DispatcherTimer _previewHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        readonly NativeTaskbars _native = new NativeTaskbars();
        readonly List<IntPtr> _order = new List<IntPtr>();               // first-seen order keeps buttons from jumping around
        readonly Dictionary<IntPtr, string> _paths = new Dictionary<IntPtr, string>();
        HwndSource _hookWindow;
        uint _shellMessage, _taskbarCreatedMessage;
        PreviewPopup _preview;
        (TaskbarWindow Bar, FrameworkElement Anchor, List<IntPtr> Windows) _pendingPreview;
        TaskbarSettings _settings;
        bool _paused;
        TrayHost _tray;

        public TrayHost Tray => _tray;
        public HashSet<IntPtr> Flashing { get; } = new HashSet<IntPtr>();
        public Engine Engine => _engine;
        public bool IsOn => _bars.Count > 0;

        public TaskbarManager(Engine engine)
        {
            _engine = engine;
            _debounce.Tick += (s, e) =>
            {
                // A minimize/restore animation is playing: all of MonitorDeck's windows share one drawing thread, so
                // redrawing the bar now would make the animation stutter. Wait until it's done.
                if (_engine.MinimizeFx?.IsAnimating == true) { _debounce.Interval = TimeSpan.FromMilliseconds(60); return; }
                _debounce.Interval = TimeSpan.FromMilliseconds(150);
                _debounce.Stop();
                RefreshNow();
            };
            _watch.Tick += (s, e) => Watch();
            _previewShow.Tick += (s, e) => { _previewShow.Stop(); ShowPendingPreview(); };
            _previewHide.Tick += (s, e) => { _previewHide.Stop(); _preview?.HideNow(); };
        }

        /// <summary>Hidden window that receives shell notifications (window flashing, Explorer restarts).</summary>
        void EnsureHookWindow()
        {
            if (_hookWindow != null) return;
            var p = new HwndSourceParameters("MonitorDeck.ShellHook") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000) /* WS_POPUP */ };
            _hookWindow = new HwndSource(p);
            _hookWindow.AddHook(HookProc);
            _shellMessage = Win32.RegisterWindowMessage("SHELLHOOK");
            _taskbarCreatedMessage = Win32.RegisterWindowMessage("TaskbarCreated");
            Win32.RegisterShellHookWindow(_hookWindow.Handle);
        }

        IntPtr HookProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_shellMessage != 0 && msg == (int)_shellMessage)
            {
                int code = wParam.ToInt32();
                if (code == Win32.HSHELL_FLASH) { Flashing.Add(lParam); RequestRefresh(); }
                else if (code == Win32.HSHELL_WINDOWACTIVATED || code == Win32.HSHELL_RUDEAPPACTIVATED) { Flashing.Remove(lParam); RequestRefresh(); }
                else if (code == Win32.HSHELL_WINDOWCREATED || code == Win32.HSHELL_WINDOWDESTROYED || code == Win32.HSHELL_REDRAW) RequestRefresh();
            }
            else if (_taskbarCreatedMessage != 0 && msg == (int)_taskbarCreatedMessage)
            {
                // Explorer restarted and recreated its taskbars: hide them again and re-reserve space.
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                t.Tick += (s, e) => { t.Stop(); if (_settings?.Enabled == true) Rebuild(); };
                t.Start();
            }
            return IntPtr.Zero;
        }

        public void Configure(TaskbarSettings s)
        {
            _settings = s;
            _paused = false;
            Rebuild();
        }

        /// <summary>Re-colors the bars (style, opacity, tint) without rebuilding them.</summary>
        public void UpdateLook()
        {
            foreach (var b in _bars) b.UpdateLook();
        }

        public void RebuildPinned()
        {
            foreach (var b in _bars) b.RebuildPinned();
        }

        /// <summary>Opens the Start menu from the Start button on the mouse's monitor (or at the mouse).</summary>
        public void OpenStartMenuFromCursor()
        {
            var mon = Monitors.FromCursor();
            var bar = _bars.FirstOrDefault(b => b.Monitor.Handle == mon.Handle) ?? _bars.FirstOrDefault();
            if (bar != null && _engine.Settings.StartMenu.Enabled) bar.OpenStart();
            else StartMenu.Toggle(_engine, null, "Bottom");
        }

        /// <summary>True while MonitorDeck's taskbars are switched on and not paused.</summary>
        public bool IsActive => _settings?.Enabled == true && !_paused;

        public void Toggle()
        {
            _paused = !_paused;
            Rebuild();
        }

        public void Rebuild()
        {
            CloseBars();
            if (_settings?.Enabled != true || _paused)
            {
                StopTray();
                _native.Restore();
                _watch.Stop();
                return;
            }

            EnsureHookWindow();

            // Windows keeps reserving space for its own (even hidden) taskbars and snaps the usable screen
            // area back if anything else changes it. So: where our bar simply replaces Windows' bar at the
            // bottom, reuse that reserved space. Otherwise put Windows' bars in auto-hide (they then reserve
            // nothing) and reserve our own space as a registered app bar.
            var native = _settings.ReplaceWindowsTaskbars ? NativeTaskbars.SecondaryRects() : new List<(IntPtr Monitor, RECT Rect)>();
            bool perMonitorLooks = _settings.PerMonitor && _settings.MonitorLooks.Count > 0;
            bool simpleSwap = _settings.Edge == "Bottom" && !_settings.IncludePrimary && !_settings.AutoHide && _settings.Size == 0 && !perMonitorLooks;
            bool autoHideWindows = _settings.ReplaceWindowsTaskbars && native.Count > 0 && !simpleSwap
                                   || _settings.ReplaceWindowsTaskbars && _settings.IncludePrimary;
            if (_settings.ReplaceWindowsTaskbars) _native.Hide(hideSecondary: true, hidePrimary: _settings.IncludePrimary, autoHide: autoHideWindows);
            else _native.Restore();
            bool windowsReserves = _settings.ReplaceWindowsTaskbars && !autoHideWindows && !_native.UserAutoHide;

            foreach (var m in Monitors.GetAll().Where(m => !m.IsPrimary || _settings.IncludePrimary))
            {
                // Reuse Windows' reserved strip when there is one on this monitor; otherwise reserve our own.
                var nativeHere = native.Where(n => n.Monitor == m.Handle).Select(n => (RECT?)n.Rect).FirstOrDefault();
                bool reuse = windowsReserves && nativeHere != null;
                int? thickness = reuse ? nativeHere.Value.Height : null;
                var bar = new TaskbarWindow(this, m, _settings.ForMonitor(m.DeviceName), reserveWithAppBar: !reuse, thicknessPx: thickness);
                _bars.Add(bar);
                bar.ShowBar();
            }
            _native.Enforce();

            if (_settings.ShowTray && _bars.Count > 0)
            {
                if (_tray == null)
                {
                    _tray = new TrayHost();
                    _tray.Changed += () => { foreach (var b in _bars) b.RefreshTray(); };
                    _tray.Start();
                }
                var main = _bars.FirstOrDefault(b => b.Monitor.IsPrimary) ?? _bars[0];
                _tray.SetTaskbarRect(main.BarRect());
            }
            else StopTray();

            foreach (var b in _bars) b.RefreshTray();
            RefreshNow();
            _watch.Start();
        }

        void StopTray()
        {
            _tray?.Dispose();
            _tray = null;
        }

        void CloseBars()
        {
            _preview?.HideNow();
            foreach (var b in _bars) b.Close();
            _bars.Clear();
        }

        public void Close()
        {
            CloseBars();
            StopTray();
            _native.Restore();
            _watch.Stop();
        }

        public void RequestRefresh()
        {
            if (_bars.Count == 0) return;
            _debounce.Stop();
            _debounce.Start();
        }

        public void OnForeground(IntPtr h)
        {
            if (_bars.Count == 0) return;
            foreach (var b in _bars) b.CheckFullscreen(h);
            RequestRefresh();
        }

        void Watch()
        {
            ReHideWindowsTaskbars();
            _tray?.BringToTop();
            var fg = Win32.GetForegroundWindow();
            foreach (var b in _bars) { b.CheckFullscreen(fg); b.EnsureReserved(); }
        }

        public void ReHideWindowsTaskbars()
        {
            if (_bars.Count > 0 && _settings?.ReplaceWindowsTaskbars == true) _native.Enforce();
        }

        /// <summary>Windows re-shows its taskbars whenever app bars or screen areas change; hide them again instantly.</summary>
        public void OnWindowShown(IntPtr h)
        {
            if (_bars.Count > 0 && _settings?.ReplaceWindowsTaskbars == true && NativeTaskbars.IsWindowsTaskbar(h)) _native.Enforce();
        }

        void RefreshNow()
        {
            if (_bars.Count == 0) return;
            var windows = WindowUtil.GetAppWindows(true).Where(h => !IsOurBar(h)).ToList();
            // Windows on other virtual desktops are "cloaked" by the shell; show them too if asked.
            if (!_settings.OnlyCurrentDesktop) windows.AddRange(WindowUtil.GetOtherDesktopWindows());

            // Stable order: keep known windows where they were, append new ones.
            _order.RemoveAll(h => !windows.Contains(h));
            foreach (var h in windows) if (!_order.Contains(h)) _order.Add(h);
            foreach (var dead in _paths.Keys.Where(h => !windows.Contains(h)).ToList()) _paths.Remove(dead);
            Flashing.RemoveWhere(h => !windows.Contains(h));

            var ordered = _order.ToList();
            var fg = Win32.GetForegroundWindow();
            foreach (var b in _bars) b.Refresh(ordered, fg);
        }

        bool IsOurBar(IntPtr h) => _bars.Any(b => b.Hwnd == h);

        public string PathOf(IntPtr h)
        {
            if (!_paths.TryGetValue(h, out var p))
            {
                p = WindowUtil.GetProcessPath(h) ?? "";
                _paths[h] = p;
            }
            return p;
        }

        public void Pin(string path)
        {
            if (string.IsNullOrEmpty(path) || _settings.PinnedApps.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))) return;
            _settings.PinnedApps.Add(path);
            _engine.Save();
            foreach (var b in _bars) b.RebuildPinned();
            RefreshNow();
        }

        /// <summary>
        /// Copies the apps pinned on Windows' taskbar. Plain programs are pinned directly; shortcuts that need
        /// their settings (Discord's launcher, web apps, File Explorer) are copied into MonitorDeck's folder
        /// so they keep working even if you unpin them from Windows. Returns how many were added.
        /// </summary>
        public int ImportWindowsPins()
        {
            var pins = _engine.Settings.Taskbar.PinnedApps;
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            if (!System.IO.Directory.Exists(dir)) return 0;
            var copyDir = System.IO.Path.Combine(AppPaths.DataDir, "Pinned");
            System.IO.Directory.CreateDirectory(copyDir);
            dynamic wsh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            int added = 0;
            foreach (var lnk in System.IO.Directory.GetFiles(dir, "*.lnk").OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
            {
                string target = "", args = "";
                try { dynamic sc = wsh.CreateShortcut(lnk); target = sc.TargetPath ?? ""; args = sc.Arguments ?? ""; } catch { }
                string pin;
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(args) && System.IO.File.Exists(target)) pin = target;
                else
                {
                    pin = System.IO.Path.Combine(copyDir, System.IO.Path.GetFileName(lnk));
                    System.IO.File.Copy(lnk, pin, true);
                }
                if (pins.Any(p => string.Equals(p, pin, StringComparison.OrdinalIgnoreCase))) continue;
                pins.Add(pin);
                added++;
            }
            if (added > 0)
            {
                _engine.Save();
                foreach (var b in _bars) b.RebuildPinned();
                RefreshNow();
            }
            return added;
        }

        /// <summary>
        /// Where a window's taskbar button is, preferring the bar on the window's own monitor (for animations that fly
        /// a window into its button). Null if no bar shows it.
        /// </summary>
        /// <summary>Where the visible bars are on screen (pixels).</summary>
        public List<RECT> BarRects()
        {
            var list = new List<RECT>();
            foreach (var b in _bars)
                if (b.Hwnd != IntPtr.Zero && Win32.IsWindowVisible(b.Hwnd) && Win32.GetWindowRect(b.Hwnd, out var r)) list.Add(r);
            return list;
        }

        public RECT? IconRectFor(IntPtr h)
        {
            var mon = Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST);
            RECT? any = null;
            foreach (var b in _bars)
            {
                var r = b.IconRectFor(h);
                if (r == null) continue;
                if (b.Monitor.Handle == mon) return r;
                any ??= r;
            }
            return any;
        }

        /// <summary>Saves the pinned icons in the order they were dragged into (on every bar).</summary>
        public void ReorderPins(List<string> order)
        {
            var pins = _settings.PinnedApps;
            int at = 0;
            foreach (var path in order)
            {
                int i = -1;
                for (int k = at; k < pins.Count; k++) if (string.Equals(pins[k], path, StringComparison.OrdinalIgnoreCase)) { i = k; break; }
                if (i < 0) continue;
                if (i != at) pins.Move(i, at);
                at++;
            }
            _engine.Save();
            foreach (var b in _bars) b.RebuildPinned();
            RefreshNow();
        }

        /// <summary>Puts open windows in the order they were dragged into. Lasts until MonitorDeck restarts, like Windows.</summary>
        public void ReorderWindows(List<IntPtr> visualOrder)
        {
            var moved = new HashSet<IntPtr>(visualOrder);
            // Windows on other bars keep their spots relative to each other; the dragged bar's windows take the new order.
            var queue = new Queue<IntPtr>(visualOrder);
            for (int i = 0; i < _order.Count; i++)
                if (moved.Contains(_order[i]) && queue.Count > 0) _order[i] = queue.Dequeue();
            RefreshNow();
        }

        public void RefreshAll() => RefreshNow();

        public void Unpin(string path)
        {
            var match = _settings.PinnedApps.FirstOrDefault(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (match == null) return;
            _settings.PinnedApps.Remove(match);
            _engine.Save();
            foreach (var b in _bars) b.RebuildPinned();
            RefreshNow();
        }

        // ---- tray icons dragged onto the bar ----

        readonly Dictionary<(uint, uint), string> _trayKeys = new Dictionary<(uint, uint), string>();

        /// <summary>A name for a tray icon that survives the app restarting: its GUID, or exe name + icon id.</summary>
        public string TrayKey(TrayIconItem i)
        {
            if (i.Guid != Guid.Empty) return "{" + i.Guid + "}";
            if (!_trayKeys.TryGetValue((i.OwnerHwnd, i.Id), out var key))
            {
                var path = WindowUtil.GetProcessPath(new IntPtr(i.OwnerHwnd));
                string exe = string.IsNullOrEmpty(path) ? "?" : System.IO.Path.GetFileName(path).ToLowerInvariant();
                key = exe + "|" + i.Id;
                if (exe != "?") _trayKeys[(i.OwnerHwnd, i.Id)] = key;
            }
            return key;
        }

        public bool IsTrayPromoted(TrayIconItem i) => _settings.PromotedTrayIcons.Contains(TrayKey(i));

        /// <summary>Shows a tray icon on the bar (before <paramref name="beforeKey"/>, or last), or tucks it back behind ^.</summary>
        public void SetTrayPromoted(TrayIconItem item, bool promote, string beforeKey)
        {
            var list = _settings.PromotedTrayIcons;
            string key = TrayKey(item);
            list.Remove(key);
            if (promote)
            {
                int at = beforeKey == null ? -1 : list.IndexOf(beforeKey);
                if (at < 0) list.Add(key); else list.Insert(at, key);
            }
            _engine.Save();
            foreach (var b in _bars) b.RefreshTray();
        }

        // ---- previews ----

        public bool IsPreviewOpenFor(TaskbarWindow bar) => _preview != null && _preview.IsVisible && _preview.Owner == bar;

        public void HoverEnter(TaskbarWindow bar, FrameworkElement anchor, List<IntPtr> windows)
        {
            if (!_settings.ShowPreviews || windows.Count == 0) return;
            _previewHide.Stop();
            _pendingPreview = (bar, anchor, windows);
            if (_preview != null && _preview.IsVisible) { ShowPendingPreview(); return; }
            _previewShow.Stop();
            _previewShow.Start();
        }

        public void HoverLeave()
        {
            _previewShow.Stop();
            if (_preview != null && _preview.IsVisible) { _previewHide.Stop(); _previewHide.Start(); }
        }

        public void PreviewEnter() => _previewHide.Stop();
        public void PreviewLeave() { _previewHide.Stop(); _previewHide.Start(); }
        public void ClosePreview() { _previewShow.Stop(); _preview?.HideNow(); }

        void ShowPendingPreview()
        {
            var (bar, anchor, windows) = _pendingPreview;
            if (bar == null || !anchor.IsVisible || !bar.IsVisible) return;
            // No previews popping up in the middle of a minimize/restore animation (it would make it stutter).
            if (_engine.MinimizeFx?.IsAnimating == true) return;
            _preview ??= new PreviewPopup(this);
            _preview.ShowFor(bar, anchor, windows.Where(Win32.IsWindow).Take(4).ToList());
        }

        public void Dispose()
        {
            Close();
            if (_preview != null) { _preview.HideNow(); _preview.Close(); }
            if (_hookWindow != null)
            {
                Win32.DeregisterShellHookWindow(_hookWindow.Handle);
                _hookWindow.Dispose();
                _hookWindow = null;
            }
        }
    }

    /// <summary>One taskbar on one monitor edge.</summary>
    public sealed class TaskbarWindow : PixelWindow
    {
        static readonly Dictionary<IntPtr, ImageSource> IconCache = new Dictionary<IntPtr, ImageSource>();
        static readonly Dictionary<string, ImageSource> FileIconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        static readonly Brush HoverBrush = Frozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        static readonly Brush ActiveBrush = Frozen(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF));
        static readonly Brush FlashBrush = Frozen(Color.FromArgb(0xC0, 0xC8, 0x7A, 0x1E));
        static readonly Brush AccentBrush = Frozen(Color.FromRgb(0x60, 0xB8, 0xFF));
        static readonly Brush TextBrush = Frozen(Color.FromRgb(0xF2, 0xF4, 0xF8));
        static readonly Brush DimBrush = Frozen(Color.FromRgb(0xB4, 0xBA, 0xC8));

        readonly TaskbarManager _manager;
        readonly MonitorInfo _monitor;
        readonly TaskbarSettings _s;
        readonly Grid _root = new Grid();
        readonly StackPanel _items = new StackPanel();
        readonly StackPanel _pinned = new StackPanel();
        readonly TextBlock _clock = new TextBlock { TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly DispatcherTimer _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly DispatcherTimer _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        readonly List<IntPtr> _desktopRestore = new List<IntPtr>();
        readonly StackPanel _system = new StackPanel();
        readonly TextBlock _netGlyph = new TextBlock(), _volGlyph = new TextBlock(), _batGlyph = new TextBlock();
        readonly DispatcherTimer _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        readonly StackPanel _trayInline = new StackPanel();
        Border _chevron;
        bool _trayOpenAtPress;
        Popup _trayFlyout;
        List<IntPtr> _lastWindows = new List<IntPtr>();
        IntPtr _lastForeground;
        uint _appBarMessage;
        bool _appBarRegistered, _collapsed, _fullscreenHidden, _menuOpen;
        int _leaveTicks;

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        bool Vertical => _s.IsVertical;
        double Scale => Win32.ScaleForMonitor(_monitor.Handle);
        public MonitorInfo Monitor => _monitor;
        public string Edge => _s.Edge;

        readonly bool _reserveWithAppBar;
        readonly int? _thicknessOverridePx;

        double ThicknessDip => _thicknessOverridePx is int px ? px / Scale
            : _s.Size > 0 ? Math.Clamp(_s.Size, 24, 400) : (Vertical ? (_s.IconsOnly ? 52 : 230) : 48);
        int ThicknessPx => _thicknessOverridePx ?? (int)Math.Round(ThicknessDip * Scale);

        /// <param name="reserveWithAppBar">Register as an app bar so Windows keeps maximized windows clear of us.</param>
        /// <param name="thicknessPx">Exact size to use (to fill the strip Windows already reserves).</param>
        public TaskbarWindow(TaskbarManager manager, MonitorInfo monitor, TaskbarSettings settings, bool reserveWithAppBar, int? thicknessPx)
        {
            _manager = manager;
            _monitor = monitor;
            _s = settings;
            _reserveWithAppBar = reserveWithAppBar;
            _thicknessOverridePx = thicknessPx;
            Title = "MonitorDeck taskbar";
            Topmost = true;
            AllowsTransparency = true;
            Foreground = TextBrush;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 12;
            Content = _root;

            BuildLayout();
            _clockTimer.Tick += (s, e) => UpdateClock();
            UpdateClock();
            if (_s.ShowClock) _clockTimer.Start();
            _autoHideTimer.Tick += (s, e) => AutoHideTick();

            // Whether a maximized window covers this bar (for dynamic translucency and maximized-only auto-hide).
            if (_s.DynamicTranslucency || (_s.AutoHide && _s.AutoHideWhenMaximized))
            {
                _covered = CoveredNow();
                _coverTimer.Tick += (s, e) =>
                {
                    bool now = CoveredNow();
                    if (now == _covered) return;
                    _covered = now;
                    if (_s.DynamicTranslucency) ApplyLook();
                };
                _coverTimer.Start();
            }
            _root.LayoutUpdated += (s, e) => UpdateSegments();

            // Drag files over the bar: hover a button to bring its window up, drop on a pinned app to open them with
            // it, or drop programs and shortcuts on an empty part to pin them.
            AllowDrop = true;
            DragEnter += OnDragOverBar;
            DragOver += OnDragOverBar;
            DragLeave += (s, e) => { _dropHover.Stop(); _dropOver = null; };
            Drop += OnDropOnBar;
            _dropHover.Tick += (s, e) =>
            {
                _dropHover.Stop();
                var w = WindowsOf(_dropOver);
                if (w.Count > 0) WindowUtil.Activate(w[0]);
            };

            CreateHandle(0);
            ApplyLook();
            MouseRightButtonUp += (s, e) => { if (!e.Handled) ShowBarMenu(); };
        }

        // ---------------- a maximized window over the bar ----------------

        readonly DispatcherTimer _coverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        bool _covered;

        /// <summary>True when a maximized window is open (not minimized) on this bar's monitor.</summary>
        bool CoveredNow()
        {
            bool found = false;
            Win32.EnumWindows((h, l) =>
            {
                if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h) || WindowUtil.IsOwn(h) || WindowUtil.IsShell(h) || WindowUtil.IsCloaked(h)) return true;
                if (!WindowUtil.IsAppWindow(h)) return true;
                if (Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST) != _monitor.Handle) return true;
                if (Win32.IsZoomed(h)) { found = true; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        // ---------------- segments ----------------

        /// <summary>The floating pieces drawn behind the buttons when the bar is split into segments.</summary>
        readonly Canvas _segmentLayer = new Canvas { IsHitTestVisible = false };
        static readonly Brush SegmentEdge = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        Brush _segmentFill = Brushes.Transparent;
        List<Rect> _segRects = new List<Rect>();
        DockPanel _dock;
        StackPanel _centerGroup;

        /// <summary>
        /// Splits the bar into rounded pieces: buttons that sit together (Start, pinned apps and windows; the tray,
        /// status icons and clock) share one piece, with clear space between pieces.
        /// </summary>
        void UpdateSegments()
        {
            if (!_s.Segments || _dock == null) return;
            var rects = new List<Rect>();
            void Add(FrameworkElement el, FrameworkElement clip = null)
            {
                if (el == null || el.Visibility != Visibility.Visible || el.ActualWidth < 1 || el.ActualHeight < 1) return;
                if (el is Panel p && p.Children.Count == 0) return;
                try
                {
                    var r = el.TransformToAncestor(_root).TransformBounds(new Rect(el.RenderSize));
                    if (clip != null) r.Intersect(clip.TransformToAncestor(_root).TransformBounds(new Rect(clip.RenderSize)));
                    if (!r.IsEmpty && r.Width > 0 && r.Height > 0) rects.Add(r);
                }
                catch (InvalidOperationException) { } // not in the tree right now
            }
            foreach (UIElement c in _dock.Children)
            {
                if (c is ScrollViewer sv) Add(_items, sv);
                else if (c is Border b && b.Child == null && ReferenceEquals(b.Background, Brushes.Transparent)) continue; // the empty middle
                else if (c is FrameworkElement fe) Add(fe);
            }
            if (_centerGroup != null) foreach (UIElement c in _centerGroup.Children) if (c is FrameworkElement fe) Add(fe);

            bool v = Vertical;
            rects.Sort((a, b) => v ? a.Top.CompareTo(b.Top) : a.Left.CompareTo(b.Left));
            var merged = new List<Rect>();
            foreach (var r in rects)
            {
                if (merged.Count > 0)
                {
                    var last = merged[^1];
                    double gap = v ? r.Top - last.Bottom : r.Left - last.Right;
                    if (gap < 18) { last.Union(r); merged[^1] = last; continue; }
                }
                merged.Add(r);
            }
            double w = _root.ActualWidth, h = _root.ActualHeight, inset = 4, pad = 4;
            var final = merged.Select(r => v
                ? new Rect(inset, Math.Max(0, r.Top - pad), Math.Max(0, w - 2 * inset), Math.Min(h, r.Height + 2 * pad))
                : new Rect(Math.Max(0, r.Left - pad), inset, Math.Min(w, r.Width + 2 * pad), Math.Max(0, h - 2 * inset))).ToList();
            if (final.Count == _segRects.Count && final.Zip(_segRects).All(t =>
                    Math.Abs(t.First.X - t.Second.X) < 0.5 && Math.Abs(t.First.Y - t.Second.Y) < 0.5 &&
                    Math.Abs(t.First.Width - t.Second.Width) < 0.5 && Math.Abs(t.First.Height - t.Second.Height) < 0.5)) return;
            _segRects = final;
            while (_segmentLayer.Children.Count > final.Count) _segmentLayer.Children.RemoveAt(_segmentLayer.Children.Count - 1);
            while (_segmentLayer.Children.Count < final.Count)
                _segmentLayer.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = SegmentEdge, Background = _segmentFill });
            for (int i = 0; i < final.Count; i++)
            {
                var b = (Border)_segmentLayer.Children[i];
                var r = final[i];
                Canvas.SetLeft(b, r.X); Canvas.SetTop(b, r.Y);
                b.Width = r.Width; b.Height = r.Height;
                b.CornerRadius = new CornerRadius(Math.Min(10, Math.Min(r.Width, r.Height) / 2));
            }
        }

        // ---------------- dragging files onto the bar ----------------

        readonly DispatcherTimer _dropHover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        FrameworkElement _dropOver;

        /// <summary>The window or pinned-app button under a point on the bar, if any.</summary>
        FrameworkElement ButtonAt(Point p)
        {
            var hit = _root.InputHitTest(p) as DependencyObject;
            while (hit != null)
            {
                if (hit is FrameworkElement fe && (fe.Parent == _items || fe.Parent == _pinned)) return fe;
                hit = hit is Visual || hit is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
            }
            return null;
        }

        List<IntPtr> WindowsOf(FrameworkElement el) =>
            el?.Tag is List<IntPtr> g ? g : el is Border b && _pinnedState.TryGetValue(b, out var st) ? st.Windows : new List<IntPtr>();

        static string[] DroppedFiles(DragEventArgs e) =>
            e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

        static bool Pinnable(string f) =>
            new[] { ".exe", ".lnk", ".appref-ms", ".url" }.Any(x => f.EndsWith(x, StringComparison.OrdinalIgnoreCase));

        void OnDragOverBar(object sender, DragEventArgs e)
        {
            var files = DroppedFiles(e);
            var target = ButtonAt(e.GetPosition(_root));
            if (target != _dropOver)
            {
                _dropOver = target;
                _dropHover.Stop();
                if (WindowsOf(target).Count > 0) _dropHover.Start(); // hold over a button to bring its window up
            }
            if (files != null && files.Length > 0 && target?.Tag is string) e.Effects = DragDropEffects.Copy; // open with this app
            else if (files != null && files.Length > 0 && target == null && files.All(Pinnable)) e.Effects = DragDropEffects.Link; // pin
            else e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        void OnDropOnBar(object sender, DragEventArgs e)
        {
            _dropHover.Stop();
            var files = DroppedFiles(e);
            var target = ButtonAt(e.GetPosition(_root));
            _dropOver = null;
            e.Handled = true;
            if (files == null || files.Length == 0) return;
            if (target?.Tag is string app) OpenWith(app, files);
            else if (target == null) foreach (var f in files.Where(Pinnable)) _manager.Pin(f);
        }

        /// <summary>Opens files with a pinned app (or, for an app that can't be given files, the usual way).</summary>
        static void OpenWith(string app, string[] files)
        {
            string exe = app.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shell.ResolveLink(app) : app;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var f in files) Shell.Open(f);
                return;
            }
            try { Process.Start(new ProcessStartInfo(exe, string.Join(" ", files.Select(f => "\"" + f + "\""))) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex, "Open with " + exe); }
        }

        // ---------------- appearance ----------------

        static Color ParseColor(string s, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(s); } catch { return fallback; }
        }

        public void UpdateLook() => ApplyLook();

        void ApplyLook()
        {
            var tint = ParseColor(_s.TintColor, Color.FromRgb(0x1B, 0x1D, 0x24));
            byte alpha = (byte)Math.Round(Math.Clamp(_s.Opacity, 0, 100) * 2.55);
            string style = _s.Style;
            // Dynamic translucency: solid while a maximized window is on this monitor.
            if (_s.DynamicTranslucency && _covered) { style = "Solid"; alpha = 255; }
            if (_s.Segments)
            {
                // The window itself is clear (alpha 1 keeps it clickable); the pieces carry the color.
                Background = new SolidColorBrush(Color.FromArgb(1, tint.R, tint.G, tint.B));
                Theme.SetBackdrop(Hwnd, Theme.Backdrop.None, 0, 0, 0, 0);
                var fill = new SolidColorBrush(Color.FromArgb(style == "Solid" ? (byte)255 : Math.Max(alpha, (byte)70), tint.R, tint.G, tint.B));
                fill.Freeze();
                _segmentFill = fill;
                foreach (var b in _segmentLayer.Children.OfType<Border>()) b.Background = fill;
                _segmentLayer.Visibility = Visibility.Visible;
                return;
            }
            _segmentLayer.Visibility = Visibility.Collapsed;
            switch (style)
            {
                case "Solid":
                    Background = new SolidColorBrush(Color.FromRgb(tint.R, tint.G, tint.B));
                    Theme.SetBackdrop(Hwnd, Theme.Backdrop.None, 0, 0, 0, 0);
                    break;
                case "Transparent":
                    Background = new SolidColorBrush(Color.FromArgb(Math.Max(alpha, (byte)1), tint.R, tint.G, tint.B));
                    Theme.SetBackdrop(Hwnd, Theme.Backdrop.None, 0, 0, 0, 0);
                    break;
                case "Blur":
                    Background = new SolidColorBrush(Color.FromArgb(Math.Max(alpha, (byte)1), tint.R, tint.G, tint.B));
                    Theme.SetBackdrop(Hwnd, Theme.Backdrop.Blur, 0, 0, 0, 0);
                    break;
                default: // Acrylic
                    // Alpha 1 keeps the empty parts of the bar clickable.
                    Background = new SolidColorBrush(Color.FromArgb(1, tint.R, tint.G, tint.B));
                    Theme.SetBackdrop(Hwnd, Theme.Backdrop.Acrylic, Math.Max(alpha, (byte)10), tint.R, tint.G, tint.B);
                    break;
            }
        }

        // ---------------- layout ----------------

        void BuildLayout()
        {
            var dock = new DockPanel { LastChildFill = true };
            _dock = dock;
            _root.Children.Add(_segmentLayer); // behind everything
            var lead = Vertical ? Dock.Top : Dock.Left;
            var tail = Vertical ? Dock.Bottom : Dock.Right;
            var orientation = Vertical ? Orientation.Vertical : Orientation.Horizontal;

            var start = MakeStartButton();
            if (start != null) { DockPanel.SetDock(start, lead); dock.Children.Add(start); }

            _pinned.Orientation = orientation;
            DockPanel.SetDock(_pinned, lead);
            dock.Children.Add(_pinned);
            RebuildPinned();

            if (_s.ShowDesktopButton)
            {
                var sd = new Border
                {
                    Width = Vertical ? double.NaN : 10,
                    Height = Vertical ? 10 : double.NaN,
                    BorderBrush = Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = Vertical ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0),
                    ToolTip = "Show desktop (this monitor)",
                    Margin = Vertical ? new Thickness(6, 4, 6, 0) : new Thickness(4, 6, 0, 6),
                };
                var sdBrush = new SolidColorBrush(Colors.Transparent);
                sd.Background = sdBrush;
                sd.MouseEnter += (s, e) => FadeColor(sdBrush, ColorOf(HoverBrush));
                sd.MouseLeave += (s, e) => FadeColor(sdBrush, Colors.Transparent, 220);
                sd.MouseLeftButtonUp += (s, e) => ToggleDesktop();
                DockPanel.SetDock(sd, tail);
                dock.Children.Add(sd);
            }

            if (_s.ShowClock)
            {
                Border clockHost = null;
                clockHost = MakeHoverHost(_clock, "Calendar and notifications", () =>
                {
                    if (_s.ClockFlyout) ToggleFlyout(clockHost, () => new ClockFlyout(_s));
                    else OpenWindowsPanel((byte)'N');
                });
                clockHost.Padding = Vertical ? new Thickness(4, 8, 4, 8) : new Thickness(12, 0, 12, 0);
                _clock.Foreground = TextBrush;
                DockPanel.SetDock(clockHost, tail);
                dock.Children.Add(clockHost);
            }

            // Network / volume / battery, like the Windows tray. Click opens Quick Settings, scroll changes volume.
            if (_s.ShowSystemIcons)
            {
                _system.Orientation = orientation;
                foreach (var g in new[] { _netGlyph, _volGlyph, _batGlyph })
                {
                    g.FontFamily = IconFont;
                    g.FontSize = 14;
                    g.Foreground = TextBrush;
                    g.VerticalAlignment = VerticalAlignment.Center;
                    g.HorizontalAlignment = HorizontalAlignment.Center;
                    g.Margin = Vertical ? new Thickness(0, 4, 0, 4) : new Thickness(5, 0, 5, 0);
                    _system.Children.Add(g);
                }
                var host = MakeHoverHost(_system, null, () => OpenWindowsPanel((byte)'A'));
                host.Padding = Vertical ? new Thickness(0, 4, 0, 4) : new Thickness(6, 0, 6, 0);
                host.MouseWheel += (s, e) => { Win32.PressKeys(e.Delta > 0 ? (byte)0xAF : (byte)0xAE); UpdateStatus(); };
                // The speaker icon opens MonitorDeck's sound panel (outputs, per-app volume, mic).
                _volGlyph.Background = Brushes.Transparent;
                _volGlyph.MouseLeftButtonUp += (s, e) => { ToggleFlyout(host, () => new AudioFlyout()); e.Handled = true; };
                DockPanel.SetDock(host, tail);
                dock.Children.Add(host);
                _statusTimer.Tick += (s, e) => UpdateStatus();
                UpdateStatus();
                _statusTimer.Start();
            }

            // App tray icons: inline, or tucked behind a ^ button.
            if (_s.ShowTray)
            {
                _trayInline.Orientation = orientation;
                DockPanel.SetDock(_trayInline, tail);
                dock.Children.Add(_trayInline);

                string chevron = _s.Edge switch { "Top" => "", "Left" => "", "Right" => "", _ => "" };
                _chevron = MakeHoverHost(Glyph(chevron, 11, TextBrush), "Show hidden icons", ToggleTrayFlyout);
                if (Vertical) _chevron.Height = 30; else _chevron.Width = 30;
                // Note at the press whether the list is open: it closes itself on this same click, before ^ hears it.
                _chevron.PreviewMouseLeftButtonDown += (s, e) => _trayOpenAtPress = _trayFlyout?.IsOpen == true;
                DockPanel.SetDock(_chevron, tail);
                dock.Children.Add(_chevron);
            }

            BuildExtras(dock, lead, tail, orientation);

            _items.Orientation = orientation;
            if (_s.Alignment == "Center")
            {
                BuildCentered(dock, tail, orientation);
                return;
            }
            var scroller = new ScrollViewer
            {
                Content = _items,
                HorizontalScrollBarVisibility = Vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = Vertical ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled,
                Margin = Vertical ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0),
                Focusable = false,
            };
            dock.Children.Add(scroller);
            _root.Children.Add(dock);
        }

        /// <summary>
        /// Windows 11 style: Start, desktops, pinned apps and window buttons form one group centered on the
        /// whole bar. If the group would run into the tray side, it slides over just enough to fit.
        /// </summary>
        void BuildCentered(DockPanel dock, Dock tail, Orientation orientation)
        {
            var leadDock = Vertical ? Dock.Top : Dock.Left;
            var group = new StackPanel { Orientation = orientation };
            _centerGroup = group;
            // Start can stay at the start of the bar while the app buttons are centered.
            foreach (var el in new FrameworkElement[] { _s.StartOnLeft ? null : _startHost, _desktops, _pinned })
                if (el != null && dock.Children.Contains(el)) { dock.Children.Remove(el); group.Children.Add(el); }
            group.Children.Add(_items);
            if (Vertical) { group.VerticalAlignment = VerticalAlignment.Top; group.HorizontalAlignment = HorizontalAlignment.Stretch; }
            else { group.HorizontalAlignment = HorizontalAlignment.Left; group.VerticalAlignment = VerticalAlignment.Stretch; }
            dock.Children.Add(new Border { Background = Brushes.Transparent }); // fills the middle so empty space stays clickable
            _root.Children.Add(dock);
            _root.Children.Add(group);

            void Position()
            {
                double total = Vertical ? _root.ActualHeight : _root.ActualWidth;
                if (total <= 0) return;
                // DesiredSize includes the margin we use to position the group, so take it back out.
                double size = Vertical ? group.DesiredSize.Height - group.Margin.Top : group.DesiredSize.Width - group.Margin.Left;
                double tailSize = dock.Children.OfType<FrameworkElement>()
                    .Where(c => c.Visibility != Visibility.Collapsed && DockPanel.GetDock(c) == tail && c.Parent == dock && c != dock.Children[dock.Children.Count - 1])
                    .Sum(c => Vertical ? c.ActualHeight + c.Margin.Top + c.Margin.Bottom : c.ActualWidth + c.Margin.Left + c.Margin.Right);
                // Things on the leading side (the weather) stay clear of the group too.
                double leadSize = dock.Children.OfType<FrameworkElement>()
                    .Where(c => c.Visibility != Visibility.Collapsed && DockPanel.GetDock(c) == leadDock && c.Parent == dock && c != dock.Children[dock.Children.Count - 1])
                    .Sum(c => Vertical ? c.ActualHeight + c.Margin.Top + c.Margin.Bottom : c.ActualWidth + c.Margin.Left + c.Margin.Right);
                double pos = Math.Max(leadSize, Math.Min((total - size) / 2, total - tailSize - size - 4));
                var m = Vertical ? new Thickness(0, pos, 0, 0) : new Thickness(pos, 0, 0, 0);
                if (Math.Abs((Vertical ? group.Margin.Top : group.Margin.Left) - pos) > 0.5) group.Margin = m;
            }
            _root.LayoutUpdated += (s, e) => Position();
        }

        Border MakeHoverHost(UIElement child, string tip, Action click)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(3),
                ToolTip = tip,
                Child = child,
            };
            Hoverable(b, Colors.Transparent);
            if (click != null)
            {
                b.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    var fg = Win32.GetForegroundWindow();
                    _frontAtPress = fg == IntPtr.Zero ? "" : WindowUtil.GetProcessName(fg);
                };
                b.MouseLeftButtonUp += (s, e) => { click(); e.Handled = true; };
            }
            return b;
        }

        /// <summary>The program in front when a bar button was pressed (Windows' panels close on that press).</summary>
        string _frontAtPress = "";

        /// <summary>
        /// Opens one of Windows' panels with its shortcut (Win + key; 0 = just Win for Start). If that same panel was
        /// in front when the button was pressed, the press closed it, so this click leaves it closed.
        /// </summary>
        void OpenWindowsPanel(byte key)
        {
            var front = _frontAtPress;
            _frontAtPress = "";
            bool wasOpen = key == 0
                ? front is "StartMenuExperienceHost" or "SearchHost"
                : front is "ShellHost" or "ShellExperienceHost"; // Quick Settings and notifications
            if (wasOpen) return;
            if (key == 0) Win32.PressKeys((byte)Win32.VK_LWIN);
            else Win32.PressKeys((byte)Win32.VK_LWIN, key);
        }

        // ---------------- sizes, spacing and animation helpers ----------------

        static readonly IEasingFunction EaseOut = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });
        static readonly IEasingFunction Spring = Freeze(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 });
        static IEasingFunction Freeze(EasingFunctionBase e) { e.Freeze(); return e; }

        bool Anim => _s.Animations;
        /// <summary>Icon size multiplier from settings.</summary>
        double K => Math.Clamp(_s.IconScale, 60, 200) / 100.0;
        /// <summary>Margin that puts the user's chosen gap between buttons.</summary>
        Thickness Gap(double cross = 3)
        {
            double half = Math.Clamp(_s.IconSpacing, 0, 40) / 2.0;
            return Vertical ? new Thickness(cross, half, cross, half) : new Thickness(half, cross, half, cross);
        }

        static Color ColorOf(Brush b) => (b as SolidColorBrush)?.Color ?? Colors.Transparent;

        /// <summary>Animates a brush's color (or just sets it when animations are off).</summary>
        /// <summary>
        /// While a minimize/restore animation plays, the bar's own little animations jump straight to their end:
        /// the bar is a see-through window, so each animated frame means redrawing all of it, and all of MonitorDeck's
        /// windows share one drawing thread with the minimize animation.
        /// </summary>
        bool Calm => _manager.Engine.MinimizeFx?.IsAnimating == true;

        void FadeColor(SolidColorBrush brush, Color to, double ms = 140)
        {
            if (!Anim || Calm) { brush.BeginAnimation(SolidColorBrush.ColorProperty, null); brush.Color = to; return; }
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut });
        }

        void AnimateScale(ScaleTransform st, double to, double ms, IEasingFunction ease)
        {
            if (!Anim) return;
            if (Calm) { SetScale(st, to); return; }
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        static void SetScale(ScaleTransform st, double to)
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleX = st.ScaleY = to;
        }

        /// <summary>Ends any button press/hover animations on the bar right away (a restore animation is about to play).</summary>
        void SettleAnimations()
        {
            foreach (var el in _pinned.Children.OfType<FrameworkElement>().Concat(_items.Children.OfType<FrameworkElement>()))
            {
                var st = el.RenderTransform as ScaleTransform ?? (el.RenderTransform as TransformGroup)?.Children.OfType<ScaleTransform>().FirstOrDefault();
                if (st != null) SetScale(st, 1);
                if (el is Border b && b.Background is SolidColorBrush brush && !brush.IsFrozen)
                {
                    var now = brush.Color;
                    brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                    brush.Color = now;
                }
            }
        }

        /// <summary>
        /// Gives a button a smooth hover glow and a little "press" squish.
        /// <paramref name="rest"/> is its normal color; <paramref name="hover"/> false keeps it fixed on hover.
        /// </summary>
        SolidColorBrush Hoverable(Border b, Color rest, bool hover = true, Color? startFrom = null)
        {
            var brush = new SolidColorBrush(startFrom ?? rest);
            b.Background = brush;
            if (startFrom.HasValue && startFrom.Value != rest) FadeColor(brush, rest, 220);
            var st = new ScaleTransform(1, 1);
            b.RenderTransformOrigin = new Point(0.5, 0.5);
            b.RenderTransform = st;
            var hoverColor = ColorOf(HoverBrush);
            b.MouseEnter += (s, e) => { if (hover) FadeColor(brush, hoverColor, 120); };
            b.MouseLeave += (s, e) => { FadeColor(brush, rest, 220); AnimateScale(st, 1, 180, EaseOut); };
            b.PreviewMouseLeftButtonDown += (s, e) => AnimateScale(st, 0.9, 90, EaseOut);
            b.PreviewMouseLeftButtonUp += (s, e) => AnimateScale(st, 1, 260, Spring);
            return brush;
        }

        /// <summary>A new button grows in from nothing.</summary>
        void PlayEntrance(FrameworkElement el)
        {
            if (!Anim) return;
            var size = Vertical ? el.Height : el.Width;
            double opacity = el.Opacity;
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, opacity, TimeSpan.FromMilliseconds(260)) { EasingFunction = EaseOut });
            if (!double.IsNaN(size))
                el.BeginAnimation(Vertical ? HeightProperty : WidthProperty,
                    new DoubleAnimation(0, size, TimeSpan.FromMilliseconds(240)) { EasingFunction = EaseOut });
            if (el.RenderTransform is ScaleTransform st)
            {
                var a = new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = Spring };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
        }

        static TextBlock Glyph(string glyph, double size, Brush brush) => new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = size,
            Foreground = brush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        FrameworkElement MakeStartIcon()
        {
            switch (_s.StartIcon)
            {
                case "Hidden": return null;
                case "Text":
                    return new TextBlock { Text = string.IsNullOrWhiteSpace(_s.StartText) ? "Start" : _s.StartText, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = TextBrush, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                case "MonitorDeck":
                    return new Image { Source = AppIcon.CreateImageSource(64), Width = 22, Height = 22 };
                case "Custom image":
                    try
                    {
                        if (File.Exists(_s.StartImagePath))
                        {
                            var img = new BitmapImage();
                            img.BeginInit();
                            img.CacheOption = BitmapCacheOption.OnLoad;
                            img.UriSource = new Uri(_s.StartImagePath);
                            img.DecodePixelWidth = 64;
                            img.EndInit();
                            return new Image { Source = img, Width = 24, Height = 24, Stretch = Stretch.Uniform };
                        }
                    }
                    catch (Exception ex) { Log.Error(ex, "Start image"); }
                    goto default;
                case "Dots":
                {
                    var g = new Canvas { Width = 18, Height = 18 };
                    for (int y = 0; y < 3; y++)
                        for (int x = 0; x < 3; x++)
                        {
                            var dot = new Ellipse { Width = 4.5, Height = 4.5, Fill = AccentBrush };
                            Canvas.SetLeft(dot, x * 6.75);
                            Canvas.SetTop(dot, y * 6.75);
                            g.Children.Add(dot);
                        }
                    return g;
                }
                case "Circle":
                    return new Ellipse { Width = 18, Height = 18, StrokeThickness = 3, Stroke = AccentBrush, Fill = Frozen(Color.FromArgb(0x40, 0x60, 0xB8, 0xFF)) };
                default: // Tiles
                {
                    var g = new Canvas { Width = 18, Height = 18 };
                    for (int y = 0; y < 2; y++)
                        for (int x = 0; x < 2; x++)
                        {
                            var tile = new Rectangle { Width = 8, Height = 8, RadiusX = 2, RadiusY = 2, Fill = AccentBrush };
                            Canvas.SetLeft(tile, x * 10);
                            Canvas.SetTop(tile, y * 10);
                            g.Children.Add(tile);
                        }
                    return g;
                }
            }
        }

        FrameworkElement MakeStartButton()
        {
            var icon = MakeStartIcon();
            if (icon == null) return null;
            var host = MakeHoverHost(icon, "Start", OpenStart);
            if (Vertical) host.Height = 44; else host.MinWidth = 44;
            host.Padding = new Thickness(8, 0, 8, 0);
            host.MouseRightButtonUp += (s, e) => { ShowBarMenu(); e.Handled = true; };
            _startHost = host;
            return host;
        }

        FrameworkElement _startHost;

        public void OpenStart()
        {
            if (_s.StartAction == "Run a program" && !string.IsNullOrWhiteSpace(_s.StartCommand))
                _manager.Engine.RunAction("run.command", _s.StartCommand, IntPtr.Zero);
            else if (_manager.Engine.Settings.StartMenu.Enabled)
                StartMenu.Toggle(_manager.Engine, _startHost != null ? RectOf(_startHost) : BarRect(), _s.Edge);
            else
                OpenWindowsPanel(0);
        }

        /// <summary>Where an element of the bar is on screen, in pixels.</summary>
        static RECT RectOf(FrameworkElement el)
        {
            var tl = el.PointToScreen(new Point(0, 0));
            var br = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
            return new RECT((int)tl.X, (int)tl.Y, (int)br.X, (int)br.Y);
        }

        /// <summary>Opens a glass flyout next to a bar element, or closes it if it's already open.</summary>
        void ToggleFlyout(FrameworkElement anchor, Func<GlassPanel> create)
        {
            if (_flyout != null && _flyout.IsVisible)
            {
                var f = _flyout;
                bool same = _flyoutAnchor == anchor;
                _flyout = null;
                f.CloseAnimated();
                if (same) return; // second click on the same button: just close it
            }
            if (PopupToggle.JustClosed(anchor)) return; // this click's press already closed it
            var panel = create();
            _flyout = panel;
            _flyoutAnchor = anchor;
            _menuOpen = true;
            panel.Closed += (s, e) => { if (_flyout == panel) _flyout = null; _menuOpen = false; PopupToggle.Closed(anchor); };
            panel.ShowNear(RectOf(anchor), _s.Edge);
        }

        GlassPanel _flyout;
        FrameworkElement _flyoutAnchor;

        // ---------------- extra buttons: media, desktops, brightness, resolution ----------------

        StackPanel _desktops;
        Border _mediaHost;
        TextBlock _mediaTitle, _mediaPlay;
        Image _mediaArt;
        readonly DispatcherTimer _extrasTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        // ---------------- weather (far left, like Windows 11) ----------------

        readonly DispatcherTimer _weatherTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(20) };
        TextBlock _weatherIcon, _weatherTemp, _weatherDesc;
        Border _weatherHost;
        WeatherReport _weather;

        void BuildWeather(DockPanel dock, Dock lead, Orientation orientation)
        {
            bool twoLines = !Vertical && ThicknessDip >= 40;
            _weatherIcon = new TextBlock { FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 18, Foreground = TextBrush, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Text = "☁" };
            _weatherIcon.Margin = Vertical ? new Thickness(0, 0, 0, 2) : new Thickness(0, 0, 8, 0);
            _weatherTemp = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = TextBrush, Text = "…", HorizontalAlignment = HorizontalAlignment.Center };
            _weatherDesc = new TextBlock { FontSize = 11, Foreground = DimBrush, Visibility = twoLines ? Visibility.Visible : Visibility.Collapsed, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 130 };
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(_weatherTemp);
            texts.Children.Add(_weatherDesc);
            var row = new StackPanel { Orientation = orientation, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(_weatherIcon);
            row.Children.Add(texts);
            _weatherHost = MakeHoverHost(row, "Weather", null);
            _weatherHost.MouseLeftButtonUp += (s, e) => { ToggleFlyout(_weatherHost, () => new WeatherFlyout(_manager.Engine, _weather)); e.Handled = true; };
            _weatherHost.Padding = Vertical ? new Thickness(2, 6, 2, 6) : new Thickness(10, 0, 12, 0);
            _weatherHost.Margin = Vertical ? new Thickness(0, 2, 0, 2) : new Thickness(4, 0, 4, 0);
            DockPanel.SetDock(_weatherHost, lead);
            dock.Children.Insert(0, _weatherHost);
            _weatherTimer.Tick += async (s, e) => await RefreshWeather();
            _weatherTimer.Start();
            _ = RefreshWeather();
        }

        async Task RefreshWeather()
        {
            if (_weatherTemp == null) return;
            bool twoLines = _weatherDesc.Visibility == Visibility.Visible;
            try
            {
                var r = await WeatherService.GetAsync(_s.WeatherCity, Units.Fahrenheit);
                _weather = r;
                if (r == null)
                {
                    _weatherIcon.Text = "☁";
                    _weatherTemp.Text = Vertical ? "?" : "Weather";
                    _weatherDesc.Text = string.IsNullOrWhiteSpace(_s.WeatherCity) ? "Set city" : "City not found";
                    _weatherHost.ToolTip = string.IsNullOrWhiteSpace(_s.WeatherCity) ? "Weather: click to set your city" : $"Couldn't find \"{_s.WeatherCity}\"";
                    return;
                }
                var (desc, glyph) = r.Now;
                _weatherIcon.Text = glyph;
                _weatherTemp.Text = Vertical || twoLines ? $"{r.Temp:0}°" : $"{r.Temp:0}°  {desc}";
                _weatherDesc.Text = desc;
                _weatherHost.ToolTip = $"{r.Place}: {desc}, {r.Temp:0}{r.Unit} (feels {r.Feels:0}°)";
            }
            catch
            {
                _weatherTemp.Text = Vertical ? "–" : "Weather";
                _weatherDesc.Text = "Offline";
                _weatherHost.ToolTip = "Weather: no connection";
            }
        }

        void BuildExtras(DockPanel dock, Dock lead, Dock tail, Orientation orientation)
        {
            if (_s.ShowWeather) BuildWeather(dock, lead, orientation);
            if (_s.ShowDesktops)
            {
                _desktops = new StackPanel { Orientation = orientation, Margin = Vertical ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0) };
                DockPanel.SetDock(_desktops, lead);
                dock.Children.Insert(Math.Min(dock.Children.Count, 1), _desktops);
                RefreshDesktops();
            }
            if (_s.ShowResolution)
            {
                var b = MakeHoverHost(Glyph("", 14, TextBrush), "Resolution and refresh rate", null);
                b.MouseLeftButtonUp += (s, e) => { ToggleFlyout(b, () => new ResolutionFlyout(_manager.Engine, _monitor)); e.Handled = true; };
                if (Vertical) b.Height = 34; else b.Width = 34;
                DockPanel.SetDock(b, tail);
                dock.Children.Add(b);
            }
            if (_s.ShowQuickToggles)
            {
                var b = MakeHoverHost(Glyph("", 14, TextBrush), "Quick settings (Wi-Fi, Bluetooth, dark mode, night light, focus…)", null);
                b.MouseLeftButtonUp += (s, e) => { ToggleFlyout(b, () => new QuickTogglesFlyout(_manager.Engine)); e.Handled = true; };
                if (Vertical) b.Height = 34; else b.Width = 34;
                DockPanel.SetDock(b, tail);
                dock.Children.Add(b);
            }
            if (_s.ShowBrightness)
            {
                var b = MakeHoverHost(Glyph("", 15, TextBrush), "Brightness (scroll to change)", null);
                b.MouseLeftButtonUp += (s, e) => { ToggleFlyout(b, () => new BrightnessFlyout()); e.Handled = true; };
                b.MouseWheel += (s, e) => Brightness.StepAll(e.Delta > 0 ? 5 : -5);
                if (Vertical) b.Height = 34; else b.Width = 34;
                DockPanel.SetDock(b, tail);
                dock.Children.Add(b);
            }
            if (_s.ShowMedia)
            {
                _mediaArt = new Image { Width = 22, Height = 22, Stretch = Stretch.UniformToFill };
                var art = new Border { CornerRadius = new CornerRadius(4), Width = 22, Height = 22, ClipToBounds = true, Child = _mediaArt, Margin = new Thickness(0, 0, 8, 0) };
                _mediaTitle = new TextBlock { Foreground = TextBrush, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150, VerticalAlignment = VerticalAlignment.Center };
                _mediaPlay = Glyph("", 12, TextBrush);
                FrameworkElement Btn(TextBlock g, Action a, string tip)
                {
                    var host = MakeHoverHost(g, tip, a);
                    host.Width = 26; host.Height = 26; host.Margin = new Thickness(1);
                    return host;
                }
                var row = new StackPanel { Orientation = orientation, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                if (!Vertical) { row.Children.Add(art); row.Children.Add(_mediaTitle); }
                row.Children.Add(Btn(Glyph("", 11, TextBrush), MediaControl.Previous, "Previous"));
                row.Children.Add(Btn(_mediaPlay, () => { MediaControl.PlayPause(); _ = RefreshMedia(); }, "Play / pause"));
                row.Children.Add(Btn(Glyph("", 11, TextBrush), MediaControl.Next, "Next"));
                _mediaHost = new Border { Child = row, Margin = Vertical ? new Thickness(0, 6, 0, 6) : new Thickness(6, 0, 6, 0), Visibility = Visibility.Collapsed };
                DockPanel.SetDock(_mediaHost, tail);
                dock.Children.Add(_mediaHost);
                _ = RefreshMedia();
            }
            if (_s.ShowMedia || _s.ShowDesktops)
            {
                _extrasTimer.Tick += async (s, e) => { RefreshDesktops(); await RefreshMedia(); };
                _extrasTimer.Start();
            }
        }

        async Task RefreshMedia()
        {
            if (_mediaHost == null) return;
            var now = await MediaControl.GetAsync();
            if (now == null) { _mediaHost.Visibility = Visibility.Collapsed; return; }
            _mediaHost.Visibility = Visibility.Visible;
            _mediaTitle.Text = string.IsNullOrEmpty(now.Artist) ? now.Title : $"{now.Title} · {now.Artist}";
            _mediaHost.ToolTip = _mediaTitle.Text;
            _mediaArt.Source = now.Art;
            ((FrameworkElement)_mediaArt.Parent).Visibility = now.Art == null ? Visibility.Collapsed : Visibility.Visible;
            _mediaPlay.Text = now.Playing ? "" : "";
        }

        int _desktopCount = -1, _desktopCurrent = -1;

        void RefreshDesktops()
        {
            if (_desktops == null) return;
            var list = VirtualDesktops.List();
            int cur = VirtualDesktops.CurrentIndex();
            if (list.Count == _desktopCount && cur == _desktopCurrent) return;
            _desktopCount = list.Count;
            _desktopCurrent = cur;
            _desktops.Children.Clear();
            foreach (var d in list)
            {
                var desk = d;
                bool on = d.Index == cur;
                var label = new TextBlock { Text = (d.Index + 1).ToString(), FontSize = 12, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = on ? Brushes.White : DimBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var b = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Margin = new Thickness(2), Child = label, ToolTip = d.Name, Cursor = Cursors.Hand };
                Hoverable(b, on ? ColorOf(AccentBrush) : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), hover: !on);
                b.MouseLeftButtonUp += (s, e) => { VirtualDesktops.SwitchTo(desk.Index); e.Handled = true; };
                _desktops.Children.Add(b);
            }
            var add = MakeHoverHost(Glyph("", 10, DimBrush), "New desktop", VirtualDesktops.Create);
            add.Width = 24; add.Height = 24; add.Margin = new Thickness(2);
            _desktops.Children.Add(add);
        }

        void ShowBarMenu()
        {
            var menu = Menus.New(Menus.Header(AppIcon.CreateImageSource(32), "MonitorDeck taskbar", _monitor.Label));
            menu.Items.Add(Menus.Item("Taskbar settings", Menus.Settings, () => _manager.Engine.ShowSettings("PageTaskbars")));
            menu.Items.Add(Menus.Item("Task Manager", Menus.Diagnostic, () => _manager.Engine.RunAction("run.command", "taskmgr", IntPtr.Zero), "Ctrl+Shift+Esc"));
            menu.Items.Add(Menus.Item("Show desktop", Menus.Monitor, ToggleDesktop));
            menu.Items.Add(Menus.Line());
            menu.Items.Add(Menus.Item("Turn off MonitorDeck taskbars", Menus.Hide, () => _manager.Toggle()));
            OpenMenu(menu, this);
        }

        // ---------------- system status + tray ----------------

        void UpdateStatus()
        {
            try
            {
                var up = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                                && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                                && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                    .ToList();
                bool wifi = up.Any(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211);
                bool wired = up.Any(n => n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Ethernet
                                      || n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet);
                _netGlyph.Text = wifi ? "" : wired ? "" : "";
                _netGlyph.Opacity = wifi || wired ? 1 : 0.35;
                _netGlyph.ToolTip = wifi ? "Wi-Fi connected" : wired ? "Wired network connected" : "Not connected";
            }
            catch { }

            var vol = AudioVolume.Get();
            if (vol is (float level, bool muted))
            {
                _volGlyph.Visibility = Visibility.Visible;
                _volGlyph.Text = muted ? "" : level < 0.01 ? "" : level < 0.34 ? "" : level < 0.67 ? "" : "";
                _volGlyph.ToolTip = muted ? "Muted" : $"Volume {Math.Round(level * 100)}%  (scroll to change)";
            }
            else _volGlyph.Visibility = Visibility.Collapsed;

            var power = System.Windows.Forms.SystemInformation.PowerStatus;
            if ((power.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) != 0 ||
                power.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.Unknown)
                _batGlyph.Visibility = Visibility.Collapsed;
            else
            {
                float pct = Math.Clamp(power.BatteryLifePercent, 0, 1);
                bool plugged = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                _batGlyph.Visibility = Visibility.Visible;
                _batGlyph.Text = ((char)(0xE850 + (int)Math.Round(pct * 10))).ToString();
                _batGlyph.ToolTip = $"Battery {Math.Round(pct * 100)}%{(plugged ? " (plugged in)" : "")}";
            }
        }

        public void RefreshTray()
        {
            if (!_s.ShowTray) return;
            if (_trayDragging) return; // redrawn when the drag ends
            _trayInline.Children.Clear();
            foreach (var icon in InlineTrayIcons()) _trayInline.Children.Add(MakeTrayButton(icon, false));
            if (_chevron != null) _chevron.Visibility = HiddenTrayIcons().Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_trayFlyout?.IsOpen == true) FillTrayFlyout();
        }

        List<TrayIconItem> VisibleTrayIcons() =>
            _manager.Tray?.Icons.Where(i => !i.Hidden && i.Icon != null).ToList() ?? new List<TrayIconItem>();

        /// <summary>Icons shown on the bar itself, in the order the user arranged them.</summary>
        List<TrayIconItem> InlineTrayIcons()
        {
            var icons = VisibleTrayIcons();
            var order = _s.PromotedTrayIcons;
            if (_s.ShowAllTrayIcons)
                return icons.OrderBy(i => { int k = order.IndexOf(_manager.TrayKey(i)); return k < 0 ? int.MaxValue : k; }).ToList();
            return icons.Select(i => (Item: i, Index: order.IndexOf(_manager.TrayKey(i))))
                        .Where(x => x.Index >= 0).OrderBy(x => x.Index).Select(x => x.Item).ToList();
        }

        /// <summary>Icons tucked behind the ^ button.</summary>
        List<TrayIconItem> HiddenTrayIcons() =>
            _s.ShowAllTrayIcons ? new List<TrayIconItem>() : VisibleTrayIcons().Where(i => !_manager.IsTrayPromoted(i)).ToList();

        FrameworkElement MakeTrayButton(TrayIconItem item, bool inFlyout)
        {
            double k = inFlyout ? 1 : K;
            var b = new Border
            {
                Width = Math.Round(32 * k),
                Height = Math.Round(32 * k),
                CornerRadius = new CornerRadius(6),
                ToolTip = string.IsNullOrWhiteSpace(item.Tip) ? null : item.Tip,
                Child = new Image { Source = item.Icon, Width = Math.Round(16 * k), Height = Math.Round(16 * k) },
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = inFlyout ? new Thickness(1) : Gap(0),
                Tag = item,
            };
            Hoverable(b, Colors.Transparent);
            // Where the app should open its menu: just outside the bar, lined up with the icon. Using the icon's
            // center (inside the bar) made some apps open their menu over the bar and then jump around.
            (int X, int Y) Anchor()
            {
                var p = b.PointToScreen(new Point(b.ActualWidth / 2, b.ActualHeight / 2));
                var bar = BarRect();
                int x = (int)p.X, y = (int)p.Y;
                switch (_s.Edge)
                {
                    case "Top": y = bar.Bottom; break;
                    case "Left": x = bar.Right; break;
                    case "Right": x = bar.Left - 1; break;
                    default: y = bar.Top - 1; break;
                }
                return (x, y);
            }
            void Send(TrayClick click)
            {
                var (x, y) = Anchor();
                if (inFlyout && click != TrayClick.LeftDoubleClick && _trayFlyout != null) _trayFlyout.IsOpen = false;
                // Apps look up "the taskbar" to decide which way their menu opens: make that the bar you clicked.
                _manager.Tray?.SetTaskbarRect(BarRect());
                if (click != TrayClick.LeftDoubleClick) WatchTrayMenu(item);
                _manager.Tray?.Click(item, click, x, y);
            }
            // A second click on the icon whose menu is open just closes that menu (the press already did, or this does).
            bool ClosedInstead()
            {
                if (!_trayClosePress) return false;
                _trayClosePress = false;
                CloseTrayMenu(item);
                return true;
            }
            b.PreviewMouseRightButtonDown += (s, e) => _trayClosePress = TrayMenuWasOpen(item);
            b.PreviewMouseLeftButtonDown += (s, e) => _trayClosePress = e.ClickCount == 1 && TrayMenuWasOpen(item);
            b.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { _trayPress = null; Send(TrayClick.LeftDoubleClick); e.Handled = true; return; }
                // Might be the start of a drag; decided once the mouse moves far enough.
                _trayPress = b;
                _trayPressFromFlyout = inFlyout;
                Win32.GetCursorPos(out _trayPressPoint);
            };
            b.MouseMove += (s, e) =>
            {
                if (_trayPress != b || _trayDragging || e.LeftButton != MouseButtonState.Pressed) return;
                Win32.GetCursorPos(out var p);
                double min = SystemParameters.MinimumHorizontalDragDistance * Scale + 2;
                if (Math.Abs(p.X - _trayPressPoint.X) > min || Math.Abs(p.Y - _trayPressPoint.Y) > min) BeginTrayDrag(item, b, inFlyout);
            };
            b.MouseLeftButtonUp += (s, e) =>
            {
                bool wasPress = _trayPress == b;
                _trayPress = null;
                if (wasPress && !_trayDragging && !ClosedInstead()) Send(TrayClick.LeftClick);
                e.Handled = true;
            };
            b.MouseRightButtonUp += (s, e) => { if (!ClosedInstead()) Send(TrayClick.RightClick); e.Handled = true; };
            return b;
        }

        // ---- clicking a tray icon again closes the menu it opened ----
        // The app draws its own menu, so after a click MonitorDeck keeps an eye on whether that app has a menu or
        // pop-up open. Pressing the same icon while it is shows the click was meant to close it.

        static TrayIconItem _trayMenuFor;
        static IntPtr _trayFgBefore;
        static DateTime _trayMenuSeenAt = DateTime.MinValue, _trayClickedAt;
        static System.Windows.Threading.DispatcherTimer _trayMenuWatch;
        static bool _trayClosePress;

        static bool SameIcon(TrayIconItem a, TrayIconItem b) =>
            a != null && b != null && (ReferenceEquals(a, b) || b.Matches(a.OwnerHwnd, a.Id, a.Guid));

        /// <summary>Does the app behind this tray icon have a menu, or a caption-less pop-up it opened, showing now?</summary>
        static bool TrayMenuOpen(TrayIconItem item)
        {
            uint pid = WindowUtil.GetPid(new IntPtr((int)item.OwnerHwnd));
            if (pid == 0) return false;
            for (var h = Win32.FindWindowEx(IntPtr.Zero, IntPtr.Zero, "#32768", null); h != IntPtr.Zero; h = Win32.FindWindowEx(IntPtr.Zero, h, "#32768", null))
                if (Win32.IsWindowVisible(h) && WindowUtil.GetPid(h) == pid) return true; // a standard menu
            var fg = Win32.GetForegroundWindow();
            return fg != IntPtr.Zero && fg != _trayFgBefore && WindowUtil.GetPid(fg) == pid
                && (Win32.GetStyle(fg) & Win32.WS_CAPTION) != Win32.WS_CAPTION; // the app's own flyout window
        }

        static void WatchTrayMenu(TrayIconItem item)
        {
            _trayMenuFor = item;
            _trayClickedAt = DateTime.UtcNow;
            _trayMenuSeenAt = DateTime.MinValue;
            _trayFgBefore = Win32.GetForegroundWindow();
            if (_trayMenuWatch == null)
            {
                _trayMenuWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                _trayMenuWatch.Tick += (s, e) =>
                {
                    var now = DateTime.UtcNow;
                    if (_trayMenuFor == null) { _trayMenuWatch.Stop(); return; }
                    if (TrayMenuOpen(_trayMenuFor)) _trayMenuSeenAt = now;
                    else if ((now - _trayClickedAt).TotalSeconds > 4 && (now - _trayMenuSeenAt).TotalSeconds > 1) { _trayMenuFor = null; _trayMenuWatch.Stop(); }
                };
            }
            _trayMenuWatch.Start();
        }

        /// <summary>At the press: was this icon's menu open (now, or a moment ago before the press closed it)?</summary>
        static bool TrayMenuWasOpen(TrayIconItem item) =>
            SameIcon(_trayMenuFor, item) && ((DateTime.UtcNow - _trayMenuSeenAt).TotalMilliseconds < 200 || TrayMenuOpen(item));

        static void CloseTrayMenu(TrayIconItem item)
        {
            _trayMenuFor = null;
            // If a standard menu is somehow still up, cancel it (WM_CANCELMODE to the app's tray window).
            uint pid = WindowUtil.GetPid(new IntPtr((int)item.OwnerHwnd));
            for (var h = Win32.FindWindowEx(IntPtr.Zero, IntPtr.Zero, "#32768", null); h != IntPtr.Zero; h = Win32.FindWindowEx(IntPtr.Zero, h, "#32768", null))
                if (Win32.IsWindowVisible(h) && WindowUtil.GetPid(h) == pid) { Win32.PostMessage(new IntPtr((int)item.OwnerHwnd), 0x001F, IntPtr.Zero, IntPtr.Zero); break; }
        }

        // ---- dragging tray icons between the ^ flyout and the bar ----

        Border _trayPress;
        bool _trayPressFromFlyout;
        POINT _trayPressPoint;
        bool _trayDragging;
        TrayIconItem _dragItem;
        FrameworkElement _dragSource;
        bool _dragFromFlyout;
        TrayDragGhost _dragGhost;
        Border _dropMarker;

        void BeginTrayDrag(TrayIconItem item, FrameworkElement source, bool fromFlyout)
        {
            _trayDragging = true;
            _trayPress = null;
            _dragItem = item;
            _dragSource = source;
            _dragFromFlyout = fromFlyout;
            _menuOpen = true; // keep an auto-hiding bar open while dragging

            if (fromFlyout) { if (_trayFlyout != null) _trayFlyout.IsOpen = false; _menuOpen = true; }
            else source.Visibility = Visibility.Collapsed;

            _dragGhost = new TrayDragGhost(item.Icon);
            Win32.GetCursorPos(out var p);
            _dragGhost.MoveTo(p.X, p.Y);

            _root.MouseMove += OnTrayDragMove;
            _root.MouseLeftButtonUp += OnTrayDragDrop;
            _root.LostMouseCapture += OnTrayDragLost;
            _root.KeyDown += OnTrayDragKey;
            if (!_root.CaptureMouse()) EndTrayDrag(false);
            else UpdateDropMarker(p);
        }

        void OnTrayDragMove(object sender, MouseEventArgs e)
        {
            if (!_trayDragging) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndTrayDrag(true); return; }
            Win32.GetCursorPos(out var p);
            _dragGhost?.MoveTo(p.X, p.Y);
            UpdateDropMarker(p);
        }

        void OnTrayDragDrop(object sender, MouseButtonEventArgs e) { if (_trayDragging) { e.Handled = true; EndTrayDrag(true); } }
        void OnTrayDragLost(object sender, MouseEventArgs e) { if (_trayDragging) EndTrayDrag(false); }
        void OnTrayDragKey(object sender, KeyEventArgs e) { if (_trayDragging && e.Key == Key.Escape) EndTrayDrag(false); }

        static bool Contains(FrameworkElement el, POINT p)
        {
            if (el == null || !el.IsVisible || el.ActualWidth <= 0) return false;
            var tl = el.PointToScreen(new Point(0, 0));
            var br = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
            return p.X >= tl.X && p.X < br.X && p.Y >= tl.Y && p.Y < br.Y;
        }

        bool OverBar(POINT p)
        {
            Win32.GetWindowRect(Hwnd, out var r);
            // A little slack so dropping just past the edge of a thin bar still counts.
            int pad = (int)(8 * Scale);
            return p.X >= r.Left - pad && p.X < r.Right + pad && p.Y >= r.Top - pad && p.Y < r.Bottom + pad;
        }

        /// <summary>The bar's tray buttons other than the one being dragged.</summary>
        List<FrameworkElement> InlineButtons() =>
            _trayInline.Children.OfType<FrameworkElement>().Where(c => c != _dropMarker && c != _dragSource && c.Tag is TrayIconItem).ToList();

        int DropIndex(POINT p)
        {
            int i = 0;
            foreach (var c in InlineButtons())
            {
                var mid = c.PointToScreen(new Point(c.ActualWidth / 2, c.ActualHeight / 2));
                if ((Vertical ? p.Y : p.X) > (Vertical ? mid.Y : mid.X)) i++;
            }
            return i;
        }

        void UpdateDropMarker(POINT p)
        {
            bool overChevron = Contains(_chevron, p);
            bool onBar = OverBar(p) && !overChevron;
            if (_chevron != null)
            {
                if (overChevron || (!onBar && !_dragFromFlyout)) _chevron.Visibility = Visibility.Visible;
                _chevron.Background = overChevron ? ActiveBrush : Brushes.Transparent;
            }
            if (_dragGhost != null) _dragGhost.Accepting = onBar || !_dragFromFlyout;

            if (!onBar)
            {
                if (_dropMarker != null) _trayInline.Children.Remove(_dropMarker);
                return;
            }
            if (_dropMarker == null)
            {
                _dropMarker = new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(6),
                    Background = Frozen(Color.FromArgb(0x30, 0x4C, 0x9E, 0xFF)),
                    BorderBrush = AccentBrush,
                    BorderThickness = new Thickness(1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                };
            }
            int index = DropIndex(p);
            var buttons = InlineButtons();
            int childIndex = index < buttons.Count ? _trayInline.Children.IndexOf(buttons[index]) : -1;
            int current = _trayInline.Children.IndexOf(_dropMarker);
            if (current >= 0)
            {
                // Already in the right spot? Leave it, so the layout doesn't flicker.
                int expected = childIndex < 0 ? _trayInline.Children.Count - 1 : childIndex - 1;
                if (current == expected) return;
                _trayInline.Children.Remove(_dropMarker);
                childIndex = index < buttons.Count ? _trayInline.Children.IndexOf(buttons[index]) : -1;
            }
            if (childIndex < 0) _trayInline.Children.Add(_dropMarker);
            else _trayInline.Children.Insert(childIndex, _dropMarker);
        }

        void EndTrayDrag(bool drop)
        {
            if (!_trayDragging) return;
            Win32.GetCursorPos(out var p);
            bool overChevron = Contains(_chevron, p);
            bool onBar = OverBar(p) && !overChevron;
            string beforeKey = null;
            if (onBar)
            {
                var buttons = InlineButtons();
                int index = DropIndex(p);
                if (index < buttons.Count) beforeKey = _manager.TrayKey((TrayIconItem)buttons[index].Tag);
            }

            _trayDragging = false;
            _root.MouseMove -= OnTrayDragMove;
            _root.MouseLeftButtonUp -= OnTrayDragDrop;
            _root.LostMouseCapture -= OnTrayDragLost;
            _root.KeyDown -= OnTrayDragKey;
            if (_root.IsMouseCaptured) _root.ReleaseMouseCapture();
            _dragGhost?.Close();
            _dragGhost = null;
            if (_dropMarker != null) _trayInline.Children.Remove(_dropMarker);
            if (_chevron != null) _chevron.Background = Brushes.Transparent;
            if (_dragSource != null) _dragSource.Visibility = Visibility.Visible;
            _menuOpen = false;

            var item = _dragItem;
            _dragItem = null;
            _dragSource = null;

            if (drop && item != null)
            {
                // Onto the bar: show it there (or just move it, if it was already there).
                if (onBar) { _manager.SetTrayPromoted(item, true, beforeKey); return; }
                // Off the bar or onto ^: tuck it back behind ^.
                if (!_dragFromFlyout && !_s.ShowAllTrayIcons) { _manager.SetTrayPromoted(item, false, null); return; }
            }
            RefreshTray();
        }

        void ToggleTrayFlyout()
        {
            if (_trayFlyout == null)
            {
                _trayFlyout = new Popup
                {
                    AllowsTransparency = true,
                    StaysOpen = false,
                    PlacementTarget = _chevron,
                    Placement = _s.Edge switch { "Top" => PlacementMode.Bottom, "Left" => PlacementMode.Right, "Right" => PlacementMode.Left, _ => PlacementMode.Top },
                    PopupAnimation = PopupAnimation.Fade,
                };
                _trayFlyout.Opened += (s, e) => { _menuOpen = true; Menus.MakeGlass(_trayFlyout.Child); };
                _trayFlyout.Closed += (s, e) => { _menuOpen = false; PopupToggle.Closed(_chevron); };
            }
            bool openAtPress = _trayOpenAtPress;
            _trayOpenAtPress = false;
            if (_trayFlyout.IsOpen) { _trayFlyout.IsOpen = false; return; }
            if (PopupToggle.JustClosed(_chevron) || openAtPress) return; // this click is the one that closed it
            FillTrayFlyout();
            _trayFlyout.IsOpen = true;
        }

        void FillTrayFlyout()
        {
            var wrap = new WrapPanel { MaxWidth = 5 * 34, Margin = new Thickness(6, 1, 6, 1), HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var icon in HiddenTrayIcons()) wrap.Children.Add(MakeTrayButton(icon, true));
            var stack = new StackPanel();
            stack.Children.Add(wrap);
            stack.Children.Add(new TextBlock
            {
                Text = "Drag icons onto the taskbar\nto keep them visible",
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                Foreground = Frozen(Color.FromRgb(0x8C, 0x93, 0xA5)),
                Margin = new Thickness(10, 6, 10, 4),
            });
            _trayFlyout.Child = new ContentControl
            {
                Template = (ControlTemplate)Application.Current.FindResource("MenuPanelTemplate"),
                Content = stack,
                Foreground = TextBrush,
                FontFamily = FontFamily,
            };
        }

        void UpdateClock()
        {
            var now = DateTime.Now;
            string time = Units.Time(now, _s.ShowSeconds);
            _clock.Text = Vertical || ThicknessDip >= 40 ? time + "\n" + now.ToString("d") : time;
        }

        // ---------------- placement, work area, auto-hide, full screen ----------------

        public RECT BarRect()
        {
            var b = _monitor.Bounds;
            int t = ThicknessPx;
            return _s.Edge switch
            {
                "Top" => new RECT(b.Left, b.Top, b.Right, b.Top + t),
                "Left" => new RECT(b.Left, b.Top, b.Left + t, b.Bottom),
                "Right" => new RECT(b.Right - t, b.Top, b.Right, b.Bottom),
                _ => new RECT(b.Left, b.Bottom - t, b.Right, b.Bottom),
            };
        }

        RECT CollapsedRect()
        {
            var b = _monitor.Bounds;
            const int strip = 2;
            return _s.Edge switch
            {
                "Top" => new RECT(b.Left, b.Top, b.Right, b.Top + strip),
                "Left" => new RECT(b.Left, b.Top, b.Left + strip, b.Bottom),
                "Right" => new RECT(b.Right - strip, b.Top, b.Right, b.Bottom),
                _ => new RECT(b.Left, b.Bottom - strip, b.Right, b.Bottom),
            };
        }

        const int ABN_FULLSCREENAPP = 2;

        /// <summary>A bar hidden for a full-screen app never shows itself, whatever else asks it to move.</summary>
        protected override bool MayShow => !_fullscreenHidden;

        public void ShowBar()
        {
            // A bar that's (re)built while something is full screen here starts out hidden.
            if (_s.HideForFullscreen && TopWindowIsFullscreen(_monitor)) _fullscreenHidden = true;
            if (_reserveWithAppBar && !_s.AutoHide) RegisterAppBar();
            else PlaceAt(BarRect());

            // Maximized-only auto-hide starts out showing unless a maximized window is already over it.
            if (_s.AutoHide && !(_s.AutoHideWhenMaximized && !_covered)) { _collapsed = true; _root.Visibility = Visibility.Hidden; PlaceAt(CollapsedRect()); _autoHideTimer.Start(); }
            else { if (_s.AutoHide) _autoHideTimer.Start(); FadeIn(); }
        }

        void RegisterAppBar()
        {
            _appBarMessage = Win32.RegisterWindowMessage("MonitorDeck.AppBar");
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Hwnd, uCallbackMessage = _appBarMessage };
            AppBarMessage(Win32.ABM_NEW, ref abd);
            _appBarRegistered = true;
            SetAppBarPos();
        }

        /// <summary>
        /// App bar requests go straight to Windows' taskbar. (Our tray window shares the taskbar's window
        /// name so apps find it first; requests from our own bars routed through it never take effect.)
        /// </summary>
        UIntPtr AppBarMessage(uint msg, ref APPBARDATA abd)
        {
            var tray = _manager.Tray;
            tray?.StepAside();
            try { return Win32.SHAppBarMessage(msg, ref abd); }
            finally { tray?.BringToTop(); }
        }

        void SetAppBarPos() => SetAppBarPos(ThicknessPx);

        void SetAppBarPos(int t)
        {
            // A position notice queued just before this bar closed (bars closing during a rebuild notify
            // each other) must not touch the closed window or re-reserve its space.
            if (IsClosed || !_appBarRegistered) return;
            uint edge = _s.Edge switch { "Top" => 1u, "Left" => 0u, "Right" => 2u, _ => 3u };
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Hwnd, uEdge = edge, rc = _monitor.Bounds };
            void Fit()
            {
                switch (edge)
                {
                    case 1: abd.rc.Bottom = abd.rc.Top + t; break;
                    case 0: abd.rc.Right = abd.rc.Left + t; break;
                    case 2: abd.rc.Left = abd.rc.Right - t; break;
                    default: abd.rc.Top = abd.rc.Bottom - t; break;
                }
            }
            Fit();
            AppBarMessage(Win32.ABM_QUERYPOS, ref abd);
            Fit();
            AppBarMessage(Win32.ABM_SETPOS, ref abd);
            PlaceAt(abd.rc);
            _lastReserve = DateTime.Now;
            // Windows tends to pop its own taskbars back up when app bars change.
            _manager.ReHideWindowsTaskbars();
        }

        DateTime _lastReserve;

        /// <summary>
        /// Makes sure Windows really keeps this bar's strip free, so maximized windows stop at the bar.
        /// Windows sometimes recalculates the usable screen area a moment after the bar registered (for
        /// example while its own taskbar switches to auto-hide) and forgets the bar; this asks again.
        /// </summary>
        public void EnsureReserved()
        {
            if (!_appBarRegistered || _collapsed || _fullscreenHidden || _s.AutoHide) return;
            if ((DateTime.Now - _lastReserve).TotalSeconds < 2) return;
            var work = Monitors.FromHandle(_monitor.Handle).WorkArea;
            var bar = BarRect();
            bool free = _s.Edge switch
            {
                "Top" => work.Top >= bar.Bottom,
                "Left" => work.Left >= bar.Right,
                "Right" => work.Right <= bar.Left,
                _ => work.Bottom <= bar.Top,
            };
            if (free) return;
            // Windows ignores a request for the exact same strip, so ask for one pixel less first:
            // the change makes it recalculate the usable area with this bar included.
            SetAppBarPos(Math.Max(1, ThicknessPx - 1));
            SetAppBarPos();
        }

        protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_appBarMessage != 0 && msg == (int)_appBarMessage)
            {
                if (wParam.ToInt32() == Win32.ABN_POSCHANGED)
                    Dispatcher.BeginInvoke(new Action(SetAppBarPos), DispatcherPriority.Background);
                // Windows' own notice that an app went full screen (or stopped): react right away.
                else if (wParam.ToInt32() == ABN_FULLSCREENAPP)
                    Dispatcher.BeginInvoke(new Action(() => CheckFullscreen(Win32.GetForegroundWindow())), DispatcherPriority.Background);
                handled = true;
                return IntPtr.Zero;
            }
            return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
        }

        void Collapse()
        {
            _collapsed = true;
            SlideTo(BarRect(), CollapsedRect(), 220, () => _root.Visibility = Visibility.Hidden);
        }

        void Reveal()
        {
            _collapsed = false;
            _root.Visibility = Visibility.Visible;
            SlideTo(CollapsedRect(), BarRect(), 240, null);
        }

        EventHandler _slideTick;

        /// <summary>
        /// Grows or shrinks the bar from its screen edge like a drawer. The content keeps its full size and
        /// stays pinned to the inner side, so it looks like it slides in. (Moving the window instead could
        /// push it onto a neighbouring monitor.)
        /// </summary>
        void SlideTo(RECT from, RECT to, double ms, Action done)
        {
            if (_slideTick != null) { CompositionTarget.Rendering -= _slideTick; _slideTick = null; }
            _root.BeginAnimation(OpacityProperty, null);
            if (!Anim) { PlaceAt(to); ResetRootSize(); done?.Invoke(); return; }

            var full = BarRect();
            _root.Width = full.Width / Scale;
            _root.Height = full.Height / Scale;
            _root.HorizontalAlignment = _s.Edge == "Left" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _root.VerticalAlignment = _s.Edge == "Top" ? VerticalAlignment.Bottom : VerticalAlignment.Top;

            var clock = Stopwatch.StartNew();
            _slideTick = (s, e) =>
            {
                double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / ms);
                double p = 1 - Math.Pow(1 - t, 3); // ease out
                int L(int a, int b) => (int)Math.Round(a + (b - a) * p);
                PlaceAt(new RECT(L(from.Left, to.Left), L(from.Top, to.Top), L(from.Right, to.Right), L(from.Bottom, to.Bottom)));
                _root.Opacity = to.Width * to.Height > from.Width * from.Height ? 0.3 + 0.7 * p : 1 - 0.7 * p;
                if (t < 1) return;
                CompositionTarget.Rendering -= _slideTick;
                _slideTick = null;
                _root.Opacity = 1;
                ResetRootSize();
                done?.Invoke();
            };
            CompositionTarget.Rendering += _slideTick;
        }

        void ResetRootSize()
        {
            _root.Width = double.NaN;
            _root.Height = double.NaN;
            _root.HorizontalAlignment = HorizontalAlignment.Stretch;
            _root.VerticalAlignment = VerticalAlignment.Stretch;
        }

        /// <summary>Fades the whole bar in (first appearance, or after a full-screen app closes).</summary>
        void FadeIn()
        {
            if (!Anim) return;
            _root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = EaseOut });
            var tt = new TranslateTransform();
            _root.RenderTransform = tt;
            double off = 10;
            var a = new DoubleAnimation(_s.Edge switch { "Top" => -off, "Left" => -off, _ => off }, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = EaseOut };
            tt.BeginAnimation(Vertical ? TranslateTransform.XProperty : TranslateTransform.YProperty, a);
        }

        void AutoHideTick()
        {
            if (_fullscreenHidden) return;
            Win32.GetCursorPos(out var p);
            // Maximized-only auto-hide: with nothing maximized here the bar just stays.
            bool stay = _s.AutoHideWhenMaximized && !_covered;
            if (_collapsed)
            {
                if (stay) { Reveal(); return; }
                var strip = CollapsedRect();
                // Grow the trigger zone by a pixel so the very edge row always counts.
                if (p.X >= strip.Left - 1 && p.X <= strip.Right && p.Y >= strip.Top - 1 && p.Y <= strip.Bottom) Reveal();
                return;
            }
            var r = BarRect();
            bool inside = r.Contains(p.X, p.Y);
            if (stay || inside || _menuOpen || _manager.IsPreviewOpenFor(this)) { _leaveTicks = 0; return; }
            if (++_leaveTicks >= 6) { _leaveTicks = 0; Collapse(); }
        }

        /// <summary>Gets out of the way while a game or video is full screen on this monitor.</summary>
        /// <summary>True when the front-most window on a monitor covers the whole screen (game, video, F11).</summary>
        static bool TopWindowIsFullscreen(MonitorInfo m)
        {
            bool result = false;
            Win32.EnumWindows((h, l) =>
            {
                // Windows come in front-to-back order; skip anything that isn't a real, visible window on this screen.
                if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h) || WindowUtil.IsOwn(h) || WindowUtil.IsShell(h) || WindowUtil.IsCloaked(h)) return true;
                if (Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST) != m.Handle) return true;
                if (WindowUtil.IsFullscreen(h, m)) { result = true; return false; }
                // Small always-on-top windows (picture-in-picture, game and chat overlays) float over a full-screen
                // app without replacing it: look past them.
                if ((Win32.GetExStyle(h) & Win32.WS_EX_TOPMOST) != 0) return true;
                // A normal app window is in front, so nothing full screen is showing here.
                return !WindowUtil.IsAppWindow(h);
            }, IntPtr.Zero);
            return result;
        }

        public void CheckFullscreen(IntPtr fg)
        {
            // Look at the window that's on top on *this* monitor, not just the one you're using: a full-screen
            // video or game on this screen should keep the bar hidden while you work on another monitor.
            bool hide = _s.HideForFullscreen && TopWindowIsFullscreen(_monitor);

            if (hide && !_fullscreenHidden)
            {
                _fullscreenHidden = true;
                _manager.ClosePreview();
                Hide();
            }
            else if (!hide && _fullscreenHidden)
            {
                _fullscreenHidden = false;
                if (_collapsed) PlaceAt(CollapsedRect()); else { PlaceAt(BarRect()); FadeIn(); }
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            // Stop reacting to app bar notices; unregistering below sends some of its own.
            _appBarMessage = 0;
            if (_slideTick != null) { CompositionTarget.Rendering -= _slideTick; _slideTick = null; }
            _extrasTimer.Stop();
            _weatherTimer.Stop();
            _flyout?.Close();
            _clockTimer.Stop();
            _autoHideTimer.Stop();
            _statusTimer.Stop();
            _coverTimer.Stop();
            _dropHover.Stop();
            if (_trayFlyout != null) _trayFlyout.IsOpen = false;
            if (_appBarRegistered)
            {
                var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Hwnd };
                AppBarMessage(Win32.ABM_REMOVE, ref abd);
                _appBarRegistered = false;
            }
            base.OnClosed(e);
        }

        // ---------------- buttons ----------------

        public void RebuildPinned()
        {
            if (_dragging) { _refreshWaiting = true; return; } // redraw once the drag is done
            _pinned.Children.Clear();
            _pinnedState.Clear();
            // Grouped apps share one icon, which sits where the group's first app was pinned.
            var groups = IconGrouping.For(_s);
            var groupOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int g = 0; g < groups.Count; g++) foreach (var app in groups[g].Apps) groupOf.TryAdd(app, g);
            var placed = new HashSet<int>();
            foreach (var path in _s.PinnedApps.ToList())
            {
                try
                {
                    if (!groupOf.TryGetValue(path, out int g)) _pinned.Children.Add(MakePinned(path));
                    else if (placed.Add(g)) _pinned.Children.Add(MakeGroup(groups[g].Name, groups[g].Apps));
                }
                catch (Exception ex) { Log.Error(ex, "Pinned icon " + path); } // one bad icon shouldn't take the whole bar down
            }
            if (_lastWindows.Count > 0) Refresh(_lastWindows, _lastForeground); // put open windows back on their icons
        }

        /// <summary>What a group icon on the bar holds (its Tag), so dragging it keeps its apps together.</summary>
        sealed class PinGroupTag
        {
            public string Name;
            public List<string> Apps;
        }

        /// <summary>One icon for a group of pinned apps: a little grid of their icons. Clicking it pops out a bar with all of them.</summary>
        FrameworkElement MakeGroup(string name, List<string> apps)
        {
            double mini = Math.Round(9 * K);
            var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 2; i++) { grid.RowDefinitions.Add(new RowDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition()); }
            for (int i = 0; i < Math.Min(4, apps.Count); i++)
            {
                var src = Shell.Icon(apps[i], 32) ?? FileIcon(apps[i]);
                var img = new Image { Source = src, Width = mini, Height = mini, Margin = new Thickness(0.75) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                Grid.SetRow(img, i / 2); Grid.SetColumn(img, i % 2);
                grid.Children.Add(img);
            }
            var tile = new Border
            {
                Child = grid, CornerRadius = new CornerRadius(Math.Round(5 * K)), Padding = new Thickness(1.5),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
                Width = Math.Round(23 * K), Height = Math.Round(23 * K), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var brush = new SolidColorBrush(Colors.Transparent);
            var host = new Border
            {
                Width = Vertical ? double.NaN : Math.Round(42 * K),
                Height = Vertical ? Math.Round(40 * K) : double.NaN,
                Margin = Gap(),
                CornerRadius = new CornerRadius(6),
                ToolTip = $"{name} ({apps.Count} app{(apps.Count == 1 ? "" : "s")})",
                Tag = new PinGroupTag { Name = name, Apps = apps },
                Child = tile,
                Background = brush,
            };
            var st = new ScaleTransform(1, 1);
            host.RenderTransformOrigin = new Point(0.5, 0.5);
            host.RenderTransform = st;
            host.MouseEnter += (s, e) => FadeColor(brush, ColorOf(HoverBrush), 120);
            host.MouseLeave += (s, e) => { FadeColor(brush, Colors.Transparent, 220); AnimateScale(st, 1, 180, EaseOut); };
            host.PreviewMouseLeftButtonDown += (s, e) => AnimateScale(st, 0.9, 90, EaseOut);
            host.PreviewMouseLeftButtonUp += (s, e) => AnimateScale(st, 1, 260, Spring);
            host.MouseLeftButtonUp += (s, e) =>
            {
                _manager.ClosePreview();
                ToggleFlyout(host, () => new IconGroupFlyout(name, apps, a => Shell.Icon(a, 48) ?? FileIcon(a), a => AppName(a, null), OpenPinned, Vertical));
                e.Handled = true;
            };
            host.MouseRightButtonUp += (s, e) =>
            {
                _manager.ClosePreview();
                var menu = Menus.New(Menus.Header(null, name, "Icon group"));
                foreach (var app in apps)
                {
                    var a = app;
                    menu.Items.Add(Menus.Item(AppName(a, null), null, () => OpenPinned(a)));
                }
                menu.Items.Add(new Separator());
                menu.Items.Add(Menus.Item("Icon group settings", Menus.Settings, () => _manager.Engine.ShowSettings("PageTaskbars")));
                OpenMenu(menu, host);
                e.Handled = true;
            };
            EnableReorder(host, _pinned);
            return host;
        }

        /// <summary>Opens a pinned app from a group: switches to its window if it's already open, otherwise starts it.</summary>
        void OpenPinned(string path)
        {
            var wins = _lastWindows.Where(h => PinMatches(path, _manager.PathOf(h), h)).ToList();
            if (wins.Count > 0) ClickGroup(wins);
            else Launch(path);
        }

        FrameworkElement MakePinned(string path)
        {
            var icon = Shell.Icon(path, 32) ?? FileIcon(path);
            var content = new Grid();
            content.Children.Add(icon != null ? new Image { Source = icon, Width = Math.Round(20 * K), Height = Math.Round(20 * K) } : (UIElement)Glyph("", 16, TextBrush));
            var dot = new Ellipse { Width = 5, Height = 5, Fill = AccentBrush, Visibility = Visibility.Collapsed, Tag = "running" };
            PlaceIndicator(dot);
            content.Children.Add(dot);

            var host = new Border
            {
                Width = Vertical ? double.NaN : Math.Round(42 * K),
                Height = Vertical ? Math.Round(40 * K) : double.NaN,
                Margin = Gap(),
                CornerRadius = new CornerRadius(6),
                ToolTip = AppName(path, null),
                Tag = path,
                Child = content,
            };
            // A pinned app's open windows live on this icon (no separate button), like Windows 11.
            var state = new PinnedState { Brush = new SolidColorBrush(Colors.Transparent), Dot = dot };
            _pinnedState[host] = state;
            host.Background = state.Brush;
            var st = new ScaleTransform(1, 1);
            host.RenderTransformOrigin = new Point(0.5, 0.5);
            host.RenderTransform = st;
            host.MouseEnter += (s, e) =>
            {
                if (!state.Active && !state.Flashing) FadeColor(state.Brush, ColorOf(HoverBrush), 120);
                if (state.Windows.Count > 0) _manager.HoverEnter(this, host, state.Windows);
            };
            host.MouseLeave += (s, e) =>
            {
                FadeColor(state.Brush, state.RestColor, 220);
                AnimateScale(st, 1, 180, EaseOut);
                _manager.HoverLeave();
            };
            host.PreviewMouseLeftButtonDown += (s, e) => { _clicks = e.ClickCount; AnimateScale(st, 0.9, 90, EaseOut); };
            host.PreviewMouseLeftButtonUp += (s, e) => AnimateScale(st, 1, 260, Spring);
            host.MouseLeftButtonUp += (s, e) =>
            {
                _manager.ClosePreview();
                if (_clicks >= 2) { if (state.Windows.Count > 0) MinimizeGroup(state.Windows); } // double-click: minimize (never a second launch)
                else if (state.Windows.Count == 0) Launch(path);
                else ClickGroup(state.Windows); // switch to it, minimize it, or cycle through its windows
                e.Handled = true;
            };
            host.MouseDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                e.Handled = true;
                Launch(path); // middle-click opens another window, like Windows
            };
            host.MouseRightButtonUp += (s, e) =>
            {
                _manager.ClosePreview();
                if (state.Windows.Count > 0) { ShowItemMenu(state.Windows, host); e.Handled = true; return; }
                var menu = Menus.New(Menus.Header(FileIcon(path), AppName(path, null), "Pinned app"));
                AddJumpList(menu, path);
                menu.Items.Add(Menus.Item("Open", Menus.NewWindow, () => Launch(path)));
                menu.Items.Add(Menus.Item("Unpin from taskbar", Menus.Unpin, () => _manager.Unpin(path)));
                AddProfilePins(menu, path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shell.ResolveLink(path) : path);
                OpenMenu(menu, host);
                e.Handled = true;
            };
            EnableReorder(host, _pinned);
            return host;
        }

        // ---------------- hold and drag to reorder ----------------

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, TranslateTransform> Shifts = new();
        FrameworkElement _dragEl;
        StackPanel _dragPanel;
        Point _pressPt;
        bool _dragging, _refreshWaiting;
        int _dragFrom;
        double _grab;

        readonly System.Windows.Threading.DispatcherTimer _dragPoll = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(12) };
        DateTime _dragEndedAt;

        /// <summary>
        /// Lets an icon be held and dragged along the bar to a new spot. While the button is down the real cursor
        /// position is followed directly, so a preview popping up over the icon or a lost mouse event can't break it.
        /// </summary>
        void EnableReorder(FrameworkElement el, StackPanel panel)
        {
            el.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (_dragging) { EndDrag(); _dragEndedAt = DateTime.MinValue; } // clear anything left over from an earlier drag
                _dragEl = el;
                _dragPanel = panel;
                _pressPt = e.GetPosition(panel);
                if (!_dragPollHooked) { _dragPoll.Tick += (a, b) => PollDrag(); _dragPollHooked = true; }
                _dragPoll.Start();
            };
            el.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (_dragging && _dragEl == el) { EndDrag(); e.Handled = true; }
                // A drag is never also a click, even if the release was noticed by the poll first.
                else if ((DateTime.Now - _dragEndedAt).TotalMilliseconds < 500) e.Handled = true;
                else if (_dragEl == el) { _dragEl = null; _dragPoll.Stop(); }
            };
        }

        bool _dragPollHooked;

        /// <summary>Follows the mouse from the moment an icon is pressed until the button is let go.</summary>
        void PollDrag()
        {
            var el = _dragEl;
            if (el == null || _dragPanel == null || PresentationSource.FromVisual(_dragPanel) == null) { _dragPoll.Stop(); if (_dragging) EndDrag(); return; }
            bool down = (Win32.GetAsyncKeyState(Win32.GetSystemMetrics(23) != 0 ? 0x02 : 0x01) & 0x8000) != 0; // respects swapped mouse buttons
            if (!down)
            {
                _dragPoll.Stop();
                if (_dragging) EndDrag(); else _dragEl = null;
                return;
            }
            Win32.GetCursorPos(out var c);
            Point p;
            try { p = _dragPanel.PointFromScreen(new Point(c.X, c.Y)); } catch { return; }
            if (!_dragging)
            {
                if (Math.Abs(Along(p) - Along(_pressPt)) < 8 && Math.Abs(Across(p) - Across(_pressPt)) < 8) return;
                BeginDrag(el, _dragPanel);
            }
            DragTo(p);
        }

        double Along(Point p) => Vertical ? p.Y : p.X;
        double Across(Point p) => Vertical ? p.X : p.Y;
        double Along(Vector v) => Vertical ? v.Y : v.X;
        double SizeOf(FrameworkElement e) => Vertical ? e.ActualHeight + e.Margin.Top + e.Margin.Bottom : e.ActualWidth + e.Margin.Left + e.Margin.Right;
        double PosOf(FrameworkElement e) => Along(VisualTreeHelper.GetOffset(e)) - (Vertical ? e.Margin.Top : e.Margin.Left);

        /// <summary>A translate transform added next to whatever transform the icon already has (hover squish, entrance).</summary>
        TranslateTransform ShiftOf(FrameworkElement e)
        {
            if (Shifts.TryGetValue(e, out var tt)) return tt;
            tt = new TranslateTransform();
            var group = new TransformGroup();
            if (e.RenderTransform != null && e.RenderTransform != Transform.Identity) group.Children.Add(e.RenderTransform);
            group.Children.Add(tt);
            e.RenderTransform = group;
            Shifts.Add(e, tt);
            return tt;
        }

        void SetShift(FrameworkElement e, double value, double fromMs = 0)
        {
            var tt = ShiftOf(e);
            var prop = Vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty;
            if (fromMs > 0 && Anim) tt.BeginAnimation(prop, new DoubleAnimation(value, 0, TimeSpan.FromMilliseconds(fromMs)) { EasingFunction = EaseOut });
            else { tt.BeginAnimation(prop, null); tt.SetValue(prop, value); }
        }

        void BeginDrag(FrameworkElement el, StackPanel panel)
        {
            _dragging = true;
            _dragFrom = panel.Children.IndexOf(el);
            _manager.ClosePreview();
            _manager.HoverLeave();
            _grab = Along(_pressPt) - PosOf(el);
            Panel.SetZIndex(el, 100);
            el.CaptureMouse();
            // Lift it a little so it's clear what's moving.
            var scale = (el.RenderTransform as TransformGroup)?.Children.OfType<ScaleTransform>().FirstOrDefault() ?? el.RenderTransform as ScaleTransform;
            ShiftOf(el);
            if (scale != null) AnimateScale(scale, 1.12, 120, EaseOut);
            el.Opacity = 0.92;
        }

        void DragTo(Point p)
        {
            var el = _dragEl;
            var kids = _dragPanel.Children;
            // Keep it inside its own group of icons.
            double first = kids.Count > 0 ? PosOf((FrameworkElement)kids[0]) : 0;
            double last = kids.Count > 0 ? PosOf((FrameworkElement)kids[kids.Count - 1]) : 0;
            double want = Math.Clamp(Along(p) - _grab, first, last);
            SetShift(el, want - PosOf(el));

            // Slide past a neighbor once the dragged icon's middle crosses the neighbor's middle.
            double mid = want + SizeOf(el) / 2;
            int i = kids.IndexOf(el);
            if (i < 0) return;
            if (i > 0 && kids[i - 1] is FrameworkElement prev && mid < PosOf(prev) + SizeOf(prev) / 2) MoveNeighbor(prev, i - 1, i);
            else if (i < kids.Count - 1 && kids[i + 1] is FrameworkElement next && mid > PosOf(next) + SizeOf(next) / 2) MoveNeighbor(next, i + 1, i);
            else return;
            // The dragged icon's layout spot moved; keep it under the mouse.
            SetShift(el, want - PosOf(el));
        }

        /// <summary>Moves the neighbor (never the dragged icon, which would lose the mouse) to the other side, gliding it there.</summary>
        void MoveNeighbor(FrameworkElement other, int from, int to)
        {
            double before = PosOf(other);
            _dragPanel.Children.RemoveAt(from);
            _dragPanel.Children.Insert(to, other);
            _dragPanel.UpdateLayout();
            SetShift(other, before - PosOf(other), 180);
        }

        void EndDrag()
        {
            var el = _dragEl;
            var panel = _dragPanel;
            _dragging = false;
            _dragEl = null;
            _dragPoll.Stop();
            _dragEndedAt = DateTime.Now;
            if (el == null || panel == null) return;
            if (el.IsMouseCaptured) el.ReleaseMouseCapture();
            el.Opacity = 1;
            var scale = (el.RenderTransform as TransformGroup)?.Children.OfType<ScaleTransform>().FirstOrDefault();
            if (scale != null) AnimateScale(scale, 1, 220, Spring);
            var tt = ShiftOf(el);
            double now = Vertical ? tt.Y : tt.X;
            SetShift(el, now, 200); // settle into its new spot
            Panel.SetZIndex(el, 0);

            bool moved = panel.Children.IndexOf(el) != _dragFrom;
            bool waiting = _refreshWaiting;
            _refreshWaiting = false;
            // Save after the settle animation so the rebuild doesn't cut it short.
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Anim ? 220 : 1) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (moved && panel == _pinned)
                    _manager.ReorderPins(_pinned.Children.OfType<FrameworkElement>()
                        .SelectMany(b => b.Tag is PinGroupTag g ? g.Apps : b.Tag is string p ? new List<string> { p } : new List<string>()).ToList());
                else if (moved && panel == _items)
                    _manager.ReorderWindows(_items.Children.OfType<FrameworkElement>().SelectMany(b => b.Tag as List<IntPtr> ?? new List<IntPtr>()).ToList());
                else if (waiting)
                    _manager.RefreshAll();
            };
            t.Start();
        }

        /// <summary>What a pinned icon is showing right now: its open windows and whether one is in front.</summary>
        sealed class PinnedState
        {
            public List<IntPtr> Windows = new List<IntPtr>();
            public SolidColorBrush Brush;
            public Ellipse Dot;
            public bool Active, Flashing;
            public Color RestColor => Flashing ? ColorOf(FlashBrush) : Active ? ColorOf(ActiveBrush) : Colors.Transparent;
        }

        readonly Dictionary<Border, PinnedState> _pinnedState = new Dictionary<Border, PinnedState>();

        void PlaceIndicator(FrameworkElement dot)
        {
            switch (_s.Edge)
            {
                case "Top": dot.VerticalAlignment = VerticalAlignment.Top; dot.HorizontalAlignment = HorizontalAlignment.Center; break;
                case "Left": dot.HorizontalAlignment = HorizontalAlignment.Left; dot.VerticalAlignment = VerticalAlignment.Center; break;
                case "Right": dot.HorizontalAlignment = HorizontalAlignment.Right; dot.VerticalAlignment = VerticalAlignment.Center; break;
                default: dot.VerticalAlignment = VerticalAlignment.Bottom; dot.HorizontalAlignment = HorizontalAlignment.Center; break;
            }
            dot.Margin = new Thickness(1);
        }

        static bool SamePath(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static readonly Dictionary<string, string> LinkTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Does a pinned item (a program, or a shortcut) belong to the window running this program?
        /// Shortcuts match their target, or, for launcher-style shortcuts (Discord's Update.exe, File
        /// Explorer), a program with the shortcut's name.
        /// </summary>
        static bool PinMatches(string pin, string exePath, IntPtr hwnd = default)
        {
            if (string.IsNullOrEmpty(pin) || string.IsNullOrEmpty(exePath)) return false;
            if (SamePath(pin, exePath)) return true;
            if (!pin.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return false;
            if (!LinkTargets.TryGetValue(pin, out var target)) LinkTargets[pin] = target = Shell.ResolveLink(pin) ?? "";
            // A browser profile pin only takes that profile's windows.
            if (BrowserProfiles.ProfileOfLink(pin) is string profile)
                return hwnd != IntPtr.Zero && SamePath(target, exePath) && BrowserProfiles.WindowIsProfile(hwnd, profile);
            string exeName = System.IO.Path.GetFileNameWithoutExtension(exePath);
            string linkName = System.IO.Path.GetFileNameWithoutExtension(pin);
            if (SamePath(target, exePath))
                // Web apps share the browser's program; only call it a match when the names agree too.
                return !target.EndsWith("chrome_proxy.exe", StringComparison.OrdinalIgnoreCase) && !target.EndsWith("msedge_proxy.exe", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(linkName, exeName, StringComparison.OrdinalIgnoreCase)) return true;
            return string.IsNullOrEmpty(target) && linkName == "File Explorer" && string.Equals(exeName, "explorer", StringComparison.OrdinalIgnoreCase);
        }

        static void Launch(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex, "Launch " + path); }
        }

        /// <summary>Does this bar show a button for the window (setting: all taskbars, main + where open, or only where open)?</summary>
        bool ShowsWindow(IntPtr h)
        {
            bool here = Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST) == _monitor.Handle;
            return _s.WindowsOn switch
            {
                "Only the taskbar where it's open" => here,
                "Main taskbar and the one where it's open" => here || _monitor.IsPrimary,
                _ => true,
            };
        }

        /// <summary>Where the button for a window is on screen (pixels), or null if this bar doesn't show it.</summary>
        public RECT? IconRectFor(IntPtr h)
        {
            foreach (var host in _pinned.Children.OfType<Border>())
                if (_pinnedState.TryGetValue(host, out var st) && st.Windows.Contains(h) && host.IsVisible) return RectOf(host);
            foreach (var item in _items.Children.OfType<FrameworkElement>())
                if (item.Tag is List<IntPtr> g && g.Contains(h) && item.IsVisible) return RectOf(item);
            return null;
        }

        public void Refresh(List<IntPtr> windows, IntPtr fg)
        {
            if (_dragging) { _refreshWaiting = true; return; } // redraw once the drag is done
            var mine = windows.Where(ShowsWindow).ToList();
            // Remember what was there before, so only real changes animate.
            var before = new HashSet<IntPtr>(_lastWindows);
            var prevFg = _lastForeground;
            bool firstFill = !_filledOnce;
            _filledOnce = true;
            _lastWindows = mine;
            _lastForeground = fg;
            _items.Children.Clear();

            // Windows of pinned apps go on their pinned icon instead of getting their own button.
            var claimed = new HashSet<IntPtr>();
            // Browser profile pins go first, so a plain Chrome pin only gets the windows no profile pin claimed.
            foreach (var host in _pinned.Children.OfType<Border>().OrderBy(b => BrowserProfiles.ProfileOfLink(b.Tag as string) == null ? 1 : 0))
            {
                if (!_pinnedState.TryGetValue(host, out var state)) continue;
                var path = host.Tag as string;
                state.Windows = mine.Where(h => !claimed.Contains(h) && PinMatches(path, _manager.PathOf(h), h)).ToList();
                foreach (var h in state.Windows) claimed.Add(h);
                bool active = state.Windows.Contains(fg), flashing = state.Windows.Any(_manager.Flashing.Contains);
                bool changed = active != state.Active || flashing != state.Flashing;
                state.Active = active;
                state.Flashing = flashing;
                if (changed && !host.IsMouseOver) FadeColor(state.Brush, state.RestColor, 220);
                state.Dot.Visibility = state.Windows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                state.Dot.Fill = active ? AccentBrush : DimBrush;
                state.Dot.Width = active ? 14 : 5;
                if (Vertical) { state.Dot.Width = 5; state.Dot.Height = active ? 14 : 5; }
                host.ToolTip = _s.ShowPreviews && state.Windows.Count > 0 ? null : AppName(path, null);
            }

            var unpinned = mine.Where(h => !claimed.Contains(h)).ToList();
            IEnumerable<List<IntPtr>> groups = _s.GroupByApp
                ? unpinned.GroupBy(h => WindowUtil.GetProcessName(h)).Select(g => g.ToList())
                : unpinned.Select(h => new List<IntPtr> { h });
            foreach (var g in groups)
            {
                var item = MakeItem(g, fg, prevFg);
                _items.Children.Add(item);
                if (!firstFill && !g.Any(before.Contains)) PlayEntrance(item);
            }

            if (IconCache.Count > 400) IconCache.Clear();
        }

        bool _filledOnce;

        FrameworkElement MakeItem(List<IntPtr> group, IntPtr fg, IntPtr prevFg)
        {
            var h = group[0];
            bool active = group.Contains(fg);
            bool wasActive = group.Contains(prevFg);
            bool flashing = group.Any(_manager.Flashing.Contains);
            bool allMinimized = group.All(Win32.IsIconic);
            string title = group.Count > 1 ? $"{WindowUtil.GetProcessName(h)}" : WindowUtil.GetTitle(h);

            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center, LastChildFill = true };
            var icon = GetIcon(h);
            var iconEl = icon != null ? new Image { Source = icon, Width = Math.Round(18 * K), Height = Math.Round(18 * K) } : (FrameworkElement)Glyph("", 14, TextBrush);
            if (_s.IconsOnly)
            {
                var g = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                g.Children.Add(iconEl);
                if (group.Count > 1)
                    g.Children.Add(new Border
                    {
                        Background = AccentBrush, CornerRadius = new CornerRadius(6), MinWidth = 12, Height = 12,
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -8, -6),
                        Child = new TextBlock { Text = group.Count.ToString(), FontSize = 9, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) },
                    });
                row.Children.Add(g);
            }
            else
            {
                iconEl.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(iconEl, Dock.Left);
                row.Children.Add(iconEl);
                if (group.Count > 1)
                {
                    var count = new TextBlock { Text = group.Count.ToString(), Foreground = DimBrush, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(count, Dock.Right);
                    row.Children.Add(count);
                }
                row.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            }

            var grid = new Grid();
            grid.Children.Add(row);
            var indicator = new Border
            {
                Background = active ? AccentBrush : DimBrush,
                CornerRadius = new CornerRadius(1.5),
                Visibility = allMinimized && !active ? Visibility.Collapsed : Visibility.Visible,
            };
            // The underline stretches out when a window becomes active and shrinks back when it isn't.
            double lenNow = active ? 18 : 8, lenBefore = wasActive ? 18 : 8;
            var lenProp = Vertical ? HeightProperty : WidthProperty;
            if (Vertical) indicator.Width = 3; else indicator.Height = 3;
            indicator.SetValue(lenProp, lenNow);
            if (Anim && lenNow != lenBefore)
                indicator.BeginAnimation(lenProp, new DoubleAnimation(lenBefore, lenNow, TimeSpan.FromMilliseconds(260)) { EasingFunction = EaseOut });
            PlaceIndicator(indicator);
            grid.Children.Add(indicator);

            var item = new Border
            {
                Margin = Gap(),
                Padding = _s.IconsOnly ? new Thickness(0) : new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(6),
                Opacity = allMinimized ? 0.7 : 1,
                Child = grid,
            };
            var rest = flashing ? ColorOf(FlashBrush) : active ? ColorOf(ActiveBrush) : Colors.Transparent;
            Color? from = wasActive != active && !flashing ? ColorOf(wasActive ? ActiveBrush : Brushes.Transparent) : (Color?)null;
            Hoverable(item, rest, hover: !flashing && !active, startFrom: from);
            if (Vertical) { item.Height = Math.Round((_s.IconsOnly ? 42 : 36) * K); }
            else { item.Width = _s.IconsOnly ? Math.Round(44 * K) : Math.Clamp(_s.ButtonWidth, 100, 400); }
            if (!_s.ShowPreviews) item.ToolTip = title;

            item.MouseEnter += (s, e) => _manager.HoverEnter(this, item, group);
            item.MouseLeave += (s, e) => _manager.HoverLeave();
            item.PreviewMouseLeftButtonDown += (s, e) => _clicks = e.ClickCount;
            item.MouseLeftButtonUp += (s, e) =>
            {
                _manager.ClosePreview();
                if (_clicks >= 2) MinimizeGroup(group); // double-click: minimize its window(s)
                else ClickGroup(group);
                e.Handled = true;
            };
            item.MouseDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                e.Handled = true;
                switch (_s.MiddleClick)
                {
                    case "Close window": foreach (var w in group) WindowOps.Close(w); break;
                    case "Open new window": var p = _manager.PathOf(h); if (!string.IsNullOrEmpty(p)) Launch(p); break;
                    case "Nothing": break;
                    default: _manager.Engine.RunAction("win.next-monitor", null, h); break;
                }
            };
            item.MouseRightButtonUp += (s, e) => { _manager.ClosePreview(); ShowItemMenu(group, item); e.Handled = true; };
            item.Tag = group;
            EnableReorder(item, _items);
            return item;
        }

        /// <summary>
        /// One click toggles: a window you can see minimizes, a minimized one opens again. (A window that's hidden
        /// behind others comes to the front instead, so there's still a way to bring a covered window forward.)
        /// "You can see it" doesn't depend on which window has the keyboard: clicking the taskbar or using another
        /// monitor doesn't stop the next click from minimizing it.
        /// </summary>
        void ClickGroup(List<IntPtr> group)
        {
            var fg = Win32.GetForegroundWindow();
            var open = group.Where(w => !Win32.IsIconic(w)).ToList();
            if (group.Count == 1)
            {
                var h = group[0];
                if (Win32.IsIconic(h)) ActivateAnimated(h);
                else if (h == fg || IsInFront(h)) Win32.ShowWindow(h, Win32.SW_MINIMIZE);
                else WindowUtil.Activate(h);
                return;
            }
            // Several windows of one app: all minimized → open them again; one showing → minimize them all;
            // all open but covered → bring them forward.
            if (open.Count == 0) { foreach (var w in group.AsEnumerable().Reverse()) ActivateAnimated(w); return; }
            if (open.Any(w => w == fg || IsInFront(w))) { foreach (var w in open) Win32.ShowWindow(w, Win32.SW_MINIMIZE); return; }
            foreach (var w in open.AsEnumerable().Reverse()) WindowUtil.Activate(w);
        }

        /// <summary>
        /// Is this window the front-most app window where it is on screen (nothing else covering it)? Always-on-top
        /// windows (overlays, picture-in-picture) and MonitorDeck's own windows don't count as covering it.
        /// </summary>
        static bool IsInFront(IntPtr target)
        {
            if (!Win32.GetWindowRect(target, out var t)) return false;
            bool inFront = false;
            Win32.EnumWindows((h, l) =>
            {
                if (h == target) { inFront = true; return false; }
                if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h) || WindowUtil.IsOwn(h) || WindowUtil.IsCloaked(h) || WindowUtil.IsShell(h)) return true;
                if ((Win32.GetExStyle(h) & Win32.WS_EX_TOPMOST) != 0 || !WindowUtil.IsAppWindow(h)) return true;
                Win32.GetWindowRect(h, out var r);
                // Overlapping by a real amount (not just touching edges or invisible borders) means it's covered.
                int w = Math.Min(r.Right, t.Right) - Math.Max(r.Left, t.Left), hgt = Math.Min(r.Bottom, t.Bottom) - Math.Max(r.Top, t.Top);
                if (w > 40 && hgt > 40) { inFront = false; return false; }
                return true;
            }, IntPtr.Zero);
            return inFront;
        }

        int _clicks; // click count of the last press on a button (2 = double-click)

        /// <summary>
        /// Double-click on a button: minimize its window(s). The first click of the double-click may already have
        /// started bringing a minimized window back; that's called off so it ends up minimized either way.
        /// </summary>
        void MinimizeGroup(List<IntPtr> group)
        {
            foreach (var w in group)
            {
                _manager.Engine.MinimizeFx?.CancelRestore(w);
                if (!Win32.IsIconic(w)) Win32.ShowWindow(w, Win32.SW_MINIMIZE);
            }
        }

        /// <summary>Brings a window forward; a minimized one flies out of its button first (if a minimize animation is on).</summary>
        void ActivateAnimated(IntPtr h)
        {
            if (Win32.IsIconic(h) && _manager.Engine.MinimizeFx?.AnimateRestore(h) == true) { SettleAnimations(); return; }
            WindowUtil.Activate(h);
        }

        void ShowItemMenu(List<IntPtr> group, FrameworkElement anchor)
        {
            var h = group[0];
            var path = _manager.PathOf(h);
            string subtitle = group.Count > 1 ? $"{group.Count} windows" : WindowUtil.GetTitle(h);
            var menu = Menus.New(Menus.Header(GetIcon(h), AppName(path, h), subtitle));
            if (group.Count > 1)
            {
                foreach (var w in group)
                {
                    var target = w;
                    menu.Items.Add(Menus.WithImage(WindowUtil.GetTitle(w), GetIcon(w), () => WindowUtil.Activate(target)));
                }
                menu.Items.Add(Menus.Line());
            }
            menu.Items.Add(Menus.Item("Move to next monitor", Menus.Monitor, () => { foreach (var w in group) _manager.Engine.RunAction("win.next-monitor", null, w); }));
            if (group.Count == 1)
            {
                bool zoomed = Win32.IsZoomed(h);
                menu.Items.Add(Menus.Item(zoomed ? "Restore" : "Maximize", zoomed ? Menus.Restore : Menus.Maximize, () => WindowOps.ToggleMaximize(h)));
                menu.Items.Add(Menus.Item("Minimize", Menus.Minimize, () => WindowOps.Minimize(h)));
                menu.Items.Add(Menus.Toggle("Keep on top", Menus.Pin, WindowOps.IsTopmost(h), () => WindowOps.ToggleTopmost(h)));
            }
            if (!string.IsNullOrEmpty(path))
            {
                // For a browser window, pin and open its own profile.
                var profile = BrowserProfiles.ForWindow(h, path);
                var pinnedAs = _s.PinnedApps.Where(p => BrowserProfiles.ProfileOfLink(p) != null).FirstOrDefault(p => PinMatches(p, path, h))
                    ?? (profile == null ? _s.PinnedApps.FirstOrDefault(p => PinMatches(p, path, h)) : null);
                bool pinned = pinnedAs != null;
                menu.Items.Add(Menus.Line());
                AddJumpList(menu, path);
                menu.Items.Add(Menus.Item("Open new window", Menus.NewWindow, () => { if (profile != null) BrowserProfiles.Open(profile); else Launch(path); }));
                menu.Items.Add(Menus.Item(pinned ? "Unpin from taskbar" : profile != null ? $"Pin \"{profile.Name}\" to taskbar" : "Pin to taskbar", pinned ? Menus.Unpin : Menus.Pinned,
                    () => { if (pinned) _manager.Unpin(pinnedAs); else _manager.Pin(profile != null ? BrowserProfiles.CreatePin(profile) : path); }));
                AddProfilePins(menu, path);
            }
            menu.Items.Add(Menus.Line());
            menu.Items.Add(Menus.Danger(group.Count > 1 ? "Close all windows" : "Close window", Menus.Close, () => { foreach (var w in group) WindowOps.Close(w); }));
            OpenMenu(menu, anchor);
        }

        /// <summary>For browsers: a submenu to pin any of its profiles as its own taskbar icon.</summary>
        void AddProfilePins(ContextMenu menu, string exePath)
        {
            if (!BrowserProfiles.IsBrowser(exePath)) return;
            var profiles = BrowserProfiles.ForExe(exePath);
            if (profiles.Count < 2) return;
            var pinnedDirs = _s.PinnedApps.Select(BrowserProfiles.ProfileOfLink).Where(d => d != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sub = Menus.Submenu("Pin a profile", Menus.Pinned);
            foreach (var p in profiles)
            {
                var prof = p;
                bool already = pinnedDirs.Contains(p.Dir);
                var item = Menus.Item(p.Label, already ? Menus.Pinned : null, () => _manager.Pin(BrowserProfiles.CreatePin(prof)));
                item.IsEnabled = !already;
                sub.Items.Add(item);
            }
            menu.Items.Add(sub);
        }

        void OpenMenu(ContextMenu menu, UIElement anchor)
        {
            menu.PlacementTarget = anchor;
            menu.Placement = _s.Edge switch
            {
                "Top" => PlacementMode.Bottom,
                "Left" => PlacementMode.Right,
                "Right" => PlacementMode.Left,
                _ => PlacementMode.Top,
            };
            if (PopupToggle.JustClosed(anchor)) return; // clicking the same button again closes its menu
            _menuOpen = true;
            menu.Closed += (s, e) => { _menuOpen = false; PopupToggle.Closed(anchor); };
            menu.IsOpen = true;
        }

        void ToggleDesktop()
        {
            if (_desktopRestore.Count > 0)
            {
                foreach (var h in _desktopRestore.AsEnumerable().Reverse())
                    if (Win32.IsWindow(h) && Win32.IsIconic(h)) Win32.ShowWindow(h, Win32.SW_SHOWNOACTIVATE);
                _desktopRestore.Clear();
                return;
            }
            foreach (var h in WindowUtil.GetAppWindows(false))
            {
                if (Win32.IsIconic(h) || Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST) != _monitor.Handle) continue;
                _desktopRestore.Add(h);
                Win32.ShowWindow(h, Win32.SW_SHOWMINNOACTIVE);
            }
        }

        /// <summary>Adds the app's recently opened files to its menu (when jump lists are on).</summary>
        void AddJumpList(ContextMenu menu, string exePath)
        {
            if (!_s.JumpLists) return;
            var recent = Shell.RecentFor(exePath, 6);
            if (recent.Count == 0) return;
            var head = new MenuItem { Header = "Recent", IsEnabled = false, Tag = "" };
            menu.Items.Add(head);
            foreach (var r in recent)
            {
                var item = r;
                menu.Items.Add(Menus.WithImage(item.Name, Shell.Icon(item.Target, 16), () => Shell.Open(item.Target)));
            }
            menu.Items.Add(Menus.Line());
        }

        /// <summary>The app's friendly name (its file description), falling back to the exe or window title.</summary>
        static string AppName(string path, IntPtr? h)
        {
            try
            {
                if (!string.IsNullOrEmpty(path))
                {
                    var desc = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
                    return System.IO.Path.GetFileNameWithoutExtension(path);
                }
            }
            catch { }
            return h is IntPtr w ? WindowUtil.GetTitle(w) : "App";
        }

        static ImageSource GetIcon(IntPtr h)
        {
            if (IconCache.TryGetValue(h, out var cached)) return cached;
            ImageSource source = null;
            try
            {
                var hicon = WindowUtil.GetIconHandle(h);
                if (hicon != IntPtr.Zero)
                {
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(hicon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    source = bmp;
                }
            }
            catch { }
            if (source == null)
            {
                // Fall back to the program file's icon.
                var path = WindowUtil.GetProcessPath(h);
                if (!string.IsNullOrEmpty(path)) source = FileIcon(path);
            }
            IconCache[h] = source;
            return source;
        }

        internal static ImageSource FileIcon(string path)
        {
            if (FileIconCache.TryGetValue(path, out var cached)) return cached;
            ImageSource source = null;
            try
            {
                if (File.Exists(path))
                {
                    using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                    if (icon != null)
                    {
                        var bmp = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        bmp.Freeze();
                        source = bmp;
                    }
                }
            }
            catch { }
            FileIconCache[path] = source;
            return source;
        }
    }

    /// <summary>Live window previews shown when hovering a taskbar button.</summary>
    public sealed class PreviewPopup : PixelWindow
    {
        const double CellW = 220, CellH = 130, Header = 30, Pad = 8;
        readonly TaskbarManager _manager;
        readonly StackPanel _cells = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Pad / 2) };
        readonly List<IntPtr> _thumbs = new List<IntPtr>();
        readonly List<(FrameworkElement Slot, IntPtr Window)> _slots = new List<(FrameworkElement, IntPtr)>();

        public TaskbarWindow Owner { get; private set; }

        public PreviewPopup(TaskbarManager manager)
        {
            _manager = manager;
            Title = "MonitorDeck preview";
            Topmost = true;
            Background = new SolidColorBrush(Color.FromRgb(0x24, 0x27, 0x31));
            Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF8));
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 12;
            Content = _cells;
            MouseEnter += (s, e) => _manager.PreviewEnter();
            MouseLeave += (s, e) => _manager.PreviewLeave();
            CreateHandle(0);
            Theme.SetCorners(Hwnd, 2);
        }

        public void ShowFor(TaskbarWindow bar, FrameworkElement anchor, List<IntPtr> windows)
        {
            ClearThumbs();
            Owner = bar;
            _cells.Children.Clear();
            _slots.Clear();
            if (windows.Count == 0) { HideNow(); return; }

            foreach (var w in windows)
            {
                var target = w;
                var close = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0), Cursor = Cursors.Hand, ToolTip = "Close" };
                close.MouseLeftButtonUp += (s, e) => { WindowOps.Close(target); _manager.ClosePreview(); e.Handled = true; };
                var header = new DockPanel { Height = Header - 6, Margin = new Thickness(6, 2, 6, 0) };
                DockPanel.SetDock(close, Dock.Right);
                header.Children.Add(close);
                header.Children.Add(new TextBlock { Text = WindowUtil.GetTitle(w), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

                var slot = new Border { Width = CellW, Height = CellH, Margin = new Thickness(4, 2, 4, 6) };
                var cell = new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(Pad / 2), Background = Brushes.Transparent, Cursor = Cursors.Hand };
                var stack = new StackPanel();
                stack.Children.Add(header);
                stack.Children.Add(slot);
                cell.Child = stack;
                cell.MouseEnter += (s, e) => cell.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                cell.MouseLeave += (s, e) => cell.Background = Brushes.Transparent;
                cell.MouseLeftButtonUp += (s, e) => { _manager.ClosePreview(); WindowUtil.Activate(target); };
                _cells.Children.Add(cell);
                _slots.Add((slot, w));
            }

            double scale = Win32.ScaleForMonitor(bar.Monitor.Handle);
            int pw = (int)Math.Round((windows.Count * (CellW + 8 + Pad) + Pad) * scale);
            int ph = (int)Math.Round((CellH + Header + 8 + Pad * 2) * scale);
            var a = anchor.PointToScreen(new Point(0, 0));
            int ax = (int)a.X, ay = (int)a.Y;
            int aw = (int)Math.Round(anchor.ActualWidth * scale), ah = (int)Math.Round(anchor.ActualHeight * scale);
            int gap = (int)Math.Round(8 * scale);
            var mb = bar.Monitor.Bounds;
            int x, y;
            switch (bar.Edge)
            {
                case "Top": x = ax + aw / 2 - pw / 2; y = ay + ah + gap; break;
                case "Left": x = ax + aw + gap; y = ay + ah / 2 - ph / 2; break;
                case "Right": x = ax - pw - gap; y = ay + ah / 2 - ph / 2; break;
                default: x = ax + aw / 2 - pw / 2; y = ay - ph - gap; break;
            }
            x = Math.Clamp(x, mb.Left + gap, Math.Max(mb.Left + gap, mb.Right - pw - gap));
            y = Math.Clamp(y, mb.Top + gap, Math.Max(mb.Top + gap, mb.Bottom - ph - gap));
            PlaceAt(RECT.FromXYWH(x, y, pw, ph));

            // Thumbnails are positioned once WPF has laid out the slots.
            Dispatcher.BeginInvoke(new Action(RegisterThumbs), DispatcherPriority.Loaded);
        }

        void RegisterThumbs()
        {
            ClearThumbs();
            if (!IsVisible) return;
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            foreach (var (slot, window) in _slots)
            {
                if (!Win32.IsWindow(window)) continue;
                if (Win32.DwmRegisterThumbnail(Hwnd, window, out var thumb) != 0) continue;
                _thumbs.Add(thumb);
                Win32.DwmQueryThumbnailSourceSize(thumb, out var src);
                var p = slot.TransformToAncestor(this).Transform(new Point(0, 0));
                double sw = slot.ActualWidth * scale, sh = slot.ActualHeight * scale;
                double fit = src.x > 0 && src.y > 0 ? Math.Min(sw / src.x, sh / src.y) : 1;
                double tw = src.x > 0 ? src.x * fit : sw, th = src.y > 0 ? src.y * fit : sh;
                int left = (int)Math.Round(p.X * scale + (sw - tw) / 2), top = (int)Math.Round(p.Y * scale + (sh - th) / 2);
                var props = new DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = Win32.DWM_TNP_RECTDESTINATION | Win32.DWM_TNP_VISIBLE | Win32.DWM_TNP_OPACITY | Win32.DWM_TNP_SOURCECLIENTAREAONLY,
                    rcDestination = new RECT(left, top, left + (int)Math.Round(tw), top + (int)Math.Round(th)),
                    opacity = 255,
                    fVisible = true,
                    fSourceClientAreaOnly = false,
                };
                Win32.DwmUpdateThumbnailProperties(thumb, ref props);
            }
        }

        void ClearThumbs()
        {
            foreach (var t in _thumbs) Win32.DwmUnregisterThumbnail(t);
            _thumbs.Clear();
        }

        public void HideNow()
        {
            ClearThumbs();
            if (IsVisible) Hide();
        }
    }

    /// <summary>The icon that follows the mouse while a tray icon is being dragged. Clicks pass through it.</summary>
    sealed class TrayDragGhost : PixelWindow
    {
        const int SizePx = 44;
        readonly Border _tile;

        public TrayDragGhost(ImageSource icon)
        {
            AllowsTransparency = true;
            Topmost = true;
            Background = Brushes.Transparent;
            _tile = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x26, 0x2A, 0x36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0x9E, 0xFF)),
                BorderThickness = new Thickness(1.5),
                Child = new Image { Source = icon, Width = 20, Height = 20 },
            };
            Content = new Viewbox { Child = _tile };
            CreateHandle(0x20 /* WS_EX_TRANSPARENT: clicks go through */);
        }

        /// <summary>Dimmed when letting go here would do nothing.</summary>
        public bool Accepting { set => _tile.Opacity = value ? 1 : 0.55; }

        public void MoveTo(int x, int y) => PlaceAt(new RECT(x - SizePx / 2, y - SizePx / 2, x + SizePx / 2, y + SizePx / 2));
    }
}
