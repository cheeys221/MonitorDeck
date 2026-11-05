using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    public partial class MainWindow : Window
    {
        readonly Engine _engine;
        List<MonitorInfo> _monitors = new List<MonitorInfo>();

        // Lists the templates bind to.
        public IReadOnlyList<AppAction> ActionList { get; }
        public IReadOnlyList<AppAction> WindowActionList { get; }
        public string[] WallpaperSources { get; } = { "Color", "Image", "Folder" };
        public string[] WallpaperFits { get; } = { "Fill", "Fit", "Fit width", "Fit height", "Stretch", "Center", "Tile" };
        public string[] ColorModes { get; } = { "Normal", "Grayscale", "Sepia", "Inverted" };
        public string[] WallpaperModes => WallpaperSettings.Modes;
        public string[] TriggerEvents => TriggerRule.Events;
        public string[] FadeModes => FadeSettings.Modes;
        public string[] TaskbarEdges => TaskbarSettings.Edges;
        public string[] TaskbarStyles => TaskbarSettings.Styles;
        public string[] TaskbarAlignments => TaskbarSettings.Alignments;
        public string[] StartIcons => TaskbarSettings.StartIcons;
        public string[] StartActions => TaskbarSettings.StartActions;
        public string[] MiddleClickActions => TaskbarSettings.MiddleClickActions;
        public string[] WidgetTypes => WidgetConfig.Types;
        public string[] WidgetLayers => WidgetConfig.Layers;
        public string[] ClockStyles => WidgetConfig.ClockStyles;
        public string[] WidgetAligns => WidgetConfig.Alignments;

        public MainWindow(Engine engine)
        {
            _engine = engine;
            ActionList = engine.Actions.All;
            WindowActionList = engine.Actions.All.Where(a => a.NeedsWindow).ToList();
            InitializeComponent();

            Icon = AppIcon.CreateImageSource(64);
            LogoImage.Source = AppIcon.CreateImageSource(128);
            VersionText.Text = "Version " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");
            DataContext = _engine.Settings;
            SourceInitialized += (s, e) => { if (!AppTheme.IsLight) Theme.ApplyDarkTitleBar(this); };
            _engine.Widgets.EditRequested += SelectWidget;
            Closed += (s, e) => _engine.Widgets.EditRequested -= SelectWidget;
            Loaded += (s, e) =>
            {
                if (Content is FrameworkElement root) AnimateIn(root, 8);
                ShowMinerSkin();
                ShowPickaxe();
                RefreshMinerPreview();
                if (Nav.SelectedIndex < 0) Nav.SelectedIndex = 0; // keep a page that was asked for before the window finished loading
                RefreshMonitors();
                InitExtras();
                StartLiveApply();
                ShowHotkeyStatus("");
                ShowShareStatus();
                _engine.Share.StatusChanged += ShowShareStatus;
            };
            Closed += (s, e) => _engine.Share.StatusChanged -= ShowShareStatus;
        }

        // ---------- Share with another PC ----------

        public string[] ShareSides => ShareSettings.Sides;

        void ShowShareStatus()
        {
            ShareStatusText.Text = _engine.Share.Status;
            ShareThisPcText.Text = "This PC: " + ShareManager.ThisPc;
            bool newer = _engine.Share.PeerIsNewer;
            ShareUpdateButton.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
            if (newer) ShareUpdateButton.Content = $"Update this PC to MonitorDeck {_engine.Share.PeerVersion} from {_engine.Share.PeerName}";
        }

        void ShareUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_engine.Share.Update.Busy) { SetStatus("The update is already on its way."); return; }
            _engine.Share.UpdateFromPeer(false);
        }

        void ShareCopyKey_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(_engine.Settings.Share.Key ?? ""); SetStatus("Pairing key copied. Paste it into MonitorDeck on the other PC."); }
            catch { SetStatus("Couldn't copy the key. Try again."); }
        }

        void ShareNewKey_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "Make a new pairing key? The other PC will need the new key too.", "MonitorDeck", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _engine.Settings.Share.Key = ShareSettings.NewKey();
        }

        void ShareFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Where should files from the other PC go?" };
            if (dlg.ShowDialog(this) == true) _engine.Settings.Share.DropFolder = dlg.FolderName;
        }

        void ShareFirewall_Click(object sender, RoutedEventArgs e)
        {
            var exe = Environment.ProcessPath;
            const string rule = "MonitorDeck sharing";
            var cmd = $"/c netsh advfirewall firewall delete rule name=\"{rule}\" >nul & netsh advfirewall firewall add rule name=\"{rule}\" dir=in action=allow program=\"{exe}\" enable=yes profile=private,domain";
            try
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", cmd) { Verb = "runas", UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden });
                p?.WaitForExit(15000);
                SetStatus(p?.ExitCode == 0 ? "MonitorDeck is allowed through Windows Firewall (on private networks)." : "Windows Firewall wasn't changed.");
            }
            catch { SetStatus("Windows Firewall wasn't changed."); }
        }

        public string[] ZoneTriggers => ZoneSettings.Triggers;
        public string[] ZoneLayoutNames => ZoneSettings.Layouts;
        public string[] LiveKinds => WallpaperExtras.LiveKinds;
        public string[] HoverCorners => WidgetSettings.Corners;
        public string[] AppThemes => GeneralExtras.Themes;
        public string[] TemperatureChoices => Units.TemperatureChoices;
        public string[] ClockChoices => Units.ClockChoices;
        public string[] PriorityChoices => StartupManager.Priorities;
        public string[] MinimizeStyles => MinimizeEffects.Styles;
        public string[] CloseStyles => MinimizeEffects.CloseStyles;
        public string[] WeatherModes => WeatherSettings.Modes;

        void TryCloseEffect_Click(object sender, RoutedEventArgs e) => App.CurrentEngine?.MinimizeFx?.PreviewClose(this);

        void ShowMinerSkin()
        {
            if (MinerSkinLabel == null) return;
            var path = _engine.Settings.Pro.Windows.MinerSkin;
            MinerSkinLabel.Text = string.IsNullOrEmpty(path) || !System.IO.File.Exists(path) ? "Built-in miner" : "Your skin";
        }

        void MinerSkinChoose_Click(object sender, RoutedEventArgs e)
        {
            var file = PickFile(this, "Choose a character skin", "Skin pictures|*.png|All files|*.*");
            if (file == null) return;
            if (!MinimizeEffects.IsSkin(file, out var problem))
            {
                MessageBox.Show(this, problem ?? "That picture isn't a character skin.", "MonitorDeck", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            // Keep a copy, so the effect still works if the original file is moved or deleted.
            var copy = System.IO.Path.Combine(AppPaths.DataDir, "miner-skin.png");
            System.IO.File.Copy(file, copy, true);
            _engine.Settings.Pro.Windows.MinerSkin = copy;
            _engine.MinimizeFx?.SetMinerSkin(copy);
            _engine.Save();
            ShowMinerSkin();
            RefreshMinerPreview();
            SetStatus("Skin loaded. Pick the Minecraft close effect and press Try it to see it.");
        }

        public string[] PickaxeMaterials => MinimizeEffects.PickaxeMaterials;

        /// <summary>Redraws the little miner next to the pickaxe sliders (after the change reaches the settings).</summary>
        void RefreshMinerPreview()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MinerPreviewHost == null || _engine?.Settings?.Pro?.Windows == null) return;
                try
                {
                    var fig = MinimizeEffects.MinerPreview(_engine.Settings.Pro.Windows, 4.2);
                    // Show it at screen pixels: the miner is drawn in pixels, the page in scaled units.
                    var dpi = VisualTreeHelper.GetDpi(this);
                    fig.LayoutTransform = new ScaleTransform(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
                    fig.HorizontalAlignment = HorizontalAlignment.Center;
                    MinerPreviewHost.Child = new Viewbox { Child = fig, Stretch = Stretch.Uniform, Margin = new Thickness(6) };
                }
                catch (Exception ex) { Log.Error(ex, "Miner preview"); }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        void PickaxeLook_Changed(object sender, RoutedEventArgs e) => RefreshMinerPreview();

        void PickaxePositionReset_Click(object sender, RoutedEventArgs e)
        {
            var w = _engine.Settings.Pro.Windows;
            w.PickaxeAngle = 0; w.PickaxeX = 0; w.PickaxeY = 0;
            PickaxeAngleSlider.Value = 0; PickaxeXSlider.Value = 0; PickaxeYSlider.Value = 0;
            _engine.Save();
            RefreshMinerPreview();
        }

        void ShowPickaxe()
        {
            if (PickaxePictureLabel == null) return;
            var path = _engine.Settings.Pro.Windows.PickaxePicture;
            PickaxePictureLabel.Text = string.IsNullOrEmpty(path) || !System.IO.File.Exists(path) ? "" : "Own picture";
        }

        void PickaxePicture_Click(object sender, RoutedEventArgs e)
        {
            var file = PickFile(this, "Choose a tool picture", "Pictures|*.png;*.gif;*.bmp|All files|*.*");
            if (file == null) return;
            if (!MinimizeEffects.IsToolPicture(file, out var problem))
            {
                MessageBox.Show(this, problem ?? "That picture can't be used as the tool.", "MonitorDeck", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var copy = System.IO.Path.Combine(AppPaths.DataDir, "miner-tool" + System.IO.Path.GetExtension(file).ToLowerInvariant());
            System.IO.File.Copy(file, copy, true);
            _engine.Settings.Pro.Windows.PickaxePicture = copy;
            _engine.Save();
            ShowPickaxe();
            RefreshMinerPreview();
            SetStatus("Tool picture loaded. Press Try it with the Minecraft effect to see it.");
        }

        void PickaxeReset_Click(object sender, RoutedEventArgs e)
        {
            _engine.Settings.Pro.Windows.PickaxePicture = "";
            _engine.Save();
            ShowPickaxe();
        }

        void MinerSkinReset_Click(object sender, RoutedEventArgs e)
        {
            _engine.Settings.Pro.Windows.MinerSkin = "";
            _engine.MinimizeFx?.SetMinerSkin("");
            _engine.Save();
            ShowMinerSkin();
        }
        public string[] WindowsOnChoices => TaskbarSettings.WindowsOnChoices;
        public IReadOnlyList<TimeZoneInfo> TimeZones { get; } = TimeZoneInfo.GetSystemTimeZones();

        /// <summary>Fills the lists and pickers that aren't simple bindings (after loading or discarding changes).</summary>
        void InitExtras()
        {
            var s = _engine.Settings;
            s.Taskbar.PinnedApps.CollectionChanged -= PinnedApps_Changed;
            s.Taskbar.PinnedApps.CollectionChanged += PinnedApps_Changed;
            RefreshIconGroups();
            RefreshPets();
            ZoneMonitor.ItemsSource = _monitors;
            ZoneMonitorLayout.ItemsSource = new[] { "(same as above)" }.Concat(ZoneSettings.Layouts).ToList();
            if (_monitors.Count > 0) ZoneMonitor.SelectedIndex = 0;
            LookMonitor.ItemsSource = _monitors;
            if (_monitors.Count > 0) LookMonitor.SelectedIndex = 0;
            RefreshRemembered();
            CurrentPagePicker.SelectedItem = s.Widgets.CurrentPage;
            DailyCredit.Text = WallpaperExtrasManager.DailyCredit();
            // The full app list takes a moment; load it after the window is up.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var apps = Shell.Apps();
                StartAppPicker.ItemsSource = apps;
                SceneAppPicker.ItemsSource = apps;
                DockAppPicker.ItemsSource = apps;
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            RefreshScriptsFound();
            SceneList_SelectionChanged(null, null);
            var profiles = BrowserProfiles.All();
            ProfilePicker.ItemsSource = profiles;
            ProfilePicker.IsEnabled = profiles.Count > 0;
            if (profiles.Count > 0) ProfilePicker.SelectedIndex = 0;
        }

        void PinProfile_Click(object sender, RoutedEventArgs e)
        {
            if (ProfilePicker.SelectedItem is not BrowserProfiles.Profile p) { SetStatus("No Chrome, Edge or Brave profiles found."); return; }
            var lnk = BrowserProfiles.CreatePin(p);
            if (_engine.Settings.Taskbar.PinnedApps.Any(x => string.Equals(x, lnk, StringComparison.OrdinalIgnoreCase))) { SetStatus($"{p.Name} is already pinned."); return; }
            _engine.Settings.Taskbar.PinnedApps.Add(lnk);
            SetStatus($"Pinned {p.Browser} profile \"{p.Name}\" to the taskbars.");
        }

        // ---------- Pickers for the Scenes / Tools / Look pages ----------

        public string[] SceneOnOff => SceneConfig.OnOff;
        public string[] SceneThemes => SceneConfig.Themes;
        public string[] RemapKeyNames => RemapSettings.KeyNames;
        public string[] DockEdges => DockSettings.Edges;
        public List<string> WindowLayoutNames => _engine.Settings.WindowProfiles.Select(p => p.Name).ToList();
        List<string> _plans, _outputs;
        public List<string> PowerPlanNames => _plans ??= Safe(() => PowerPlans.List().Select(p => p.Name).ToList());
        public List<string> AudioOutputNames => _outputs ??= Safe(() => AudioCenter.Outputs().Select(d => d.Name).ToList());
        static List<string> Safe(Func<List<string>> get) { try { return get(); } catch { return new List<string>(); } }

        static string PickFile(Window owner, string title, string filter)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, DereferenceLinks = false };
            return dlg.ShowDialog(owner) == true ? dlg.FileName : null;
        }

        static string PickFolder(string current)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = current ?? "", UseDescriptionForTitle = true, Description = "Choose a folder" };
            return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
        }

        static string PickedApp(ComboBox picker) =>
            picker.SelectedItem is AppEntry a ? a.Id
            : Shell.Apps().FirstOrDefault(x => string.Equals(x.Name, picker.Text?.Trim(), StringComparison.OrdinalIgnoreCase))?.Id
              ?? (string.IsNullOrWhiteSpace(picker.Text) ? null : picker.Text.Trim());

        // ---------- Scenes ----------

        void SceneList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool any = SceneList.SelectedItem is SceneConfig;
            SceneEditor.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            SceneEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        }

        void SceneAdd_Click(object sender, RoutedEventArgs e)
        {
            var scenes = _engine.Settings.Pro.Scenes;
            var name = "New scene";
            for (int i = 2; scenes.Any(s => s.Name == name); i++) name = "New scene " + i;
            var sc = new SceneConfig { Name = name };
            scenes.Add(sc);
            SceneList.SelectedItem = sc;
        }

        void SceneRemove_Click(object sender, RoutedEventArgs e)
        {
            if (SceneList.SelectedItem is SceneConfig sc) _engine.Settings.Pro.Scenes.Remove(sc);
        }

        void SceneApply_Click(object sender, RoutedEventArgs e)
        {
            if (SceneList.SelectedItem is not SceneConfig sc) return;
            ApplyNow();
            _engine.Scenes.Apply(sc);
        }

        void SceneAppAdd_Click(object sender, RoutedEventArgs e)
        {
            if (SceneList.SelectedItem is SceneConfig sc && PickedApp(SceneAppPicker) is string id && !sc.Apps.Contains(id)) sc.Apps.Add(id);
        }

        void SceneAppFile_Click(object sender, RoutedEventArgs e)
        {
            if (SceneList.SelectedItem is SceneConfig sc && PickFile(this, "Choose an app or file", "All files|*.*") is string f) sc.Apps.Add(f);
        }

        void SceneAppRemove_Click(object sender, RoutedEventArgs e)
        {
            if (SceneList.SelectedItem is SceneConfig sc && SceneApps.SelectedItem is string s) sc.Apps.Remove(s);
        }

        void SceneWallpaper_Click(object sender, RoutedEventArgs e)
        {
            if (SceneList.SelectedItem is SceneConfig sc && PickFile(this, "Choose a picture", "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*") is string f) sc.Wallpaper = f;
        }

        // ---------- Tools ----------

        void RunTool_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string id) { ApplyNow(); _engine.RunAction(id, "", IntPtr.Zero); }
        }

        void CaptureFolder_Click(object sender, RoutedEventArgs e)
        {
            var t = _engine.Settings.Pro.Tools;
            if (PickFolder(t.CaptureFolder) is string f) { t.CaptureFolder = f; RebindPro(); }
        }

        void SnippetAdd_Click(object sender, RoutedEventArgs e) => _engine.Settings.Pro.Expander.Snippets.Add(new TextSnippet { Trigger = ";" });
        void SnippetRemove_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is TextSnippet s) _engine.Settings.Pro.Expander.Snippets.Remove(s); }
        void RemapAdd_Click(object sender, RoutedEventArgs e) => _engine.Settings.Pro.Remap.Keys.Add(new KeyRemap { From = "CapsLock", To = "Escape" });
        void RemapRemove_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is KeyRemap k) _engine.Settings.Pro.Remap.Keys.Remove(k); }
        void RuleAdd_Click(object sender, RoutedEventArgs e) => _engine.Settings.Pro.Windows.Rules.Add(new WindowRule());
        void RuleRemove_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.Tag is WindowRule r) _engine.Settings.Pro.Windows.Rules.Remove(r); }

        void DockAppAdd_Click(object sender, RoutedEventArgs e)
        {
            var items = _engine.Settings.Pro.Dock.Items;
            if (PickedApp(DockAppPicker) is string id && !items.Contains(id)) items.Add(id);
        }

        void DockFileAdd_Click(object sender, RoutedEventArgs e)
        {
            if (PickFile(this, "Choose an app or file", "Apps and shortcuts|*.exe;*.lnk;*.url|All files|*.*") is string f) _engine.Settings.Pro.Dock.Items.Add(f);
        }

        void DockRemove_Click(object sender, RoutedEventArgs e)
        {
            if (DockList.SelectedItem is string s) _engine.Settings.Pro.Dock.Items.Remove(s);
        }

        void ScriptsOpen_Click(object sender, RoutedEventArgs e)
        {
            ApplyNow();
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + Scripts.Folder + "\"") { UseShellExecute = true }); } catch { }
            RefreshScriptsFound();
        }

        void RefreshScriptsFound()
        {
            var list = Safe(Scripts.List);
            ScriptsFound.Text = list.Count == 0 ? "No scripts found yet." : "Found: " + string.Join(", ", list);
        }

        // ---------- Look & feel ----------

        void ThemeWall_Click(object sender, RoutedEventArgs e)
        {
            if (PickFile(this, "Choose a picture", "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*") is not string f) return;
            var ts = _engine.Settings.Pro.ThemeSchedule;
            if ((sender as FrameworkElement)?.Tag as string == "Dark") ts.DarkWallpaper = f; else ts.LightWallpaper = f;
        }

        /// <summary>Refreshes bindings for settings that don't announce changes.</summary>
        void RebindPro()
        {
            DataContext = null;
            DataContext = _engine.Settings;
        }

        // ---------- Sync and sharing ----------

        void SyncFolder_Click(object sender, RoutedEventArgs e)
        {
            var s = _engine.Settings.Pro.Sync;
            if (PickFolder(s.Folder) is string f) { s.Folder = f; RebindPro(); }
        }

        /// <summary>The look of a setup (taskbars, widgets, wallpaper, theme, window look, cursor, night light, dock), without anything personal like layouts or hotkeys.</summary>
        sealed class SharedSetup
        {
            public string Kind { get; set; } = "MonitorDeck setup";
            public TaskbarSettings Taskbar { get; set; }
            public WidgetSettings Widgets { get; set; }
            public WallpaperSettings Wallpaper { get; set; }
            public WallpaperExtras WallpaperExtras { get; set; }
            public string Theme { get; set; }
            public WindowLookSettings Windows { get; set; }
            public CursorSettings Cursor { get; set; }
            public NightLightSettings NightLight { get; set; }
            public DockSettings Dock { get; set; }
        }

        void SetupExport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Share this setup", FileName = "My MonitorDeck setup.mdsetup", Filter = "MonitorDeck setup|*.mdsetup" };
            if (dlg.ShowDialog(this) != true) return;
            var s = _engine.Settings;
            var setup = new SharedSetup
            {
                Taskbar = s.Taskbar, Widgets = s.Widgets, Wallpaper = s.Wallpaper, WallpaperExtras = s.WallpaperExtras,
                Theme = s.General.Theme, Windows = s.Pro.Windows, Cursor = s.Pro.Cursor, NightLight = s.Pro.NightLight, Dock = s.Pro.Dock,
            };
            try
            {
                System.IO.File.WriteAllText(dlg.FileName, System.Text.Json.JsonSerializer.Serialize(setup, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                SetStatus("Setup saved. Send the file to anyone with MonitorDeck; they can load it with \"Load a setup\".");
            }
            catch (Exception ex) { SetStatus("Couldn't save: " + ex.Message); }
        }

        void SetupImport_Click(object sender, RoutedEventArgs e)
        {
            if (PickFile(this, "Load a setup", "MonitorDeck setup|*.mdsetup|All files|*.*") is not string f) return;
            try
            {
                var setup = System.Text.Json.JsonSerializer.Deserialize<SharedSetup>(System.IO.File.ReadAllText(f), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (setup?.Kind != "MonitorDeck setup") throw new InvalidOperationException("this isn't a MonitorDeck setup file");
                if (MessageBox.Show(this, "Use the taskbar, widgets, wallpaper and look from this setup? Your hotkeys, layouts and other settings stay as they are. (\"Undo my changes\" puts everything back.)", "Load a setup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                var s = _engine.Settings;
                if (setup.Taskbar != null) s.Taskbar = setup.Taskbar;
                if (setup.Widgets != null) s.Widgets = setup.Widgets;
                if (setup.Wallpaper != null) s.Wallpaper = setup.Wallpaper;
                if (setup.WallpaperExtras != null) s.WallpaperExtras = setup.WallpaperExtras;
                if (!string.IsNullOrEmpty(setup.Theme)) s.General.Theme = setup.Theme;
                if (setup.Windows != null) s.Pro.Windows = setup.Windows;
                if (setup.Cursor != null) s.Pro.Cursor = setup.Cursor;
                if (setup.NightLight != null) s.Pro.NightLight = setup.NightLight;
                if (setup.Dock != null) s.Pro.Dock = setup.Dock;
                _engine.Save();
                _engine.ReloadSettings();
                if (_engine.Settings.Wallpaper.Enabled) _engine.Wallpaper.Apply(false);
                DataContext = null;
                DataContext = _engine.Settings;
                RefreshMonitors();
                InitExtras();
                _lastSeen = _lastApplied = Fingerprint(_engine.Settings);
                SetStatus("Setup loaded.");
            }
            catch (Exception ex) { SetStatus("Couldn't load that setup: " + ex.Message); }
        }

        // ---------- Window management extras ----------

        void RefreshRemembered() =>
            RememberedList.ItemsSource = _engine.Settings.WindowMemory.Places.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

        void ForgetPlace_Click(object sender, RoutedEventArgs e)
        {
            if (RememberedList.SelectedItem is string proc) { _engine.Memory.Forget(proc); RefreshRemembered(); }
        }

        bool _zonePickerBusy;

        void ZoneMonitor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ZoneMonitor.SelectedItem is not MonitorInfo m) return;
            _zonePickerBusy = true;
            ZoneMonitorLayout.SelectedItem = _engine.Settings.Zones.MonitorLayouts.TryGetValue(m.DeviceName, out var l) ? l : "(same as above)";
            _zonePickerBusy = false;
        }

        void ZoneMonitorLayout_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_zonePickerBusy || ZoneMonitor.SelectedItem is not MonitorInfo m || ZoneMonitorLayout.SelectedItem is not string layout) return;
            if (layout.StartsWith("(")) _engine.Settings.Zones.MonitorLayouts.Remove(m.DeviceName);
            else _engine.Settings.Zones.MonitorLayouts[m.DeviceName] = layout;
        }

        // ---------- Wallpaper extras ----------

        void DailyNow_Click(object sender, RoutedEventArgs e)
        {
            _engine.WallpaperExtras.Configure(_engine.Settings.WallpaperExtras);
            _engine.WallpaperExtras.RefreshDaily(true);
            SetStatus("Getting today's picture…");
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            t.Tick += (s2, e2) => { t.Stop(); DailyCredit.Text = WallpaperExtrasManager.DailyCredit(); };
            t.Start();
        }

        void ScheduleBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            var x = _engine.Settings.WallpaperExtras;
            switch ((sender as Button)?.Tag as string)
            {
                case "Morning": x.MorningImage = dlg.FileName; break;
                case "Day": x.DayImage = dlg.FileName; break;
                case "Evening": x.EveningImage = dlg.FileName; break;
                default: x.NightImage = dlg.FileName; break;
            }
        }

        void LiveVideoBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a video", Filter = "Videos|*.mp4;*.wmv;*.mov;*.avi;*.mkv|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            _engine.Settings.WallpaperExtras.LiveVideo = dlg.FileName;
            _engine.Settings.WallpaperExtras.LiveKind = "Video file";
            DataContext = null;
            DataContext = _engine.Settings;
        }

        // ---------- Taskbar extras ----------

        void WorldClockAdd_Click(object sender, RoutedEventArgs e)
        {
            if (WorldClockZone.SelectedValue is string id && !_engine.Settings.Taskbar.WorldClocks.Contains(id))
                _engine.Settings.Taskbar.WorldClocks.Add(id);
        }

        void WorldClockRemove_Click(object sender, RoutedEventArgs e)
        {
            if (WorldClockList.SelectedItem is string id) _engine.Settings.Taskbar.WorldClocks.Remove(id);
        }

        TaskbarLook LookFor(MonitorInfo m) =>
            m == null ? null : _engine.Settings.Taskbar.MonitorLooks.FirstOrDefault(l => string.Equals(l.DeviceName, m.DeviceName, StringComparison.OrdinalIgnoreCase));

        void LookMonitor_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowLook();

        void ShowLook()
        {
            var look = LookFor(LookMonitor.SelectedItem as MonitorInfo);
            LookEditor.DataContext = look;
            LookEditor.Visibility = look == null ? Visibility.Collapsed : Visibility.Visible;
            LookCreate.Visibility = look == null ? Visibility.Visible : Visibility.Collapsed;
            LookRemove.Visibility = look == null ? Visibility.Collapsed : Visibility.Visible;
        }

        void LookCreate_Click(object sender, RoutedEventArgs e)
        {
            if (LookMonitor.SelectedItem is not MonitorInfo m) return;
            var look = TaskbarLook.From(_engine.Settings.Taskbar, "");
            look.DeviceName = m.DeviceName;
            _engine.Settings.Taskbar.MonitorLooks.Add(look);
            _engine.Settings.Taskbar.PerMonitor = true;
            DataContext = null;
            DataContext = _engine.Settings;
            ShowLook();
            SetStatus("This monitor now has its own look. Changes below apply right away.");
        }

        void LookRemove_Click(object sender, RoutedEventArgs e)
        {
            var look = LookFor(LookMonitor.SelectedItem as MonitorInfo);
            if (look != null) _engine.Settings.Taskbar.MonitorLooks.Remove(look);
            ShowLook();
        }

        void ThemeSave_Click(object sender, RoutedEventArgs e)
        {
            var name = ThemeName.Text.Trim();
            if (name.Length == 0) { SetStatus("Type a name for the theme first."); return; }
            var themes = _engine.Settings.Taskbar.Themes;
            var existing = themes.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null) themes.Remove(existing);
            themes.Add(TaskbarLook.From(_engine.Settings.Taskbar, name));
            ThemeName.Text = "";
            SetStatus($"Saved the theme \"{name}\".");
        }

        void ThemeApply_Click(object sender, RoutedEventArgs e)
        {
            if (ThemeList.SelectedItem is not TaskbarLook t) return;
            t.ApplyTo(_engine.Settings.Taskbar);
            DataContext = null;
            DataContext = _engine.Settings;
            ApplyNow();
            SetStatus($"Applied the theme \"{t.Name}\".");
        }

        void ThemeDelete_Click(object sender, RoutedEventArgs e)
        {
            if (ThemeList.SelectedItem is TaskbarLook t) _engine.Settings.Taskbar.Themes.Remove(t);
        }

        void ThemeExport_Click(object sender, RoutedEventArgs e)
        {
            if (ThemeList.SelectedItem is not TaskbarLook t) { SetStatus("Pick a theme to export."); return; }
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export taskbar theme", FileName = t.Name + ".mdtheme", Filter = "MonitorDeck taskbar theme|*.mdtheme" };
            if (dlg.ShowDialog(this) != true) return;
            System.IO.File.WriteAllText(dlg.FileName, System.Text.Json.JsonSerializer.Serialize(t, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            SetStatus("Theme exported.");
        }

        void ThemeImport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Import taskbar theme", Filter = "MonitorDeck taskbar theme|*.mdtheme|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var t = System.Text.Json.JsonSerializer.Deserialize<TaskbarLook>(System.IO.File.ReadAllText(dlg.FileName));
                if (t == null) return;
                if (string.IsNullOrWhiteSpace(t.Name)) t.Name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
                t.DeviceName = "";
                if (!TaskbarSettings.Edges.Contains(t.Edge)) t.Edge = "Bottom";
                if (!TaskbarSettings.Styles.Contains(t.Style)) t.Style = "Acrylic";
                _engine.Settings.Taskbar.Themes.Add(t);
                SetStatus($"Imported \"{t.Name}\". Select it and click Apply.");
            }
            catch (Exception ex) { SetStatus("That file isn't a MonitorDeck theme: " + ex.Message); }
        }

        // ---------- Start menu ----------

        void StartPin_Click(object sender, RoutedEventArgs e)
        {
            var app = StartAppPicker.SelectedItem as AppEntry ?? Shell.Apps().FirstOrDefault(a => string.Equals(a.Name, StartAppPicker.Text, StringComparison.OrdinalIgnoreCase));
            if (app == null) { SetStatus("Pick an app from the list."); return; }
            if (!_engine.Settings.StartMenu.Pinned.Contains(app.Id)) _engine.Settings.StartMenu.Pinned.Add(app.Id);
        }

        void StartUnpin_Click(object sender, RoutedEventArgs e)
        {
            if (StartPinnedList.SelectedItem is string id) _engine.Settings.StartMenu.Pinned.Remove(id);
        }

        void StartUp_Click(object sender, RoutedEventArgs e)
        {
            var list = _engine.Settings.StartMenu.Pinned;
            int i = StartPinnedList.SelectedIndex;
            if (i > 0) { list.Move(i, i - 1); StartPinnedList.SelectedIndex = i - 1; }
        }

        // ---------- Widget pages and world clock ----------

        void PageAdd_Click(object sender, RoutedEventArgs e)
        {
            var name = NewPageName.Text.Trim();
            if (name.Length == 0 || _engine.Settings.Widgets.Pages.Contains(name)) return;
            _engine.Settings.Widgets.Pages.Add(name);
            if (string.IsNullOrEmpty(_engine.Settings.Widgets.CurrentPage)) { _engine.Settings.Widgets.CurrentPage = name; CurrentPagePicker.SelectedItem = name; }
            NewPageName.Text = "";
        }

        void PageRemove_Click(object sender, RoutedEventArgs e)
        {
            if (PageList.SelectedItem is not string name) return;
            _engine.Settings.Widgets.Pages.Remove(name);
            foreach (var w in _engine.Settings.Widgets.Items.Where(w => w.Page == name)) w.Page = "";
            if (_engine.Settings.Widgets.CurrentPage == name) _engine.Widgets.ShowPage(_engine.Settings.Widgets.Pages.FirstOrDefault() ?? "");
        }

        void CurrentPage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CurrentPagePicker.SelectedItem is string page && page != _engine.Settings.Widgets.CurrentPage) _engine.Widgets.ShowPage(page);
        }

        void WidgetZoneAdd_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is WidgetConfig c && WidgetZonePicker.SelectedValue is string id && !c.Items.Contains(id)) { c.Items.Add(id); RefreshWidget(c); }
        }

        void WidgetZoneRemove_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is WidgetConfig c && WidgetZoneList.SelectedItem is string id) { c.Items.Remove(id); RefreshWidget(c); }
        }

        // ---------- General extras ----------

        void BackupExport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export MonitorDeck settings", FileName = $"MonitorDeck settings {DateTime.Now:yyyy-MM-dd}.json", Filter = "Settings file|*.json" };
            if (dlg.ShowDialog(this) != true) return;
            _engine.Save();
            System.IO.File.Copy(AppPaths.SettingsFile, dlg.FileName, true);
            SetStatus("Settings exported.");
        }

        void BackupImport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Import MonitorDeck settings", Filter = "Settings file|*.json|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                // Make sure it really is a MonitorDeck settings file before replacing anything.
                var test = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.IO.File.ReadAllText(dlg.FileName), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (test == null) throw new InvalidOperationException("empty file");
                if (MessageBox.Show(this, "Replace all your current MonitorDeck settings with the ones in this file?", "Import settings", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                System.IO.File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".before-import", true);
                System.IO.File.Copy(dlg.FileName, AppPaths.SettingsFile, true);
                Revert_Click(sender, e);
                SetStatus("Settings imported and applied. (Your old settings were kept as settings.json.before-import.)");
            }
            catch (Exception ex) { SetStatus("Couldn't import that file: " + ex.Message); }
        }

        void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            _engine.Updater.Configure(_engine.Settings.General);
            _engine.Updater.Check(true);
        }

        void SetStatus(string text) => StatusText.Text = text;

        void ShowHotkeyStatus(string prefix)
        {
            var failures = _engine.LastHotkeyFailures;
            var msg = prefix;
            if (failures.Count > 0)
                msg += (msg.Length > 0 ? " " : "") + "These shortcuts are already used by another app: " + string.Join(", ", failures) + ".";
            SetStatus(msg);
        }

        // ---------- Navigation ----------

        /// <summary>
        /// Scrolls to a setting, puts the cursor in it and briefly highlights it (e.g. "Change city" from the
        /// weather panel goes straight to the city box). Waits until the page has been laid out.
        /// </summary>
        public void FocusSetting(string name)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (FindName(name) is not FrameworkElement el || !el.IsVisible) return;
                try
                {
                    var top = el.TransformToAncestor((Visual)Scroller.Content).Transform(new Point(0, 0)).Y;
                    Scroller.ScrollToVerticalOffset(Math.Max(0, top - Scroller.ViewportHeight / 3));
                }
                catch { el.BringIntoView(); }
                if (el is TextBox tb) { tb.Focus(); tb.SelectAll(); } else el.Focus();
                // A short glow so it's easy to spot.
                var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = ((SolidColorBrush)AppTheme.Accent).Color, ShadowDepth = 0, BlurRadius = 18, Opacity = 0 };
                el.Effect = glow;
                var pulse = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2) };
                pulse.Completed += (s, e) => el.Effect = null;
                glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, pulse);
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        public void Navigate(string pageName)
        {
            foreach (var obj in Nav.Items)
                if (obj is ListBoxItem item && (string)item.Tag == pageName) { Nav.SelectedItem = item; return; }
        }

        void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Nav.SelectedItem is not ListBoxItem item) return;
            foreach (var page in Pages)
            {
                bool show = page.Name == (string)item.Tag;
                bool wasHidden = page.Visibility != Visibility.Visible;
                page.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show && wasHidden) AnimateIn(page, 14);
            }
            Scroller.ScrollToTop();
        }

        IEnumerable<StackPanel> Pages => new[] { PageMonitors, PageHotkeys, PageWindows, PageWallpaper, PageFading, PageTaskbars, PageStart, PageWidgets, PageScenes, PageTools, PageLook, PageMouse, PageShare, PageTriggers, PageGeneral };

        /// <summary>Fades an element in while it glides up a little (new pages, the window opening).</summary>
        static void AnimateIn(FrameworkElement el, double rise)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            var move = new TranslateTransform();
            el.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(rise, 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = ease });
        }

        // ---------- Save / revert ----------

        // Changes apply as you make them. Every 0.4 s the settings are compared with the last check; once they've
        // stopped changing (so dragging a slider doesn't rebuild things on every step), only the parts that
        // differ are re-applied and saved.
        readonly System.Windows.Threading.DispatcherTimer _live = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        string _lastSeen, _lastApplied, _settingsWhenOpened;

        static string Fingerprint(AppSettings s)
        {
            try { return System.Text.Json.JsonSerializer.Serialize(s); } catch { return Guid.NewGuid().ToString(); }
        }

        void StartLiveApply()
        {
            _settingsWhenOpened = System.Text.Json.JsonSerializer.Serialize(_engine.Settings, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            _lastSeen = _lastApplied = Fingerprint(_engine.Settings);
            _live.Tick += (s, e) => LiveTick();
            _live.Start();
            Closed += (s, e) => { _live.Stop(); ApplyNow(); };
        }

        void LiveTick()
        {
            var now = Fingerprint(_engine.Settings);
            if (now != _lastSeen) { _lastSeen = now; return; } // still changing: wait until it settles
            if (now == _lastApplied) return;
            ApplyNow();
        }

        /// <summary>Applies pending changes right away (used by buttons that change several things at once).</summary>
        void ApplyNow()
        {
            _lastSeen = _lastApplied = Fingerprint(_engine.Settings);
            if (_engine.ApplyChanges()) ShowHotkeyStatus("Changes applied.");
        }

        /// <summary>
        /// Clicking a color sample opens the color wheel. The picked color goes into the same setting the
        /// sample shows (and the text box next to it), and applies live like any other change.
        /// </summary>
        void Swatch_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Border swatch) return;
            var expr = swatch.GetBindingExpression(Border.BackgroundProperty);
            var source = expr?.ResolvedSource;
            var prop = source?.GetType().GetProperty(expr.ResolvedSourcePropertyName ?? "");
            if (prop == null || prop.PropertyType != typeof(string)) return;
            string current = prop.GetValue(source) as string ?? "";
            if (string.IsNullOrWhiteSpace(current)) current = "#4C9EFF";
            var box = (swatch.Parent as Panel)?.Children.OfType<TextBox>().FirstOrDefault();
            ColorPicker.Open(swatch, current, hex =>
            {
                prop.SetValue(source, hex);
                // Some settings don't announce their changes, so refresh the sample and the text box directly.
                expr.UpdateTarget();
                box?.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            });
            e.Handled = true;
        }

        /// <summary>Puts every setting back the way it was when this window opened.</summary>
        void Revert_Click(object sender, RoutedEventArgs e)
        {
            Keyboard.ClearFocus();
            try { System.IO.File.WriteAllText(AppPaths.SettingsFile, _settingsWhenOpened); }
            catch (Exception ex) { SetStatus("Couldn't undo: " + ex.Message); return; }
            _engine.ReloadSettings();
            if (_engine.Settings.Wallpaper.Enabled) _engine.Wallpaper.Apply(false);
            DataContext = _engine.Settings;
            RefreshMonitors();
            InitExtras();
            _lastSeen = _lastApplied = Fingerprint(_engine.Settings);
            SetStatus("Everything is back the way it was when you opened this window.");
        }

        // ---------- Monitors ----------

        public void RefreshMonitors()
        {
            _monitors = Monitors.GetAll();
            var modes = DisplayConfig.Capture();

            MonitorList.Items.Clear();
            foreach (var m in _monitors)
            {
                var mode = modes.FirstOrDefault(x => string.Equals(x.DeviceName, m.DeviceName, StringComparison.OrdinalIgnoreCase));
                var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
                panel.Children.Add(new TextBlock
                {
                    Text = $"Monitor {m.Number}{(m.IsPrimary ? "  ·  main display" : "")}",
                    FontWeight = FontWeights.SemiBold,
                });
                var detail = $"{m.Bounds.Width} × {m.Bounds.Height}";
                if (mode != null) detail += $" @ {mode.Frequency} Hz  ·  {DisplayConfig.OrientationNames[Math.Clamp(mode.Orientation, 0, 3)]}";
                detail += $"  ·  position {m.Bounds.Left}, {m.Bounds.Top}  ·  {m.DeviceName.Replace(@"\\.\", "")}";
                if (mode != null && !string.IsNullOrWhiteSpace(mode.FriendlyName)) detail += $"  ·  {mode.FriendlyName}";
                panel.Children.Add(new TextBlock { Text = detail, Foreground = (System.Windows.Media.Brush)FindResource("TextDimBrush"), TextWrapping = TextWrapping.Wrap });
                MonitorList.Items.Add(panel);
            }

            var previous = (DispMonitor.SelectedItem as MonitorInfo)?.DeviceName;
            DispMonitor.ItemsSource = _monitors;
            DispMonitor.SelectedItem = _monitors.FirstOrDefault(m => m.DeviceName == previous) ?? _monitors.FirstOrDefault();

            WallpaperManager.EnsureMonitors(_engine.Settings.Wallpaper, _monitors);
            foreach (var w in _engine.Settings.Wallpaper.Monitors)
            {
                var m = _monitors.FirstOrDefault(x => string.Equals(x.DeviceName, w.DeviceName, StringComparison.OrdinalIgnoreCase));
                w.Label = m != null ? m.Label : $"{w.DeviceName.Replace(@"\\.\", "")} (not connected)";
            }
        }

        void Identify_Click(object sender, RoutedEventArgs e) => _engine.IdentifyMonitors();

        sealed class ResOption
        {
            public int W, H;
            public override string ToString() => $"{W} × {H}";
        }

        sealed class RateOption
        {
            public int Hz;
            public override string ToString() => $"{Hz} Hz";
        }

        List<(int W, int H, int Hz)> _modes = new List<(int, int, int)>();

        void DispMonitor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DispMonitor.SelectedItem is not MonitorInfo m) return;
            var current = DisplayConfig.Capture().FirstOrDefault(c => c.DeviceName == m.DeviceName);
            _modes = DisplayConfig.GetModes(m.DeviceName);

            var resolutions = _modes.Select(x => (x.W, x.H)).Distinct().Select(x => new ResOption { W = x.W, H = x.H }).ToList();
            DispRes.ItemsSource = resolutions;
            if (current != null)
            {
                DispRes.SelectedItem = resolutions.FirstOrDefault(r => (r.W == current.Width && r.H == current.Height) || (r.W == current.Height && r.H == current.Width))
                                       ?? resolutions.FirstOrDefault();
            }
            DispOrient.ItemsSource = DisplayConfig.OrientationNames;
            DispOrient.SelectedIndex = current != null ? Math.Clamp(current.Orientation, 0, 3) : 0;
        }

        void DispRes_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DispRes.SelectedItem is not ResOption r || DispMonitor.SelectedItem is not MonitorInfo m) return;
            var current = DisplayConfig.Capture().FirstOrDefault(c => c.DeviceName == m.DeviceName);
            var rates = _modes.Where(x => x.W == r.W && x.H == r.H).Select(x => x.Hz).Distinct().OrderByDescending(x => x)
                              .Select(hz => new RateOption { Hz = hz }).ToList();
            DispRate.ItemsSource = rates;
            DispRate.SelectedItem = rates.FirstOrDefault(x => current != null && x.Hz == current.Frequency) ?? rates.FirstOrDefault();
        }

        void DispApply_Click(object sender, RoutedEventArgs e)
        {
            if (DispMonitor.SelectedItem is not MonitorInfo m || DispRes.SelectedItem is not ResOption r || DispRate.SelectedItem is not RateOption hz) return;
            int orientation = Math.Max(0, DispOrient.SelectedIndex);
            _engine.ApplyDisplaySettingsWithConfirm(() => DisplayConfig.ChangeMode(m.DeviceName, r.W, r.H, hz.Hz, orientation), this);
            RefreshMonitors();
        }

        void DispPrimary_Click(object sender, RoutedEventArgs e)
        {
            if (DispMonitor.SelectedItem is not MonitorInfo m) return;
            if (m.IsPrimary) { SetStatus("That monitor is already the main display."); return; }
            _engine.ApplyDisplaySettingsWithConfirm(() => DisplayConfig.SetPrimary(m.DeviceName), this);
            RefreshMonitors();
        }

        void DisplayProfileSave_Click(object sender, RoutedEventArgs e)
        {
            var name = DisplayProfileName.Text.Trim();
            if (name.Length == 0) name = $"Display profile {_engine.Settings.DisplayProfiles.Count + 1}";
            var profile = new DisplayProfile { Name = name, Created = DateTime.Now, Displays = DisplayConfig.Capture() };
            var existing = _engine.Settings.DisplayProfiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null) _engine.Settings.DisplayProfiles[_engine.Settings.DisplayProfiles.IndexOf(existing)] = profile;
            else _engine.Settings.DisplayProfiles.Add(profile);
            _engine.Save();
            DisplayProfileName.Text = "";
            SetStatus($"Saved display profile \"{name}\".");
        }

        void DisplayProfileApply_Click(object sender, RoutedEventArgs e)
        {
            if (DisplayProfileList.SelectedItem is not DisplayProfile p) { SetStatus("Pick a display profile first."); return; }
            _engine.ApplyDisplaySettingsWithConfirm(() => DisplayConfig.Apply(p.Displays), this);
            RefreshMonitors();
        }

        void DisplayProfileDelete_Click(object sender, RoutedEventArgs e)
        {
            if (DisplayProfileList.SelectedItem is not DisplayProfile p) return;
            _engine.Settings.DisplayProfiles.Remove(p);
            _engine.Save();
        }

        // ---------- Hotkeys ----------

        static readonly Key[] ModifierOnlyKeys =
        {
            Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.RightAlt, Key.LeftShift, Key.RightShift,
            Key.LWin, Key.RWin, Key.ImeProcessed, Key.DeadCharProcessed, Key.System,
        };

        void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is not HotkeyBinding b) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab) return; // let Tab move focus
            e.Handled = true;
            if (ModifierOnlyKeys.Contains(key)) return;

            var mods = Keyboard.Modifiers;
            if (mods == ModifierKeys.None && (key == Key.Back || key == Key.Delete || key == Key.Escape))
            {
                b.Modifiers = 0;
                b.Key = 0;
                return;
            }

            uint m = 0;
            if (mods.HasFlag(ModifierKeys.Control)) m |= Win32.MOD_CONTROL;
            if (mods.HasFlag(ModifierKeys.Alt)) m |= Win32.MOD_ALT;
            if (mods.HasFlag(ModifierKeys.Shift)) m |= Win32.MOD_SHIFT;
            if (mods.HasFlag(ModifierKeys.Windows)) m |= Win32.MOD_WIN;
            b.Modifiers = m;
            b.Key = (uint)KeyInterop.VirtualKeyFromKey(key);
        }

        // While typing a shortcut, release our hotkeys so they reach the box.
        void HotkeyBox_GotFocus(object sender, RoutedEventArgs e) => _engine.SuspendHotkeys();
        void HotkeyBox_LostFocus(object sender, RoutedEventArgs e) => _engine.ResumeHotkeys();

        void HotkeyAdd_Click(object sender, RoutedEventArgs e) =>
            _engine.Settings.Hotkeys.Add(new HotkeyBinding { ActionId = "win.next-monitor" });

        void HotkeyRemove_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is HotkeyBinding b) _engine.Settings.Hotkeys.Remove(b);
        }

        void HotkeyDefaults_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "Replace all hotkeys with the defaults?", "MonitorDeck", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _engine.Settings.Hotkeys.Clear();
            foreach (var h in HotkeyBinding.Defaults()) _engine.Settings.Hotkeys.Add(h);
            SetStatus("Defaults restored.");
        }

        // ---------- Window layouts ----------

        void WindowProfileSave_Click(object sender, RoutedEventArgs e)
        {
            var name = WindowProfileName.Text.Trim();
            if (name.Length == 0) name = $"Layout {_engine.Settings.WindowProfiles.Count + 1}";
            _engine.SaveWindowLayout(name);
            WindowProfileName.Text = "";
            var p = _engine.Settings.WindowProfiles.FirstOrDefault(x => x.Name == name);
            SetStatus($"Saved layout \"{name}\" with {p?.Windows.Count ?? 0} windows.");
        }

        void WindowProfileRestore_Click(object sender, RoutedEventArgs e)
        {
            if (WindowProfileList.SelectedItem is not WindowProfile p) { SetStatus("Pick a layout first."); return; }
            int n = WindowProfiles.Restore(p);
            SetStatus($"Moved {n} of {p.Windows.Count} windows back into place.");
        }

        void WindowProfileDelete_Click(object sender, RoutedEventArgs e)
        {
            if (WindowProfileList.SelectedItem is not WindowProfile p) return;
            _engine.Settings.WindowProfiles.Remove(p);
            _engine.Save();
        }

        // ---------- Wallpaper ----------

        void SpanBrowse_Click(object sender, RoutedEventArgs e)
        {
            var path = PickImage();
            if (path != null) _engine.Settings.Wallpaper.SpanImagePath = path;
        }

        void WallpaperBrowse_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not MonitorWallpaper w) return;
            if (w.Source == "Folder")
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder of pictures" };
                if (dlg.ShowDialog(this) == true) w.Path = dlg.FolderName;
            }
            else
            {
                var path = PickImage();
                if (path == null) return;
                w.Path = path;
                w.Source = "Image";
            }
        }

        string PickImage()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a picture",
                Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|All files|*.*",
            };
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }

        void WallpaperApply_Click(object sender, RoutedEventArgs e)
        {
            if (!_engine.Settings.Wallpaper.Enabled) { SetStatus("Turn on \"Let MonitorDeck manage the desktop wallpaper\" first."); return; }
            _engine.Wallpaper.Configure(_engine.Settings.Wallpaper);
            _engine.Wallpaper.Apply(false);
            SetStatus("Wallpaper updated.");
        }

        void WallpaperNext_Click(object sender, RoutedEventArgs e)
        {
            if (!_engine.Settings.Wallpaper.Enabled) { SetStatus("Turn on \"Let MonitorDeck manage the desktop wallpaper\" first."); return; }
            _engine.Wallpaper.Apply(true);
        }

        // ---------- Triggers ----------

        void TriggerAdd_Click(object sender, RoutedEventArgs e) => _engine.Settings.Triggers.Add(new TriggerRule());

        void TriggerRemove_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is TriggerRule r) _engine.Settings.Triggers.Remove(r);
        }

        // ---------- Taskbars ----------

        void StartImageBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a Start button picture",
                Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico|All files|*.*",
            };
            if (dlg.ShowDialog(this) != true) return;
            _engine.Settings.Taskbar.StartImagePath = dlg.FileName;
            _engine.Settings.Taskbar.StartIcon = "Custom image";
            DataContext = null;
            DataContext = _engine.Settings;
        }

        void PinAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose an app or shortcut to pin",
                Filter = "Apps and shortcuts|*.exe;*.lnk;*.url|All files|*.*",
                DereferenceLinks = false,
            };
            if (dlg.ShowDialog(this) != true) return;
            if (!_engine.Settings.Taskbar.PinnedApps.Any(p => string.Equals(p, dlg.FileName, StringComparison.OrdinalIgnoreCase)))
                _engine.Settings.Taskbar.PinnedApps.Add(dlg.FileName);
            SetStatus("Pinned to the taskbars.");
        }

        void PinImport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int n = _engine.Taskbars.ImportWindowsPins();
                SetStatus(n == 0 ? "Everything pinned on Windows' taskbar is already here." : $"Added {n} app{(n == 1 ? "" : "s")} from Windows' taskbar.");
            }
            catch (Exception ex) { SetStatus("Couldn't read Windows' taskbar pins: " + ex.Message); }
        }

        void PinRemove_Click(object sender, RoutedEventArgs e)
        {
            if (PinnedList.SelectedItem is string path) _engine.Settings.Taskbar.PinnedApps.Remove(path);
        }

        // ---------- Icon groups (pinned icons that pop out of one taskbar icon) ----------

        public string[] IconGroupModes => IconGrouping.Modes;
        bool _fillingGroup;

        IconGroup SelectedIconGroup => IconGroupList?.SelectedItem as IconGroup;

        void PinnedApps_Changed(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RefreshIconGroups();

        void IconGroups_Changed(object sender, RoutedEventArgs e) => RefreshIconGroups();

        /// <summary>Shows the part of the Icon groups card that fits the chosen mode, and fills it in.</summary>
        void RefreshIconGroups()
        {
            if (AutoGroupsPanel == null) return;
            var t = _engine.Settings.Taskbar;
            bool custom = t.IconGroupMode == IconGrouping.Custom;
            AutoGroupsPanel.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
            CustomGroupsPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            AutoGroupsPanel.IsEnabled = CustomGroupsPanel.IsEnabled = t.IconGroupsOn;

            var auto = IconGrouping.AutoGroups(t.PinnedApps).Where(g => g.Apps.Count >= 2).ToList();
            AutoGroupsText.Text = auto.Count == 0
                ? "None of your pinned apps make a group yet (each kind needs two apps)."
                : string.Join("\n", auto.Select(g => $"{g.Name}: {string.Join(", ", g.Apps.Select(PinLabel))}"));

            if (IconGroupList.SelectedItem == null && t.IconGroups.Count > 0) IconGroupList.SelectedIndex = 0;
            ShowIconGroup();
        }

        static string PinLabel(string path) => System.IO.Path.GetFileNameWithoutExtension(path);

        /// <summary>Fills the right side with the selected group's name and a tick list of every pinned app.</summary>
        void ShowIconGroup()
        {
            var g = SelectedIconGroup;
            IconGroupEditor.IsEnabled = g != null;
            _fillingGroup = true;
            IconGroupName.Text = g?.Name ?? "";
            _fillingGroup = false;
            IconGroupApps.Children.Clear();
            var t = _engine.Settings.Taskbar;
            if (t.PinnedApps.Count == 0)
            {
                IconGroupApps.Children.Add(new TextBlock { Text = "Pin some apps first (in Pinned apps above).", Opacity = 0.7 });
                return;
            }
            foreach (var path in t.PinnedApps)
            {
                var p = path;
                var other = t.IconGroups.FirstOrDefault(x => x != g && x.Apps.Any(a => string.Equals(a, p, StringComparison.OrdinalIgnoreCase)));
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var icon = Shell.Icon(p, 32) ?? TaskbarWindow.FileIcon(p);
                if (icon != null) row.Children.Add(new Image { Source = icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) });
                row.Children.Add(new TextBlock { Text = PinLabel(p), VerticalAlignment = VerticalAlignment.Center });
                if (other != null) row.Children.Add(new TextBlock { Text = $"  (in {other.Name})", Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
                var box = new CheckBox
                {
                    Content = row, Margin = new Thickness(0, 3, 0, 3),
                    IsChecked = g != null && g.Apps.Any(a => string.Equals(a, p, StringComparison.OrdinalIgnoreCase)),
                };
                box.Click += (s, e) =>
                {
                    if (g == null) return;
                    if (box.IsChecked == true)
                    {
                        // An app lives in one group only: take it out of any other group first.
                        foreach (var x in t.IconGroups)
                            foreach (var a in x.Apps.Where(a => string.Equals(a, p, StringComparison.OrdinalIgnoreCase)).ToList()) x.Apps.Remove(a);
                        g.Apps.Add(p);
                    }
                    else foreach (var a in g.Apps.Where(a => string.Equals(a, p, StringComparison.OrdinalIgnoreCase)).ToList()) g.Apps.Remove(a);
                    ShowIconGroup();
                };
                IconGroupApps.Children.Add(box);
            }
        }

        void IconGroupList_Changed(object sender, SelectionChangedEventArgs e) => ShowIconGroup();

        void IconGroupName_Changed(object sender, TextChangedEventArgs e)
        {
            if (_fillingGroup || SelectedIconGroup is not IconGroup g) return;
            g.Name = IconGroupName.Text;
        }

        void IconGroupNew_Click(object sender, RoutedEventArgs e)
        {
            var groups = _engine.Settings.Taskbar.IconGroups;
            int n = groups.Count + 1;
            while (groups.Any(x => x.Name == $"Group {n}")) n++;
            var g = new IconGroup { Name = $"Group {n}" };
            groups.Add(g);
            IconGroupList.SelectedItem = g;
            IconGroupName.Focus();
            IconGroupName.SelectAll();
        }

        void IconGroupDelete_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedIconGroup is not IconGroup g) return;
            var groups = _engine.Settings.Taskbar.IconGroups;
            int i = groups.IndexOf(g);
            groups.Remove(g);
            if (groups.Count > 0) IconGroupList.SelectedIndex = Math.Min(i, groups.Count - 1);
            ShowIconGroup();
        }

        void IconGroupUp_Click(object sender, RoutedEventArgs e) => MoveIconGroup(-1);
        void IconGroupDown_Click(object sender, RoutedEventArgs e) => MoveIconGroup(1);

        void MoveIconGroup(int by)
        {
            if (SelectedIconGroup is not IconGroup g) return;
            var groups = _engine.Settings.Taskbar.IconGroups;
            int i = groups.IndexOf(g), j = i + by;
            if (j < 0 || j >= groups.Count) return;
            groups.Move(i, j);
            IconGroupList.SelectedItem = g;
        }

        /// <summary>Copies the automatic groups into your own groups, so they can be renamed and changed.</summary>
        void IconGroupsCopyAuto_Click(object sender, RoutedEventArgs e)
        {
            var t = _engine.Settings.Taskbar;
            var auto = IconGrouping.AutoGroups(t.PinnedApps).Where(g => g.Apps.Count >= 2).ToList();
            if (auto.Count == 0) { SetStatus("There are no automatic groups to copy yet."); return; }
            t.IconGroups.Clear();
            foreach (var g in auto) t.IconGroups.Add(new IconGroup { Name = g.Name, Apps = new System.Collections.ObjectModel.ObservableCollection<string>(g.Apps) });
            t.IconGroupMode = IconGrouping.Custom;
            IconGroupModePicker.SelectedItem = IconGrouping.Custom;
            IconGroupList.SelectedIndex = 0;
            RefreshIconGroups();
            SetStatus($"Copied {auto.Count} group{(auto.Count == 1 ? "" : "s")}. Rename them or tick and untick apps to change them.");
        }

        // ---------- Desktop widgets ----------

        WidgetConfig SelectedWidget => WidgetList.SelectedItem as WidgetConfig;

        void WidgetAdd_Click(object sender, RoutedEventArgs e)
        {
            var type = NewWidgetType.SelectedItem as string ?? WidgetConfig.Clock;
            var c = _engine.Widgets.Add(type);
            WidgetList.SelectedItem = c;
            SetStatus($"Added a {type.ToLowerInvariant()} widget to your desktop.");
        }

        void WidgetRemove_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is WidgetConfig c) _engine.Widgets.Remove(c);
        }

        void WidgetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool any = SelectedWidget != null;
            WidgetEditor.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            WidgetEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            if (any) AnimateIn(WidgetEditor, 8);
        }

        /// <summary>Called when someone picks "Edit widget" on a widget's right-click menu.</summary>
        void SelectWidget(WidgetConfig c)
        {
            Navigate("PageWidgets");
            WidgetList.SelectedItem = c;
            WidgetList.ScrollIntoView(c);
        }

        void WidgetPickPhoto_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is not WidgetConfig c) return;
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a photo", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff|All files|*.*" };
            if (dlg.ShowDialog(this) == true) c.Path = dlg.FileName;
        }

        void WidgetPickFolder_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is not WidgetConfig c) return;
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder of photos for a slideshow" };
            if (dlg.ShowDialog(this) == true) c.Path = dlg.FolderName;
        }

        void LauncherAddFile_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is not WidgetConfig c) return;
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Add apps or files", Filter = "Apps and shortcuts|*.exe;*.lnk;*.url|All files|*.*", Multiselect = true, DereferenceLinks = false };
            if (dlg.ShowDialog(this) != true) return;
            foreach (var f in dlg.FileNames) if (!c.Items.Contains(f)) c.Items.Add(f);
            RefreshWidget(c);
        }

        void LauncherAddFolder_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is not WidgetConfig c) return;
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Add a folder" };
            if (dlg.ShowDialog(this) != true) return;
            if (!c.Items.Contains(dlg.FolderName)) c.Items.Add(dlg.FolderName);
            RefreshWidget(c);
        }

        void LauncherAddLink_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is not WidgetConfig c) return;
            var link = LauncherLink.Text.Trim();
            if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") || string.IsNullOrEmpty(uri.Host))
            {
                SetStatus("Type a full web address, like https://example.com");
                return;
            }
            c.Items.Add(uri.ToString());
            LauncherLink.Text = "https://";
            RefreshWidget(c);
        }

        void LauncherRemove_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is not WidgetConfig c || LauncherList.SelectedItem is not string item) return;
            c.Items.Remove(item);
            RefreshWidget(c);
        }

        /// <summary>Web page widget: one-click AI chat sites.</summary>
        void WidgetWebPick_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is not WidgetConfig c || sender is not Button b) return;
            c.Text = b.Tag as string;
            c.Title = b.Content as string;
        }

        /// <summary>The launcher list isn't a watched property, so nudge the widget to redraw.</summary>
        static void RefreshWidget(WidgetConfig c)
        {
            var title = c.Title;
            c.Title = title + " ";
            c.Title = title;
        }

        void WidgetPreset_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedWidget is not WidgetConfig c || sender is not Button b) return;
            switch (b.Tag as string)
            {
                case "dark": c.Background = "#1B1D24"; c.Foreground = "#FFFFFF"; c.Opacity = 40; c.Blur = true; break;
                case "light": c.Background = "#F4F6FA"; c.Foreground = "#16181F"; c.Opacity = 45; c.Blur = true; c.Accent = "#2F6FDB"; break;
                case "solid": c.Background = "#1E212A"; c.Foreground = "#EEF0F5"; c.Opacity = 100; c.Blur = false; break;
                case "accent": c.Background = "#2F6FDB"; c.Foreground = "#FFFFFF"; c.Accent = "#FFFFFF"; c.Opacity = 90; c.Blur = false; break;
                case "clear": c.Opacity = 0; c.Blur = false; break;
            }
        }

        // ---------- Title bar buttons ----------

        void TitleButtonAdd_Click(object sender, RoutedEventArgs e)
        {
            if (_engine.Settings.TitleBar.Buttons.Count >= 6) { SetStatus("Up to 6 title bar buttons."); return; }
            _engine.Settings.TitleBar.Buttons.Add(new ActionSlot { ActionId = "win.center" });
        }

        void TitleButtonRemove_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is ActionSlot slot) _engine.Settings.TitleBar.Buttons.Remove(slot);
        }

        // ---------- General ----------

        void OpenFolder_Click(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", AppPaths.DataDir);
        void Exit_Click(object sender, RoutedEventArgs e) => _engine.Exit();
    }
}
