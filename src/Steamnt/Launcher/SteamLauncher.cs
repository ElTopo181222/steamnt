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
        public List<int> Updated = new List<int>();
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
        public event Action QueueChanged;
        public event Action<Exception> QueueFailed;

        /// <summary>Se llama una vez por juego antes de actualizarlo (copia de partidas). Puede tardar.</summary>
        public Action<Game> BeforeUpdate;

        // Estado del vigilante, protegido por _sync.
        private readonly object _sync = new object();
        private readonly SteamActivity _activity;
        private readonly Dictionary<int, Request> _requested = new Dictionary<int, Request>(); // pedidos sin terminar
        private readonly Dictionary<int, Request> _finished = new Dictionary<int, Request>();
        private bool _openedByUs;      // Steam lo abrió steamn't: solo entonces se cierra solo
        private bool _closeAfterGame;  // un juego ha terminado y toca cerrar cuando no haya descargas
        private bool _job;             // actualización programada en curso
        private readonly List<Game> _queue = new List<Game>();  // aún no enviados a Steam
        private readonly List<Game> _paused = new List<Game>(); // detenidos por el usuario o por un cierre
        private readonly List<int> _playing = new List<int>();  // juegos lanzados que aún se vigilan
        private Game _current;
        private bool _working;         // hay un hilo atendiendo la cola
        private int _run;              // identifica al hilo actual de la cola: al pausar cambia y el anterior se retira
        private DateTime _closingUntil;
        private readonly string _statePath;
        private string _savedState = "";
        private DateTime _idleSince = DateTime.UtcNow;
        private DateTime _lastAlive;
        private bool _hadActivity;

        public SteamLauncher(string steamPath, Settings settings)
            : this(steamPath, settings, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.json")) { }

        public SteamLauncher(string steamPath, Settings settings, string statePath)
        {
            _statePath = statePath;
            _steamPath = steamPath;
            _settings = settings;
            _activity = new SteamActivity(Path.Combine(steamPath, @"logs\content_log.txt"));
        }

        /// <summary>Empieza a vigilar la actividad de Steam. Llamar tras suscribirse a los eventos.</summary>
        public void StartMonitor()
        {
            new Thread(() =>
            {
                try { Restore(); }
                catch (Exception ex) { Log.Error("Retomar la sesión", ex); }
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
            get { lock (_sync) return _requested.Count > 0 || _working || _job || _closeAfterGame; }
        }

        public bool IsPlaying
        {
            get { lock (_sync) return _playing.Count > 0 || _activity.AnyAppRunning; }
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
                    if (now - _lastAlive > RestartGrace && !_working)
                    {
                        bool lost = _job;
                        foreach (var r in _requested.Values) if (!r.Dialog) lost = true;
                        if (lost) report = new UpdateReport { Text = "Steam se cerró antes de terminar de actualizar.", Failed = true, Job = _job };
                        Clear();
                    }
                }
                snapshot = _activity.Snapshot();
                SaveState();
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
            if (waiting || _playing.Count > 0 || _working) return null;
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
            var ids = new List<int>();
            foreach (var kv in _finished)
            {
                Game g;
                bool present = installed.TryGetValue(kv.Key, out g);
                string error = _activity.ErrorOf(kv.Key);
                if (kv.Value.Kind == Kind.Uninstall) { if (!present) removed.Add(kv.Value.Name); }
                else if (!present) continue; // instalación cancelada
                else if (error != null || g.UpdatePending) failed.Add(kv.Value.Name + (error != null ? " (" + error + ")" : ""));
                else if (kv.Value.Kind == Kind.Install) added.Add(kv.Value.Name);
                else { updated.Add(kv.Value.Name); ids.Add(kv.Key); }
            }

            var text = new List<string>();
            if (failed.Count > 0) text.Add("Sin completar: " + string.Join(", ", failed) + ". Steam se deja abierto.");
            if (updated.Count > 0) text.Add("Al día: " + string.Join(", ", updated) + ".");
            if (added.Count > 0) text.Add("Instalado: " + string.Join(", ", added) + ".");
            if (removed.Count > 0) text.Add("Desinstalado: " + string.Join(", ", removed) + ".");
            if (_job && text.Count == 0) text.Add("Todos los juegos están al día.");

            var report = new UpdateReport { Text = string.Join(" ", text), Failed = failed.Count > 0, Job = _job, Updated = ids };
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

            StartWatch(game);
        }

        /// <summary>Lanza un juego que no es de Steam y lo vigila igual.</summary>
        public void LaunchExternal(Game game, string options)
        {
            string args = (game.LaunchArgs + " " + (options ?? "")).Trim();
            var psi = new ProcessStartInfo(game.LaunchTarget, args) { UseShellExecute = true };
            if (File.Exists(game.LaunchTarget)) psi.WorkingDirectory = Path.GetDirectoryName(game.LaunchTarget);
            var p = Process.Start(psi);
            if (p != null) p.Dispose();
            StartWatch(game);
        }

        private void StartWatch(Game game)
        {
            lock (_sync)
            {
                if (_playing.Contains(game.AppId)) return;
                _playing.Add(game.AppId);
            }
            var t = new Thread(() =>
            {
                bool played = false;
                try { played = Watch(game); }
                catch (Exception ex) { Log.Error("Vigilar " + game.Name, ex); }
                finally
                {
                    lock (_sync)
                    {
                        _playing.Remove(game.AppId);
                        if (played && game.IsSteam && _openedByUs && _settings.CloseSteamOnGameExit)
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

        // ---------------- Cola de actualizaciones ----------------

        public QueueSnapshot GetQueue()
        {
            lock (_sync) return new QueueSnapshot { Current = _current, Waiting = new List<Game>(_queue), Paused = new List<Game>(_paused) };
        }

        /// <summary>
        /// Añade juegos a la cola; Steam los verifica y descarga lo que falte de uno en uno, sin lanzarlos.
        /// Con job, además se espera a que Steam detecte novedades y se actualiza todo lo pendiente.
        /// Si había algo en pausa, se reanuda primero.
        /// </summary>
        public void Enqueue(IList<Game> games, bool job)
        {
            lock (_sync)
            {
                foreach (var g in _paused) AddToQueue(g);
                _paused.Clear();
                foreach (var g in games) if (g.IsSteam) AddToQueue(g);
                if (job) _job = true;
                if (!_working && (_queue.Count > 0 || job))
                {
                    _working = true;
                    int run = ++_run;
                    new Thread(() => Work(run)) { IsBackground = true, Name = "update-queue" }.Start();
                }
            }
            RaiseQueue();
        }

        private void AddToQueue(Game g)
        {
            if (_current != null && _current.AppId == g.AppId) return;
            if (!_queue.Exists(x => x.AppId == g.AppId)) _queue.Add(g);
        }

        public void MoveInQueue(int appId, int delta)
        {
            lock (_sync)
            {
                int i = _queue.FindIndex(g => g.AppId == appId), to = i + delta;
                if (i < 0 || to < 0 || to >= _queue.Count) return;
                var g2 = _queue[i];
                _queue.RemoveAt(i);
                _queue.Insert(to, g2);
            }
            RaiseQueue();
        }

        public void RemoveFromQueue(int appId)
        {
            lock (_sync)
            {
                _queue.RemoveAll(g => g.AppId == appId);
                _paused.RemoveAll(g => g.AppId == appId);
            }
            RaiseQueue();
        }

        /// <summary>
        /// Detiene las descargas y guarda lo que falte para reanudarlo. Steam no ofrece una orden externa
        /// de pausa: se le cierra, y él conserva lo ya descargado.
        /// </summary>
        public void Pause()
        {
            var installed = SteamLibrary.Scan(_steamPath);
            lock (_sync)
            {
                _run++;
                _working = false;
                var left = new List<Game>();
                if (_current != null) left.Add(_current);
                foreach (var p in _activity.Snapshot())
                {
                    var g = installed.Find(x => x.AppId == p.AppId);
                    if (g != null && !left.Exists(x => x.AppId == g.AppId)) left.Add(g);
                }
                foreach (var g in _queue) if (!left.Exists(x => x.AppId == g.AppId)) left.Add(g);
                foreach (var g in left) if (!_paused.Exists(x => x.AppId == g.AppId)) _paused.Add(g);
                _queue.Clear();
                _current = null;
                Clear();
            }
            Shutdown();
            RaiseQueue();
        }

        public void Resume() { Enqueue(new Game[0], false); }

        private void RaiseQueue()
        {
            var h = QueueChanged;
            if (h != null) h();
        }

        private bool Stopped(int run) { lock (_sync) return run != _run; }

        private void Work(int run)
        {
            try
            {
                if (DateTime.UtcNow < _closingUntil) WaitForSteamExit(TimeSpan.FromSeconds(30)); // se acaba de pausar
                bool start = !IsSteamRunning(), job;
                var saved = new HashSet<int>();
                List<Game> first;
                lock (_sync) { job = _job; first = new List<Game>(_queue); }
                if (start)
                {
                    // Al abrirse, Steam puede empezar por su cuenta: las copias van antes.
                    foreach (var g in first) Prepare(g, saved);
                    if (Stopped(run)) return;
                    MarkOpenedByUs();
                    lock (_sync) _job = job;
                    Run(_settings.SteamArgs);
                }
                WaitForLogin(run);
                if (Stopped(run)) return;
                // Al arrancar, Steam suele empezar solo con lo pendiente; para ver novedades necesita algo más.
                if (start) Wait(job ? 45000 : 6000, run);
                if (job)
                {
                    var pending = SteamLibrary.Scan(_steamPath).FindAll(g => g.UpdatePending);
                    lock (_sync) if (run == _run) foreach (var g in pending) AddToQueue(g);
                }

                while (true)
                {
                    Game g;
                    lock (_sync)
                    {
                        if (run != _run) return;
                        if (_queue.Count == 0) { _current = null; _working = false; _idleSince = DateTime.UtcNow; break; }
                        g = _current = _queue[0];
                        _queue.RemoveAt(0);
                    }
                    RaiseQueue();
                    Prepare(g, saved);
                    if (Stopped(run)) return;
                    UpdateOne(g, run);
                }
            }
            catch (Exception ex)
            {
                lock (_sync)
                {
                    if (run != _run) return;
                    // Nada se pierde: lo que faltaba queda en pausa para reintentarlo.
                    if (_current != null) { _requested.Remove(_current.AppId); _paused.Add(_current); }
                    _paused.AddRange(_queue);
                    _queue.Clear();
                    _job = false;
                    _current = null;
                    _working = false;
                    _idleSince = DateTime.UtcNow;
                }
                var h = QueueFailed;
                if (h != null) h(ex);
            }
            RaiseQueue();
        }
        private void Wait(int ms, int run)
        {
            for (int i = 0; i < ms; i += 500)
            {
                if (Stopped(run)) return;
                Thread.Sleep(500);
            }
        }

        private void Prepare(Game g, HashSet<int> done)
        {
            if (!done.Add(g.AppId) || BeforeUpdate == null) return;
            try { BeforeUpdate(g); }
            catch (Exception ex) { Log.Error("Preparar " + g.Name, ex); }
        }

        private void WaitForLogin(int run)
        {
            // Las órdenes enviadas antes de iniciar sesión se pueden perder.
            var end = DateTime.UtcNow + TimeSpan.FromMinutes(3);
            while (!IsLoggedIn())
            {
                if (Stopped(run)) return;
                if (DateTime.UtcNow > end) throw new TimeoutException("Steam no ha iniciado sesión. Ábrelo y vuelve a intentarlo.");
                Thread.Sleep(1000);
            }
        }

        /// <summary>Manda un juego a Steam y espera a que termine con él.</summary>
        private void UpdateOne(Game g, int run)
        {
            Ask(new[] { g }, Kind.Update);
            bool active;
            lock (_sync) active = _activity.IsBusy(g.AppId) && !_activity.IsPaused(g.AppId);
            // Lo que ya está en marcha no necesita la orden, que además puede abrir la ventana de Steam.
            if (!active) SteamWindow.RunHidden(() => Run("\"steam://validate/" + g.AppId + "\""));

            var asked = DateTime.UtcNow;
            var alive = DateTime.UtcNow;
            int quiet = 0;
            while (true)
            {
                Thread.Sleep(1000);
                if (IsSteamRunning()) alive = DateTime.UtcNow;
                else if (DateTime.UtcNow - alive > RestartGrace) throw new InvalidOperationException("Steam se cerró antes de terminar.");
                lock (_sync)
                {
                    if (run != _run) return;
                    _activity.Poll();
                    bool seen = _activity.WasSeen(g.AppId);
                    quiet = _activity.IsBusy(g.AppId) ? 0 : quiet + 1;
                    if ((seen && quiet >= 4) || (!seen && DateTime.UtcNow - asked > TimeSpan.FromMinutes(3)))
                    {
                        Request r;
                        if (_requested.TryGetValue(g.AppId, out r)) { _requested.Remove(g.AppId); _finished[g.AppId] = r; }
                        return;
                    }
                }
            }
        }

        // ---------------- Memoria entre sesiones ----------------

        private void SaveState()
        {
            var s = new SessionState { OpenedByUs = _openedByUs, CloseAfterGame = _closeAfterGame };
            foreach (var kv in _requested) s.Requested.Add(new SessionState.Item { Id = kv.Key, Name = kv.Value.Name, Kind = kv.Value.Kind.ToString() });
            foreach (var g in _queue) s.Queue.Add(new SessionState.Item { Id = g.AppId, Name = g.Name });
            foreach (var g in _paused) s.Paused.Add(new SessionState.Item { Id = g.AppId, Name = g.Name });
            s.Playing.AddRange(_playing);
            if (!s.IsEmpty) SteamIdentity(s);
            string json = s.IsEmpty ? "" : s.ToJson();
            if (json == _savedState) return;
            _savedState = json;
            try
            {
                if (json.Length == 0) File.Delete(_statePath);
                else File.WriteAllText(_statePath, json, Encoding.UTF8);
            }
            catch (IOException ex) { Log.Error("Guardar session.json", ex); }
        }

        /// <summary>Guarda lo pendiente ahora mismo (al salir).</summary>
        public void SaveNow() { lock (_sync) SaveState(); }

        private static void SteamIdentity(SessionState s)
        {
            foreach (var p in Process.GetProcessesByName("steam"))
            {
                try { s.SteamPid = p.Id; s.SteamStart = p.StartTime.ToUniversalTime().Ticks; }
                catch (Exception ex) { Log.Error("Identificar Steam", ex); }
                p.Dispose();
            }
        }

        /// <summary>Juegos externos por id, para volver a vigilarlos.</summary>
        public Func<int, Game> FindExternal;

        private void Restore()
        {
            var s = SessionState.Load(_statePath);
            if (s.IsEmpty) return;
            var now = new SessionState();
            SteamIdentity(now);
            bool same = now.SteamPid != 0 && now.SteamPid == s.SteamPid && now.SteamStart == s.SteamStart;
            var installed = SteamLibrary.Scan(_steamPath);
            var again = new List<Game>();
            lock (_sync)
            {
                _activity.Poll();
                foreach (var i in s.Paused) { var g = installed.Find(x => x.AppId == i.Id); if (g != null) _paused.Add(g); }
                if (same)
                {
                    _openedByUs = s.OpenedByUs;
                    _closeAfterGame = s.CloseAfterGame;
                    _lastAlive = _idleSince = DateTime.UtcNow;
                }
                foreach (var i in s.Requested)
                {
                    Kind kind;
                    if (!Enum.TryParse(i.Kind, out kind)) continue;
                    if (same) _requested[i.Id] = new Request { Kind = kind, Name = i.Name, At = DateTime.UtcNow };
                    else if (kind == Kind.Update)
                    {
                        var g = installed.Find(x => x.AppId == i.Id);
                        if (g != null && g.UpdatePending) _paused.Add(g);
                    }
                }
                foreach (var i in s.Queue)
                {
                    var g = installed.Find(x => x.AppId == i.Id);
                    if (g == null || _paused.Exists(x => x.AppId == g.AppId)) continue;
                    if (same) again.Add(g); else _paused.Add(g);
                }
            }
            foreach (int id in s.Playing)
            {
                var g = installed.Find(x => x.AppId == id) ?? (FindExternal != null ? FindExternal(id) : null);
                if (g != null && IsRunning(g)) StartWatch(g);
                else if (g != null)
                {
                    lock (_sync) if (same && g.IsSteam && _openedByUs && _settings.CloseSteamOnGameExit) _closeAfterGame = true; // se cerró entretanto
                    var h = GameExited;
                    if (h != null) h(g, true);
                }
            }
            Log.Info("Sesión anterior retomada" + (same ? "." : " (Steam ya no es el mismo)."));
            if (again.Count > 0)
            {
                List<Game> paused;
                lock (_sync) { paused = new List<Game>(_paused); _paused.Clear(); }
                Enqueue(again, false);
                lock (_sync) _paused.AddRange(paused);
            }
            RaiseQueue();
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
            _closingUntil = DateTime.UtcNow.AddSeconds(30);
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
                bool running = IsRunning(game);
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
                    if (IsRunning(game)) continue;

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

        public static bool IsRunning(Game g) { return AnyProcess(g.InstallDir, g.WatchExe); }

        public static bool AnyProcessInDir(string dir) { return AnyProcess(dir, null); }

        private static bool AnyProcess(string dir, string exe)
        {
            if (string.IsNullOrEmpty(dir) && string.IsNullOrEmpty(exe)) return false;
            string prefix = string.IsNullOrEmpty(dir) ? null : Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string path = GetImagePath(p.Id);
                    if (path == null) continue;
                    if (prefix != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
                    if (exe != null && path.Equals(exe, StringComparison.OrdinalIgnoreCase)) return true;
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
