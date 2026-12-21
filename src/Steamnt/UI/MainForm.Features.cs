using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Steamnt.Launcher;
using Steamnt.Library;
using Steamnt.Updates;

namespace Steamnt.UI
{
    /// <summary>Menús de juego, selección múltiple, cola, novedades, logros, estadísticas, juegos externos, partidas, perfiles, atajo y mando.</summary>
    public sealed partial class MainForm
    {
        private static readonly string[] SortNames = { "Nombre", "Estado", "Propietario", "Tamaño", "Tiempo jugado", "Última partida" };

        private readonly PlayHistory _history = new PlayHistory(DataFile("sessions.json"));
        private readonly ExternalGames _external = new ExternalGames(DataFile("external.json"));
        private readonly SaveBackup _saves = new SaveBackup(DataFile("partidas"));
        private readonly ProfileRunner _profiles = new ProfileRunner(DataFile("profile.json"));
        private readonly Dictionary<int, DateTime> _startedAt = new Dictionary<int, DateTime>();
        private readonly Dictionary<int, List<Achievement>> _achievements = new Dictionary<int, List<Achievement>>();
        private readonly Gamepad _pad = new Gamepad();
        private System.Windows.Forms.Timer _padTimer, _achTimer;
        private QueueForm _queueForm;
        private Action _balloonAction;
        private DateTime _lastSelfCheck = DateTime.MinValue;
        private bool _selfUpdating;

        private static string DataFile(string name) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name); }

        private void SetupFeatures()
        {
            _padTimer = new System.Windows.Forms.Timer { Interval = 50 };
            _padTimer.Tick += delegate { if (_settings.Gamepad && ActiveForm == this) OnPad(_pad.Poll(Environment.TickCount & int.MaxValue)); else _pad.Skip(); };
            _achTimer = new System.Windows.Forms.Timer { Interval = 600 }; // no se consulta al pasar deprisa por la lista
            _achTimer.Tick += delegate { _achTimer.Stop(); LoadAchievements(Selected, null); };
            if (_launcher == null) return;
            _launcher.FindExternal = id => { var e = _external.Items.Find(x => x.Id == id); return e != null ? ExternalGames.ToGame(e) : null; };
            _launcher.BeforeUpdate = BackupSaves;
            _launcher.QueueChanged += () => UI(RefreshQueue);
        }

        /// <summary>Tras mostrar la ventana por primera vez.</summary>
        private void StartFeatures()
        {
            if (_profiles.Active)
            {
                // steamn't se cerró con un perfil puesto: se deshace, salvo que el juego siga abierto.
                var g = _games.FirstOrDefault(x => x.AppId == _profiles.GameId);
                if (g == null || !SteamLauncher.IsRunning(g)) RunQuiet("Deshacer el perfil", _profiles.Restore);
            }
            ImportHistory();
            RefreshQueue();
        }

        private static void RunQuiet(string what, Action a)
        {
            new Thread(() => { try { a(); } catch (Exception ex) { Log.Error(what, ex); } }) { IsBackground = true, Name = what }.Start();
        }

        private void ImportHistory()
        {
            string logs = Path.Combine(_steamPath, "logs");
            RunQuiet("Historial", () => _history.Import(Path.Combine(logs, "content_log.previous.txt"), Path.Combine(logs, "content_log.txt")));
        }

        // ---------------- Selección ----------------

        private List<Game> SelectedGames { get { return _list.SelectedItems.Cast<ListViewItem>().Select(i => (Game)i.Tag).ToList(); } }

        /// <summary>Selecciona estos juegos. Si ninguno está a la vista, no cambia nada.</summary>
        private void SetSelection(ICollection<int> ids, int focus)
        {
            var items = _list.Items.Cast<ListViewItem>().ToList();
            if (!items.Any(i => ids.Contains(((Game)i.Tag).AppId))) return;
            _list.BeginUpdate();
            foreach (var item in items)
            {
                int id = ((Game)item.Tag).AppId;
                bool on = ids.Contains(id);
                if (item.Selected != on) item.Selected = on;
                if (id != focus) continue;
                item.Focused = true;
                item.EnsureVisible();
            }
            _list.EndUpdate();
        }

        private void MoveSelection(Keys key)
        {
            if (_grid.Visible) { _grid.Navigate(key, false); return; }
            if (_list.Items.Count == 0) return;
            int i = Selected != null ? _list.Items.Cast<ListViewItem>().ToList().FindIndex(x => x.Tag == Selected) : 0;
            i += key == Keys.Up ? -1 : key == Keys.Down ? 1 : key == Keys.Left ? -8 : 8;
            Select(((Game)_list.Items[Math.Max(0, Math.Min(_list.Items.Count - 1, i))].Tag).AppId);
        }

        // ---------------- Orden ----------------

        private void SortBy(int column)
        {
            if (column == _sortColumn) _sortDesc = !_sortDesc;
            else
            {
                _sortColumn = column;
                _sortDesc = column == ColSize || column == ColPlaytime || column == ColLastPlayed;
            }
            _settings.SortColumn = _sortColumn;
            _settings.SortDescending = _sortDesc;
            _settings.Save();
            _list.ListViewItemSorter = new GameComparer(_sortColumn, _sortDesc);
            _list.Invalidate(); // redibuja la flecha de la cabecera
            SyncGrid();
            RefreshSort();
        }

        private ToolStripDropDownButton MakeSortButton()
        {
            var b = new ToolStripDropDownButton { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Repite la opción para invertir el orden" };
            b.DropDown.Renderer = Theme.Renderer;
            for (int i = 0; i < SortNames.Length; i++)
            {
                int column = i;
                b.DropDownItems.Add(SortNames[i], null, delegate { SortBy(column); });
            }
            return b;
        }

        private void RefreshSort()
        {
            _sortButton.Text = SortNames[_sortColumn] + (_sortDesc ? "  ↓" : "  ↑");
            for (int i = 0; i < SortNames.Length; i++) ((ToolStripMenuItem)_sortButton.DropDownItems[i]).Checked = i == _sortColumn;
        }

        // ---------------- Menús ----------------

        private void FillOptions(ToolStripDropDownButton options)
        {
            var items = options.DropDownItems;
            items.Add("Ajustes…", null, delegate { OpenSettings(); });
            items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem("Refrescar biblioteca", null, delegate { LoadLibrary(true); }, Keys.F5));
            items.Add("Buscar actualizaciones", null, delegate { CheckUpdates(true); });
            items.Add("Cola de actualizaciones…", null, delegate { OpenQueue(); });
            items.Add(new ToolStripSeparator());
            items.Add("Estadísticas…", null, delegate { OpenStats(); });
            items.Add("Limpieza de disco…", null, delegate { OpenCleanup(); });
            var add = new ToolStripMenuItem("Añadir juegos de fuera de Steam");
            add.DropDown.Renderer = Theme.Renderer;
            add.DropDownItems.Add("Buscar los de Epic y GOG", null, delegate { ImportStores(); });
            add.DropDownItems.Add("Elegir un programa (.exe)…", null, delegate { AddExternal(); });
            items.Add(add);
            items.Add(new ToolStripSeparator());
            items.Add("Cerrar Steam", null, delegate { CloseSteam(); });
            var more = new ToolStripMenuItem("Archivos y versión");
            more.DropDown.Renderer = Theme.Renderer;
            more.DropDownItems.Add(new ToolStripMenuItem("steamn't " + SelfUpdate.Current.ToString(3)) { Enabled = false });
            more.DropDownItems.Add("Buscar versión nueva de steamn't", null, delegate { CheckSelf(true); });
            if (!Installer.IsInstalled) more.DropDownItems.Add("Instalar en este equipo…", null, delegate { InstallSelf(); });
            more.DropDownItems.Add(new ToolStripSeparator());
            more.DropDownItems.Add("Abrir carpeta de Steam", null, delegate { if (_steamPath != null) Explore(_steamPath); });
            more.DropDownItems.Add("Editar steamnt.ini…", null, delegate { EditIni(); });
            more.DropDownItems.Add("Ver registro de errores", null, delegate
            {
                if (File.Exists(Log.FilePath)) System.Diagnostics.Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
                else SetStatus("El registro está vacío.");
            });
            items.Add(more);
            items.Add(new ToolStripSeparator());
            items.Add("Salir", null, delegate { ExitApp(); });
        }

        /// <summary>El menú contextual se rehace cada vez, según lo seleccionado.</summary>
        private void FillContext(ToolStripItemCollection items)
        {
            while (items.Count > 0) items[0].Dispose();
            var games = SelectedGames;
            if (games.Count == 0) return;
            if (games.Count > 1) { FillManyMenu(items, games); return; }

            var g = games[0];
            var p = _prefs.Get(g.AppId);
            items.Add(new ToolStripMenuItem(g.Installed ? "Jugar" : "Instalar", null, delegate { Play(); }) { Enabled = !g.Updating });
            if (g.IsSteam) items.Add(new ToolStripMenuItem("Actualizar", null, delegate { UpdateSelected(); }) { Enabled = g.Installed && !g.Updating });
            items.Add(new ToolStripMenuItem("Abrir carpeta", null, delegate { OpenFolder(); }) { Enabled = g.Installed });
            if (g.IsSteam)
            {
                items.Add(new ToolStripSeparator());
                items.Add("Novedades y parches…", null, delegate { OpenNews(g); });
                items.Add(new ToolStripMenuItem("Logros…", null, delegate { OpenAchievements(g); }) { Enabled = HasWebCredentials && _account != null });
                items.Add("Página de la tienda", null, delegate { OpenStorePage(); });
            }
            items.Add(new ToolStripSeparator());
            FillOrganize(items, games);
            items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem("Opciones de lanzamiento…", null, delegate { EditLaunchOptions(g); }) { Checked = p.LaunchOptions.Length > 0 });
            items.Add(new ToolStripMenuItem("Perfil al jugar…", null, delegate { EditProfile(g); }) { Checked = p.Profile != null && !p.Profile.IsEmpty });
            items.Add(new ToolStripMenuItem("Copias de partidas…", null, delegate { OpenSaves(g); }) { Checked = p.SaveFolders.Count > 0 });
            if (!g.IsSteam)
            {
                items.Add(new ToolStripSeparator());
                items.Add("Quitar de steamn't", null, delegate { RemoveExternal(g); });
                return;
            }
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
            items.Add("Actualizar con SteamCMD…", null, delegate { UpdateWithSteamCmd(); });
            items.Add(new ToolStripMenuItem("Desinstalar…", null, delegate { UninstallGame(g); }) { Enabled = !_moving && !g.Updating });
        }

        private void FillManyMenu(ToolStripItemCollection items, List<Game> games)
        {
            items.Add(new ToolStripMenuItem(games.Count + " juegos seleccionados") { Enabled = false });
            int n = games.Count(CanUpdate);
            items.Add(new ToolStripMenuItem("Actualizar (" + n + ")", null, delegate { UpdateSelected(); }) { Enabled = n > 0 });
            items.Add(new ToolStripSeparator());
            FillOrganize(items, games);
        }

        /// <summary>Favorito, categorías y oculto, para uno o varios. Si no lo tienen todos, se pone a todos.</summary>
        private void FillOrganize(ToolStripItemCollection items, List<Game> games)
        {
            var prefs = games.Select(g => _prefs.Get(g.AppId)).ToList();
            bool fav = prefs.All(p => p.Favorite), hidden = prefs.All(p => p.Hidden);
            items.Add(new ToolStripMenuItem("Favorito", null, delegate { EditPrefs(games, x => x.Favorite = !fav); }) { Checked = fav });

            var cats = new ToolStripMenuItem("Categorías");
            cats.DropDown.Renderer = Theme.Renderer;
            foreach (string c in _prefs.AllCategories())
            {
                string cat = c;
                bool on = prefs.All(p => p.Categories.Contains(cat, StringComparer.CurrentCultureIgnoreCase));
                cats.DropDownItems.Add(new ToolStripMenuItem(cat.Replace("&", "&&"), null, delegate
                {
                    EditPrefs(games, x =>
                    {
                        x.Categories.RemoveAll(n => n.Equals(cat, StringComparison.CurrentCultureIgnoreCase));
                        if (!on) x.Categories.Add(cat);
                    });
                }) { Checked = on });
            }
            if (cats.DropDownItems.Count > 0) cats.DropDownItems.Add(new ToolStripSeparator());
            cats.DropDownItems.Add("Nueva…", null, delegate
            {
                string name = InputDialog.Show(this, "Nueva categoría", "Nombre de la categoría para " + (games.Count == 1 ? games[0].Name : games.Count + " juegos") + ":", "");
                if (string.IsNullOrWhiteSpace(name)) return;
                name = name.Trim();
                string existing = _prefs.AllCategories().FirstOrDefault(c => c.Equals(name, StringComparison.CurrentCultureIgnoreCase)) ?? name;
                EditPrefs(games, x => { if (!x.Categories.Contains(existing)) x.Categories.Add(existing); });
            });
            items.Add(cats);
            items.Add(new ToolStripMenuItem("Oculto", null, delegate { EditPrefs(games, x => x.Hidden = !hidden); }) { Checked = hidden });
        }

        private void EditPrefs(List<Game> games, Action<GamePref> change)
        {
            foreach (var g in games) _prefs.Edit(g.AppId, change);
            RefreshFilters();
            PopulateList();
        }

        private void FillTrayGames(ContextMenuStrip menu, ToolStripItem before)
        {
            while (menu.Items[1] != before) menu.Items[1].Dispose(); // la primera es «Abrir steamn't»
            var ready = _games.Where(g => g.Installed && !_prefs.Get(g.AppId).Hidden).ToList();
            var recent = ready.Where(g => g.LastPlayed.HasValue).OrderByDescending(g => g.LastPlayed).Take(5).ToList();
            var fav = ready.Where(g => _prefs.Get(g.AppId).Favorite && !recent.Contains(g)).OrderBy(g => g.Name).Take(10).ToList();
            int at = 1;
            foreach (var group in new[] { recent, fav })
            {
                if (group.Count == 0) continue;
                menu.Items.Insert(at++, new ToolStripSeparator());
                foreach (var x in group)
                {
                    var g = x;
                    menu.Items.Insert(at++, new ToolStripMenuItem((_prefs.Get(g.AppId).Favorite ? "★ " : "") + g.Name.Replace("&", "&&"), null, delegate { PlayGame(g); }) { Enabled = !g.Updating });
                }
            }
        }

        // ---------------- Ventanas ----------------

        private void OpenSettings()
        {
            using (var f = new SettingsForm(_settings, ConfigureAccount, RegisterHotkey)) f.ShowDialog(this);
            RegisterHotkey();
        }

        private void OpenQueue()
        {
            if (_launcher == null) return;
            if (_queueForm == null || _queueForm.IsDisposed) _queueForm = new QueueForm(_launcher, NameOf);
            _queueForm.Reload(_live);
            if (_queueForm.Visible) _queueForm.Activate(); else _queueForm.Show(this);
        }

        private string NameOf(int id)
        {
            var g = _games.FirstOrDefault(x => x.AppId == id);
            return g != null ? g.Name : "App " + id;
        }

        private void RefreshQueue()
        {
            var q = _launcher.GetQueue();
            int n = q.Waiting.Select(g => g.AppId).Concat(q.Paused.Select(g => g.AppId)).Concat(_live.Keys)
                .Concat(q.Current != null ? new[] { q.Current.AppId } : new int[0]).Distinct().Count();
            bool paused = q.Paused.Count > 0 && q.Current == null && _live.Count == 0;
            _queueButton.Text = (paused ? "En pausa (" : "Cola (") + n + ")";
            _queueButton.Visible = n > 0;
            if (_queueForm != null && !_queueForm.IsDisposed) _queueForm.Reload(_live);
        }

        private void OpenNews(Game g) { new NewsForm(g).Show(this); }

        private void OpenStats()
        {
            if (_steamPath == null) return;
            string logs = Path.Combine(_steamPath, "logs");
            _history.Import(Path.Combine(logs, "content_log.previous.txt"), Path.Combine(logs, "content_log.txt"));
            using (var f = new StatsForm(_history, _games, DateTime.Now)) f.ShowDialog(this);
        }

        private void OpenCleanup()
        {
            if (_steamPath == null) return;
            using (var f = new CleanupForm(_steamPath, _installed, NameOf, UninstallGame)) f.ShowDialog(this);
            UpdateMemoryLabel();
        }

        private void OpenSaves(Game g)
        {
            UseWaitCursor = true;
            var found = SaveBackup.Suggest(_steamPath, _account != null ? _account.AccountId : 0, g.AppId, g.Name);
            UseWaitCursor = false;
            using (var f = new SavesForm(g, _saves, _prefs, found)) f.ShowDialog(this);
        }

        private void BackupSaves(Game g)
        {
            var folders = _prefs.Get(g.AppId).SaveFolders.ToList();
            if (folders.Count == 0) return;
            UI(() => SetStatus("Copiando las partidas de " + g.Name + "…"));
            try { _saves.Create(g.AppId, folders, "(antes de actualizar)"); }
            finally { UI(() => SetStatus("Actualizando " + g.Name + "…")); }
        }

        private void EditProfile(Game g)
        {
            using (var f = new ProfileForm(g, _prefs.Get(g.AppId).Profile))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                var p = f.Result;
                _prefs.Edit(g.AppId, x => x.Profile = p.IsEmpty ? null : p);
            }
        }

        // ---------------- Jugar ----------------

        private void PlayGame(Game g)
        {
            if (g == null || _launcher == null) return;
            var profile = _prefs.Get(g.AppId).Profile;
            if (!g.Installed || profile == null || profile.IsEmpty) { Start(g); return; }
            if (SteamLauncher.IsRunning(g)) { SetStatus(g.Name + " ya está abierto."); return; }
            SetStatus("Preparando el PC para " + g.Name + "…");
            new Thread(() =>
            {
                // Cerrar programas puede tardar unos segundos.
                try { _profiles.Apply(g.AppId, profile); }
                catch (Exception ex) { Log.Error("Aplicar el perfil de " + g.Name, ex); }
                UI(() => { if (!Start(g)) RunQuiet("Deshacer el perfil", _profiles.Restore); });
            }) { IsBackground = true, Name = "profile" }.Start();
        }

        private bool Start(Game g)
        {
            try
            {
                if (!g.Installed)
                {
                    _launcher.Install(g);
                    SetStatus("Abriendo la instalación de " + g.Name + " en Steam…");
                    return true;
                }
                string options = _prefs.Get(g.AppId).LaunchOptions;
                if (g.IsSteam) _launcher.Launch(g, options); else _launcher.LaunchExternal(g, options);
                SetStatus("Lanzando " + g.Name + "…");
                if (_settings.MinimizeOnPlay && Visible)
                {
                    _minimizedForGame = true;
                    WindowState = FormWindowState.Minimized;
                }
                return true;
            }
            catch (Exception ex)
            {
                ShowError("No se pudo lanzar el juego", ex);
                return false;
            }
        }

        private void OnGameStarted(Game g)
        {
            _startedAt[g.AppId] = DateTime.Now;
            SetStatus("Jugando a " + g.Name);
        }

        private void OnGameEnded(Game g, bool detected)
        {
            if (_profiles.Active && _profiles.GameId == g.AppId) RunQuiet("Deshacer el perfil", _profiles.Restore);
            DateTime start;
            bool known = _startedAt.TryGetValue(g.AppId, out start);
            _startedAt.Remove(g.AppId);
            _achievements.Remove(g.AppId); // puede haber logros nuevos
            if (!detected) return;
            if (g.IsSteam) ImportHistory();
            else if (known)
            {
                _external.Played(g.AppId, start, DateTime.Now);
                _history.Add(g.AppId, start, DateTime.Now);
            }
        }

        // ---------------- Juegos externos ----------------

        private void AddExternal()
        {
            string exe;
            using (var d = new OpenFileDialog { Title = "Elige el ejecutable del juego", Filter = "Programas (*.exe)|*.exe", CheckFileExists = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                exe = d.FileName;
            }
            string name = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductName;
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(exe);
            name = InputDialog.Show(this, "Añadir juego", "Nombre del juego:", name.Trim());
            if (string.IsNullOrWhiteSpace(name)) return;
            var g = _external.AddExe(exe, name.Trim());
            if (g == null) { SetStatus("Ese juego ya estaba añadido."); return; }
            Rebuild();
            Select(g.Id);
            SetStatus(g.Name + " añadido.");
        }

        private void ImportStores()
        {
            var found = _external.ImportStores();
            if (found.Count > 0) Rebuild();
            SetStatus(found.Count == 0 ? "No hay juegos nuevos de Epic o GOG." : "Añadidos: " + string.Join(", ", found.Select(g => g.Name)));
        }

        private void RemoveExternal(Game g)
        {
            if (MessageBox.Show(this, "¿Quitar " + g.Name + " de steamn't?\nEl juego no se desinstala.", "steamn't", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _external.Remove(g.AppId);
            _prefs.Remove(g.AppId);
            RefreshFilters();
            Rebuild();
        }

        /// <summary>Miniatura para juegos sin portada: su icono sobre fondo liso.</summary>
        private static Bitmap IconThumb(string exe, Size size)
        {
            var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Theme.SurfaceAlt);
                if (!File.Exists(exe)) return bmp;
                using (var icon = Icon.ExtractAssociatedIcon(exe))
                    if (icon != null) g.DrawIcon(icon, (size.Width - icon.Width) / 2, (size.Height - icon.Height) / 2);
            }
            return bmp;
        }

        // ---------------- Logros ----------------

        private void ShowAchievements(Game g)
        {
            List<Achievement> list;
            _details.Extra = g != null && _achievements.TryGetValue(g.AppId, out list) && list.Count > 0
                ? "Logros " + list.Count(a => a.Done) + "/" + list.Count : null;
            _details.Invalidate();
        }

        /// <summary>Consulta los logros una vez por juego y sesión; con then, avisa también de los fallos.</summary>
        private void LoadAchievements(Game g, Action<List<Achievement>> then)
        {
            if (g == null || !g.IsSteam || _account == null || !HasWebCredentials) return;
            List<Achievement> known;
            if (_achievements.TryGetValue(g.AppId, out known) && (then == null || known.Count > 0))
            {
                if (then != null) then(known);
                return;
            }
            string key = _settings.WebApiKey, token = _settings.WebAccessToken;
            long id = _account.SteamId64;
            new Thread(() =>
            {
                var list = new List<Achievement>();
                Exception error = null;
                try { list = SteamWeb.Achievements(g.AppId, id, key, token); }
                catch (Exception ex) { error = ex; }
                UI(() =>
                {
                    if (error != null) Log.Info("Logros de " + g.Name + ": " + error.GetType().Name);
                    _achievements[g.AppId] = list; // también si falla: no se insiste al pasar por la lista
                    if (Selected != null && Selected.AppId == g.AppId) ShowAchievements(g);
                    if (then == null) return;
                    if (error != null) SetStatus("Logros: " + DescribeWebError(error)); else then(list);
                });
            }) { IsBackground = true, Name = "achievements" }.Start();
        }

        private void OpenAchievements(Game g)
        {
            LoadAchievements(g, list =>
            {
                if (list.Count == 0) SetStatus(g.Name + " no tiene logros.");
                else new AchievementsForm(g, list).Show(this);
            });
        }

        // ---------------- Atajo global y mando ----------------

        private void RegisterHotkey()
        {
            if (!IsHandleCreated || HotKey.Register(Handle, _settings.Hotkey)) return;
            SetStatus("El atajo " + _settings.Hotkey + " lo está usando otro programa.");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == HotKey.Message)
            {
                ShowFromTray();
                _search.Focus();
                _search.SelectAll();
            }
            base.WndProc(ref m);
        }

        protected override void OnActivated(EventArgs e) { base.OnActivated(e); _pad.Skip(); _padTimer.Start(); }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); _padTimer.Stop(); }

        private void OnPad(PadButton b)
        {
            if (b == PadButton.None) return;
            if ((b & PadButton.Up) != 0) MoveSelection(Keys.Up);
            else if ((b & PadButton.Down) != 0) MoveSelection(Keys.Down);
            else if ((b & PadButton.Left) != 0) MoveSelection(Keys.Left);
            else if ((b & PadButton.Right) != 0) MoveSelection(Keys.Right);

            if ((b & PadButton.A) != 0) MainAction();
            else if ((b & PadButton.X) != 0) UpdateSelected();
            else if ((b & PadButton.Y) != 0 && Selected != null)
            {
                bool on = !_prefs.Get(Selected.AppId).Favorite;
                EditPrefs(SelectedGames, x => x.Favorite = on);
            }
            else if ((b & PadButton.Start) != 0) _gridButton.Checked = !_gridButton.Checked;
            else if ((b & (PadButton.LB | PadButton.RB)) != 0)
            {
                int n = _filter.Items.Count;
                _filter.SelectedIndex = (_filter.SelectedIndex + ((b & PadButton.RB) != 0 ? 1 : n - 1)) % n;
            }
        }

        // ---------------- Instalar y actualizar steamn't ----------------

        private void InstallSelf()
        {
            if (Busy()) return;
            if (MessageBox.Show(this, "Se copiará steamn't y tus datos a\n" + Installer.DefaultDir + "\ny se crearán accesos directos en el menú Inicio y el escritorio. No necesita permisos de administrador.\n\n¿Instalar?",
                "Instalar steamn't", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                if (_launcher != null) _launcher.SaveNow();
                RestartWith(Installer.Install());
            }
            catch (Exception ex) { ShowError("No se pudo instalar", ex); }
        }

        private bool Busy()
        {
            bool busy = _moving || _selfUpdating || (_launcher != null && (_launcher.HasPendingWork || _launcher.IsPlaying));
            if (busy) SetStatus("Espera a que termine lo que está en marcha.");
            return busy;
        }

        private void RestartWith(string exe)
        {
            SelfUpdate.Restart(exe);
            _exiting = true;
            Close();
        }

        private void CheckSelf(bool manual)
        {
            if (_selfUpdating) return;
            _lastSelfCheck = DateTime.Now;
            new Thread(() =>
            {
                Release r = null;
                Exception error = null;
                try { r = SelfUpdate.Check(); }
                catch (Exception ex) { error = ex; }
                UI(() =>
                {
                    if (error != null) { Log.Info("Buscar versión nueva: " + error.Message); if (manual) SetStatus("No se pudo consultar GitHub: " + error.Message); }
                    else if (r == null) { if (manual) SetStatus("No hay versiones publicadas a las que se pueda acceder."); }
                    else if (!SelfUpdate.IsNewer(r)) { if (manual) SetStatus("steamn't está al día."); }
                    else if (manual) OfferSelf(r);
                    else if (_notified.Add("self:" + r.Version))
                        Notify("Hay una versión nueva de steamn't", "Versión " + r.Version + ". Pulsa aquí para instalarla.", false, () => { ShowFromTray(); OfferSelf(r); });
                });
            }) { IsBackground = true, Name = "self-check" }.Start();
        }

        private void OfferSelf(Release r)
        {
            if (Busy()) return;
            string notes = r.Notes.Length > 600 ? r.Notes.Substring(0, 600) + "…" : r.Notes;
            if (MessageBox.Show(this, "¿Actualizar steamn't a la versión " + r.Version + "?\n\n" + notes, "steamn't", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _selfUpdating = true;
            SetStatus("Descargando steamn't " + r.Version + "…");
            string exe = Application.ExecutablePath;
            new Thread(() =>
            {
                Exception error = null;
                try { SelfUpdate.Install(r, exe); }
                catch (Exception ex) { error = ex; }
                UI(() =>
                {
                    _selfUpdating = false;
                    if (error != null) { ShowError("No se pudo actualizar steamn't", error); return; }
                    if (_launcher != null) _launcher.SaveNow();
                    RestartWith(exe);
                });
            }) { IsBackground = true, Name = "self-update" }.Start();
        }
    }
}
