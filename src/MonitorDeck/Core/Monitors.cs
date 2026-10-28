using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    public sealed class MonitorInfo
    {
        public IntPtr Handle { get; init; }
        public string DeviceName { get; init; }
        public RECT Bounds { get; init; }
        public RECT WorkArea { get; init; }
        public bool IsPrimary { get; init; }
        public int Number { get; set; }

        public string Label => $"Monitor {Number}{(IsPrimary ? " (primary)" : "")}  ·  {Bounds.Width}×{Bounds.Height}";
        public override string ToString() => Label;
    }

    public static class Monitors
    {
        /// <summary>All monitors, numbered left to right (then top to bottom).</summary>
        public static List<MonitorInfo> GetAll()
        {
            var list = new List<MonitorInfo>();
            Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref RECT r, IntPtr d) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (Win32.GetMonitorInfo(h, ref mi))
                {
                    list.Add(new MonitorInfo
                    {
                        Handle = h,
                        DeviceName = mi.szDevice,
                        Bounds = mi.rcMonitor,
                        WorkArea = mi.rcWork,
                        IsPrimary = (mi.dwFlags & 1) != 0,
                    });
                }
                return true;
            }, IntPtr.Zero);

            list = list.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
            for (int i = 0; i < list.Count; i++) list[i].Number = i + 1;
            return list;
        }

        public static MonitorInfo FromHandle(IntPtr hmon, List<MonitorInfo> all = null)
        {
            all ??= GetAll();
            return all.FirstOrDefault(m => m.Handle == hmon) ?? all.FirstOrDefault(m => m.IsPrimary) ?? all.FirstOrDefault();
        }

        public static MonitorInfo FromWindow(IntPtr hwnd, List<MonitorInfo> all = null) =>
            FromHandle(Win32.MonitorFromWindow(hwnd, Win32.MONITOR_DEFAULTTONEAREST), all);

        public static MonitorInfo FromPoint(int x, int y, List<MonitorInfo> all = null) =>
            FromHandle(Win32.MonitorFromPoint(new POINT { X = x, Y = y }, Win32.MONITOR_DEFAULTTONEAREST), all);

        public static MonitorInfo FromCursor(List<MonitorInfo> all = null)
        {
            Win32.GetCursorPos(out var p);
            return FromHandle(Win32.MonitorFromPoint(p, Win32.MONITOR_DEFAULTTONEAREST), all);
        }

        public static MonitorInfo Next(MonitorInfo current, List<MonitorInfo> all, int direction)
        {
            if (all.Count == 0) return null;
            int i = Math.Max(0, all.FindIndex(m => m.Handle == current?.Handle));
            return all[((i + direction) % all.Count + all.Count) % all.Count];
        }

        public static RECT VirtualBounds(List<MonitorInfo> all)
        {
            if (all.Count == 0) return Win32.VirtualScreen();
            return new RECT(all.Min(m => m.Bounds.Left), all.Min(m => m.Bounds.Top), all.Max(m => m.Bounds.Right), all.Max(m => m.Bounds.Bottom));
        }

        public static RECT WorkAreaUnion(List<MonitorInfo> all) =>
            new RECT(all.Min(m => m.WorkArea.Left), all.Min(m => m.WorkArea.Top), all.Max(m => m.WorkArea.Right), all.Max(m => m.WorkArea.Bottom));
    }
}
