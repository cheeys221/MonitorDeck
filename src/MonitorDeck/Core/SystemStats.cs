using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace MonitorDeck.Core
{
    /// <summary>CPU, memory, network and battery readings, sampled once per tick and shared by every widget.</summary>
    public sealed class SystemStats
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FILETIME { public uint Low, High; public ulong Value => ((ulong)High << 32) | Low; }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        ulong _lastIdle, _lastTotal;
        long _lastRx, _lastTx;
        DateTime _lastNet;

        /// <summary>CPU use, 0–100.</summary>
        public double Cpu { get; private set; }
        /// <summary>Memory use, 0–100.</summary>
        public double Ram { get; private set; }
        public double RamUsedGb { get; private set; }
        public double RamTotalGb { get; private set; }
        /// <summary>Bytes per second.</summary>
        public double Down { get; private set; }
        public double Up { get; private set; }
        /// <summary>The last 60 CPU readings, oldest first.</summary>
        public List<double> CpuHistory { get; } = new List<double>();
        public List<double> RamHistory { get; } = new List<double>();
        public List<double> DownHistory { get; } = new List<double>();
        public List<double> UpHistory { get; } = new List<double>();

        public void Sample()
        {
            try
            {
                if (GetSystemTimes(out var idle, out var kernel, out var user))
                {
                    ulong total = kernel.Value + user.Value; // kernel time includes idle time
                    if (_lastTotal != 0 && total > _lastTotal)
                        Cpu = Math.Clamp(100.0 * (1 - (double)(idle.Value - _lastIdle) / (total - _lastTotal)), 0, 100);
                    _lastIdle = idle.Value;
                    _lastTotal = total;
                }
                var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref m))
                {
                    RamTotalGb = m.ullTotalPhys / 1073741824.0;
                    RamUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                    Ram = m.dwMemoryLoad;
                }
                SampleNetwork();
            }
            catch (Exception ex) { Log.Error(ex, "System stats"); }
            Push(CpuHistory, Cpu);
            Push(RamHistory, Ram);
            Push(DownHistory, Down);
            Push(UpHistory, Up);
        }

        void SampleNetwork()
        {
            long rx = 0, tx = 0;
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var s = n.GetIPStatistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
            var now = DateTime.UtcNow;
            if (_lastNet != default)
            {
                double secs = Math.Max(0.2, (now - _lastNet).TotalSeconds);
                Down = Math.Max(0, (rx - _lastRx) / secs);
                Up = Math.Max(0, (tx - _lastTx) / secs);
            }
            _lastRx = rx;
            _lastTx = tx;
            _lastNet = now;
        }

        static void Push(List<double> list, double v)
        {
            list.Add(v);
            if (list.Count > 60) list.RemoveAt(0);
        }

        public static (bool HasBattery, double Percent, bool Charging, TimeSpan? Left) Battery()
        {
            var p = System.Windows.Forms.SystemInformation.PowerStatus;
            bool none = (p.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) != 0
                        || p.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.Unknown;
            TimeSpan? left = p.BatteryLifeRemaining > 0 ? TimeSpan.FromSeconds(p.BatteryLifeRemaining) : null;
            return (!none, Math.Clamp(p.BatteryLifePercent, 0, 1) * 100, p.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online, left);
        }

        public static string Speed(double bytesPerSecond)
        {
            double bits = bytesPerSecond * 8;
            if (bits >= 1e9) return $"{bits / 1e9:0.0} Gbps";
            if (bits >= 1e6) return $"{bits / 1e6:0.0} Mbps";
            if (bits >= 1e3) return $"{bits / 1e3:0} Kbps";
            return $"{bits:0} bps";
        }

        public static string Uptime()
        {
            var t = TimeSpan.FromMilliseconds(Environment.TickCount64);
            return t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes}m" : $"{t.Hours}h {t.Minutes}m";
        }

        /// <summary>
        /// Fills in a custom widget's template. Tokens: {time} {time:FORMAT} {date} {date:FORMAT} {cpu} {ram}
        /// {ramused} {ramtotal} {battery} {down} {up} {uptime} {user} {computer} {disk:C} {days:YYYY-MM-DD}.
        /// </summary>
        public string Expand(string template)
        {
            if (string.IsNullOrEmpty(template)) return "";
            var sb = new System.Text.StringBuilder();
            int i = 0;
            while (i < template.Length)
            {
                int open = template.IndexOf('{', i);
                if (open < 0) { sb.Append(template, i, template.Length - i); break; }
                int close = template.IndexOf('}', open + 1);
                if (close < 0) { sb.Append(template, i, template.Length - i); break; }
                sb.Append(template, i, open - i);
                string token = template.Substring(open + 1, close - open - 1);
                sb.Append(Resolve(token) ?? "{" + token + "}");
                i = close + 1;
            }
            return sb.ToString();
        }

        string Resolve(string token)
        {
            int colon = token.IndexOf(':');
            string name = (colon < 0 ? token : token.Substring(0, colon)).Trim().ToLowerInvariant();
            string arg = colon < 0 ? null : token.Substring(colon + 1);
            var now = DateTime.Now;
            try
            {
                switch (name)
                {
                    case "time": return arg == null ? Units.Time(now) : now.ToString(Units.AdaptFormat(arg)); // follows the 12/24-hour setting
                    case "date": return now.ToString(arg ?? "D");
                    case "cpu": return $"{Cpu:0}%";
                    case "ram": return $"{Ram:0}%";
                    case "ramused": return $"{RamUsedGb:0.0} GB";
                    case "ramtotal": return $"{RamTotalGb:0.0} GB";
                    case "battery": var b = Battery(); return b.HasBattery ? $"{b.Percent:0}%" : "AC";
                    case "down": return Speed(Down);
                    case "up": return Speed(Up);
                    case "uptime": return Uptime();
                    case "user": return Environment.UserName;
                    case "computer": return Environment.MachineName;
                    case "disk":
                        var d = new System.IO.DriveInfo((arg ?? "C").Trim().TrimEnd(':', '\\') + ":\\");
                        return $"{d.AvailableFreeSpace / 1073741824.0:0} GB free";
                    case "script": return string.IsNullOrWhiteSpace(arg) ? null : Scripts.Output(arg);
                    case "days":
                        if (DateTime.TryParse(arg, out var target)) return ((int)Math.Ceiling((target.Date - now.Date).TotalDays)).ToString();
                        return null;
                }
            }
            catch { return "?"; }
            return null;
        }
    }
}
