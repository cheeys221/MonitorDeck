using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Clipboard history: everything you copy (text), with search and pins. Open it with the hotkey, pick an
    /// item and it's pasted into the app you were using. History stays in memory unless "Remember" is on.
    /// </summary>
    public sealed class ClipboardManager : IDisposable
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr h);

        readonly Engine _e;
        HwndSource _window;
        ClipboardSettings _s;
        bool _ignoreNext;
        public List<string> History { get; } = new List<string>();
        static string SaveFile => Path.Combine(AppPaths.DataDir, "clipboard-history.json");

        public ClipboardManager(Engine e) { _e = e; }

        public void Configure(ClipboardSettings s)
        {
            _s = s;
            if (s.Enabled && _window == null)
            {
                var p = new HwndSourceParameters("MonitorDeck.ClipboardManager") { Width = 0, Height = 0, ParentWindow = new IntPtr(-3) };
                _window = new HwndSource(p);
                _window.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) => { if (msg == 0x031D) OnChanged(); return IntPtr.Zero; });
                AddClipboardFormatListener(_window.Handle);
                if (s.Remember) Load();
            }
            else if (!s.Enabled && _window != null) Dispose();
            if (!s.Remember) try { File.Delete(SaveFile); } catch { }
        }

        void OnChanged()
        {
            if (_ignoreNext) { _ignoreNext = false; return; }
            try
            {
                if (!Clipboard.ContainsText()) return;
                var text = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text) || text.Length > 100_000) return;
                History.Remove(text);
                History.Insert(0, text);
                int max = Math.Clamp(_s.MaxItems, 5, 500);
                if (History.Count > max) History.RemoveRange(max, History.Count - max);
                if (_s.Remember) Save();
            }
            catch { /* another app is holding the clipboard */ }
        }

        void Load()
        {
            try { if (File.Exists(SaveFile)) History.AddRange(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(SaveFile)) ?? new List<string>()); } catch { }
        }

        void Save()
        {
            try { File.WriteAllText(SaveFile, JsonSerializer.Serialize(History)); } catch { }
        }

        /// <summary>Puts text on the clipboard and pastes it into the window that was active.</summary>
        public void Paste(string text, IntPtr target)
        {
            try
            {
                _ignoreNext = false;
                Clipboard.SetText(text);
                if (target != IntPtr.Zero) WindowUtil.Activate(target);
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                t.Tick += (s, e) => { t.Stop(); KeyboardHub.PasteKeys(); };
                t.Start();
            }
            catch (Exception ex) { Log.Error(ex, "Paste"); }
        }

        /// <summary>Strips formatting from what's on the clipboard and pastes it as plain text.</summary>
        public void PastePlain(IntPtr target)
        {
            try
            {
                if (!Clipboard.ContainsText()) return;
                var text = Clipboard.GetText();
                _ignoreNext = true;
                Clipboard.SetText(text); // text only, no formatting
                Paste(text, target);
            }
            catch (Exception ex) { Log.Error(ex, "Paste plain"); }
        }

        public void Open(IntPtr target)
        {
            if (!_s.Enabled) { Toast.Show("", "Turn on the clipboard manager in Settings › Tools first"); return; }
            ClipboardPanel.Show(this, _s, _e, WindowUtil.ResolveTarget(target));
        }

        public void Dispose()
        {
            if (_window != null) { RemoveClipboardFormatListener(_window.Handle); _window.Dispose(); _window = null; }
            if (_s?.Remember != true) History.Clear();
        }
    }

    sealed class ClipboardPanel : GlassPanel
    {
        static ClipboardPanel _open;
        readonly ClipboardManager _m;
        readonly ClipboardSettings _s;
        readonly Engine _e;
        readonly IntPtr _target;
        readonly TextBox _search = new TextBox { FontSize = 14, Padding = new Thickness(10, 7, 10, 7) };
        readonly StackPanel _list = new StackPanel();
        List<(Border Row, string Text)> _rows = new List<(Border, string)>();
        int _sel;

        public static void Show(ClipboardManager m, ClipboardSettings s, Engine e, IntPtr target)
        {
            _open?.Close();
            var p = new ClipboardPanel(m, s, e, target);
            _open = p;
            p.Closed += (o, ev) => { if (_open == p) _open = null; };
            p.ShowCentered(Monitors.FromCursor(), 0.25);
            p._search.Focus();
        }

        ClipboardPanel(ClipboardManager m, ClipboardSettings s, Engine e, IntPtr target)
        {
            _m = m; _s = s; _e = e; _target = target;
            Title = "MonitorDeck clipboard";
            var root = new StackPanel { Width = 520, Margin = new Thickness(14) };
            var head = new DockPanel { Margin = new Thickness(2, 0, 0, 8) };
            var plain = Tile(Label("Paste current as plain text", 12, AppTheme.Dim), () => { Close(); _m.PastePlain(_target); }, new Thickness(8, 4, 8, 4));
            DockPanel.SetDock(plain, Dock.Right);
            head.Children.Add(plain);
            head.Children.Add(Label("Clipboard", 15, null, FontWeights.SemiBold));
            root.Children.Add(head);
            root.Children.Add(_search);
            root.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 420, Margin = new Thickness(0, 8, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            root.Children.Add(Label("Enter pastes · right-click to pin or delete · Esc closes", 11, AppTheme.Dim));
            Content = root;
            _search.TextChanged += (o, ev) => Fill();
            _search.PreviewKeyDown += (o, ev) =>
            {
                if (_rows.Count == 0) return;
                if (ev.Key == Key.Down) { _sel = (_sel + 1) % _rows.Count; Mark(); ev.Handled = true; }
                else if (ev.Key == Key.Up) { _sel = (_sel - 1 + _rows.Count) % _rows.Count; Mark(); ev.Handled = true; }
                else if (ev.Key == Key.Enter) { Pick(_rows[_sel].Text); ev.Handled = true; }
            };
            Fill();
        }

        void Fill()
        {
            _list.Children.Clear();
            _rows = new List<(Border, string)>();
            var q = _search.Text.Trim();
            var items = _s.Pinned.Select(t => (Text: t, Pinned: true)).Concat(_m.History.Where(t => !_s.Pinned.Contains(t)).Select(t => (Text: t, Pinned: false)))
                .Where(x => q.Length == 0 || x.Text.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).Take(60);
            foreach (var (text, pinned) in items)
            {
                var value = text;
                var oneLine = value.Replace("\r", " ").Replace("\n", " ⏎ ").Trim();
                var row = new DockPanel();
                if (pinned) { var g = Glyph("", 12, AppTheme.Accent); g.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(g, Dock.Left); row.Children.Add(g); }
                var t = Label(oneLine, 13);
                row.Children.Add(t);
                var tile = Tile(row, () => Pick(value), new Thickness(10, 7, 10, 7));
                tile.ToolTip = value.Length > 600 ? value.Substring(0, 600) + "…" : value;
                tile.MouseRightButtonUp += (o, ev) =>
                {
                    var menu = Menus.New();
                    menu.Items.Add(Menus.Item(pinned ? "Unpin" : "Pin", pinned ? Menus.Unpin : Menus.Pinned, () =>
                    {
                        if (pinned) _s.Pinned.Remove(value); else _s.Pinned.Insert(0, value);
                        _e.Save();
                        Fill();
                    }));
                    menu.Items.Add(Menus.Danger("Delete", "", () => { _m.History.Remove(value); _s.Pinned.Remove(value); _e.Save(); Fill(); }));
                    CloseOnDeactivate = false;
                    menu.Closed += (a, b) => { CloseOnDeactivate = true; Activate(); };
                    menu.IsOpen = true;
                    ev.Handled = true;
                };
                _list.Children.Add(tile);
                _rows.Add((tile, value));
            }
            if (_rows.Count == 0) _list.Children.Add(Label(_m.History.Count == 0 ? "Copy some text and it shows up here." : "Nothing matches", 13, AppTheme.Dim));
            _sel = 0;
            Mark();
        }

        void Mark()
        {
            for (int i = 0; i < _rows.Count; i++) _rows[i].Row.Background = i == _sel ? AppTheme.Hover : Brushes.Transparent;
        }

        void Pick(string text)
        {
            CloseOnDeactivate = false;
            Close();
            _m.Paste(text, _target);
        }
    }
}
