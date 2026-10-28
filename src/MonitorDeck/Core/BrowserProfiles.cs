using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Profiles of Chromium browsers (Chrome, Edge, Brave), so each profile can have its own taskbar pin.
    /// A profile pin is a shortcut that starts the browser with --profile-directory. The browser tags each
    /// window with an app ID ending in the profile's folder (e.g. "Chrome.UserData.Profile9"), which is how
    /// open windows find their profile's pin.
    /// </summary>
    public static class BrowserProfiles
    {
        public sealed class Profile
        {
            public string Browser { get; init; }   // "Chrome"
            public string Exe { get; init; }       // full path to chrome.exe
            public string Dir { get; init; }       // "Profile 9" or "Default"
            public string Name { get; init; }      // what the browser calls it
            public string Account { get; init; }   // signed-in email, if any (shown only in MonitorDeck's own menus)
            public string IconPath { get; init; }  // the browser's own badged icon for this profile, if it made one
            public string Label => Account.Length > 0 && !Name.Contains('@') ? $"{Name} ({Account})" : Name;
            public override string ToString() => $"{Browser}: {Label}";
        }

        static readonly (string Browser, string DataDir, string ExeName)[] Browsers =
        {
            ("Chrome", @"Google\Chrome\User Data", "chrome.exe"),
            ("Edge", @"Microsoft\Edge\User Data", "msedge.exe"),
            ("Brave", @"BraveSoftware\Brave-Browser\User Data", "brave.exe"),
        };

        /// <summary>All profiles of every installed Chromium browser.</summary>
        public static List<Profile> All()
        {
            var list = new List<Profile>();
            foreach (var (browser, dataDir, exeName) in Browsers)
            {
                try
                {
                    var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), dataDir);
                    var state = Path.Combine(root, "Local State");
                    var exe = FindExe(exeName);
                    if (!File.Exists(state) || exe == null) continue;
                    using var doc = JsonDocument.Parse(File.ReadAllText(state));
                    if (!doc.RootElement.TryGetProperty("profile", out var p) || !p.TryGetProperty("info_cache", out var cache)) continue;
                    foreach (var prof in cache.EnumerateObject())
                    {
                        string name = prof.Value.TryGetProperty("name", out var n) ? n.GetString() ?? prof.Name : prof.Name;
                        string account = prof.Value.TryGetProperty("user_name", out var u) ? u.GetString() ?? "" : "";
                        var ico = Path.Combine(root, prof.Name, "Google Profile.ico");
                        list.Add(new Profile { Browser = browser, Exe = exe, Dir = prof.Name, Name = name, Account = account, IconPath = File.Exists(ico) ? ico : null });
                    }
                }
                catch (Exception ex) { Log.Error(ex, "Reading " + browser + " profiles"); }
            }
            return list.OrderBy(p => p.Browser).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static List<Profile> ForExe(string exePath) =>
            string.IsNullOrEmpty(exePath) ? new List<Profile>() : All().Where(p => string.Equals(p.Exe, exePath, StringComparison.OrdinalIgnoreCase)).ToList();

        public static bool IsBrowser(string exePath) =>
            !string.IsNullOrEmpty(exePath) && Browsers.Any(b => string.Equals(Path.GetFileName(exePath), b.ExeName, StringComparison.OrdinalIgnoreCase));

        static string FindExe(string exeName)
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                try
                {
                    using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName);
                    var path = (key?.GetValue("") as string)?.Trim('"');
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                }
                catch { }
            }
            return null;
        }

        /// <summary>Opens a window in this profile.</summary>
        public static void Open(Profile p)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p.Exe, $"--profile-directory=\"{p.Dir}\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex, "Opening browser profile"); }
        }

        /// <summary>Makes (or reuses) the shortcut that a taskbar pin for this profile points at.</summary>
        public static string CreatePin(Profile p)
        {
            var folder = Path.Combine(AppPaths.DataDir, "Pinned");
            Directory.CreateDirectory(folder);
            var safeName = string.Concat(p.Name.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(folder, $"{p.Browser} - {safeName} ({p.Dir}).lnk");
            dynamic wsh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic sc = wsh.CreateShortcut(path);
            sc.TargetPath = p.Exe;
            sc.Arguments = $"--profile-directory=\"{p.Dir}\"";
            sc.WorkingDirectory = Path.GetDirectoryName(p.Exe);
            sc.Description = $"{p.Browser} ({p.Name})";
            sc.IconLocation = (p.IconPath ?? p.Exe) + ",0";
            sc.Save();
            _linkProfiles.TryRemove(path, out _);
            return path;
        }

        // ---- matching windows to profile pins ----

        static readonly ConcurrentDictionary<string, string> _linkProfiles = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Regex ProfileArg = new Regex("--profile-directory=(\"([^\"]*)\"|(\\S+))", RegexOptions.IgnoreCase);

        /// <summary>The profile folder a shortcut opens ("Profile 9"), or null if it isn't a browser profile shortcut.</summary>
        public static string ProfileOfLink(string lnk)
        {
            if (string.IsNullOrEmpty(lnk) || !lnk.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
            return _linkProfiles.GetOrAdd(lnk, l =>
            {
                try
                {
                    dynamic wsh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    dynamic sc = wsh.CreateShortcut(l);
                    string target = sc.TargetPath ?? "", args = sc.Arguments ?? "";
                    if (!IsBrowser(target)) return "";
                    var m = ProfileArg.Match(args);
                    return m.Success ? (m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? m.Groups[2].Value : m.Groups[3].Value) : "";
                }
                catch { return ""; }
            }) is { Length: > 0 } dir ? dir : null;
        }

        /// <summary>Does this browser window belong to this profile folder?</summary>
        public static bool WindowIsProfile(IntPtr hwnd, string profileDir)
        {
            var id = AppIdOf(hwnd);
            var key = profileDir.Replace(" ", "");
            // Non-default profiles: "Chrome.UserData.Profile9". The default profile may carry no suffix at all.
            var dot = id.LastIndexOf('.');
            var suffix = dot >= 0 ? id[(dot + 1)..] : "";
            if (string.Equals(suffix, key, StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(profileDir, "Default", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(suffix, @"^Profile\d+$", RegexOptions.IgnoreCase) && !suffix.StartsWith("Guest", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The profile a browser window belongs to, if it's one we know.</summary>
        public static Profile ForWindow(IntPtr hwnd, string exePath)
        {
            if (!IsBrowser(exePath)) return null;
            var profiles = ForExe(exePath);
            return profiles.FirstOrDefault(p => !p.Dir.Equals("Default", StringComparison.OrdinalIgnoreCase) && WindowIsProfile(hwnd, p.Dir))
                ?? profiles.FirstOrDefault(p => p.Dir.Equals("Default", StringComparison.OrdinalIgnoreCase) && WindowIsProfile(hwnd, p.Dir));
        }

        static readonly ConcurrentDictionary<IntPtr, string> _ids = new ConcurrentDictionary<IntPtr, string>();

        /// <summary>The window's AppUserModelID (cached; browsers set it when the window is made).</summary>
        static string AppIdOf(IntPtr hwnd)
        {
            if (_ids.TryGetValue(hwnd, out var id)) return id;
            id = "";
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) == 0)
                {
                    try
                    {
                        var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                        if (store.GetValue(ref key, out var v) == 0)
                        {
                            if (v.vt == 31 /* VT_LPWSTR */) id = Marshal.PtrToStringUni(v.p) ?? "";
                            PropVariantClear(ref v);
                        }
                    }
                    finally { Marshal.ReleaseComObject(store); }
                }
            }
            catch { }
            if (_ids.Count > 2000) _ids.Clear();
            // Only cache once the browser has tagged the window (new windows get tagged a moment after they appear).
            if (id.Length > 0) _ids[hwnd] = id;
            return id;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
        [StructLayout(LayoutKind.Explicit)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; [FieldOffset(16)] public long pad; }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            int GetCount(out uint c);
            int GetAt(uint i, out PROPERTYKEY k);
            int GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
            int SetValue(ref PROPERTYKEY k, ref PROPVARIANT v);
            int Commit();
        }

        [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore store);
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT v);
    }
}
