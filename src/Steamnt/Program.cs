using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Steamnt.UI;
using Steamnt.Updates;

namespace Steamnt
{
    internal static class Program
    {
        private const string ShowEvent = "steamnt-show";

        [STAThread]
        private static void Main(string[] args)
        {
            if (System.Array.IndexOf(args, SelfUpdate.Arg) >= 0) WaitForPrevious();
            bool fromStartup = System.Array.IndexOf(args, Startup.Arg) >= 0;
            bool created;
            using (new Mutex(true, "steamnt-single-instance", out created))
            {
                if (!created)
                {
                    // Ya está abierto (quizá en la bandeja): se le pide que se muestre.
                    if (System.Array.IndexOf(args, Installer.UninstallArg) >= 0)
                    {
                        MessageBox.Show("Cierra steamn't antes de desinstalarlo (bandeja → Salir).", "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    EventWaitHandle ev;
                    if (EventWaitHandle.TryOpenExisting(ShowEvent, out ev)) using (ev) ev.Set();
                    return;
                }
                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (System.Array.IndexOf(args, Installer.UninstallArg) >= 0) { Installer.UninstallWithPrompt(); return; }
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Info("Error no controlado: " + e.ExceptionObject);
                Application.ThreadException += (s, e) =>
                {
                    Log.Error("Interfaz", e.Exception);
                    MessageBox.Show(e.Exception.Message + "\n\nDetalles en " + Log.FilePath, "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                SelfUpdate.CleanUp(Application.ExecutablePath);
                try { Startup.Refresh(); Installer.Refresh(); } catch (Exception ex) { Log.Error("Inicio con Windows", ex); }
                var form = new MainForm();
                if (fromStartup) form.StartHidden(); // al arrancar el PC, a la bandeja
                using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent))
                {
                    var wait = ThreadPool.RegisterWaitForSingleObject(show, delegate { form.ShowFromOtherThread(); }, null, -1, false);
                    Application.Run(form);
                    wait.Unregister(null);
                }
            }
        }

        /// <summary>Tras actualizarse, la copia anterior tarda un momento en cerrarse.</summary>
        private static void WaitForPrevious()
        {
            for (int i = 0; i < 60; i++)
            {
                Mutex m;
                if (!Mutex.TryOpenExisting("steamnt-single-instance", out m)) return;
                m.Dispose();
                Thread.Sleep(250);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
    }
}
