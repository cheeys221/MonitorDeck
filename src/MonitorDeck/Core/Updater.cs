using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Checks a GitHub repository you choose for a newer release that includes MonitorDeckSetup.exe, and
    /// offers to download and install it. Nothing is downloaded or run without asking first.
    /// </summary>
    public sealed class Updater
    {
        static readonly HttpClient Http = CreateClient();
        readonly Engine _engine;
        readonly DispatcherTimer _startupDelay = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        GeneralExtras _s;
        bool _busy;

        static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MonitorDeck-Updater");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return c;
        }

        public Updater(Engine engine)
        {
            _engine = engine;
            _startupDelay.Tick += (s, e) => { _startupDelay.Stop(); Check(false); };
        }

        public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

        public void Configure(GeneralExtras s)
        {
            _s = s;
            if (s.AutoUpdate && !string.IsNullOrWhiteSpace(s.UpdateRepo) && (DateTime.Now - s.LastUpdateCheck).TotalHours > 20)
                _startupDelay.Start();
        }

        /// <summary>Looks for a newer version. <paramref name="manual"/> also reports "you're up to date" and errors.</summary>
        public async void Check(bool manual)
        {
            if (_busy || _s == null) return;
            var repo = (_s.UpdateRepo ?? "").Trim().Trim('/');
            if (repo.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) repo = repo.Substring(19);
            if (repo.Count(c => c == '/') != 1)
            {
                if (manual) MessageBox.Show("Set the GitHub repository for updates (like owner/MonitorDeck) in Settings › General first.", "MonitorDeck updates");
                return;
            }
            _busy = true;
            try
            {
                _s.LastUpdateCheck = DateTime.Now;
                using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest"));
                var root = doc.RootElement;
                string tag = root.GetProperty("tag_name").GetString() ?? "";
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) { if (manual) MessageBox.Show($"The latest release ({tag}) doesn't have a version number I understand.", "MonitorDeck updates"); return; }
                var current = new Version(Current.Major, Current.Minor, Math.Max(0, Current.Build));
                if (latest <= current)
                {
                    if (manual) MessageBox.Show($"You're up to date (version {current}).", "MonitorDeck updates");
                    return;
                }
                if (!manual && _s.SkippedVersion == latest.ToString()) return;

                string url = null;
                foreach (var a in root.GetProperty("assets").EnumerateArray())
                {
                    var name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0)
                        url = a.GetProperty("browser_download_url").GetString();
                }
                if (url == null) { if (manual) MessageBox.Show($"Version {latest} is out, but it has no MonitorDeckSetup.exe to download.", "MonitorDeck updates"); return; }

                var answer = MessageBox.Show($"MonitorDeck {latest} is available (you have {current}).\n\nDownload and install it now? MonitorDeck will restart.",
                    "MonitorDeck update", MessageBoxButton.YesNoCancel, MessageBoxImage.Information);
                if (answer == MessageBoxResult.No) { _s.SkippedVersion = latest.ToString(); _engine.Save(); return; }
                if (answer != MessageBoxResult.Yes) return;

                string file = Path.Combine(Path.GetTempPath(), $"MonitorDeckSetup-{latest}.exe");
                await File.WriteAllBytesAsync(file, await Http.GetByteArrayAsync(url));
                Process.Start(new ProcessStartInfo(file, "--quiet") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Update check");
                if (manual) MessageBox.Show("Couldn't check for updates: " + ex.Message, "MonitorDeck updates");
            }
            finally
            {
                _busy = false;
                _engine.Save();
            }
        }
    }
}
