using System;
using System.Linq;
using System.Threading;
using System.Windows;
using MonitorDeck.Core;

namespace MonitorDeck
{
    public partial class App : Application
    {
        Mutex _singleInstance;
        bool _ownsMutex;
        Engine _engine;

        /// <summary>The running engine (for the few places that need it without being handed it).</summary>
        public static Engine CurrentEngine => (Current as App)?._engine;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Build helper: write the app icon to a .ico file and quit.
            int iconArg = Array.IndexOf(e.Args, "--export-icon");
            if (iconArg >= 0 && iconArg + 1 < e.Args.Length)
            {
                UI.AppIcon.WriteIco(e.Args[iconArg + 1]);
                Shutdown();
                return;
            }
#if DEBUG
            // Test builds: draw effects off-screen into contact sheets and quit (--fx-test <folder> <close|min> <style,style,…>).
            int fxArg = Array.IndexOf(e.Args, "--fx-test");
            if (fxArg >= 0 && fxArg + 3 < e.Args.Length)
            {
                try { UI.MinimizeEffects.RenderTest(e.Args[fxArg + 1], e.Args[fxArg + 2], e.Args[fxArg + 3].Split(',')); }
                catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[fxArg + 1], "fx-test-error.txt"), ex.ToString()); }
                Shutdown();
                return;
            }
            int searchArg = Array.IndexOf(e.Args, "--search-test");
            if (searchArg >= 0 && searchArg + 1 < e.Args.Length)
            {
                // Lists the user folders as the Start menu would, then searches them and the settings catalog.
                var sb = new System.Text.StringBuilder();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Core.FileIndex.Warm();
                while (!Core.FileIndex.Ready && clock.Elapsed.TotalSeconds < 120) System.Threading.Thread.Sleep(100);
                sb.AppendLine($"index ready: {Core.FileIndex.Ready} after {clock.Elapsed.TotalSeconds:0.0}s");
                foreach (var q in new[] { "screenshot", "png", "minecraft", "readme", "pictures" })
                {
                    var t = System.Diagnostics.Stopwatch.StartNew();
                    var hits = Core.FileIndex.Find(q, 5);
                    sb.AppendLine($"files '{q}' ({t.Elapsed.TotalMilliseconds:0} ms): " + string.Join(" | ", hits.Select(h => (h.Folder ? "[dir] " : "") + h.Name)));
                }
                foreach (var q in new[] { "wifi", "bluetooth", "uninstall", "device", "dark mode", "env" })
                    sb.AppendLine($"settings '{q}': " + string.Join(" | ", Core.SettingsCatalog.Find(q, 5).Select(i => $"{i.Name} -> {i.Target}")));
                sb.AppendLine("downloads folder: " + Core.KnownFolders.Downloads);
                sb.AppendLine("classic menus now: " + Core.ShellTweaks.ClassicContextMenus);
                sb.AppendLine("accent now: " + Core.ShellTweaks.CurrentAccent());
                System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[searchArg + 1], "search-test.txt"), sb.ToString());
                Shutdown();
                return;
            }
            // Test builds: run two sharing connections against each other and write share-test.txt (--share-test <folder>).
            int shareArg = Array.IndexOf(e.Args, "--share-test");
            if (shareArg >= 0 && shareArg + 1 < e.Args.Length) { Core.ShareTest.Run(e.Args[shareArg + 1]); Shutdown(); return; }
            int sndArg = Array.IndexOf(e.Args, "--cat-sounds");
            if (sndArg >= 0 && sndArg + 1 < e.Args.Length) { UI.CatSounds.WriteSynth(e.Args[sndArg + 1]); Shutdown(); return; }
            int paArg = Array.IndexOf(e.Args, "--pet-app-test");
            if (paArg >= 0 && paArg + 1 < e.Args.Length) { UI.PetAppTest.Run(e.Args[paArg + 1]); Shutdown(); return; }
            int catArg = Array.IndexOf(e.Args, "--cat-test");
            if (catArg >= 0 && catArg + 1 < e.Args.Length)
            {
                try { UI.CatTest.Run(e.Args[catArg + 1]); }
                catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[catArg + 1], "cat-test-error.txt"), ex.ToString()); }
                Shutdown();
                return;
            }
            // Test builds: run a web page widget off-screen and report on it (--web-test <folder> [url]).
            int webArg = Array.IndexOf(e.Args, "--web-test");
            if (webArg >= 0 && webArg + 1 < e.Args.Length)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var url = webArg + 2 < e.Args.Length ? e.Args[webArg + 2] : null;
                Dispatcher.BeginInvoke(new Action(async () => { await UI.Widgets.WebTest.Run(e.Args[webArg + 1], url); Shutdown(); }));
                return;
            }
            int wlArg = Array.IndexOf(e.Args, "--weather-live");
            if (wlArg >= 0 && wlArg + 2 < e.Args.Length)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                UI.WeatherTest.Live(e.Args[wlArg + 1], int.Parse(e.Args[wlArg + 2]), e.Args.Contains("front"), () => Dispatcher.BeginInvoke(new Action(Shutdown)));
                return;
            }
            // Test builds: run the desktop weather on a made-up desktop and save moments of it (--weather-test <folder> <mode> [front]).
            int wxArg = Array.IndexOf(e.Args, "--weather-test");
            if (wxArg >= 0 && wxArg + 2 < e.Args.Length)
            {
                try { UI.WeatherTest.Run(e.Args[wxArg + 1], e.Args[wxArg + 2], e.Args.Contains("front")); }
                catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(e.Args[wxArg + 1], "weather-test-error.txt"), ex.ToString()); }
                Shutdown();
                return;
            }
#endif

            _singleInstance = new Mutex(true, "MonitorDeck.SingleInstance", out _ownsMutex);
            if (!_ownsMutex)
            {
                MessageBox.Show("MonitorDeck is already running. Look for its icon in the system tray (near the clock).", "MonitorDeck");
                Shutdown();
                return;
            }

            Log.TrimIfLarge();
            Log.Info("Starting");
            DispatcherUnhandledException += (s, a) =>
            {
                Log.Error(a.Exception, "Unhandled");
                a.Handled = true;
            };

            _engine = new Engine();
            _engine.Start();
            ListenForExitSignal();
            if (!e.Args.Contains("--minimized")) _engine.ShowSettings();
        }

        /// <summary>The installer sets this named event to ask a running copy to close cleanly before updating.</summary>
        void ListenForExitSignal()
        {
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, "MonitorDeck.ExitSignal");
            var t = new Thread(() =>
            {
                signal.WaitOne();
                Dispatcher.BeginInvoke(new Action(Shutdown));
            }) { IsBackground = true, Name = "ExitSignal" };
            t.Start();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _engine?.Dispose(); } catch (Exception ex) { Log.Error(ex, "Shutdown"); }
            if (_ownsMutex) { try { _singleInstance.ReleaseMutex(); } catch { } }
            base.OnExit(e);
        }
    }
}
