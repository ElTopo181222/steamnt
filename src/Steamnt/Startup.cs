using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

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

        /// <summary>Si el exe guardado ya no existe, o esta es la copia instalada, apunta a este.</summary>
        public static void Refresh()
        {
            string saved;
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) saved = k != null ? k.GetValue(ValueName) as string : null;
            if (NeedsRefresh(saved, Command, Installer.IsInstalled)) Set(true);
        }

        /// <summary>Una copia suelta no debe quitarle el inicio automático a la que lo tiene.</summary>
        internal static bool NeedsRefresh(string saved, string command, bool installed)
        {
            if (saved == null || saved == command) return false;
            string[] parts = saved.Split('"');
            return installed || !File.Exists(parts.Length > 1 ? parts[1] : saved);
        }
    }
}