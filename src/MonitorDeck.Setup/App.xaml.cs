using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace MonitorDeck.Setup
{
    public partial class App : Application
    {
        string _deleteOnExit;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var args = e.Args;
            bool uninstall = args.Contains("--uninstall");
            bool quiet = args.Contains("--quiet");
            int dirIndex = Array.IndexOf(args, "--dir");
            string dir = dirIndex >= 0 && dirIndex + 1 < args.Length ? args[dirIndex + 1] : null;

            if (uninstall && dir == null)
            {
                // Windows won't let a running exe delete itself, so run the uninstall from a temp copy.
                var installDir = Installer.ExistingInstallDirectory() ?? Path.GetDirectoryName(Environment.ProcessPath);
                var temp = Path.Combine(Path.GetTempPath(), $"MonitorDeck-uninstall-{Guid.NewGuid():N}.exe");
                File.Copy(Environment.ProcessPath, temp, true);
                var psi = new ProcessStartInfo(temp) { UseShellExecute = false };
                psi.ArgumentList.Add("--uninstall");
                psi.ArgumentList.Add("--dir");
                psi.ArgumentList.Add(installDir);
                if (quiet) psi.ArgumentList.Add("--quiet");
                Process.Start(psi);
                Shutdown();
                return;
            }

            if (uninstall)
            {
                _deleteOnExit = Environment.ProcessPath;
                if (quiet)
                {
                    Installer.Uninstall(dir, false, new Progress<(double, string)>());
                    Shutdown();
                    return;
                }
                new SetupWindow(SetupMode.Uninstall, dir).Show();
                return;
            }

            if (quiet)
            {
                // A quiet update (the app's own updater asks for this): install over the old copy with the same
                // choices as before, start it again, and show the window only if something goes wrong.
                try
                {
                    var o = Installer.QuietOptions();
                    Installer.Install(o, new Progress<(double, string)>());
                    Installer.Launch(o.Directory);
                    Shutdown();
                    return;
                }
                catch { }
            }
            new SetupWindow(SetupMode.Install, null).Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_deleteOnExit != null && _deleteOnExit.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 > nul & del /f /q \"{_deleteOnExit}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                    });
                }
                catch { }
            }
            base.OnExit(e);
        }
    }
}
