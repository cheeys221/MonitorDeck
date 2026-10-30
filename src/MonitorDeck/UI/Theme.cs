using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MonitorDeck.UI
{
    public static class Theme
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [StructLayout(LayoutKind.Sequential)]
        struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public uint GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        const int DWMWA_CAPTION_COLOR = 35;

        /// <summary>Dark title bar matching the app background (Windows 11; harmless elsewhere).</summary>
        public static void ApplyDarkTitleBar(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int on = 1;
            DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
            SetCorners(h, 2);
            int caption = 0x001F1816; // #16181F as 0x00BBGGRR
            DwmSetWindowAttribute(h, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        }

        /// <summary>Windows 11's thin window border: a color as 0x00BBGGRR, or 0xFFFFFFFE for none.</summary>
        public static void SetBorderColor(IntPtr h, uint color)
        {
            int c = unchecked((int)color);
            DwmSetWindowAttribute(h, 34 /* DWMWA_BORDER_COLOR */, ref c, sizeof(int));
        }

        /// <summary>0 = default, 1 = square, 2 = round, 3 = small round (Windows 11).</summary>
        public static void SetCorners(IntPtr h, int preference)
        {
            DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }

        public enum Backdrop { None = 0, Blur = 3, Acrylic = 4 }

        /// <summary>
        /// Whether Windows' "Transparency effects" setting is on. When it's off, Windows draws no blur,
        /// so see-through panels need a solid background instead.
        /// </summary>
        public static bool TransparencyEnabled
        {
            get
            {
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                    return !(key?.GetValue("EnableTransparency") is int v) || v != 0;
                }
                catch { return true; }
            }
        }

        /// <summary>Glass effect behind a window. The tint color is ARGB.</summary>
        public static void SetBackdrop(IntPtr h, Backdrop kind, byte a, byte r, byte g, byte b)
        {
            var accent = new AccentPolicy
            {
                AccentState = (int)kind,
                AccentFlags = kind == Backdrop.Acrylic ? 2 : 0,
                GradientColor = (uint)(a << 24 | b << 16 | g << 8 | r), // ABGR
            };
            int size = Marshal.SizeOf<AccentPolicy>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = 19 /* WCA_ACCENT_POLICY */, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(h, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
    }
}
