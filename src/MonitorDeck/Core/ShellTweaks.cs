using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Media;
using Microsoft.Win32;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Windows look tweaks (all for the current user only, and all undoable):
    ///  - the full, Windows 10 style right-click menu in File Explorer instead of Windows 11's short one;
    ///  - Windows' accent color (Start, taskbar highlights, links, and optionally window title bars), with
    ///    Windows' own settings kept so they can be put back.
    /// </summary>
    public static class ShellTweaks
    {
        // ---------------- full right-click menus ----------------

        // An empty handler for this class id makes Explorer fall back to the classic (full) context menu.
        const string ClassicMenuKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

        public static bool ClassicContextMenus
        {
            get
            {
                try { using var k = Registry.CurrentUser.OpenSubKey(ClassicMenuKey + @"\InprocServer32"); return k != null; }
                catch { return false; }
            }
            set
            {
                try
                {
                    if (value)
                    {
                        using var k = Registry.CurrentUser.CreateSubKey(ClassicMenuKey + @"\InprocServer32");
                        k.SetValue("", "", RegistryValueKind.String);
                    }
                    else Registry.CurrentUser.DeleteSubKeyTree(ClassicMenuKey, false);
                }
                catch (Exception ex) { Log.Error(ex, "Classic context menus"); }
            }
        }

        /// <summary>Restarts File Explorer (the desktop and folder windows) so menu changes take effect.</summary>
        public static void RestartExplorer()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("explorer"))
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
                // Windows normally starts the shell again by itself; start it if it hasn't.
                for (int i = 0; i < 20 && Process.GetProcessesByName("explorer").Length == 0; i++) Thread.Sleep(150);
                if (Process.GetProcessesByName("explorer").Length == 0) Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error(ex, "Restart Explorer"); }
        }

        // ---------------- accent color ----------------

        const string AccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
        const string DwmKey = @"Software\Microsoft\Windows\DWM";
        const string DesktopKey = @"Control Panel\Desktop";

        static readonly (string Key, string Name)[] AccentValues =
        {
            (AccentKey, "AccentPalette"), (AccentKey, "AccentColorMenu"), (AccentKey, "StartColorMenu"),
            (DwmKey, "AccentColor"), (DwmKey, "ColorizationColor"), (DwmKey, "ColorizationAfterglow"), (DwmKey, "ColorPrevalence"),
            (DesktopKey, "AutoColorization"),
        };

        sealed class Saved { public string Key { get; set; } public string Name { get; set; } public string Kind { get; set; } public string Value { get; set; } }

        /// <summary>Windows' current accent settings, as text to keep (see <see cref="RestoreAccent"/>).</summary>
        public static string BackupAccent()
        {
            var list = new List<Saved>();
            foreach (var (key, name) in AccentValues)
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(key);
                    var v = k?.GetValue(name);
                    if (v == null) { list.Add(new Saved { Key = key, Name = name }); continue; }
                    var kind = k.GetValueKind(name);
                    list.Add(new Saved
                    {
                        Key = key, Name = name, Kind = kind.ToString(),
                        Value = v is byte[] b ? Convert.ToBase64String(b) : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
                    });
                }
                catch { }
            }
            return JsonSerializer.Serialize(list);
        }

        /// <summary>Puts Windows' accent settings back from a backup.</summary>
        public static void RestoreAccent(string backup)
        {
            if (string.IsNullOrWhiteSpace(backup)) return;
            try
            {
                var list = JsonSerializer.Deserialize<List<Saved>>(backup) ?? new List<Saved>();
                foreach (var s in list)
                {
                    using var k = Registry.CurrentUser.CreateSubKey(s.Key);
                    if (s.Kind == null) { k.DeleteValue(s.Name, false); continue; }
                    var kind = Enum.Parse<RegistryValueKind>(s.Kind);
                    object value = kind switch
                    {
                        RegistryValueKind.Binary => Convert.FromBase64String(s.Value),
                        RegistryValueKind.DWord => int.Parse(s.Value, System.Globalization.CultureInfo.InvariantCulture),
                        RegistryValueKind.QWord => long.Parse(s.Value, System.Globalization.CultureInfo.InvariantCulture),
                        _ => s.Value,
                    };
                    k.SetValue(s.Name, value, kind);
                }
                Broadcast();
            }
            catch (Exception ex) { Log.Error(ex, "Restore accent"); }
        }

        /// <summary>Gives Windows a new accent color (and a matching palette of lighter and darker shades).</summary>
        public static void SetAccent(Color c, bool titleBars)
        {
            try
            {
                Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
                var shades = new[]
                {
                    Mix(c, Colors.White, 0.54), Mix(c, Colors.White, 0.36), Mix(c, Colors.White, 0.18), c,
                    Mix(c, Colors.Black, 0.2), Mix(c, Colors.Black, 0.4), Mix(c, Colors.Black, 0.6), Color.FromRgb(0x7A, 0x7A, 0x7A),
                };
                var palette = shades.SelectMany(s => new byte[] { s.R, s.G, s.B, 0 }).ToArray();
                int Abgr(Color x) => unchecked((int)(0xFF000000u | ((uint)x.B << 16) | ((uint)x.G << 8) | x.R));
                int Argb(Color x, byte a) => unchecked((int)(((uint)a << 24) | ((uint)x.R << 16) | ((uint)x.G << 8) | x.B));

                using (var k = Registry.CurrentUser.CreateSubKey(AccentKey))
                {
                    k.SetValue("AccentPalette", palette, RegistryValueKind.Binary);
                    k.SetValue("AccentColorMenu", Abgr(c), RegistryValueKind.DWord);
                    k.SetValue("StartColorMenu", Abgr(shades[5]), RegistryValueKind.DWord);
                }
                using (var k = Registry.CurrentUser.CreateSubKey(DwmKey))
                {
                    k.SetValue("AccentColor", Abgr(c), RegistryValueKind.DWord);
                    k.SetValue("ColorizationColor", Argb(c, 0xC4), RegistryValueKind.DWord);
                    k.SetValue("ColorizationAfterglow", Argb(c, 0xC4), RegistryValueKind.DWord);
                    k.SetValue("ColorPrevalence", titleBars ? 1 : 0, RegistryValueKind.DWord);
                }
                // Stop Windows from picking the color from the wallpaper again.
                using (var k = Registry.CurrentUser.CreateSubKey(DesktopKey)) k.SetValue("AutoColorization", "0", RegistryValueKind.String);
                Broadcast();
            }
            catch (Exception ex) { Log.Error(ex, "Set accent"); }
        }

        /// <summary>The accent color Windows is using now, if it can be read.</summary>
        public static Color? CurrentAccent()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(DwmKey);
                if (k?.GetValue("AccentColor") is int v)
                {
                    uint u = unchecked((uint)v);
                    return Color.FromRgb((byte)(u & 0xFF), (byte)((u >> 8) & 0xFF), (byte)((u >> 16) & 0xFF));
                }
            }
            catch { }
            return null;
        }

        /// <summary>Tells running apps (Start, the taskbar, Settings, title bars) that the colors changed.</summary>
        static void Broadcast()
        {
            new Thread(() =>
            {
                try { SendMessageTimeout((IntPtr)0xFFFF, 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 2000, out _); } catch { }
            }) { IsBackground = true }.Start();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
    }
}
