using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;
using Steamnt.Library;

namespace Steamnt.UI
{
    /// <summary>Vista de portadas. Solo dibuja y mantiene en memoria lo que está a la vista.</summary>
    internal sealed class GameGrid : ScrollableControl
    {
        private const int MaxCovers = 120;

        private readonly Size _cover;
        private readonly int _gap, _caption;
        private List<Game> _games = new List<Game>();
        private readonly HashSet<int> _sel = new HashSet<int>(); // AppIds marcados
        private int _selected = -1, _anchor = -1, _hover = -1;   // índices: el activo, el origen de Mayús y el señalado

        private readonly Func<int, Size, Bitmap> _load; // se llama en otro hilo; null si no hay portada
        private readonly Dictionary<int, Bitmap> _covers = new Dictionary<int, Bitmap>();
        private readonly LinkedList<int> _recent = new LinkedList<int>();
        private readonly Stack<int> _queue = new Stack<int>();
        private readonly HashSet<int> _queued = new HashSet<int>();
        private bool _loading;

        public event Action<ICollection<int>, int> SelectionChanged; // marcados y activo
        public event Action Activated;
        public Func<Game, bool> IsFavorite = g => false;
        public Func<int, Bitmap> Fallback = id => null; // miniatura horizontal ya cargada

        public GameGrid(float scale, Func<int, Size, Bitmap> load)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            _cover = new Size((int)(150 * scale), (int)(225 * scale));
            _gap = (int)(18 * scale);
            _caption = (int)(40 * scale);
            _load = load;
            BackColor = Theme.Bg;
            AutoScroll = true;
            TabStop = true;
        }

        private int Columns { get { return Math.Max(1, (ClientSize.Width - _gap) / (_cover.Width + _gap)); } }
        private int RowHeight { get { return _cover.Height + _caption + _gap; } }

        public void SetGames(List<Game> games, IEnumerable<int> marked, Game selected)
        {
            _sel.Clear();
            _sel.UnionWith(marked);
            _games = games;
            _hover = -1;
            _selected = selected != null ? games.FindIndex(g => g.AppId == selected.AppId) : -1;
            _anchor = _selected;
            UpdateScroll();
            Invalidate();
        }

        private void UpdateScroll()
        {
            int rows = (_games.Count + Columns - 1) / Columns;
            VerticalScroll.SmallChange = RowHeight / 3;
            AutoScrollMinSize = new Size(1, rows * RowHeight + _gap);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateScroll(); }

        private Rectangle CellAt(int i)
        {
            int cols = Columns;
            int left = Math.Max(_gap, (ClientSize.Width - cols * (_cover.Width + _gap) + _gap) / 2);
            return new Rectangle(left + i % cols * (_cover.Width + _gap), _gap + i / cols * RowHeight + AutoScrollPosition.Y,
                _cover.Width, _cover.Height + _caption);
        }

        private int HitTest(Point p)
        {
            int row = (p.Y - AutoScrollPosition.Y - _gap) / RowHeight;
            for (int i = Math.Max(0, row * Columns); i < Math.Min(_games.Count, (row + 1) * Columns); i++)
                if (CellAt(i).Contains(p)) return i;
            return -1;
        }

        public void RevealSelected() { Reveal(_selected); }

        private void Reveal(int i)
        {
            if (i < 0 || i >= _games.Count) return;
            var c = CellAt(i);
            int y = -AutoScrollPosition.Y;
            if (c.Top < 0) AutoScrollPosition = new Point(0, y + c.Top - _gap);
            else if (c.Bottom > ClientSize.Height) AutoScrollPosition = new Point(0, y + c.Bottom - ClientSize.Height + _gap);
            Invalidate();
        }

        /// <summary>Marca como en el Explorador: Ctrl alterna y Mayús extiende desde el último clic normal.</summary>
        private void SelectIndex(int i, bool ctrl, bool shift)
        {
            if (i < 0 || i >= _games.Count) return;
            int id = _games[i].AppId;
            if (shift && _anchor >= 0)
            {
                if (!ctrl) _sel.Clear();
                for (int k = Math.Min(_anchor, i); k <= Math.Min(_games.Count - 1, Math.Max(_anchor, i)); k++) _sel.Add(_games[k].AppId);
            }
            else if (ctrl)
            {
                if (_sel.Contains(id) && _sel.Count > 1) _sel.Remove(id); else _sel.Add(id);
                _anchor = i;
            }
            else
            {
                if (i == _selected && _sel.Count == 1 && _sel.Contains(id)) return;
                _sel.Clear();
                _sel.Add(id);
                _anchor = i;
            }
            SetActive(_sel.Contains(id) ? i : _games.FindIndex(g => _sel.Contains(g.AppId)));
        }

        private void SetActive(int i)
        {
            _selected = i;
            Invalidate();
            var h = SelectionChanged;
            if (h != null) h(_sel, _games[i].AppId);
        }

        /// <summary>Mueve la selección con una tecla de dirección. Devuelve false si la tecla no es de navegación.</summary>
        public bool Navigate(Keys key, bool shift)
        {
            int cols = Columns, page = Math.Max(1, ClientSize.Height / RowHeight) * cols, last = _games.Count - 1, i = Math.Max(0, _selected);
            switch (key)
            {
                case Keys.Left: i--; break;
                case Keys.Right: i++; break;
                case Keys.Up: i -= cols; break;
                case Keys.Down: i = Math.Min(last, i + cols); break;
                case Keys.PageUp: i = Math.Max(0, i - page); break;
                case Keys.PageDown: i = Math.Min(last, i + page); break;
                case Keys.Home: i = 0; break;
                case Keys.End: i = last; break;
                default: return false;
            }
            SelectIndex(i, false, shift);
            Reveal(i);
            return true;
        }

        protected override bool IsInputKey(Keys k)
        {
            switch (k)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Enter:
                case Keys.Shift | Keys.Left: case Keys.Shift | Keys.Right: case Keys.Shift | Keys.Up: case Keys.Shift | Keys.Down: return true;
                default: return base.IsInputKey(k);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter) { if (_selected >= 0 && Activated != null) Activated(); }
            else if (e.Control && e.KeyCode == Keys.A && _games.Count > 0)
            {
                foreach (var g in _games) _sel.Add(g.AppId);
                SetActive(Math.Max(0, _selected));
            }
            else if (!Navigate(e.KeyCode, e.Shift)) { base.OnKeyDown(e); return; }
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int i = HitTest(e.Location);
            // El botón derecho sobre algo ya marcado conserva la selección para el menú.
            if (e.Button == MouseButtons.Right && i >= 0 && _sel.Contains(_games[i].AppId)) SetActive(i);
            else SelectIndex(i, e.Button == MouseButtons.Left && ModifierKeys.HasFlag(Keys.Control), e.Button == MouseButtons.Left && ModifierKeys.HasFlag(Keys.Shift));
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && HitTest(e.Location) >= 0 && Activated != null) Activated();
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(HitTest(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }
        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }

        private void SetHover(int i)
        {
            if (i == _hover) return;
            _hover = i;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            const TextFormatFlags text = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                                         TextFormatFlags.NoPadding;
            if (_games.Count == 0)
            {
                TextRenderer.DrawText(g, "No hay juegos que mostrar.", Theme.Ui, ClientRectangle, Theme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            int first = Math.Max(0, (-AutoScrollPosition.Y - _gap) / RowHeight) * Columns;
            for (int i = first; i < _games.Count; i++)
            {
                var c = CellAt(i);
                if (c.Top > ClientSize.Height) break;
                var game = _games[i];
                var r = new Rectangle(c.X, c.Y, _cover.Width, _cover.Height);

                Bitmap b = Cover(game.AppId);
                if (b != null) g.DrawImage(b, r);
                else
                {
                    using (var br = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(br, r);
                    Bitmap t = Fallback(game.AppId);
                    if (t != null)
                    {
                        int h = r.Width * t.Height / t.Width;
                        g.DrawImage(t, new Rectangle(r.X, r.Y + (r.Height - h) / 2, r.Width, h));
                    }
                    else TextRenderer.DrawText(g, game.Name, Theme.UiSemibold, Rectangle.Inflate(r, -10, -10), Theme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                }
                if (!game.Installed && i != _hover)
                    using (var br = new SolidBrush(Color.FromArgb(130, Theme.Bg))) g.FillRectangle(br, r);

                if (game.Live != null) Theme.DrawProgress(g, new Rectangle(r.X, r.Bottom - 6, r.Width, 6), game.Live);
                bool marked = _sel.Contains(game.AppId);
                if (marked || i == _hover)
                    using (var p = new Pen(marked ? Theme.Accent : Theme.Muted, marked ? 3 : 1))
                        g.DrawRectangle(p, r);

                var nr = new Rectangle(r.X, r.Bottom + 5, r.Width, _caption / 2);
                string name = IsFavorite(game) ? "★ " + game.Name : game.Name;
                TextRenderer.DrawText(g, name, Theme.Ui, nr, game.Installed ? Theme.Text : Theme.Muted, text);
                nr.Y += _caption / 2 - 2;
                TextRenderer.DrawText(g, game.Status, Theme.Small, nr, Theme.StatusColor(game), text);
            }
        }

        // ---------------- Portadas ----------------

        private Bitmap Cover(int id)
        {
            Bitmap b;
            if (_covers.TryGetValue(id, out b))
            {
                if (_recent.First.Value != id) { _recent.Remove(id); _recent.AddFirst(id); }
                return b;
            }
            lock (_queue)
            {
                if (!_queued.Add(id)) return null;
                _queue.Push(id); // pila: primero lo último que se ha visto
                if (_loading) return null;
                _loading = true;
            }
            new Thread(LoadLoop) { IsBackground = true, Name = "portraits", Priority = ThreadPriority.BelowNormal }.Start();
            return null;
        }

        private void LoadLoop()
        {
            while (true)
            {
                int id;
                lock (_queue)
                {
                    if (_queue.Count == 0) { _loading = false; return; }
                    id = _queue.Pop();
                }
                Bitmap b = null;
                try { b = _load(id, _cover); }
                catch (Exception ex) { Log.Error("Portada " + id, ex); }
                if (b == null) continue; // sigue en _queued: no se reintenta en esta sesión
                try { BeginInvoke((Action)(() => Store(id, b))); }
                catch (InvalidOperationException) { b.Dispose(); return; } // ventana cerrada
            }
        }

        private void Store(int id, Bitmap b)
        {
            if (IsDisposed || _covers.ContainsKey(id)) { b.Dispose(); return; }
            _covers[id] = b;
            _recent.AddFirst(id);
            if (_covers.Count > MaxCovers)
            {
                int old = _recent.Last.Value;
                _recent.RemoveLast();
                _covers[old].Dispose();
                _covers.Remove(old);
                lock (_queue) _queued.Remove(old);
            }
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var b in _covers.Values) b.Dispose();
                _covers.Clear();
            }
            base.Dispose(disposing);
        }
    }
}