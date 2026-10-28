using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorDeck.Core
{
    /// <summary>An installed app (desktop or Store) as listed in Windows' "All apps".</summary>
    public sealed class AppEntry
    {
        public string Name { get; init; }
        /// <summary>The app's id inside shell:AppsFolder (a path or a Store app id).</summary>
        public string Id { get; init; }
        public string ParsingName => "shell:AppsFolder\\" + Id;
        public override string ToString() => Name;
    }

    /// <summary>Apps, icons, shortcuts and recent files from the Windows shell.</summary>
    public static class Shell
    {
        // ---------------- app list ----------------

        static List<AppEntry> _apps;
        static DateTime _appsLoaded;

        /// <summary>Every app in Windows' "All apps" list, alphabetically (cached for 10 minutes).</summary>
        public static List<AppEntry> Apps()
        {
            if (_apps != null && (DateTime.Now - _appsLoaded).TotalMinutes < 10) return _apps;
            var list = new List<AppEntry>();
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                foreach (dynamic item in folder.Items())
                {
                    string name = item.Name, id = item.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                    if (name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new AppEntry { Name = name, Id = id });
                }
            }
            catch (Exception ex) { Log.Error(ex, "Listing apps"); }
            _apps = list.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                        .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            _appsLoaded = DateTime.Now;
            return _apps;
        }

        public static AppEntry FindApp(string idOrPath) =>
            Apps().FirstOrDefault(a => string.Equals(a.Id, idOrPath, StringComparison.OrdinalIgnoreCase));

        /// <summary>Opens an app id, file, folder or web link.</summary>
        public static void Open(string target, string args = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(target)) return;
                bool plain = File.Exists(target) || Directory.Exists(target) || target.Contains("://") || target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase);
                if (plain) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Arguments = args ?? "" });
                else Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + target) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error(ex, "Open " + target); }
        }

        public static void ShowInFolder(string path)
        {
            try
            {
                if (File.Exists(path) || Directory.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch { }
        }

        /// <summary>A friendly name for an app id, file or link.</summary>
        public static string DisplayName(string target)
        {
            var app = FindApp(target);
            if (app != null) return app.Name;
            if (target.Contains("://")) { try { return new Uri(target).Host.Replace("www.", ""); } catch { return target; } }
            var name = Path.GetFileNameWithoutExtension(target.TrimEnd('\\'));
            return string.IsNullOrEmpty(name) ? target : name;
        }

        // ---------------- recent files ----------------

        public sealed class RecentItem
        {
            public string Name { get; init; }
            public string LinkPath { get; init; }
            public string Target { get; init; }
            public DateTime When { get; init; }
        }

        /// <summary>Files you opened recently (from Windows' Recent folder), newest first.</summary>
        public static List<RecentItem> Recent(int max = 40)
        {
            var list = new List<RecentItem>();
            try
            {
                var dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(max * 2))
                {
                    var target = ResolveLink(f.FullName);
                    if (string.IsNullOrEmpty(target) || Directory.Exists(target) || !File.Exists(target)) continue;
                    list.Add(new RecentItem { Name = Path.GetFileName(target), LinkPath = f.FullName, Target = target, When = f.LastWriteTime });
                    if (list.Count >= max) break;
                }
            }
            catch (Exception ex) { Log.Error(ex, "Recent files"); }
            return list;
        }

        /// <summary>Recent files that open with the given program (a simple "jump list").</summary>
        public static List<RecentItem> RecentFor(string exePath, int max = 8)
        {
            var result = new List<RecentItem>();
            if (string.IsNullOrEmpty(exePath)) return result;
            string exe = Path.GetFileName(exePath);
            var byExt = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in Recent(80))
            {
                var ext = Path.GetExtension(r.Target);
                if (string.IsNullOrEmpty(ext)) continue;
                if (!byExt.TryGetValue(ext, out bool match))
                {
                    var handler = AssocExe(ext);
                    match = !string.IsNullOrEmpty(handler) && string.Equals(Path.GetFileName(handler), exe, StringComparison.OrdinalIgnoreCase);
                    byExt[ext] = match;
                }
                if (match) result.Add(r);
                if (result.Count >= max) break;
            }
            return result;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int AssocQueryString(int flags, int str, string assoc, string extra, StringBuilder outBuf, ref uint outLen);

        static string AssocExe(string ext)
        {
            uint len = 1024;
            var sb = new StringBuilder((int)len);
            return AssocQueryString(0, 2 /* ASSOCSTR_EXECUTABLE */, ext, null, sb, ref len) == 0 ? sb.ToString() : null;
        }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr fd, uint flags);
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPersistFile
        {
            void GetClassID(out Guid clsid);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLinkObject { }

        /// <summary>Where a .lnk shortcut points (null if it can't be read).</summary>
        public static string ResolveLink(string lnk)
        {
            try
            {
                var link = (IShellLinkW)new ShellLinkObject();
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0x4 /* SLGP_RAWPATH */);
                Marshal.ReleaseComObject(link);
                return Environment.ExpandEnvironmentVariables(sb.ToString());
            }
            catch { return null; }
        }

        // ---------------- icons ----------------

        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemImageFactory item);

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bmp);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        static readonly Dictionary<string, ImageSource> IconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The icon Windows shows for a file, folder, shortcut or app id (as a transparent image).</summary>
        public static ImageSource Icon(string target, int size = 32)
        {
            if (string.IsNullOrEmpty(target)) return null;
            string key = target + "|" + size;
            if (IconCache.TryGetValue(key, out var cached)) return cached;
            ImageSource result = null;
            try
            {
                string parsing = File.Exists(target) || Directory.Exists(target) ? target : "shell:AppsFolder\\" + target;
                if (SHCreateItemFromParsingName(parsing, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory) == 0 && factory != null)
                {
                    // SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY
                    if (factory.GetImage(new SIZE { cx = size, cy = size }, 0x1 | 0x4, out var hbmp) == 0 && hbmp != IntPtr.Zero)
                    {
                        result = FromHBitmap(hbmp);
                        DeleteObject(hbmp);
                    }
                    Marshal.ReleaseComObject(factory);
                }
            }
            catch { }
            if (IconCache.Count > 800) IconCache.Clear();
            IconCache[key] = result;
            return result;
        }

        /// <summary>Copies a 32-bit shell bitmap keeping its transparency (the usual WPF helper drops it).</summary>
        static ImageSource FromHBitmap(IntPtr hbmp)
        {
            if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), out var bm) == 0 || bm.bmBits == IntPtr.Zero || bm.bmBitsPixel != 32)
            {
                var fallback = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                fallback.Freeze();
                return fallback;
            }
            int stride = bm.bmWidthBytes, h = Math.Abs(bm.bmHeight);
            var bytes = new byte[stride * h];
            Marshal.Copy(bm.bmBits, bytes, 0, bytes.Length);
            // DIB rows are stored bottom-up.
            var flipped = new byte[bytes.Length];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(bytes, (h - 1 - y) * stride, flipped, y * stride, stride);
            var src = BitmapSource.Create(bm.bmWidth, h, 96, 96, PixelFormats.Pbgra32, null, flipped, stride);
            src.Freeze();
            return src;
        }
    }
}
