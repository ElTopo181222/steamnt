using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Steamnt.Launcher
{
    /// <summary>Cambios en el PC mientras se juega; al salir se deshacen.</summary>
    public sealed class GameProfile
    {
        public List<string> ClosePrograms { get; set; } // nombres de proceso, sin .exe
        public bool Reopen { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Hz { get; set; }
        public string PowerPlan { get; set; }           // GUID o vacío

        public GameProfile() { ClosePrograms = new List<string>(); PowerPlan = ""; Reopen = true; }

        internal bool IsEmpty { get { return ClosePrograms.Count == 0 && Width == 0 && string.IsNullOrEmpty(PowerPlan); } }
    }

    /// <summary>Aplica un perfil y recuerda en disco cómo deshacerlo, por si steamn't se cierra a mitad.</summary>
    public sealed class ProfileRunner
    {
        public sealed class State
        {
            public int GameId { get; set; }
            public bool Active { get; set; }
            public bool Display { get; set; }
            public string PowerPlan { get; set; }
            public List<string> Reopen { get; set; }
            public State() { Reopen = new List<string>(); }
        }

        // Cerrar el escritorio de Windows abriría el diálogo de apagado; sin Steam o steamn't no habría partida.
        private static readonly string[] Never = { "explorer", "steam", "steamnt" };

        private readonly string _path;
        private readonly object _sync = new object();
        private State _state;

        public ProfileRunner(string path) { _path = path; _state = Json.Load<State>(path); }

        public bool Active { get { return _state.Active; } }
        public int GameId { get { return _state.GameId; } }

        public void Apply(int gameId, GameProfile p)
        {
            lock (_sync)
            {
                Restore(); // si quedaba otro sin deshacer
                if (p == null || p.IsEmpty) return;
                var s = new State { GameId = gameId, Active = true };
                Guid plan;
                if (Guid.TryParse(p.PowerPlan, out plan))
                {
                    s.PowerPlan = PowerPlans.Current.ToString();
                    Save(s);
                    PowerPlans.Set(plan);
                }
                foreach (string name in p.ClosePrograms)
                {
                    string path = CloseProgram(name);
                    if (path != null && p.Reopen && !s.Reopen.Contains(path)) s.Reopen.Add(path);
                }
                if (p.Width > 0)
                {
                    s.Display = true;
                    Save(s);
                    if (!Display.Set(p.Width, p.Height, p.Hz))
                    {
                        s.Display = false;
                        Log.Info("Windows no acepta la resolución " + p.Width + "×" + p.Height + ".");
                    }
                }
                Save(s);
            }
        }

        public void Restore()
        {
            lock (_sync)
            {
                if (!_state.Active) return;
                var s = _state;
                Guid plan;
                if (s.Display) Display.Reset();
                if (Guid.TryParse(s.PowerPlan, out plan)) PowerPlans.Set(plan);
                foreach (string exe in s.Reopen)
                {
                    try
                    {
                        if (!File.Exists(exe) || Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Length > 0) continue;
                        var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                        if (p != null) p.Dispose();
                    }
                    catch (Exception ex) { Log.Error("Reabrir " + exe, ex); }
                }
                Save(new State());
            }
        }

        private void Save(State s) { _state = s; Json.Save(_path, s); }

        /// <summary>Pide al programa que se cierre, como al pulsar la X; nunca lo fuerza. Devuelve su exe si se cerró.</summary>
        private static string CloseProgram(string name)
        {
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            if (Never.Contains(name, StringComparer.OrdinalIgnoreCase)) return null;
            string path = null;
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                {
                    try
                    {
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        string exe = p.MainModule.FileName;
                        if (p.CloseMainWindow() && p.WaitForExit(5000)) path = exe;
                    }
                    catch (Exception ex) { Log.Error("Cerrar " + name, ex); }
                }
            return path;
        }
    }

    internal static class PowerPlans
    {
        public static Guid Current
        {
            get
            {
                IntPtr p;
                if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return Guid.Empty;
                try { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); }
                finally { LocalFree(p); }
            }
        }

        public static void Set(Guid id)
        {
            if (id == Guid.Empty) return;
            uint r = PowerSetActiveScheme(IntPtr.Zero, ref id);
            if (r != 0) Log.Info("No se pudo cambiar el plan de energía (" + r + ").");
        }

        public static List<KeyValuePair<Guid, string>> All()
        {
            var list = new List<KeyValuePair<Guid, string>>();
            for (uint i = 0; ; i++)
            {
                var buf = new byte[16];
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, i, buf, ref size) != 0) return list;
                var id = new Guid(buf);
                uint n = 0;
                PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, null, ref n);
                var name = new byte[Math.Max(2, n)];
                n = (uint)name.Length;
                PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, name, ref n);
                list.Add(new KeyValuePair<Guid, string>(id, Encoding.Unicode.GetString(name).TrimEnd('\0')));
            }
        }

        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr sub, uint access, uint index, byte[] buffer, ref uint size);
        [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, ref uint size);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
    }

    internal static class Display
    {
        private const int Test = 2, Temporary = 4; // CDS_FULLSCREEN: no se guarda en el registro

        /// <summary>Resoluciones que Windows acepta de verdad (la gráfica enumera otras): ancho, alto y Hz.</summary>
        public static List<int[]> Modes()
        {
            var list = new List<int[]>();
            var m = New();
            for (int i = 0; EnumDisplaySettings(null, i, ref m); i++)
                if (m.BitsPerPel == 32 && m.Width >= 800 && !list.Any(x => x[0] == m.Width && x[1] == m.Height && x[2] == m.Frequency))
                    list.Add(new[] { m.Width, m.Height, m.Frequency });
            return list.Where(x => CanSet(x[0], x[1], x[2])).OrderByDescending(x => x[0]).ThenByDescending(x => x[1]).ThenByDescending(x => x[2]).ToList();
        }

        public static bool Set(int w, int h, int hz) { return Change(w, h, hz, Test) && Change(w, h, hz, Temporary); }

        public static bool CanSet(int w, int h, int hz) { return Change(w, h, hz, Test); }

        private static bool Change(int w, int h, int hz, int flags)
        {
            var m = New();
            m.Width = w;
            m.Height = h;
            m.Fields = 0x80000 | 0x100000;
            if (hz > 0) { m.Frequency = hz; m.Fields |= 0x400000; }
            return ChangeDisplaySettingsEx(null, ref m, IntPtr.Zero, flags, IntPtr.Zero) == 0;
        }

        /// <summary>Vuelve a la resolución configurada en Windows.</summary>
        public static void Reset() { ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero); }

        private static DevMode New() { return new DevMode { Size = (short)Marshal.SizeOf(typeof(DevMode)) }; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public short SpecVersion, DriverVersion, Size, DriverExtra;
            public int Fields, PositionX, PositionY, Orientation, FixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
            public short LogPixels;
            public int BitsPerPel, Width, Height, Flags, Frequency, ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string dev, int mode, ref DevMode m);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ChangeDisplaySettingsEx(string dev, ref DevMode m, IntPtr h, int flags, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ChangeDisplaySettingsEx(string dev, IntPtr m, IntPtr h, int flags, IntPtr l);
    }
}
