using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace MonitorDeck.Core
{
    public static class AppPaths
    {
        public static string DataDir
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorDeck");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string SettingsFile => Path.Combine(DataDir, "settings.json");
        public static string LogFile => Path.Combine(DataDir, "log.txt");
    }

    public static class Log
    {
        static readonly object Gate = new object();

        public static void TrimIfLarge()
        {
            try
            {
                var f = new FileInfo(AppPaths.LogFile);
                if (f.Exists && f.Length > 1_000_000) f.Delete();
            }
            catch { }
        }

        public static void Info(string message) => Write("INFO", message);
        public static void Error(Exception ex, string context = null) => Write("ERROR", (context != null ? context + ": " : "") + ex);

        static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                    File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
            catch { }
        }
    }

    /// <summary>Minimal INotifyPropertyChanged base for settings objects the UI edits.</summary>
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
