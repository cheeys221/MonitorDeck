using System;
using Microsoft.Win32;

namespace MonitorDeck.Core
{
    /// <summary>Adds/removes MonitorDeck from the current user's "run at sign-in" list.</summary>
    public static class StartupManager
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "MonitorDeck";

        public static void Set(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
                if (enabled)
                    key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --minimized");
                else if (key.GetValue(ValueName) != null)
                    key.DeleteValue(ValueName, false);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Startup registration");
            }
        }
    }
}
