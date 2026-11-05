using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MonitorDeck.Native;
using MonitorDeck.UI;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Shares one mouse and keyboard between two PCs on the same network, like a second monitor that happens to be
    /// another computer. Push the pointer off the edge that faces the other PC and this PC's mouse and keyboard
    /// drive that one; push back to return. Copied text comes along, and files dragged across the edge are copied
    /// to wherever they're dropped. Both PCs run the same code: whichever one's mouse crosses the edge is in charge.
    /// </summary>
    public sealed class ShareManager : IDisposable
    {
        public const int TcpPort = 47861, UdpPort = 47862;

        /// <summary>The running manager, for the other input hooks to check.</summary>
        public static ShareManager Current { get; private set; }

        /// <summary>True while this PC's mouse and keyboard drive the other PC: other features ignore input meanwhile.</summary>
        public static volatile bool ControllingRemote;

        /// <summary>True if the pointer at this point is about to cross to the other PC (so wrapping etc. should leave it alone).</summary>
        public static bool ClaimsEdge(int x, int y)
        {
            var m = Current;
            return m != null && m._link != null && m.PastEdge(x, y);
        }

        enum Mode { Local, Controlling, Controlled }

        sealed class Peer
        {
            public string Id, Name;
            public IPAddress Address;
            public DateTime FirstSeen, LastSeen;
        }

        readonly Engine _e;
        readonly string _deviceId = LoadDeviceId();
        readonly object _gate = new object();
        ShareSettings _s;
        string _netKey, _lastSide;
        byte[] _secret;
        string _tag;
        CancellationTokenSource _net;
        TcpListener _listener;
        UdpClient _udp;
        System.Threading.Timer _pinger;
        volatile ShareLink _link;
        string _peerId, _peerName;
        readonly ConcurrentDictionary<string, Peer> _seen = new ConcurrentDictionary<string, Peer>();
        volatile string _status = "Sharing is off.";

        public ShareFiles Files { get; }
        public string Status => _status;
        /// <summary>Raised on the UI thread when <see cref="Status"/> changes.</summary>
        public event Action StatusChanged;

        // ---- pointer state ----
        volatile Mode _mode = Mode.Local;
        volatile List<MonitorInfo> _monitors = new List<MonitorInfo>();
        RECT _virt;
        POINT _park;
        RECT _parkMonitor;
        int _rx, _ry;                                          // where we've put the pointer while the other PC drives this one
        readonly bool[] _fwdDown = new bool[256];              // keys this PC's keyboard holds down on the other PC
        readonly HashSet<int> _injKeys = new HashSet<int>();   // keys we hold down here for the other PC
        readonly HashSet<int> _injButtons = new HashSet<int>();
        volatile bool _catching, _catchBlocked;
        DispatcherTimer _jiggle;
        volatile ShareFiles.Offer _incoming;
        readonly HashSet<string> _savedToFallback = new HashSet<string>();
        ShareCover _cover;
        ShareGhost _ghost;
        string _lastClipSent, _lastClipSet;

        public ShareManager(Engine e)
        {
            _e = e;
            Current = this;
            _mouseProc = MouseHook;
            _keyProc = KeyHook;
            Files = new ShareFiles(() => _link);
            Files.Finished += r => UI(() => OnFilesFinished(r));
            Update = new ShareUpdate(() => _link);
            Update.Progress += text => UI(() => Toast.Show("", text, 4));
            Update.Sending += text => { if (text != null) UI(() => Toast.Show("", text, 4)); };
            Update.Ready += (path, v) => UI(() => InstallUpdate(path, v));
        }

        // ================= updating from the other PC =================

        public ShareUpdate Update { get; }
        volatile Version _peerVersion;

        /// <summary>The other PC's MonitorDeck version (null when not connected, or it didn't say).</summary>
        public Version PeerVersion => _link != null ? _peerVersion : null;
        public string PeerName => _link != null ? _peerName : null;
        static Version ThisVersion => ShareUpdate.Short(Updater.Current);
        /// <summary>The other PC has a newer MonitorDeck that this one could update to.</summary>
        public bool PeerIsNewer => PeerVersion is Version v && v > ThisVersion;

        /// <summary>
        /// Gets the other PC's newer version and installs it. <paramref name="ask"/>: ask first (when it's offered on
        /// connecting); "No" then skips that version until a newer one turns up.
        /// </summary>
        public void UpdateFromPeer(bool ask)
        {
            var v = PeerVersion;
            string name = PeerName;
            if (v == null || v <= ThisVersion || Update.Busy) return;
            if (ask)
            {
                if (_s?.SkippedUpdate == v.ToString()) return;
                var answer = MessageBox.Show($"{name} has MonitorDeck {v}. This PC has {ThisVersion}.\n\nCopy the new version over from {name} and install it now? MonitorDeck restarts when it's done.",
                    "MonitorDeck update", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (answer != MessageBoxResult.Yes)
                {
                    if (_s != null) { _s.SkippedUpdate = v.ToString(); _e.Save(); }
                    return;
                }
                if (PeerVersion != v) return; // disconnected meanwhile
            }
            Update.Request(v);
        }

        void InstallUpdate(string path, Version v)
        {
            try
            {
                Log.Info($"Sharing: installing {v} received from {_peerName}");
                Toast.Show("", $"Installing MonitorDeck {v}. It'll restart in a moment.", 5);
                Process.Start(new ProcessStartInfo(path, "--quiet") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Share update install");
                MessageBox.Show("Couldn't start the update: " + ex.Message, "MonitorDeck update");
            }
        }

        string VersionNote()
        {
            var v = _peerVersion;
            if (v == null) return "";
            if (v > ThisVersion) return $" It has MonitorDeck {v}, newer than this PC's {ThisVersion}.";
            if (v < ThisVersion) return $" It has MonitorDeck {v}; this PC has {ThisVersion}, which it can update to from its own Share page.";
            return "";
        }

        static void UI(Action a) => Application.Current?.Dispatcher.BeginInvoke(a, DispatcherPriority.Send);

        void SetStatus(string text)
        {
            _status = text;
            UI(() => StatusChanged?.Invoke());
        }

        static string LoadDeviceId()
        {
            // Kept out of settings.json, so PCs that sync their settings still have their own ids.
            var file = Path.Combine(AppPaths.DataDir, "share-id.txt");
            try
            {
                if (File.Exists(file))
                {
                    var id = File.ReadAllText(file).Trim();
                    if (id.Length >= 16) return id;
                }
                var fresh = Guid.NewGuid().ToString("N");
                File.WriteAllText(file, fresh);
                return fresh;
            }
            catch { return Guid.NewGuid().ToString("N"); }
        }

        /// <summary>This PC's name and network addresses, for the settings page.</summary>
        public static string ThisPc
        {
            get
            {
                var ips = LocalAddresses();
                return Environment.MachineName + (ips.Count > 0 ? "  ·  " + string.Join(", ", ips) : "");
            }
        }

        // ================= settings and networking =================

        public void Configure(ShareSettings s)
        {
            _s = s;
            if (_lastSide != null && s.Side != _lastSide)
            {
                // Chosen here just now: this choice wins, and the other PC takes the opposite side.
                s.SideSetAt = DateTime.UtcNow.Ticks;
                string side = s.Side;
                long at = s.SideSetAt;
                _link?.Send(ShareMsg.Build(ShareMsg.SideSync, w => { w.Write(side); w.Write(at); }));
            }
            _lastSide = s.Side;

            string key = $"{s.Enabled}|{ShareLink.NormalizeKey(s.Key)}|{(s.PeerHost ?? "").Trim()}";
            if (key == _netKey) return;
            _netKey = key;
            StopNetwork();
            if (!s.Enabled) { SetStatus("Sharing is off."); return; }
            if (ShareLink.NormalizeKey(s.Key).Length < 8) { SetStatus("Type a pairing key (at least 8 letters or digits), the same one on both PCs."); return; }
            _secret = ShareLink.DeriveSecret(s.Key);
            _tag = ShareLink.KeyTag(_secret);
            StartNetwork();
        }

        public void RefreshMonitors()
        {
            var all = Monitors.GetAll();
            if (all.Count == 0) return;
            _virt = Monitors.VirtualBounds(all);
            _monitors = all;
        }

        void StartNetwork()
        {
            _net = new CancellationTokenSource();
            var ct = _net.Token;
            SetStatus("Looking for your other PC on the network…");
            try
            {
                _listener = new TcpListener(IPAddress.Any, TcpPort);
                _listener.Start();
                _ = AcceptLoop(_listener, ct);
            }
            catch (Exception ex)
            {
                _listener = null;
                Log.Error(ex, "Share listen");
                SetStatus($"Another program is using port {TcpPort}, so the other PC can't connect to this one (this one can still connect to it).");
            }
            try
            {
                _udp = new UdpClient();
                _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.EnableBroadcast = true;
                _udp.Client.Bind(new IPEndPoint(IPAddress.Any, UdpPort));
                _ = DiscoveryLoop(_udp, ct);
            }
            catch (Exception ex) { Log.Error(ex, "Share discovery"); }
            _ = Task.Run(() => ConnectLoop(ct));
            _pinger = new System.Threading.Timer(_ => Heartbeat(), null, 1000, 1000);
        }

        void StopNetwork()
        {
            var net = _net;
            _net = null;
            try { net?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            try { _udp?.Dispose(); } catch { }
            _udp = null;
            _pinger?.Dispose();
            _pinger = null;
            _link?.Close("Sharing was turned off here.");
            _seen.Clear();
        }

        async Task AcceptLoop(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await listener.AcceptTcpClientAsync(ct); }
                catch { return; }
                _ = Task.Run(() => Handshake(c, false, ct, null));
            }
        }

        async Task ConnectLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_link == null)
                    {
                        string host = (_s?.PeerHost ?? "").Trim();
                        if (host.Length > 0) await TryConnect(host, null, ct);
                        var now = DateTime.UtcNow;
                        foreach (var p in _seen.Values.Where(p => p.LastSeen > now.AddSeconds(-10)).ToList())
                        {
                            if (_link != null || ct.IsCancellationRequested) break;
                            // Normally the PC with the smaller id dials; the other waits a little before trying too
                            // (in case a firewall only lets connections through one way).
                            if (string.CompareOrdinal(_deviceId, p.Id) < 0 || now - p.FirstSeen > TimeSpan.FromSeconds(7))
                                await TryConnect(null, p.Address, ct);
                        }
                    }
                }
                catch (Exception ex) { Log.Error(ex, "Share connect"); }
                try { await Task.Delay(2500, ct); } catch { return; }
            }
        }

        async Task TryConnect(string host, IPAddress address, CancellationToken ct)
        {
            var tcp = new TcpClient();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(2500);
                if (address != null) await tcp.ConnectAsync(address, TcpPort, timeout.Token);
                else await tcp.ConnectAsync(host, TcpPort, timeout.Token);
            }
            catch
            {
                tcp.Dispose();
                if (host != null && _link == null && _seen.IsEmpty && !ct.IsCancellationRequested)
                    SetStatus($"Couldn't reach {host}. Check that sharing is on there, and that Windows Firewall lets MonitorDeck through on both PCs.");
                return;
            }
            await Task.Run(() => Handshake(tcp, true, ct, host ?? address.ToString()));
        }

        byte[] HelloMessage()
        {
            var s = _s;
            string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
            return ShareMsg.Build(ShareMsg.Hello, w =>
            {
                w.Write(_deviceId);
                w.Write(Environment.MachineName);
                w.Write(s.Side);
                w.Write(s.SideSetAt);
                w.Write(version);
            });
        }

        void Handshake(TcpClient tcp, bool initiator, CancellationToken ct, string target)
        {
            ShareLink link = null;
            target ??= (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "the other PC";
            try
            {
                if (_link != null || _secret == null) { tcp.Dispose(); return; }
                link = ShareLink.Open(tcp, _secret, initiator, HelloMessage());
                using var r = new BinaryReader(new MemoryStream(link.FirstMessage), Encoding.UTF8);
                if (r.ReadByte() != ShareMsg.Hello) throw new InvalidDataException("The other PC said something unexpected.");
                string id = r.ReadString(), name = r.ReadString(), side = r.ReadString();
                long at = r.ReadInt64();
                string version = r.BaseStream.Position < r.BaseStream.Length ? r.ReadString() : "";
                if (id == _deviceId || ct.IsCancellationRequested) { link.Dispose(); return; }
                Adopt(link, id, name, side, at, ShareUpdate.Parse(version));
            }
            catch (ShareKeyMismatchException)
            {
                link?.Dispose();
                try { tcp.Dispose(); } catch { }
                if (_link == null) SetStatus($"Reached {target}, but its pairing key is different. Use the same key on both PCs.");
            }
            catch (Exception ex)
            {
                link?.Dispose();
                try { tcp.Dispose(); } catch { }
                if (ex is InvalidDataException && _link == null) SetStatus(ex.Message);
            }
        }

        void Adopt(ShareLink link, string id, string name, string side, long at, Version version)
        {
            lock (_gate)
            {
                if (_link != null) { link.Dispose(); return; }
                _peerId = id;
                _peerName = name;
                _peerVersion = version;
                _link = link;
            }
            link.Received += OnMessage;
            link.Closed += OnClosed;
            link.Start();
            ResolveSides(side, at);
            RefreshMonitors();
            StartInput();
            Log.Info($"Sharing: connected to {name} ({link.Address})");
            SetStatus($"Connected to {name} ({link.Address})." + VersionNote());
            UI(() => Toast.Show("", $"Connected to {name}", 2.5));
            // The other PC has a newer MonitorDeck: offer it (once the "connected" note has been seen).
            if (version != null && version > ThisVersion)
                Task.Delay(2500).ContinueWith(_ => UI(() => { if (_link == link) UpdateFromPeer(true); }));
        }

        void OnClosed(ShareLink link, string reason)
        {
            lock (_gate)
            {
                if (_link != link) return;
                _link = null;
            }
            EndControlling(null);
            EndControlled(false);
            Files.OnDisconnected();
            Update.OnDisconnected();
            StopInput();
            UI(() => { CancelIncoming(); CatchFailed(false); _cover?.Off(); });
            string name = _peerName;
            bool on = _net != null;
            Log.Info($"Sharing: disconnected from {name}: {reason}");
            SetStatus(on ? $"Lost the connection to {name}. Looking for it again…" : "Sharing is off.");
            if (on) UI(() => Toast.Show("", $"Disconnected from {name}", 2.5));
        }

        void Heartbeat()
        {
            var link = _link;
            if (link == null) return;
            if (link.IsClosed) { OnClosed(link, "Closed."); return; }
            link.Send(new[] { ShareMsg.Ping });
            if (DateTime.UtcNow - link.LastHeard > TimeSpan.FromSeconds(6)) link.Close("The other PC stopped answering.");
        }

        async Task DiscoveryLoop(UdpClient udp, CancellationToken ct)
        {
            _ = Task.Run(async () =>
            {
                var msg = Encoding.UTF8.GetBytes($"MDSHARE1\n{_deviceId}\n{Environment.MachineName}\n{_tag}\n{TcpPort}");
                while (!ct.IsCancellationRequested)
                {
                    if (_link == null)
                        foreach (var b in BroadcastAddresses())
                            try { udp.Send(msg, msg.Length, new IPEndPoint(b, UdpPort)); } catch { }
                    try { await Task.Delay(2000, ct); } catch { return; }
                }
            });
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult res;
                try { res = await udp.ReceiveAsync(ct); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch { continue; }
                try
                {
                    var parts = Encoding.UTF8.GetString(res.Buffer).Split('\n');
                    if (parts.Length < 5 || parts[0] != "MDSHARE1" || parts[3] != _tag || parts[1] == _deviceId) continue;
                    var now = DateTime.UtcNow;
                    var p = _seen.GetOrAdd(parts[1], id => new Peer { Id = id, FirstSeen = now });
                    p.Name = parts[2];
                    p.Address = res.RemoteEndPoint.Address;
                    p.LastSeen = now;
                    if (_link == null && _status.StartsWith("Looking")) SetStatus($"Found {p.Name}, connecting…");
                }
                catch { }
            }
        }

        static List<IPAddress> BroadcastAddresses()
        {
            var list = new List<IPAddress> { IPAddress.Broadcast };
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                        var ip = ua.Address.GetAddressBytes();
                        var mask = ua.IPv4Mask.GetAddressBytes();
                        var b = new byte[4];
                        for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                        var a = new IPAddress(b);
                        if (!list.Contains(a)) list.Add(a);
                    }
                }
            }
            catch { }
            return list;
        }

        public static List<string> LocalAddresses()
        {
            var list = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (ni.GetIPProperties().GatewayAddresses.Count == 0) continue; // skip virtual adapters (WSL, Hyper-V)
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) list.Add(ua.Address.ToString());
                }
            }
            catch { }
            return list;
        }

        // ================= which side the other PC is on =================

        void ResolveSides(string theirSide, long theirAt)
        {
            if (Array.IndexOf(ShareSettings.Sides, theirSide) < 0) return;
            if (theirSide == ShareSettings.Opposite(_s.Side)) return;
            bool theyWin = theirAt > _s.SideSetAt || (theirAt == _s.SideSetAt && string.CompareOrdinal(_peerId, _deviceId) < 0);
            if (theyWin) AdoptSide(ShareSettings.Opposite(theirSide), theirAt);
        }

        void AdoptSide(string side, long at)
        {
            if (Array.IndexOf(ShareSettings.Sides, side) < 0) return;
            UI(() =>
            {
                if (_s == null) return;
                _lastSide = side;
                _s.Side = side;
                _s.SideSetAt = at;
                _e.Save();
            });
        }

        bool PastEdge(int x, int y)
        {
            var v = _virt;
            return _s?.Side switch
            {
                "Left" => x < v.Left,
                "Above" => y < v.Top,
                "Below" => y >= v.Bottom,
                _ => x >= v.Right,
            };
        }

        bool Horizontal => _s?.Side is "Left" or "Right" or null;

        /// <summary>How far along the shared edge a point is, 0 to 1.</summary>
        double Fraction(int x, int y)
        {
            var v = _virt;
            return Horizontal ? Math.Clamp((y - v.Top) / (double)Math.Max(1, v.Height - 1), 0, 1)
                              : Math.Clamp((x - v.Left) / (double)Math.Max(1, v.Width - 1), 0, 1);
        }

        /// <summary>The point on the shared edge at a fraction along it, moved <paramref name="inset"/> pixels inward.</summary>
        POINT EdgePoint(double f, int inset)
        {
            var v = _virt;
            int along = Horizontal ? v.Top + (int)Math.Round(f * (v.Height - 1)) : v.Left + (int)Math.Round(f * (v.Width - 1));
            var p = _s?.Side switch
            {
                "Left" => new POINT(v.Left + inset, along),
                "Above" => new POINT(along, v.Top + inset),
                "Below" => new POINT(along, v.Bottom - 1 - inset),
                _ => new POINT(v.Right - 1 - inset, along),
            };
            return Clamp(p.X, p.Y);
        }

        POINT Inward => _s?.Side switch { "Left" => new POINT(1, 0), "Above" => new POINT(0, 1), "Below" => new POINT(0, -1), _ => new POINT(-1, 0) };

        /// <summary>The nearest point that's on a monitor.</summary>
        POINT Clamp(int x, int y)
        {
            long best = long.MaxValue;
            var result = new POINT(x, y);
            foreach (var m in _monitors)
            {
                var b = m.Bounds;
                int cx = Math.Clamp(x, b.Left, b.Right - 1), cy = Math.Clamp(y, b.Top, b.Bottom - 1);
                long d = (long)(cx - x) * (cx - x) + (long)(cy - y) * (cy - y);
                if (d < best) { best = d; result = new POINT(cx, cy); if (d == 0) break; }
            }
            return result;
        }

        RECT MonitorAt(POINT p)
        {
            var list = _monitors;
            return (list.FirstOrDefault(m => m.Bounds.Contains(p.X, p.Y)) ?? Monitors.FromPoint(p.X, p.Y, list)).Bounds;
        }

        // ================= input hooks (on their own thread, so a busy UI never makes the pointer lag) =================

        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
        [StructLayout(LayoutKind.Sequential)] struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
        [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

        const int WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205,
            WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_MOUSEWHEEL = 0x20A, WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C, WM_MOUSEHWHEEL = 0x20E;

        readonly LowLevelMouseProc _mouseProc, _keyProc;
        Thread _input;
        uint _inputThreadId;

        void StartInput()
        {
            lock (_gate)
            {
                if (_input != null) return;
                var ready = new ManualResetEventSlim();
                _input = new Thread(() =>
                {
                    _inputThreadId = GetCurrentThreadId();
                    var mod = Win32.GetModuleHandle(null);
                    var mouse = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _mouseProc, mod, 0);
                    var keys = Win32.SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _keyProc, mod, 0);
                    ready.Set();
                    while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
                    Win32.UnhookWindowsHookEx(mouse);
                    Win32.UnhookWindowsHookEx(keys);
                }) { IsBackground = true, Name = "MonitorDeck share input" };
                _input.Start();
                ready.Wait(2000);
            }
        }

        void StopInput()
        {
            Thread t;
            lock (_gate) { t = _input; _input = null; }
            if (t == null) return;
            PostThreadMessage(_inputThreadId, 0x12 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            if (Thread.CurrentThread != t) t.Join(1500);
        }

        static bool Held(int vk) => (Win32.GetAsyncKeyState(vk) & 0x8000) != 0;

        IntPtr MouseHook(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
                if ((info.flags & 0x3) == 0) // real mouse input, not injected (by us or anyone)
                {
                    try { if (OnMouse(w.ToInt32(), info)) return new IntPtr(1); }
                    catch (Exception ex) { Log.Error(ex, "Share mouse"); }
                }
            }
            return Win32.CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        IntPtr KeyHook(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(l);
                if ((k.flags & 0x10) == 0) // real key press, not injected
                {
                    try { if (OnKey(w.ToInt32(), k)) return new IntPtr(1); }
                    catch (Exception ex) { Log.Error(ex, "Share keys"); }
                }
            }
            return Win32.CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        /// <summary>This PC's own mouse did something. Returns true to keep it from this PC.</summary>
        bool OnMouse(int msg, MSLLHOOKSTRUCT info)
        {
            var link = _link;
            if (link == null) return false;
            switch (_mode)
            {
                case Mode.Controlling:
                    Forward(link, msg, info);
                    return true;

                case Mode.Controlled:
                    // Someone is using this PC's own mouse: it takes over here (a tiny nudge doesn't count).
                    if (msg == WM_MOUSEMOVE && Math.Abs(info.pt.X - _rx) + Math.Abs(info.pt.Y - _ry) < 6) return false;
                    EndControlled(true);
                    return false;

                default:
                    if (msg == WM_LBUTTONUP)
                    {
                        _catchBlocked = false;
                        if (_catching) UI(() => CatchFailed(false));
                        if (_incoming != null) { var p = info.pt; UI(() => DropIncoming(p)); }
                        return false;
                    }
                    if (msg != WM_MOUSEMOVE || _catching || !PastEdge(info.pt.X, info.pt.Y)) return false;
                    if (_e.Mouse.IsLocked || Held(0x02) || Held(0x04)) return false;
                    if (Held(0x01))
                    {
                        // Dragging something to the edge: if it's files, they come along.
                        if (!_catchBlocked && _incoming == null) BeginCatch(Clamp(info.pt.X, info.pt.Y), false);
                        return false;
                    }
                    StartControlling(info.pt, null);
                    return true;
            }
        }

        void Forward(ShareLink link, int msg, MSLLHOOKSTRUCT info)
        {
            switch (msg)
            {
                case WM_MOUSEMOVE:
                    int dx = info.pt.X - _park.X, dy = info.pt.Y - _park.Y;
                    if (dx != 0 || dy != 0) link.Send(ShareMsg.MoveBy(dx, dy));
                    break;
                case WM_LBUTTONDOWN: case WM_LBUTTONUP: SendButton(link, 1, msg == WM_LBUTTONDOWN); break;
                case WM_RBUTTONDOWN: case WM_RBUTTONUP: SendButton(link, 2, msg == WM_RBUTTONDOWN); break;
                case WM_MBUTTONDOWN: case WM_MBUTTONUP: SendButton(link, 3, msg == WM_MBUTTONDOWN); break;
                case WM_XBUTTONDOWN: case WM_XBUTTONUP: SendButton(link, (info.mouseData >> 16) == 2 ? 5 : 4, msg == WM_XBUTTONDOWN); break;
                case WM_MOUSEWHEEL:
                case WM_MOUSEHWHEEL:
                    int delta = (short)(info.mouseData >> 16);
                    bool horizontal = msg == WM_MOUSEHWHEEL;
                    link.Send(ShareMsg.Build(ShareMsg.Wheel, w => { w.Write(delta); w.Write(horizontal); }));
                    break;
            }
        }

        static void SendButton(ShareLink link, int button, bool down) =>
            link.Send(ShareMsg.Build(ShareMsg.Button, w => { w.Write((byte)button); w.Write(down); }));

        /// <summary>This PC's own keyboard did something. Returns true to keep it from this PC.</summary>
        bool OnKey(int msg, KBDLLHOOKSTRUCT k)
        {
            var link = _link;
            if (link == null) return false;
            bool down = msg is 0x100 or 0x104;
            int vk = (int)(k.vkCode & 0xFF);
            switch (_mode)
            {
                case Mode.Controlling:
                    // Ctrl + Alt + Home always brings the pointer back to this PC.
                    if (down && vk == 0x24 && (_fwdDown[0xA2] || _fwdDown[0xA3]) && (_fwdDown[0xA4] || _fwdDown[0xA5]))
                    {
                        link.Send(ShareMsg.Build(ShareMsg.Leave));
                        EndControlling(null);
                        return true;
                    }
                    _fwdDown[vk] = down;
                    ushort scan = (ushort)k.scanCode;
                    bool extended = (k.flags & 1) != 0;
                    link.Send(ShareMsg.Build(ShareMsg.Key, w => { w.Write((ushort)vk); w.Write(scan); w.Write(extended); w.Write(down); }));
                    return true;

                case Mode.Controlled:
                    EndControlled(true);
                    return false;

                default:
                    if (down && vk == 0x1B && _incoming != null) UI(CancelIncoming);
                    return false;
            }
        }

        // ================= this PC drives the other one =================

        void StartControlling(POINT pt, string offerId)
        {
            var link = _link;
            if (link == null) return;
            double f = Fraction(pt.X, pt.Y);
            var mon = MonitorAt(Clamp(pt.X, pt.Y));
            lock (_gate)
            {
                if (_mode != Mode.Local) return;
                _mode = Mode.Controlling;
                ControllingRemote = true;
                Array.Clear(_fwdDown);
                _parkMonitor = mon;
                _park = new POINT(mon.Left + mon.Width / 2, mon.Top + mon.Height / 2);
            }
            ShareInput.ReleaseModifiers();
            link.Send(ShareMsg.Build(ShareMsg.Enter, w => { w.Write(f); w.Write(offerId ?? ""); }));
            var park = _park;
            Win32.SetCursorPos(park.X, park.Y);
            UI(() =>
            {
                if (_mode != Mode.Controlling) return;
                Cover.HidePointer(mon);
                Win32.SetCursorPos(park.X, park.Y); // a move over the cover, so the hidden pointer shows (as nothing)
            });
            SendClipboard();
        }

        void EndControlling(POINT? at)
        {
            lock (_gate)
            {
                if (_mode != Mode.Controlling) return;
                _mode = Mode.Local;
                ControllingRemote = false;
                Array.Clear(_fwdDown);
            }
            var p = at ?? _park;
            UI(() =>
            {
                if (_mode == Mode.Controlling) return;
                if (!_catching) _cover?.Off();
                Win32.SetCursorPos(p.X, p.Y);
            });
        }

        void OnReturn(double f, string offerId)
        {
            if (_mode != Mode.Controlling) return;
            RefreshMonitors();
            EndControlling(EdgePoint(f, 3));
            var offer = string.IsNullOrEmpty(offerId) ? null : Files.Find(offerId);
            if (offer != null) StartIncoming(offer);
        }

        // ================= the other PC drives this one =================

        void OnEnter(double f, string offerId)
        {
            if (_mode == Mode.Controlling)
            {
                // Both mice crossed at the same moment: the PC with the smaller id stays in charge.
                if (string.CompareOrdinal(_deviceId, _peerId) < 0) return;
                EndControlling(null);
            }
            if (_catching) UI(() => CatchFailed(false));
            RefreshMonitors();
            var p = EdgePoint(f, 0);
            lock (_gate)
            {
                _mode = Mode.Controlled;
                _rx = p.X;
                _ry = p.Y;
                _injKeys.Clear();
                _injButtons.Clear();
                _catchBlocked = false;
            }
            ShareInput.MoveTo(p.X, p.Y);
            var offer = string.IsNullOrEmpty(offerId) ? null : Files.Find(offerId);
            if (offer != null) StartIncoming(offer);
        }

        void OnRemoteMove(int dx, int dy)
        {
            if (_mode != Mode.Controlled || _catching) return;
            int nx = _rx + dx, ny = _ry + dy;
            var p = Clamp(nx, ny);
            if (PastEdge(nx, ny))
            {
                bool left, other;
                lock (_gate) { left = _injButtons.Contains(1); other = _injButtons.Any(b => b != 1); }
                if (!left && !other) { ReturnToPeer(Fraction(nx, ny), null); return; }
                if (left && !_catchBlocked && _incoming == null) { _rx = p.X; _ry = p.Y; ShareInput.MoveTo(p.X, p.Y); BeginCatch(p, true); return; }
            }
            _rx = p.X;
            _ry = p.Y;
            ShareInput.MoveTo(p.X, p.Y);
        }

        void OnRemoteButton(int button, bool down)
        {
            if (_mode != Mode.Controlled) return;
            if (button == 1 && !down)
            {
                _catchBlocked = false;
                if (_catching) UI(() => CatchFailed(false));
                bool held;
                lock (_gate) held = _injButtons.Contains(1);
                if (_incoming != null && !held) { var p = new POINT(_rx, _ry); UI(() => DropIncoming(p)); return; }
            }
            lock (_gate)
            {
                if (down) _injButtons.Add(button);
                else if (!_injButtons.Remove(button)) return; // never pressed here
            }
            ShareInput.Button(button, down);
        }

        void OnRemoteKey(ushort vk, ushort scan, bool extended, bool down)
        {
            if (_mode != Mode.Controlled) return;
            if (down && vk == 0x1B && _incoming != null) { UI(CancelIncoming); return; }
            int id = vk | (scan << 8) | (extended ? 1 << 24 : 0);
            lock (_gate) { if (down) _injKeys.Add(id); else _injKeys.Remove(id); }
            ShareInput.Key(vk, scan, extended, !down);
        }

        /// <summary>Lets go of every key and button we were holding down for the other PC.</summary>
        void ReleaseInjected()
        {
            int[] keys, buttons;
            lock (_gate)
            {
                keys = _injKeys.ToArray();
                buttons = _injButtons.ToArray();
                _injKeys.Clear();
                _injButtons.Clear();
            }
            foreach (var k in keys) ShareInput.Key((ushort)(k & 0xFF), (ushort)((k >> 8) & 0xFFFF), (k & (1 << 24)) != 0, true);
            foreach (var b in buttons) ShareInput.Button(b, false);
        }

        void ReturnToPeer(double f, string offerId)
        {
            lock (_gate)
            {
                if (_mode != Mode.Controlled) return;
                _mode = Mode.Local;
            }
            ReleaseInjected();
            _link?.Send(ShareMsg.Build(ShareMsg.Return, w => { w.Write(f); w.Write(offerId ?? ""); }));
            if (_incoming != null) UI(CancelIncoming);
            SendClipboard();
        }

        void EndControlled(bool tellPeer)
        {
            lock (_gate)
            {
                if (_mode != Mode.Controlled) return;
                _mode = Mode.Local;
            }
            ReleaseInjected();
            if (tellPeer) _link?.Send(ShareMsg.Build(ShareMsg.Release));
            UI(() => { CancelIncoming(); CatchFailed(false); });
        }

        // ================= messages from the other PC =================

        void OnMessage(ShareLink link, byte[] data)
        {
            if (data.Length == 0) return;
            using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            byte type = r.ReadByte();
            switch (type)
            {
                case ShareMsg.Ping: break;
                case ShareMsg.Move: OnRemoteMove(r.ReadInt32(), r.ReadInt32()); break;
                case ShareMsg.Button: OnRemoteButton(r.ReadByte(), r.ReadBoolean()); break;
                case ShareMsg.Wheel:
                    {
                        int delta = r.ReadInt32();
                        bool horizontal = r.ReadBoolean();
                        if (_mode == Mode.Controlled) ShareInput.Wheel(delta, horizontal);
                        break;
                    }
                case ShareMsg.Key: OnRemoteKey(r.ReadUInt16(), r.ReadUInt16(), r.ReadBoolean(), r.ReadBoolean()); break;
                case ShareMsg.Enter: OnEnter(r.ReadDouble(), r.ReadString()); break;
                case ShareMsg.Return: OnReturn(r.ReadDouble(), r.ReadString()); break;
                case ShareMsg.Release: EndControlling(null); break;
                case ShareMsg.Leave: EndControlled(false); break;
                case ShareMsg.Clipboard: OnClipboard(r.ReadString()); break;
                case ShareMsg.SideSync:
                    {
                        string side = r.ReadString();
                        long at = r.ReadInt64();
                        if (Array.IndexOf(ShareSettings.Sides, side) >= 0) AdoptSide(ShareSettings.Opposite(side), at);
                        break;
                    }
                case ShareMsg.UpdateRequest or ShareMsg.UpdateRefused or ShareMsg.UpdateBegin or ShareMsg.UpdateData or ShareMsg.UpdateEnd:
                    Update.Handle(type, r);
                    break;
                default: Files.Handle(type, r); break;
            }
        }

        // ================= clipboard =================

        void SendClipboard() => UI(() =>
        {
            var link = _link;
            if (link == null || _s?.ShareClipboard != true) return;
            string text = null;
            try { if (System.Windows.Clipboard.ContainsText()) text = System.Windows.Clipboard.GetText(); } catch { }
            if (string.IsNullOrEmpty(text) || text.Length > 2_000_000 || text == _lastClipSent || text == _lastClipSet) return;
            _lastClipSent = text;
            link.Send(ShareMsg.Build(ShareMsg.Clipboard, w => w.Write(text)));
        });

        void OnClipboard(string text) => UI(() =>
        {
            if (_s?.ShareClipboard != true || string.IsNullOrEmpty(text)) return;
            _lastClipSet = text;
            for (int i = 0; i < 5; i++)
            {
                try { System.Windows.Clipboard.SetDataObject(text, true); return; }
                catch { Thread.Sleep(30); } // another app has the clipboard open for a moment
            }
        });

        // ================= dragging files across =================

        ShareCover Cover => _cover is { IsClosed: false } ? _cover : (_cover = new ShareCover());
        ShareGhost Ghost => _ghost is { IsClosed: false } ? _ghost : (_ghost = new ShareGhost());

        /// <summary>
        /// Something is being dragged against the shared edge. Put a drop target there for a moment: if the drag is
        /// files, Windows tells it which ones, and they're offered to the other PC as the pointer crosses.
        /// </summary>
        void BeginCatch(POINT edge, bool controlled)
        {
            _catching = true;
            var mon = MonitorAt(edge);
            var inward = Inward;
            UI(() =>
            {
                if (!_catching) return;
                Cover.CatchFiles(mon, files => OnCaught(files, edge, controlled));
                _jiggle?.Stop();
                int ticks = 0;
                var jiggle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                _jiggle = jiggle;
                // Tiny pointer moves keep the drag going over our window even if the mouse is held still against the edge.
                jiggle.Tick += (s, e) =>
                {
                    if (!_catching || _jiggle != jiggle) { jiggle.Stop(); return; }
                    ticks++;
                    Win32.SetCursorPos(edge.X + (ticks % 2) * inward.X, edge.Y + (ticks % 2) * inward.Y);
                    if (ticks > 16) CatchFailed(true); // not files (selecting text, moving a window): stay on this PC
                };
                jiggle.Start();
                Win32.SetCursorPos(edge.X + inward.X, edge.Y + inward.Y);
            });
        }

        void OnCaught(string[] files, POINT edge, bool controlled)
        {
            _jiggle?.Stop();
            if (!_catching) return;
            _catching = false;
            var offer = Files.CreateOffer(files);
            // End the drag on this PC. It lands on our window, which refuses it, so nothing moves here.
            ShareInput.Button(1, false);
            if (controlled)
            {
                lock (_gate) _injButtons.Remove(1);
                ReturnToPeer(Fraction(edge.X, edge.Y), offer.Id);
                var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                later.Tick += (s, e) => { later.Stop(); if (_mode != Mode.Controlling && !_catching) _cover?.Off(); };
                later.Start();
            }
            else StartControlling(edge, offer.Id);
        }

        void CatchFailed(bool block)
        {
            _jiggle?.Stop();
            if (!_catching) return;
            _catching = false;
            if (block) _catchBlocked = true;
            if (_mode != Mode.Controlling) _cover?.Off();
        }

        void StartIncoming(ShareFiles.Offer offer)
        {
            _incoming = offer;
            string from = _peerName;
            UI(() => { if (_incoming == offer) Ghost.Start($"{offer.Text} from {from}. Drop on a folder or the desktop"); });
        }

        void CancelIncoming()
        {
            _incoming = null;
            _ghost?.Stop();
        }

        void DropIncoming(POINT p)
        {
            var offer = _incoming;
            if (offer == null) return;
            _incoming = null;
            _ghost?.Stop();
            string folder = ShareFiles.FolderAt(p);
            if (folder == null)
            {
                folder = _s?.DropFolder;
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) folder = KnownFolders.Downloads;
                _savedToFallback.Add(offer.Id);
            }
            Files.Request(offer, folder);
            Toast.Show("", $"Copying {offer.Text} from {_peerName}…", 2.5);
        }

        void OnFilesFinished(ShareFiles.Result r)
        {
            bool fallback = _savedToFallback.Remove(r.Offer.Id);
            if (r.Error != null) { Toast.Show("", $"Couldn't copy {r.Offer.Text}: {r.Error}", 4); return; }
            string where = Path.GetFileName(r.Folder.TrimEnd('\\'));
            Toast.Show("", $"Copied {r.Offer.Text} to {(string.IsNullOrEmpty(where) ? r.Folder : where)}", 3);
            if (fallback && r.Items.Count > 0)
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{r.Items[0]}\"") { UseShellExecute = true }); } catch { }
        }

        public void Dispose()
        {
            StopNetwork();
            StopInput();
            ControllingRemote = false;
            try { _cover?.Close(); } catch { }
            try { _ghost?.Close(); } catch { }
            if (Current == this) Current = null;
        }
    }
}
