using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>Reads and changes resolution, refresh rate, orientation, position and primary display.</summary>
    public static class DisplayConfig
    {
        public static readonly string[] OrientationNames = { "Landscape", "Portrait", "Landscape (flipped)", "Portrait (flipped)" };

        static DEVMODE NewDevMode() => new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };

        public static List<DisplayModeSetting> Capture()
        {
            var list = new List<DisplayModeSetting>();
            for (uint i = 0; i < 32; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!Win32.EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & Win32.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;

                var dm = NewDevMode();
                if (!Win32.EnumDisplaySettingsEx(dd.DeviceName, Win32.ENUM_CURRENT_SETTINGS, ref dm, 0)) continue;
                list.Add(new DisplayModeSetting
                {
                    DeviceName = dd.DeviceName,
                    FriendlyName = dd.DeviceString,
                    Width = dm.dmPelsWidth,
                    Height = dm.dmPelsHeight,
                    Frequency = dm.dmDisplayFrequency,
                    BitsPerPel = dm.dmBitsPerPel,
                    X = dm.dmPositionX,
                    Y = dm.dmPositionY,
                    Orientation = dm.dmDisplayOrientation,
                    Primary = (dd.StateFlags & Win32.DISPLAY_DEVICE_PRIMARY_DEVICE) != 0,
                });
            }
            return list;
        }

        /// <summary>Every resolution + refresh rate the display supports, biggest first.</summary>
        public static List<(int W, int H, int Hz)> GetModes(string device)
        {
            var set = new HashSet<(int, int, int)>();
            for (int i = 0; i < 2000; i++)
            {
                var dm = NewDevMode();
                if (!Win32.EnumDisplaySettingsEx(device, i, ref dm, 0)) break;
                if (dm.dmBitsPerPel >= 24) set.Add((dm.dmPelsWidth, dm.dmPelsHeight, dm.dmDisplayFrequency));
            }
            return set.OrderByDescending(m => m.Item1 * m.Item2).ThenByDescending(m => m.Item1).ThenByDescending(m => m.Item3).ToList();
        }

        /// <summary>Applies settings for the listed displays. Returns null on success or an error message.</summary>
        public static string Apply(IEnumerable<DisplayModeSetting> settings)
        {
            var connected = Capture().Select(c => c.DeviceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();
            int applied = 0;

            foreach (var s in settings)
            {
                if (!connected.Contains(s.DeviceName)) continue;
                var dm = NewDevMode();
                if (!Win32.EnumDisplaySettingsEx(s.DeviceName, Win32.ENUM_CURRENT_SETTINGS, ref dm, 0)) continue;

                dm.dmPelsWidth = s.Width;
                dm.dmPelsHeight = s.Height;
                dm.dmDisplayFrequency = s.Frequency;
                dm.dmPositionX = s.X;
                dm.dmPositionY = s.Y;
                dm.dmDisplayOrientation = s.Orientation;
                if (s.BitsPerPel > 0) dm.dmBitsPerPel = s.BitsPerPel;
                dm.dmFields = Win32.DM_PELSWIDTH | Win32.DM_PELSHEIGHT | Win32.DM_DISPLAYFREQUENCY | Win32.DM_POSITION |
                              Win32.DM_DISPLAYORIENTATION | Win32.DM_BITSPERPEL;

                uint flags = Win32.CDS_UPDATEREGISTRY | Win32.CDS_NORESET;
                if (s.Primary) flags |= Win32.CDS_SET_PRIMARY;
                int r = Win32.ChangeDisplaySettingsEx(s.DeviceName, ref dm, IntPtr.Zero, flags, IntPtr.Zero);
                if (r == Win32.DISP_CHANGE_SUCCESSFUL || r == Win32.DISP_CHANGE_RESTART) applied++;
                else errors.Add($"{s.DeviceName}: Windows refused the change (code {r}).");
            }

            if (applied > 0)
            {
                int r = Win32.ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
                if (r != Win32.DISP_CHANGE_SUCCESSFUL) errors.Add($"Applying the changes failed (code {r}).");
            }
            return errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
        }

        /// <summary>Changes one display's mode. Width/height are swapped to match portrait/landscape.</summary>
        public static string ChangeMode(string device, int width, int height, int hz, int orientation)
        {
            var entry = Capture().FirstOrDefault(c => c.DeviceName == device)?.Clone();
            if (entry == null) return "That display is no longer connected.";
            bool portrait = orientation % 2 == 1;
            if (portrait != (width < height)) (width, height) = (height, width);
            entry.Width = width;
            entry.Height = height;
            entry.Frequency = hz;
            entry.Orientation = orientation;
            entry.Primary = false; // don't touch which display is primary here
            return Apply(new[] { entry });
        }

        /// <summary>Makes a display primary by shifting the whole layout so it sits at 0,0.</summary>
        public static string SetPrimary(string device)
        {
            var all = Capture();
            var p = all.FirstOrDefault(c => c.DeviceName == device);
            if (p == null) return "That display is no longer connected.";
            if (p.Primary) return null;
            int dx = -p.X, dy = -p.Y;
            foreach (var d in all)
            {
                d.X += dx;
                d.Y += dy;
                d.Primary = d.DeviceName == device;
            }
            // Apply the new primary first, then the rest.
            return Apply(all.OrderByDescending(d => d.Primary));
        }
    }
}
