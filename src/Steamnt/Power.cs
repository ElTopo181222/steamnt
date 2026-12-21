using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Steamnt.UI;

namespace Steamnt
{
    /// <summary>Apagado del equipo tras la actualización programada, con cuenta atrás cancelable.</summary>
    internal static class Power
    {
        /// <summary>Tiempo sin tocar teclado ni ratón.</summary>
        public static TimeSpan UserIdle
        {
            get
            {
                var li = new LastInput { Size = (uint)Marshal.SizeOf(typeof(LastInput)) };
                if (!GetLastInputInfo(ref li)) return TimeSpan.Zero;
                return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.Time));
            }
        }

        /// <summary>Muestra la cuenta atrás. Devuelve false si se cancela o si alguien usa el equipo.</summary>
        public static bool Countdown(int seconds)
        {
            using (var f = new Form())
            {
                f.Text = "steamn't";
                f.Font = Theme.Ui;
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.AutoScaleDimensions = new SizeF(96f, 96f);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.MinimizeBox = f.MaximizeBox = false;
                f.TopMost = true;
                f.ClientSize = new Size(380, 110);
                var label = new Label { Left = 16, Top = 18, Width = 348, Height = 36 };
                var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Left = 275, Top = 68, Width = 90 };
                f.Controls.Add(label);
                f.Controls.Add(cancel);
                f.CancelButton = cancel;
                Theme.Apply(f);

                int left = seconds;
                Action show = () => label.Text = "Actualización terminada. El PC se apagará en " + left + " segundos.";
                show();
                using (var t = new Timer { Interval = 1000 })
                {
                    t.Tick += delegate
                    {
                        left--;
                        if (left <= 0) { f.DialogResult = DialogResult.OK; return; }
                        if (left < seconds - 2 && UserIdle.TotalSeconds < 1.5) { f.DialogResult = DialogResult.Cancel; return; }
                        show();
                    };
                    t.Start();
                    return f.ShowDialog() == DialogResult.OK;
                }
            }
        }

        public static void Shutdown()
        {
            Log.Info("Apagando el equipo tras la actualización programada.");
            string exe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            Process.Start(new ProcessStartInfo(exe, "/s /t 0") { UseShellExecute = false, CreateNoWindow = true }).Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { public uint Size; public uint Time; }

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LastInput li);
    }
}