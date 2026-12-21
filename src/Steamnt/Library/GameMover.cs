using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Steamnt.Launcher;

namespace Steamnt.Library
{
    /// <summary>
    /// Mueve un juego a otra biblioteca de Steam. Copia y comprueba todo antes de tocar el original:
    /// si algo falla a mitad, el juego sigue donde estaba.
    /// </summary>
    public static class GameMover
    {
        private const long Margin = 1L << 30;

        public static void Move(Game g, string destLib, Action<long, long> progress)
        {
            string srcApps = Path.Combine(g.LibraryPath, "steamapps");
            string dstApps = Path.Combine(destLib, "steamapps");
            string folder = Path.GetFileName(g.InstallDir.TrimEnd('\\'));
            string srcDir = Path.Combine(srcApps, "common", folder);
            string dstDir = Path.Combine(dstApps, "common", folder);
            string manifest = "appmanifest_" + g.AppId + ".acf";
            string workshopManifest = @"workshop\appworkshop_" + g.AppId + ".acf";
            string workshopDir = @"workshop\content\" + g.AppId;

            // Sin nombre de carpeta, srcDir sería "common" entera.
            if (string.IsNullOrEmpty(folder) || !Same(srcDir, g.InstallDir))
                throw new InvalidOperationException("La carpeta del juego no está donde se esperaba: " + g.InstallDir);
            if (Same(srcApps, dstApps)) throw new InvalidOperationException("El juego ya está en esa biblioteca.");
            if (g.UpdatePending || (g.StateFlags & 4) == 0) throw new InvalidOperationException("Actualiza el juego antes de moverlo.");
            CheckClosed(g);
            if (!Directory.Exists(srcDir)) throw new DirectoryNotFoundException("No existe " + srcDir);
            if (!Directory.Exists(dstApps)) throw new DirectoryNotFoundException("No existe " + dstApps);
            if (Directory.Exists(dstDir) || File.Exists(Path.Combine(dstApps, manifest)) || Directory.Exists(Path.Combine(dstApps, workshopDir))
                || File.Exists(Path.Combine(dstApps, workshopManifest)))
                throw new IOException("En el destino ya hay archivos de este juego.");
            foreach (string other in Directory.GetFiles(srcApps, "appmanifest_*.acf"))
            {
                if (Path.GetFileName(other).Equals(manifest, StringComparison.OrdinalIgnoreCase)) continue;
                var st = Vdf.ParseFile(other).GetNode("AppState");
                if (st != null && folder.Equals(st.GetString("installdir"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Comparte carpeta con " + st.GetString("name") + ": muévelo desde Steam.");
            }

            var dirs = new List<string>();  // relativas a steamapps
            var files = new List<string>();
            Collect(srcApps, Path.Combine("common", folder), dirs, files);
            if (Directory.Exists(Path.Combine(srcApps, workshopDir))) Collect(srcApps, workshopDir, dirs, files);
            if (File.Exists(Path.Combine(srcApps, workshopManifest))) files.Add(workshopManifest);

            long total = files.Sum(f => new FileInfo(Path.Combine(srcApps, f)).Length);
            long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dstApps))).AvailableFreeSpace;
            if (free < total + Margin)
                throw new IOException("No hay espacio suficiente en el destino.");

            try
            {
                foreach (string d in dirs) Directory.CreateDirectory(Path.Combine(dstApps, d));
                Directory.CreateDirectory(Path.Combine(dstApps, "workshop"));
                long done = 0;
                var buffer = new byte[1 << 20];
                foreach (string f in files) CopyFile(Path.Combine(srcApps, f), Path.Combine(dstApps, f), buffer, ref done, total, progress);

                foreach (string f in files)
                    if (new FileInfo(Path.Combine(srcApps, f)).Length != new FileInfo(Path.Combine(dstApps, f)).Length)
                        throw new IOException("La copia no coincide: " + f);
                CheckClosed(g); // la copia puede haber durado mucho
                File.Copy(Path.Combine(srcApps, manifest), Path.Combine(dstApps, manifest), false);
            }
            catch
            {
                // Todo lo borrado aquí lo ha creado esta copia: antes se comprobó que no existía.
                try
                {
                    Remove(dstDir);
                    Remove(Path.Combine(dstApps, workshopDir));
                    DeleteFile(Path.Combine(dstApps, manifest));
                    DeleteFile(Path.Combine(dstApps, workshopManifest));
                }
                catch (Exception ex) { Log.Error("Limpiar copia incompleta", ex); }
                throw;
            }

            // Desde aquí el juego pertenece al destino.
            DeleteFile(Path.Combine(srcApps, manifest));
            DeleteFile(Path.Combine(srcApps, workshopManifest));
            Remove(srcDir);
            Remove(Path.Combine(srcApps, workshopDir));
        }

        private static void CheckClosed(Game g)
        {
            if (SteamLauncher.IsSteamRunning()) throw new InvalidOperationException("Cierra Steam antes de mover el juego.");
            if (SteamLauncher.AnyProcessInDir(g.InstallDir)) throw new InvalidOperationException("El juego está abierto.");
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        private static void Collect(string root, string rel, List<string> dirs, List<string> files)
        {
            var di = new DirectoryInfo(Path.Combine(root, rel));
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Contiene un enlace a otra carpeta: " + di.FullName);
            dirs.Add(rel);
            foreach (var f in di.GetFiles())
            {
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Contiene un enlace: " + f.FullName);
                files.Add(Path.Combine(rel, f.Name));
            }
            foreach (var d in di.GetDirectories()) Collect(root, Path.Combine(rel, d.Name), dirs, files);
        }

        private static void CopyFile(string src, string dst, byte[] buffer, ref long done, long total, Action<long, long> progress)
        {
            using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan))
            using (var o = new FileStream(dst, FileMode.CreateNew, FileAccess.Write))
            {
                int n;
                while ((n = i.Read(buffer, 0, buffer.Length)) > 0)
                {
                    o.Write(buffer, 0, n);
                    done += n;
                    if (progress != null) progress(done, total);
                }
            }
            File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(src));
            File.SetAttributes(dst, File.GetAttributes(src));
        }

        private static void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }

        private static void Remove(string dir)
        {
            if (!Directory.Exists(dir)) return;
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
    }
}