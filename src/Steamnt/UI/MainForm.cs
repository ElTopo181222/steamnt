using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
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
    public sealed partial class MainForm : Form
    {
        private const int ColName = 0, ColStatus = 1, ColOwner = 2, ColSize = 3, ColPlaytime = 4, ColLastPlayed = 5;
        private const string StoreUrl = "https://store.steampowered.com/";
        private const string FriendsUrl = "https://steamcommunity.com/my/friends/";

        private static readonly string[] Filters = { "Todos", "Instalados", "No instalados", "Míos", "Familia", "Por actualizar", "★ Favoritos", "Ocultos" };
        private const int FilterFavorites = 6, FilterHidden = 7;

        private readonly Settings _settings;
        private readonly string _steamPath;
        private readonly SteamLauncher _launcher;
        private readonly SteamAccount _account;

        private List<Game> _installed = new List<Game>();
        private List<LibraryEntry> _library = new List<LibraryEntry>();
        private List<Game> _games = new List<Game>();
        private readonly Dictionary<int, Bitmap> _thumbs = new Dictionary<int, Bitmap>();

        private readonly ListView _list;
        private readonly ImageList _rowSizer;
        private readonly DetailsPanel _details;
        private readonly ToolStripTextBox _search;
        private readonly ToolStripComboBox _filter;
        private readonly ToolStripMenuItem _playMenu;
        private readonly ToolStripButton _updateAll;
        private bool _requestingUpdate;
        private readonly ToolStripStatusLabel _status;
        private readonly ToolStripStatusLabel _mem;
        private readonly System.Windows.Forms.Timer _memTimer;
        private readonly System.Windows.Forms.Timer _rescanTimer;
        private readonly System.Windows.Forms.Timer _detailsTimer;
        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private readonly Size _thumb;

        private int _sortColumn = ColLastPlayed;
        private bool _sortDesc = true;
        private int _hover = -1;
        private bool _fitting;
        private bool _minimizedForGame;
        private bool _fetching;
        private bool _coversRunning;
        private string _libraryNote;

        public MainForm()
        {
            _settings = Settings.Load();
            _steamPath = SteamLocator.FindSteamPath();
            _launcher = _steamPath != null ? new SteamLauncher(_steamPath, _settings) : null;
            try { _account = _steamPath != null ? SteamAccount.Read(_steamPath) : null; } catch { _account = null; }

            Text = "steamn't";
            Font = Theme.Ui;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            ClientSize = new Size(1120, 680);
            MinimumSize = new Size(760, 420);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            float scale;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            _thumb = new Size((int)(112 * scale), (int)(42 * scale));

            // La altura de fila de un ListView la marca su ImageList: una imagen 1 px de ancho basta.
            _rowSizer = new ImageList { ImageSize = new Size(1, _thumb.Height + (int)(14 * scale)) };

            // --- Cabecera con el juego seleccionado ---
            _details = new DetailsPanel { Dock = DockStyle.Top, Height = (int)(150 * scale) };
            _details.Play.Click += delegate { MainAction(); };
            _details.Folder.Click += delegate { OpenFolder(); };
            _details.StorePage.Click += delegate { OpenStorePage(); };
            _details.UpdateGame.Click += delegate { UpdateSelected(); };
            _details.More.Click += delegate { _list.ContextMenuStrip.Show(_details.More, 0, _details.More.Height); };

            // --- Lista de juegos (dibujada a mano) ---
            _list = new BufferedListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                OwnerDraw = true,
                SmallImageList = _rowSizer,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Bg,
                ForeColor = Theme.Text,
                HeaderStyle = ColumnHeaderStyle.Clickable,
            };
            _list.Columns.Add("Juego", 360);
            _list.Columns.Add("Estado", 160);
            _list.Columns.Add("Propietario", 150);
            _list.Columns.Add("Tamaño", 90, HorizontalAlignment.Right);
            _list.Columns.Add("Jugado", 90, HorizontalAlignment.Right);
            _list.Columns.Add("Última partida", 140);
            _list.DrawColumnHeader += DrawHeader;
            _list.DrawItem += (s, e) => { e.DrawDefault = false; };
            _list.DrawSubItem += DrawCell;
            _list.MouseMove += (s, e) => { var hit = _list.HitTest(e.Location); SetHover(hit.Item != null ? hit.Item.Index : -1); };
            _list.MouseLeave += delegate { SetHover(-1); };
            _list.DoubleClick += delegate { MainAction(); };
            _list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { MainAction(); e.Handled = true; } };
            _list.ColumnClick += OnColumnClick;
            _list.SelectedIndexChanged += delegate { _detailsTimer.Stop(); _detailsTimer.Start(); };
            _list.Resize += delegate { FitColumns(); };
            _list.ColumnWidthChanged += delegate { FitColumns(); };
            _list.HandleCreated += delegate { Theme.DarkScrollbars(_list); };

            var ctx = new ContextMenuStrip { Renderer = Theme.Renderer, Font = Theme.Ui };
            _playMenu = new ToolStripMenuItem("Jugar", null, delegate { Play(); });
            var folderMenu = new ToolStripMenuItem("Abrir carpeta", null, delegate { OpenFolder(); });
            var updateMenu = new ToolStripMenuItem("Actualizar", null, delegate { UpdateSelected(); });
            var cmdMenu = new ToolStripMenuItem("Actualizar con SteamCMD…", null, delegate { UpdateWithSteamCmd(); });
            ctx.Items.Add(_playMenu);
            ctx.Items.Add(updateMenu);
            ctx.Items.Add(folderMenu);
            ctx.Items.Add("Página de la tienda", null, delegate { OpenStorePage(); });
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add(cmdMenu);
            ctx.Items.Add(new ToolStripSeparator());
            int fixedItems = ctx.Items.Count;
            ctx.Opening += (s, e) =>
            {
                var g = Selected;
                if (g == null) { e.Cancel = true; return; }
                _playMenu.Text = g.Installed ? "Jugar" : "Instalar";
                folderMenu.Enabled = cmdMenu.Enabled = g.Installed;
                updateMenu.Enabled = g.Installed && !g.Updating;
                while (ctx.Items.Count > fixedItems) ctx.Items[fixedItems].Dispose();
                FillGameMenu(ctx.Items, g);
            };
            _list.ContextMenuStrip = ctx;

            _grid = new GameGrid(scale, LoadPortrait) { Dock = DockStyle.Fill, Visible = false, ContextMenuStrip = ctx };
            _grid.IsFavorite = g => _prefs.Get(g.AppId).Favorite;
            _grid.Fallback = id => { Bitmap t; return _thumbs.TryGetValue(id, out t) ? t : null; };
            _grid.SelectionChanged += g => Select(g.AppId);
            _grid.Activated += MainAction;
            _grid.HandleCreated += delegate { Theme.DarkScrollbars(_grid); };

            // --- Barra de herramientas ---
            var tools = new ToolStrip
            {
                Renderer = Theme.Renderer,
                GripStyle = ToolStripGripStyle.Hidden,
                Padding = new Padding((int)(16 * scale), (int)(6 * scale), (int)(16 * scale), (int)(6 * scale)),
                Font = Theme.Ui,
                BackColor = Theme.Surface,
            };
            _filter = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = (int)(130 * scale) };
            _filter.ComboBox.FlatStyle = FlatStyle.Flat;
            _filter.ComboBox.BackColor = Theme.SurfaceAlt;
            _filter.ComboBox.ForeColor = Theme.Text;
            RefreshFilters();
            _filter.SelectedIndexChanged += delegate { if (!_fillingFilters) PopulateList(); };

            _search = new ToolStripTextBox { AutoSize = false, Width = (int)(260 * scale), BorderStyle = BorderStyle.FixedSingle };
            _search.TextBox.BackColor = Theme.SurfaceAlt;
            _search.TextBox.ForeColor = Theme.Text;
            _search.TextChanged += delegate { PopulateList(); };
            _search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Down) { FocusGames(); e.Handled = true; } };

            tools.Items.Add(new ToolStripLabel("Mostrar") { ForeColor = Theme.Muted });
            tools.Items.Add(_filter);
            tools.Items.Add(new ToolStripSeparator());
            tools.Items.Add(_search);
            _updateAll = new ToolStripButton { DisplayStyle = ToolStripItemDisplayStyle.Text, ForeColor = Theme.Amber, Visible = false };
            _updateAll.Click += delegate { UpdateGames(Pending()); };
            var gridButton = new ToolStripButton("Cuadrícula") { CheckOnClick = true, Checked = _settings.GridView, DisplayStyle = ToolStripItemDisplayStyle.Text };
            gridButton.CheckedChanged += delegate { _settings.GridView = gridButton.Checked; _settings.Save(); SetGridView(gridButton.Checked); };
            tools.Items.Add(gridButton);
            tools.Items.Add(_updateAll);

            var options = new ToolStripDropDownButton("⚙  Opciones") { Alignment = ToolStripItemAlignment.Right };
            // (las acciones web están en la barra superior)
            options.DropDown.Renderer = Theme.Renderer;
            options.DropDownItems.Add(new ToolStripMenuItem("Refrescar biblioteca", null, delegate { LoadLibrary(true); }, Keys.F5));
            options.DropDownItems.Add("Buscar actualizaciones", null, delegate { CheckUpdates(true); });
            options.DropDownItems.Add("Biblioteca completa (Web API)…", null, delegate { ConfigureAccount(); });
            options.DropDownItems.Add(new ToolStripSeparator());
            var closeOpt = new ToolStripMenuItem("Cerrar Steam al salir del juego") { CheckOnClick = true, Checked = _settings.CloseSteamOnGameExit };
            closeOpt.CheckedChanged += delegate { _settings.CloseSteamOnGameExit = closeOpt.Checked; _settings.Save(); };
            var closeUpdOpt = new ToolStripMenuItem("Cerrar Steam al terminar de actualizar") { CheckOnClick = true, Checked = _settings.CloseSteamOnUpdateFinished };
            closeUpdOpt.CheckedChanged += delegate { _settings.CloseSteamOnUpdateFinished = closeUpdOpt.Checked; _settings.Save(); };
            var minOpt = new ToolStripMenuItem("Minimizar steamn't al jugar") { CheckOnClick = true, Checked = _settings.MinimizeOnPlay };
            minOpt.CheckedChanged += delegate { _settings.MinimizeOnPlay = minOpt.Checked; _settings.Save(); };
            var startOpt = new ToolStripMenuItem("Iniciar con Windows") { CheckOnClick = true };
            try { startOpt.Checked = Startup.IsEnabled; } catch (Exception ex) { Log.Error("Inicio con Windows", ex); }
            startOpt.CheckedChanged += delegate
            {
                try { Startup.Set(startOpt.Checked); }
                catch (Exception ex) { ShowError("No se pudo cambiar el inicio con Windows", ex); }
            };
            options.DropDownItems.Add(startOpt);
            options.DropDownItems.Add(closeOpt);
            options.DropDownItems.Add(closeUpdOpt);
            options.DropDownItems.Add(minOpt);
            AddExtraOptions(options);
            options.DropDownItems.Add(new ToolStripSeparator());
            options.DropDownItems.Add("Cerrar Steam", null, delegate { CloseSteam(); });
            options.DropDownItems.Add("Abrir carpeta de Steam", null, delegate { if (_steamPath != null) Explore(_steamPath); });
            options.DropDownItems.Add("Editar steamnt.ini…", null, delegate { EditIni(); });
            options.DropDownItems.Add("Ver registro de errores", null, delegate
            {
                if (File.Exists(Log.FilePath)) Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
                else SetStatus("El registro está vacío.");
            });
            options.DropDownItems.Add(new ToolStripSeparator());
            options.DropDownItems.Add("Salir", null, delegate { ExitApp(); });

            tools.Items.Add(options);

            // --- Barra superior con accesos web ---
            var nav = new NavBar { Dock = DockStyle.Top, Height = (int)(52 * scale) };
            nav.Store.Click += delegate { Shell(StoreUrl); };
            nav.Friends.Click += delegate { Shell(FriendsUrl); };

            // --- Barra de estado ---
            var statusStrip = new StatusStrip { Renderer = Theme.Renderer, SizingGrip = false, BackColor = Theme.Bg, Font = Theme.Small };
            _status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted };
            _mem = new ToolStripStatusLabel { ForeColor = Theme.Muted };
            statusStrip.Items.Add(_status);
            statusStrip.Items.Add(_mem);

            // Orden de acoplado: Fill primero; de los Top, el último añadido queda arriba.
            Controls.Add(_list);
            Controls.Add(_grid);
            Controls.Add(tools);
            Controls.Add(_details);
            Controls.Add(nav);
            Controls.Add(statusStrip);

            _memTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _memTimer.Tick += delegate { UpdateMemoryLabel(); };

            // Re-escaneo diferido cuando Steam instala/desinstala algo.
            _rescanTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            _rescanTimer.Tick += delegate { _rescanTimer.Stop(); LoadLibrary(false); };

            // Evita cargar imágenes de fondo al recorrer la lista con el teclado.
            _detailsTimer = new System.Windows.Forms.Timer { Interval = 90 };
            _detailsTimer.Tick += delegate { _detailsTimer.Stop(); UpdateDetails(); };

            if (_launcher != null)
            {
                _launcher.Finished += r => UI(() => OnFinished(r));
                _launcher.ActivityChanged += list => UI(() => OnActivity(list));
                _launcher.GameStarted += g => UI(() => SetStatus("Jugando a " + g.Name));
                _launcher.GameExited += (g, detected) => UI(() => OnGameExited(g, detected));
            }
            SetupTray();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_startHidden) Hide();
            Theme.SetCueBanner(_search.TextBox, "Buscar juego…  (Ctrl+F)");
            FitColumns();
            if (_steamPath == null)
            {
                MessageBox.Show(this, "No se ha encontrado una instalación de Steam.", "steamn't",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                SetStatus("Steam no encontrado");
                return;
            }
            _library = WebLibrary.LoadCache();
            LoadLibrary(false);
            WatchManifests();
            UpdateMemoryLabel();
            _memTimer.Start();
            SetGridView(_settings.GridView);
            _launcher.StartMonitor();
            StartClock();

            if (!HasWebCredentials && !_settings.AccountPrompted && !_startHidden)
            {
                _settings.AccountPrompted = true;
                _settings.Save();
                ConfigureAccount();
            }
            else
            {
                FetchLibraryAsync();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5) { LoadLibrary(true); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var w in _watchers) w.Dispose();
                foreach (var b in _thumbs.Values) b.Dispose();
                _memTimer.Dispose();
                _rescanTimer.Dispose();
                _detailsTimer.Dispose();
                if (_clock != null) _clock.Dispose();
                if (_tray != null) _tray.Dispose();
                _rowSizer.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------------- Dibujo de la lista ----------------

        private void FitColumns()
        {
            if (_fitting || _list.Columns.Count == 0) return;
            _fitting = true;
            int others = 0;
            for (int i = 1; i < _list.Columns.Count; i++) others += _list.Columns[i].Width;
            _list.Columns[0].Width = Math.Max(220, _list.ClientSize.Width - others);
            _fitting = false;
        }

        private void DrawHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SolidBrush(Theme.Surface)) g.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Theme.Border)) g.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            var r = e.Bounds;
            r.Inflate(-10, 0);
            if (e.ColumnIndex == ColName) { r.X += _thumb.Width + 10; r.Width -= _thumb.Width + 10; }
            string text = e.Header.Text.ToUpperInvariant();
            if (e.ColumnIndex == _sortColumn) text += _sortDesc ? "  ↓" : "  ↑";
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                        (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            TextRenderer.DrawText(g, text, Theme.SmallBold, r, e.ColumnIndex == _sortColumn ? Theme.Text : Theme.Muted, flags);
        }

        private void DrawCell(object sender, DrawListViewSubItemEventArgs e)
        {
            var g = e.Graphics;
            var game = (Game)e.Item.Tag;
            var b = e.Bounds;
            if (e.ColumnIndex == 0) b.Width = _list.Columns[0].Width; // en la col. 0 Bounds abarca toda la fila

            bool sel = e.Item.Selected;
            Color bg = sel ? Theme.Selected : (e.ItemIndex == _hover ? Theme.Hover : (e.ItemIndex % 2 == 0 ? Theme.Bg : Theme.RowAlt));
            using (var br = new SolidBrush(bg)) g.FillRectangle(br, b);

            const TextFormatFlags baseFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                                              TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            var r = Rectangle.Inflate(b, -10, 0);

            switch (e.ColumnIndex)
            {
                case ColName:
                {
                    if (sel) using (var br = new SolidBrush(Theme.Accent)) g.FillRectangle(br, b.X, b.Y, 3, b.Height);
                    var tr = new Rectangle(b.X + 12, b.Y + (b.Height - _thumb.Height) / 2, _thumb.Width, _thumb.Height);
                    Bitmap t;
                    if (_thumbs.TryGetValue(game.AppId, out t)) g.DrawImageUnscaled(t, tr.Location);
                    else using (var br = new SolidBrush(Theme.Hover)) g.FillRectangle(br, tr);
                    if (!game.Installed)
                        using (var br = new SolidBrush(Color.FromArgb(140, bg))) g.FillRectangle(br, tr);

                    var nr = new Rectangle(tr.Right + 14, b.Y, b.Right - tr.Right - 20, b.Height);
                    string name = _prefs.Get(game.AppId).Favorite ? "★ " + game.Name : game.Name;
                    TextRenderer.DrawText(g, name, Theme.UiSemibold, nr, game.Installed ? Theme.Text : Theme.Muted, baseFlags);
                    break;
                }
                case ColStatus:
                {
                    Color c = Theme.StatusColor(game);
                    int d = 8, cy = b.Y + b.Height / 2;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var br = new SolidBrush(c)) g.FillEllipse(br, r.X, cy - d / 2, d, d);
                    g.SmoothingMode = SmoothingMode.None;
                    var sr = new Rectangle(r.X + d + 8, b.Y, r.Width - d - 8, b.Height);
                    TextRenderer.DrawText(g, game.Status, Theme.Ui, sr, c, baseFlags);
                    if (game.Live != null) Theme.DrawProgress(g, new Rectangle(r.X, b.Bottom - 12, r.Width, 4), game.Live);
                    break;
                }
                case ColOwner:
                    TextRenderer.DrawText(g, game.Owner, Theme.Ui, r, game.Mine ? Theme.Muted : Theme.Family, baseFlags);
                    break;
                case ColSize:
                    TextRenderer.DrawText(g, game.Installed ? FormatSize(game.SizeOnDisk) : "", Theme.Ui, r, Theme.Text, baseFlags | TextFormatFlags.Right);
                    break;
                case ColPlaytime:
                    TextRenderer.DrawText(g, FormatPlaytime(game.PlaytimeMinutes), Theme.Ui, r, Theme.Muted, baseFlags | TextFormatFlags.Right);
                    break;
                case ColLastPlayed:
                    TextRenderer.DrawText(g, game.LastPlayed.HasValue ? game.LastPlayed.Value.ToString("dd/MM/yyyy") : "Nunca",
                        Theme.Ui, r, Theme.Muted, baseFlags);
                    break;
            }
        }

        private void SetHover(int index)
        {
            if (index == _hover) return;
            InvalidateRow(_hover);
            _hover = index;
            InvalidateRow(_hover);
        }

        private void InvalidateRow(int i)
        {
            if (i >= 0 && i < _list.Items.Count) _list.Invalidate(_list.GetItemRect(i));
        }

        private void UpdateDetails()
        {
            var g = Selected;
            if (g == null) { _details.SetGame(null, null, null); return; }
            Bitmap thumb;
            _thumbs.TryGetValue(g.AppId, out thumb);
            _details.SetGame(g, Covers.FindHero(_steamPath, g.AppId), thumb);
        }

        // ---------------- Biblioteca ----------------

        private bool HasWebCredentials
        {
            get { return !string.IsNullOrWhiteSpace(_settings.WebApiKey) || !string.IsNullOrWhiteSpace(_settings.WebAccessToken); }
        }

        /// <summary>Re-escanea lo instalado y, si se pide, vuelve a consultar la Web API.</summary>
        private void LoadLibrary(bool fetchRemote)
        {
            if (_steamPath == null) return;
            _installed = SteamLibrary.Scan(_steamPath);
            Rebuild();
            if (fetchRemote) FetchLibraryAsync();
        }

        private void Rebuild()
        {
            int selected = Selected != null ? Selected.AppId : -1;
            _games = SteamLibrary.Merge(_installed, _library, _account);
            foreach (var g in _games)
            {
                long build;
                if (_remoteBuilds.TryGetValue(g.AppId, out build)) g.RemoteBuildId = build;
                ApplyLive(g);
            }
            RefreshPending();
            PopulateList();
            if (selected >= 0) Select(selected);
            UpdateDetails();
            LoadCoversAsync();
        }

        private void FetchLibraryAsync()
        {
            if (_fetching || _account == null || !HasWebCredentials) return;
            _fetching = true;
            SetStatus("Descargando biblioteca de Steam…");
            var acc = _account;
            string key = _settings.WebApiKey, token = _settings.WebAccessToken;

            var t = new Thread(() =>
            {
                try
                {
                    string warning;
                    var entries = WebLibrary.Fetch(acc, key, token, out warning);
                    WebLibrary.SaveCache(entries);
                    UI(() =>
                    {
                        _fetching = false;
                        _library = entries;
                        _libraryNote = warning;
                        Rebuild();
                    });
                }
                catch (Exception ex)
                {
                    UI(() =>
                    {
                        _fetching = false;
                        _libraryNote = "Web API: " + DescribeWebError(ex);
                        PopulateList();
                    });
                }
            }) { IsBackground = true, Name = "weblibrary" };
            t.Start();
        }

        private static string DescribeWebError(Exception ex)
        {
            var we = ex as WebException;
            var http = we != null ? we.Response as HttpWebResponse : null;
            if (http != null && (http.StatusCode == HttpStatusCode.Unauthorized || http.StatusCode == HttpStatusCode.Forbidden))
                return "clave o token no válidos (¿token caducado?)";
            return ex.Message;
        }

        private void WatchManifests()
        {
            foreach (string lib in SteamLibrary.GetLibraryFolders(_steamPath))
            {
                try
                {
                    var w = new FileSystemWatcher(Path.Combine(lib, "steamapps"), "appmanifest_*.acf")
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                        SynchronizingObject = this,
                    };
                    FileSystemEventHandler h = delegate { _rescanTimer.Stop(); _rescanTimer.Start(); };
                    w.Created += h;
                    w.Deleted += h;
                    w.Changed += h;
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch (Exception ex) { Log.Error("Vigilar " + lib, ex); }
            }
        }

        private bool PassesFilter(Game g)
        {
            if (!PassesPrefs(g)) return false;
            switch (_filter.SelectedIndex)
            {
                case 1: return g.Installed;
                case 2: return !g.Installed;
                case 3: return g.Mine;
                case 4: return !g.Mine;
                case 5: return g.UpdatePending || g.Live != null;
                default: return true;
            }
        }

        private void PopulateList()
        {
            string q = _search.Text.Trim();
            var view = _games.Where(PassesFilter);
            if (q.Length > 0) view = view.Where(g => g.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);

            _hover = -1;
            _list.BeginUpdate();
            _list.ListViewItemSorter = null;
            _list.Items.Clear();
            var items = view.Select(g => new ListViewItem(new[] { g.Name, "", "", "", "", "" }) { Tag = g, ImageIndex = -1 }).ToArray();
            _list.Items.AddRange(items);
            _list.ListViewItemSorter = new GameComparer(_sortColumn, _sortDesc);
            if (_list.Items.Count > 0 && _list.SelectedItems.Count == 0) _list.Items[0].Selected = true;
            _list.EndUpdate();
            if (_list.SelectedIndices.Count > 0) _list.EnsureVisible(_list.SelectedIndices[0]);
            if (_list.Items.Count == 0) UpdateDetails();
            SyncGrid();

            int installed = _games.Count(g => g.Installed);
            int family = _games.Count(g => !g.Mine);
            string text = string.Format("{0} juegos  ·  {1} instalados ({2})  ·  {3} de la familia",
                _games.Count, installed, FormatSize(_installed.Sum(g => g.SizeOnDisk)), family);
            if (_fetching) text += "  ·  descargando biblioteca…";
            else if (!HasWebCredentials) text += "  ·  configura la Web API en Opciones para ver la biblioteca completa";
            if (!string.IsNullOrEmpty(_libraryNote)) text += "  ·  " + _libraryNote;
            SetStatus(text);
        }

        private void LoadCoversAsync()
        {
            if (_coversRunning) return;
            var pending = _games.Where(g => !_thumbs.ContainsKey(g.AppId)).Select(g => g.AppId).ToList();
            if (pending.Count == 0) return;
            _coversRunning = true;
            string steamPath = _steamPath;
            Size size = _thumb;

            var t = new Thread(() =>
            {
                var batch = new List<KeyValuePair<int, Bitmap>>();
                var remote = new List<int>();
                // 1) Caché local (instantáneo).
                foreach (int id in pending)
                {
                    string path = Covers.FindHeader(steamPath, id) ?? Covers.FindDownloaded(id);
                    if (path == null) { remote.Add(id); continue; }
                    if (path.Length == 0) continue; // sabemos que no existe
                    AddThumb(batch, id, path, size);
                    if (batch.Count >= 32) batch = FlushCovers(batch);
                }
                FlushCovers(batch);
                batch = new List<KeyValuePair<int, Bitmap>>();

                // 2) CDN de Steam para lo que falte.
                if (remote.Count > 0)
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    using (var wc = new WebClient())
                    {
                        foreach (int id in remote)
                        {
                            string path = Covers.Download(id, wc);
                            if (path != null) AddThumb(batch, id, path, size);
                            if (batch.Count >= 16) batch = FlushCovers(batch);
                        }
                    }
                    FlushCovers(batch);
                }
                UI(() => { _coversRunning = false; });
            }) { IsBackground = true, Name = "covers", Priority = ThreadPriority.BelowNormal };
            t.Start();
        }

        private static void AddThumb(List<KeyValuePair<int, Bitmap>> batch, int id, string path, Size size)
        {
            try { batch.Add(new KeyValuePair<int, Bitmap>(id, LoadThumb(path, size))); }
            catch { }
        }

        private List<KeyValuePair<int, Bitmap>> FlushCovers(List<KeyValuePair<int, Bitmap>> batch)
        {
            if (batch.Count == 0) return batch;
            var items = batch;
            UI(() =>
            {
                foreach (var kv in items)
                {
                    if (_thumbs.ContainsKey(kv.Key)) kv.Value.Dispose();
                    else _thumbs[kv.Key] = kv.Value;
                }
                _list.Invalidate();
                var sel = _details.Game;
                Bitmap t;
                if (sel != null && _thumbs.TryGetValue(sel.AppId, out t)) _details.SetFallback(t);
            });
            return new List<KeyValuePair<int, Bitmap>>();
        }

        private static Bitmap LoadThumb(string path, Size size)
        {
            using (var ms = new MemoryStream(File.ReadAllBytes(path)))
            using (var src = Image.FromStream(ms))
            {
                var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    // Recorte "cover" manteniendo proporción.
                    float r = Math.Max((float)size.Width / src.Width, (float)size.Height / src.Height);
                    float w = src.Width * r, h = src.Height * r;
                    g.DrawImage(src, (size.Width - w) / 2, (size.Height - h) / 2, w, h);
                }
                return bmp;
            }
        }

        // ---------------- Acciones ----------------

        private Game Selected
        {
            get { return _list.SelectedItems.Count > 0 ? (Game)_list.SelectedItems[0].Tag : null; }
        }

        private void Select(int appId)
        {
            foreach (ListViewItem item in _list.Items)
            {
                if (((Game)item.Tag).AppId != appId) continue;
                item.Selected = true;
                item.EnsureVisible();
                return;
            }
        }

        /// <summary>Acción del botón grande, el doble clic y Enter: instalar, actualizar o jugar.</summary>
        private void MainAction()
        {
            var g = Selected;
            if (g == null) return;
            if (g.Updating) SetStatus(g.Name + " se está actualizando.");
            else if (g.UpdatePending) UpdateSelected();
            else Play();
        }

        private void Play()
        {
            var g = Selected;
            if (g == null || _launcher == null) return;
            try
            {
                if (!g.Installed)
                {
                    _launcher.Install(g);
                    SetStatus("Abriendo la instalación de " + g.Name + " en Steam…");
                    return;
                }
                _launcher.Launch(g, _prefs.Get(g.AppId).LaunchOptions);
                SetStatus("Lanzando " + g.Name + "…");
                if (_settings.MinimizeOnPlay)
                {
                    _minimizedForGame = true;
                    WindowState = FormWindowState.Minimized;
                }
            }
            catch (Exception ex)
            {
                ShowError("No se pudo lanzar el juego", ex);
            }
        }

        private void OnGameExited(Game g, bool detected)
        {
            SetStatus(detected
                ? g.Name + " cerrado."
                : "No se detectó el proceso de " + g.Name + " (Steam no se cerrará solo).");
            if (_minimizedForGame && detected)
            {
                _minimizedForGame = false;
                WindowState = FormWindowState.Normal;
                Activate();
            }
            if (detected) LoadLibrary(false); // actualiza "Última partida"
        }

        private void OpenFolder()
        {
            var g = Selected;
            if (g == null || !g.Installed) return;
            if (Directory.Exists(g.InstallDir)) Explore(g.InstallDir);
            else SetStatus("La carpeta no existe: " + g.InstallDir);
        }

        private void OpenStorePage()
        {
            var g = Selected;
            if (g != null) Shell(StoreUrl + "app/" + g.AppId);
        }

        private void CloseSteam()
        {
            if (_launcher == null) return;
            if (!SteamLauncher.IsSteamRunning()) { SetStatus("Steam ya está cerrado."); return; }
            _launcher.Shutdown();
            SetStatus("Cerrando Steam…");
        }

        private void ConfigureAccount()
        {
            if (_account == null)
            {
                MessageBox.Show(this, "No se encontró una cuenta de Steam en este equipo (loginusers.vdf).",
                    "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (AccountDialog.Show(this, _settings)) FetchLibraryAsync();
            else PopulateList();
        }

        private void UpdateSelected()
        {
            var g = Selected;
            if (g != null && g.Installed && !g.Updating) UpdateGames(new List<Game> { g });
        }

        private void UpdateGames(List<Game> games) { if (games.Count > 0) RunUpdate(games, false); }

        private void RunUpdate(List<Game> games, bool job)
        {
            if (_launcher == null || _requestingUpdate || _moving) return;
            _requestingUpdate = true;
            string what = job ? "todos los juegos" : games.Count == 1 ? games[0].Name : games.Count + " juegos";
            SetStatus(SteamLauncher.IsSteamRunning() ? "Solicitando actualización de " + what + "…" : "Abriendo Steam para actualizar " + what + "…");

            var t = new Thread(() =>
            {
                try
                {
                    if (job) _launcher.UpdateEverything(games); else _launcher.Update(games);
                    UI(() => { _requestingUpdate = false; SetStatus("Steam está verificando y actualizando " + what + "."); });
                }
                catch (Exception ex)
                {
                    UI(() => { _requestingUpdate = false; ShowError("No se pudo actualizar", ex); });
                }
            }) { IsBackground = true, Name = "update" };
            t.Start();
        }

        private void UpdateWithSteamCmd()
        {
            var g = Selected;
            if (g == null || _launcher == null) return;
            if (!g.Installed) { SetStatus("SteamCMD solo actualiza juegos instalados."); return; }

            string user = InputDialog.Show(this, "Actualizar con SteamCMD",
                "Usuario de Steam (la contraseña y Steam Guard se piden en la consola de SteamCMD):",
                _settings.SteamCmdUser);
            if (user == null) return;
            user = user.Trim();
            if (!SteamCmd.IsValidUser(user))
            {
                MessageBox.Show(this, "Nombre de usuario no válido.", "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (user != _settings.SteamCmdUser) { _settings.SteamCmdUser = user; _settings.Save(); }

            if (SteamLauncher.IsSteamRunning())
            {
                var r = MessageBox.Show(this,
                    "Steam está abierto y puede bloquear los archivos del juego.\n¿Cerrarlo antes de actualizar?",
                    "steamn't", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.Yes) _launcher.Shutdown();
            }

            string exe = SteamCmd.ResolvePath(_settings);
            SetStatus(SteamCmd.IsInstalled(exe) ? "Abriendo SteamCMD…" : "Descargando SteamCMD…");
            UseWaitCursor = true;

            var t = new Thread(() =>
            {
                try
                {
                    SteamLauncher.WaitForSteamExit(TimeSpan.FromSeconds(30));
                    if (!SteamCmd.IsInstalled(exe)) SteamCmd.Install(exe);
                    using (var p = SteamCmd.StartUpdate(exe, g, user))
                    {
                        UI(() => { UseWaitCursor = false; SetStatus("SteamCMD actualizando " + g.Name + "…"); });
                        if (p != null) p.WaitForExit();
                    }
                    UI(() => { SetStatus("SteamCMD terminado: " + g.Name); LoadLibrary(false); });
                }
                catch (Exception ex)
                {
                    UI(() => { UseWaitCursor = false; ShowError("Error con SteamCMD", ex); });
                }
            }) { IsBackground = true, Name = "steamcmd" };
            t.Start();
        }

        private void EditIni()
        {
            _settings.Save();
            Process.Start("notepad.exe", "\"" + Settings.FilePath + "\"");
        }

        private void FocusGames() { if (_grid.Visible) _grid.Focus(); else _list.Focus(); }

        // ---------------- Utilidades ----------------

        private void OnColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (e.Column == _sortColumn) _sortDesc = !_sortDesc;
            else
            {
                _sortColumn = e.Column;
                _sortDesc = e.Column == ColSize || e.Column == ColPlaytime || e.Column == ColLastPlayed;
            }
            _list.ListViewItemSorter = new GameComparer(_sortColumn, _sortDesc);
            _list.Invalidate(); // redibuja la flecha de la cabecera
            SyncGrid();
        }

        private void UpdateMemoryLabel()
        {
            long steam = SteamLauncher.SteamMemoryBytes();
            long own;
            using (var me = Process.GetCurrentProcess()) own = me.WorkingSet64;
            _mem.Text = string.Format("{0} {1} libres    Steam: {2}    steamn't: {3}",
                Path.GetPathRoot(_steamPath).TrimEnd('\\').ToUpperInvariant(), FreeSpace(_steamPath), steam > 0 ? FormatSize(steam) : "cerrado", FormatSize(own));
        }

        private void SetStatus(string text) { _status.Text = text; }

        private void UI(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        private void ShowError(string title, Exception ex)
        {
            Log.Error(title, ex);
            SetStatus(title);
            if (Visible) MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Notify(title, ex.Message, true); // en la bandeja nadie vería el diálogo
        }

        private static void Explore(string dir) { Process.Start("explorer.exe", "\"" + dir + "\""); }

        private static void Shell(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }

        internal static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "—";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
            return v.ToString(i >= 3 ? "0.0" : "0") + " " + units[i];
        }

        internal static string FormatPlaytime(int minutes)
        {
            if (minutes <= 0) return "";
            if (minutes < 60) return minutes + " min";
            return (minutes / 60.0).ToString(minutes < 600 ? "0.0" : "0") + " h";
        }

        private sealed class BufferedListView : ListView
        {
            public BufferedListView() { DoubleBuffered = true; }
        }

        private sealed class GameComparer : IComparer
        {
            private readonly int _col;
            private readonly bool _desc;

            public GameComparer(int col, bool desc) { _col = col; _desc = desc; }

            public int Compare(object x, object y)
            {
                var a = (Game)((ListViewItem)x).Tag;
                var b = (Game)((ListViewItem)y).Tag;
                int r;
                switch (_col)
                {
                    case ColName: r = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); break;
                    case ColStatus: r = string.Compare(a.Status, b.Status, StringComparison.CurrentCulture); break;
                    case ColOwner: r = string.Compare(a.Owner, b.Owner, StringComparison.CurrentCultureIgnoreCase); break;
                    case ColSize: r = a.SizeOnDisk.CompareTo(b.SizeOnDisk); break;
                    case ColPlaytime: r = a.PlaytimeMinutes.CompareTo(b.PlaytimeMinutes); break;
                    case ColLastPlayed: r = (a.LastPlayed ?? DateTime.MinValue).CompareTo(b.LastPlayed ?? DateTime.MinValue); break;
                    default: r = 0; break;
                }
                if (r == 0)
                {
                    // Desempate: instalados primero y luego por nombre (no se invierte).
                    int inst = b.Installed.CompareTo(a.Installed);
                    if (inst != 0) return inst;
                    return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                }
                return _desc ? -r : r;
            }
        }
    }
}
