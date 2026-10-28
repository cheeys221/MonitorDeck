using System;
using Microsoft.Win32;

namespace MonitorDeck.Core
{
    /// <summary>Adds/removes MonitorDeck from the current user's "run at sign-in" list.</summary>
    public static class StartupManager
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "MonitorDeck";

        public static readonly string[] Priorities = { "Normal", "Above normal", "High" };

        /// <summary>
        /// Sets how much CPU time Windows gives MonitorDeck compared with other apps. Applied as soon as MonitorDeck
        /// starts (including at sign-in), so the taskbar, hotkeys and snapping stay quick when the PC is busy.
        /// </summary>
        public static void ApplyPriority(string priority)
        {
            try
            {
                using var me = System.Diagnostics.Process.GetCurrentProcess();
                me.PriorityClass = priority switch
                {
                    "High" => System.Diagnostics.ProcessPriorityClass.High,
                    "Above normal" => System.Diagnostics.ProcessPriorityClass.AboveNormal,
                    _ => System.Diagnostics.ProcessPriorityClass.Normal,
                };
            }
            catch (Exception ex) { Log.Error(ex, "Setting priority"); }
        }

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
