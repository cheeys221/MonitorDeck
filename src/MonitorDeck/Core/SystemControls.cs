using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    // ======================= Virtual desktops =======================

    /// <summary>
    /// Windows' virtual desktops. Windows has no public way to switch desktops directly, so this reads the
    /// desktop list from the registry and switches with the same shortcuts you'd press (Ctrl+Win+arrows).
    /// </summary>
    public static class VirtualDesktops
    {
        const string Root = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
        const byte VK_CONTROL = 0x11, VK_LWIN = 0x5B, VK_LEFT = 0x25, VK_RIGHT = 0x27;

        public sealed class Desktop { public Guid Id; public string Name; public int Index; }

        public static List<Desktop> List()
        {
            var list = new List<Desktop>();
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Root);
                if (key?.GetValue("VirtualDesktopIDs") is byte[] ids)
                    for (int i = 0; i + 16 <= ids.Length; i += 16)
                    {
                        var id = new Guid(ids.AsSpan(i, 16));
                        string name = null;
                        using (var dk = Registry.CurrentUser.OpenSubKey($@"{Root}\Desktops\{{{id}}}")) name = dk?.GetValue("Name") as string;
                        list.Add(new Desktop { Id = id, Index = i / 16, Name = string.IsNullOrWhiteSpace(name) ? $"Desktop {i / 16 + 1}" : name });
                    }
            }
            catch { }
            if (list.Count == 0) list.Add(new Desktop { Id = Guid.Empty, Index = 0, Name = "Desktop 1" });
            return list;
        }

        public static int CurrentIndex()
        {
            try
            {
                byte[] cur = null;
                using (var key = Registry.CurrentUser.OpenSubKey(Root)) cur = key?.GetValue("CurrentVirtualDesktop") as byte[];
                if (cur == null)
                {
                    // Windows 10 keeps it per sign-in session.
                    int session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
                    using var sk = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\{session}\VirtualDesktops");
                    cur = sk?.GetValue("CurrentVirtualDesktop") as byte[];
                }
                if (cur == null || cur.Length < 16) return 0;
                var id = new Guid(cur.AsSpan(0, 16));
                var i = List().FindIndex(d => d.Id == id);
                return Math.Max(0, i);
            }
            catch { return 0; }
        }

        public static void Step(int direction) => Win32.PressKeys(VK_CONTROL, VK_LWIN, direction > 0 ? VK_RIGHT : VK_LEFT);

        public static void Create() => Win32.PressKeys(VK_CONTROL, VK_LWIN, (byte)'D');

        public static void SwitchTo(int index)
        {
            int delta = index - CurrentIndex();
            if (delta == 0) return;
            int left = Math.Abs(delta);
            // Space the key presses out a little so Windows' slide animation keeps up.
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            t.Tick += (s, e) =>
            {
                Step(Math.Sign(delta));
                if (--left <= 0) t.Stop();
            };
            Step(Math.Sign(delta));
            if (--left > 0) t.Start();
        }
    }

    // ======================= Media (now playing) =======================

    /// <summary>What's playing (any app that shows in Windows' media controls) and play/pause/skip.</summary>
    public static class MediaControl
    {
        public sealed class NowPlaying
        {
            public string Title, Artist, App;
            public bool Playing;
            public ImageSource Art;
        }

        static Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager _manager;
        static string _artKey;
        static ImageSource _art;

        static async Task<Windows.Media.Control.GlobalSystemMediaTransportControlsSession> Session()
        {
            try
            {
                _manager ??= await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                return _manager.GetCurrentSession();
            }
            catch (Exception ex) { Log.Error(ex, "Media session"); return null; }
        }

        /// <summary>The current track, or null when nothing is playing or paused.</summary>
        public static async Task<NowPlaying> GetAsync()
        {
            var s = await Session();
            if (s == null) return null;
            try
            {
                var props = await s.TryGetMediaPropertiesAsync();
                var info = s.GetPlaybackInfo();
                var result = new NowPlaying
                {
                    Title = props?.Title ?? "",
                    Artist = props?.Artist ?? "",
                    App = s.SourceAppUserModelId ?? "",
                    Playing = info?.PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                };
                if (string.IsNullOrEmpty(result.Title)) return null;
                string key = result.Title + "|" + result.Artist;
                if (key != _artKey)
                {
                    _artKey = key;
                    _art = null;
                    if (props.Thumbnail != null)
                    {
                        using var stream = await props.Thumbnail.OpenReadAsync();
                        using var net = stream.AsStreamForRead();
                        var ms = new MemoryStream();
                        await net.CopyToAsync(ms);
                        ms.Position = 0;
                        var img = new BitmapImage();
                        img.BeginInit();
                        img.StreamSource = ms;
                        img.CacheOption = BitmapCacheOption.OnLoad;
                        img.DecodePixelWidth = 160;
                        img.EndInit();
                        img.Freeze();
                        _art = img;
                    }
                }
                result.Art = _art;
                return result;
            }
            catch (Exception ex) { Log.Error(ex, "Media info"); return null; }
        }

        public static async void PlayPause() { var s = await Session(); if (s != null) await s.TryTogglePlayPauseAsync(); }
        public static async void Next() { var s = await Session(); if (s != null) await s.TrySkipNextAsync(); }
        public static async void Previous() { var s = await Session(); if (s != null) await s.TrySkipPreviousAsync(); }
    }

    // ======================= Monitor brightness =======================

    /// <summary>
    /// Monitor brightness: external monitors over DDC/CI (most support it, some have it switched off in
    /// their on-screen menu), laptop screens through Windows. Plus a software "dim" for everything.
    /// </summary>
    public static class Brightness
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PHYSICAL_MONITOR { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description; }

        [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hmon, out uint count);
        [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hmon, uint count, [Out] PHYSICAL_MONITOR[] monitors);
        [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);
        [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint cur, out uint max);
        [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr h, uint value);

        public sealed class Screen
        {
            public MonitorInfo Monitor;
            public string Name;
            public bool Supported;
            public bool Internal;
            public int Value;
        }

        static readonly object Gate = new object();

        /// <summary>Reads brightness for every monitor (slow: talks to the monitors, so call off the UI thread).</summary>
        public static List<Screen> Read()
        {
            var list = new List<Screen>();
            int? laptop = ReadInternal();
            bool laptopUsed = false;
            foreach (var m in Monitors.GetAll())
            {
                var s = new Screen { Monitor = m, Name = m.Label };
                lock (Gate)
                {
                    WithPhysical(m.Handle, h =>
                    {
                        if (GetMonitorBrightness(h, out uint min, out uint cur, out uint max) && max > min)
                        {
                            s.Supported = true;
                            s.Value = (int)Math.Round(100.0 * (cur - min) / (max - min));
                        }
                    });
                }
                if (!s.Supported && laptop is int lv && !laptopUsed)
                {
                    s.Supported = true; s.Internal = true; s.Value = lv; laptopUsed = true;
                }
                list.Add(s);
            }
            return list;
        }

        public static void Set(Screen s, int value)
        {
            value = Math.Clamp(value, 0, 100);
            s.Value = value;
            Task.Run(() =>
            {
                try
                {
                    if (s.Internal) { SetInternal(value); return; }
                    lock (Gate)
                        WithPhysical(s.Monitor.Handle, h =>
                        {
                            if (GetMonitorBrightness(h, out uint min, out _, out uint max) && max > min)
                                SetMonitorBrightness(h, (uint)Math.Round(min + (max - min) * value / 100.0));
                        });
                }
                catch (Exception ex) { Log.Error(ex, "Set brightness"); }
            });
        }

        // ---- monitor input source (DDC/CI code 0x60) ----

        [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint value);
        [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint current, out uint max);

        /// <summary>Standard input codes. (A few monitors use their own numbers; those may not respond.)</summary>
        public static readonly (string Name, uint Code)[] Inputs =
        {
            ("HDMI 1", 0x11), ("HDMI 2", 0x12), ("DisplayPort 1", 0x0F), ("DisplayPort 2", 0x10), ("USB-C", 0x1B), ("DVI", 0x03), ("VGA", 0x01),
        };

        public static uint? CurrentInput(MonitorInfo m)
        {
            uint? result = null;
            lock (Gate) WithPhysical(m.Handle, h => { if (GetVCPFeatureAndVCPFeatureReply(h, 0x60, IntPtr.Zero, out uint cur, out _)) result = cur & 0xFF; });
            return result;
        }

        /// <summary>Switches a monitor to another input (it will show that device instead of this PC).</summary>
        public static void SetInput(MonitorInfo m, uint code) =>
            Task.Run(() => { lock (Gate) WithPhysical(m.Handle, h => SetVCPFeature(h, 0x60, code)); });

        public static void StepAll(int delta) => Task.Run(() => { foreach (var s in Read().Where(x => x.Supported)) Set(s, s.Value + delta); });

        static void WithPhysical(IntPtr hmon, Action<IntPtr> use)
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out uint n) || n == 0) return;
            var arr = new PHYSICAL_MONITOR[n];
            if (!GetPhysicalMonitorsFromHMONITOR(hmon, n, arr)) return;
            try { foreach (var p in arr) use(p.Handle); }
            finally { DestroyPhysicalMonitors(n, arr); }
        }

        // Laptop screens: Windows Management Instrumentation (WmiMonitorBrightness), reached through COM.
        static int? ReadInternal()
        {
            try
            {
                dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator"));
                dynamic svc = locator.ConnectServer(".", "root\\WMI");
                foreach (dynamic item in svc.ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness"))
                    return Convert.ToInt32(item.Properties_.Item("CurrentBrightness").Value);
            }
            catch { }
            return null;
        }

        static void SetInternal(int value)
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator"));
            dynamic svc = locator.ConnectServer(".", "root\\WMI");
            foreach (dynamic m in svc.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods"))
                { dynamic inParams = m.Methods_.Item("WmiSetBrightness").InParameters.SpawnInstance_(); inParams.Properties_.Item("Timeout").Value = 1; inParams.Properties_.Item("Brightness").Value = (byte)value; m.ExecMethod_("WmiSetBrightness", inParams); }
        }

        // ---- software dim (a see-through dark layer over every screen) ----

        static readonly List<UI.DimLayer> Layers = new List<UI.DimLayer>();
        static int _dim;

        /// <summary>0 = off, up to 80 = very dim.</summary>
        public static int Dim
        {
            get => _dim;
            set
            {
                _dim = Math.Clamp(value, 0, 80);
                foreach (var l in Layers) l.Close();
                Layers.Clear();
                if (_dim == 0) return;
                foreach (var m in Monitors.GetAll())
                {
                    var layer = new UI.DimLayer(_dim / 100.0);
                    layer.PlaceAt(m.Bounds);
                    Layers.Add(layer);
                }
            }
        }
    }
}
