using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MonitorDeck.Core;

namespace MonitorDeck.UI.Widgets
{
    /// <summary>
    /// A small live web page on the desktop (an AI chat, a dashboard, anything). It uses Microsoft Edge's
    /// WebView2, with its own profile in %APPDATA%\MonitorDeck\WebView2 so sign-ins are kept between restarts.
    /// </summary>
    sealed class WebPageView : WidgetView
    {
        /// <summary>Quick picks shown in the widget's "change site" menu and in Settings.</summary>
        public static readonly (string Name, string Url)[] QuickPicks =
        {
            ("ChatGPT", "https://chatgpt.com/"),
            ("Claude", "https://claude.ai/"),
            ("Gemini", "https://gemini.google.com/"),
            ("Copilot", "https://copilot.microsoft.com/"),
            ("Perplexity", "https://www.perplexity.ai/"),
        };

        static Task<CoreWebView2Environment> _env;
        static string _runtimeVersion;
        static bool _runtimeChecked;

        WebView2 _web;
        Grid _host;
        TextBlock _status, _title;
        TextBox _address;
        string _loadedHome;

        public WebPageView(WebPageView previous)
        {
            // Keep the browser from the last redraw so the page (and any chat in it) isn't reloaded.
            if (previous?._web != null)
            {
                _web = previous._web;
                _loadedHome = previous._loadedHome;
                previous._web = null;
                (_web.Parent as Panel)?.Children.Remove(_web);
            }
        }

        public override Thickness Padding => new Thickness(6, 4, 6, 6);
        public override bool NeedsFocus => true;

        /// <summary>The page this widget opens (its home).</summary>
        string Home
        {
            get
            {
                var t = C.Text?.Trim() ?? "";
                if (t.Length == 0) return "";
                if (!t.Contains("://")) t = "https://" + t;
                return Uri.TryCreate(t, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") ? u.ToString() : "";
            }
        }

        protected override void Build()
        {
            var root = new DockPanel { LastChildFill = true, Width = 420, Height = 600 };

            // ---- toolbar ----
            var bar = new DockPanel { Height = 30, Margin = new Thickness(2, 0, 0, 4), Background = Brushes.Transparent };
            DockPanel.SetDock(bar, Dock.Top);
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(right, Dock.Right);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(left, Dock.Left);
            left.Children.Add(ToolButton("", "Back", () => { if (_web?.CoreWebView2?.CanGoBack == true) _web.CoreWebView2.GoBack(); }));
            left.Children.Add(ToolButton("", "Reload", () => _web?.CoreWebView2?.Reload()));
            left.Children.Add(ToolButton("", "Go to the start page", () => Navigate(Home)));
            right.Children.Add(ToolButton("", "Change site", ShowSiteMenu));
            right.Children.Add(ToolButton("", "Open in your browser", () => Shell.Open(_web?.Source?.ToString() ?? Home)));
            bar.Children.Add(left);
            bar.Children.Add(right);

            _title = Text(TitleText(), 12.5, Dim, FontWeights.SemiBold, new FontFamily("Segoe UI"));
            _title.VerticalAlignment = VerticalAlignment.Center;
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            _title.Margin = new Thickness(8, 0, 8, 0);
            _address = new TextBox
            {
                Visibility = Visibility.Collapsed, VerticalContentAlignment = VerticalAlignment.Center, Height = 26, Margin = new Thickness(6, 0, 6, 0),
                FontSize = 12.5, Padding = new Thickness(6, 0, 6, 0), BorderThickness = new Thickness(1),
                Background = Frozen(Color.FromArgb(0x30, 0, 0, 0)), Foreground = Fore, CaretBrush = Fore, BorderBrush = AccentBrush,
            };
            _address.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { SetSite(_address.Text, ""); EndEditAddress(); e.Handled = true; }
                else if (e.Key == Key.Escape) { EndEditAddress(); e.Handled = true; }
            };
            _address.LostKeyboardFocus += (s, e) => EndEditAddress();
            var middle = new Grid();
            middle.Children.Add(_title);
            middle.Children.Add(_address);
            bar.Children.Add(middle);
            root.Children.Add(bar);

            // ---- page ----
            _host = new Grid { ClipToBounds = true, Background = Frozen(Color.FromArgb(0x18, 0, 0, 0)) };
            _status = Text("Loading…", 13, Dim, null, new FontFamily("Segoe UI"));
            _status.TextWrapping = TextWrapping.Wrap;
            _status.TextAlignment = TextAlignment.Center;
            _status.Margin = new Thickness(18);
            _status.HorizontalAlignment = HorizontalAlignment.Center;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _host.Children.Add(_status);
            root.Children.Add(_host);
            Root = root;

            if (_web != null)
            {
                _host.Children.Add(_web);
                _status.Visibility = Visibility.Collapsed;
                ApplyZoom();
                if (_loadedHome != Home) Navigate(Home);
            }
            else _ = Start();
        }

        public override void FitToBox()
        {
            Root.Width = double.NaN;
            Root.Height = double.NaN;
            Root.HorizontalAlignment = HorizontalAlignment.Stretch;
            Root.VerticalAlignment = VerticalAlignment.Stretch;
        }

        string TitleText()
        {
            if (!string.IsNullOrWhiteSpace(C.Title)) return C.Title;
            var t = _web?.CoreWebView2?.DocumentTitle;
            if (!string.IsNullOrWhiteSpace(t)) return t;
            return Uri.TryCreate(Home, UriKind.Absolute, out var u) ? u.Host : "Web page";
        }

        Border ToolButton(string glyph, string tip, Action click)
        {
            var hover = Frozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            var b = new Border
            {
                Width = 30, Height = 28, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 12.5, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                ToolTip = tip,
            };
            b.MouseEnter += (s, e) => b.Background = hover;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonDown += (s, e) => e.Handled = true; // a click, not a drag
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        // ---------------- choosing the site ----------------

        void ShowSiteMenu()
        {
            var menu = Menus.New();
            AddSiteItems(menu);
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        void AddSiteItems(ItemsControl menu)
        {
            foreach (var (name, url) in QuickPicks)
            {
                var n = name; var u = url;
                menu.Items.Add(Menus.Toggle(n, "", string.Equals(Home, u, StringComparison.OrdinalIgnoreCase), () => SetSite(u, n)));
            }
            menu.Items.Add(Menus.Line());
            menu.Items.Add(Menus.Item("Type any web address…", "", BeginEditAddress));
            if (_web?.Source != null && !string.Equals(_web.Source.ToString(), Home, StringComparison.OrdinalIgnoreCase))
                menu.Items.Add(Menus.Item("Make this page the start page", "", () => SetSite(_web.Source.ToString(), "")));
        }

        public override void AddMenuItems(ContextMenu menu)
        {
            var site = Menus.Submenu("Change site", "");
            AddSiteItems(site);
            menu.Items.Add(site);
            menu.Items.Add(Menus.Item("Reload", "", () => _web?.CoreWebView2?.Reload()));
            menu.Items.Add(Menus.Item("Open in your browser", "", () => Shell.Open(_web?.Source?.ToString() ?? Home)));
            menu.Items.Add(Menus.Line());
        }

        /// <summary>Saves a new start page (the widget redraws and keeps its browser, then goes there).</summary>
        void SetSite(string url, string title)
        {
            url = url?.Trim() ?? "";
            if (url.Length == 0) return;
            if (!url.Contains("://")) url = "https://" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return;
            if (title != null) C.Title = title;
            C.Text = u.ToString();
            M.SavePositions();
            if (Home == _loadedHome) Navigate(Home); // same address: just go back to it
        }

        void BeginEditAddress()
        {
            _address.Text = _web?.Source?.ToString() ?? Home;
            _title.Visibility = Visibility.Collapsed;
            _address.Visibility = Visibility.Visible;
            Root.Dispatcher.BeginInvoke(new Action(() => { _address.Focus(); Keyboard.Focus(_address); _address.SelectAll(); }), System.Windows.Threading.DispatcherPriority.Input);
        }

        void EndEditAddress()
        {
            _address.Visibility = Visibility.Collapsed;
            _title.Visibility = Visibility.Visible;
        }

        // ---------------- the browser ----------------

        /// <summary>Null when Edge WebView2 isn't installed.</summary>
        static string RuntimeVersion()
        {
            if (_runtimeChecked) return _runtimeVersion;
            _runtimeChecked = true;
            try { _runtimeVersion = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
            catch (Exception ex) { Log.Error(ex, "WebView2 runtime"); _runtimeVersion = null; }
            return _runtimeVersion;
        }

        /// <summary>One shared browser profile for every web widget, kept in MonitorDeck's own folder.</summary>
        static Task<CoreWebView2Environment> SharedEnvironment()
        {
            if (_env == null || _env.IsFaulted)
            {
                var folder = Path.Combine(AppPaths.DataDir, "WebView2");
                Directory.CreateDirectory(folder);
                _env = CoreWebView2Environment.CreateAsync(null, folder);
            }
            return _env;
        }

        async Task Start()
        {
            if (string.IsNullOrEmpty(RuntimeVersion()))
            {
                ShowMessage("This widget needs Microsoft Edge WebView2, which isn't installed on this PC.\n\nClick here to get it from Microsoft (it's free), then restart MonitorDeck.",
                    "https://developer.microsoft.com/microsoft-edge/webview2/");
                return;
            }
            if (Home.Length == 0)
            {
                ShowMessage("Pick a site with the … button above, or type a web address in the widget's settings.", null);
                return;
            }
            try
            {
                var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 0x1E, 0x21, 0x2A) };
                _web = web;
                _host.Children.Add(web);
                await web.EnsureCoreWebView2Async(await SharedEnvironment());
                if (_web != web) return; // the widget was closed or redrawn meanwhile
                var core = web.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = true;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.DocumentTitleChanged += (s, e) => { if (_title != null) _title.Text = TitleText(); };
                core.NavigationCompleted += (s, e) => { if (_status != null) _status.Visibility = Visibility.Collapsed; };
                core.ProcessFailed += (s, e) => Log.Info("Web widget browser process failed: " + e.ProcessFailedKind);
                ApplyZoom();
                Navigate(Home);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Web widget");
                if (_web != null) { _host.Children.Remove(_web); try { _web.Dispose(); } catch { } _web = null; }
                ShowMessage("Couldn't start the web page.\n" + ex.Message, null);
            }
        }

        void Navigate(string url)
        {
            if (string.IsNullOrEmpty(url) || _web?.CoreWebView2 == null) return;
            _loadedHome = url;
            try { _web.CoreWebView2.Navigate(url); } catch (Exception ex) { Log.Error(ex, "Web widget navigate"); }
            if (_title != null) _title.Text = TitleText();
        }

        /// <summary>The widget's size setting zooms the page.</summary>
        void ApplyZoom()
        {
            if (_web == null) return;
            try { _web.ZoomFactor = Math.Clamp(C.Scale, 40, 300) / 100.0; } catch { }
        }

        void ShowMessage(string text, string link)
        {
            _status.Text = text;
            _status.Visibility = Visibility.Visible;
            if (link != null)
            {
                _status.Cursor = Cursors.Hand;
                _status.Foreground = AccentBrush;
                _status.MouseLeftButtonDown += (s, e) => e.Handled = true;
                _status.MouseLeftButtonUp += (s, e) => { e.Handled = true; Shell.Open(link); };
            }
        }

        public override void Dispose()
        {
            var web = _web;
            _web = null;
            if (web == null) return;
            (web.Parent as Panel)?.Children.Remove(web);
            try { web.Dispose(); } catch (Exception ex) { Log.Error(ex, "Closing web widget"); }
        }
    }
}
