using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;

namespace Steamnt.Updates
{
    public sealed class Release
    {
        public Version Version;
        public string Notes, Url, Sha256;
    }

    /// <summary>Actualiza el propio steamn't desde las versiones publicadas en GitHub.</summary>
    public static class SelfUpdate
    {
        public const string Arg = "--updated";
        private const string Latest = "https://api.github.com/repos/ElTopo181222/steamnt/releases/latest";
        private const string Asset = "steamnt.exe";

        public static Version Current { get { return Assembly.GetExecutingAssembly().GetName().Version; } }

        /// <summary>Última versión publicada, o null si no hay ninguna accesible (el repositorio puede ser privado).</summary>
        public static Release Check()
        {
            try { return Parse(Json.Get(Latest)); }
            catch (WebException ex)
            {
                var http = ex.Response as HttpWebResponse;
                if (http != null && http.StatusCode == HttpStatusCode.NotFound) return null;
                throw;
            }
        }

        internal static Release Parse(Dictionary<string, object> j)
        {
            Version v;
            if (!Version.TryParse(Json.Str(j, "tag_name").TrimStart('v'), out v)) return null;
            foreach (var a in Json.List(j, "assets"))
            {
                string digest = Json.Str(a, "digest"), url = Json.Str(a, "browser_download_url");
                if (Json.Str(a, "name") != Asset || !digest.StartsWith("sha256:", StringComparison.Ordinal)) continue;
                if (!url.StartsWith("https://github.com/", StringComparison.Ordinal)) continue;
                return new Release { Version = v, Notes = Json.Str(j, "body"), Url = url, Sha256 = digest.Substring(7) };
            }
            return null;
        }

        public static bool IsNewer(Release r) { return r != null && Pad(r.Version) > Pad(Current); }

        private static Version Pad(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)); }

        /// <summary>Descarga, comprueba y sustituye el ejecutable. Después hay que llamar a Restart y salir.</summary>
        public static void Install(Release r, string exe)
        {
            string fresh = exe + ".new";
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "steamnt";
                wc.DownloadFile(r.Url, fresh);
            }
            Swap(fresh, exe, r.Sha256);
        }

        internal static void Swap(string fresh, string exe, string sha256)
        {
            string hash;
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(fresh)) hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
            if (!hash.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(fresh);
                throw new InvalidDataException("La descarga no coincide con la versión publicada; no se instala.");
            }
            string old = exe + ".old";
            File.Delete(old);
            File.Move(exe, old); // Windows permite renombrar un exe en uso
            try { File.Move(fresh, exe); }
            catch { File.Move(old, exe); throw; }
        }

        public static void Restart(string exe) { Process.Start(new ProcessStartInfo(exe, Arg) { UseShellExecute = false }).Dispose(); }

        public static void CleanUp(string exe)
        {
            try { File.Delete(exe + ".old"); File.Delete(exe + ".new"); }
            catch (UnauthorizedAccessException) { } // la versión anterior aún se está cerrando: se borra la próxima vez
            catch (IOException) { }
        }
    }
}
