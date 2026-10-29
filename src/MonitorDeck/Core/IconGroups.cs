using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace MonitorDeck.Core
{
    /// <summary>A named group of pinned taskbar icons, shown on the bar as one icon that pops out the rest.</summary>
    public sealed class IconGroup : Observable
    {
        string _name = "New group";
        public string Name { get => _name; set => Set(ref _name, value ?? ""); }
        /// <summary>Pinned app paths in this group, in the order they show in its pop-out.</summary>
        public ObservableCollection<string> Apps { get; set; } = new ObservableCollection<string>();
        public override string ToString() => Name;
    }

    /// <summary>Works out which pinned icons go together, either the user's own groups or sorted by kind of app.</summary>
    public static class IconGrouping
    {
        public const string Auto = "Automatic (sorted by kind of app)", Custom = "My own groups";
        public static readonly string[] Modes = { Auto, Custom };

        /// <summary>The groups to show on the bar: each has at least one pinned app (two for automatic ones).</summary>
        public static List<(string Name, List<string> Apps)> For(TaskbarSettings s)
        {
            var result = new List<(string Name, List<string> Apps)>();
            if (s == null || !s.IconGroupsOn) return result;
            var pins = s.PinnedApps.ToList();
            if (s.IconGroupMode == Custom)
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in s.IconGroups)
                {
                    var apps = (g.Apps ?? new ObservableCollection<string>())
                        .Select(a => pins.FirstOrDefault(p => string.Equals(p, a, StringComparison.OrdinalIgnoreCase)))
                        .Where(p => p != null && used.Add(p)).ToList();
                    if (apps.Count > 0) result.Add((string.IsNullOrWhiteSpace(g.Name) ? "Group" : g.Name.Trim(), apps));
                }
                return result;
            }
            return AutoGroups(pins).Where(g => g.Apps.Count >= 2).ToList();
        }

        /// <summary>Pinned apps sorted into kinds (Browsers, Games, …), in the order each kind first appears. Apps that fit no kind are left out.</summary>
        public static List<(string Name, List<string> Apps)> AutoGroups(IEnumerable<string> pins)
        {
            var groups = new List<(string Name, List<string> Apps)>();
            foreach (var p in pins)
            {
                var kind = Category(p);
                if (kind == null) continue;
                int i = groups.FindIndex(g => g.Name == kind);
                if (i < 0) groups.Add((kind, new List<string> { p }));
                else groups[i].Apps.Add(p);
            }
            return groups;
        }

        // Checked in this order; "=word" must be a whole word of the name, anything else can be part of it.
        static readonly (string Kind, string[] Words)[] Kinds =
        {
            ("Games", new[] { "steam", "epic games", "epicgames", "battle.net", "gog galaxy", "=origin", "ea app", "=ea", "ubisoft", "uplay", "riot", "league of legends", "valorant", "minecraft",
                              "roblox", "=xbox", "playnite", "rockstar", "steamapps", "fortnite", "overwatch", "modrinth", "curseforge", "prism launcher", "lunar client", "launcher", "=game", "=games", "=itch" }),
            ("Browsers", new[] { "chrome", "msedge", "microsoft edge", "firefox", "brave", "opera", "vivaldi", "=arc", "tor browser", "librewolf", "waterfox", "chromium", "browser", "=zen" }),
            ("Chat", new[] { "discord", "slack", "=teams", "ms-teams", "zoom", "skype", "whatsapp", "telegram", "signal", "messenger", "=element", "guilded", "=chat", "claude", "chatgpt" }),
            ("Music & video", new[] { "spotify", "vlc", "itunes", "=music", "media player", "mpc-hc", "potplayer", "netflix", "plex", "youtube", "foobar", "winamp", "tidal", "deezer", "=movies", "=tv" }),
            ("Creative", new[] { "photoshop", "illustrator", "premiere", "after effects", "blender", "gimp", "krita", "=paint", "mspaint", "paint.net", "=obs", "obs64", "davinci", "resolve", "figma", "audacity",
                                 "inkscape", "affinity", "clip studio", "lightroom", "canva", "capcut", "fl studio", "ableton" }),
            ("Code", new[] { "=code", "vs code", "visual studio", "devenv", "rider", "intellij", "=idea", "idea64", "pycharm", "webstorm", "android studio", "=git", "github", "terminal", "=wt",
                             "powershell", "=cmd", "notepad++", "sublime", "cursor", "postman", "docker", "=unity", "unity hub", "unreal", "windsurf" }),
            ("Office", new[] { "winword", "=word", "excel", "powerpnt", "powerpoint", "outlook", "onenote", "notion", "obsidian", "acrobat", "onedrive", "thunderbird", "=mail", "calendar",
                               "libreoffice", "evernote", "notepad", "to do", "todo", "=docs", "sheets" }),
            ("Tools", new[] { "explorer", "file explorer", "=settings", "control panel", "=control", "task manager", "taskmgr", "calculator", "=calc", "snipping", "7-zip", "7zfm", "winrar",
                              "ccleaner", "everything", "regedit", "monitordeck", "powertoys", "=store", "localsend" }),
        };

        /// <summary>What kind of app a pin is, from its name, its shortcut's target and (for web links) where it points; null if unknown.</summary>
        public static string Category(string pin)
        {
            if (string.IsNullOrEmpty(pin)) return null;
            var names = new List<string> { Path.GetFileNameWithoutExtension(pin) };
            try
            {
                if (pin.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var target = Shell.ResolveLink(pin);
                    if (!string.IsNullOrEmpty(target)) { names.Add(Path.GetFileNameWithoutExtension(target)); names.Add(target); }
                }
                else if (pin.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && File.Exists(pin) && new FileInfo(pin).Length < 64 * 1024)
                {
                    var text = File.ReadAllText(pin).ToLowerInvariant();
                    if (text.Contains("steam://") || text.Contains("com.epicgames") || text.Contains("uplay://") || text.Contains("battlenet://") || text.Contains("goggalaxy://")) return "Games";
                }
                else names.Add(pin); // a program: its folder can tell too (…\steamapps\…, …\Games\…)
            }
            catch { }
            // The pin's own name decides first: a web app shortcut ("Teams (PWA)") runs the browser, but it's a chat app.
            return Match(names.Take(1)) ?? Match(names);
        }

        static string Match(IEnumerable<string> names)
        {
            var hay = names.Where(n => !string.IsNullOrEmpty(n)).Select(n => n.ToLowerInvariant()).ToList();
            var words = new HashSet<string>(hay.SelectMany(n => n.Split(new[] { ' ', '-', '_', '.', '\\', '/', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)));
            foreach (var (kind, list) in Kinds)
                foreach (var w in list)
                {
                    if (w.StartsWith("=")) { if (words.Contains(w.Substring(1))) return kind; }
                    else if (hay.Any(n => n.Contains(w))) return kind;
                }
            return null;
        }
    }
}
