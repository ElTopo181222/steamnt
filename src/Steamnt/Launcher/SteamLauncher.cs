using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Steamnt.Library;

namespace Steamnt.Launcher
{
    /// <summary>Resultado de lo que se pidió a Steam.</summary>
    public sealed class UpdateReport
    {
        public string Text;
        public bool Failed;
        public bool Job; // venía de la actualización programada
    }

    /// <summary>Arranca Steam en modo mínimo, lanza juegos y vigila cuándo terminan.</summary>
    public sealed class SteamLauncher
    {
        private static readonly string[] SteamProcessNames =
            { "steam", "steamwebhelper", "steamservice", "gameoverlayui", "gameoverlayui64" };

        private enum Kind { Update, Install, Uninstall }

        private sealed class Request
        {
            public Kind Kind;
            public string Name;
            public DateTime At;
            public bool Dialog { get { return Kind != Kind.Update; } } // Steam pregunta antes: el usuario puede cancelar
        }

        private static readonly TimeSpan Settle = TimeSpan.FromSeconds(15); // Steam encadena verificación, descarga y cola
        private static readonly TimeSpan RestartGrace = TimeSpan.FromSeconds(60);

        private readonly string _steamPath;
        private readonly Settings _settings;

        public event Action<Game> GameStarted;
        public event Action<Game, bool> GameExited; // bool: se detectó el proceso del juego
        public event Action<UpdateReport> Finished;
        public event Action<List<AppProgress>> ActivityChanged;

        // Estado del vigilante, protegido por _sync.
        private readonly object _sync = new object();
        private readonly SteamActivity _activity;
        private readonly Dictionary<int, Request> _requested = new Dictionary<int, Request>(); // pedidos sin terminar
        private readonly Dictionary<int, Request> _finished = new Dictionary<int, Request>();
        private bool _openedByUs;      // Steam lo abrió steamn't: solo entonces se cierra solo
        private bool _closeAfterGame;  // un juego ha terminado y toca cerrar cuando no haya descargas
        private bool _job;             // actualización programada en curso
        private int _preparing;        // órdenes que aún se están enviando
        private int _watching;         // juegos lanzados que aún se vigilan
        private DateTime _idleSince = DateTime.UtcNow;
        private DateTime _lastAlive;
        private bool _hadActivity;

        public SteamLauncher(string steamPath, Settings settings)
        {
            _steamPath = steamPath;
            _settings = settings;
            _activity = new SteamActivity(Path.Combine(steamPath, @"logs\content_log.txt"));
        }

        /// <summary>Empieza a vigilar la actividad de Steam. Llamar tras suscribirse a los eventos.</summary>
        public void StartMonitor()
        {
            new Thread(() =>
            {
                while (true)
                {
                    try { Tick(); }
                    catch (Exception ex) { Log.Error("Vigilante de Steam", ex); }
                    Thread.Sleep(2000);
                }
            }) { IsBackground = true, Name = "steam-monitor" }.Start();
        }

        /// <summary>Hay algo pedido desde steamn't que Steam aún no ha terminado.</summary>
        public bool HasPendingWork
        {
            get { lock (_sync) return _requested.Count > 0 || _preparing > 0 || _job || _closeAfterGame; }
        }

        public bool IsPlaying
        {
            get { lock (_sync) return _watching > 0 || _activity.AnyAppRunning; }
        }

        private void MarkOpenedByUs()
        {
            lock (_sync)
            {
                Clear();
                _openedByUs = true;
                _lastAlive = _idleSince = DateTime.UtcNow;
            }
        }

        private void Clear()
        {
            _requested.Clear();
            _finished.Clear();
            _openedByUs = _closeAfterGame = _job = false;
        }

        private void Ask(IEnumerable<Game> games, Kind kind)
        {
            lock (_sync)
            {
                _activity.Poll();
                foreach (var g in games)
                {
                    _activity.Forget(g.AppId);
                    _finished.Remove(g.AppId);
                    _requested[g.AppId] = new Request { Kind = kind, Name = g.Name, At = DateTime.UtcNow };
                }
            }
        }

        private void Tick()
        {
            bool alive = IsSteamRunning();
            bool close = false;
            UpdateReport report = null;
            List<AppProgress> snapshot;
            lock (_sync)
            {
                var now = DateTime.UtcNow;
                _activity.Poll();
                if (alive)
                {
                    _lastAlive = now;
                    if (_activity.Busy) _idleSince = now;
                    else if (now - _idleSince >= Settle) report = Evaluate(now, out close);
                }
                else
                {
                    _activity.Reset();
                    _idleSince = now;
                    // Margen por si Steam se reinicia para actualizarse a sí mismo.
                    if (now - _lastAlive > RestartGrace && _preparing == 0)
                    {
                        bool lost = _job;
                        foreach (var r in _requested.Values) if (!r.Dialog) lost = true;
                        if (lost) report = new UpdateReport { Text = "Steam se cerró antes de terminar de actualizar.", Failed = true, Job = _job };
                        Clear();
                    }
                }
                snapshot = _activity.Snapshot();
            }

            if (snapshot.Count > 0 || _hadActivity)
            {
                _hadActivity = snapshot.Count > 0;
                var h = ActivityChanged;
                if (h != null) h(snapshot);
            }
            if (report != null)
            {
                Log.Info(report.Text);
                var h = Finished;
                if (h != null && report.Text.Length > 0) h(report);
            }
            if (close) Shutdown();
        }

        /// <summary>Steam lleva un rato sin hacer nada: decide qué ha terminado y si toca cerrarlo.</summary>
        private UpdateReport Evaluate(DateTime now, out bool close)
        {
            close = false;
            bool waiting = false;
            foreach (int id in new List<int>(_requested.Keys))
            {
                var r = _requested[id];
                var age = now - r.At;
                if (_activity.WasSeen(id) || (!r.Dialog && age > TimeSpan.FromMinutes(3)))
                {
                    _requested.Remove(id);
                    _finished[id] = r;
                }
                else if (r.Dialog && age > TimeSpan.FromMinutes(10)) _requested.Remove(id); // diálogo cancelado
                else waiting = true;
            }
            if (waiting || _watching > 0 || _preparing > 0) return null;
            if (_finished.Count == 0 && !_closeAfterGame && !_job) return null;

            bool wantClose = _openedByUs && (_closeAfterGame || _settings.CloseSteamOnUpdateFinished);
            // Tras una actualización no se cierra si hay algún juego abierto desde Steam.
            if (wantClose && !_closeAfterGame && _activity.AnyAppRunning) return null;

            var installed = new Dictionary<int, Game>();
            foreach (var g in SteamLibrary.Scan(_steamPath)) installed[g.AppId] = g;
            var updated = new List<string>();
            var added = new List<string>();
            var removed = new List<string>();
            var failed = new List<string>();
            foreach (var kv in _finished)
            {
                Game g;
                bool present = installed.TryGetValue(kv.Key, out g);
                string error = _activity.ErrorOf(kv.Key);
                if (kv.Value.Kind == Kind.Uninstall) { if (!present) removed.Add(kv.Value.Name); }
                else if (!present) continue; // instalación cancelada
                else if (error != null || g.UpdatePending) failed.Add(kv.Value.Name + (error != null ? " (" + error + ")" : ""));
                else if (kv.Value.Kind == Kind.Install) added.Add(kv.Value.Name);
                else updated.Add(kv.Value.Name);
            }

            var text = new List<string>();
            if (failed.Count > 0) text.Add("Sin completar: " + string.Join(", ", failed) + ". Steam se deja abierto.");
            if (updated.Count > 0) text.Add("Al día: " + string.Join(", ", updated) + ".");
            if (added.Count > 0) text.Add("Instalado: " + string.Join(", ", added) + ".");
            if (removed.Count > 0) text.Add("Desinstalado: " + string.Join(", ", removed) + ".");
            if (_job && text.Count == 0) text.Add("Todos los juegos están al día.");

            var report = new UpdateReport { Text = string.Join(" ", text), Failed = failed.Count > 0, Job = _job };
            close = wantClose && failed.Count == 0;
            _finished.Clear();
            _closeAfterGame = _job = false;
            if (close) _openedByUs = false;
            return report;
        }
        public string SteamExe { get { return SteamLocator.SteamExe(_steamPath); } }

        public static bool IsSteamRunning()
        {
            var ps = Process.GetProcessesByName("steam");
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }

        /// <summary>Memoria (working set) de todos los procesos de Steam, en bytes.</summary>
        public static long SteamMemoryBytes()
        {
            long total = 0;
            foreach (string name in SteamProcessNames)
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { total += p.WorkingSet64; } catch { }
                    p.Dispose();
                }
            }
            return total;
        }

        public void Launch(Game game, string options)
        {
            bool startedByUs = !IsSteamRunning();
            string args = "-applaunch " + game.AppId; // con Steam ya abierto, se le reenvía la orden
            if (startedByUs) args = _settings.SteamArgs + " " + args;
            if (!string.IsNullOrWhiteSpace(options)) args += " " + options.Trim();

            if (startedByUs) MarkOpenedByUs();
            Run(args);

            lock (_sync) _watching++;
            var t = new Thread(() =>
            {
                bool played = false;
                try { played = Watch(game); }
                catch (Exception ex) { Log.Error("Vigilar " + game.Name, ex); }
                finally
                {
                    lock (_sync)
                    {
                        _watching--;
                        if (played && _openedByUs && _settings.CloseSteamOnGameExit)
                        {
                            _closeAfterGame = true;
                            _idleSince = DateTime.UtcNow; // margen para que Steam retome las descargas
                        }
                    }
                }
            }) { IsBackground = true, Name = "watch-" + game.AppId };
            t.Start();
        }

        /// <summary>Abre el diálogo de instalación de Steam para un juego no instalado.</summary>
        public void Install(Game game) { Dialog(game, Kind.Install, "install"); }

        /// <summary>Pide a Steam que desinstale el juego (Steam muestra su propia confirmación).</summary>
        public void Uninstall(Game game) { Dialog(game, Kind.Uninstall, "uninstall"); }

        private void Dialog(Game game, Kind kind, string verb)
        {
            string url = "\"steam://" + verb + "/" + game.AppId + "\"";
            bool running = IsSteamRunning();
            if (!running) MarkOpenedByUs();
            Ask(new[] { game }, kind);
            Run(running ? url : _settings.SteamArgs + " " + url);
        }

        private void Run(string args)
        {
            Process.Start(new ProcessStartInfo(SteamExe, args) { UseShellExecute = false }).Dispose();
        }

        /// <summary>
        /// Pide a Steam que verifique los juegos y descargue lo que falte, sin lanzarlos.
        /// Bloquea hasta que Steam tiene la sesión iniciada: llamar desde un hilo secundario.
        /// </summary>
        public void Update(IList<Game> games) { Update(games, false); }

        /// <summary>Abre Steam, deja que detecte novedades y actualiza lo pendiente (más lo indicado en known).</summary>
        public void UpdateEverything(IList<Game> known) { Update(known, true); }

        private void Update(IList<Game> games, bool job)
        {
            bool start = !IsSteamRunning();
            if (start) MarkOpenedByUs();
            lock (_sync) { _preparing++; if (job) _job = true; }
            try
            {
                Ask(games, Kind.Update);
                if (start) Run(_settings.SteamArgs);

                // Las órdenes enviadas antes de iniciar sesión se pueden perder.
                var end = DateTime.UtcNow + TimeSpan.FromMinutes(3);
                while (!IsLoggedIn())
                {
                    if (DateTime.UtcNow > end) throw new TimeoutException("Steam no ha iniciado sesión. Ábrelo y vuelve a intentarlo.");
                    Thread.Sleep(1000);
                }
                // Al arrancar, Steam suele empezar solo con lo pendiente; para ver novedades necesita algo más.
                if (start) Thread.Sleep(job ? 45000 : 6000);

                if (job)
                {
                    var all = new List<Game>(games);
                    foreach (var g in SteamLibrary.Scan(_steamPath))
                        if (g.UpdatePending && !all.Exists(x => x.AppId == g.AppId)) all.Add(g);
                    var extra = all.FindAll(g => !games.Contains(g));
                    lock (_sync) extra.RemoveAll(g => _requested.ContainsKey(g.AppId));
                    Ask(extra, Kind.Update);
                    games = all;
                }

                // Lo que ya está en marcha no necesita la orden, que además puede abrir la ventana de Steam.
                var idle = new List<Game>();
                lock (_sync)
                {
                    _activity.Poll();
                    foreach (var g in games)
                    {
                        bool active = _activity.IsBusy(g.AppId) && !_activity.IsPaused(g.AppId);
                        if (!active && !(start && _activity.WasSeen(g.AppId))) idle.Add(g);
                    }
                }
                if (idle.Count == 0) return;

                SteamWindow.RunHidden(() =>
                {
                    foreach (var g in idle)
                    {
                        Run("\"steam://validate/" + g.AppId + "\"");
                        Thread.Sleep(1000);
                    }
                });
            }
            catch
            {
                lock (_sync)
                {
                    foreach (var g in games) _requested.Remove(g.AppId);
                    if (job) _job = false;
                }
                throw;
            }
            finally
            {
                lock (_sync)
                {
                    _preparing--;
                    _idleSince = DateTime.UtcNow;
                    foreach (var g in games)
                    {
                        Request r;
                        if (_requested.TryGetValue(g.AppId, out r)) r.At = DateTime.UtcNow;
                    }
                }
            }
        }
        private static bool IsLoggedIn()
        {
            if (!IsSteamRunning()) return false;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess"))
            {
                object user = k != null ? k.GetValue("ActiveUser") : null;
                return user is int && (int)user != 0;
            }
        }

        public void Shutdown()
        {
            if (!IsSteamRunning()) return;
            Process.Start(new ProcessStartInfo(SteamExe, "-shutdown") { UseShellExecute = false }).Dispose();
        }

        /// <summary>Espera a que Steam se cierre (true) o a que pase el tiempo límite (false).</summary>
        public static bool WaitForSteamExit(TimeSpan timeout)
        {
            var end = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < end)
            {
                if (!IsSteamRunning()) return true;
                Thread.Sleep(500);
            }
            return !IsSteamRunning();
        }

        /// <summary>Devuelve true si se vio el juego en marcha y ya ha terminado.</summary>
        private bool Watch(Game game)
        {
            // Si Steam está arrancando o actualizando, el juego puede tardar en aparecer.
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(5);
            bool seen = false;
            while (true)
            {
                Thread.Sleep(seen ? 5000 : 2000);
                bool running = AnyProcessInDir(game.InstallDir);
                if (!seen)
                {
                    if (running)
                    {
                        seen = true;
                        Raise(GameStarted, game);
                    }
                    else if (IsUpdating(game.AppId)) deadline = DateTime.UtcNow + TimeSpan.FromMinutes(5); // se actualiza antes de abrirse
                    else if (DateTime.UtcNow > deadline)
                    {
                        var h = GameExited;
                        if (h != null) h(game, false);
                        return false;
                    }
                }
                else if (!running)
                {
                    // Segunda comprobación: hay lanzadores que cierran y abren otro proceso.
                    Thread.Sleep(8000);
                    if (AnyProcessInDir(game.InstallDir)) continue;

                    var h = GameExited;
                    if (h != null) h(game, true);
                    return true;
                }
            }
        }

        private bool IsUpdating(int appId) { lock (_sync) return _activity.IsBusy(appId); }

        private static void Raise(Action<Game> h, Game g)
        {
            if (h != null) h(g);
        }

        public static bool AnyProcessInDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            string prefix = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string path = GetImagePath(p.Id);
                    if (path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
                }
                finally { p.Dispose(); }
            }
            return false;
        }

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        private static string GetImagePath(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);
    }
}
