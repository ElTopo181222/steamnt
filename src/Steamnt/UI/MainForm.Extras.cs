using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using Steamnt.Launcher;
using Steamnt.Library;
using Steamnt.Updates;

namespace Steamnt.UI
{
    /// <summary>Bandeja, notificaciones, progreso, búsqueda de versiones, programación y organización de juegos.</summary>
    public sealed partial class MainForm
    {
        private const string CategoryPrefix = "# ";
        private const int ScheduleWindowMinutes = 30;

        private readonly GamePrefs _prefs = new GamePrefs(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "games.json"));
        private Dictionary<int, long> _remoteBuilds = new Dictionary<int, long>();
        private Dictionary<int, AppProgress> _live = new Dictionary<int, AppProgress>();
        private readonly HashSet<string> _notified = new HashSet<string>();
        private readonly GameGrid _grid;
        private NotifyIcon _tray;
        private System.Windows.Forms.Timer _clock;
        private DateTime _lastCheck = DateTime.MinValue;
        private bool _checking, _moving, _exiting, _startHidden, _fillingFilters;
        private bool _shutdownAfterJob;

        // ---------------- Bandeja ----------------

        internal void StartHidden()
        {
            WindowState = FormWindowState.Minimized;
            _startHidden = _settings.CloseToTray;
        }

        internal void ShowFromOtherThread() { UI(ShowFromTray); }

        private void SetupTray()
        {
            var menu = new ContextMenuStrip { Renderer = Theme.Renderer, Font = Theme.Ui };
            menu.Items.Add("Abrir steamn't", null, delegate { ShowFromTray(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Buscar actualizaciones", null, delegate { CheckUpdates(true); });
            var all = menu.Items.Add("Actualizar todo", null, delegate { UpdateGames(Pending()); });
            menu.Items.Add("Cerrar Steam", null, delegate { CloseSteam(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Salir", null, delegate { ExitApp(); });
            menu.Opening += delegate { all.Enabled = Pending().Count > 0; };

            _tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = "steamn't", ContextMenuStrip = menu, Visible = true };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
            _tray.BalloonTipClicked += delegate { ShowFromTray(); };
        }

        private void ShowFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        private void ExitApp()
        {
            if (_moving)
            {
                MessageBox.Show(this, "Se está moviendo un juego. Espera a que termine.", "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (_launcher != null && _launcher.HasPendingWork && MessageBox.Show(
                    "Hay una instalación o actualización en marcha.\nSi sales, Steam seguirá con ella y steamn't la retomará al volver a abrirse. ¿Salir?",
                    "steamn't", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _exiting = true;
            if (_launcher != null) _launcher.SaveNow();
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !_exiting)
            {
                if (_settings.CloseToTray)
                {
                    e.Cancel = true;
                    Hide();
                    if (!_settings.TrayHintShown)
                    {
                        _settings.TrayHintShown = true;
                        _settings.Save();
                        Notify("steamn't sigue abierto", "Está en la bandeja del sistema. Para cerrarlo: clic derecho → Salir.", false);
                    }
                }
                else
                {
                    e.Cancel = true;
                    BeginInvoke((Action)ExitApp);
                }
            }
            base.OnFormClosing(e);
            if (!e.Cancel && _tray != null) _tray.Visible = false;
        }

        private void Notify(string title, string text, bool error)
        {
            if (_tray == null || !_settings.Notifications || text.Length == 0) return;
            if (text.Length > 250) text = text.Substring(0, 249) + "…";
            _tray.ShowBalloonTip(8000, title, text, error ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        // ---------------- Progreso ----------------

        internal static string DescribeProgress(AppProgress p)
        {
            string s = p.Phase;
            if (p.Percent < 0) return s;
            s += " ≈ " + p.Percent + " % de " + FormatSize(p.Total);
            if (p.BytesPerSec > 0) s += "  ·  " + (p.BytesPerSec / 1048576).ToString("0.0") + " MB/s";
            var eta = p.Eta;
            if (eta.HasValue)
            {
                double min = eta.Value.TotalMinutes;
                s += "  ·  " + (min < 1 ? "menos de 1 min" : min < 60 ? Math.Ceiling(min) + " min" : (int)(min / 60) + " h " + (int)(min % 60) + " min");
            }
            return s;
        }

        private void OnActivity(List<AppProgress> snapshot)
        {
            var before = _live;
            _live = snapshot.ToDictionary(p => p.AppId);
            foreach (var g in _games) ApplyLive(g);

            bool changed = before.Count != _live.Count || _live.Any(kv => !before.ContainsKey(kv.Key) || before[kv.Key].Paused != kv.Value.Paused);
            if (changed) { RefreshPending(); UpdateDetails(); }
            else if (_details.Game != null && _details.Game.Live != null) _details.Invalidate();
            if (Visible) { if (_grid.Visible) _grid.Invalidate(); else _list.Invalidate(); }

            var main = snapshot.FirstOrDefault(p => p.Percent >= 0) ?? snapshot.FirstOrDefault();
            string tip = "steamn't";
            if (main != null)
            {
                var g = _games.FirstOrDefault(x => x.AppId == main.AppId);
                tip = (g != null ? g.Name : "Steam") + ": " + main.Phase + (main.Percent >= 0 ? " " + main.Percent + " %" : "");
            }
            _tray.Text = tip.Length > 63 ? tip.Substring(0, 62) + "…" : tip; // límite de Windows
        }

        private void ApplyLive(Game g)
        {
            AppProgress p;
            g.Live = _live.TryGetValue(g.AppId, out p) ? p : null;
        }

        private List<Game> Pending() { return _games.Where(g => g.UpdatePending).ToList(); }

        private void RefreshPending()
        {
            int n = Pending().Count;
            _updateAll.Text = "Actualizar todo (" + n + ")";
            _updateAll.Visible = n > 0;
        }

        private void OnFinished(UpdateReport r)
        {
            LoadLibrary(false);
            SetStatus(r.Text);
            Notify(r.Failed ? "Actualización sin completar" : "Steam ha terminado", r.Text, r.Failed);
            if (!r.Job) return;
            bool off = _shutdownAfterJob;
            _shutdownAfterJob = false;
            if (!off || r.Failed) return;
            if (_launcher.IsPlaying || Power.UserIdle < TimeSpan.FromMinutes(10))
            {
                Log.Info("No se apaga el PC: se está usando.");
                return;
            }
            if (Power.Countdown(120)) Power.Shutdown(); else Log.Info("Apagado cancelado.");
        }

        // ---------------- Buscar actualizaciones ----------------

        private void CheckUpdates(bool manual)
        {
            if (_checking || _steamPath == null) return;
            string exe = SteamCmd.ResolvePath(_settings);
            if (!manual && !SteamCmd.IsInstalled(exe)) return; // solo se descarga si se pide
            if (Process.GetProcessesByName("steamcmd").Length > 0)
            {
                if (manual) SetStatus("SteamCMD ya está en uso; inténtalo cuando termine.");
                return;
            }
            var games = _installed.ToList();
            if (games.Count == 0) return;
            _checking = true;
            _lastCheck = DateTime.Now;
            if (manual) SetStatus(SteamCmd.IsInstalled(exe) ? "Buscando actualizaciones…" : "Descargando SteamCMD para buscar actualizaciones…");

            new Thread(() =>
            {
                try
                {
                    if (!SteamCmd.IsInstalled(exe)) SteamCmd.Install(exe);
                    var builds = UpdateChecker.Fetch(exe, games);
                    UI(() =>
                    {
                        _checking = false;
                        _remoteBuilds = builds;
                        LoadLibrary(false);
                        var pending = Pending();
                        string names = string.Join(", ", pending.Select(g => g.Name));
                        SetStatus(pending.Count == 0 ? "Todos los juegos están al día." : "Por actualizar: " + names);
                        var fresh = pending.Where(g => _notified.Add(g.AppId + ":" + g.RemoteBuildId)).ToList();
                        if (fresh.Count > 0 && (!manual || !Visible)) Notify("Hay actualizaciones", names, false);
                        else if (manual && !Visible) Notify("steamn't", "Todos los juegos están al día.", false);
                    });
                }
                catch (Exception ex)
                {
                    UI(() =>
                    {
                        _checking = false;
                        Log.Error("Buscar actualizaciones", ex);
                        if (manual) ShowError("No se pudieron buscar actualizaciones", ex);
                    });
                }
            }) { IsBackground = true, Name = "check-updates" }.Start();
        }

        // ---------------- Programación ----------------

        private void StartClock()
        {
            _clock = new System.Windows.Forms.Timer { Interval = 20000 };
            _clock.Tick += delegate { OnClock(DateTime.Now); };
            _clock.Start();
        }

        private void OnClock(DateTime now)
        {
            if (IsScheduleDue(_settings, now) && !_moving && !_launcher.HasPendingWork && !_launcher.IsPlaying)
            {
                RunSchedule(now);
                return;
            }
            // Con Steam abierto, sus manifiestos ya reflejan lo pendiente.
            if (_settings.CheckUpdatesHours > 0 && (now - _lastCheck).TotalHours >= _settings.CheckUpdatesHours && !SteamLauncher.IsSteamRunning())
                CheckUpdates(false);
        }

        internal static bool IsScheduleDue(Settings s, DateTime now)
        {
            TimeSpan at;
            if (!s.ScheduledUpdate || !Settings.TryParseTime(s.ScheduledTime, out at)) return false;
            // Se mira también la hora de ayer: 23:50 sigue vigente a las 00:05.
            for (int day = 0; day >= -1; day--)
            {
                var start = now.Date.AddDays(day) + at;
                if (now >= start && now < start.AddMinutes(ScheduleWindowMinutes)) return s.ScheduledLastRun != start.ToString("yyyy-MM-dd");
            }
            return false;
        }

        private void RunSchedule(DateTime now)
        {
            TimeSpan at;
            Settings.TryParseTime(_settings.ScheduledTime, out at);
            var start = now.Date + at;
            if (start > now) start = start.AddDays(-1);
            _settings.ScheduledLastRun = start.ToString("yyyy-MM-dd");
            _settings.Save();
            _shutdownAfterJob = _settings.ScheduledShutdown;
            Log.Info("Actualización programada.");
            RunUpdate(Pending(), true);
        }

        private void EditSchedule(ToolStripMenuItem item)
        {
            string v = InputDialog.Show(this, "Actualización programada", "Hora diaria (HH:mm). steamn't debe estar abierto, aunque sea en la bandeja:", _settings.ScheduledTime);
            if (v == null) return;
            TimeSpan at;
            if (!Settings.TryParseTime(v, out at))
            {
                MessageBox.Show(this, "Hora no válida. Ejemplo: 04:00", "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _settings.ScheduledTime = at.ToString(@"hh\:mm");
            _settings.ScheduledLastRun = "";
            _settings.Save();
            item.Text = "Hora: " + _settings.ScheduledTime + "…";
        }

        // ---------------- Menús ----------------

        private void AddExtraOptions(ToolStripDropDownButton options)
        {
            options.DropDownItems.Add(Check("Seguir en la bandeja al cerrar", _settings.CloseToTray, v => _settings.CloseToTray = v));
            options.DropDownItems.Add(Check("Notificaciones", _settings.Notifications, v => _settings.Notifications = v));

            var plan = new ToolStripMenuItem("Actualización programada");
            plan.DropDown.Renderer = Theme.Renderer;
            var time = new ToolStripMenuItem("Hora: " + _settings.ScheduledTime + "…");
            time.Click += delegate { EditSchedule(time); };
            plan.DropDownItems.Add(Check("Actualizar todo cada día", _settings.ScheduledUpdate, v =>
            {
                _settings.ScheduledUpdate = v;
                _settings.ScheduledLastRun = "";
            }));
            plan.DropDownItems.Add(time);
            plan.DropDownItems.Add(Check("Apagar el PC al terminar", _settings.ScheduledShutdown, v => _settings.ScheduledShutdown = v));
            options.DropDownItems.Add(plan);
        }

        private ToolStripMenuItem Check(string text, bool value, Action<bool> set)
        {
            var item = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = value };
            item.CheckedChanged += delegate { set(item.Checked); _settings.Save(); };
            return item;
        }

        /// <summary>Añade al menú contextual lo que depende del juego. Se rehace cada vez que se abre.</summary>
        private void FillGameMenu(ToolStripItemCollection items, Game g)
        {
            var p = _prefs.Get(g.AppId);
            items.Add(new ToolStripMenuItem("Favorito", null, delegate { EditPref(g, x => x.Favorite = !x.Favorite); }) { Checked = p.Favorite });

            var cats = new ToolStripMenuItem("Categorías");
            cats.DropDown.Renderer = Theme.Renderer;
            foreach (string c in _prefs.AllCategories())
            {
                string cat = c;
                bool on = p.Categories.Contains(cat, StringComparer.CurrentCultureIgnoreCase);
                cats.DropDownItems.Add(new ToolStripMenuItem(cat.Replace("&", "&&"), null, delegate
                {
                    EditPref(g, x => { if (on) x.Categories.RemoveAll(n => n.Equals(cat, StringComparison.CurrentCultureIgnoreCase)); else x.Categories.Add(cat); });
                }) { Checked = on });
            }
            if (cats.DropDownItems.Count > 0) cats.DropDownItems.Add(new ToolStripSeparator());
            cats.DropDownItems.Add("Nueva…", null, delegate
            {
                string name = InputDialog.Show(this, "Nueva categoría", "Nombre de la categoría para " + g.Name + ":", "");
                if (string.IsNullOrWhiteSpace(name)) return;
                name = name.Trim();
                string existing = _prefs.AllCategories().FirstOrDefault(c => c.Equals(name, StringComparison.CurrentCultureIgnoreCase)) ?? name;
                EditPref(g, x => { if (!x.Categories.Contains(existing)) x.Categories.Add(existing); });
            });
            items.Add(cats);
            items.Add(new ToolStripMenuItem("Oculto", null, delegate { EditPref(g, x => x.Hidden = !x.Hidden); }) { Checked = p.Hidden });
            items.Add(new ToolStripMenuItem("Opciones de lanzamiento…", null, delegate { EditLaunchOptions(g); }) { Checked = p.LaunchOptions.Length > 0 });
            if (!g.Installed) return;

            items.Add(new ToolStripSeparator());
            var move = new ToolStripMenuItem("Mover a");
            move.DropDown.Renderer = Theme.Renderer;
            foreach (string lib in SteamLibrary.GetLibraryFolders(_steamPath))
            {
                if (lib.Equals(g.LibraryPath, StringComparison.OrdinalIgnoreCase)) continue;
                string dest = lib;
                move.DropDownItems.Add(dest.Replace("&", "&&") + "  (" + FreeSpace(dest) + " libres)", null, delegate { MoveGame(g, dest); });
            }
            if (move.DropDownItems.Count == 0)
                move.DropDownItems.Add(new ToolStripMenuItem("Crea otra biblioteca en Steam → Parámetros → Almacenamiento") { Enabled = false });
            move.Enabled = !_moving && !g.Updating;
            items.Add(move);
            items.Add(new ToolStripMenuItem("Desinstalar…", null, delegate { UninstallGame(g); }) { Enabled = !_moving && !g.Updating });
        }

        private void EditPref(Game g, Action<GamePref> change)
        {
            _prefs.Edit(g.AppId, change);
            RefreshFilters();
            PopulateList();
            Select(g.AppId);
        }

        private void EditLaunchOptions(Game g)
        {
            string v = InputDialog.Show(this, "Opciones de lanzamiento", "Argumentos para " + g.Name + " al jugar desde steamn't (se suman a los que tengas en Steam):",
                _prefs.Get(g.AppId).LaunchOptions);
            if (v == null) return;
            if (v.Contains("%command%"))
            {
                MessageBox.Show(this, "%command% solo funciona en las opciones de Steam. Escribe aquí únicamente los argumentos.",
                    "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            EditPref(g, x => x.LaunchOptions = v.Trim());
        }

        // ---------------- Filtros ----------------

        /// <summary>Los filtros fijos van primero (PassesFilter usa su posición); detrás, las categorías.</summary>
        private void RefreshFilters()
        {
            string current = _filter.SelectedItem as string;
            _fillingFilters = true;
            _filter.Items.Clear();
            _filter.Items.AddRange(Filters);
            foreach (string c in _prefs.AllCategories()) _filter.Items.Add(CategoryPrefix + c);
            int i = current != null ? _filter.Items.IndexOf(current) : 0;
            _filter.SelectedIndex = Math.Max(0, i);
            _fillingFilters = false;
        }

        private bool PassesPrefs(Game g)
        {
            var p = _prefs.Get(g.AppId);
            int i = _filter.SelectedIndex;
            if (i == FilterHidden) return p.Hidden;
            if (p.Hidden) return false;
            if (i == FilterFavorites) return p.Favorite;
            if (i >= Filters.Length)
                return p.Categories.Contains(((string)_filter.SelectedItem).Substring(CategoryPrefix.Length), StringComparer.CurrentCultureIgnoreCase);
            return true;
        }

        // ---------------- Mover y desinstalar ----------------

        internal static string FreeSpace(string path)
        {
            try { return FormatSize(new DriveInfo(Path.GetPathRoot(path)).AvailableFreeSpace); }
            catch (IOException) { return "?"; }
            catch (ArgumentException) { return "?"; }
        }

        private void UninstallGame(Game g)
        {
            if (MessageBox.Show(this, "¿Desinstalar " + g.Name + " (" + FormatSize(g.SizeOnDisk) + ")?\nSe hará a través de Steam.", "steamn't",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                _launcher.Uninstall(g);
                SetStatus("Desinstalando " + g.Name + " con Steam…");
            }
            catch (Exception ex) { ShowError("No se pudo desinstalar", ex); }
        }

        private void MoveGame(Game g, string dest)
        {
            if (_moving) return;
            if (SteamLauncher.IsSteamRunning())
            {
                MessageBox.Show(this, "Steam debe estar cerrado para mover un juego (Opciones → Cerrar Steam).", "steamn't",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, "¿Mover " + g.Name + " (" + FormatSize(g.SizeOnDisk) + ") a " + dest + "?\n\nNo abras Steam hasta que termine.", "steamn't",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _moving = true;
            int last = -1;
            new Thread(() =>
            {
                try
                {
                    GameMover.Move(g, dest, (done, total) =>
                    {
                        int pct = total > 0 ? (int)(done * 100 / total) : 0;
                        if (pct == last) return;
                        last = pct;
                        UI(() => SetStatus("Moviendo " + g.Name + "… " + pct + " %"));
                    });
                    UI(() =>
                    {
                        _moving = false;
                        LoadLibrary(false);
                        SetStatus(g.Name + " movido a " + dest);
                        Notify("Juego movido", g.Name + " está ahora en " + dest, false);
                    });
                }
                catch (Exception ex)
                {
                    UI(() => { _moving = false; LoadLibrary(false); ShowError("No se pudo mover " + g.Name, ex); });
                }
            }) { IsBackground = false, Name = "move" }.Start(); // en primer plano: no se corta a medias al salir
        }

        // ---------------- Cuadrícula ----------------

        private Bitmap LoadPortrait(int appId, Size size)
        {
            string path = Covers.FindPortrait(_steamPath, appId);
            if (path == null)
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (var wc = new WebClient()) path = Covers.DownloadPortrait(appId, wc);
            }
            return string.IsNullOrEmpty(path) ? null : LoadThumb(path, size);
        }

        private void SetGridView(bool on)
        {
            _grid.Visible = on;
            _list.Visible = !on;
            // Al mostrarse por primera vez queda detrás de las barras y se acoplaría por debajo de ellas.
            if (on) _grid.BringToFront(); else _list.BringToFront();
            SyncGrid();
            if (on) _grid.RevealSelected();
            if (on) _grid.Focus(); else _list.Focus();
        }

        private void SyncGrid()
        {
            if (!_settings.GridView) return;
            _grid.SetGames(_list.Items.Cast<ListViewItem>().Select(i => (Game)i.Tag).ToList(), Selected);
        }
    }
}