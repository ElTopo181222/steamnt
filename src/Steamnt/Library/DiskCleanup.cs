using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Steamnt.Library
{
    public sealed class Leftover
    {
        public string Path, Kind, Library;
        public int AppId;
        public long Size;
        public DateTime Modified;
    }

    /// <summary>Carpetas que Steam dejó atrás al desinstalar. Solo las busca: borrar lo decide el usuario.</summary>
    public static class DiskCleanup
    {
        // Carpetas de Steam que no pertenecen a ningún juego.
        private static readonly HashSet<string> Keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Steam Controller Configs", "Steamworks Shared" };

        public static List<Leftover> Find(string library)
        {
            var list = Scan(library);
            foreach (var l in list) l.Size = SizeOf(new DirectoryInfo(l.Path));
            return list.OrderByDescending(l => l.Size).ToList();
        }

        /// <summary>Vuelve a comprobar que la carpeta sigue sin pertenecer a ningún juego.</summary>
        public static bool IsStillLeftover(Leftover l) { return Scan(l.Library).Any(x => x.Path == l.Path); }

        private static List<Leftover> Scan(string library)
        {
            string apps = Path.Combine(library, "steamapps");
            var ids = new HashSet<int>();
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string m in Directory.GetFiles(apps, "appmanifest_*.acf"))
            {
                // Si un manifiesto no se entiende, su carpeta parecería un resto: mejor no proponer nada.
                var st = Vdf.ParseFile(m).GetNode("AppState");
                string dir = st != null ? st.GetString("installdir") : null;
                int id = st != null ? (int)st.GetLong("appid") : 0;
                if (id == 0 || string.IsNullOrEmpty(dir)) throw new InvalidDataException("No se entiende " + m + "; no se buscan restos en esta biblioteca.");
                ids.Add(id);
                dirs.Add(dir);
            }

            var list = new List<Leftover>();
            foreach (var d in Sub(Path.Combine(apps, "common")))
                if (!dirs.Contains(d.Name) && !Keep.Contains(d.Name)) Add(list, library, d, "Carpeta de juego", 0);
            foreach (var part in new[] { new[] { @"workshop\content", "Workshop" }, new[] { "shadercache", "Caché de sombreadores" }, new[] { "downloading", "Descarga a medias" } })
                foreach (var d in Sub(Path.Combine(apps, part[0])))
                {
                    int id;
                    if (int.TryParse(d.Name, out id) && id > 0 && !ids.Contains(id)) Add(list, library, d, part[1], id);
                }
            return list;
        }

        private static IEnumerable<DirectoryInfo> Sub(string dir)
        {
            var d = new DirectoryInfo(dir);
            return d.Exists ? d.GetDirectories().Where(x => (x.Attributes & FileAttributes.ReparsePoint) == 0) : Enumerable.Empty<DirectoryInfo>();
        }

        private static void Add(List<Leftover> list, string library, DirectoryInfo d, string kind, int id)
        {
            list.Add(new Leftover { Path = d.FullName, Library = library, Kind = kind, AppId = id, Modified = d.LastWriteTime });
        }

        public static long SizeOf(DirectoryInfo d)
        {
            long n = 0;
            try
            {
                foreach (var f in d.GetFiles()) n += f.Length;
                foreach (var s in d.GetDirectories()) if ((s.Attributes & FileAttributes.ReparsePoint) == 0) n += SizeOf(s);
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            return n;
        }
    }
}
