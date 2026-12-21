using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Steamnt.UI;

namespace Steamnt
{
    internal static class Program
    {
        private const string ShowEvent = "steamnt-show";

        [STAThread]
        private static void Main(string[] args)
        {
            bool fromStartup = System.Array.IndexOf(args, Startup.Arg) >= 0;
            bool created;
            using (new Mutex(true, "steamnt-single-instance", out created))
            {
                if (!created)
                {
                    // Ya está abierto (quizá en la bandeja): se le pide que se muestre.
                    EventWaitHandle ev;
                    if (EventWaitHandle.TryOpenExisting(ShowEvent, out ev)) using (ev) ev.Set();
                    return;
                }
                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Info("Error no controlado: " + e.ExceptionObject);
                Application.ThreadException += (s, e) =>
                {
                    Log.Error("Interfaz", e.Exception);
                    MessageBox.Show(e.Exception.Message + "\n\nDetalles en " + Log.FilePath, "steamn't", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                try { Startup.Refresh(); } catch (Exception ex) { Log.Error("Inicio con Windows", ex); }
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

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
    }
}
