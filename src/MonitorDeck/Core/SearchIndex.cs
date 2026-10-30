using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorDeck.Core
{
    /// <summary>
    /// The files and folders in your own folders (Desktop, Documents, Downloads, Pictures, Music, Videos,
    /// OneDrive), listed in the background so Start menu search can find them instantly. Kept for ten minutes,
    /// then listed again the next time it's needed. Skips hidden and system items and build/package folders.
    /// </summary>
    public static class FileIndex
    {
        public sealed class Entry { public string Name; public string Path; public bool Folder; }

        static List<Entry> _entries = new List<Entry>();
        static DateTime _builtAt = DateTime.MinValue;
        static int _building;
        public static bool Ready => _builtAt != DateTime.MinValue;
        /// <summary>Raised (on a background thread) when a fresh list is ready.</summary>
        public static event Action Updated;

        const int MaxEntries = 60000, MaxDepth = 7;
        static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", ".git", ".svn", ".vs", ".idea", "bin", "obj", "packages", "__pycache__", ".venv", "venv", "$RECYCLE.BIN",
        };

        /// <summary>Starts listing in the background if there's no list yet or it's old.</summary>
        public static void Warm()
        {
            if ((DateTime.Now - _builtAt).TotalMinutes < 10) return;
            if (Interlocked.Exchange(ref _building, 1) == 1) return;
            Task.Run(() =>
            {
                try
                {
                    var list = new List<Entry>();
                    // Folders already listed (OneDrive often holds Documents and Pictures, so roots overlap).
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var root in Roots())
                        if (!string.IsNullOrEmpty(root) && Directory.Exists(root) && seen.Add(Path.GetFullPath(root).TrimEnd('\\'))) Walk(root, 0, list, seen);
                    _entries = list;
                    _builtAt = DateTime.Now;
                    Updated?.Invoke();
                }
                catch (Exception ex) { Log.Error(ex, "File index"); }
                finally { Interlocked.Exchange(ref _building, 0); }
            });
        }

        static IEnumerable<string> Roots()
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            yield return KnownFolders.Downloads;
            yield return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
            if (!string.IsNullOrEmpty(oneDrive)) yield return oneDrive;
        }

        static void Walk(string dir, int depth, List<Entry> list, HashSet<string> seen)
        {
            if (list.Count >= MaxEntries) return;
            IEnumerable<string> items;
            try { items = Directory.EnumerateFileSystemEntries(dir); } catch { return; }
            foreach (var p in items)
            {
                if (list.Count >= MaxEntries) return;
                FileAttributes a;
                try { a = File.GetAttributes(p); } catch { continue; }
                if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                bool folder = (a & FileAttributes.Directory) != 0;
                var name = Path.GetFileName(p);
                if (folder && SkipDirs.Contains(name)) continue;
                if (folder && !seen.Add(p.TrimEnd('\\'))) continue; // a root listed on its own
                list.Add(new Entry { Name = name, Path = p, Folder = folder });
                // Don't wander through links/junctions (they can loop) or too deep.
                if (folder && depth < MaxDepth && (a & FileAttributes.ReparsePoint) == 0) Walk(p, depth + 1, list, seen);
            }
        }

        /// <summary>Files and folders whose names contain every word, best matches first.</summary>
        public static List<Entry> Find(string query, int max)
        {
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return new List<Entry>();
            var list = _entries;
            return list.Where(e => words.All(w => e.Name.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0))
                       .OrderBy(e => e.Name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
                       .ThenBy(e => e.Folder ? 0 : 1)
                       .ThenBy(e => e.Name.Length)
                       .Take(max).ToList();
        }
    }

    /// <summary>Windows' known folders that .NET doesn't name (Downloads).</summary>
    public static class KnownFolders
    {
        public static string Downloads
        {
            get
            {
                try
                {
                    if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var p) == 0) return p;
                }
                catch { }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);
    }

    /// <summary>Windows Settings pages and Control Panel tools, by name and a few words people search for.</summary>
    public static class SettingsCatalog
    {
        public sealed class Item { public string Name; public string Target; public string Words; public bool Classic; }

        public static readonly Item[] All =
        {
            S("Display", "ms-settings:display", "screen resolution scale brightness monitor"),
            S("Sound", "ms-settings:sound", "audio volume speakers microphone output input"),
            S("Bluetooth & devices", "ms-settings:bluetooth", "pair headphones mouse keyboard"),
            S("Wi-Fi", "ms-settings:network-wifi", "wifi wireless network internet"),
            S("Network & internet", "ms-settings:network", "ethernet vpn proxy"),
            S("Personalization", "ms-settings:personalization", "look theme"),
            S("Background", "ms-settings:personalization-background", "wallpaper desktop picture"),
            S("Colors", "ms-settings:colors", "accent dark mode light mode"),
            S("Themes", "ms-settings:themes", "cursor sounds desktop icons"),
            S("Taskbar settings", "ms-settings:taskbar", "tray system icons"),
            S("Lock screen", "ms-settings:lockscreen", ""),
            S("Installed apps", "ms-settings:appsfeatures", "uninstall programs remove"),
            S("Default apps", "ms-settings:defaultapps", "open with browser file types"),
            S("Startup apps", "ms-settings:startupapps", "run at sign in boot"),
            S("Your info", "ms-settings:yourinfo", "account picture user"),
            S("Sign-in options", "ms-settings:signinoptions", "password pin hello fingerprint face"),
            S("Date & time", "ms-settings:dateandtime", "clock time zone"),
            S("Language & region", "ms-settings:regionlanguage", "keyboard layout locale format"),
            S("Windows Update", "ms-settings:windowsupdate", "updates patch upgrade"),
            S("Privacy & security", "ms-settings:privacy", "permissions location camera"),
            S("Windows Security", "windowsdefender:", "antivirus defender firewall virus"),
            S("Power & battery", "ms-settings:powersleep", "sleep battery saver screen off"),
            S("Storage", "ms-settings:storagesense", "disk space cleanup drive"),
            S("Notifications", "ms-settings:notifications", "alerts do not disturb focus"),
            S("Mouse", "ms-settings:mousetouchpad", "pointer scroll touchpad"),
            S("Typing", "ms-settings:typing", "keyboard autocorrect"),
            S("Printers & scanners", "ms-settings:printers", "print scanner"),
            S("About this PC", "ms-settings:about", "system specs rename computer name version"),
            S("Gaming", "ms-settings:gaming-gamebar", "game bar game mode xbox"),
            S("Accessibility", "ms-settings:easeofaccess", "magnifier narrator text size contrast"),
            S("Night light", "ms-settings:nightlight", "blue light warm"),
            S("Multitasking", "ms-settings:multitasking", "snap windows virtual desktops alt tab"),
            S("Clipboard", "ms-settings:clipboard", "history copy paste"),
            S("Recovery", "ms-settings:recovery", "reset restore advanced startup"),
            S("Graphics", "ms-settings:display-advancedgraphics", "gpu hdr"),
            S("Apps for websites", "ms-settings:appsforwebsites", ""),
            C("Control Panel", "control", "classic settings"),
            C("Device Manager", "devmgmt.msc", "drivers hardware"),
            C("Task Manager", "taskmgr.exe", "processes performance end task"),
            C("Disk Management", "diskmgmt.msc", "partitions format drive"),
            C("Programs and Features", "appwiz.cpl", "uninstall programs"),
            C("Network Connections", "ncpa.cpl", "adapters ethernet ip"),
            C("System Properties", "sysdm.cpl", "environment variables computer name remote"),
            C("Services", "services.msc", "service startup type"),
            C("Event Viewer", "eventvwr.msc", "logs errors"),
            C("Registry Editor", "regedit.exe", "registry"),
            C("Power Options", "powercfg.cpl", "power plan"),
            C("Sound (classic)", "mmsys.cpl", "playback recording devices"),
            C("Mouse properties", "main.cpl", "pointer speed double click"),
            C("Internet Options", "inetcpl.cpl", "proxy"),
            C("User Accounts", "netplwiz", "users passwords"),
            C("Fonts", "shell:Fonts", "typeface"),
            C("Recycle Bin", "shell:RecycleBinFolder", "trash deleted"),
            C("Devices and Printers", "shell:::{A8A91A66-3A7D-4424-8D24-04E180695C7A}", "printers devices"),
            C("Computer Management", "compmgmt.msc", "admin tools"),
            C("Disk Cleanup", "cleanmgr.exe", "free space"),
        };

        static Item S(string n, string t, string w) => new Item { Name = n, Target = t, Words = w };
        static Item C(string n, string t, string w) => new Item { Name = n, Target = t, Words = w, Classic = true };

        public static List<Item> Find(string query, int max)
        {
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return new List<Item>();
            return All.Where(i => words.All(w => (i.Name + " " + i.Words).IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0))
                      .OrderBy(i => i.Name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase) ? 0 : i.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ? 1 : 2)
                      .Take(max).ToList();
        }
    }
}
