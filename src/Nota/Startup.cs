using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace Nota
{
    internal static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "NotaMiniPlayer";
        internal const string Argument = "--startup";

        private static string Command
        {
            get { return "\"" + typeof(Startup).Assembly.Location + "\" " + Argument; }
        }

        internal static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && String.Equals(key.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }

        internal static bool SetEnabled(bool enabled)
        {
            try
            {
                if (enabled)
                {
                    if (Command.Length > 260) return false;
                    using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (key == null) return false;
                        key.SetValue(Name, Command, RegistryValueKind.String);
                    }
                }
                else
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                        if (key != null) key.DeleteValue(Name, false);
                }
                return IsEnabled() == enabled;
            }
            catch (SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }
    }
}
