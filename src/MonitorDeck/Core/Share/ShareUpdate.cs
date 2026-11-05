using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Updates MonitorDeck from the other PC: when one PC has a newer version, the older one can ask for it, and the
    /// newer one sends its installer (the copy kept in its install folder as Uninstall.exe, which installs when run
    /// with --quiet) over the encrypted sharing connection. The older PC only takes an installer it asked for, checks
    /// it arrived intact and is MonitorDeck's installer for the version it was promised, and only then runs it.
    /// </summary>
    public sealed class ShareUpdate
    {
        const int Chunk = 256 * 1024;
        const long MaxSize = 600L * 1024 * 1024;

        readonly Func<ShareLink> _link;
        readonly object _gate = new object();
        int _sending;

        // Receiving: only while we've asked for it.
        bool _requested;
        Version _want, _ver;
        FileStream _file;
        IncrementalHash _hash;
        string _path;
        long _expected, _got;
        int _lastPercent;

        /// <summary>Where this PC's own installer is (null: there isn't one to send, e.g. a developer build).</summary>
        public Func<string> SourcePath = DefaultSource;
        /// <summary>Checks a received installer is MonitorDeck's for this version: null if it is, else why not.</summary>
        public Func<string, Version, string> Verify = DefaultVerify;
        /// <summary>This PC's version.</summary>
        public Func<Version> Current = () => Short(Updater.Current);

        /// <summary>Progress and problems, for a toast ("Getting the update: 40%").</summary>
        public event Action<string> Progress;
        /// <summary>A checked installer is ready to run (on the link's thread).</summary>
        public event Action<string, Version> Ready;
        /// <summary>The other PC asked for this PC's version and it's on its way (or couldn't be sent: the text says).</summary>
        public event Action<string> Sending;

        public ShareUpdate(Func<ShareLink> link) => _link = link;

        public static Version Short(Version v) => new Version(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

        /// <summary>"0.21.3" or "0.21.3+abc123" → 0.21.3 (null if it isn't a version).</summary>
        public static Version Parse(string s)
        {
            s = (s ?? "").Split('+', '-', ' ')[0].Trim();
            return Version.TryParse(s, out var v) ? Short(v) : null;
        }

        static string DefaultSource()
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
            var file = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "Uninstall.exe");
            return file != null && File.Exists(file) ? file : null;
        }

        /// <summary>The installer must say it's MonitorDeck's setup program, for exactly the version that was offered.</summary>
        public static string DefaultVerify(string file, Version want)
        {
            var info = FileVersionInfo.GetVersionInfo(file);
            if (info.ProductName != "MonitorDeck" || info.FileDescription != "MonitorDeckSetup") return "It isn't MonitorDeck's installer.";
            var v = Parse(info.ProductVersion);
            if (v == null || v != want) return $"It's for version {info.ProductVersion}, not {want}.";
            return null;
        }

        /// <summary>The version of the installer this PC could send (null if there's none, or it's out of step with the app).</summary>
        public Version Sendable()
        {
            try
            {
                var src = SourcePath();
                if (src == null) return null;
                var v = Parse(FileVersionInfo.GetVersionInfo(src).ProductVersion);
                return v != null && v == Current() ? v : null;
            }
            catch { return null; }
        }

        // ================= asking for it (the older PC) =================

        /// <summary>Asks the other PC for its version <paramref name="version"/>.</summary>
        public bool Request(Version version)
        {
            var link = _link();
            if (link == null) return false;
            lock (_gate)
            {
                if (_requested) return true; // already on its way
                AbortLocked();
                _requested = true;
                _want = version;
            }
            Progress?.Invoke("Asking the other PC for MonitorDeck " + version + "…");
            link.Send(ShareMsg.Build(ShareMsg.UpdateRequest, w => w.Write(version.ToString())));
            return true;
        }

        public bool Busy { get { lock (_gate) return _requested; } }

        public void Handle(byte type, BinaryReader r)
        {
            switch (type)
            {
                case ShareMsg.UpdateRequest: Send(Parse(r.ReadString())); break;
                case ShareMsg.UpdateRefused:
                    {
                        string why = r.ReadString();
                        lock (_gate) { if (!_requested) return; AbortLocked(); }
                        Progress?.Invoke("The other PC couldn't send the update: " + why);
                        break;
                    }
                case ShareMsg.UpdateBegin: Begin(Parse(r.ReadString()), r.ReadInt64()); break;
                case ShareMsg.UpdateData:
                    {
                        int n = r.ReadInt32();
                        Data(r.ReadBytes(n));
                        break;
                    }
                case ShareMsg.UpdateEnd: End(r.ReadBytes(32)); break;
            }
        }

        void Begin(Version v, long length)
        {
            lock (_gate)
            {
                if (!_requested || _file != null) return; // not asked for: ignored
                if (v == null || v != _want || v <= Current() || length < 1024 * 1024 || length > MaxSize) { Fail("The other PC offered something unexpected."); return; }
                _ver = v;
                _expected = length;
                _got = 0;
                _lastPercent = -1;
                _path = Path.Combine(Path.GetTempPath(), $"MonitorDeckSetup-{v}-from-other-PC.exe");
                try
                {
                    _file = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.None);
                    _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                }
                catch (Exception ex) { Fail("Couldn't save it: " + ex.Message); return; }
            }
        }

        void Data(byte[] bytes)
        {
            int percent;
            lock (_gate)
            {
                if (_file == null) return;
                if (_got + bytes.Length > _expected) { Fail("More arrived than the other PC said it would send."); return; }
                try { _file.Write(bytes); } catch (Exception ex) { Fail("Couldn't save it: " + ex.Message); return; }
                _hash.AppendData(bytes);
                _got += bytes.Length;
                percent = (int)(_got * 100 / _expected);
                if (percent / 10 == _lastPercent / 10) return;
                _lastPercent = percent;
            }
            Progress?.Invoke($"Getting MonitorDeck {_ver} from the other PC: {percent}%");
        }

        void End(byte[] sha)
        {
            string path;
            Version v;
            lock (_gate)
            {
                if (_file == null) return;
                var mine = _hash.GetHashAndReset();
                _file.Dispose();
                _file = null;
                _hash.Dispose();
                _hash = null;
                if (_got != _expected || !CryptographicOperations.FixedTimeEquals(mine, sha)) { Fail("It didn't arrive intact. Try again."); return; }
                string problem;
                try { problem = Verify(_path, _ver); } catch (Exception ex) { problem = ex.Message; }
                if (problem != null) { Fail(problem); return; }
                path = _path;
                v = _ver;
                _path = null;
                _requested = false;
            }
            Ready?.Invoke(path, v);
        }

        /// <summary>Gives up on the update being received (and deletes what arrived). Call with the lock held.</summary>
        void Fail(string why)
        {
            AbortLocked();
            Progress?.Invoke("Update from the other PC stopped: " + why);
        }

        void AbortLocked()
        {
            _requested = false;
            try { _file?.Dispose(); } catch { }
            _file = null;
            _hash?.Dispose();
            _hash = null;
            if (_path != null) try { File.Delete(_path); } catch { }
            _path = null;
        }

        public void OnDisconnected()
        {
            bool was;
            lock (_gate) { was = _requested; AbortLocked(); }
            if (was) Progress?.Invoke("Update from the other PC stopped: the connection was lost.");
        }

        // ================= sending it (the newer PC) =================

        void Send(Version asked)
        {
            var link = _link();
            if (link == null) return;
            void Refuse(string why) => link.Send(ShareMsg.Build(ShareMsg.UpdateRefused, w => w.Write(why)));
            var have = Sendable();
            if (have == null) { Refuse("it doesn't have an installed copy of MonitorDeck to send."); Sending?.Invoke(null); return; }
            if (asked == null || asked != have) { Refuse($"it has version {have}, not {asked}."); return; }
            if (Interlocked.Exchange(ref _sending, 1) != 0) return; // one at a time
            Sending?.Invoke($"Sending MonitorDeck {have} to the other PC…");
            _ = Task.Run(async () =>
            {
                try
                {
                    using var f = new FileStream(SourcePath(), FileMode.Open, FileAccess.Read, FileShare.Read);
                    long length = f.Length;
                    await link.SendBulkAsync(ShareMsg.Build(ShareMsg.UpdateBegin, w => { w.Write(have.ToString()); w.Write(length); }));
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buf = new byte[Chunk];
                    int n;
                    while ((n = await f.ReadAsync(buf, link.Token)) > 0)
                    {
                        hash.AppendData(buf, 0, n);
                        int count = n;
                        await link.SendBulkAsync(ShareMsg.Build(ShareMsg.UpdateData, w => { w.Write(count); w.Write(buf, 0, count); }));
                    }
                    var sha = hash.GetHashAndReset();
                    await link.SendBulkAsync(ShareMsg.Build(ShareMsg.UpdateEnd, w => w.Write(sha)));
                    Sending?.Invoke($"Sent MonitorDeck {have} to the other PC. It's installing now.");
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Share update send");
                    if (!link.IsClosed) Refuse("something went wrong reading its installer.");
                }
                finally { Interlocked.Exchange(ref _sending, 0); }
            });
        }
    }
}
