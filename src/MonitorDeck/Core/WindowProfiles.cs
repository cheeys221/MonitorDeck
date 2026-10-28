using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>Saves where every window is and puts them back later.</summary>
    public static class WindowProfiles
    {
        public static WindowProfile Capture(string name)
        {
            var profile = new WindowProfile { Name = name, Created = DateTime.Now };
            foreach (var h in WindowUtil.GetAppWindows(false))
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (!Win32.GetWindowPlacement(h, ref wp)) continue;
                profile.Windows.Add(new SavedWindow
                {
                    ProcessName = WindowUtil.GetProcessName(h),
                    ClassName = WindowUtil.GetClass(h),
                    Title = WindowUtil.GetTitle(h),
                    ShowCmd = wp.showCmd,
                    Left = wp.rcNormalPosition.Left,
                    Top = wp.rcNormalPosition.Top,
                    Right = wp.rcNormalPosition.Right,
                    Bottom = wp.rcNormalPosition.Bottom,
                });
            }
            return profile;
        }

        /// <summary>Returns how many windows were moved.</summary>
        public static int Restore(WindowProfile profile)
        {
            var live = WindowUtil.GetAppWindows(false)
                .Select(h => new { Handle = h, Process = WindowUtil.GetProcessName(h), Class = WindowUtil.GetClass(h), Title = WindowUtil.GetTitle(h) })
                .ToList();
            var used = new HashSet<IntPtr>();
            int moved = 0;

            foreach (var saved in profile.Windows)
            {
                // Best match: same app, then same window type, then same title.
                var match = live
                    .Where(l => !used.Contains(l.Handle) && string.Equals(l.Process, saved.ProcessName, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(l => (l.Title == saved.Title ? 4 : 0) + (l.Class == saved.ClassName ? 2 : 0))
                    .FirstOrDefault();
                if (match == null) continue;
                used.Add(match.Handle);

                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (!Win32.GetWindowPlacement(match.Handle, ref wp)) continue;
                if (Win32.IsZoomed(match.Handle)) Win32.ShowWindow(match.Handle, Win32.SW_SHOWNOACTIVATE);

                wp.flags = 0;
                wp.rcNormalPosition = new RECT(saved.Left, saved.Top, saved.Right, saved.Bottom);
                wp.showCmd = saved.ShowCmd == Win32.SW_SHOWMAXIMIZED ? Win32.SW_SHOWMAXIMIZED
                           : saved.ShowCmd == Win32.SW_SHOWMINIMIZED ? Win32.SW_SHOWMINNOACTIVE
                           : Win32.SW_SHOWNOACTIVATE;
                if (Win32.SetWindowPlacement(match.Handle, ref wp)) moved++;
            }
            return moved;
        }
    }
}
