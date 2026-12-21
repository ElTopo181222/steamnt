using System.Drawing;
using System.Windows.Forms;

namespace Steamnt.UI
{
    internal static class InputDialog
    {
        /// <summary>Devuelve el texto introducido o null si se cancela.</summary>
        public static string Show(IWin32Window owner, string title, string prompt, string initial)
        {
            using (var f = new Form())
            {
                f.Text = title;
                f.Font = new Font("Segoe UI", 9f);
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.AutoScaleDimensions = new SizeF(96f, 96f);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.ClientSize = new Size(420, 130);

                var label = new Label { Text = prompt, Left = 12, Top = 12, Width = 396, Height = 36 };
                var box = new TextBox { Text = initial ?? "", Left = 12, Top = 52, Width = 396 };
                var ok = new Button { Text = "Aceptar", DialogResult = DialogResult.OK, Left = 252, Top = 90, Width = 75 };
                var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Left = 333, Top = 90, Width = 75 };
                f.Controls.AddRange(new Control[] { label, box, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                Theme.Apply(f);

                return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
            }
        }
    }
}
