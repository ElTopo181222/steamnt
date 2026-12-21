using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Steamnt.Launcher
{
    /// <summary>Manda la ventana principal de Steam a la bandeja cuando la abre una orden steam://.</summary>
    internal static class SteamWindow
    {
        private const uint WM_CLOSE = 0x0010;

        public static bool IsOpen { get { return Find() != IntPtr.Zero; } }

        /// <summary>Ejecuta las órdenes cerrando a la bandeja la ventana que provoquen. Bloquea unos segundos.</summary>
        public static void RunHidden(Action send)
        {
            if (IsOpen) { send(); return; } // el usuario ya la tenía abierta: no se toca

            bool sent = false;
            var hider = new Thread(() =>
            {
                DateTime? end = null;
                while (end == null || DateTime.UtcNow < end)
                {
                    bool done = Volatile.Read(ref sent);
                    if (done && end == null) end = DateTime.UtcNow.AddSeconds(20);
                    IntPtr h = Find();
                    if (h != IntPtr.Zero)
                    {
                        PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); // igual que pulsar la X: queda en la bandeja
                        if (done) end = DateTime.UtcNow.AddSeconds(3);
                        Thread.Sleep(400);
                    }
                    Thread.Sleep(100);
                }
            }) { IsBackground = true, Name = "steam-hide" };
            hider.Start();
            try { send(); }
            finally { Volatile.Write(ref sent, true); }
        }

        /// <summary>Solo la ventana principal: los diálogos y el inicio de sesión tienen otro título.</summary>
        private static IntPtr Find()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h)) return true;
                var sb = new StringBuilder(64);
                GetWindowText(h, sb, sb.Capacity);
                if (sb.ToString() != "Steam") return true;
                GetClassName(h, sb, sb.Capacity);
                if (sb.ToString() != "SDL_app") return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                try
                {
                    using (var p = Process.GetProcessById((int)pid))
                        if (p.ProcessName != "steamwebhelper") return true;
                }
                catch (ArgumentException) { return true; }
                catch (InvalidOperationException) { return true; }
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    }
}
