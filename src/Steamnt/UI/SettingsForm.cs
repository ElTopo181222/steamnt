using System;
using System.Drawing;
using System.Windows.Forms;

namespace Steamnt.UI
{
    /// <summary>Todos los ajustes en una ventana. Cada cambio se guarda al momento.</summary>
    internal sealed class SettingsForm : DarkForm
    {
        private readonly Settings _s;
        private readonly FlowLayoutPanel _flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(22, 10, 22, 18),
        };

        public SettingsForm(Settings s, Action account, Action hotkeyChanged) : base("Ajustes", 560, 640)
        {
            _s = s;
            Controls.Add(_flow);
            _flow.HandleCreated += delegate { Theme.DarkScrollbars(_flow); };

            Section("Steam");
            Check("Cerrar Steam al salir del juego", s.CloseSteamOnGameExit, v => s.CloseSteamOnGameExit = v);
            Check("Cerrar Steam al terminar de actualizar", s.CloseSteamOnUpdateFinished, v => s.CloseSteamOnUpdateFinished = v);
            Note("Solo si lo abrió steamn't.");
            Field("Argumentos de arranque de Steam", s.SteamArgs, 480, v => { s.SteamArgs = v; return true; });

            Section("Actualizaciones");
            Number("Buscar actualizaciones cada (horas, 0 = nunca)", s.CheckUpdatesHours, 0, 168, v => s.CheckUpdatesHours = v);
            Check("Actualizar todo cada día a esta hora:", s.ScheduledUpdate, v => { s.ScheduledUpdate = v; s.ScheduledLastRun = ""; });
            Field(null, s.ScheduledTime, 80, v =>
            {
                TimeSpan t;
                if (!Settings.TryParseTime(v, out t)) return false;
                s.ScheduledTime = t.ToString(@"hh\:mm");
                s.ScheduledLastRun = "";
                return true;
            });
            Check("Apagar el PC al terminar la actualización diaria", s.ScheduledShutdown, v => s.ScheduledShutdown = v);
            Note("El PC y steamn't deben estar encendidos. No se apaga si alguien lo está usando.");

            Section("steamn't");
            bool startup = false;
            try { startup = Startup.IsEnabled; } catch (Exception ex) { Log.Error("Inicio con Windows", ex); }
            Check("Iniciar con Windows", startup, v => Startup.Set(v));
            Check("Seguir en la bandeja al cerrar la ventana", s.CloseToTray, v => s.CloseToTray = v);
            Check("Minimizar al jugar", s.MinimizeOnPlay, v => s.MinimizeOnPlay = v);
            Check("Notificaciones", s.Notifications, v => s.Notifications = v);
            Check("Controlar con mando", s.Gamepad, v => s.Gamepad = v);
            Note("A: jugar · X: actualizar · Y: favorito · LB/RB: filtro · Start: cuadrícula");
            Check("Avisar de versiones nuevas de steamn't", s.CheckSelfUpdate, v => s.CheckSelfUpdate = v);
            Field("Atajo para abrir y buscar (vacío = ninguno)", s.Hotkey, 160, v =>
            {
                Keys key;
                int mods;
                if (v.Length > 0 && !HotKey.TryParse(v, out mods, out key)) return false;
                s.Hotkey = v;
                hotkeyChanged();
                return true;
            });

            Section("Cuenta");
            var b = MakeButton("Biblioteca completa, familia y logros (Web API)…", delegate { account(); });
            _flow.Controls.Add(b);
        }

        private void Section(string title)
        {
            var l = MakeLabel(title, Theme.AccentHover);
            l.Font = Theme.UiSemibold;
            l.Margin = new Padding(0, 14, 0, 8);
            _flow.Controls.Add(l);
        }

        private void Note(string text)
        {
            var l = MakeLabel(text, Theme.Muted);
            l.Margin = new Padding(18, 0, 0, 8);
            _flow.Controls.Add(l);
        }

        private void Check(string text, bool value, Action<bool> set)
        {
            var c = new CheckBox { Text = text, Checked = value, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
            c.CheckedChanged += delegate
            {
                try { set(c.Checked); _s.Save(); }
                catch (Exception ex) { Log.Error(text, ex); Tell("No se pudo cambiar: " + ex.Message); }
            };
            _flow.Controls.Add(c);
        }

        private void Number(string text, int value, int min, int max, Action<int> set)
        {
            _flow.Controls.Add(MakeLabel(text, Theme.Text));
            var n = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Min(max, Math.Max(min, value)), Width = 80, BackColor = Theme.SurfaceAlt, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 0, 0, 10) };
            n.ValueChanged += delegate { set((int)n.Value); _s.Save(); };
            _flow.Controls.Add(n);
        }

        /// <summary>set devuelve false si el texto no vale: se marca en rojo y no se guarda.</summary>
        private void Field(string label, string value, int width, Func<string, bool> set)
        {
            if (label != null) _flow.Controls.Add(MakeLabel(label, Theme.Text));
            var t = new TextBox { Text = value, Width = width, BackColor = Theme.SurfaceAlt, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(label == null ? 18 : 0, 0, 0, 10) };
            t.TextChanged += delegate
            {
                bool ok = set(t.Text.Trim());
                t.ForeColor = ok ? Theme.Text : Theme.Red;
                if (ok) _s.Save();
            };
            _flow.Controls.Add(t);
        }
    }
}
