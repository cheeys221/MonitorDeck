using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Your own scripts as MonitorDeck actions. Anything in the scripts folder (PowerShell .ps1, batch .bat/.cmd,
    /// programs and shortcuts) shows up in hotkeys, triggers, scenes and the command palette as "Run script".
    /// A custom-text widget can show a script's output with {script:name}.
    /// </summary>
    public static class Scripts
    {
        static readonly string[] Kinds = { ".ps1", ".bat", ".cmd", ".exe", ".lnk", ".vbs", ".py" };
        static readonly ConcurrentDictionary<string, (DateTime When, string Text)> Outputs = new ConcurrentDictionary<string, (DateTime, string)>(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentDictionary<string, bool> Running = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public static ScriptSettings Settings { get; set; }

        public static string Folder
        {
            get
            {
                var dir = Settings?.Folder;
                if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(AppPaths.DataDir, "Scripts");
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "Example - say hello.ps1"),
                        "# Scripts in this folder become MonitorDeck actions (hotkeys, triggers, scenes, command palette).\r\n" +
                        "# Anything a script prints can be shown in a Custom text widget with {script:Example - say hello}.\r\n" +
                        "\"Hello from PowerShell at $(Get-Date -Format t)\"\r\n");
                }
                return dir;
            }
        }

        public static List<string> List()
        {
            if (Settings?.Enabled == false) return new List<string>();
            try { return Directory.EnumerateFiles(Folder).Where(f => Kinds.Contains(Path.GetExtension(f).ToLowerInvariant())).Select(Path.GetFileNameWithoutExtension).OrderBy(n => n).ToList(); }
            catch { return new List<string>(); }
        }

        static string PathOf(string name) =>
            Directory.EnumerateFiles(Folder).FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name?.Trim(), StringComparison.OrdinalIgnoreCase)
                                                                 && Kinds.Contains(Path.GetExtension(f).ToLowerInvariant()));

        static ProcessStartInfo StartInfo(string file, bool capture)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            ProcessStartInfo psi = ext switch
            {
                // Your own script from your own scripts folder, so Windows' "unsigned script" block is skipped for it.
                ".ps1" => new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{file}\""),
                ".bat" or ".cmd" => new ProcessStartInfo("cmd.exe", $"/c \"\"{file}\"\""),
                ".py" => new ProcessStartInfo("py.exe", $"\"{file}\""),
                ".vbs" => new ProcessStartInfo("cscript.exe", $"//nologo \"{file}\""),
                _ => new ProcessStartInfo(file) { UseShellExecute = true },
            };
            if (ext != ".exe" && ext != ".lnk")
            {
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = capture;
                if (capture) psi.StandardOutputEncoding = System.Text.Encoding.UTF8;
                psi.WorkingDirectory = Path.GetDirectoryName(file);
            }
            return psi;
        }

        /// <summary>Runs a script by name (without waiting for it).</summary>
        public static void Run(string name)
        {
            if (Settings?.Enabled == false) return;
            var file = PathOf(name);
            if (file == null) { Log.Info("No script named " + name); return; }
            try { Process.Start(StartInfo(file, false)); }
            catch (Exception ex) { Log.Error(ex, "Script " + name); }
        }

        /// <summary>Makes the next <see cref="Output"/> call run the script again right away.</summary>
        public static void Refresh(string name)
        {
            if (Outputs.TryGetValue(name, out var cached)) Outputs[name] = (DateTime.MinValue, cached.Text);
        }

        /// <summary>Makes every script widget run its script again right away (e.g. after switching °C/°F).</summary>
        public static void RefreshAll()
        {
            foreach (var key in Outputs.Keys) Refresh(key);
        }

        /// <summary>Writes the example script a new Status board widget starts with, if it isn't there.</summary>
        public static void EnsureStatusExample()
        {
            try
            {
                var file = Path.Combine(Folder, "Example - status board.ps1");
                if (File.Exists(file)) return;
                File.WriteAllText(file,
                    "# A Status board widget shows what a script like this prints (JSON). Copy it and check anything you like:\r\n" +
                    "# a server, a website, a backup. status can be ok, warn or error. The widget re-runs the script every 30 seconds.\r\n" +
                    "[Console]::OutputEncoding = [Text.Encoding]::UTF8\r\n" +
                    "$online = Test-Connection 1.1.1.1 -Count 1 -Quiet\r\n" +
                    "$c = Get-PSDrive C\r\n" +
                    "$used = $c.Used / ($c.Used + $c.Free)\r\n" +
                    "@{\r\n" +
                    "  title = 'This PC'\r\n" +
                    "  status = $(if ($online) { 'ok' } else { 'error' })\r\n" +
                    "  summary = $(if ($online) { 'Online' } else { 'No internet' })\r\n" +
                    "  rows = @(@{ label = 'Internet'; value = $(if ($online) { 'Connected' } else { 'Offline' }); status = $(if ($online) { 'ok' } else { 'error' }) })\r\n" +
                    "  bars = @(@{ label = 'Disk C:'; value = [math]::Round($used, 3); text = ('{0:N0} GB free' -f ($c.Free / 1GB)) })\r\n" +
                    "  note = 'Checked ' + (Get-Date -Format t)\r\n" +
                    "} | ConvertTo-Json -Depth 5 -Compress\r\n");
            }
            catch (Exception ex) { Log.Error(ex, "Status board example"); }
        }

        /// <summary>A script's latest output for widgets (re-run in the background at most every 30 seconds).</summary>
        public static string Output(string name)
        {
            if (Settings?.Enabled == false) return "";
            Outputs.TryGetValue(name, out var cached);
            if ((DateTime.Now - cached.When).TotalSeconds >= 30 && Running.TryAdd(name, true))
            {
                Task.Run(() =>
                {
                    try
                    {
                        var file = PathOf(name);
                        if (file == null) { Outputs[name] = (DateTime.Now, "(no script named " + name + ")"); return; }
                        using var p = Process.Start(StartInfo(file, true));
                        string text = p.StartInfo.RedirectStandardOutput ? p.StandardOutput.ReadToEnd() : "";
                        if (!p.WaitForExit(20000)) try { p.Kill(); } catch { }
                        Outputs[name] = (DateTime.Now, text.Trim());
                    }
                    catch (Exception ex) { Outputs[name] = (DateTime.Now, "(script error: " + ex.Message + ")"); }
                    finally { Running.TryRemove(name, out _); }
                });
            }
            return cached.Text ?? "…";
        }
    }

    /// <summary>
    /// Keeps your settings in a folder that another program syncs (OneDrive, Dropbox, a USB stick) so every PC
    /// with MonitorDeck shares them. Newer settings found there are offered when MonitorDeck starts.
    /// </summary>
    public sealed class SettingsSync
    {
        readonly Engine _e;
        public SettingsSync(Engine e) { _e = e; }

        string Remote => Path.Combine(_e.Settings.Pro.Sync.Folder, "MonitorDeck-settings.json");

        bool Ready => _e.Settings.Pro.Sync.Enabled && Directory.Exists(_e.Settings.Pro.Sync.Folder ?? "");

        /// <summary>After saving: copy the settings to the sync folder.</summary>
        public void Push()
        {
            if (!Ready) return;
            try
            {
                File.Copy(AppPaths.SettingsFile, Remote, true);
                _e.Settings.Pro.Sync.LastSync = File.GetLastWriteTimeUtc(Remote);
            }
            catch (Exception ex) { Log.Error(ex, "Settings sync"); }
        }

        /// <summary>At startup: if another PC saved newer settings, offer to use them.</summary>
        public void CheckForNewer()
        {
            if (!Ready || !File.Exists(Remote)) return;
            try
            {
                var remote = File.GetLastWriteTimeUtc(Remote);
                if (remote <= _e.Settings.Pro.Sync.LastSync.AddSeconds(2) || remote <= File.GetLastWriteTimeUtc(AppPaths.SettingsFile)) return;
                var answer = System.Windows.MessageBox.Show($"Newer MonitorDeck settings were saved on another PC ({remote.ToLocalTime():g}).\n\nUse them here?",
                    "MonitorDeck sync", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
                if (answer != System.Windows.MessageBoxResult.Yes) { _e.Settings.Pro.Sync.LastSync = remote; _e.Save(); return; }
                File.Copy(AppPaths.SettingsFile, AppPaths.SettingsFile + ".before-sync", true);
                File.Copy(Remote, AppPaths.SettingsFile, true);
                _e.ReloadSettings();
                _e.Settings.Pro.Sync.LastSync = remote;
            }
            catch (Exception ex) { Log.Error(ex, "Settings sync"); }
        }
    }
}
