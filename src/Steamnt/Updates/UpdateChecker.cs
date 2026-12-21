using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Steamnt.Library;

namespace Steamnt.Updates
{
    /// <summary>Consulta con SteamCMD (sesión anónima) la última versión publicada, sin abrir Steam.</summary>
    public static class UpdateChecker
    {
        private static readonly Regex Header = new Regex(@"^AppID : (\d+),", RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>AppId → buildid publicado en la rama de cada juego. Bloqueante.</summary>
        public static Dictionary<int, long> Fetch(string exe, List<Game> games)
        {
            if (games.Count == 0) return new Dictionary<int, long>();
            var args = new StringBuilder("+login anonymous +app_info_update 1");
            foreach (var g in games) args.Append(" +app_info_print ").Append(g.AppId.ToString(CultureInfo.InvariantCulture));
            args.Append(" +quit");

            var output = new StringBuilder();
            var psi = new ProcessStartInfo(exe, args.ToString())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.Append(e.Data).Append('\n'); };
                p.Start();
                p.StandardInput.Close();
                p.BeginOutputReadLine();
                if (!p.WaitForExit(180000))
                {
                    p.Kill();
                    throw new TimeoutException("SteamCMD no ha respondido.");
                }
                p.WaitForExit(); // vacía la salida pendiente
            }
            string text;
            lock (output) text = output.ToString();
            var result = Parse(text, games);
            if (result.Count == 0) throw new InvalidOperationException("SteamCMD no ha devuelto información de los juegos.");
            return result;
        }

        internal static Dictionary<int, long> Parse(string text, List<Game> games)
        {
            var branches = new Dictionary<int, string>();
            foreach (var g in games) branches[g.AppId] = g.Branch;

            var result = new Dictionary<int, long>();
            var heads = Header.Matches(text);
            for (int i = 0; i < heads.Count; i++)
            {
                int id = int.Parse(heads[i].Groups[1].Value);
                string branch;
                if (!branches.TryGetValue(id, out branch)) continue;
                int start = text.IndexOf('\n', heads[i].Index) + 1;
                int end = i + 1 < heads.Count ? heads[i + 1].Index : text.Length;
                var app = Vdf.Parse(text.Substring(start, end - start)).GetNode(id.ToString());
                var depots = app != null ? app.GetNode("depots") : null;
                var all = depots != null ? depots.GetNode("branches") : null;
                var b = all != null ? all.GetNode(branch) : null;
                long build = b != null ? b.GetLong("buildid") : 0;
                if (build > 0) result[id] = build;
            }
            return result;
        }
    }
}