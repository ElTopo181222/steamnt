using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Steamnt.Library
{
    public sealed class PlaySession
    {
        public int AppId { get; set; }
        public long Start { get; set; } // segundos Unix
        public long End { get; set; }
    }

    /// <summary>
    /// Partidas jugadas (sessions.json). Las de Steam salen de su registro, así que incluyen las que no se lanzaron
    /// desde steamn't y las de los meses que Steam conserve; las externas las anota steamn't.
    /// </summary>
    public sealed class PlayHistory
    {
        private static readonly Regex State = new Regex(@"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\] (?:AppID (\d+) state changed : (.*)|(Client version:))", RegexOptions.Compiled);
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly string _path;
        private readonly object _sync = new object();
        private readonly List<PlaySession> _sessions;

        public PlayHistory(string path)
        {
            _path = path;
            _sessions = Json.Load<List<PlaySession>>(path);
        }

        public static long ToUnix(DateTime local) { return (long)(local.ToUniversalTime() - Epoch).TotalSeconds; }

        public List<PlaySession> All() { lock (_sync) return new List<PlaySession>(_sessions); }

        public void Add(int appId, DateTime start, DateTime end)
        {
            lock (_sync)
            {
                if (Merge(new PlaySession { AppId = appId, Start = ToUnix(start), End = ToUnix(end) })) Json.Save(_path, _sessions);
            }
        }

        /// <summary>Incorpora lo que haya en los registros de Steam. Repetirlo no duplica nada.</summary>
        public void Import(params string[] logs)
        {
            var found = new List<PlaySession>();
            foreach (string log in logs)
            {
                if (!File.Exists(log)) continue;
                try
                {
                    using (var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs)) found.AddRange(Read(r));
                }
                catch (IOException ex) { Log.Error("Leer " + log, ex); }
            }
            lock (_sync)
            {
                bool changed = false;
                foreach (var s in found) changed |= Merge(s);
                if (changed) Json.Save(_path, _sessions);
            }
        }

        private bool Merge(PlaySession s)
        {
            if (s.End - s.Start < 30) return false; // comprobaciones y arranques fallidos
            var old = _sessions.Find(x => x.AppId == s.AppId && x.Start == s.Start);
            if (old == null) { _sessions.Add(s); return true; }
            if (s.End <= old.End) return false;
            old.End = s.End;
            return true;
        }

        internal static List<PlaySession> Read(TextReader reader)
        {
            var result = new List<PlaySession>();
            var open = new Dictionary<int, PlaySession>();
            long last = 0;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var m = State.Match(line);
                if (!m.Success) continue;
                DateTime t;
                if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out t)) continue;
                if (m.Groups[4].Success)
                {
                    // Steam arranca de nuevo: lo que quedara abierto acabó, como tarde, en la última traza.
                    foreach (var s in open.Values) s.End = Math.Max(s.Start, last);
                    open.Clear();
                    last = ToUnix(t);
                    continue;
                }
                last = ToUnix(t);
                int id = int.Parse(m.Groups[2].Value);
                bool running = m.Groups[3].Value.Contains("App Running");
                PlaySession cur;
                if (open.TryGetValue(id, out cur))
                {
                    cur.End = last;
                    if (!running) open.Remove(id);
                }
                else if (running) result.Add(open[id] = new PlaySession { AppId = id, Start = last, End = last });
            }
            return result;
        }

        /// <summary>Horas por semana (de lunes a domingo), de la más antigua a la actual.</summary>
        public static List<KeyValuePair<DateTime, double>> Weekly(IEnumerable<PlaySession> sessions, DateTime now, int weeks)
        {
            var monday = now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7));
            var list = sessions.ToList();
            var result = new List<KeyValuePair<DateTime, double>>();
            for (int i = weeks - 1; i >= 0; i--)
            {
                var from = monday.AddDays(-7 * i);
                result.Add(new KeyValuePair<DateTime, double>(from, Hours(list, from, from.AddDays(7))));
            }
            return result;
        }

        public static double Hours(IEnumerable<PlaySession> sessions, DateTime from, DateTime to)
        {
            long a = ToUnix(from), b = ToUnix(to);
            return sessions.Sum(s => Math.Max(0, Math.Min(s.End, b) - Math.Max(s.Start, a))) / 3600.0;
        }
    }
}
