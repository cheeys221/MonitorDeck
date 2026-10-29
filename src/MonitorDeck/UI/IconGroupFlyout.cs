using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MonitorDeck.UI
{
    /// <summary>
    /// The bar that pops out of a taskbar icon group: the group's apps in a row (a column on a side taskbar).
    /// Click one to open it (or switch to it if it's already open); arrow keys and Enter work too.
    /// </summary>
    public sealed class IconGroupFlyout : GlassPanel
    {
        readonly List<Border> _tiles = new List<Border>();
        readonly List<string> _apps;
        readonly Action<string> _open;
        int _focus = -1;

        public IconGroupFlyout(string name, List<string> apps, Func<string, ImageSource> icon, Func<string, string> appName, Action<string> open, bool vertical)
        {
            Title = "MonitorDeck icon group";
            _apps = apps;
            _open = open;
            var root = new StackPanel { Margin = new Thickness(10, 8, 10, 10) };
            root.Children.Add(new TextBlock
            {
                Text = name, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = AppTheme.Dim,
                Margin = new Thickness(6, 0, 6, 6), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460,
            });
            // Up to 7 across before wrapping onto another row (or 8 down on a side taskbar).
            var wrap = new WrapPanel { Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal };
            if (vertical) wrap.MaxHeight = 8 * 76; else wrap.MaxWidth = 7 * 80;
            for (int i = 0; i < apps.Count; i++)
            {
                var app = apps[i];
                int index = i;
                var stack = new StackPanel();
                stack.Children.Add(new Image { Source = icon(app), Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 4) });
                stack.Children.Add(new TextBlock
                {
                    Text = appName(app), FontSize = 11.5, Foreground = AppTheme.Text, TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 70, HorizontalAlignment = HorizontalAlignment.Center,
                });
                var tile = new Border
                {
                    Width = 76, Padding = new Thickness(3, 6, 3, 6), Margin = new Thickness(2), CornerRadius = new CornerRadius(8),
                    Background = Brushes.Transparent, Child = stack, ToolTip = appName(app), Cursor = Cursors.Hand,
                };
                var scale = new ScaleTransform(1, 1);
                tile.RenderTransformOrigin = new Point(0.5, 0.5);
                tile.RenderTransform = scale;
                tile.MouseEnter += (s, e) => Highlight(index);
                tile.MouseLeave += (s, e) => { if (_focus == index) Highlight(-1); };
                tile.PreviewMouseLeftButtonDown += (s, e) => { scale.ScaleX = scale.ScaleY = 0.92; e.Handled = true; };
                tile.PreviewMouseLeftButtonUp += (s, e) => { scale.ScaleX = scale.ScaleY = 1; Open(index); e.Handled = true; };
                _tiles.Add(tile);
                wrap.Children.Add(tile);
            }
            root.Children.Add(wrap);
            Content = root;

            PreviewKeyDown += (s, e) =>
            {
                int step = e.Key switch { Key.Right or Key.Down => 1, Key.Left or Key.Up => -1, _ => 0 };
                if (step != 0 && _tiles.Count > 0) { Highlight(((_focus < 0 ? (step > 0 ? -1 : 0) : _focus) + step + _tiles.Count) % _tiles.Count); e.Handled = true; }
                else if (e.Key == Key.Enter && _focus >= 0) { Open(_focus); e.Handled = true; }
            };
        }

        void Highlight(int index)
        {
            _focus = index;
            for (int i = 0; i < _tiles.Count; i++) _tiles[i].Background = i == index ? AppTheme.Hover : Brushes.Transparent;
        }

        void Open(int index)
        {
            if (index < 0 || index >= _apps.Count) return;
            var app = _apps[index];
            CloseAnimated();
            try { _open(app); } catch { }
        }
    }
}
