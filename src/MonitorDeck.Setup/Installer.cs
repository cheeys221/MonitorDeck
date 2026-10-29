using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.Win32;

namespace MonitorDeck.Setup
{
    public sealed class InstallOptions
    {
        public string Directory { get; set; }
        public bool DesktopShortcut { get; set; } = true;
        public bool StartWithWindows { get; set; } = true;
    }

    /// <summary>Per-user install: files in %LocalAppData%\Programs, shortcuts, and an "Installed apps" entry.</summary>
    public static class Installer
    {
        public const string AppName = "MonitorDeck";
        public const string AppExe = "MonitorDeck.exe";
        public const string UninstallerExe = "Uninstall.exe";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MonitorDeck";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

        public static string DefaultDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

        static string StartMenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
        static string DesktopShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");
        static string UserDataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);

        /// <summary>Where MonitorDeck is currently installed, or null.</summary>
        public static string ExistingInstallDirectory()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
                var dir = key?.GetValue("InstallLocation") as string;
                return !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, AppExe)) ? dir : null;
            }
            catch { return null; }
        }

        public static string ExistingVersion()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
                return key?.GetValue("DisplayVersion") as string;
            }
            catch { return null; }
        }

        /// <summary>For a quiet update: the same folder, and the shortcut and start-up choices made last time.</summary>
        public static InstallOptions QuietOptions()
        {
            bool startup = false;
            try { using var run = Registry.CurrentUser.OpenSubKey(RunKey); startup = run?.GetValue(AppName) != null; } catch { }
            return new InstallOptions
            {
                Directory = ExistingInstallDirectory() ?? DefaultDirectory,
                DesktopShortcut = ExistingInstallDirectory() == null || File.Exists(DesktopShortcut),
                StartWithWindows = ExistingInstallDirectory() == null || startup,
            };
        }

        public static bool HasPayload => Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.exe") != null;

        public static void Install(InstallOptions o, IProgress<(double Fraction, string Text)> progress)
        {
            string dir = o.Directory;
            string exe = Path.Combine(dir, AppExe);

            progress.Report((0.03, "Closing MonitorDeck if it's running…"));
            CloseRunningApp();

            progress.Report((0.08, "Copying files…"));
            Directory.CreateDirectory(dir);
            using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.exe"))
            {
                if (payload == null) throw new InvalidOperationException("This installer doesn't contain the app. Rebuild it with build-installer.ps1.");
                string tmp = exe + ".new";
                using (var output = File.Create(tmp))
                {
                    var buffer = new byte[1 << 20];
                    long total = payload.Length, done = 0;
                    int read;
                    while ((read = payload.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        done += read;
                        progress.Report((0.08 + 0.72 * done / total, "Copying files…"));
                    }
                }
                RetryIO(() => File.Move(tmp, exe, true));
            }

            progress.Report((0.84, "Adding the uninstaller…"));
            string self = Environment.ProcessPath;
            string uninstaller = Path.Combine(dir, UninstallerExe);
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
                RetryIO(() => File.Copy(self, uninstaller, true));

            progress.Report((0.9, "Creating shortcuts…"));
            CreateShortcut(StartMenuShortcut, exe, dir);
            if (o.DesktopShortcut) CreateShortcut(DesktopShortcut, exe, dir);
            else TryDelete(DesktopShortcut);

            progress.Report((0.95, "Registering with Windows…"));
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", AppName);
                key.SetValue("DisplayVersion", Version);
                key.SetValue("Publisher", AppName);
                key.SetValue("DisplayIcon", exe + ",0");
                key.SetValue("InstallLocation", dir);
                key.SetValue("UninstallString", $"\"{uninstaller}\" --uninstall");
                key.SetValue("QuietUninstallString", $"\"{uninstaller}\" --uninstall --quiet");
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            if (o.StartWithWindows)
            {
                using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
                    run.SetValue(AppName, $"\"{exe}\" --minimized");
                SetStartWithWindowsSetting();
            }

            progress.Report((1, "Done"));
        }

        public static void Uninstall(string dir, bool removeUserData, IProgress<(double Fraction, string Text)> progress)
        {
            progress.Report((0.1, "Closing MonitorDeck…"));
            CloseRunningApp();

            progress.Report((0.35, "Removing shortcuts…"));
            TryDelete(StartMenuShortcut);
            TryDelete(DesktopShortcut);

            progress.Report((0.55, "Removing Windows entries…"));
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    run?.DeleteValue(AppName, false);
                Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            }
            catch { }

            progress.Report((0.75, "Deleting files…"));
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                TryDelete(Path.Combine(dir, AppExe));
                TryDelete(Path.Combine(dir, UninstallerExe));
                try { Directory.Delete(dir, true); } catch { }
            }

            if (removeUserData)
            {
                progress.Report((0.9, "Deleting your settings…"));
                try { Directory.Delete(UserDataDirectory, true); } catch { }
            }
            progress.Report((1, "Done"));
        }

        public static void Launch(string dir)
        {
            var exe = Path.Combine(dir, AppExe);
            if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = dir });
        }

        /// <summary>Asks a running MonitorDeck to exit cleanly; force-closes it if it doesn't.</summary>
        static void CloseRunningApp()
        {
            if (Process.GetProcessesByName("MonitorDeck").Length == 0) return;
            try
            {
                if (EventWaitHandle.TryOpenExisting("MonitorDeck.ExitSignal", out var signal))
                    using (signal) signal.Set();
            }
            catch { }
            foreach (var p in Process.GetProcessesByName("MonitorDeck"))
            {
                try
                {
                    if (!p.WaitForExit(5000)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
                finally { p.Dispose(); }
            }
            RestoreWindowsTaskbars();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        // Windows 11 ignores ShowWindow on its taskbars; SetWindowPos with SWP_SHOWWINDOW works.
        static void ShowWindow(IntPtr h, int _) => SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x40 | 0x1 | 0x2 | 0x4 | 0x10);
        [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA
        {
            public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge;
            public int left, top, right, bottom;
            public IntPtr lParam;
        }

        /// <summary>
        /// If MonitorDeck had hidden Windows' taskbars and was force-closed, show them again and put the
        /// auto-hide setting back (MonitorDeck saves the original in taskbar-state.txt).
        /// </summary>
        static void RestoreWindowsTaskbars()
        {
            var marker = Path.Combine(UserDataDirectory, "taskbar-state.txt");
            if (!File.Exists(marker)) return;
            try
            {
                int.TryParse(File.ReadAllText(marker).Trim(), out int state);
                IntPtr primary = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
                if (primary != IntPtr.Zero) ShowWindow(primary, 8 /* SW_SHOWNA */);
                IntPtr h = IntPtr.Zero;
                while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) ShowWindow(h, 8);
                foreach (int s in new[] { state ^ 1, state })
                {
                    var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = primary, lParam = new IntPtr(s) };
                    SHAppBarMessage(10 /* ABM_SETSTATE */, ref abd);
                }
                File.Delete(marker);
            }
            catch { }
        }

        /// <summary>Makes the app's own "start with Windows" switch match what was chosen here.</summary>
        static void SetStartWithWindowsSetting()
        {
            try
            {
                Directory.CreateDirectory(UserDataDirectory);
                var path = Path.Combine(UserDataDirectory, "settings.json");
                JsonObject obj = null;
                if (File.Exists(path)) obj = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                obj ??= new JsonObject();
                obj["StartWithWindows"] = true;
                File.WriteAllText(path, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        static void CreateShortcut(string lnk, string target, string workingDir)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return;
            object shell = null, shortcut = null;
            try
            {
                shell = Activator.CreateInstance(type);
                shortcut = ((dynamic)shell).CreateShortcut(lnk);
                dynamic s = shortcut;
                s.TargetPath = target;
                s.WorkingDirectory = workingDir;
                s.IconLocation = target + ",0";
                s.Description = "Multi-monitor toolkit";
                s.Save();
            }
            finally
            {
                if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) RetryIO(() => File.Delete(path)); } catch { }
        }

        static void RetryIO(Action a)
        {
            for (int i = 0; ; i++)
            {
                try { a(); return; }
                catch (IOException) when (i < 10) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) when (i < 10) { Thread.Sleep(300); }
            }
        }
    }
}
