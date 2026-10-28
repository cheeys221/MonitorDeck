using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MonitorDeck.Core
{
    /// <summary>
    /// How MonitorDeck shows temperatures (°C or °F) and times (12- or 24-hour) everywhere: widgets, the taskbar
    /// clock, flyouts and settings. "Automatic" follows Windows' region settings.
    /// </summary>
    public static class Units
    {
        public static readonly string[] TemperatureChoices = { "Automatic", "°C", "°F" };
        public static readonly string[] ClockChoices = { "Automatic", "12-hour", "24-hour" };

        static string _temp = "Automatic", _clock = "Automatic";

        /// <summary>Called whenever settings load or change.</summary>
        public static void Configure(GeneralExtras g)
        {
            _temp = g?.TemperatureUnit ?? "Automatic";
            _clock = g?.ClockFormat ?? "Automatic";
            // Scripts (status boards, your own actions) can read these to match.
            Environment.SetEnvironmentVariable("MONITORDECK_TEMP_UNIT", Fahrenheit ? "F" : "C");
            Environment.SetEnvironmentVariable("MONITORDECK_CLOCK", Hour24 ? "24" : "12");
        }

        public static bool Fahrenheit => _temp switch
        {
            "°F" => true,
            "°C" => false,
            _ => !RegionInfo.CurrentRegion.IsMetric,
        };

        public static bool Hour24 => _clock switch
        {
            "24-hour" => true,
            "12-hour" => false,
            _ => CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H'),
        };

        /// <summary>A Celsius reading in the chosen unit, like "47°C" or "117°F".</summary>
        public static string Temp(double celsius, string format = "0", bool unitLetter = true) =>
            (Fahrenheit ? celsius * 9 / 5 + 32 : celsius).ToString(format, CultureInfo.CurrentCulture) + (unitLetter ? (Fahrenheit ? "°F" : "°C") : "°");

        static string AmPm(DateTime t)
        {
            var s = t.ToString("tt", CultureInfo.CurrentCulture);
            return s.Length > 0 ? s : t.ToString("tt", CultureInfo.InvariantCulture); // some regions have no AM/PM words
        }

        /// <summary>A time in the chosen clock, like "8:05 PM" or "20:05".</summary>
        public static string Time(DateTime t, bool seconds = false) =>
            Hour24 ? t.ToString(seconds ? "HH:mm:ss" : "HH:mm", CultureInfo.CurrentCulture)
                   : t.ToString(seconds ? "h:mm:ss" : "h:mm", CultureInfo.CurrentCulture) + " " + AmPm(t);

        /// <summary>Just the hours and minutes part (no AM/PM), for big clock faces that show AM/PM separately.</summary>
        public static string ClockFace(DateTime t) => t.ToString(Hour24 ? "HH:mm" : "h:mm", CultureInfo.CurrentCulture);

        public static string AmPmOf(DateTime t) => Hour24 ? "" : AmPm(t);

        /// <summary>
        /// Rewrites a custom time format (like "HH:mm" in a widget) to follow the chosen clock, so a widget made
        /// with a 24-hour format shows 12-hour time when that's what you picked, and the other way round.
        /// </summary>
        public static string AdaptFormat(string format)
        {
            if (string.IsNullOrEmpty(format)) return format;
            bool has24 = format.Contains('H'), has12 = format.Contains('h');
            if (Hour24 && has12)
                return Regex.Replace(format.Replace("hh", "HH").Replace('h', 'H'), @"\s*t{1,2}", "");
            if (!Hour24 && has24)
            {
                var f = format.Replace("HH", "h").Replace('H', 'h');
                return f.Contains('t') ? f : f + " tt";
            }
            return format;
        }

        /// <summary>Formats a stored "HH:mm" time (night light, schedules) for showing in settings.</summary>
        public static string ShowStoredTime(string stored)
        {
            var t = ParseTime(stored);
            return t == null ? stored : Time(DateTime.Today.Add(t.Value));
        }

        /// <summary>Reads a time typed either way ("7:30 PM", "19:30", "7pm", "0730") and stores it as "HH:mm".</summary>
        public static string StoreTime(string typed)
        {
            var t = ParseTime(typed);
            return t == null ? typed : $"{(int)t.Value.TotalHours:00}:{t.Value.Minutes:00}";
        }

        public static TimeSpan? ParseTime(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            var m = Regex.Match(s, @"^(\d{1,2})(?::?(\d{2}))?\s*([ap])\.?\s*m?\.?$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                int h = int.Parse(m.Groups[1].Value), min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
                if (h < 1 || h > 12 || min > 59) return null;
                bool pm = char.ToLowerInvariant(m.Groups[3].Value[0]) == 'p';
                return new TimeSpan(h % 12 + (pm ? 12 : 0), min, 0);
            }
            m = Regex.Match(s, @"^(\d{1,2}):?(\d{2})$");
            if (m.Success)
            {
                int h = int.Parse(m.Groups[1].Value), min = int.Parse(m.Groups[2].Value);
                return h < 24 && min < 60 ? new TimeSpan(h, min, 0) : null;
            }
            if (DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out var dt)) return dt.TimeOfDay;
            return null;
        }
    }

    /// <summary>Shows a stored "HH:mm" setting in the chosen clock and stores whatever you type back as "HH:mm".</summary>
    public sealed class TimeTextConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Units.ShowStoredTime(value as string);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Units.StoreTime(value as string);
    }

    /// <summary>Shows a date and time (countdown target) in the chosen clock and reads either clock back.</summary>
    public sealed class DateTimeTextConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is DateTime d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + Units.Time(d) : value;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var s = (value as string ?? "").Trim();
            var m = Regex.Match(s, @"^(\d{4}-\d{1,2}-\d{1,2})\s*(.*)$");
            if (m.Success && DateTime.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return day.Add(Units.ParseTime(m.Groups[2].Value) ?? TimeSpan.Zero);
            return DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.None, out var any) ? any : System.Windows.DependencyProperty.UnsetValue;
        }
    }
}
