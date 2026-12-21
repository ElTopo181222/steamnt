using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace Steamnt.Library
{
    public sealed class NewsItem
    {
        public string Title, Url, Text;
        public DateTime Date;
        public bool Patch;
    }

    public sealed class Achievement
    {
        public string Name, Description;
        public bool Done;
        public DateTime? Unlocked;
    }

    /// <summary>Novedades y logros desde la Web API de Steam.</summary>
    public static class SteamWeb
    {
        private const string Api = "https://api.steampowered.com/";

        /// <summary>Anuncios oficiales del juego, con las notas de parche marcadas. No necesita clave.</summary>
        public static List<NewsItem> News(int appId, int count)
        {
            return ParseNews(Json.Get(Api + "ISteamNews/GetNewsForApp/v2/?maxlength=0&feeds=steam_community_announcements&appid=" + appId + "&count=" + count));
        }

        internal static List<NewsItem> ParseNews(Dictionary<string, object> root)
        {
            var list = new List<NewsItem>();
            foreach (var n in Json.List(Json.Node(root, "appnews"), "newsitems"))
            {
                object tags;
                n.TryGetValue("tags", out tags);
                var t = tags as object[];
                list.Add(new NewsItem
                {
                    Title = WebUtility.HtmlDecode(Json.Str(n, "title")), Url = Json.Str(n, "url"), Text = PlainText(Json.Str(n, "contents")),
                    Date = SteamLibrary.UnixToLocal(Json.Long(n, "date")), Patch = t != null && t.Contains("patchnotes"),
                });
            }
            return list;
        }

        /// <summary>Convierte el BBCode (o HTML) de los anuncios en texto legible.</summary>
        internal static string PlainText(string s)
        {
            const RegexOptions o = RegexOptions.IgnoreCase | RegexOptions.Singleline;
            s = Regex.Replace(s, @"\[(img|previewyoutube|video)[^\]]*\][^\[]*\[/\1\]", "", o);
            s = Regex.Replace(s, @"\[(img|video|previewyoutube)[^\]]*\]|\{STEAM_CLAN[^}]*\}\S*", "", o);
            s = Regex.Replace(s, @"\[\*\]|<li[^>]*>", "\n•  ", o);
            s = Regex.Replace(s, @"\[/?h\d[^\]]*\]|</?h\d[^>]*>", "\n\n", o);
            s = Regex.Replace(s, @"\[/?(p|list|olist|table|tr|quote|code|hr)(=[^\]]*| [^\]]*)?\]|</?(p|div|ul|ol|br)\b[^>]*>", "\n", o);
            s = Regex.Replace(s, @"\[/?[a-z*][^\]]*\]|</?[a-z][^>]*>", "", o);
            s = WebUtility.HtmlDecode(s).Replace("\\[", "[").Replace("\r", "").Replace('\u00a0', ' ');
            s = Regex.Replace(s, @"[ \t]+\n|\n[ \t]+", "\n");
            s = Regex.Replace(s, @"•\s+", "•  ");
            s = Regex.Replace(s, @"\n+(?=•)", "\n");
            return Regex.Replace(s, @"\n{3,}", "\n\n").Trim();
        }

        /// <summary>Logros del usuario; lista vacía si el juego no tiene. Necesita clave o token.</summary>
        public static List<Achievement> Achievements(int appId, long steamId, string key, string token)
        {
            string auth = !string.IsNullOrWhiteSpace(key) ? "key=" + Uri.EscapeDataString(key.Trim()) : "access_token=" + Uri.EscapeDataString((token ?? "").Trim());
            try
            {
                return ParseAchievements(Json.Get(Api + "ISteamUserStats/GetPlayerAchievements/v1/?l=spanish&appid=" + appId + "&steamid=" + steamId + "&" + auth));
            }
            catch (WebException ex)
            {
                var http = ex.Response as HttpWebResponse;
                if (http != null && http.StatusCode == HttpStatusCode.BadRequest) return new List<Achievement>(); // el juego no tiene
                throw;
            }
        }

        internal static List<Achievement> ParseAchievements(Dictionary<string, object> root)
        {
            var list = new List<Achievement>();
            foreach (var a in Json.List(Json.Node(root, "playerstats"), "achievements"))
            {
                long when = Json.Long(a, "unlocktime");
                string name = Json.Str(a, "name");
                list.Add(new Achievement
                {
                    Name = name.Length > 0 ? name : Json.Str(a, "apiname"), Description = Json.Str(a, "description"),
                    Done = Json.Long(a, "achieved") == 1, Unlocked = when > 0 ? (DateTime?)SteamLibrary.UnixToLocal(when) : null,
                });
            }
            return list;
        }
    }
}
