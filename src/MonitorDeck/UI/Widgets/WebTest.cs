#if DEBUG
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using MonitorDeck.Core;

namespace MonitorDeck.UI.Widgets
{
    /// <summary>
    /// Test builds only (--web-test &lt;folder&gt;): runs a web page widget in a window far off-screen, checks it loads,
    /// survives a redraw without reloading, and saves a snapshot of the page. Nothing shows on screen.
    /// </summary>
    static class WebTest
    {
        public static async Task Run(string folder, string url)
        {
            var log = new StringBuilder();
            void Line(string s) { log.AppendLine(s); File.WriteAllText(Path.Combine(folder, "web-test.txt"), log.ToString()); }
            try
            {
                var c = WidgetConfig.Create(WidgetConfig.Web);
                if (!string.IsNullOrEmpty(url)) c.Text = url;
                Line("default title/url: " + c.Title + " " + c.Text + "  box " + c.BoxWidth + "x" + c.BoxHeight);
                var w = new Window
                {
                    WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
                    Width = 420, Height = 600, WindowStartupLocation = WindowStartupLocation.Manual,
                };
                w.SourceInitialized += (s, e) =>
                {
                    var h = new WindowInteropHelper(w).Handle;
                    Native.Win32.SetExStyle(h, Native.Win32.GetExStyle(h) | Native.Win32.WS_EX_TOOLWINDOW);
                };
                var v1 = WidgetView.Create(c, null);
                v1.FitToBox();
                w.Content = v1.Root;
                w.Show();

                var web = await WaitFor(() => Find(v1.Root), 30);
                Line("browser created: " + (web != null));
                if (web == null) return;
                await WaitFor(() => web.CoreWebView2 != null ? web : null, 30);
                int navs = 0;
                web.CoreWebView2.NavigationStarting += (s, e) => { navs++; Line("  navigation: " + e.Uri + " user=" + e.IsUserInitiated + " redirect=" + e.IsRedirected); };
                var done = await WaitFor(() => web.CoreWebView2.DocumentTitle?.Length > 0 ? web.CoreWebView2.DocumentTitle : null, 30);
                Line("page title: " + done + "  at " + web.Source);
                Line("user data folder: " + web.CoreWebView2.Environment.UserDataFolder);
                Line("runtime: " + Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString());
                Line("zoom: " + web.ZoomFactor);

                // Redraw (as after a settings change or resize): the browser should be handed over, not reloaded.
                c.Scale = 120;
                var v2 = WidgetView.Create(c, null, v1);
                v1.Dispose();
                v2.FitToBox();
                w.Content = v2.Root;
                await Task.Delay(1500);
                Line("same browser after redraw: " + ReferenceEquals(Find(v2.Root), web) + ", reloads: " + navs + ", zoom now: " + web.ZoomFactor);

                using (var fs = File.Create(Path.Combine(folder, "web-test.png")))
                    await web.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, fs);
                Line("snapshot saved");

                // Changing the site: the same browser goes to the new address.
                c.Text = "https://example.org/";
                var v3 = WidgetView.Create(c, null, v2);
                v2.Dispose();
                v3.FitToBox();
                w.Content = v3.Root;
                await Task.Delay(3000);
                Line("after site change: " + web.Source + ", same browser: " + ReferenceEquals(Find(v3.Root), web));
                v3.Dispose();
                w.Close();
                Line("closed OK");

                // The real widget window, kept off-screen.
                var engine = new Engine();
                var manager = new WidgetManager(engine);
                var cfg = WidgetConfig.Create(WidgetConfig.Web);
                cfg.Text = url ?? "https://example.com/";
                var ww = new WidgetWindow(manager, cfg) { StayPut = true };
                ww.Show();
                var wweb = await WaitFor(() => Find(ww), 30);
                await WaitFor(() => wweb?.CoreWebView2?.DocumentTitle?.Length > 0 ? "x" : null, 30);
                await Task.Delay(800);
                var h = ww.Hwnd;
                Native.Win32.GetWindowRect(h, out var wr);
                Native.Win32.GetClientRect(h, out var cr);
                Line($"widget window: {wr.Left},{wr.Top} {wr.Width}x{wr.Height}, client {cr.Width}x{cr.Height}, layered: {(Native.Win32.GetExStyle(h) & 0x80000) != 0}");
                int Hit(int x, int y) => (int)SendMessage(h, 0x84, IntPtr.Zero, new IntPtr((y << 16) | (x & 0xFFFF))).ToInt64();
                int cx = wr.Left + wr.Width / 2, cy = wr.Top + wr.Height / 2;
                Line($"edge hits (11=right 15=bottom 17=corner 1=inside): right {Hit(wr.Right - 2, cy)}, bottom {Hit(cx, wr.Bottom - 2)}, corner {Hit(wr.Right - 2, wr.Bottom - 2)}, toolbar {Hit(cx, wr.Top + 18)}");
                // A click in the page should let the widget take keyboard focus (1 = activate, 3 = don't).
                var act = SendMessage(h, 0x21, h, new IntPtr((0x201 << 16) | 1)).ToInt64();
                Line("mouse-activate on page: " + act);
                cfg.Locked = true; await Task.Delay(300);
                Line("locked: right edge hit " + Hit(wr.Right - 2, cy));
                cfg.Locked = false; await Task.Delay(300);
                Line("frame on activate handled by WPF chrome: " + (System.Windows.Shell.WindowChrome.GetWindowChrome(ww) != null) + ", tint " + cfg.Background + " opacity " + cfg.Opacity + " glass " + cfg.Blur);
                using (var bmp = new System.Drawing.Bitmap(wr.Width, wr.Height))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        var dc = g.GetHdc();
                        PrintWindow(h, dc, 2);
                        g.ReleaseHdc(dc);
                    }
                    bmp.Save(Path.Combine(folder, "widget-window.png"));
                }
                Line("widget window snapshot saved; box " + cfg.BoxWidth + "x" + cfg.BoxHeight);
                var content = (FrameworkElement)ww.Content;
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(content);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var fs = File.Create(Path.Combine(folder, "widget-wpf.png"))) enc.Save(fs);
                ww.Close();
                Line("widget window closed OK");
            }
            catch (Exception ex) { Line("ERROR " + ex); }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);

        static WebView2 Find(DependencyObject d)
        {
            if (d is WebView2 w) return w;
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                if (Find(System.Windows.Media.VisualTreeHelper.GetChild(d, i)) is WebView2 f) return f;
            return null;
        }

        static async Task<T> WaitFor<T>(Func<T> get, int seconds) where T : class
        {
            var until = DateTime.Now.AddSeconds(seconds);
            while (DateTime.Now < until)
            {
                T v = null;
                try { v = get(); } catch { }
                if (v != null) return v;
                await Task.Delay(200);
            }
            return null;
        }
    }
}
#endif
