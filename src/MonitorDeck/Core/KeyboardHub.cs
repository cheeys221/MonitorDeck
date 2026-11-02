using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using MonitorDeck.Native;

namespace MonitorDeck.Core
{
    /// <summary>
    /// One keyboard hook for the text expander, key remapping and the Caps Lock layer. It only runs while one
    /// of them is switched on. Typed characters are kept in memory only long enough to spot a shortcut
    /// (the last few keys), and are never saved anywhere.
    /// </summary>
    public sealed class KeyboardHub : IDisposable
    {
        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const uint LLKHF_INJECTED = 0x10;

        [StructLayout(LayoutKind.Sequential)] struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

        [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] struct INPUT { public int type; public InputUnion u; }

        [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, StringBuilder buf, int cap, uint flags, IntPtr layout);
        [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);

        static readonly Dictionary<string, ushort> KeyCodes = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["CapsLock"] = 0x14, ["LeftCtrl"] = 0xA2, ["RightCtrl"] = 0xA3, ["LeftAlt"] = 0xA4, ["RightAlt"] = 0xA5, ["LeftWin"] = 0x5B, ["RightWin"] = 0x5C,
            ["LeftShift"] = 0xA0, ["RightShift"] = 0xA1, ["Escape"] = 0x1B, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Backspace"] = 0x08, ["Delete"] = 0x2E,
            ["Insert"] = 0x2D, ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25,
            ["Right"] = 0x27, ["Space"] = 0x20, ["PrintScreen"] = 0x2C, ["ScrollLock"] = 0x91, ["Pause"] = 0x13, ["Apps"] = 0x5D,
            ["VolumeUp"] = 0xAF, ["VolumeDown"] = 0xAE, ["VolumeMute"] = 0xAD, ["MediaPlayPause"] = 0xB3, ["MediaNext"] = 0xB0, ["MediaPrevious"] = 0xB1, ["Nothing"] = 0,
        };
        static KeyboardHub() { for (int i = 1; i <= 16; i++) KeyCodes["F" + i] = (ushort)(0x70 + i - 1); }

        readonly Engine _e;
        readonly LowLevelMouseProc _proc;
        IntPtr _hook;
        ExpanderSettings _expander;
        RemapSettings _remap;
        readonly Dictionary<uint, ushort> _map = new Dictionary<uint, ushort>();
        readonly StringBuilder _typed = new StringBuilder();
        bool _capsHeld, _capsUsed;

        public KeyboardHub(Engine e) { _e = e; _proc = Hook; }

        public void Configure(ExpanderSettings expander, RemapSettings remap, StartMenuSettings start)
        {
            _expander = expander;
            _remap = remap;
            _winStart = start?.Enabled == true && start.WinKey;
            _map.Clear();
            if (remap.Enabled)
                foreach (var k in remap.Keys)
                    if (KeyCodes.TryGetValue(k.From ?? "", out var from) && KeyCodes.TryGetValue(k.To ?? "", out var to) && from != 0)
                        _map[from] = to;
            bool wanted = (expander.Enabled && expander.Snippets.Count > 0) || (remap.Enabled && (_map.Count > 0 || remap.CapsLayer)) || _winStart;
            if (wanted && _hook == IntPtr.Zero) _hook = Win32.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Win32.GetModuleHandle(null), 0);
            else if (!wanted) Dispose();
        }

        static void UI(Action a) => Application.Current?.Dispatcher.BeginInvoke(a, DispatcherPriority.Send);

        IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0 || ShareManager.ControllingRemote) return Win32.CallNextHookEx(_hook, code, wParam, lParam); // keys meant for the other PC
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if ((k.flags & LLKHF_INJECTED) != 0) return Win32.CallNextHookEx(_hook, code, wParam, lParam); // our own typing
            int msg = wParam.ToInt32();
            bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN, up = msg == WM_KEYUP || msg == WM_SYSKEYUP;

            // Caps Lock layer: hold Caps Lock and press a key for a window action (Caps Lock itself no longer toggles).
            if (_remap?.Enabled == true && _remap.CapsLayer)
            {
                if (k.vkCode == 0x14)
                {
                    if (down) { if (!_capsHeld) _capsUsed = false; _capsHeld = true; }
                    if (up) _capsHeld = false;
                    return new IntPtr(1);
                }
                if (_capsHeld)
                {
                    if (down && CapsAction(k.vkCode)) { _capsUsed = true; return new IntPtr(1); }
                    if (up && IsCapsKey(k.vkCode)) return new IntPtr(1);
                }
            }

            // Key remapping.
            if (_map.TryGetValue(k.vkCode, out var to))
            {
                if (to != 0) Send(new[] { Key(to, up) });
                return new IntPtr(1);
            }

            // The Windows key on its own opens MonitorDeck's Start menu. Combinations (Win+E, Win+L…) work as always.
            if (_winStart && WinKeyHook(k.vkCode, down, up)) return new IntPtr(1);

            // Text expander: remember the last few typed characters and look for a shortcut at the end.
            if (_expander?.Enabled == true && down) Track(k);

            return Win32.CallNextHookEx(_hook, code, wParam, lParam);
        }

        bool _winStart, _winHeld, _winUsed;

        /// <summary>
        /// Watches the Windows keys. A tap on its own (no other key while it was down) opens MonitorDeck's Start
        /// menu: its release is held back, and an unassigned key (0xE8) is slipped in before letting it go, so
        /// Windows sees a key combination and doesn't open its own Start. Returns true if the key was swallowed.
        /// </summary>
        bool WinKeyHook(uint vk, bool down, bool up)
        {
            bool win = vk is 0x5B or 0x5C;
            if (!win)
            {
                if (down && _winHeld) _winUsed = true; // a combination like Win+E
                return false;
            }
            if (down)
            {
                if (!_winHeld) _winUsed = false;
                _winHeld = true;
                return false;
            }
            if (!up) return false;
            _winHeld = false;
            if (_winUsed) return false;
            // Mask key down and up, then the Windows key's own release (all sent by us, so this hook lets them by).
            Send(new[] { Key(0xE8, false), Key(0xE8, true), Key((ushort)vk, true) });
            UI(() => _e.Taskbars.OpenStartMenuFromCursor());
            return true;
        }

        static bool IsCapsKey(uint vk) => vk is 0x25 or 0x26 or 0x27 or 0x28 or 0x20 or 0x43 or 0x4D || (vk >= 0x31 && vk <= 0x39);

        bool CapsAction(uint vk)
        {
            string action = vk switch
            {
                0x25 => "win.left-half", 0x27 => "win.right-half", 0x26 => "win.maximize-toggle", 0x28 => "win.minimize",
                0x43 => "win.center", 0x4D => "win.next-monitor", 0x20 => "palette.open",
                _ => vk >= 0x31 && vk <= 0x39 ? "win.monitor-" + (vk - 0x30) : null,
            };
            if (action == null) return false;
            UI(() => _e.RunAction(action, "", Win32.GetForegroundWindow()));
            return true;
        }

        void Track(KBDLLHOOKSTRUCT k)
        {
            uint vk = k.vkCode;
            if (vk == 0x08) { if (_typed.Length > 0) _typed.Length--; return; }
            if (vk is 0x0D or 0x09 or 0x1B or 0x25 or 0x26 or 0x27 or 0x28 or 0x24 or 0x23) { _typed.Clear(); return; }
            bool ctrl = (Win32.GetAsyncKeyState(0x11) & 0x8000) != 0, alt = (Win32.GetAsyncKeyState(0x12) & 0x8000) != 0;
            if (ctrl || alt) { _typed.Clear(); return; }
            var state = new byte[256];
            if ((Win32.GetAsyncKeyState(0x10) & 0x8000) != 0) state[0x10] = 0x80;
            if ((Win32.GetKeyState(0x14) & 1) != 0) state[0x14] = 0x01;
            var buf = new StringBuilder(4);
            // Flag 4: don't disturb dead-key state (accents) for the app you're typing in.
            int n = ToUnicodeEx(vk, k.scanCode, state, buf, 4, 4, GetKeyboardLayout(0));
            if (n <= 0) return;
            _typed.Append(buf.ToString(0, n));
            if (_typed.Length > 40) _typed.Remove(0, _typed.Length - 40);
            string typed = _typed.ToString();
            var hit = _expander.Snippets.FirstOrDefault(s => !string.IsNullOrEmpty(s.Trigger) && typed.EndsWith(s.Trigger, StringComparison.Ordinal));
            if (hit == null) return;
            _typed.Clear();
            int erase = hit.Trigger.Length;
            string text = Fill(hit.Text);
            // Runs right after this key reaches the app: erase the shortcut, then type the snippet.
            UI(() => TypeReplacement(erase, text));
        }

        static string Fill(string text)
        {
            var now = DateTime.Now;
            string clip = "";
            if (text.Contains("{clipboard}")) try { clip = Clipboard.ContainsText() ? Clipboard.GetText() : ""; } catch { }
            return (text ?? "").Replace("{date}", now.ToString("d")).Replace("{time}", Units.Time(now)).Replace("{clipboard}", clip);
        }

        static INPUT Key(ushort vk, bool up) => new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } } };
        static INPUT Char(char c, bool up) => new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = 0x4 /* UNICODE */ | (up ? 2u : 0u) } } };

        static void Send(INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

        /// <summary>Types text into the active app (new lines as Enter).</summary>
        public static void TypeText(string text)
        {
            var list = new List<INPUT>();
            foreach (char c in (text ?? "").Replace("\r\n", "\n"))
            {
                if (c == '\n') { list.Add(Key(0x0D, false)); list.Add(Key(0x0D, true)); }
                else { list.Add(Char(c, false)); list.Add(Char(c, true)); }
            }
            if (list.Count > 0) Send(list.ToArray());
        }

        static void TypeReplacement(int erase, string text)
        {
            var list = new List<INPUT>();
            for (int i = 0; i < erase; i++) { list.Add(Key(0x08, false)); list.Add(Key(0x08, true)); }
            Send(list.ToArray());
            TypeText(text);
        }

        /// <summary>Presses Ctrl+V in the active app.</summary>
        public static void PasteKeys() => Send(new[] { Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true) });

        public void Dispose()
        {
            if (_hook != IntPtr.Zero) Win32.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            _capsHeld = false;
            _typed.Clear();
        }
    }
}
