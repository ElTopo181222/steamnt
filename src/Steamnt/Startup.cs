using Microsoft.Win32;
using System.Windows.Forms;

namespace Steamnt
{
    /// <summary>Inicio con Windows mediante HKCU\...\Run (sin permisos de administrador).</summary>
    internal static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "steamnt";
        public const string Arg = "--startup";

        private static string Command
        {
            get { return "\"" + Application.ExecutablePath + "\" " + Arg; }
        }

        public static bool IsEnabled
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(ValueName) != null;
            }
        }

        public static void Set(bool enabled)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) k.SetValue(ValueName, Command);
                else if (k.GetValue(ValueName) != null) k.DeleteValue(ValueName);
            }
        }

        /// <summary>Si el exe cambió de sitio, actualiza la ruta guardada.</summary>
        public static void Refresh()
        {
            if (IsEnabled) Set(true);
        }
    }
}
