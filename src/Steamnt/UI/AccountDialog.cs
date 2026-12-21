using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Steamnt.UI
{
    /// <summary>Pide la clave de la Web API y, opcionalmente, el token para la biblioteca familiar.</summary>
    internal static class AccountDialog
    {
        private const string KeyUrl = "https://steamcommunity.com/dev/apikey";
        private const string TokenUrl = "https://store.steampowered.com/pointssummary/ajaxgetasyncconfig";

        public static bool Show(IWin32Window owner, Settings s)
        {
            using (var f = new Form())
            {
                f.Text = "Biblioteca completa";
                f.Font = new Font("Segoe UI", 9f);
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.AutoScaleDimensions = new SizeF(96f, 96f);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.ClientSize = new Size(520, 300);

                int y = 12;
                var intro = new Label
                {
                    Left = 12, Top = y, Width = 496, Height = 34,
                    Text = "Para ver los juegos no instalados y los de tu familia, steamn't consulta la Web API de Steam. " +
                           "Los datos se guardan cifrados y solo en este equipo (steamnt.ini).",
                };
                y += 42;

                var keyLabel = new Label { Left = 12, Top = y, Width = 300, Height = 18, Text = "Clave de la Web API:" };
                var keyLink = Link("Obtener clave", KeyUrl, 400, y);
                y += 20;
                var key = new TextBox { Left = 12, Top = y, Width = 496, Text = s.WebApiKey, UseSystemPasswordChar = true };
                y += 36;

                var tokLabel = new Label { Left = 12, Top = y, Width = 380, Height = 18, Text = "Token de acceso (opcional, familia exacta):" };
                var tokLink = Link("Obtener token", TokenUrl, 400, y);
                y += 20;
                var tok = new TextBox { Left = 12, Top = y, Width = 496, Text = s.WebAccessToken, UseSystemPasswordChar = true };
                y += 26;
                var tokHelp = new Label
                {
                    Left = 12, Top = y, Width = 496, Height = 48, ForeColor = SystemColors.GrayText,
                    Text = "Con la sesión de Steam iniciada en el navegador, abre el enlace y copia el valor de \"webapi_token\". " +
                           "Caduca al cabo de un tiempo; sin él, la familia se calcula con los perfiles públicos de cada miembro.",
                };

                var ok = new Button { Text = "Guardar", DialogResult = DialogResult.OK, Left = 352, Top = 262, Width = 75 };
                var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Left = 433, Top = 262, Width = 75 };
                f.Controls.AddRange(new Control[] { intro, keyLabel, keyLink, key, tokLabel, tokLink, tok, tokHelp, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                Theme.Apply(f);

                if (f.ShowDialog(owner) != DialogResult.OK) return false;
                s.WebApiKey = key.Text.Trim();
                s.WebAccessToken = tok.Text.Trim();
                s.Save();
                return true;
            }
        }

        private static LinkLabel Link(string text, string url, int left, int top)
        {
            var l = new LinkLabel { Text = text, Left = left, Top = top, Width = 108, Height = 18, TextAlign = ContentAlignment.TopRight };
            l.LinkClicked += delegate
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            };
            return l;
        }
    }
}
