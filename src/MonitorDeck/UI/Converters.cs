using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace MonitorDeck.UI
{
    /// <summary>Visible when the bound value matches one of the "|"-separated names in the parameter.</summary>
    public sealed class TypeVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var names = (parameter as string ?? "").Split('|');
            return names.Contains(value as string) ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
