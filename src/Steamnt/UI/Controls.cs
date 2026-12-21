using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using Steamnt.Library;

namespace Steamnt.UI
{
    /// <summary>Botón plano redondeado (principal en color de acento o secundario translúcido).</summary>
    internal sealed class FlatButton : Control
    {
        private bool _hover, _down;

        public bool Primary { get; set; }

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Color.Transparent;
            ForeColor = Color.White;
            Font = Theme.Button;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill;
            if (!Enabled) fill = Color.FromArgb(25, 255, 255, 255);
            else if (Primary) fill = _down ? Theme.Accent : (_hover ? Theme.AccentHover : Theme.Accent);
            else fill = Color.FromArgb(_down ? 70 : (_hover ? 55 : 32), 255, 255, 255);

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.RoundRect(r, Math.Min(7, Height / 2)))
            using (var b = new SolidBrush(fill))
                g.FillPath(b, path);

            TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Barra superior: marca a la izquierda y accesos web a la derecha.</summary>
    internal sealed class NavBar : Control
    {
        public readonly FlatButton Store = new FlatButton { Text = "🛒  Tienda" };
        public readonly FlatButton Friends = new FlatButton { Text = "👥  Amigos" };

        public NavBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            Height = 52;
            Controls.Add(Store);
            Controls.Add(Friends);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int h = Height - 16, w = h * 3, pad = 16;
            Friends.SetBounds(Width - pad - w, 8, w, h);
            Store.SetBounds(Friends.Left - 8 - w, 8, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Surface);
            using (var p = new Pen(Theme.Border)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);

            const TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            var r = new Rectangle(22, 0, 400, Height);
            int w = TextRenderer.MeasureText(g, "steam", Theme.Brand, Size.Empty, f).Width;
            TextRenderer.DrawText(g, "steam", Theme.Brand, r, Theme.Text, f);
            r.X += w;
            TextRenderer.DrawText(g, "n't", Theme.Brand, r, Theme.Accent, f);
        }
    }

    /// <summary>Cabecera con el juego seleccionado sobre su imagen de fondo difuminada.</summary>
    internal sealed class DetailsPanel : Control
    {
        private const int BgWidth = 960; // la imagen de fondo se guarda reducida: ~1 MB

        private Game _game;
        private Bitmap _bg;
        private Bitmap _fallback; // miniatura ajena (no se libera aquí)

        public readonly FlatButton Play = new FlatButton { Primary = true, Text = "▶  JUGAR" };
        public readonly FlatButton Folder = new FlatButton { Text = "Carpeta" };
        public readonly FlatButton StorePage = new FlatButton { Text = "Página de la tienda" };
        public readonly FlatButton UpdateGame = new FlatButton { Text = "Actualizar" };
        public readonly FlatButton More = new FlatButton { Text = "Más…" };

        public DetailsPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Height = 150;
            Controls.AddRange(new Control[] { Play, UpdateGame, Folder, StorePage, More });
            LayoutButtons();
        }

        public Game Game { get { return _game; } }

        /// <summary>Dato adicional al final de la línea (logros).</summary>
        public string Extra;

        public void SetGame(Game game, string heroPath, Bitmap fallback)
        {
            bool sameBg = _game != null && game != null && _game.AppId == game.AppId && _bg != null;
            _game = game;
            _fallback = fallback;
            if (!sameBg)
            {
                if (_bg != null) { _bg.Dispose(); _bg = null; }
                if (heroPath != null) _bg = LoadScaled(heroPath);
            }
            bool has = game != null;
            Play.Visible = UpdateGame.Visible = Folder.Visible = StorePage.Visible = More.Visible = has;
            if (has)
            {
                Play.Text = game.Updating ? (game.Installed ? "ACTUALIZANDO…" : "INSTALANDO…")
                    : !game.Installed ? "⬇  INSTALAR"
                    : game.UpdatePending ? "⬇  ACTUALIZAR" : "▶  JUGAR";
                Play.Enabled = !game.Updating;
                Play.Invalidate();
                Folder.Enabled = game.Installed;
                UpdateGame.Enabled = game.IsSteam && game.Installed && !game.Updating;
                StorePage.Enabled = game.IsSteam;
            }
            Invalidate();
        }

        /// <summary>Se usa cuando llega la miniatura después de seleccionar el juego.</summary>
        public void SetFallback(Bitmap fallback)
        {
            _fallback = fallback;
            if (_bg == null) Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutButtons(); }

        private void LayoutButtons()
        {
            int pad = 24;
            Play.SetBounds(Width - pad - 170, (Height - 46) / 2 - 6, 170, 46);
            int x = pad, y = Height - 44;
            foreach (var b in new[] { UpdateGame, Folder, StorePage, More })
            {
                int w = TextRenderer.MeasureText(b.Text, b.Font).Width + 26;
                b.SetBounds(x, y, w, 28);
                x += w + 8;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            var img = (Image)_bg ?? _fallback;
            if (img != null)
            {
                g.InterpolationMode = _bg != null ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear;
                float s = Math.Max((float)Width / img.Width, (float)Height / img.Height);
                float w = img.Width * s, h = img.Height * s;
                g.DrawImage(img, (Width - w) / 2, (Height - h) / 3, w, h);

                var full = new Rectangle(0, 0, Width, Height);
                using (var lr = new LinearGradientBrush(full, Color.FromArgb(240, Theme.Bg), Color.FromArgb(_bg != null ? 120 : 175, Theme.Bg), 0f))
                    g.FillRectangle(lr, full);
                var bottom = new Rectangle(0, Height - 50, Width, 50);
                using (var bb = new LinearGradientBrush(bottom, Color.FromArgb(0, Theme.Bg), Theme.Bg, 90f))
                    g.FillRectangle(bb, bottom.X, bottom.Y + 1, bottom.Width, bottom.Height);
            }

            if (_game == null)
            {
                TextRenderer.DrawText(g, "steamn't", Theme.Title, new Point(24, 22), Theme.Text);
                TextRenderer.DrawText(g, "Tu biblioteca, sin el peso.", Theme.Ui, new Point(28, 66), Theme.Muted);
                return;
            }

            int maxW = Play.Left - 48;
            TextRenderer.DrawText(g, _game.Name, Theme.Title, new Rectangle(22, 16, maxW, 44), Theme.Text,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

            // Línea de metadatos con colores por segmento.
            var parts = new List<KeyValuePair<string, Color>>();
            if (_game.Live != null)
            {
                Theme.DrawProgress(g, new Rectangle(26, 90, Math.Min(420, Math.Max(60, maxW - 26)), 6), _game.Live);
                parts.Add(new KeyValuePair<string, Color>("● " + MainForm.DescribeProgress(_game.Live), Theme.StatusColor(_game)));
            }
            else parts.Add(new KeyValuePair<string, Color>("● " + _game.Status, Theme.StatusColor(_game)));
            if (_game.Installed && _game.SizeOnDisk > 0) parts.Add(Meta(MainForm.FormatSize(_game.SizeOnDisk)));
            if (_game.PlaytimeMinutes > 0) parts.Add(Meta(MainForm.FormatPlaytime(_game.PlaytimeMinutes) + " jugadas"));
            if (_game.LastPlayed.HasValue) parts.Add(Meta("Última partida " + _game.LastPlayed.Value.ToString("dd/MM/yyyy")));
            if (!string.IsNullOrEmpty(Extra)) parts.Add(Meta(Extra));
            if (!_game.IsSteam) parts.Add(Meta(_game.Source));
            if (!_game.Mine && !string.IsNullOrEmpty(_game.Owner))
                parts.Add(new KeyValuePair<string, Color>("Familia · " + _game.Owner, Theme.Family));

            int x = 26, y = 64;
            const TextFormatFlags f = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                {
                    TextRenderer.DrawText(g, "  ·  ", Theme.Ui, new Point(x, y), Theme.Border, f);
                    x += TextRenderer.MeasureText(g, "  ·  ", Theme.Ui, Size.Empty, f).Width;
                }
                if (x > maxW) break;
                TextRenderer.DrawText(g, parts[i].Key, Theme.Ui, new Point(x, y), parts[i].Value, f);
                x += TextRenderer.MeasureText(g, parts[i].Key, Theme.Ui, Size.Empty, f).Width;
            }
        }

        private static KeyValuePair<string, Color> Meta(string s) { return new KeyValuePair<string, Color>(s, Theme.Muted); }

        private static Bitmap LoadScaled(string path)
        {
            try
            {
                using (var ms = new MemoryStream(File.ReadAllBytes(path)))
                using (var src = Image.FromStream(ms))
                {
                    int w = Math.Min(BgWidth, src.Width);
                    int h = Math.Max(1, src.Height * w / src.Width);
                    var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.DrawImage(src, 0, 0, w, h);
                    }
                    return bmp;
                }
            }
            catch { return null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _bg != null) { _bg.Dispose(); _bg = null; }
            base.Dispose(disposing);
        }
    }
}
