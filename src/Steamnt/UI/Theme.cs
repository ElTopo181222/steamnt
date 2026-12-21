using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Steamnt.Library;

namespace Steamnt.UI
{
    /// <summary>Paleta, fuentes y utilidades de estilo. Todo GDI: sin coste extra de memoria.</summary>
    internal static class Theme
    {
        public static readonly Color Bg = Hex(0x101216);
        public static readonly Color Surface = Hex(0x171A1F);
        public static readonly Color SurfaceAlt = Hex(0x1B1F25);
        public static readonly Color RowAlt = Hex(0x13161B);
        public static readonly Color Hover = Hex(0x232831);
        public static readonly Color Selected = Hex(0x2A2848);
        public static readonly Color Border = Hex(0x2A2F38);
        public static readonly Color Text = Hex(0xE8EAEF);
        public static readonly Color Muted = Hex(0x8A919D);
        public static readonly Color Accent = Hex(0x8B6CFF);
        public static readonly Color AccentHover = Hex(0xA28BFF);
        public static readonly Color Family = Hex(0x36C9B8);
        public static readonly Color Green = Hex(0x4ADE80);
        public static readonly Color Amber = Hex(0xF5B83D);
        public static readonly Color Red = Hex(0xF87171);

        public static readonly Font Ui = new Font("Segoe UI", 9f);
        public static readonly Font UiSemibold = new Font("Segoe UI Semibold", 10f);
        public static readonly Font Small = new Font("Segoe UI", 8f);
        public static readonly Font SmallBold = new Font("Segoe UI Semibold", 8f);
        public static readonly Font Title = new Font("Segoe UI Semibold", 20f);
        public static readonly Font Brand = new Font("Segoe UI Semibold", 14f);
        public static readonly Font Button =new Font("Segoe UI Semibold", 9.5f);

        public static readonly ToolStripRenderer Renderer = new DarkRenderer();

        public static Color Hex(int rgb) { return Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        public static Color StatusColor(Game g)
        {
            if (g.Updating) return AccentHover;
            if (!g.Installed) return Muted;
            if (g.UpdatePending) return Amber;
            if ((g.StateFlags & 4) != 0) return Green;
            return Red;
        }

        /// <summary>Barra de progreso; sin porcentaje conocido se pinta entera y atenuada.</summary>
        public static void DrawProgress(Graphics g, Rectangle r, Launcher.AppProgress p)
        {
            using (var b = new SolidBrush(Border)) g.FillRectangle(b, r);
            Color c = p.Paused ? Amber : Accent;
            if (p.Percent < 0) c = Color.FromArgb(110, c);
            else r.Width = Math.Max(2, r.Width * p.Percent / 100);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, r);
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Colores oscuros para diálogos sencillos (labels, cajas, botones).</summary>
        public static void Apply(Control root)
        {
            root.BackColor = root is TextBox ? SurfaceAlt : (root is Form ? Surface : root.BackColor);
            root.ForeColor = Text;
            foreach (Control c in root.Controls)
            {
                var tb = c as TextBox;
                var bt = c as System.Windows.Forms.Button;
                var ll = c as LinkLabel;
                if (tb != null) { tb.BorderStyle = BorderStyle.FixedSingle; tb.BackColor = SurfaceAlt; tb.ForeColor = Text; }
                else if (bt != null)
                {
                    bt.FlatStyle = FlatStyle.Flat;
                    bt.FlatAppearance.BorderColor = Border;
                    bt.BackColor = bt.DialogResult == DialogResult.OK ? Accent : Hover;
                    bt.ForeColor = Color.White;
                }
                else if (ll != null) { ll.LinkColor = Accent; ll.ActiveLinkColor = AccentHover; ll.VisitedLinkColor = Accent; }
                else if (c.ForeColor != SystemColors.GrayText) c.ForeColor = Text;
                else c.ForeColor = Muted;
                if (c.HasChildren) Apply(c);
            }
            var f = root as Form;
            if (f != null)
            {
                if (f.IsHandleCreated) DarkTitleBar(f.Handle);
                else f.HandleCreated += delegate { DarkTitleBar(f.Handle); };
            }
        }

        // ---------------- Win32: barra de título y scrollbars oscuros ----------------

        public static void DarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
                int caption = Bg.R | (Bg.G << 8) | (Bg.B << 16); // COLORREF (Windows 11)
                DwmSetWindowAttribute(hwnd, 35, ref caption, 4);
            }
            catch { }
        }

        public static void DarkScrollbars(Control c)
        {
            try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { }
        }

        public static void SetCueBanner(TextBox box, string text)
        {
            try { SendMessage(box.Handle, 0x1501, (IntPtr)1, text); } catch { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, string lp);

        // ---------------- Renderer de barras y menús ----------------

        private sealed class DarkRenderer : ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                var fc = e.Item.ForeColor;
                e.TextColor = !e.Item.Enabled ? Muted : (fc.IsSystemColor ? Text : fc);
                base.OnRenderItemText(e);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = Muted;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                if (e.ToolStrip is ToolStripDropDown)
                {
                    using (var p = new Pen(Border))
                        e.Graphics.DrawRectangle(p, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
                }
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                var r = e.Item.ContentRectangle;
                using (var p = new Pen(Border))
                {
                    if (e.Vertical) e.Graphics.DrawLine(p, r.Width / 2, r.Top + 4, r.Width / 2, r.Bottom - 4);
                    else e.Graphics.DrawLine(p, r.Left + 4, r.Height / 2, r.Right - 4, r.Height / 2);
                }
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                r.Inflate(2, 2);
                using (var b = new SolidBrush(Accent)) e.Graphics.FillRectangle(b, r);
                TextRenderer.DrawText(e.Graphics, "✓", Ui, r, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        private sealed class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripGradientBegin { get { return Surface; } }
            public override Color ToolStripGradientMiddle { get { return Surface; } }
            public override Color ToolStripGradientEnd { get { return Surface; } }
            public override Color ToolStripBorder { get { return Surface; } }
            public override Color ToolStripDropDownBackground { get { return Surface; } }
            public override Color MenuStripGradientBegin { get { return Surface; } }
            public override Color MenuStripGradientEnd { get { return Surface; } }
            public override Color MenuBorder { get { return Border; } }
            public override Color MenuItemBorder { get { return Hover; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
            public override Color MenuItemPressedGradientBegin { get { return Hover; } }
            public override Color MenuItemPressedGradientMiddle { get { return Hover; } }
            public override Color MenuItemPressedGradientEnd { get { return Hover; } }
            public override Color ImageMarginGradientBegin { get { return Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Surface; } }
            public override Color ImageMarginGradientEnd { get { return Surface; } }
            public override Color ButtonSelectedHighlight { get { return Hover; } }
            public override Color ButtonSelectedBorder { get { return Hover; } }
            public override Color ButtonSelectedGradientBegin { get { return Hover; } }
            public override Color ButtonSelectedGradientMiddle { get { return Hover; } }
            public override Color ButtonSelectedGradientEnd { get { return Hover; } }
            public override Color ButtonPressedBorder { get { return Selected; } }
            public override Color ButtonPressedGradientBegin { get { return Selected; } }
            public override Color ButtonPressedGradientMiddle { get { return Selected; } }
            public override Color ButtonPressedGradientEnd { get { return Selected; } }
            public override Color ButtonCheckedGradientBegin { get { return Selected; } }
            public override Color ButtonCheckedGradientMiddle { get { return Selected; } }
            public override Color ButtonCheckedGradientEnd { get { return Selected; } }
            public override Color CheckBackground { get { return Accent; } }
            public override Color CheckSelectedBackground { get { return Accent; } }
            public override Color CheckPressedBackground { get { return Accent; } }
            public override Color SeparatorDark { get { return Border; } }
            public override Color SeparatorLight { get { return Border; } }
            public override Color StatusStripGradientBegin { get { return Bg; } }
            public override Color StatusStripGradientEnd { get { return Bg; } }
            public override Color OverflowButtonGradientBegin { get { return Surface; } }
            public override Color OverflowButtonGradientMiddle { get { return Surface; } }
            public override Color OverflowButtonGradientEnd { get { return Surface; } }
            public override Color GripDark { get { return Surface; } }
            public override Color GripLight { get { return Surface; } }
        }
    }
}
