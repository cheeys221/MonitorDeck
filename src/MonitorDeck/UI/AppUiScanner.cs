using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using MonitorDeck.Core;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Finds the things inside app windows that a pet can play with: messages, lines of text, buttons and pictures.
    /// It reads them through UI Automation (what screen readers use) on a thread of its own, only for the few windows
    /// the pets are on or near, about once a second. It only reads; it never clicks or types anything.
    /// </summary>
    public sealed class AppUiScanner : IDisposable
    {
        /// <summary>
        /// One thing in an app ("e:" + window handle + ":" + its UI Automation id, which stays the same while it scrolls).
        /// A ledge is wide enough to stand on; a bit is small enough to bat at.
        /// </summary>
        public sealed class Item
        {
            public string Key;
            public RECT R;
            public bool Ledge, Bit;
        }

        readonly object _lock = new object();
        readonly Dictionary<IntPtr, (DateTime At, List<Item> Items)> _results = new Dictionary<IntPtr, (DateTime, List<Item>)>();
        readonly Dictionary<IntPtr, DateTime> _wanted = new Dictionary<IntPtr, DateTime>();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly HashSet<IntPtr> _complained = new HashSet<IntPtr>(); // windows that can't be read (logged once)
        readonly Thread _thread;
        volatile bool _stop;

        static readonly ControlType[] Types =
        {
            ControlType.Text, ControlType.ListItem, ControlType.Button, ControlType.Hyperlink, ControlType.Image,
            ControlType.Edit, ControlType.MenuItem, ControlType.TabItem, ControlType.CheckBox, ControlType.DataItem,
        };
        static readonly HashSet<ControlType> BitTypes = new HashSet<ControlType>
        {
            ControlType.Text, ControlType.Button, ControlType.Hyperlink, ControlType.Image, ControlType.CheckBox, ControlType.TabItem, ControlType.MenuItem,
        };

        public AppUiScanner()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "MonitorDeck pet app reader" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        /// <summary>The windows worth reading right now (the pets keep asking while they're near).</summary>
        public void Want(IEnumerable<IntPtr> hosts)
        {
            lock (_lock) foreach (var h in hosts) _wanted[h] = DateTime.UtcNow;
            _wake.Set();
        }

        /// <summary>The latest things found in a window (null if it hasn't been read yet).</summary>
        public List<Item> Get(IntPtr host)
        {
            lock (_lock) return _results.TryGetValue(host, out var r) ? r.Items : null;
        }

        void Loop()
        {
            while (!_stop)
            {
                _wake.WaitOne(250);
                if (_stop) return;
                List<IntPtr> due;
                lock (_lock)
                {
                    var now = DateTime.UtcNow;
                    // Forget windows no pet has been near for a few seconds (so the app can stop explaining itself).
                    foreach (var h in _wanted.Where(kv => (now - kv.Value).TotalSeconds > 4).Select(kv => kv.Key).ToList()) { _wanted.Remove(h); _results.Remove(h); }
                    due = _wanted.Keys.Where(h => !_results.TryGetValue(h, out var r) || (now - r.At).TotalSeconds > 0.9).ToList();
                }
                foreach (var h in due)
                {
                    List<Item> items;
                    try { items = Win32.IsWindow(h) ? Scan(h) : new List<Item>(); }
                    catch (Exception ex) { items = new List<Item>(); if (_complained.Add(h)) Log.Info("Pet app reader: " + WindowUtil.GetTitle(h) + ": " + ex.GetType().Name + " " + ex.Message); }
                    lock (_lock) if (_wanted.ContainsKey(h)) _results[h] = (DateTime.UtcNow, items);
                }
            }
        }

        /// <summary>Reads one window: the visible things in it, ledges first.</summary>
        public static List<Item> Scan(IntPtr host)
        {
            var frame = WindowUtil.GetFrame(host);
            var list = new List<Item>();
            if (frame.Width < 80 || frame.Height < 80) return list;
            var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.Add(AutomationElement.RuntimeIdProperty);
            var cond = new OrCondition(Types.Select(t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray());
            AutomationElementCollection found;
            var root = AutomationElement.FromHandle(host); // (outside the cache request, so it stays a live element)
            using (cache.Activate()) found = root.FindAll(TreeScope.Descendants, cond);

            var raw = new List<(RECT R, ControlType T, string Id)>();
            foreach (AutomationElement e in found)
            {
                if (raw.Count > 1500) break;
                try
                {
                    if (e.GetCachedPropertyValue(AutomationElement.IsOffscreenProperty) is true) continue;
                    var b = (System.Windows.Rect)e.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty);
                    if (b.IsEmpty || b.Width < 12 || b.Height < 8) continue;
                    var r = new RECT((int)Math.Round(b.Left), (int)Math.Round(b.Top), (int)Math.Round(b.Right), (int)Math.Round(b.Bottom));
                    // Inside the window, below its title bar.
                    if (r.Top < frame.Top + 26 || r.Top > frame.Bottom - 12 || r.Right < frame.Left + 10 || r.Left > frame.Right - 10) continue;
                    var id = e.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) as int[];
                    if (id == null || id.Length == 0) continue;
                    raw.Add((r, (ControlType)e.GetCachedPropertyValue(AutomationElement.ControlTypeProperty), string.Join(".", id)));
                }
                catch (ElementNotAvailableException) { }
            }

            // Ledges: wide enough to stand on, not too tall (a whole panel isn't a ledge), and no two at nearly the same height
            // over the same stretch (a message and its first line of text make one ledge, the wider one).
            var ledges = new List<(RECT R, string Id)>();
            foreach (var x in raw.Where(x => x.R.Width >= 60 && x.R.Height <= frame.Height * 0.6).OrderByDescending(x => x.R.Width))
            {
                var r = new RECT(Math.Max(x.R.Left, frame.Left + 2), x.R.Top, Math.Min(x.R.Right, frame.Right - 2), x.R.Bottom);
                if (r.Width < 60) continue;
                bool dup = ledges.Any(l => Math.Abs(l.R.Top - r.Top) < 10 && Math.Min(l.R.Right, r.Right) - Math.Max(l.R.Left, r.Left) > Math.Min(l.R.Width, r.Width) * 0.5);
                if (dup) continue;
                ledges.Add((r, x.Id));
                if (ledges.Count >= 90) break;
            }
            foreach (var l in ledges) list.Add(new Item { Key = "e:" + host + ":" + l.Id, R = l.R, Ledge = true });
            var ledgeIds = new HashSet<string>(ledges.Select(l => l.Id));
            int bits = 0;
            foreach (var x in raw)
            {
                if (!BitTypes.Contains(x.T) || x.R.Width > 520 || x.R.Height > 120 || x.R.Width < 14) continue;
                var key = "e:" + host + ":" + x.Id;
                var existing = ledgeIds.Contains(x.Id) ? list.First(i => i.Key == key) : null;
                if (existing != null) existing.Bit = true;
                else list.Add(new Item { Key = key, R = x.R, Bit = true });
                if (++bits >= 150) break;
            }
            return list;
        }

        public void Dispose()
        {
            _stop = true;
            _wake.Set();
        }
    }
}
