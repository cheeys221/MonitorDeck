using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace MonitorDeck.Core
{
    /// <summary>Current weather and a short forecast for one place.</summary>
    public sealed class WeatherReport
    {
        public string Place = "";
        public double Temp, Feels, Humidity, Wind;
        public int Code;
        public bool IsDay = true;
        public bool Fahrenheit;
        public string WindUnit = "km/h";
        public readonly List<(DateTime Day, int Code, double Max, double Min)> Days = new List<(DateTime, int, double, double)>();
        public DateTime Fetched = DateTime.Now;
        public string Unit => Fahrenheit ? "°F" : "°C";
        public (string Text, string Glyph) Now => WeatherService.Describe(Code, IsDay);
    }

    /// <summary>
    /// Weather from the free Open-Meteo service (no account or key). Looks a city up by name, or uses Windows'
    /// location when no city is set (only if you allow apps to use it). Results are kept for 10 minutes.
    /// </summary>
    public static class WeatherService
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        static readonly Dictionary<string, WeatherReport> Cache = new Dictionary<string, WeatherReport>();

        /// <summary>Null when the city can't be found (or, with no city, the location isn't available).</summary>
        public static async Task<WeatherReport> GetAsync(string city, bool fahrenheit, bool force = false)
        {
            string key = (city ?? "").Trim().ToLowerInvariant() + "|" + fahrenheit;
            lock (Cache)
                if (!force && Cache.TryGetValue(key, out var cached) && (DateTime.Now - cached.Fetched).TotalMinutes < 10) return cached;

            double lat, lon;
            string place;
            if (!string.IsNullOrWhiteSpace(city))
            {
                using var geo = JsonDocument.Parse(await Http.GetStringAsync(
                    "https://geocoding-api.open-meteo.com/v1/search?count=1&name=" + Uri.EscapeDataString(city.Trim())));
                if (!geo.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
                var p = results[0];
                lat = p.GetProperty("latitude").GetDouble();
                lon = p.GetProperty("longitude").GetDouble();
                place = p.GetProperty("name").GetString() ?? city.Trim();
            }
            else
            {
                var here = await WindowsLocation();
                if (here == null) return null;
                (lat, lon) = here.Value;
                place = "Your area";
            }

            string url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0:0.##}&longitude={1:0.##}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min&forecast_days=5&timezone=auto{2}",
                lat, lon, fahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "");
            using var wx = JsonDocument.Parse(await Http.GetStringAsync(url));
            var cur = wx.RootElement.GetProperty("current");
            var r = new WeatherReport
            {
                Place = place,
                Fahrenheit = fahrenheit,
                WindUnit = fahrenheit ? "mph" : "km/h",
                Temp = cur.GetProperty("temperature_2m").GetDouble(),
                Feels = cur.GetProperty("apparent_temperature").GetDouble(),
                Humidity = cur.GetProperty("relative_humidity_2m").GetDouble(),
                Wind = cur.GetProperty("wind_speed_10m").GetDouble(),
                Code = cur.GetProperty("weather_code").GetInt32(),
                IsDay = !cur.TryGetProperty("is_day", out var d) || d.GetInt32() == 1,
            };
            var daily = wx.RootElement.GetProperty("daily");
            var dates = daily.GetProperty("time");
            for (int i = 0; i < dates.GetArrayLength(); i++)
                r.Days.Add((DateTime.Parse(dates[i].GetString(), CultureInfo.InvariantCulture),
                    daily.GetProperty("weather_code")[i].GetInt32(),
                    daily.GetProperty("temperature_2m_max")[i].GetDouble(),
                    daily.GetProperty("temperature_2m_min")[i].GetDouble()));
            lock (Cache) Cache[key] = r;
            return r;
        }

        /// <summary>Windows' idea of where this PC is (rounded to about a kilometre), if it's allowed to say.</summary>
        static async Task<(double, double)?> WindowsLocation()
        {
            try
            {
                var access = await Windows.Devices.Geolocation.Geolocator.RequestAccessAsync();
                if (access != Windows.Devices.Geolocation.GeolocationAccessStatus.Allowed) return null;
                var locator = new Windows.Devices.Geolocation.Geolocator { DesiredAccuracy = Windows.Devices.Geolocation.PositionAccuracy.Default };
                var pos = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));
                var c = pos.Coordinate.Point.Position;
                return (Math.Round(c.Latitude, 2), Math.Round(c.Longitude, 2));
            }
            catch { return null; }
        }

        /// <summary>WMO weather codes to words and a symbol.</summary>
        public static (string Text, string Glyph) Describe(int code, bool day) => code switch
        {
            0 => ("Clear", day ? "☀" : "☾"),
            1 or 2 => ("Partly cloudy", day ? "⛅" : "☁"),
            3 => ("Cloudy", "☁"),
            45 or 48 => ("Fog", "≈"),
            >= 51 and <= 57 => ("Drizzle", "☂"),
            >= 61 and <= 67 => ("Rain", "☔"),
            >= 71 and <= 77 => ("Snow", "❄"),
            >= 80 and <= 82 => ("Showers", "☔"),
            85 or 86 => ("Snow showers", "❄"),
            >= 95 => ("Thunderstorm", "⚡"),
            _ => ("—", "☁"),
        };
    }
}
