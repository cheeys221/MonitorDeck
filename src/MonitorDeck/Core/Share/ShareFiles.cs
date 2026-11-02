using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Files dragged from one PC to the other. The PC they're dragged from makes an "offer" (just the names); when
    /// they're dropped, the other PC asks for them and they're copied over, folders included. Nothing is sent
    /// unless they're dropped, and incoming paths can only ever land inside the folder they were dropped on.
    /// </summary>
    public sealed class ShareFiles
    {
        const int Chunk = 32 * 1024;

        public sealed class Offer
        {
            public string Id;
            public string Name;   // first item's name
            public int Count;     // items dragged (top level)
            public bool FromHere;
            public string[] Paths; // only on the PC the files are on
            public DateTime Created = DateTime.UtcNow;
            public string Text => Count == 1 ? Name : $"{Name} and {Count - 1} more";
        }

        /// <summary>A copy into this PC that has finished (Error null) or failed.</summary>
        public sealed class Result
        {
            public Offer Offer;
            public string Folder;
            public List<string> Items = new List<string>(); // top-level paths written
            public int Files;
            public long Bytes;
            public string Error;
        }

        sealed class Incoming
        {
            public Offer Offer;
            public string Folder;
            public Result Result;
            public readonly Dictionary<string, string> Top = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public FileStream Current;
            public string CurrentPath;
        }

        readonly Func<ShareLink> _link;
        readonly object _gate = new object();
        readonly Dictionary<string, Offer> _offers = new Dictionary<string, Offer>();
        readonly Dictionary<string, Incoming> _incoming = new Dictionary<string, Incoming>();

        /// <summary>Raised (on a background thread) when a copy into this PC finishes or fails.</summary>
        public event Action<Result> Finished;

        public ShareFiles(Func<ShareLink> link) { _link = link; }

        public Offer Find(string id)
        {
            lock (_gate) return id != null && _offers.TryGetValue(id, out var o) ? o : null;
        }

        /// <summary>Offers files and folders on this PC to the other one (sends their names only).</summary>
        public Offer CreateOffer(string[] paths)
        {
            var o = new Offer { Id = Guid.NewGuid().ToString("N"), Paths = paths, Count = paths.Length, Name = Path.GetFileName(paths[0].TrimEnd('\\', '/')), FromHere = true };
            if (string.IsNullOrEmpty(o.Name)) o.Name = paths[0];
            lock (_gate)
            {
                foreach (var old in _offers.Where(kv => kv.Value.Created < DateTime.UtcNow.AddMinutes(-30)).Select(kv => kv.Key).ToList()) _offers.Remove(old);
                _offers[o.Id] = o;
            }
            _link()?.Send(ShareMsg.Build(ShareMsg.Offer, w => { w.Write(o.Id); w.Write(o.Name); w.Write(o.Count); }));
            return o;
        }

        /// <summary>Asks the other PC for an offer's files, to be saved into <paramref name="folder"/>.</summary>
        public void Request(Offer offer, string folder)
        {
            var link = _link();
            var result = new Result { Offer = offer, Folder = folder };
            if (link == null) { result.Error = "The other PC isn't connected."; Finished?.Invoke(result); return; }
            lock (_gate) _incoming[offer.Id] = new Incoming { Offer = offer, Folder = folder, Result = result };
            link.Send(ShareMsg.Build(ShareMsg.Request, w => w.Write(offer.Id)));
        }

        /// <summary>Handles a file message from the other PC. Returns false if it wasn't one.</summary>
        public bool Handle(byte type, BinaryReader r)
        {
            switch (type)
            {
                case ShareMsg.Offer:
                    {
                        var o = new Offer { Id = r.ReadString(), Name = SafeName(r.ReadString()), Count = r.ReadInt32() };
                        lock (_gate) _offers[o.Id] = o;
                        return true;
                    }
                case ShareMsg.Request:
                    {
                        var o = Find(r.ReadString());
                        if (o?.FromHere == true) Task.Run(() => SendOffer(o));
                        return true;
                    }
                case ShareMsg.FileBegin: Begin(r.ReadString(), r.ReadString(), r.ReadInt64(), r.ReadBoolean()); return true;
                case ShareMsg.FileData:
                    {
                        string id = r.ReadString();
                        int n = r.ReadInt32();
                        Data(id, r.ReadBytes(n));
                        return true;
                    }
                case ShareMsg.FileEnd: EndFile(r.ReadString()); return true;
                case ShareMsg.OfferDone: Done(r.ReadString(), r.ReadString()); return true;
            }
            return false;
        }

        // ---------------- sending ----------------

        async Task SendOffer(Offer o)
        {
            var link = _link();
            if (link == null) return;
            string error = "";
            try
            {
                foreach (var path in o.Paths)
                {
                    string clean = path.TrimEnd('\\', '/');
                    string top = Path.GetFileName(clean);
                    if (string.IsNullOrEmpty(top)) continue; // a whole drive
                    if (Directory.Exists(clean)) await SendFolder(link, o.Id, clean, top);
                    else if (File.Exists(clean)) await SendFile(link, o.Id, clean, top);
                }
            }
            catch (Exception ex)
            {
                error = ex is IOException or UnauthorizedAccessException ? ex.Message : "Copying failed.";
                Log.Error(ex, "Sending shared files");
            }
            try { await link.SendBulkAsync(ShareMsg.Build(ShareMsg.OfferDone, w => { w.Write(o.Id); w.Write(error); })); } catch { }
        }

        static async Task SendFolder(ShareLink link, string id, string dir, string rel)
        {
            await link.SendBulkAsync(ShareMsg.Build(ShareMsg.FileBegin, w => { w.Write(id); w.Write(rel); w.Write(0L); w.Write(true); }));
            // Links into other folders (junctions) are skipped, so a folder can't pull in half the disk or loop forever.
            var opts = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var sub in Directory.EnumerateDirectories(dir, "*", opts)) await SendFolder(link, id, sub, rel + "/" + Path.GetFileName(sub));
            foreach (var file in Directory.EnumerateFiles(dir, "*", opts)) await SendFile(link, id, file, rel + "/" + Path.GetFileName(file));
        }

        static async Task SendFile(ShareLink link, string id, string file, string rel)
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk, true);
            long size = fs.Length;
            await link.SendBulkAsync(ShareMsg.Build(ShareMsg.FileBegin, w => { w.Write(id); w.Write(rel); w.Write(size); w.Write(false); }));
            var buf = new byte[Chunk];
            int n;
            while ((n = await fs.ReadAsync(buf, 0, buf.Length)) > 0)
            {
                int count = n;
                await link.SendBulkAsync(ShareMsg.Build(ShareMsg.FileData, w => { w.Write(id); w.Write(count); w.Write(buf, 0, count); }));
            }
            await link.SendBulkAsync(ShareMsg.Build(ShareMsg.FileEnd, w => w.Write(id)));
        }

        // ---------------- receiving ----------------

        Incoming Get(string id)
        {
            lock (_gate) return _incoming.TryGetValue(id, out var x) ? x : null;
        }

        void Begin(string id, string rel, long size, bool isDir)
        {
            var inc = Get(id);
            if (inc == null || inc.Result.Error != null) return;
            CloseCurrent(inc, keep: true);
            var parts = SplitRelative(rel);
            if (parts == null) { Fail(inc, "The other PC sent a file name that isn't allowed."); return; }
            if (!inc.Top.TryGetValue(parts[0], out var top))
            {
                top = UniqueName(inc.Folder, parts[0], isDir && parts.Length == 1);
                inc.Top[parts[0]] = top;
                inc.Result.Items.Add(Path.Combine(inc.Folder, top));
            }
            var full = Path.Combine(new[] { inc.Folder, top }.Concat(parts.Skip(1)).ToArray());
            try
            {
                if (isDir) { Directory.CreateDirectory(full); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                inc.Current = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None, Chunk);
                inc.CurrentPath = full;
                inc.Result.Files++;
            }
            catch (Exception ex) { Fail(inc, ex.Message); }
        }

        void Data(string id, byte[] data)
        {
            var inc = Get(id);
            if (inc?.Current == null || inc.Result.Error != null) return;
            try
            {
                inc.Current.Write(data, 0, data.Length);
                inc.Result.Bytes += data.Length;
            }
            catch (Exception ex) { Fail(inc, ex.Message); }
        }

        void EndFile(string id)
        {
            var inc = Get(id);
            if (inc != null) CloseCurrent(inc, keep: true);
        }

        void Done(string id, string error)
        {
            var inc = Get(id);
            if (inc == null) return;
            lock (_gate) _incoming.Remove(id);
            CloseCurrent(inc, keep: string.IsNullOrEmpty(error) && inc.Result.Error == null);
            if (inc.Result.Error == null && !string.IsNullOrEmpty(error)) inc.Result.Error = error;
            Finished?.Invoke(inc.Result);
        }

        void Fail(Incoming inc, string error)
        {
            inc.Result.Error ??= error;
            CloseCurrent(inc, keep: false);
        }

        static void CloseCurrent(Incoming inc, bool keep)
        {
            if (inc.Current == null) return;
            try { inc.Current.Dispose(); } catch { }
            if (!keep) { try { File.Delete(inc.CurrentPath); } catch { } }
            inc.Current = null;
            inc.CurrentPath = null;
        }

        /// <summary>The connection dropped: stop any copies (a half-copied file is removed).</summary>
        public void OnDisconnected()
        {
            List<Incoming> list;
            lock (_gate) { list = _incoming.Values.ToList(); _incoming.Clear(); }
            foreach (var inc in list)
            {
                Fail(inc, "The connection to the other PC was lost.");
                Finished?.Invoke(inc.Result);
            }
        }

        /// <summary>
        /// Splits "Folder/sub/file.txt" into safe parts. Null for anything that could escape the drop folder
        /// (.., drive letters, absolute paths, reserved names).
        /// </summary>
        public static string[] SplitRelative(string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.Length > 1000) return null;
            var parts = rel.Split('/');
            foreach (var p in parts)
                if (p.Length == 0 || p == "." || p == ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Trim().Length == 0 || IsReserved(p)) return null;
            return parts;
        }

        static bool IsReserved(string name)
        {
            var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            return stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
        }

        static string SafeName(string name)
        {
            var sb = new StringBuilder();
            foreach (var c in name ?? "") sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            return sb.Length == 0 ? "file" : sb.ToString();
        }

        /// <summary>"photo.jpg", or "photo (2).jpg" if that's taken.</summary>
        public static string UniqueName(string folder, string name, bool isDir)
        {
            if (!File.Exists(Path.Combine(folder, name)) && !Directory.Exists(Path.Combine(folder, name))) return name;
            string stem = isDir ? name : Path.GetFileNameWithoutExtension(name), ext = isDir ? "" : Path.GetExtension(name);
            for (int i = 2; ; i++)
            {
                string n = $"{stem} ({i}){ext}";
                if (!File.Exists(Path.Combine(folder, n)) && !Directory.Exists(Path.Combine(folder, n))) return n;
            }
        }

        /// <summary>
        /// The folder under a screen point: the desktop, or the folder open in a File Explorer window. Null for
        /// anything else (an app, the taskbar). Must run on the UI thread.
        /// </summary>
        public static string FolderAt(POINT p)
        {
            try
            {
                var h = Win32.WindowFromPoint(p);
                var root = Win32.GetAncestor(h, 2 /* GA_ROOT */);
                var cls = new StringBuilder(64);
                Win32.GetClassName(root, cls, cls.Capacity);
                string c = cls.ToString();
                if (c is "Progman" or "WorkerW") return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (c is not ("CabinetWClass" or "ExploreWClass")) return null;

                var titleSb = new StringBuilder(260);
                Win32.GetWindowText(root, titleSb, titleSb.Capacity);
                string title = titleSb.ToString(), best = null;
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                foreach (dynamic w in shell.Windows())
                {
                    try
                    {
                        if ((long)w.HWND != root.ToInt64()) continue;
                        string path = w.Document.Folder.Self.Path;
                        if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;
                        // Explorer windows with tabs list every tab; the window title names the one showing.
                        string loc = w.LocationName;
                        if (!string.IsNullOrEmpty(loc) && title.StartsWith(loc, StringComparison.OrdinalIgnoreCase)) return path;
                        best ??= path;
                    }
                    catch { }
                }
                return best;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Finding the drop folder");
                return null;
            }
        }
    }
}
