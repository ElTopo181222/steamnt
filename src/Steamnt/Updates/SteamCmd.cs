using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using Steamnt.Library;

namespace Steamnt.Updates
{
    /// <summary>Envoltorio de SteamCMD (herramienta oficial de Valve sin interfaz).</summary>
    public static class SteamCmd
    {
        private const string DownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

        public static string ResolvePath(Settings s)
        {
            if (!string.IsNullOrWhiteSpace(s.SteamCmdPath)) return s.SteamCmdPath;
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "steamcmd", "steamcmd.exe");
        }

        public static bool IsInstalled(string exe) { return File.Exists(exe); }

        /// <summary>Descarga y descomprime SteamCMD. Bloqueante: llamar fuera del hilo de UI.</summary>
        public static void Install(string exe)
        {
            string dir = Path.GetDirectoryName(exe);
            Directory.CreateDirectory(dir);
            string zip = Path.Combine(dir, "steamcmd.zip");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var wc = new WebClient()) wc.DownloadFile(DownloadUrl, zip);
            using (var archive = ZipFile.OpenRead(zip))
            {
                foreach (var entry in archive.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(dir, entry.FullName));
                    if (!target.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrEmpty(entry.Name)) { Directory.CreateDirectory(target); continue; }
                    entry.ExtractToFile(target, true);
                }
            }
            File.Delete(zip);
        }

        public static bool IsValidUser(string user)
        {
            return !string.IsNullOrEmpty(user) && Regex.IsMatch(user, "^[A-Za-z0-9_]{2,64}$");
        }

        /// <summary>
        /// Abre una consola con SteamCMD actualizando el juego en su carpeta actual.
        /// La contraseña y Steam Guard se escriben en esa consola: steamn't nunca los ve.
        /// </summary>
        public static Process StartUpdate(string exe, Game game, string user)
        {
            if (!IsValidUser(user)) throw new ArgumentException("Nombre de usuario no válido.");
            string inner = string.Format(
                "\"{0}\" +force_install_dir \"{1}\" +login {2} +app_update {3} +quit & echo. & pause",
                exe, game.InstallDir, user, game.AppId);
            var psi = new ProcessStartInfo("cmd.exe", "/c \"" + inner + "\"")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            return Process.Start(psi);
        }
    }
}
