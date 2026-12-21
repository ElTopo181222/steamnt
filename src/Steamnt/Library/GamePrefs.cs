using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Steamnt.Library
{
    /// <summary>Lo que el usuario guarda de cada juego.</summary>
    public sealed class GamePref
    {
        public bool Favorite { get; set; }
        public bool Hidden { get; set; }
        public string LaunchOptions { get; set; }
        public List<string> Categories { get; set; }
        public List<string> SaveFolders { get; set; }   // partidas que se copian antes de actualizar
        public Launcher.GameProfile Profile { get; set; }

        public GamePref() { LaunchOptions = ""; Categories = new List<string>(); SaveFolders = new List<string>(); }

        internal bool IsEmpty
        {
            get { return !Favorite && !Hidden && string.IsNullOrEmpty(LaunchOptions) && Categories.Count == 0
                && SaveFolders.Count == 0 && (Profile == null || Profile.IsEmpty); }
        }
    }

    /// <summary>Favoritos, ocultos, categorías y opciones de lanzamiento (games.json).</summary>
    public sealed class GamePrefs
    {
        private static readonly GamePref None = new GamePref();
        private readonly string _path;
        private readonly Dictionary<int, GamePref> _map = new Dictionary<int, GamePref>();

        public GamePrefs(string path)
        {
            _path = path;
            if (!File.Exists(path)) return;
            try
            {
                var raw = new JavaScriptSerializer().Deserialize<Dictionary<string, GamePref>>(File.ReadAllText(path, Encoding.UTF8));
                foreach (var kv in raw)
                {
                    int id;
                    if (!int.TryParse(kv.Key, out id) || kv.Value == null) continue;
                    if (kv.Value.Categories == null) kv.Value.Categories = new List<string>();
                    if (kv.Value.SaveFolders == null) kv.Value.SaveFolders = new List<string>();
                    if (kv.Value.LaunchOptions == null) kv.Value.LaunchOptions = "";
                    _map[id] = kv.Value;
                }
            }
            catch (Exception ex)
            {
                // No se pisa un archivo ilegible: se aparta para poder recuperarlo.
                Log.Error("Leer games.json", ex);
                try { File.Copy(path, path + ".bad", true); } catch (Exception ex2) { Log.Error("Copiar games.json", ex2); }
            }
        }

        /// <summary>Solo lectura: para cambiar algo, usar Edit.</summary>
        public GamePref Get(int appId)
        {
            GamePref p;
            lock (_map) return _map.TryGetValue(appId, out p) ? p : None; // la cola de actualizaciones lee desde otro hilo
        }

        public void Edit(int appId, Action<GamePref> change)
        {
            lock (_map)
            {
                GamePref p;
                if (!_map.TryGetValue(appId, out p)) p = _map[appId] = new GamePref();
                change(p);
                if (p.IsEmpty) _map.Remove(appId);
                Save();
            }
        }

        public void Remove(int appId) { lock (_map) if (_map.Remove(appId)) Save(); }

        public List<string> AllCategories()
        {
            return _map.Values.SelectMany(p => p.Categories).Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private void Save()
        {
            try
            {
                var raw = _map.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(raw), Encoding.UTF8);
                if (File.Exists(_path)) File.Replace(tmp, _path, null); else File.Move(tmp, _path);
            }
            catch (Exception ex) { Log.Error("Guardar games.json", ex); }
        }
    }
}