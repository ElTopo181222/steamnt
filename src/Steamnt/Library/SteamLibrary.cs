using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Steamnt.Library
{
    public sealed class Game
    {
        public int AppId;
        public string Name;
        public string Source = "Steam";     // o la tienda / "Otro" si no es de Steam
        public string LaunchTarget, LaunchArgs = "", WatchExe; // solo juegos externos
        public string InstallDir;   // ruta completa de la carpeta del juego
        public string LibraryPath;  // raíz de la biblioteca (contiene steamapps)
        public long SizeOnDisk;
        public DateTime? LastPlayed;
        public int StateFlags;
        public long BuildId;
        public bool Installed;
        public long LastOwner;       // SteamID64 del propietario de la licencia
        public string Owner = "";    // nombre a mostrar
        public bool Mine = true;
        public int PlaytimeMinutes;

        public string Branch = "public";
        public long TargetBuildId;          // última versión que Steam ha dado por buena o está bajando
        public long RemoteBuildId;          // última versión publicada, si se ha consultado
        public Launcher.AppProgress Live;   // trabajo de Steam en curso, o null

        public bool Updating { get { return Live != null && !Live.Paused; } }

        // 0x400 (empezada) sin actividad en Steam es una actualización interrumpida.
        public bool UpdatePending
        {
            get { return Installed && !Updating && ((StateFlags & 0x402) != 0 || (BuildId > 0 && RemoteBuildId > Math.Max(BuildId, TargetBuildId))); }
        }

        /// <summary>Los juegos externos usan identificadores negativos.</summary>
        public bool IsSteam { get { return AppId > 0; } }

        public string Status
        {
            get
            {
                if (Live != null) return Live.Percent >= 0 ? Live.Phase + " " + Live.Percent + " %" : Live.Phase;
                if (!Installed) return "No instalado";
                if (UpdatePending) return "Actualización pendiente";
                if ((StateFlags & 4) != 0) return "Instalado";
                return "Incompleto";
            }
        }
    }

    public static class SteamLocator
    {
        public static string FindSteamPath()
        {
            string p = ReadReg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            if (IsSteamDir(p)) return Normalize(p);
            p = ReadReg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            if (IsSteamDir(p)) return Normalize(p);
            p = ReadReg(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
            if (IsSteamDir(p)) return Normalize(p);
            p = @"C:\Program Files (x86)\Steam";
            return IsSteamDir(p) ? p : null;
        }

        public static string SteamExe(string steamPath)
        {
            return Path.Combine(steamPath, "steam.exe");
        }

        private static bool IsSteamDir(string p)
        {
            return !string.IsNullOrEmpty(p) && File.Exists(Path.Combine(p, "steam.exe"));
        }

        private static string Normalize(string p)
        {
            return Path.GetFullPath(p.Replace('/', '\\')).TrimEnd('\\');
        }

        private static string ReadReg(RegistryKey hive, string key, string value)
        {
            try
            {
                using (var k = hive.OpenSubKey(key))
                {
                    return k == null ? null : k.GetValue(value) as string;
                }
            }
            catch { return null; }
        }
    }

    public static class SteamLibrary
    {
        // Herramientas que Steam instala como "apps" pero no son juegos.
        private static readonly HashSet<int> Excluded = new HashSet<int> { 228980 };

        public static List<string> GetLibraryFolders(string steamPath)
        {
            var result = new List<string> { steamPath };
            string vdf = Path.Combine(steamPath, @"steamapps\libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                try
                {
                    var root = Vdf.ParseFile(vdf);
                    var lf = root.GetNode("libraryfolders");
                    if (lf != null)
                    {
                        foreach (var kv in lf.Items)
                        {
                            var node = kv.Value as VdfNode;
                            string path = node != null ? node.GetString("path") : kv.Value as string;
                            int dummy;
                            if (node == null && !int.TryParse(kv.Key, out dummy)) continue; // formato antiguo
                            if (!string.IsNullOrEmpty(path)) result.Add(path.TrimEnd('\\'));
                        }
                    }
                }
                catch (Exception ex) { Log.Error("Leer libraryfolders.vdf", ex); } // seguimos con la principal
            }
            return result
                .Where(p => Directory.Exists(Path.Combine(p, "steamapps")))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static List<Game> Scan(string steamPath)
        {
            var games = new Dictionary<int, Game>();
            foreach (string lib in GetLibraryFolders(steamPath))
            {
                string apps = Path.Combine(lib, "steamapps");
                string[] manifests;
                try { manifests = Directory.GetFiles(apps, "appmanifest_*.acf"); }
                catch { continue; }

                foreach (string m in manifests)
                {
                    Game g = ReadManifest(m, lib);
                    if (g != null && !Excluded.Contains(g.AppId)) games[g.AppId] = g;
                }
            }
            return games.Values.ToList();
        }

        private static Game ReadManifest(string path, string lib)
        {
            try
            {
                var st = Vdf.ParseFile(path).GetNode("AppState");
                if (st == null) return null;
                int id;
                if (!int.TryParse(st.GetString("appid"), out id)) return null;
                long lp = st.GetLong("LastPlayed");
                return new Game
                {
                    AppId = id,
                    Name = st.GetString("name") ?? ("App " + id),
                    InstallDir = Path.Combine(lib, "steamapps", "common", st.GetString("installdir") ?? ""),
                    LibraryPath = lib,
                    SizeOnDisk = st.GetLong("SizeOnDisk"),
                    LastPlayed = lp > 0 ? (DateTime?)UnixToLocal(lp) : null,
                    StateFlags = (int)st.GetLong("StateFlags"),
                    BuildId = st.GetLong("buildid"),
                    TargetBuildId = st.GetLong("TargetBuildID"),
                    Installed = true,
                    LastOwner = st.GetLong("LastOwner"),
                    Branch = BranchOf(st),
                };
            }
            catch (Exception ex) { Log.Error("Leer " + path, ex); return null; }
        }

        private static string BranchOf(VdfNode st)
        {
            var cfg = st.GetNode("UserConfig");
            string beta = cfg != null ? cfg.GetString("BetaKey") : null;
            return string.IsNullOrEmpty(beta) ? "public" : beta;
        }

        /// <summary>Une los juegos instalados con la biblioteca completa (propia + familia).</summary>
        public static List<Game> Merge(List<Game> installed, List<LibraryEntry> library, SteamAccount acc)
        {
            var map = installed.ToDictionary(g => g.AppId);
            foreach (var e in library)
            {
                if (Excluded.Contains(e.AppId)) continue;
                Game g;
                if (!map.TryGetValue(e.AppId, out g))
                {
                    g = new Game { AppId = e.AppId, Name = e.Name ?? ("App " + e.AppId) };
                    map[e.AppId] = g;
                }
                g.Mine = e.Mine;
                if (e.OwnerSteamId > 0) g.LastOwner = e.OwnerSteamId;
                if (e.PlaytimeMinutes > 0) g.PlaytimeMinutes = e.PlaytimeMinutes;
                if (e.LastPlayedUnix > 0)
                {
                    var lp = UnixToLocal(e.LastPlayedUnix);
                    if (!g.LastPlayed.HasValue || lp > g.LastPlayed.Value) g.LastPlayed = lp;
                }
            }
            foreach (var g in map.Values)
            {
                if (acc == null) { g.Owner = ""; continue; }
                if (g.LastOwner == acc.SteamId64) g.Mine = true;
                else if (g.LastOwner > 0 && acc.Members.ContainsKey(g.LastOwner)) g.Mine = false;
                g.Owner = g.Mine ? "Tú" : acc.NameOf(g.LastOwner);
            }
            return map.Values.ToList();
        }

        internal static DateTime UnixToLocal(long secs)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(secs).ToLocalTime();
        }
    }

    public static class Covers
    {
        private static readonly string[] Preferred = { "library_header.jpg", "header.jpg", "library_capsule.jpg" };

        /// <summary>Busca la imagen de cabecera en la caché local de Steam (formato nuevo y antiguo).</summary>
        public static string FindHeader(string steamPath, int appId)
        {
            string cache = Path.Combine(steamPath, @"appcache\librarycache");
            string dir = Path.Combine(cache, appId.ToString());
            if (Directory.Exists(dir))
            {
                try
                {
                    var files = Directory.GetFiles(dir, "*.jpg", SearchOption.AllDirectories);
                    foreach (string name in Preferred)
                    {
                        string hit = files.FirstOrDefault(f =>
                            string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
                        if (hit != null) return hit;
                    }
                }
                catch { }
            }
            string old = Path.Combine(cache, appId + "_header.jpg");
            return File.Exists(old) ? old : null;
        }

        /// <summary>Portada vertical: de la caché de Steam o ya descargada; "" si no existe; null si no se ha intentado.</summary>
        public static string FindPortrait(string steamPath, int appId)
        {
            string dir = Path.Combine(steamPath, @"appcache\librarycache", appId.ToString());
            if (Directory.Exists(dir))
            {
                try
                {
                    var files = Directory.GetFiles(dir, "*.jpg", SearchOption.AllDirectories);
                    string hit = files.FirstOrDefault(f => Path.GetFileName(f).Equals("library_600x900.jpg", StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault(f => Path.GetFileName(f).Equals("library_capsule.jpg", StringComparison.OrdinalIgnoreCase));
                    if (hit != null) return hit;
                }
                catch (IOException) { }
            }
            return FindDownloaded(appId + "_p");
        }

        public static string DownloadPortrait(int appId, System.Net.WebClient wc)
        {
            return Download(appId, "library_600x900.jpg", appId + "_p", wc);
        }

        /// <summary>Imagen de fondo (hero difuminado) de la caché local, si existe.</summary>
        public static string FindHero(string steamPath, int appId)
        {
            string dir = Path.Combine(steamPath, @"appcache\librarycache", appId.ToString());
            if (!Directory.Exists(dir)) return null;
            try
            {
                var files = Directory.GetFiles(dir, "library_hero*.jpg", SearchOption.AllDirectories);
                return files.FirstOrDefault(f => Path.GetFileName(f).Equals("library_hero_blur.jpg", StringComparison.OrdinalIgnoreCase))
                       ?? files.FirstOrDefault();
            }
            catch { return null; }
        }

        private static string CacheDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "covers"); }
        }

        /// <summary>Portada descargada previamente; "" si se sabe que no existe; null si no se ha intentado.</summary>
        public static string FindDownloaded(int appId) { return FindDownloaded(appId.ToString()); }

        private static string FindDownloaded(string name)
        {
            string jpg = Path.Combine(CacheDir, name + ".jpg");
            if (File.Exists(jpg)) return jpg;
            return File.Exists(Path.Combine(CacheDir, name + ".none")) ? "" : null;
        }

        /// <summary>Descarga la cabecera desde el CDN público de Steam. Bloqueante.</summary>
        public static string Download(int appId, System.Net.WebClient wc) { return Download(appId, "header.jpg", appId.ToString(), wc); }

        private static string Download(int appId, string remote, string name, System.Net.WebClient wc)
        {
            Directory.CreateDirectory(CacheDir);
            string jpg = Path.Combine(CacheDir, name + ".jpg");
            try
            {
                byte[] data = wc.DownloadData(string.Format("https://cdn.akamai.steamstatic.com/steam/apps/{0}/{1}", appId, remote));
                File.WriteAllBytes(jpg, data);
                return jpg;
            }
            catch (System.Net.WebException ex)
            {
                var http = ex.Response as System.Net.HttpWebResponse;
                if (http != null && http.StatusCode == System.Net.HttpStatusCode.NotFound)
                    File.WriteAllText(Path.Combine(CacheDir, name + ".none"), "");
                return null;
            }
        }
    }
}
