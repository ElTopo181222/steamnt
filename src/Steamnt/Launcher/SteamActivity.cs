using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;

namespace Steamnt.Launcher
{
    /// <summary>Foto del trabajo de Steam con una app. Los bytes son una estimación.</summary>
    public sealed class AppProgress
    {
        public int AppId;
        public string Phase;
        public bool Downloading;
        public bool Paused;
        public long Done, Total;
        public double BytesPerSec;

        /// <summary>0-99 mientras descarga; -1 si no se conoce.</summary>
        public int Percent
        {
            get { return Downloading && Total > 0 ? (int)Math.Min(99, Done * 100 / Total) : -1; }
        }

        public TimeSpan? Eta
        {
            get
            {
                if (!Downloading || Total <= 0 || BytesPerSec < 10000) return null;
                return TimeSpan.FromSeconds(Math.Max(0, Total - Done) / BytesPerSec);
            }
        }
    }

    /// <summary>
    /// Sigue logs\content_log.txt para saber qué está instalando, verificando o actualizando Steam
    /// (juegos, herramientas y contenido de Workshop). No es seguro para varios hilos a la vez.
    /// </summary>
    public sealed class SteamActivity
    {
        private sealed class App
        {
            public bool Busy, Running, Suspended, Seen, Downloading;
            public string Phase = "En cola";
            public string Result;
            public long Total;
            public double Done;      // confirmado por el log
            public double Live;      // estimado desde la última línea de velocidad
            public DateTime Mark;    // hora del log hasta la que cubre Done
        }

        private static readonly Regex Line = new Regex(
            @"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\] (?:AppID (\d+) (state changed|Workshop update changed|App update changed|update started|scheduler finished) : (.*)|Current download rate: ([\d.]+) Mbps)",
            RegexOptions.Compiled);
        private static readonly Regex Download = new Regex(@"^download (\d+)/(\d+)", RegexOptions.Compiled);
        private static readonly Regex ResultText = new Regex(@"\(result ([^,]+),", RegexOptions.Compiled);

        private readonly string _path;
        private long _offset;
        private string _partial = "";
        private readonly Dictionary<int, App> _apps = new Dictionary<int, App>();
        private readonly HashSet<int> _workshop = new HashSet<int>();
        private readonly NetMeter _net = new NetMeter();
        private double _rate; // bytes/s

        public SteamActivity(string logPath) { _path = logPath; }

        public bool Busy
        {
            get
            {
                if (_workshop.Count > 0) return true;
                foreach (var a in _apps.Values) if (a.Busy) return true;
                return false;
            }
        }

        public bool AnyAppRunning
        {
            get { foreach (var a in _apps.Values) if (a.Running) return true; return false; }
        }

        public bool IsBusy(int appId) { App a; return _apps.TryGetValue(appId, out a) && a.Busy; }

        public bool IsPaused(int appId) { App a; return _apps.TryGetValue(appId, out a) && a.Busy && a.Suspended; }

        /// <summary>Ha tenido actividad desde el último Forget.</summary>
        public bool WasSeen(int appId) { App a; return _apps.TryGetValue(appId, out a) && a.Seen; }

        /// <summary>Último error de Steam con esa app, o null si no hubo.</summary>
        public string ErrorOf(int appId)
        {
            App a;
            if (!_apps.TryGetValue(appId, out a) || a.Result == "No Error" || a.Result == "Suspended") return null;
            return a.Result;
        }

        public void Forget(int appId)
        {
            App a;
            if (_apps.TryGetValue(appId, out a)) { a.Seen = a.Busy; a.Result = null; }
        }

        /// <summary>Olvida lo que quedó a medias en una sesión anterior de Steam.</summary>
        public void Reset()
        {
            _apps.Clear();
            _workshop.Clear();
            _rate = 0;
        }

        public List<AppProgress> Snapshot()
        {
            var list = new List<AppProgress>();
            foreach (var kv in _apps)
            {
                var a = kv.Value;
                if (!a.Busy) continue;
                list.Add(new AppProgress
                {
                    AppId = kv.Key,
                    Phase = a.Suspended ? "En pausa" : a.Phase,
                    Paused = a.Suspended,
                    Downloading = a.Downloading && !a.Suspended,
                    Total = a.Total,
                    Done = (long)Math.Min(a.Total, a.Done + a.Live),
                    BytesPerSec = _rate,
                });
            }
            return list;
        }

        /// <summary>Lee lo añadido al log desde la última llamada y estima lo descargado desde entonces.</summary>
        public void Poll()
        {
            ReadLog();

            App current = Downloading();
            if (current == null) { _net.Stop(); return; }
            double secs;
            double bytes = _net.Sample(out secs);
            if (secs <= 0)
            {
                // Primera muestra: lo que falte por cubrir se estima con la última velocidad conocida.
                current.Live = _rate * Math.Min(120, Math.Max(0, (DateTime.Now - current.Mark).TotalSeconds));
                return;
            }
            current.Live += bytes;
            double now = bytes / secs;
            _rate = _rate <= 0 ? now : _rate * 0.7 + now * 0.3;
        }

        private App Downloading()
        {
            foreach (var a in _apps.Values) if (a.Busy && a.Downloading && !a.Suspended) return a;
            return null;
        }

        private void ReadLog()
        {
            string text;
            try
            {
                using (var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < _offset) { _offset = 0; _partial = ""; } // Steam ha rotado el log
                    fs.Seek(_offset, SeekOrigin.Begin);
                    using (var ms = new MemoryStream())
                    {
                        fs.CopyTo(ms);
                        _offset += ms.Length;
                        text = _partial + Encoding.ASCII.GetString(ms.ToArray());
                    }
                }
            }
            catch (IOException) { return; } // aún no existe o está bloqueado: se reintenta en la siguiente vuelta
            catch (UnauthorizedAccessException) { return; }

            int end = text.LastIndexOf('\n');
            _partial = text.Substring(end + 1);
            if (end < 0) return;
            foreach (string line in text.Substring(0, end).Split('\n')) Parse(line.TrimEnd('\r'));
        }

        private void Parse(string line)
        {
            // Primera traza de cada arranque de Steam.
            if (line.Contains("] Client version:")) { Reset(); return; }

            var m = Line.Match(line);
            if (!m.Success) return;
            DateTime time;
            if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
                return;

            if (m.Groups[5].Success)
            {
                double mbps;
                if (double.TryParse(m.Groups[5].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out mbps)) OnRate(time, mbps * 125000);
                return;
            }

            int id;
            if (!int.TryParse(m.Groups[2].Value, out id)) return;
            string text = m.Groups[4].Value;

            if (m.Groups[3].Value == "Workshop update changed")
            {
                if (text.StartsWith("None", StringComparison.Ordinal)) _workshop.Remove(id); else _workshop.Add(id);
                return;
            }

            App a;
            if (!_apps.TryGetValue(id, out a)) a = _apps[id] = new App();
            switch (m.Groups[3].Value)
            {
                case "state changed": OnState(a, text); break;
                case "App update changed": OnPhase(a, text, time); break;
                case "update started":
                    var d = Download.Match(text);
                    if (d.Success)
                    {
                        a.Done = long.Parse(d.Groups[1].Value);
                        a.Total = long.Parse(d.Groups[2].Value);
                        a.Live = 0;
                        a.Mark = time;
                    }
                    break;
                case "scheduler finished":
                    var r = ResultText.Match(text);
                    if (r.Success) a.Result = r.Groups[1].Value;
                    break;
            }
        }

        private static void OnState(App a, string state)
        {
            a.Running = state.Contains("App Running");
            a.Suspended = state.Contains("(Suspended)");
            // Con el juego abierto, una actualización en cola no avanza: no cuenta como actividad.
            bool busy = state.Contains("Update Running") || state.Contains("Validating") || state.Contains("Uninstalling")
                || (state.Contains("Update Queued") && !a.Running);
            if (busy && !a.Busy) { a.Phase = "En cola"; a.Done = a.Live = a.Total = 0; a.Downloading = false; }
            if (busy) a.Seen = true;
            if (state.Contains("Uninstalling")) a.Phase = "Desinstalando";
            a.Busy = busy;
        }

        private static void OnPhase(App a, string text, DateTime time)
        {
            bool was = a.Downloading;
            a.Downloading = text.Contains("Downloading") && !text.Contains("Stopping");
            if (a.Downloading && !was) a.Mark = time;

            if (a.Downloading) a.Phase = "Descargando";
            else if (text.Contains("Verifying")) a.Phase = "Verificando";
            else if (text.Contains("Committing") || text.Contains("Staging")) a.Phase = "Instalando";
            else if (text.Contains("Preallocating")) a.Phase = "Reservando espacio";
            else if (text.Contains("Reconfiguring")) a.Phase = "Preparando";
        }

        /// <summary>Steam anota cada minuto la velocidad media: con ella se corrige la estimación.</summary>
        private void OnRate(DateTime time, double bytesPerSec)
        {
            _rate = bytesPerSec;
            var a = Downloading();
            if (a == null) return;
            double secs = Math.Max(0, Math.Min(70, (time - a.Mark).TotalSeconds));
            a.Done += bytesPerSec * secs;
            a.Live = 0;
            a.Mark = time;
        }
    }

    /// <summary>Bytes recibidos por la red del equipo: aproxima la descarga de Steam en tiempo real.</summary>
    internal sealed class NetMeter
    {
        private readonly Dictionary<string, long> _last = new Dictionary<string, long>();
        private DateTime _at = DateTime.MinValue;

        public void Stop() { _at = DateTime.MinValue; _last.Clear(); }

        public double Sample(out double seconds)
        {
            var now = DateTime.UtcNow;
            seconds = _at == DateTime.MinValue ? 0 : (now - _at).TotalSeconds;
            _at = now;
            long best = 0; // el máximo y no la suma: una VPN duplica el tráfico en otro adaptador
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    long bytes = ni.GetIPv4Statistics().BytesReceived, prev;
                    if (_last.TryGetValue(ni.Id, out prev) && bytes > prev) best = Math.Max(best, bytes - prev);
                    _last[ni.Id] = bytes;
                }
            }
            catch (NetworkInformationException ex) { Log.Error("Medir la red", ex); }
            return best;
        }
    }
}