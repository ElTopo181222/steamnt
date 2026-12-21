using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Steamnt.Library
{
    public sealed class ExternalGame
    {
        public int Id { get; set; }          // negativo: nunca choca con un AppId de Steam
        public string Name { get; set; }
        public string Source { get; set; }
        public string Key { get; set; }      // identifica el juego en su tienda, para no importarlo dos veces
        public string Target { get; set; }   // exe o enlace del lanzador
        public string Args { get; set; }
        public string InstallDir { get; set; }
        public string Exe { get; set; }
        public long LastPlayed { get; set; }
        public int Minutes { get; set; }
    }

    /// <summary>Juegos que no son de Steam (external.json).</summary>
    public sealed class ExternalGames
    {
        public sealed class Data
        {
            public int LastId { get; set; }
            public List<ExternalGame> Games { get; set; }
            public Data() { Games = new List<ExternalGame>(); }
        }

        private readonly string _path;
        private readonly Data _data;

        public ExternalGames(string path) { _path = path; _data = Json.Load<Data>(path); }

        public List<ExternalGame> Items { get { return _data.Games; } }

        public ExternalGame AddExe(string exe, string name)
        {
            return Add(new ExternalGame { Name = name, Source = "Otro", Key = exe.ToLowerInvariant(), Target = exe, Exe = exe, InstallDir = SafeDir(exe) });
        }

        /// <summary>Añade el juego; si ya estaba, devuelve null.</summary>
        public ExternalGame Add(ExternalGame g)
        {
            if (_data.Games.Any(x => x.Source == g.Source && x.Key == g.Key)) return null;
            g.Id = --_data.LastId; // los ids no se reutilizan: las preferencias van por id
            _data.Games.Add(g);
            Save();
            return g;
        }

        public void Remove(int id) { if (_data.Games.RemoveAll(g => g.Id == id) > 0) Save(); }

        public void Played(int id, DateTime start, DateTime end)
        {
            var g = _data.Games.Find(x => x.Id == id);
            if (g == null) return;
            g.LastPlayed = PlayHistory.ToUnix(end);
            g.Minutes += (int)Math.Round((end - start).TotalMinutes);
            Save();
        }

        private void Save() { Json.Save(_path, _data); }

        public static Game ToGame(ExternalGame e)
        {
            return new Game
            {
                AppId = e.Id, Name = e.Name, Source = e.Source, Owner = e.Source, Installed = true, StateFlags = 4,
                LaunchTarget = e.Target, LaunchArgs = e.Args ?? "", InstallDir = e.InstallDir, WatchExe = e.Exe,
                PlaytimeMinutes = e.Minutes, LastPlayed = e.LastPlayed > 0 ? (DateTime?)SteamLibrary.UnixToLocal(e.LastPlayed) : null,
            };
        }

        /// <summary>
        /// Carpeta que identifica los procesos del juego. Si el exe está en un sitio compartido (escritorio, descargas,
        /// raíz de un disco…) devuelve null y solo se vigila el propio exe.
        /// </summary>
        internal static string SafeDir(string exe)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(exe));
            if (dir == null || Path.GetPathRoot(dir) == dir) return null;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var shared = new List<string> { home, Path.Combine(home, "Downloads") };
            foreach (var f in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.CommonDesktopDirectory,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.CommonApplicationData })
                shared.Add(Environment.GetFolderPath(f));
            if (shared.Any(s => s.Length > 0 && string.Equals(s.TrimEnd('\\'), dir, StringComparison.OrdinalIgnoreCase))) return null;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return dir.StartsWith(win, StringComparison.OrdinalIgnoreCase) ? null : dir;
        }

        // ---------------- Importar ----------------

        public static string EpicManifests
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests"); }
        }

        internal static List<ExternalGame> FindEpic(string dir)
        {
            var list = new List<ExternalGame>();
            if (!Directory.Exists(dir)) return list;
            foreach (string f in Directory.GetFiles(dir, "*.item"))
            {
                try
                {
                    var j = Json.Parse(File.ReadAllText(f));
                    string app = Json.Str(j, "AppName"), main = Json.Str(j, "MainGameAppName"), loc = Json.Str(j, "InstallLocation");
                    if (app.Length == 0 || (main.Length > 0 && main != app) || !Directory.Exists(loc)) continue; // complementos o restos
                    if (Json.Str(j, "bIsApplication") == "False") continue;
                    string exe = Json.Str(j, "LaunchExecutable");
                    list.Add(new ExternalGame
                    {
                        Name = Json.Str(j, "DisplayName"), Source = "Epic", Key = app, InstallDir = Path.GetFullPath(loc),
                        Exe = exe.Length > 0 ? Path.GetFullPath(Path.Combine(loc, exe)) : null,
                        Target = "com.epicgames.launcher://apps/" + Uri.EscapeDataString(Json.Str(j, "CatalogNamespace") + ":" + Json.Str(j, "CatalogItemId") + ":" + app)
                            + "?action=launch&silent=true",
                    });
                }
                catch (Exception ex) { Log.Error("Leer " + f, ex); }
            }
            return list;
        }

        internal static List<ExternalGame> FindGog()
        {
            var list = new List<ExternalGame>();
            using (var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
            {
                if (root == null) return list;
                foreach (string id in root.GetSubKeyNames())
                    using (var k = root.OpenSubKey(id))
                    {
                        string exe = k.GetValue("exe") as string, name = k.GetValue("gameName") as string;
                        if (string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(name) || !File.Exists(exe)) continue;
                        list.Add(new ExternalGame { Name = name, Source = "GOG", Key = id, Target = exe, Exe = exe,
                            Args = k.GetValue("launchParam") as string, InstallDir = SafeDir(exe) });
                    }
            }
            return list;
        }

        /// <summary>Añade los juegos instalados de Epic y GOG que falten. Devuelve los nuevos.</summary>
        public List<ExternalGame> ImportStores()
        {
            return FindEpic(EpicManifests).Concat(FindGog()).Where(g => Add(g) != null).ToList();
        }
    }
}
