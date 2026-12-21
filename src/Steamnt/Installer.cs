using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;
using Steamnt.Updates;

namespace Steamnt
{
    /// <summary>Instalación para el usuario actual, sin permisos de administrador.</summary>
    internal static class Installer
    {
        public const string UninstallArg = "--uninstall";
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\steamnt";
        private const string Exe = "steamnt.exe";

        // Solo se copia y se borra lo que es de steamn't: el exe puede estar en Descargas.
        private static readonly string[] DataFiles = { "steamnt.ini", "games.json", "library.json", "external.json", "session.json", "sessions.json", "profile.json" };
        private static readonly string[] DataDirs = { "covers", "partidas", "steamcmd" };
        private static readonly string[] Disposable = { "steamnt.log", "steamnt.log.old", "steamnt.exe.old", "steamnt.exe.new" };

        public static string DefaultDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\steamnt"); }
        }

        private static string CurrentDir { get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); } }

        public static bool IsInstalled { get { return CurrentDir.Equals(DefaultDir, StringComparison.OrdinalIgnoreCase); } }

        /// <summary>Copia el programa y los datos, y crea los accesos directos. Devuelve el exe instalado.</summary>
        public static string Install()
        {
            string exe = CopyTo(Application.ExecutablePath, CurrentDir, DefaultDir);
            foreach (string lnk in Shortcuts) Shortcut(lnk, exe);
            Register(exe);
            return exe;
        }

        /// <summary>Lo que ya hubiera en el destino se respeta.</summary>
        internal static string CopyTo(string exe, string from, string to)
        {
            Directory.CreateDirectory(to);
            string target = Path.Combine(to, Exe);
            File.Copy(exe, target, true);
            foreach (string f in DataFiles)
                if (File.Exists(Path.Combine(from, f)) && !File.Exists(Path.Combine(to, f))) File.Copy(Path.Combine(from, f), Path.Combine(to, f));
            foreach (string d in DataDirs)
                if (Directory.Exists(Path.Combine(from, d)) && !Directory.Exists(Path.Combine(to, d))) CopyDir(Path.Combine(from, d), Path.Combine(to, d));
            return target;
        }

        private static void CopyDir(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (string d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }

        /// <summary>Mantiene al día la versión que muestra Windows.</summary>
        public static void Refresh() { if (IsInstalled) Register(Application.ExecutablePath); }

        private static void Register(string exe)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                k.SetValue("DisplayName", "steamn't");
                k.SetValue("DisplayVersion", SelfUpdate.Current.ToString(3));
                k.SetValue("DisplayIcon", exe);
                k.SetValue("InstallLocation", Path.GetDirectoryName(exe));
                k.SetValue("UninstallString", "\"" + exe + "\" " + UninstallArg);
                k.SetValue("NoModify", 1);
                k.SetValue("NoRepair", 1);
            }
        }

        private static string[] Shortcuts
        {
            get
            {
                return new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "steamn't.lnk"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "steamn't.lnk"),
                };
            }
        }

        internal static void Shortcut(string lnk, string exe)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(type);
            object s = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Action<string, string> set = (name, value) => s.GetType().InvokeMember(name, BindingFlags.SetProperty, null, s, new object[] { value });
            set("TargetPath", exe);
            set("WorkingDirectory", Path.GetDirectoryName(exe));
            s.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, s, null);
        }

        public static void UninstallWithPrompt()
        {
            if (!IsInstalled)
            {
                MessageBox.Show("Esta copia de steamn't no está instalada: basta con borrar su carpeta.", "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var r = MessageBox.Show("Se va a desinstalar steamn't. Tus juegos no se tocan.\n\n¿Borrar también tus datos (ajustes, favoritos, estadísticas y copias de partidas)?",
                "Desinstalar steamn't", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (r == DialogResult.Cancel) return;
            try
            {
                Startup.Set(false);
                foreach (string lnk in Shortcuts) File.Delete(lnk);
                Remove(DefaultDir, r == DialogResult.Yes);
                Registry.CurrentUser.DeleteSubKeyTree(Key, false);
                MessageBox.Show("steamn't se ha desinstalado.", "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show("No se pudo desinstalar del todo: " + ex.Message, "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        internal static void Remove(string dir, bool data)
        {
            foreach (string f in Disposable) File.Delete(Path.Combine(dir, f));
            if (data)
            {
                foreach (string f in DataFiles) File.Delete(Path.Combine(dir, f));
                foreach (string d in DataDirs) if (Directory.Exists(Path.Combine(dir, d))) Directory.Delete(Path.Combine(dir, d), true);
            }
            // Un exe en uso no se puede borrar, pero sí mover: Windows limpia la carpeta temporal.
            string exe = Path.Combine(dir, Exe);
            if (File.Exists(exe)) File.Move(exe, Path.Combine(Path.GetTempPath(), "steamnt-" + Guid.NewGuid().ToString("N") + ".old"));
            if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
        }
    }
}
