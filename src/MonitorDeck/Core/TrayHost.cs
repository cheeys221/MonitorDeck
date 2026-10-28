using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    public enum TrayClick { LeftClick, LeftDoubleClick, RightClick }

    /// <summary>One app's notification-area ("system tray") icon.</summary>
    public sealed class TrayIconItem
    {
        public uint OwnerHwnd;
        public uint Id;
        public Guid Guid;
        public uint CallbackMessage;
        public uint Version;
        public ImageSource Icon;
        public string Tip = "";
        public bool Hidden;
        public DateTime Added = DateTime.Now;

        public bool Matches(uint hwnd, uint id, Guid guid) =>
            guid != Guid.Empty && Guid != Guid.Empty ? Guid == guid : OwnerHwnd == hwnd && Id == id;
    }

    /// <summary>
    /// Receives apps' tray icons so MonitorDeck taskbars can show them.
    /// Apps send their icons to the window named "Shell_TrayWnd". We create one (kept above Explorer's
    /// so apps find ours first), read each message, then forward every message to Explorer unchanged so
    /// Windows' own tray and app-bar handling keep working exactly as before.
    /// </summary>
    public sealed class TrayHost : IDisposable
    {
        delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public uint cbSize, style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool UnregisterClass(string cls, IntPtr hInstance);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SendNotifyMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);

        const uint WM_COPYDATA = 0x004A;
        const int TrayDataSignature = 0x34753423;
        const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETFOCUS = 3, NIM_SETVERSION = 4;
        const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_STATE = 0x8, NIF_GUID = 0x20;
        const uint NIS_HIDDEN = 0x1;
        const string ClassName = "Shell_TrayWnd";

        readonly WndProcDelegate _proc;
        readonly List<TrayIconItem> _icons = new List<TrayIconItem>();
        IntPtr _hwnd;
        IntPtr _explorerTray;
        bool _classRegistered;

        public event Action Changed;
        public IReadOnlyList<TrayIconItem> Icons => _icons;
        public bool IsRunning => _hwnd != IntPtr.Zero;

        public TrayHost()
        {
            _proc = WndProc;
        }

        /// <summary>Explorer's real tray window (never ours).</summary>
        public static IntPtr FindExplorerTray()
        {
            uint me = (uint)Environment.ProcessId;
            IntPtr h = IntPtr.Zero;
            while ((h = Win32.FindWindowEx(IntPtr.Zero, h, ClassName, null)) != IntPtr.Zero)
                if (WindowUtil.GetPid(h) != me) return h;
            return IntPtr.Zero;
        }

        IntPtr ExplorerTray()
        {
            if (_explorerTray == IntPtr.Zero || !Win32.IsWindow(_explorerTray)) _explorerTray = FindExplorerTray();
            return _explorerTray;
        }

        public void Start()
        {
            if (_hwnd != IntPtr.Zero) return;
            try
            {
                var inst = Win32.GetModuleHandle(null);
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                    hInstance = inst,
                    lpszClassName = ClassName,
                };
                _classRegistered = RegisterClassEx(ref wc) != 0;
                const int WS_POPUP = unchecked((int)0x80000000);
                _hwnd = CreateWindowEx((int)(Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST), ClassName, "", WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
                if (_hwnd == IntPtr.Zero) { Log.Info("Tray host window could not be created."); return; }
                BringToTop();

                // Ask every running app to (re)send its tray icons; they'll now reach us.
                SendNotifyMessage(new IntPtr(0xFFFF), Win32.RegisterWindowMessage("TaskbarCreated"), IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Error(ex, "Tray host start"); }
        }

        /// <summary>Keeps our window ahead of Explorer's so apps keep finding it first.</summary>
        public void BringToTop()
        {
            if (_hwnd == IntPtr.Zero) return;
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        }

        /// <summary>
        /// Lets go of the "first taskbar window" spot for a moment, so a request made right now (our own bars
        /// reserving screen space) goes straight to Windows' taskbar. Call BringToTop() right after.
        /// </summary>
        public void StepAside()
        {
            if (_hwnd == IntPtr.Zero) return;
            Win32.SetWindowPos(_hwnd, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        }

        /// <summary>Some apps place pop-ups next to the "taskbar"; give our window the main bar's position.</summary>
        public void SetTaskbarRect(RECT r)
        {
            if (_hwnd == IntPtr.Zero) return;
            Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Win32.SWP_NOACTIVATE);
        }

        IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_COPYDATA && lParam != IntPtr.Zero)
            {
                try
                {
                    var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                    if (cds.dwData.ToInt64() == 1 && cds.lpData != IntPtr.Zero && cds.cbData >= 8 + 24)
                        HandleTrayData(cds.lpData, cds.cbData);
                }
                catch (Exception ex) { Log.Error(ex, "Tray message"); }

                // Forward everything (tray icons, app bars, icon position queries) to Explorer and return its answer.
                // Explorer's answer must be passed back exactly (e.g. "auto-hide is off" is a 0).
                var tray = ExplorerTray();
                if (tray != IntPtr.Zero)
                {
                    Win32.SendMessageTimeout(tray, (int)msg, wParam, lParam, Win32.SMTO_ABORTIFHUNG, 3000, out var result);
                    return result;
                }
                return IntPtr.Zero;
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        void HandleTrayData(IntPtr data, int size)
        {
            if (Marshal.ReadInt32(data, 0) != TrayDataSignature) return;
            uint message = (uint)Marshal.ReadInt32(data, 4);
            IntPtr nid = data + 8;
            int cb = Marshal.ReadInt32(nid, 0);
            uint hwnd = (uint)Marshal.ReadInt32(nid, 4);
            uint id = (uint)Marshal.ReadInt32(nid, 8);
            uint flags = (uint)Marshal.ReadInt32(nid, 12);
            Guid guid = Guid.Empty;
            if ((flags & NIF_GUID) != 0 && cb >= 952 && size >= 8 + 952) guid = Marshal.PtrToStructure<Guid>(nid + 936);

            var item = _icons.FirstOrDefault(i => i.Matches(hwnd, id, guid));
            switch (message)
            {
                case NIM_ADD:
                case NIM_MODIFY:
                    if (item == null)
                    {
                        if (message == NIM_MODIFY && (flags & NIF_ICON) == 0) return;
                        item = new TrayIconItem { OwnerHwnd = hwnd, Id = id, Guid = guid };
                        _icons.Add(item);
                    }
                    item.OwnerHwnd = hwnd;
                    item.Id = id;
                    if ((flags & NIF_MESSAGE) != 0) item.CallbackMessage = (uint)Marshal.ReadInt32(nid, 16);
                    if ((flags & NIF_ICON) != 0) item.Icon = ToImage(new IntPtr(Marshal.ReadInt32(nid, 20)));
                    if ((flags & NIF_TIP) != 0) item.Tip = Marshal.PtrToStringUni(nid + 24) ?? "";
                    if ((flags & NIF_STATE) != 0 && cb >= 288)
                    {
                        uint state = (uint)Marshal.ReadInt32(nid, 280), mask = (uint)Marshal.ReadInt32(nid, 284);
                        if ((mask & NIS_HIDDEN) != 0) item.Hidden = (state & NIS_HIDDEN) != 0;
                    }
                    break;
                case NIM_DELETE:
                    if (item != null) _icons.Remove(item);
                    break;
                case NIM_SETVERSION:
                    if (item != null && cb >= 804) item.Version = (uint)Marshal.ReadInt32(nid, 800);
                    break;
                case NIM_SETFOCUS:
                    return;
            }
            // Drop icons whose app has gone away without saying goodbye.
            _icons.RemoveAll(i => !Win32.IsWindow(new IntPtr((int)i.OwnerHwnd)));
            Changed?.Invoke();
        }

        static ImageSource ToImage(IntPtr hicon)
        {
            if (hicon == IntPtr.Zero) return null;
            try
            {
                var bmp = Imaging.CreateBitmapSourceFromHIcon(hicon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        /// <summary>Sends a click to the app exactly as the Windows tray would.</summary>
        public void Click(TrayIconItem item, TrayClick action, int x, int y)
        {
            var owner = new IntPtr((int)item.OwnerHwnd);
            if (!Win32.IsWindow(owner)) { _icons.Remove(item); Changed?.Invoke(); return; }
            AllowSetForegroundWindow(WindowUtil.GetPid(owner));

            const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203,
                WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_CONTEXTMENU = 0x007B, NIN_SELECT = 0x400;
            bool v4 = item.Version >= 4;
            void Send(uint mouseMsg)
            {
                IntPtr w, l;
                if (v4)
                {
                    w = new IntPtr((y << 16) | (x & 0xFFFF));
                    l = new IntPtr((int)(((item.Id & 0xFFFF) << 16) | (mouseMsg & 0xFFFF)));
                }
                else
                {
                    w = new IntPtr((int)item.Id);
                    l = new IntPtr((int)mouseMsg);
                }
                SendNotifyMessage(owner, item.CallbackMessage, w, l);
            }

            switch (action)
            {
                case TrayClick.LeftClick:
                    Send(WM_MOUSEMOVE); Send(WM_LBUTTONDOWN); Send(WM_LBUTTONUP);
                    if (v4) Send(NIN_SELECT);
                    break;
                case TrayClick.LeftDoubleClick:
                    Send(WM_LBUTTONDBLCLK); Send(WM_LBUTTONUP);
                    break;
                default:
                    Send(WM_MOUSEMOVE); Send(WM_RBUTTONDOWN); Send(WM_RBUTTONUP);
                    if (v4) Send(WM_CONTEXTMENU);
                    break;
            }
        }

        public void Dispose()
        {
            if (_hwnd != IntPtr.Zero) { DestroyWindow(_hwnd); _hwnd = IntPtr.Zero; }
            if (_classRegistered) { UnregisterClass(ClassName, Win32.GetModuleHandle(null)); _classRegistered = false; }
            _icons.Clear();
        }
    }

    /// <summary>Reads the speaker volume (Windows Core Audio).</summary>
    public static class AudioVolume
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr notify);
            int UnregisterControlChangeNotify(IntPtr notify);
            int GetChannelCount(out uint count);
            int SetMasterVolumeLevel(float levelDb, ref Guid context);
            int SetMasterVolumeLevelScalar(float level, ref Guid context);
            int GetMasterVolumeLevel(out float levelDb);
            int GetMasterVolumeLevelScalar(out float level);
            int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
            int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            int GetChannelVolumeLevel(uint channel, out float levelDb);
            int GetChannelVolumeLevelScalar(uint channel, out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        /// <summary>Returns (0..1 level, muted), or null when there's no speaker.</summary>
        public static (float Level, bool Muted)? Get()
        {
            object enumObj = null, volObj = null;
            IMMDevice device = null;
            try
            {
                enumObj = new MMDeviceEnumerator();
                var enumerator = (IMMDeviceEnumerator)enumObj;
                if (enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out device) != 0 || device == null) return null;
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out volObj) != 0) return null;
                var vol = (IAudioEndpointVolume)volObj;
                vol.GetMasterVolumeLevelScalar(out float level);
                vol.GetMute(out bool muted);
                return (level, muted);
            }
            catch { return null; }
            finally
            {
                if (volObj != null) Marshal.ReleaseComObject(volObj);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumObj != null) Marshal.ReleaseComObject(enumObj);
            }
        }
    }
}
