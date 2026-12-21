using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace Steamnt.UI
{
    /// <summary>Base de las ventanas secundarias: estilo oscuro, Escape para cerrar y trabajo en segundo plano.</summary>
    internal class DarkForm : Form
    {
        protected DarkForm(string title, int width, int height)
        {
            Text = title;
            Font = Theme.Ui;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            ClientSize = new Size(width, height);
            MinimumSize = new Size(Math.Min(width, 480), Math.Min(height, 300));
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (ArgumentException) { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); return; }
            base.OnKeyDown(e);
        }

        /// <summary>Ejecuta work en otro hilo y done en el de la ventana, si sigue abierta.</summary>
        protected void Background<T>(Func<T> work, Action<T> done, Action<Exception> failed)
        {
            new Thread(() =>
            {
                T result = default(T);
                Exception error = null;
                try { result = work(); }
                catch (Exception ex) { error = ex; Log.Error(Text, ex); }
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        if (error == null) done(result); else failed(error);
                    }));
                }
                catch (InvalidOperationException) { } // se cerró entretanto
            }) { IsBackground = true, Name = "dialog" }.Start();
        }

        protected static Button MakeButton(string text, EventHandler click)
        {
            var b = new DarkButton
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 0, 8, 0),
                FlatStyle = FlatStyle.Flat, BackColor = Theme.Hover, ForeColor = Color.White,
            };
            b.FlatAppearance.BorderColor = Theme.Border;
            if (click != null) b.Click += click;
            return b;
        }

        protected static Label MakeLabel(string text, Color color)
        {
            return new Label { Text = text, ForeColor = color, AutoSize = true, Margin = new Padding(0, 0, 0, 6), UseMnemonic = false };
        }

        /// <summary>Fila de botones al pie.</summary>
        protected static FlowLayoutPanel MakeBar(params Control[] items)
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(14, 10, 14, 12), WrapContents = true };
            bar.Controls.AddRange(items);
            return bar;
        }

        protected bool Ask(string text)
        {
            return MessageBox.Show(this, text, "steamn't", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        protected void Tell(string text) { MessageBox.Show(this, text, "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }

    /// <summary>Botón plano que sigue siendo legible desactivado (Windows pinta el texto casi negro).</summary>
    internal sealed class DarkButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }
            e.Graphics.Clear(Theme.Surface);
            using (var p = new Pen(Theme.Border)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Color.FromArgb(0x5C, 0x63, 0x6F), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Lista de detalles con cabecera oscura; la primera columna ocupa el ancho sobrante.</summary>
    internal sealed class DarkList : ListView
    {
        private bool _fitting;

        public DarkList()
        {
            DoubleBuffered = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            OwnerDraw = true;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            Dock = DockStyle.Fill;
            DrawItem += (s, e) => e.DrawDefault = true;
            DrawSubItem += (s, e) => e.DrawDefault = true;
            DrawColumnHeader += (s, e) =>
            {
                using (var b = new SolidBrush(Theme.Surface)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, e.Header.Text.ToUpperInvariant(), Theme.SmallBold, Rectangle.Inflate(e.Bounds, -6, 0), Theme.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                    (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkScrollbars(this);
            SendMessage(Handle, 0x127, (IntPtr)0x10001, IntPtr.Zero); // sin recuadro de foco punteado
            Fit();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        protected override void OnResize(EventArgs e) { base.OnResize(e); Fit(); }

        public void Fit()
        {
            if (_fitting || Columns.Count == 0 || !IsHandleCreated) return;
            _fitting = true;
            int others = 0;
            for (int i = 1; i < Columns.Count; i++) others += Columns[i].Width;
            Columns[0].Width = Math.Max(120, ClientSize.Width - others);
            _fitting = false;
        }
    }
}
