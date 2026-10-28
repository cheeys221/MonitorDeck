using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using MonitorDeck.Native;

namespace MonitorDeck.UI
{
    /// <summary>
    /// Builds right-click menus in MonitorDeck's style (see Themes/Menus.xaml).
    /// Glyphs are Segoe Fluent Icons / MDL2 code points.
    /// </summary>
    public static class Menus
    {
        public const string Settings = "", Home = "", Monitor = "", Info = "",
            Maximize = "", Restore = "", Minimize = "", Pin = "", Pinned = "",
            Unpin = "", NewWindow = "", Close = "", Layouts = "", Save = "",
            Undo = "", Picture = "", Brightness = "", Lock = "", Power = "",
            Diagnostic = "", Hide = "", Display = "";

        public static ContextMenu New(FrameworkElement header = null) => new ContextMenu { Tag = header };

        static bool _glassHooked;

        /// <summary>
        /// Gives every right-click menu and submenu in the app a see-through acrylic blur with
        /// Windows 11 rounded corners. Call once at startup.
        /// </summary>
        public static void EnableGlass()
        {
            if (_glassHooked) return;
            _glassHooked = true;
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, e) => MakeGlass(s as Visual)));
            EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((s, e) =>
            {
                if (s is MenuItem mi && mi.Template?.FindName("PART_Popup", mi) is Popup p && p.Child is Visual child)
                    child.Dispatcher.BeginInvoke(new Action(() => MakeGlass(child)), System.Windows.Threading.DispatcherPriority.Loaded);
            }));
        }

        /// <summary>Acrylic blur + rounded corners on the popup window that hosts <paramref name="v"/>.</summary>
        public static void MakeGlass(Visual v)
        {
            if (v == null || PresentationSource.FromVisual(v) is not HwndSource src) return;
            bool glass = Theme.TransparencyEnabled;
            // Without Windows' transparency effects there's no blur, so use a solid panel instead.
            Application.Current.Resources["MenuPanelBrush"] = glass ? GlassSheen : AppTheme.IsLight ? SolidLight : SolidPanel;
            var tint = AppTheme.GlassTint;
            if (glass) Theme.SetBackdrop(src.Handle, Theme.Backdrop.Acrylic, tint.A, tint.R, tint.G, tint.B);
            Theme.SetCorners(src.Handle, 2);
        }

        static readonly Brush GlassSheen = MakeFrozen(new LinearGradientBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF), 90));
        static readonly Brush SolidPanel = MakeFrozen(new LinearGradientBrush(Color.FromRgb(0x2A, 0x2E, 0x3A), Color.FromRgb(0x1C, 0x1F, 0x28), 90));
        static readonly Brush SolidLight = MakeFrozen(new LinearGradientBrush(Color.FromRgb(0xFA, 0xFB, 0xFD), Color.FromRgb(0xEE, 0xF0, 0xF4), 90));
        static Brush MakeFrozen(Brush b) { b.Freeze(); return b; }

        public static MenuItem Item(string text, string glyph, Action click, string hint = null)
        {
            var mi = new MenuItem { Header = text, Tag = glyph, InputGestureText = hint ?? "" };
            if (click != null) mi.Click += (s, e) => click();
            return mi;
        }

        /// <summary>A destructive item (close, exit), drawn in red.</summary>
        public static MenuItem Danger(string text, string glyph, Action click)
        {
            var mi = Item(text, glyph, click);
            var red = (Brush)Application.Current.FindResource("MenuDangerBrush");
            mi.Foreground = red;
            mi.Resources["MenuHoverBrush"] = Application.Current.FindResource("MenuDangerHoverBrush");
            mi.Resources["MenuHoverEdgeBrush"] = red;
            return mi;
        }

        /// <summary>An on/off item with a little switch on the right.</summary>
        public static MenuItem Toggle(string text, string glyph, bool on, Action click)
        {
            var mi = Item(text, glyph, click);
            mi.IsCheckable = true;
            mi.IsChecked = on;
            return mi;
        }

        /// <summary>An item showing a picture (for example a window's icon) instead of a glyph.</summary>
        public static MenuItem WithImage(string text, ImageSource image, Action click)
        {
            var mi = Item(text, null, click);
            if (image != null) mi.Icon = new Image { Source = image, Width = 16, Height = 16 };
            return mi;
        }

        public static MenuItem Submenu(string text, string glyph) => new MenuItem { Header = text, Tag = glyph };

        public static Separator Line() => new Separator();

        /// <summary>The banner at the top of a menu: icon, title and a dim subtitle.</summary>
        public static FrameworkElement Header(ImageSource icon, string title, string subtitle)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());

            var iconTile = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 0, 11, 0),
                Child = icon == null ? null : new Image { Source = icon, Width = 22, Height = 22 },
            };
            grid.Children.Add(iconTile);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 260,
            });
            if (!string.IsNullOrWhiteSpace(subtitle))
                text.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA2, 0xB4)),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 260,
                    Margin = new Thickness(0, 1, 0, 0),
                });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var bg = new LinearGradientBrush(Color.FromArgb(0x40, 0x4C, 0x9E, 0xFF), Color.FromArgb(0x08, 0x9B, 0x6B, 0xFF), 0);
            return new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = bg,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 12, 8),
                IsHitTestVisible = false,
                Child = grid,
            };
        }

        /// <summary>Opens a menu at the mouse pointer and takes focus so clicking elsewhere closes it.</summary>
        public static void ShowAtCursor(ContextMenu menu)
        {
            menu.Placement = PlacementMode.MousePoint;
            menu.Opened += (s, e) =>
            {
                if (PresentationSource.FromVisual(menu) is HwndSource src) Win32.SetForegroundWindow(src.Handle);
            };
            menu.IsOpen = true;
        }
    }
}
