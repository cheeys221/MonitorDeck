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
