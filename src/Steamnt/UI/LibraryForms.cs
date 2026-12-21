using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;
using Steamnt.Launcher;
using Steamnt.Library;

namespace Steamnt.UI
{
    /// <summary>Cola de actualizaciones: orden, pausa y reanudación.</summary>
    internal sealed class QueueForm : DarkForm
    {
        private readonly SteamLauncher _launcher;
        private readonly DarkList _list = new DarkList { MultiSelect = false };
        private readonly Button _pause, _up, _down, _remove;
        private Dictionary<int, AppProgress> _live = new Dictionary<int, AppProgress>();
        private readonly Func<int, string> _nameOf;

        public QueueForm(SteamLauncher launcher, Func<int, string> nameOf) : base("Cola de actualizaciones", 640, 400)
        {
            _launcher = launcher;
            _nameOf = nameOf;
            _list.Columns.Add("Juego", 280);
            _list.Columns.Add("Estado", 330);
            _pause = MakeButton("Pausar", delegate { TogglePause(); });
            _up = MakeButton("Subir", delegate { Shift(-1); });
            _down = MakeButton("Bajar", delegate { Shift(1); });
            _remove = MakeButton("Quitar", delegate { if (Selected != 0) _launcher.RemoveFromQueue(Selected); });
            Controls.Add(_list);
            Controls.Add(MakeBar(_pause, _up, _down, _remove, MakeLabel("Pausar cierra Steam: conserva lo descargado y sigue donde estaba al reanudar.", Theme.Muted)));
            _list.SelectedIndexChanged += delegate { UpdateButtons(); };
        }

        private int Selected { get { return _list.SelectedItems.Count > 0 ? (int)_list.SelectedItems[0].Tag : 0; } }

        private void Shift(int delta) { if (Selected != 0) _launcher.MoveInQueue(Selected, delta); }

        private void TogglePause()
        {
            var q = _launcher.GetQueue();
            if (q.Current == null && q.Waiting.Count == 0 && _live.Count == 0) { _launcher.Resume(); return; }
            if (_launcher.IsPlaying) { Tell("Hay un juego abierto y pausar cierra Steam. Sal del juego primero."); return; }
            _launcher.Pause();
        }

        public void Reload(Dictionary<int, AppProgress> live)
        {
            _live = live;
            var q = _launcher.GetQueue();
            var rows = new List<KeyValuePair<int, string[]>>();
            Action<int, string, string> add = (id, name, state) => { if (!rows.Any(r => r.Key == id)) rows.Add(new KeyValuePair<int, string[]>(id, new[] { name, state })); };
            foreach (var p in live.Values.OrderByDescending(p => p.Percent)) add(p.AppId, _nameOf(p.AppId), MainForm.DescribeProgress(p));
            if (q.Current != null) add(q.Current.AppId, q.Current.Name, "Preparando");
            for (int i = 0; i < q.Waiting.Count; i++) add(q.Waiting[i].AppId, q.Waiting[i].Name, "En espera (" + (i + 1) + ".º)");
            foreach (var g in q.Paused) add(g.AppId, g.Name, "En pausa");

            int sel = Selected;
            bool same = _list.Items.Count == rows.Count;
            for (int i = 0; same && i < rows.Count; i++) same = (int)_list.Items[i].Tag == rows[i].Key;
            if (same) for (int i = 0; i < rows.Count; i++) { if (_list.Items[i].SubItems[1].Text != rows[i].Value[1]) _list.Items[i].SubItems[1].Text = rows[i].Value[1]; }
            else
            {
                _list.BeginUpdate();
                _list.Items.Clear();
                foreach (var r in rows) _list.Items.Add(new ListViewItem(r.Value) { Tag = r.Key, Selected = r.Key == sel });
                _list.EndUpdate();
            }
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var q = _launcher.GetQueue();
            int i = q.Waiting.FindIndex(g => g.AppId == Selected);
            _up.Enabled = i > 0;
            _down.Enabled = i >= 0 && i < q.Waiting.Count - 1;
            _remove.Enabled = i >= 0 || q.Paused.Any(g => g.AppId == Selected);
            bool active = q.Current != null || q.Waiting.Count > 0 || _live.Count > 0;
            _pause.Text = active ? "Pausar" : "Reanudar";
            _pause.Enabled = active || q.Paused.Count > 0;
        }
    }

    /// <summary>Horas por semana, juegos más jugados y juegos olvidados.</summary>
    internal sealed class StatsForm : DarkForm
    {
        private const int Weeks = 12;

        public StatsForm(PlayHistory history, List<Game> games, DateTime now) : base("Estadísticas", 900, 620)
        {
            var names = games.ToDictionary(g => g.AppId, g => g.Name);
            var all = history.All();
            var weekly = PlayHistory.Weekly(all, now, Weeks);
            var from = weekly[0].Key;

            var top = new DarkList { MultiSelect = false };
            top.Columns.Add("Más jugados en " + Weeks + " semanas", 200);
            top.Columns.Add("Horas", 70, HorizontalAlignment.Right);
            foreach (var x in all.GroupBy(s => s.AppId).Select(g => new { Id = g.Key, Hours = PlayHistory.Hours(g, from, now) })
                .Where(x => x.Hours >= 0.05).OrderByDescending(x => x.Hours).Take(50))
                top.Items.Add(new ListViewItem(new[] { names.ContainsKey(x.Id) ? names[x.Id] : "App " + x.Id, x.Hours.ToString("0.0") }));

            var old = new DarkList { MultiSelect = false };
            old.Columns.Add("Instalados y olvidados", 200);
            old.Columns.Add("Última vez", 90);
            old.Columns.Add("Tamaño", 80, HorizontalAlignment.Right);
            foreach (var g in Forgotten(games, now))
                old.Items.Add(new ListViewItem(new[] { g.Name, g.LastPlayed.HasValue ? g.LastPlayed.Value.ToString("dd/MM/yyyy") : "Nunca", MainForm.FormatSize(g.SizeOnDisk) }));

            var lists = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(14, 4, 14, 14) };
            lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            lists.Controls.Add(top, 0, 0);
            lists.Controls.Add(old, 1, 0);
            Controls.Add(lists);
            Controls.Add(new WeekChart(weekly) { Dock = DockStyle.Top, Height = 270 });
        }

        internal static List<Game> Forgotten(IEnumerable<Game> games, DateTime now)
        {
            return games.Where(g => g.Installed && g.IsSteam && (!g.LastPlayed.HasValue || g.LastPlayed.Value < now.AddMonths(-3)))
                .OrderByDescending(g => g.SizeOnDisk).ToList();
        }
    }

    /// <summary>Barras de horas por semana; la semana actual y la señalada muestran su valor.</summary>
    internal sealed class WeekChart : Control
    {
        private readonly List<KeyValuePair<DateTime, double>> _data;
        private int _hover = -1;

        public WeekChart(List<KeyValuePair<DateTime, double>> data)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _data = data;
            BackColor = Theme.Surface;
            AccessibleName = "Horas jugadas por semana: " + string.Join("; ", data.Select(d => d.Key.ToString("d MMM") + " " + d.Value.ToString("0.0") + " h"));
        }

        private int Px(int n) { return n * DeviceDpi / 96; }

        private Rectangle Plot { get { return new Rectangle(Px(52), Px(78), Math.Max(10, Width - Px(72)), Math.Max(10, Height - Px(108))); } }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var p = Plot;
            // Vale toda la columna, no solo la barra.
            int i = e.X >= p.Left && e.X < p.Right && e.Y > p.Top - 20 ? (e.X - p.Left) * _data.Count / p.Width : -1;
            if (i == _hover) return;
            _hover = i;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var p = Plot;
            double now = _data[_data.Count - 1].Value, avg = _data.Average(d => d.Value);
            TextRenderer.DrawText(g, now.ToString("0.0") + " h esta semana", Theme.Title, new Point(Px(16), Px(10)), Theme.Text);
            TextRenderer.DrawText(g, "Media de " + _data.Count + " semanas: " + avg.ToString("0.0") + " h", Theme.Ui, new Point(Px(20), Px(50)), Theme.Muted);

            double max = _data.Max(d => d.Value), step = Step(max);
            double limit = Math.Max(step, Math.Ceiling(max / step) * step);
            using (var grid = new Pen(Theme.Border))
                for (double v = 0; v <= limit + 0.001; v += step)
                {
                    int y = p.Bottom - (int)(p.Height * v / limit);
                    g.DrawLine(grid, p.Left, y, p.Right, y);
                    TextRenderer.DrawText(g, v.ToString("0.#") + " h", Theme.Small, new Rectangle(0, y - Px(9), p.Left - Px(6), Px(18)), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            float slot = (float)p.Width / _data.Count;
            int bar = (int)Math.Min(Px(34), slot - 8);
            for (int i = 0; i < _data.Count; i++)
            {
                int x = (int)(p.Left + slot * i + (slot - bar) / 2), h = (int)Math.Round(p.Height * _data[i].Value / limit);
                if (h > 0)
                    using (var path = Bar(new Rectangle(x, p.Bottom - h, bar, h)))
                    using (var b = new SolidBrush(i == _hover ? Theme.AccentHover : Theme.Accent)) g.FillPath(b, path);
                bool label = _hover >= 0 ? i == _hover : i == _data.Count - 1 && h > 0;
                if (label)
                    TextRenderer.DrawText(g, _data[i].Value.ToString("0.0") + " h", Theme.SmallBold, new Rectangle(x - Px(30), p.Bottom - h - Px(19), bar + Px(60), Px(18)), Theme.Text, TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(g, _data[i].Key.ToString("d MMM"), Theme.Small, new Rectangle((int)(p.Left + slot * i) - 4, p.Bottom + Px(7), (int)slot + 8, Px(18)),
                    i == _hover ? Theme.Text : Theme.Muted, TextFormatFlags.HorizontalCenter);
            }
        }

        private static double Step(double max)
        {
            foreach (double s in new[] { 0.5, 1, 2, 5, 10, 20, 50 }) if (max / s <= 4) return s;
            return 100;
        }

        /// <summary>Esquinas redondeadas solo arriba: la base queda apoyada en el eje.</summary>
        private static GraphicsPath Bar(Rectangle r)
        {
            int d = Math.Min(8, Math.Min(r.Height, r.Width));
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>Juegos que más ocupan y restos de juegos desinstalados.</summary>
    internal sealed class CleanupForm : DarkForm
    {
        private readonly string _steamPath;
        private readonly DarkList _games = new DarkList { MultiSelect = false }, _left = new DarkList { CheckBoxes = true };
        private readonly Label _total = MakeLabel("Buscando restos…", Theme.Muted);
        private readonly Button _delete;
        private readonly Func<int, string> _nameOf;

        public CleanupForm(string steamPath, List<Game> games, Func<int, string> nameOf, Action<Game> uninstall) : base("Limpieza de disco", 980, 560)
        {
            _steamPath = steamPath;
            _nameOf = nameOf;
            _games.Columns.Add("Juegos instalados", 200);
            _games.Columns.Add("Última vez", 90);
            _games.Columns.Add("Tamaño", 80, HorizontalAlignment.Right);
            foreach (var g in games.Where(g => g.Installed && g.IsSteam).OrderByDescending(g => g.SizeOnDisk))
                _games.Items.Add(new ListViewItem(new[] { g.Name, g.LastPlayed.HasValue ? g.LastPlayed.Value.ToString("dd/MM/yyyy") : "Nunca", MainForm.FormatSize(g.SizeOnDisk) }) { Tag = g });
            _left.Columns.Add("Restos sin juego instalado", 220);
            _left.Columns.Add("Tipo", 140);
            _left.Columns.Add("Tamaño", 80, HorizontalAlignment.Right);
            _left.ShowItemToolTips = true;

            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(14, 12, 14, 0) };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            split.Controls.Add(_games, 0, 0);
            split.Controls.Add(_left, 1, 0);
            _delete = MakeButton("Enviar restos marcados a la papelera", delegate { Delete(); });
            Controls.Add(split);
            Controls.Add(MakeBar(MakeButton("Desinstalar juego…", delegate { if (_games.SelectedItems.Count > 0) uninstall((Game)_games.SelectedItems[0].Tag); }),
                MakeButton("Abrir resto", delegate { OpenSelected(); }), _delete, _total));
            _left.ItemChecked += delegate { UpdateTotal(); };
            _delete.Enabled = false;
            Shown += delegate { Search(); };
        }

        private void Search()
        {
            _left.Items.Clear();
            _total.Text = "Buscando restos…";
            Background(() => SteamLibrary.GetLibraryFolders(_steamPath).SelectMany(DiskCleanup.Find).OrderByDescending(l => l.Size).ToList(), list =>
            {
                foreach (var l in list)
                    _left.Items.Add(new ListViewItem(new[] { l.AppId > 0 ? _nameOf(l.AppId) : Path.GetFileName(l.Path), l.Kind, MainForm.FormatSize(l.Size) })
                        { Tag = l, ToolTipText = l.Path + "\nModificado: " + l.Modified.ToString("dd/MM/yyyy") });
                UpdateTotal();
            }, ex => _total.Text = ex.Message);
        }

        private List<Leftover> Checked { get { return _left.CheckedItems.Cast<ListViewItem>().Select(i => (Leftover)i.Tag).ToList(); } }

        private void UpdateTotal()
        {
            var c = Checked;
            _delete.Enabled = c.Count > 0;
            _total.Text = c.Count > 0 ? "Marcado: " + MainForm.FormatSize(c.Sum(l => l.Size))
                : "Restos: " + MainForm.FormatSize(_left.Items.Cast<ListViewItem>().Sum(i => ((Leftover)i.Tag).Size)) + ". Pueden contener mods o partidas: revísalos antes.";
        }

        private void OpenSelected()
        {
            if (_left.SelectedItems.Count > 0) System.Diagnostics.Process.Start("explorer.exe", "\"" + ((Leftover)_left.SelectedItems[0].Tag).Path + "\"");
        }

        private void Delete()
        {
            if (SteamLauncher.IsSteamRunning()) { Tell("Cierra Steam antes de borrar restos."); return; }
            var items = Checked;
            if (!Ask("¿Enviar a la papelera " + items.Count + " carpeta(s), " + MainForm.FormatSize(items.Sum(l => l.Size)) + "?\n\n"
                + string.Join("\n", items.Take(12).Select(l => "• " + Path.GetFileName(l.Path) + "  (" + l.Kind.ToLower() + ")")) + (items.Count > 12 ? "\n…" : ""))) return;
            foreach (var l in items)
            {
                try
                {
                    // Puede haberse instalado algo desde que se hizo la lista.
                    if (!DiskCleanup.IsStillLeftover(l)) continue;
                    // Con diálogos: si algo no cabe en la papelera, Windows pregunta antes de borrarlo del todo.
                    FileSystem.DeleteDirectory(l.Path, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                }
                catch (Exception ex) { Log.Error("Borrar " + l.Path, ex); Tell("No se pudo borrar " + l.Path + ": " + ex.Message); }
            }
            Search();
        }
    }
}
