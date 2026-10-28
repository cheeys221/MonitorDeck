using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Sound devices and volumes through Windows' Core Audio: list speakers/headphones/mics, switch the default
    /// device, set each app's volume, mute the microphone.
    /// </summary>
    public static class AudioCenter
    {
        public sealed class Device { public string Id, Name; public bool IsDefault; public override string ToString() => Name; }
        public sealed class AppSession { public int ProcessId; public string Name; public string ExePath; public float Volume; public bool Muted; internal ISimpleAudioVolume Control; }

        const int eRender = 0, eCapture = 1, eConsole = 0, eMultimedia = 1, eCommunications = 2, DEVICE_STATE_ACTIVE = 1, CLSCTX_ALL = 23;

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
        [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr n);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr n);
            [PreserveSig] int GetChannelCount(out int c);
            [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float db);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(int ch, float db, ref Guid ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(int ch, float level, ref Guid ctx);
            [PreserveSig] int GetChannelVolumeLevel(int ch, out float db);
            [PreserveSig] int GetChannelVolumeLevelScalar(int ch, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr control);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr volume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int SetDisplayName(string v, ref Guid ctx);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int SetIconPath(string v, ref Guid ctx);
            [PreserveSig] int GetGroupingParam(out Guid g);
            [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid ctx);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetProcessId(out int pid);
            [PreserveSig] int IsSystemSoundsSession();
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        // Windows' own "set default device" interface. It isn't officially documented, but every sound
        // switcher uses it and it has been stable since Windows 7.
        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(string id, IntPtr f);
            [PreserveSig] int GetDeviceFormat(string id, int def, IntPtr f);
            [PreserveSig] int ResetDeviceFormat(string id);
            [PreserveSig] int SetDeviceFormat(string id, IntPtr a, IntPtr b);
            [PreserveSig] int GetProcessingPeriod(string id, int def, IntPtr a, IntPtr b);
            [PreserveSig] int SetProcessingPeriod(string id, IntPtr p);
            [PreserveSig] int GetShareMode(string id, IntPtr m);
            [PreserveSig] int SetShareMode(string id, IntPtr m);
            [PreserveSig] int GetPropertyValue(string id, IntPtr k, IntPtr v);
            [PreserveSig] int SetPropertyValue(string id, IntPtr k, IntPtr v);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
            [PreserveSig] int SetEndpointVisibility(string id, int visible);
        }

        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigClient { }

        static Guid _ctx = Guid.Empty;
        static readonly Guid IID_EndpointVolume = typeof(IAudioEndpointVolume).GUID, IID_SessionManager2 = typeof(IAudioSessionManager2).GUID;

        static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();

        static string NameOf(IMMDevice d)
        {
            try
            {
                if (d.OpenPropertyStore(0, out var store) != 0) return "Audio device";
                var key = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 }; // friendly name
                if (store.GetValue(ref key, out var v) == 0 && v.vt == 31 && v.p != IntPtr.Zero) return Marshal.PtrToStringUni(v.p);
            }
            catch { }
            return "Audio device";
        }

        static List<Device> Devices(int flow)
        {
            var list = new List<Device>();
            try
            {
                var en = Enumerator();
                string defId = null;
                if (en.GetDefaultAudioEndpoint(flow, eMultimedia, out var def) == 0) def.GetId(out defId);
                if (en.EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, out var col) != 0) return list;
                col.GetCount(out int n);
                for (int i = 0; i < n; i++)
                {
                    if (col.Item(i, out var d) != 0) continue;
                    d.GetId(out var id);
                    list.Add(new Device { Id = id, Name = NameOf(d), IsDefault = id == defId });
                }
            }
            catch (Exception ex) { Log.Error(ex, "Audio devices"); }
            return list;
        }

        public static List<Device> Outputs() => Devices(eRender);
        public static List<Device> Inputs() => Devices(eCapture);

        /// <summary>Makes a device the default for everything (music, games and calls).</summary>
        public static void SetDefault(string id)
        {
            try
            {
                var policy = (IPolicyConfig)new PolicyConfigClient();
                foreach (var role in new[] { eConsole, eMultimedia, eCommunications }) policy.SetDefaultEndpoint(id, role);
            }
            catch (Exception ex) { Log.Error(ex, "Set default audio device"); }
        }

        public static void SetDefaultByName(string name)
        {
            var d = Outputs().Concat(Inputs()).FirstOrDefault(x => x.Name.IndexOf(name ?? "", StringComparison.OrdinalIgnoreCase) >= 0);
            if (d != null) SetDefault(d.Id);
        }

        /// <summary>Switches to the next output (speakers → headphones → ...). Returns its name.</summary>
        public static string CycleOutput()
        {
            var list = Outputs();
            if (list.Count < 2) return list.FirstOrDefault()?.Name ?? "";
            int i = list.FindIndex(d => d.IsDefault);
            var next = list[(i + 1) % list.Count];
            SetDefault(next.Id);
            return next.Name;
        }

        static IAudioEndpointVolume EndpointVolume(int flow)
        {
            if (Enumerator().GetDefaultAudioEndpoint(flow, eMultimedia, out var d) != 0) return null;
            var iid = IID_EndpointVolume;
            return d.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var o) == 0 ? (IAudioEndpointVolume)o : null;
        }

        public static float MasterVolume
        {
            get { try { var v = EndpointVolume(eRender); if (v != null && v.GetMasterVolumeLevelScalar(out float l) == 0) return l; } catch { } return 0; }
            set { try { EndpointVolume(eRender)?.SetMasterVolumeLevelScalar(Math.Clamp(value, 0, 1), ref _ctx); } catch { } }
        }

        public static bool? MicMuted
        {
            get { try { var v = EndpointVolume(eCapture); if (v != null && v.GetMute(out bool m) == 0) return m; } catch { } return null; }
            set { try { if (value is bool m) EndpointVolume(eCapture)?.SetMute(m, ref _ctx); } catch { } }
        }

        /// <summary>Flips the microphone mute. Returns the new state (true = muted), or null if there's no mic.</summary>
        public static bool? ToggleMic()
        {
            var now = MicMuted;
            if (now == null) return null;
            MicMuted = !now.Value;
            return MicMuted;
        }

        /// <summary>Apps currently making (or able to make) sound, with their own volume.</summary>
        public static List<AppSession> Sessions()
        {
            var list = new List<AppSession>();
            try
            {
                if (Enumerator().GetDefaultAudioEndpoint(eRender, eMultimedia, out var d) != 0) return list;
                var iid = IID_SessionManager2;
                if (d.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var o) != 0) return list;
                var mgr = (IAudioSessionManager2)o;
                if (mgr.GetSessionEnumerator(out var en) != 0) return list;
                en.GetCount(out int n);
                for (int i = 0; i < n; i++)
                {
                    if (en.GetSession(i, out var s) != 0) continue;
                    s.GetState(out int state);
                    if (state == 2 /* expired */) continue;
                    s.GetProcessId(out int pid);
                    if (pid == 0) continue; // system sounds
                    var vol = (ISimpleAudioVolume)s;
                    vol.GetMasterVolume(out float level);
                    vol.GetMute(out bool muted);
                    string name = "", path = "";
                    try
                    {
                        var p = Process.GetProcessById(pid);
                        path = p.MainModule?.FileName ?? "";
                        name = string.IsNullOrEmpty(path) ? p.ProcessName : FileVersionInfo.GetVersionInfo(path).FileDescription;
                        if (string.IsNullOrWhiteSpace(name)) name = p.ProcessName;
                    }
                    catch { name = "App " + pid; }
                    // One row per app (browsers open several sessions).
                    if (list.Any(x => x.ProcessId == pid || (path.Length > 0 && x.ExePath == path))) continue;
                    list.Add(new AppSession { ProcessId = pid, Name = name, ExePath = path, Volume = level, Muted = muted, Control = vol });
                }
            }
            catch (Exception ex) { Log.Error(ex, "Audio sessions"); }
            return list.OrderBy(x => x.Name).ToList();
        }

        public static void SetAppVolume(AppSession s, float level)
        {
            try { s.Control?.SetMasterVolume(Math.Clamp(level, 0, 1), ref _ctx); } catch { }
        }

        public static void SetAppMute(AppSession s, bool muted)
        {
            try { s.Control?.SetMute(muted, ref _ctx); } catch { }
        }
    }
}
