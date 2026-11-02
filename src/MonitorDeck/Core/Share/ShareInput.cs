using System;
using System.Runtime.InteropServices;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>Presses keys and moves/clicks the mouse on this PC, as if the other PC's mouse and keyboard were plugged in here.</summary>
    public static class ShareInput
    {
        [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] struct INPUT { public int type; public InputUnion u; }

        [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);

        const uint MOVE = 0x1, ABSOLUTE = 0x8000, VIRTUALDESK = 0x4000, WHEEL = 0x800, HWHEEL = 0x1000;
        const uint KEY_EXTENDED = 0x1, KEY_UP = 0x2;

        static void Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

        static INPUT Mouse(int dx, int dy, uint data, uint flags) =>
            new INPUT { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } } };

        /// <summary>Puts the pointer at a screen pixel, as real mouse movement (apps and games see it move).</summary>
        public static void MoveTo(int x, int y)
        {
            int vx = Win32.GetSystemMetrics(76), vy = Win32.GetSystemMetrics(77);
            int vw = Math.Max(2, Win32.GetSystemMetrics(78)), vh = Math.Max(2, Win32.GetSystemMetrics(79));
            int nx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            int ny = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            Send(Mouse(nx, ny, 0, MOVE | ABSOLUTE | VIRTUALDESK));
        }

        /// <summary>Button 1 left, 2 right, 3 middle, 4 and 5 the side buttons.</summary>
        public static void Button(int button, bool down)
        {
            uint flags = button switch
            {
                1 => down ? 0x2u : 0x4u,
                2 => down ? 0x8u : 0x10u,
                3 => down ? 0x20u : 0x40u,
                4 or 5 => down ? 0x80u : 0x100u,
                _ => 0u,
            };
            if (flags == 0) return;
            Send(Mouse(0, 0, button == 4 ? 1u : button == 5 ? 2u : 0u, flags));
        }

        public static void Wheel(int delta, bool horizontal) => Send(Mouse(0, 0, unchecked((uint)delta), horizontal ? HWHEEL : WHEEL));

        public static void Key(ushort vk, ushort scan, bool extended, bool up) =>
            Send(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = (extended ? KEY_EXTENDED : 0) | (up ? KEY_UP : 0) } } });

        /// <summary>
        /// Lets go of Shift, Ctrl, Alt and Windows if they're held on this PC. An unassigned key is tapped first so
        /// letting go of Alt or Windows on its own doesn't open a menu or the Start menu.
        /// </summary>
        public static void ReleaseModifiers()
        {
            bool any = false;
            foreach (ushort vk in new ushort[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
            {
                if ((Win32.GetAsyncKeyState(vk) & 0x8000) == 0) continue;
                if (!any) { Key(0xE8, 0, false, false); Key(0xE8, 0, false, true); any = true; }
                Key(vk, 0, vk is 0xA3 or 0xA5 or 0x5B or 0x5C, true);
            }
        }
    }
}
