using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using MonitorDeck.Native;
using MonitorDeck.UI;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Daily wallpaper (Bing's picture of the day), a different picture for each time of day, and live
    /// (animated or video) wallpaper drawn behind the desktop icons.
    /// </summary>
    public sealed class WallpaperExtrasManager : IDisposable
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        readonly Engine _engine;
        readonly DispatcherTimer _minute = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        readonly List<LiveWallpaperWindow> _live = new List<LiveWallpaperWindow>();
        WallpaperExtras _s;
        string _lastScheduled, _liveSignature;
        DateTime _lastDaily;
        bool _livePaused;

        public static string DailyFolder => Path.Combine(AppPaths.DataDir, "daily");

        public WallpaperExtrasManager(Engine engine)
        {
            _engine = engine;
            _minute.Tick += (s, e) => Tick();
            Microsoft.Win32.SystemEvents.PowerModeChanged += (s, e) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(UpdateLivePause));
        }

        public void Configure(WallpaperExtras s)
        {
            _s = s;
            _lastScheduled = null;
            if (s.DailyEnabled || s.ScheduleEnabled || s.LiveEnabled) _minute.Start(); else _minute.Stop();
            // Only restart the live wallpaper when one of its own settings changed.
            string live = $"{s.LiveEnabled}|{s.LiveKind}|{s.LiveVideo}|{s.LiveColor1}|{s.LiveColor2}|{s.LiveMuted}";
            if (live != _liveSignature) { _liveSignature = live; RebuildLive(); }
            Tick();
        }

        void Tick()
        {
            if (_s == null) return;
            if (_s.ScheduleEnabled) ApplySchedule();
            else if (_s.DailyEnabled && (DateTime.Now - _lastDaily).TotalHours >= 3) RefreshDaily(false);
            UpdateLivePause();
        }

        // ---------------- time of day ----------------

        /// <summary>The picture for the current time of day (the most recent slot that has started).</summary>
        string ScheduledImage()
        {
            var slots = new List<(int Hour, string Path)>
            {
                (_s.MorningHour, _s.MorningImage), (_s.DayHour, _s.DayImage), (_s.EveningHour, _s.EveningImage), (_s.NightHour, _s.NightImage),
            }.Where(x => !string.IsNullOrWhiteSpace(x.Path) && File.Exists(x.Path)).OrderBy(x => x.Hour).ToList();
            if (slots.Count == 0) return null;
            int h = DateTime.Now.Hour;
            var current = slots.LastOrDefault(x => x.Hour <= h);
            return current.Path ?? slots.Last().Path; // before the first slot: still "night"
        }

        void ApplySchedule()
        {
            var img = ScheduledImage();
            if (img == null || img == _lastScheduled) return;
            _lastScheduled = img;
            WallpaperManager.SetImageEverywhere(img);
        }

        // ---------------- daily picture ----------------

        /// <summary>Downloads today's Bing picture (once a day) and makes it the wallpaper.</summary>
        public async void RefreshDaily(bool force)
        {
            if (_s == null || (!_s.DailyEnabled && !force)) return;
            _lastDaily = DateTime.Now;
            try
            {
                Directory.CreateDirectory(DailyFolder);
                string file = Path.Combine(DailyFolder, DateTime.Today.ToString("yyyy-MM-dd") + ".jpg");
                if (!File.Exists(file) || force)
                {
                    string market = string.IsNullOrWhiteSpace(_s.DailyMarket) ? "en-US" : _s.DailyMarket.Trim();
                    using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://www.bing.com/HPImageArchive.aspx?format=js&idx=0&n=1&mkt=" + Uri.EscapeDataString(market)));
                    var image = doc.RootElement.GetProperty("images")[0];
                    string urlBase = image.GetProperty("urlbase").GetString();
                    // Ask for the full 4K picture; fall back to the normal one.
                    byte[] bytes;
                    try { bytes = await Http.GetByteArrayAsync("https://www.bing.com" + urlBase + "_UHD.jpg"); }
                    catch { bytes = await Http.GetByteArrayAsync("https://www.bing.com" + image.GetProperty("url").GetString()); }
                    await File.WriteAllBytesAsync(file, bytes);
                    // Keep the last two weeks only.
                    foreach (var old in new DirectoryInfo(DailyFolder).GetFiles("*.jpg").OrderByDescending(f => f.Name).Skip(14)) old.Delete();
                    if (image.TryGetProperty("copyright", out var credit)) File.WriteAllText(Path.ChangeExtension(file, ".txt"), credit.GetString());
                }
                WallpaperManager.SetImageEverywhere(file);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Daily wallpaper");
                _lastDaily = DateTime.Now.AddHours(-2.5); // try again in ~30 minutes
            }
        }

        /// <summary>Today's picture credit (photographer / place), if known.</summary>
        public static string DailyCredit()
        {
            try
            {
                var f = Path.Combine(DailyFolder, DateTime.Today.ToString("yyyy-MM-dd") + ".txt");
                return File.Exists(f) ? File.ReadAllText(f) : "";
            }
            catch { return ""; }
        }

        // ---------------- live wallpaper ----------------

        void RebuildLive()
        {
            foreach (var w in _live) w.Close();
            _live.Clear();
            if (_s?.LiveEnabled != true) return;
            var host = DesktopHost.Find();
            if (host == IntPtr.Zero) { Log.Info("Live wallpaper: couldn't find the desktop window."); return; }
            foreach (var m in Monitors.GetAll())
            {
                try
                {
                    var w = new LiveWallpaperWindow(_s, m, host);
                    _live.Add(w);
                }
                catch (Exception ex) { Log.Error(ex, "Live wallpaper"); }
            }
            _livePaused = false;
            UpdateLivePause();
        }

        public void OnForeground(IntPtr h) => UpdateLivePause();

        /// <summary>Pauses the animation while a game or video is full screen, or on battery (saves power).</summary>
        void UpdateLivePause()
        {
            if (_live.Count == 0 || _s == null) return;
            bool pause = false;
            if (_s.LivePauseOnBattery)
            {
                var p = System.Windows.Forms.SystemInformation.PowerStatus;
                pause |= p.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
            }
            if (_s.LivePauseFullscreen)
            {
                var fg = Win32.GetForegroundWindow();
                if (fg != IntPtr.Zero && !WindowUtil.IsShell(fg) && !WindowUtil.IsOwn(fg))
                    pause |= WindowUtil.IsFullscreen(fg, Monitors.FromWindow(fg));
            }
            if (pause == _livePaused) return;
            _livePaused = pause;
            foreach (var w in _live) w.SetPaused(pause);
        }

        public void Dispose()
        {
            _minute.Stop();
            foreach (var w in _live) w.Close();
            _live.Clear();
            // Make Windows redraw the normal wallpaper where the live one was.
            DesktopHost.Refresh();
        }
    }

    /// <summary>Finds the window that sits behind the desktop icons, where live wallpaper is drawn.</summary>
    static class DesktopHost
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool SystemParametersInfo(uint action, uint param, string value, uint flags);

        public static IntPtr Find()
        {
            var progman = Win32.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return IntPtr.Zero;
            // Asks Explorer to create the layer between the wallpaper and the icons.
            SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _);

            // Windows 11 24H2 and later: the layer is a child of Progman.
            var child = Win32.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (child != IntPtr.Zero) return child;

            // Earlier versions: it's the top-level WorkerW right after the one that holds the icons.
            IntPtr found = IntPtr.Zero;
            Win32.EnumWindows((h, l) =>
            {
                if (Win32.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                    found = Win32.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>Redraws the normal wallpaper.</summary>
        public static void Refresh()
        {
            try { SystemParametersInfo(0x0014 /* SPI_SETDESKWALLPAPER */, 0, null, 0); } catch { }
        }
    }
}
