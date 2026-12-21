using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Steamnt
{
    /// <summary>Configuración en steamnt.ini (clave=valor) junto al ejecutable.</summary>
    public sealed class Settings
    {
        public const string DefaultSteamArgs = "-silent -cef-disable-gpu -cef-disable-gpu-compositing";
        private const string Encrypted = "dpapi:";

        public string SteamArgs = DefaultSteamArgs;
        public bool CloseSteamOnGameExit = true;
        public bool CloseSteamOnUpdateFinished = true;
        public bool MinimizeOnPlay = true;
        public bool CloseToTray = true;
        public bool TrayHintShown = false;
        public bool Notifications = true;
        public bool GridView = false;
        public int SortColumn = 5;            // columna de la lista: última partida
        public bool SortDescending = true;
        public string Hotkey = "Ctrl+Alt+S";
        public bool Gamepad = true;
        public bool CheckSelfUpdate = true;
        public int CheckUpdatesHours = 6;
        public bool ScheduledUpdate = false;
        public string ScheduledTime = "04:00";
        public bool ScheduledShutdown = false;
        public string ScheduledLastRun = "";
        public string SteamCmdPath = "";
        public string SteamCmdUser = "";
        public string WebApiKey = "";
        public string WebAccessToken = "";
        public bool AccountPrompted = false;

        public static string FilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "steamnt.ini"); }
        }

        public static Settings Load()
        {
            var s = new Settings();
            if (!File.Exists(FilePath)) { s.Save(); return s; }
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq > 0) map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            string v;
            if (map.TryGetValue("SteamArgs", out v)) s.SteamArgs = v;
            if (map.TryGetValue("CloseSteamOnGameExit", out v)) s.CloseSteamOnGameExit = ParseBool(v, true);
            if (map.TryGetValue("CloseSteamOnUpdateFinished", out v)) s.CloseSteamOnUpdateFinished = ParseBool(v, true);
            if (map.TryGetValue("MinimizeOnPlay", out v)) s.MinimizeOnPlay = ParseBool(v, true);
            if (map.TryGetValue("CloseToTray", out v)) s.CloseToTray = ParseBool(v, true);
            if (map.TryGetValue("TrayHintShown", out v)) s.TrayHintShown = ParseBool(v, false);
            if (map.TryGetValue("Notifications", out v)) s.Notifications = ParseBool(v, true);
            if (map.TryGetValue("GridView", out v)) s.GridView = ParseBool(v, false);
            if (map.TryGetValue("SortDescending", out v)) s.SortDescending = ParseBool(v, true);
            if (map.TryGetValue("Hotkey", out v)) s.Hotkey = v;
            if (map.TryGetValue("Gamepad", out v)) s.Gamepad = ParseBool(v, true);
            if (map.TryGetValue("CheckSelfUpdate", out v)) s.CheckSelfUpdate = ParseBool(v, true);
            int n;
            if (map.TryGetValue("SortColumn", out v) && int.TryParse(v, out n) && n >= 0 && n <= 5) s.SortColumn = n;
            if (map.TryGetValue("CheckUpdatesHours", out v) && int.TryParse(v, out n) && n >= 0) s.CheckUpdatesHours = n;
            if (map.TryGetValue("ScheduledUpdate", out v)) s.ScheduledUpdate = ParseBool(v, false);
            TimeSpan time;
            if (map.TryGetValue("ScheduledTime", out v) && TryParseTime(v, out time)) s.ScheduledTime = v;
            if (map.TryGetValue("ScheduledShutdown", out v)) s.ScheduledShutdown = ParseBool(v, false);
            if (map.TryGetValue("ScheduledLastRun", out v)) s.ScheduledLastRun = v;
            if (map.TryGetValue("SteamCmdPath", out v)) s.SteamCmdPath = v;
            if (map.TryGetValue("SteamCmdUser", out v)) s.SteamCmdUser = v;
            bool plain = false;
            if (map.TryGetValue("WebApiKey", out v)) s.WebApiKey = Unprotect(v, ref plain);
            if (map.TryGetValue("WebAccessToken", out v)) s.WebAccessToken = Unprotect(v, ref plain);
            if (map.TryGetValue("AccountPrompted", out v)) s.AccountPrompted = ParseBool(v, false);
            if (plain) s.Save(); // cifra lo que hubiera en texto plano
            return s;
        }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Configuración de steamn't");
            sb.AppendLine("# Argumentos con los que se arranca Steam en segundo plano.");
            sb.AppendLine("SteamArgs=" + SteamArgs);
            sb.AppendLine("# Cerrar Steam al salir del juego (solo si lo abrió steamn't).");
            sb.AppendLine("CloseSteamOnGameExit=" + Str(CloseSteamOnGameExit));
            sb.AppendLine("# Cerrar Steam al terminar de instalar o actualizar (solo si lo abrió steamn't).");
            sb.AppendLine("CloseSteamOnUpdateFinished=" + Str(CloseSteamOnUpdateFinished));
            sb.AppendLine("MinimizeOnPlay=" + Str(MinimizeOnPlay));
            sb.AppendLine("# Al cerrar la ventana, seguir en la bandeja del sistema.");
            sb.AppendLine("CloseToTray=" + Str(CloseToTray));
            sb.AppendLine("TrayHintShown=" + Str(TrayHintShown));
            sb.AppendLine("Notifications=" + Str(Notifications));
            sb.AppendLine("GridView=" + Str(GridView));
            sb.AppendLine("SortColumn=" + SortColumn);
            sb.AppendLine("SortDescending=" + Str(SortDescending));
            sb.AppendLine("# Atajo global para abrir steamn't y buscar (vacío = ninguno).");
            sb.AppendLine("Hotkey=" + Hotkey);
            sb.AppendLine("Gamepad=" + Str(Gamepad));
            sb.AppendLine("CheckSelfUpdate=" + Str(CheckSelfUpdate));
            sb.AppendLine("# Cada cuántas horas buscar actualizaciones con Steam cerrado (0 = nunca). Necesita SteamCMD.");
            sb.AppendLine("CheckUpdatesHours=" + CheckUpdatesHours);
            sb.AppendLine("# Actualización diaria a una hora fija (HH:mm); steamn't debe estar abierto.");
            sb.AppendLine("ScheduledUpdate=" + Str(ScheduledUpdate));
            sb.AppendLine("ScheduledTime=" + ScheduledTime);
            sb.AppendLine("ScheduledShutdown=" + Str(ScheduledShutdown));
            sb.AppendLine("ScheduledLastRun=" + ScheduledLastRun);
            sb.AppendLine("# Vacío = steamcmd\\steamcmd.exe junto a steamnt.exe (se descarga si falta).");
            sb.AppendLine("SteamCmdPath=" + SteamCmdPath);
            sb.AppendLine("SteamCmdUser=" + SteamCmdUser);
            sb.AppendLine("# Biblioteca completa: clave de https://steamcommunity.com/dev/apikey");
            sb.AppendLine("# La clave y el token se cifran para este usuario de Windows; si pegas uno aquí, se cifra al abrir steamn't.");
            sb.AppendLine("WebApiKey=" + Protect(WebApiKey));
            sb.AppendLine("# Opcional, para la biblioteca familiar exacta (caduca): webapi_token de");
            sb.AppendLine("# https://store.steampowered.com/pointssummary/ajaxgetasyncconfig");
            sb.AppendLine("WebAccessToken=" + Protect(WebAccessToken));
            sb.AppendLine("AccountPrompted=" + Str(AccountPrompted));
            try { File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8); }
            catch (Exception ex) { Log.Error("Guardar steamnt.ini", ex); }
        }

        public static bool TryParseTime(string s, out TimeSpan time)
        {
            return TimeSpan.TryParseExact((s ?? "").Trim(), new[] { @"h\:mm", @"hh\:mm" }, null, out time) && time.TotalHours < 24;
        }

        private static string Protect(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return "";
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser);
            return Encrypted + Convert.ToBase64String(data);
        }

        private static string Unprotect(string v, ref bool plain)
        {
            if (v.Length == 0) return "";
            if (!v.StartsWith(Encrypted, StringComparison.Ordinal)) { plain = true; return v; }
            try
            {
                byte[] data = Convert.FromBase64String(v.Substring(Encrypted.Length));
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) // ini de otro equipo o usuario
            {
                Log.Error("Descifrar credencial", ex);
                return "";
            }
        }

        private static string Str(bool b) { return b.ToString().ToLowerInvariant(); }

        private static bool ParseBool(string v, bool def)
        {
            bool b;
            if (bool.TryParse(v, out b)) return b;
            if (v == "1") return true;
            if (v == "0") return false;
            return def;
        }
    }
}