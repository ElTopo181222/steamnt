using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace Steamnt.Library
{
    /// <summary>Juego de la biblioteca (propio o de la familia), venga o no instalado.</summary>
    public sealed class LibraryEntry
    {
        public int AppId { get; set; }
        public string Name { get; set; }
        public long OwnerSteamId { get; set; }
        public bool Mine { get; set; }
        public int PlaytimeMinutes { get; set; }
        public long LastPlayedUnix { get; set; }
    }

    public sealed class SteamAccount
    {
        public const long SteamId64Base = 76561197960265728L;

        public long SteamId64;
        public string PersonaName;
        public long FamilyGroupId;
        public readonly Dictionary<long, string> Members = new Dictionary<long, string>();

        public long AccountId { get { return SteamId64 - SteamId64Base; } }

        public string NameOf(long steamId)
        {
            if (steamId == SteamId64) return "Tú";
            string n;
            return Members.TryGetValue(steamId, out n) ? n : (steamId > 0 ? steamId.ToString() : "");
        }

        /// <summary>Cuenta usada más recientemente y su grupo familiar, desde los ficheros locales.</summary>
        public static SteamAccount Read(string steamPath)
        {
            string login = Path.Combine(steamPath, @"config\loginusers.vdf");
            if (!File.Exists(login)) return null;
            var users = Vdf.ParseFile(login).GetNode("users");
            if (users == null) return null;

            SteamAccount acc = null;
            foreach (var kv in users.Items)
            {
                var u = kv.Value as VdfNode;
                long id;
                if (u == null || !long.TryParse(kv.Key, out id)) continue;
                if (acc == null || u.GetString("MostRecent") == "1")
                    acc = new SteamAccount { SteamId64 = id, PersonaName = u.GetString("PersonaName") };
            }
            if (acc == null) return null;

            string lc = Path.Combine(steamPath, "userdata", acc.AccountId.ToString(), @"config\localconfig.vdf");
            if (File.Exists(lc))
            {
                try
                {
                    var fam = FindNode(Vdf.ParseFile(lc), "FamilyGroup", 4);
                    if (fam != null)
                    {
                        acc.FamilyGroupId = fam.GetLong("groupid");
                        var members = fam.GetNode("members");
                        if (members != null)
                        {
                            foreach (var kv in members.Items)
                            {
                                var m = kv.Value as VdfNode;
                                if (m == null) continue;
                                long aid = m.GetLong("accountid");
                                if (aid > 0) acc.Members[aid + SteamId64Base] = m.GetString("name") ?? aid.ToString();
                            }
                        }
                    }
                }
                catch { }
            }
            return acc;
        }

        private static VdfNode FindNode(VdfNode node, string key, int depth)
        {
            var hit = node.GetNode(key);
            if (hit != null || depth == 0) return hit;
            foreach (var kv in node.Items)
            {
                var child = kv.Value as VdfNode;
                if (child == null) continue;
                hit = FindNode(child, key, depth - 1);
                if (hit != null) return hit;
            }
            return null;
        }
    }

    /// <summary>Biblioteca completa desde la Web API de Steam, con caché en disco.</summary>
    public static class WebLibrary
    {
        private const string Api = "https://api.steampowered.com/";

        public static string CachePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "library.json"); }
        }

        public static List<LibraryEntry> LoadCache()
        {
            try
            {
                if (!File.Exists(CachePath)) return new List<LibraryEntry>();
                return Json().Deserialize<List<LibraryEntry>>(File.ReadAllText(CachePath, Encoding.UTF8))
                       ?? new List<LibraryEntry>();
            }
            catch { return new List<LibraryEntry>(); }
        }

        public static void SaveCache(List<LibraryEntry> entries)
        {
            try { File.WriteAllText(CachePath, Json().Serialize(entries), Encoding.UTF8); }
            catch { }
        }

        /// <summary>Descarga la biblioteca. Bloqueante. warning describe datos parciales.</summary>
        public static List<LibraryEntry> Fetch(SteamAccount acc, string key, string token, out string warning)
        {
            warning = null;
            var notes = new List<string>();
            string auth = !string.IsNullOrWhiteSpace(token)
                ? "access_token=" + Uri.EscapeDataString(token.Trim())
                : "key=" + Uri.EscapeDataString((key ?? "").Trim());

            var result = new Dictionary<int, LibraryEntry>();

            // 1) Juegos propios.
            foreach (var e in OwnedGames(acc.SteamId64, auth))
            {
                e.Mine = true;
                e.OwnerSteamId = acc.SteamId64;
                result[e.AppId] = e;
            }

            // 2) Biblioteca familiar.
            if (acc.FamilyGroupId > 0)
            {
                bool exact = false;
                try
                {
                    var shared = SharedLibrary(acc, auth);
                    foreach (var e in shared)
                    {
                        if (!result.ContainsKey(e.AppId)) result[e.AppId] = e;
                    }
                    exact = shared.Count > 0;
                }
                catch (WebException) { /* sin permiso con clave: se usa la vía por miembros */ }

                if (!exact)
                {
                    int priv = 0;
                    foreach (var m in acc.Members.Keys.Where(id => id != acc.SteamId64))
                    {
                        List<LibraryEntry> games;
                        try { games = OwnedGames(m, auth); }
                        catch (WebException) { priv++; continue; }
                        if (games.Count == 0) { priv++; continue; }
                        foreach (var e in games)
                        {
                            if (result.ContainsKey(e.AppId)) continue;
                            e.OwnerSteamId = m;
                            e.PlaytimeMinutes = 0;
                            e.LastPlayedUnix = 0;
                            result[e.AppId] = e;
                        }
                    }
                    notes.Add("Familia aproximada (añade un token para la lista exacta)");
                    if (priv > 0) notes.Add(priv + " miembro(s) con perfil privado");
                }
            }

            if (notes.Count > 0) warning = string.Join(" · ", notes);
            return result.Values.ToList();
        }

        private static List<LibraryEntry> OwnedGames(long steamId, string auth)
        {
            string url = string.Format(
                "{0}IPlayerService/GetOwnedGames/v1/?steamid={1}&include_appinfo=1&include_played_free_games=1&skip_unvetted_apps=0&language=spanish&{2}",
                Api, steamId, auth);
            var resp = Get(url);
            var list = new List<LibraryEntry>();
            foreach (var g in Arr(resp, "games"))
            {
                list.Add(new LibraryEntry
                {
                    AppId = Int(g, "appid"),
                    Name = Str(g, "name"),
                    PlaytimeMinutes = Int(g, "playtime_forever"),
                    LastPlayedUnix = Long(g, "rtime_last_played"),
                });
            }
            return list;
        }

        private static List<LibraryEntry> SharedLibrary(SteamAccount acc, string auth)
        {
            string url = string.Format(
                "{0}IFamilyGroupsService/GetSharedLibraryApps/v1/?family_groupid={1}&include_own=false&include_excluded=false&include_free=false&include_non_games=false&language=spanish&steamid={2}&{3}",
                Api, acc.FamilyGroupId, acc.SteamId64, auth);
            var resp = Get(url);
            var list = new List<LibraryEntry>();
            foreach (var a in Arr(resp, "apps"))
            {
                long owner = 0;
                object owners;
                if (a.TryGetValue("owner_steamids", out owners) && owners is IList && ((IList)owners).Count > 0)
                    long.TryParse(Convert.ToString(((IList)owners)[0]), out owner);
                list.Add(new LibraryEntry
                {
                    AppId = Int(a, "appid"),
                    Name = Str(a, "name"),
                    OwnerSteamId = owner,
                    LastPlayedUnix = Long(a, "rt_last_played"),
                });
            }
            return list;
        }

        // ---------------- HTTP / JSON ----------------

        private static Dictionary<string, object> Get(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var wc = new WebClient())
            {
                wc.Encoding = Encoding.UTF8;
                wc.Headers[HttpRequestHeader.UserAgent] = "steamnt";
                var root = Json().DeserializeObject(wc.DownloadString(url)) as Dictionary<string, object>;
                object r;
                if (root != null && root.TryGetValue("response", out r) && r is Dictionary<string, object>)
                    return (Dictionary<string, object>)r;
                return new Dictionary<string, object>();
            }
        }

        private static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        }

        private static IEnumerable<Dictionary<string, object>> Arr(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || !(v is IEnumerable)) yield break;
            foreach (var o in (IEnumerable)v)
            {
                var item = o as Dictionary<string, object>;
                if (item != null) yield return item;
            }
        }

        private static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : null;
        }

        private static long Long(Dictionary<string, object> d, string k)
        {
            long r;
            return long.TryParse(Str(d, k), out r) ? r : 0;
        }

        private static int Int(Dictionary<string, object> d, string k) { return (int)Long(d, k); }
    }
}
