using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace Steamnt
{
    /// <summary>Lectura de JSON (archivos propios y Web API) y guardado sin dejar archivos a medias.</summary>
    internal static class Json
    {
        private static JavaScriptSerializer New() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public static Dictionary<string, object> Parse(string text) { return New().DeserializeObject(text) as Dictionary<string, object>; }

        public static T Load<T>(string path) where T : class, new()
        {
            if (!File.Exists(path)) return new T();
            try { return New().Deserialize<T>(File.ReadAllText(path, Encoding.UTF8)) ?? new T(); }
            catch (Exception ex)
            {
                // No se pisa un archivo ilegible: se aparta para poder recuperarlo.
                Log.Error("Leer " + Path.GetFileName(path), ex);
                try { File.Copy(path, path + ".bad", true); } catch (IOException ex2) { Log.Error("Apartar " + path, ex2); }
                return new T();
            }
        }

        public static void Save(string path, object value)
        {
            try
            {
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, New().Serialize(value), Encoding.UTF8);
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch (Exception ex) { Log.Error("Guardar " + Path.GetFileName(path), ex); }
        }

        public static Dictionary<string, object> Get(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var wc = new WebClient { Encoding = Encoding.UTF8 })
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "steamnt";
                return Parse(wc.DownloadString(url)) ?? new Dictionary<string, object>();
            }
        }

        public static Dictionary<string, object> Node(Dictionary<string, object> d, string key)
        {
            object v;
            return (d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null) ?? new Dictionary<string, object>();
        }

        public static IEnumerable<Dictionary<string, object>> List(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || !(v is IEnumerable) || v is string) yield break;
            foreach (var o in (IEnumerable)v)
            {
                var item = o as Dictionary<string, object>;
                if (item != null) yield return item;
            }
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : "";
        }

        public static long Long(Dictionary<string, object> d, string key)
        {
            long r;
            return long.TryParse(Str(d, key), out r) ? r : 0;
        }
    }
}
