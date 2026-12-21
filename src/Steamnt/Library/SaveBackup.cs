using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Steamnt.Library
{
    /// <summary>Copias en zip de las carpetas de partidas que el usuario elija para cada juego.</summary>
    public sealed class SaveBackup
    {
        public const int Keep = 10;
        private const string Index = "steamnt-carpetas.txt";
        private readonly string _root;

        public SaveBackup(string root) { _root = root; }

        public string FolderOf(int appId) { return Path.Combine(_root, appId.ToString()); }

        public List<FileInfo> List(int appId)
        {
            var d = new DirectoryInfo(FolderOf(appId));
            return d.Exists ? d.GetFiles("*.zip").OrderByDescending(f => f.Name).ToList() : new List<FileInfo>();
        }

        /// <summary>Devuelve la ruta del zip, o null si no hay nada que copiar.</summary>
        public string Create(int appId, IList<string> folders, string note)
        {
            var valid = folders.Where(Directory.Exists).ToList();
            if (!valid.Any(f => Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories).Any())) return null;
            Directory.CreateDirectory(FolderOf(appId));
            string stem = Path.Combine(FolderOf(appId), DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") + (note.Length > 0 ? " " + note : ""));
            string zip = stem + ".zip";
            for (int n = 2; File.Exists(zip); n++) zip = stem + " " + n + ".zip";
            string tmp = zip + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create))
                using (var a = new ZipArchive(fs, ZipArchiveMode.Create, false, Encoding.UTF8))
                {
                    using (var w = new StreamWriter(a.CreateEntry(Index).Open(), new UTF8Encoding(false)))
                        foreach (string f in valid) w.WriteLine(f);
                    for (int i = 0; i < valid.Count; i++)
                    {
                        string baseDir = Path.GetFullPath(valid[i]).TrimEnd('\\') + "\\";
                        foreach (string f in Directory.GetFiles(baseDir, "*", SearchOption.AllDirectories))
                        {
                            var e = a.CreateEntry(i + "/" + f.Substring(baseDir.Length).Replace('\\', '/'), CompressionLevel.Fastest);
                            var time = File.GetLastWriteTime(f);
                            e.LastWriteTime = time.Year < 1980 ? DateTime.Now : time;
                            using (var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                            using (var dst = e.Open()) src.CopyTo(dst);
                        }
                    }
                }
                File.Move(tmp, zip);
            }
            catch { File.Delete(tmp); throw; }
            foreach (var old in List(appId).Skip(Keep)) old.Delete();
            return zip;
        }

        /// <summary>
        /// Devuelve los archivos a su carpeta original, tras copiar lo que hay ahora. Sobrescribe, pero no borra
        /// los archivos que no estén en la copia.
        /// </summary>
        public void Restore(int appId, string zip)
        {
            using (var a = ZipFile.Open(zip, ZipArchiveMode.Read, Encoding.UTF8))
            {
                var index = a.GetEntry(Index);
                if (index == null) throw new InvalidDataException("El archivo no es una copia de steamn't.");
                var folders = new List<string>();
                using (var r = new StreamReader(index.Open(), Encoding.UTF8))
                    for (string l; (l = r.ReadLine()) != null;) folders.Add(l);

                // Todo se valida antes de escribir nada.
                var plan = new List<KeyValuePair<ZipArchiveEntry, string>>();
                foreach (var e in a.Entries)
                {
                    if (e.FullName == Index || e.Name.Length == 0) continue;
                    var m = Regex.Match(e.FullName, @"^(\d+)/(.+)$");
                    int i = m.Success ? int.Parse(m.Groups[1].Value) : -1;
                    if (i < 0 || i >= folders.Count) throw new InvalidDataException("Entrada inesperada: " + e.FullName);
                    string root = Path.GetFullPath(folders[i]).TrimEnd('\\') + "\\";
                    string target = Path.GetFullPath(Path.Combine(root, m.Groups[2].Value));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ruta no permitida: " + e.FullName);
                    plan.Add(new KeyValuePair<ZipArchiveEntry, string>(e, target));
                }

                // El zip está abierto, así que la limpieza de copias antiguas no puede borrarlo.
                Create(appId, folders, "(antes de restaurar)");
                foreach (var p in plan)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(p.Value));
                    p.Key.ExtractToFile(p.Value, true);
                }
            }
        }

        /// <summary>Carpetas donde este juego probablemente guarda sus partidas.</summary>
        public static List<string> Suggest(string steamPath, long accountId, int appId, string name)
        {
            var list = new List<string>();
            if (appId > 0 && accountId > 0)
            {
                string remote = Path.Combine(steamPath, "userdata", accountId.ToString(), appId.ToString(), "remote");
                if (Directory.Exists(remote)) list.Add(remote);
            }
            string wanted = Normal(name);
            if (wanted.Length < 3) return list;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var roots = new[]
            {
                Tuple.Create(Path.Combine(docs, "My Games"), 1), Tuple.Create(docs, 1), Tuple.Create(Path.Combine(home, "Saved Games"), 2),
                Tuple.Create(home, 1), Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), 2),
                Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), 2),
                Tuple.Create(Path.Combine(home, @"AppData\LocalLow"), 2),
            };
            foreach (var r in roots) Search(r.Item1, r.Item2, wanted, list);
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void Search(string dir, int depth, string wanted, List<string> list)
        {
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            foreach (string d in subs)
            {
                if (Normal(Path.GetFileName(d)) == wanted) list.Add(d);
                else if (depth > 1) Search(d, depth - 1, wanted, list);
            }
        }

        private static string Normal(string s) { return Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]", ""); }
    }
}
