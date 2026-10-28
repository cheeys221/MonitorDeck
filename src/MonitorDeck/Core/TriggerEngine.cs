using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// Runs actions automatically on events: a matching window opens, gets focus or closes;
    /// MonitorDeck starts; the desktop is unlocked; or a monitor is connected/removed.
    /// </summary>
    public sealed class TriggerEngine
    {
        sealed class Seen { public string Process, Title, Class; }

        readonly Engine _engine;
        readonly Dictionary<IntPtr, Seen> _seen = new Dictionary<IntPtr, Seen>();
        readonly HashSet<IntPtr> _pending = new HashSet<IntPtr>();

        public TriggerEngine(Engine engine) { _engine = engine; }

        IEnumerable<TriggerRule> Rules(string when) =>
            _engine.Settings.TriggersEnabled
                ? _engine.Settings.Triggers.Where(r => r.Enabled && r.When == when && !string.IsNullOrEmpty(r.ActionId)).ToList()
                : Enumerable.Empty<TriggerRule>();

        static Seen Describe(IntPtr h) => new Seen { Process = WindowUtil.GetProcessName(h), Title = WindowUtil.GetTitle(h), Class = WindowUtil.GetClass(h) };

        /// <summary>Marks all current windows as already seen so only new ones fire "opened" rules.</summary>
        public void Prime()
        {
            _seen.Clear();
            foreach (var h in WindowUtil.GetAppWindows(true)) _seen[h] = Describe(h);
        }

        public void OnShown(IntPtr h)
        {
            if (_seen.ContainsKey(h) || _pending.Contains(h)) return;
            if (Win32.GetAncestor(h, Win32.GA_ROOT) != h) return;
            _pending.Add(h);
            CheckLater(h, 0);
        }

        void CheckLater(IntPtr h, int attempt)
        {
            // Give the app a moment to finish creating the window (title, size...).
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (!Win32.IsWindow(h) || _seen.ContainsKey(h)) { _pending.Remove(h); return; }
                if (!WindowUtil.IsAppWindow(h))
                {
                    if (attempt < 4) CheckLater(h, attempt + 1);
                    else _pending.Remove(h);
                    return;
                }
                _pending.Remove(h);
                var info = Describe(h);
                _seen[h] = info;
                Fire(TriggerRule.WhenOpened, h, info);
            };
            t.Start();
        }

        public void OnFocused(IntPtr h)
        {
            if (!Rules(TriggerRule.WhenFocused).Any() || !WindowUtil.IsAppWindow(h)) return;
            Fire(TriggerRule.WhenFocused, h, Describe(h));
        }

        public void OnDestroyed(IntPtr h)
        {
            _pending.Remove(h);
            if (_seen.Remove(h, out var info)) Fire(TriggerRule.WhenClosed, IntPtr.Zero, info);
        }

        /// <summary>Events not tied to a window; window actions apply to the active window.</summary>
        public void OnGlobalEvent(string when)
        {
            foreach (var rule in Rules(when))
                _engine.RunAction(rule.ActionId, rule.Argument, Win32.GetForegroundWindow());
        }

        void Fire(string when, IntPtr h, Seen info)
        {
            if (h != IntPtr.Zero && WindowUtil.IsOwn(h)) return;
            foreach (var rule in Rules(when))
            {
                if (!ProcessMatches(rule.ProcessName, info.Process)) continue;
                if (!string.IsNullOrWhiteSpace(rule.TitleContains) && info.Title.IndexOf(rule.TitleContains.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!string.IsNullOrWhiteSpace(rule.ClassName) && !string.Equals(rule.ClassName.Trim(), info.Class, StringComparison.OrdinalIgnoreCase)) continue;
                _engine.RunAction(rule.ActionId, rule.Argument, h != IntPtr.Zero ? h : Win32.GetForegroundWindow());
            }
        }

        static bool ProcessMatches(string pattern, string process)
        {
            if (string.IsNullOrWhiteSpace(pattern)) return true;
            var p = pattern.Trim();
            if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) p = p.Substring(0, p.Length - 4);
            return string.Equals(p, process, StringComparison.OrdinalIgnoreCase);
        }
    }
}
