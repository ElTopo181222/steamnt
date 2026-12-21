using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Steamnt.Launcher;
using Steamnt.Library;

namespace Steamnt.UI
{
    /// <summary>Notas de parche y anuncios de un juego.</summary>
    internal sealed class NewsForm : DarkForm
    {
        private readonly ListBox _titles = new ListBox { Dock = DockStyle.Left, Width = 270, BorderStyle = BorderStyle.None, IntegralHeight = false, BackColor = Theme.Bg, ForeColor = Theme.Text, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 50 };
        private readonly RichTextBox _text = new RichTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, ReadOnly = true, BackColor = Theme.Surface, ForeColor = Theme.Text, DetectUrls = true, Font = new Font("Segoe UI", 10f) };
        private List<NewsItem> _items = new List<NewsItem>();

        public NewsForm(Game g) : base("Novedades de " + g.Name, 860, 560)
        {
            var web = MakeButton("Abrir en el navegador", delegate { var n = Current; if (n != null) Open(n.Url); });
            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18, 14, 8, 8), BackColor = Theme.Surface };
            pad.Controls.Add(_text);
            Controls.Add(pad);
            Controls.Add(_titles);
            Controls.Add(MakeBar(web));
            _titles.DrawItem += DrawTitle;
            _titles.SelectedIndexChanged += delegate { ShowItem(); };
            _titles.HandleCreated += delegate { Theme.DarkScrollbars(_titles); };
            _text.HandleCreated += delegate { Theme.DarkScrollbars(_text); };
            _text.LinkClicked += (s, e) => Open(e.LinkText);
            _text.Text = "Cargando…";
            Shown += delegate
            {
                Background(() => SteamWeb.News(g.AppId, 20), list =>
                {
                    _items = list;
                    if (list.Count == 0) { _text.Text = "Este juego no ha publicado novedades."; return; }
                    _titles.Items.AddRange(list.Select(n => (object)n.Title).ToArray());
                    int patch = list.FindIndex(n => n.Patch);
                    _titles.SelectedIndex = Math.Max(0, patch); // primero, el último parche
                    _titles.Focus();
                }, ex => _text.Text = "No se pudieron cargar las novedades: " + ex.Message);
            };
        }

        private NewsItem Current { get { return _titles.SelectedIndex >= 0 ? _items[_titles.SelectedIndex] : null; } }

        private void ShowItem()
        {
            var n = Current;
            if (n == null) return;
            _text.Clear();
            _text.SelectionFont = Theme.Brand;
            _text.AppendText(n.Title + "\n");
            _text.SelectionFont = Theme.Ui;
            _text.SelectionColor = Theme.Muted;
            _text.AppendText(n.Date.ToString("d 'de' MMMM 'de' yyyy") + (n.Patch ? "  ·  Notas del parche" : "") + "\n\n");
            _text.SelectionFont = _text.Font;
            _text.SelectionColor = Theme.Text;
            _text.AppendText(n.Text);
            _text.Select(0, 0);
            _text.ScrollToCaret();
        }

        private void DrawTitle(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var n = _items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Theme.Selected : Theme.Bg)) e.Graphics.FillRectangle(b, e.Bounds);
            const TextFormatFlags f = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            var r = new Rectangle(e.Bounds.X + 12, e.Bounds.Y + 7, e.Bounds.Width - 20, 18);
            TextRenderer.DrawText(e.Graphics, n.Title, Theme.Ui, r, Theme.Text, f);
            r.Y += 19;
            TextRenderer.DrawText(e.Graphics, n.Date.ToString("dd/MM/yyyy") + (n.Patch ? "  ·  parche" : ""), Theme.Small, r, n.Patch ? Theme.AccentHover : Theme.Muted, f);
        }

        internal static void Open(string url)
        {
            // Los anuncios los escriben terceros: solo enlaces web.
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "https" && u.Scheme != "http")) return;
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Abrir enlace", ex); }
        }
    }

    internal sealed class AchievementsForm : DarkForm
    {
        public AchievementsForm(Game g, List<Achievement> items) : base("Logros de " + g.Name, 720, 540)
        {
            int done = items.Count(a => a.Done);
            var list = new DarkList();
            list.Columns.Add("Logro", 200);
            list.Columns.Add("Descripción", 330);
            list.Columns.Add("Conseguido", 100);
            foreach (var a in items.OrderByDescending(x => x.Done).ThenByDescending(x => x.Unlocked ?? DateTime.MinValue).ThenBy(x => x.Name))
                list.Items.Add(new ListViewItem(new[] { (a.Done ? "✓  " : "     ") + a.Name, a.Description, a.Unlocked.HasValue ? a.Unlocked.Value.ToString("dd/MM/yyyy") : "" })
                    { ForeColor = a.Done ? Theme.Text : Theme.Muted, ToolTipText = a.Description });
            list.ShowItemToolTips = true;
            var head = MakeLabel(done + " de " + items.Count + " (" + done * 100 / Math.Max(1, items.Count) + " %)", Theme.Text);
            head.Dock = DockStyle.Top;
            head.Font = Theme.Brand;
            head.Padding = new Padding(12, 10, 0, 10);
            Controls.Add(list);
            Controls.Add(head);
        }
    }

    /// <summary>Copias de partidas de un juego.</summary>
    internal sealed class SavesForm : DarkForm
    {
        private readonly Game _game;
        private readonly SaveBackup _saves;
        private readonly GamePrefs _prefs;
        private readonly ListBox _folders = new ListBox { Dock = DockStyle.Top, Height = 92, BackColor = Theme.Bg, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, HorizontalScrollbar = true };
        private readonly DarkList _backups = new DarkList { MultiSelect = false };

        public SavesForm(Game g, SaveBackup saves, GamePrefs prefs, List<string> suggested) : base("Partidas de " + g.Name, 700, 480)
        {
            _game = g;
            _saves = saves;
            _prefs = prefs;
            _backups.Columns.Add("Copia", 300);
            _backups.Columns.Add("Tamaño", 100, HorizontalAlignment.Right);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 0, 14, 0) };
            var folderBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 8, 0, 12) };
            folderBar.Controls.Add(MakeButton("Añadir carpeta…", delegate { AddFolder(); }));
            folderBar.Controls.Add(MakeButton("Quitar", delegate { RemoveFolder(); }));
            var fresh = suggested.Where(s => !Folders.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList();
            if (fresh.Count > 0)
            {
                Button add = null;
                add = MakeButton("Añadir las encontradas (" + fresh.Count + ")", delegate { SetFolders(Folders.Concat(fresh)); add.Enabled = false; });
                folderBar.Controls.Add(add);
            }
            body.Controls.Add(_backups);
            body.Controls.Add(folderBar);
            body.Controls.Add(_folders);
            var help = MakeLabel("Estas carpetas se copian antes de cada actualización pedida desde steamn't (se guardan las últimas " + SaveBackup.Keep + ").", Theme.Muted);
            help.AutoSize = false;
            help.Height = 40;
            help.TextAlign = ContentAlignment.MiddleLeft;
            help.Dock = DockStyle.Top;
            body.Controls.Add(help);
            Controls.Add(body);
            Controls.Add(MakeBar(MakeButton("Copiar ahora", delegate { BackupNow(); }), MakeButton("Restaurar", delegate { Restore(); }),
                MakeButton("Abrir carpeta de copias", delegate { Directory.CreateDirectory(_saves.FolderOf(_game.AppId)); Process.Start("explorer.exe", "\"" + _saves.FolderOf(_game.AppId) + "\""); })));
            Reload();
        }

        private List<string> Folders { get { return _prefs.Get(_game.AppId).SaveFolders; } }

        private void SetFolders(IEnumerable<string> f)
        {
            var list = f.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _prefs.Edit(_game.AppId, p => p.SaveFolders = list);
            Reload();
        }

        private void Reload()
        {
            _folders.Items.Clear();
            _folders.Items.AddRange(Folders.ToArray());
            _backups.Items.Clear();
            foreach (var f in _saves.List(_game.AppId))
                _backups.Items.Add(new ListViewItem(new[] { Path.GetFileNameWithoutExtension(f.Name), MainForm.FormatSize(f.Length) }) { Tag = f.FullName });
        }

        private void AddFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Carpeta donde " + _game.Name + " guarda las partidas", ShowNewFolderButton = false })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (Path.GetPathRoot(d.SelectedPath) == d.SelectedPath) { Tell("Elige una carpeta concreta, no un disco entero."); return; }
                SetFolders(Folders.Concat(new[] { d.SelectedPath }));
            }
        }

        private void RemoveFolder()
        {
            string s = _folders.SelectedItem as string;
            if (s != null) SetFolders(Folders.Where(f => f != s).ToList());
        }

        private void BackupNow()
        {
            if (Folders.Count == 0) { Tell("Añade antes la carpeta de las partidas."); return; }
            var folders = Folders.ToList();
            UseWaitCursor = true;
            Background(() => _saves.Create(_game.AppId, folders, ""), zip =>
            {
                UseWaitCursor = false;
                Reload();
                if (zip == null) Tell("Las carpetas están vacías: no hay nada que copiar.");
            }, ex => { UseWaitCursor = false; Tell("No se pudo copiar: " + ex.Message); });
        }

        private void Restore()
        {
            if (_backups.SelectedItems.Count == 0) { Tell("Elige una copia de la lista."); return; }
            if (SteamLauncher.IsRunning(_game)) { Tell("Cierra el juego antes de restaurar."); return; }
            string zip = (string)_backups.SelectedItems[0].Tag;
            if (!Ask("¿Restaurar la copia del " + Path.GetFileNameWithoutExtension(zip) + "?\n\nSe sobrescriben las partidas actuales, después de hacer una copia de ellas. "
                + "Si el juego usa Steam Cloud, Steam puede preguntarte con qué versión quedarte.")) return;
            UseWaitCursor = true;
            Background(() => { _saves.Restore(_game.AppId, zip); return true; }, ok => { UseWaitCursor = false; Reload(); Tell("Partidas restauradas."); },
                ex => { UseWaitCursor = false; Reload(); Tell("No se pudo restaurar: " + ex.Message); });
        }
    }

    /// <summary>Perfil de un juego: qué cambia en el PC mientras se juega.</summary>
    internal sealed class ProfileForm : DarkForm
    {
        private sealed class Choice<T>
        {
            public T Value;
            public string Text;
            public override string ToString() { return Text; }
        }

        private readonly ComboBox _mode = Combo(), _plan = Combo();
        private readonly TextBox _close = new TextBox { Width = 440, BackColor = Theme.SurfaceAlt, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        private readonly CheckBox _reopen = new CheckBox { Text = "Volver a abrirlos al terminar", AutoSize = true, Margin = new Padding(0, 6, 0, 16) };

        public ProfileForm(Game g, GameProfile p) : base("Perfil de " + g.Name, 480, 370)
        {
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            p = p ?? new GameProfile();
            _mode.Items.Add(new Choice<int[]> { Value = new[] { 0, 0, 0 }, Text = "No cambiar" });
            foreach (var m in Display.Modes()) _mode.Items.Add(new Choice<int[]> { Value = m, Text = m[0] + " × " + m[1] + "  a " + m[2] + " Hz" });
            _mode.SelectedIndex = Math.Max(0, _mode.Items.Cast<Choice<int[]>>().ToList().FindIndex(c => c.Value[0] == p.Width && c.Value[1] == p.Height && c.Value[2] == p.Hz));
            var plans = PowerPlans.All();
            _plan.Items.Add(new Choice<string> { Value = "", Text = "No cambiar" });
            foreach (var x in plans)
                _plan.Items.Add(new Choice<string> { Value = x.Key.ToString(), Text = x.Value
                    + (plans.Count(y => y.Value == x.Value) > 1 ? "  (" + x.Key.ToString().Substring(0, 8) + ")" : "") + (x.Key == PowerPlans.Current ? "  · actual" : "") });
            _plan.SelectedIndex = Math.Max(0, _plan.Items.Cast<Choice<string>>().ToList().FindIndex(c => c.Value == p.PowerPlan));
            _close.Text = string.Join(", ", p.ClosePrograms);
            _reopen.Checked = p.Reopen;

            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(18, 14, 18, 0) };
            flow.Controls.AddRange(new Control[]
            {
                MakeLabel("Resolución mientras juegas", Theme.Text), _mode, MakeLabel("Plan de energía mientras juegas", Theme.Text), _plan,
                MakeLabel("Programas que cerrar antes (separados por comas, p. ej. chrome, discord)", Theme.Text), _close, _reopen,
                MakeLabel("Se aplica al jugar desde steamn't y se deshace al salir del juego.\nLos programas se cierran como al pulsar la X; nunca se fuerzan.", Theme.Muted),
            });
            var ok = MakeButton("Guardar", null);
            ok.DialogResult = DialogResult.OK;
            ok.BackColor = Theme.Accent;
            var cancel = MakeButton("Cancelar", null);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(flow);
            Controls.Add(MakeBar(ok, cancel));
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public GameProfile Result
        {
            get
            {
                var m = ((Choice<int[]>)_mode.SelectedItem).Value;
                return new GameProfile
                {
                    Width = m[0], Height = m[1], Hz = m[2], PowerPlan = ((Choice<string>)_plan.SelectedItem).Value, Reopen = _reopen.Checked,
                    ClosePrograms = _close.Text.Split(new[] { ',', ';' }).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                };
            }
        }

        private static ComboBox Combo()
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 440, FlatStyle = FlatStyle.Flat, BackColor = Theme.SurfaceAlt, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 14) };
        }
    }
}
