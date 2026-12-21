using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Steamnt.Launcher;
using Steamnt.Library;
using Steamnt.UI;
using Steamnt.Updates;

namespace Steamnt.Tests
{
    internal static class CoreTests
    {
        private static readonly string Now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        private static string L(string s) { return "[" + Now + "] " + s + "\r\n"; }

        [Test] static void VdfConEscapesYAnidado()
        {
            var n = Vdf.Parse("\"a\" { \"p\" \"c:\\\\x\" // nota\n \"b\" { \"n\" \"5\" } }").GetNode("a");
            Assert.Equal("c:\\x", n.GetString("p"));
            Assert.Equal(5L, n.GetNode("b").GetLong("n"));
        }

        [Test] static void ActividadSigueElLog()
        {
            string f = Path.Combine(Runner.NewDir("log"), "content_log.txt");
            File.WriteAllText(f, L("AppID 9 state changed : Fully Installed,Update Queued,Update Running,") + L("Client version: 1"));
            var a = new SteamActivity(f);
            a.Poll();
            Assert.True(!a.Busy, "lo anterior al arranque no cuenta");
            File.AppendAllText(f, L("AppID 7 state changed : Update Required,Fully Installed,Update Queued,Update Running,")
                + L("AppID 7 update started : download 500/1000, store 0/0") + L("AppID 7 App update changed : Running Update,Downloading,Staging,"));
            a.Poll();
            var p = a.Snapshot().Single();
            Assert.Equal("Descargando", p.Phase);
            Assert.Equal(1000L, p.Total);
            Assert.True(p.Percent >= 50 && p.Percent <= 99, "porcentaje " + p.Percent);
            File.AppendAllText(f, L("AppID 7 App update changed : None") + L("AppID 7 state changed : Fully Installed,")
                + L("AppID 7 scheduler finished : removed from schedule (result No Error, state 0xc) "));
            a.Poll();
            Assert.True(!a.Busy && a.WasSeen(7) && a.ErrorOf(7) == null, "terminado sin error");
        }

        [Test] static void ActividadDetectaErrorPausaYJuegoAbierto()
        {
            string f = Path.Combine(Runner.NewDir("log"), "content_log.txt");
            File.WriteAllText(f, L("AppID 1 state changed : Update Required,Update Queued, (Suspended)")
                + L("AppID 2 state changed : Fully Installed,Update Queued,App Running,")
                + L("AppID 3 state changed : Update Required,Fully Installed,")
                + L("AppID 3 scheduler finished : staying in schedule (result File locked, state 0x6) "));
            var a = new SteamActivity(f);
            a.Poll();
            Assert.True(a.IsPaused(1), "en pausa");
            Assert.True(!a.IsBusy(2) && a.AnyAppRunning, "en cola con el juego abierto no es actividad");
            Assert.Equal("File locked", a.ErrorOf(3));
        }

        [Test] static void PendienteSegunEstadoYVersiones()
        {
            Func<int, long, long, long, bool> pend = (flags, build, target, remote) =>
                new Game { AppId = 1, Installed = true, StateFlags = flags, BuildId = build, TargetBuildId = target, RemoteBuildId = remote }.UpdatePending;
            Assert.True(pend(6, 1, 2, 0), "marcado por Steam");
            Assert.True(pend(1028, 1, 2, 0), "interrumpida");
            Assert.True(pend(4, 1, 1, 2), "versión nueva");
            Assert.True(!pend(4, 1, 2, 2), "Steam ya la dio por buena");
            Assert.True(!pend(4, 2, 0, 0), "al día");
        }

        [Test] static void VersionesDeSteamCmdPorRama()
        {
            const string text = "ruido\nAppID : 10, change number : 1\n\"10\"\n{\n\"depots\" { \"branches\" { \"public\" { \"buildid\" \"100\" } \"beta\" { \"buildid\" \"200\" } } }\n}\nAppID : 20, x\n\"20\"\n{\n}\n";
            var r = UpdateChecker.Parse(text, new List<Game> { new Game { AppId = 10, Branch = "beta" }, new Game { AppId = 20 } });
            Assert.Equal(1, r.Count);
            Assert.Equal(200L, r[10]);
        }

        [Test] static void PreferenciasIdaYVuelta()
        {
            string f = Path.Combine(Runner.NewDir("prefs"), "games.json");
            var p = new GamePrefs(f);
            p.Edit(5, x => { x.Favorite = true; x.Categories.Add("Acción"); x.LaunchOptions = "-a \"b c\""; });
            p.Edit(6, x => x.Hidden = true);
            p.Edit(6, x => x.Hidden = false);
            var q = new GamePrefs(f);
            Assert.True(q.Get(5).Favorite, "favorito");
            Assert.Equal("Acción", q.AllCategories().Single());
            Assert.Equal("-a \"b c\"", q.Get(5).LaunchOptions);
            Assert.True(!File.ReadAllText(f).Contains("\"6\""), "lo vacío no se guarda");
        }

        [Test] static void PreferenciasIlegiblesNoSePierden()
        {
            string f = Path.Combine(Runner.NewDir("prefs"), "games.json");
            File.WriteAllText(f, "{roto");
            new GamePrefs(f).Edit(1, x => x.Favorite = true);
            Assert.Equal("{roto", File.ReadAllText(f + ".bad"));
        }

        [Test] static void HorarioProgramado()
        {
            var day = new DateTime(2026, 12, 21);
            Func<string, string, double, bool> due = (at, last, hour) => MainForm.IsScheduleDue(
                new Settings { ScheduledUpdate = true, ScheduledTime = at, ScheduledLastRun = last }, day.AddHours(hour));
            Assert.True(due("04:00", "", 4.1), "dentro");
            Assert.True(!due("04:00", "", 3.9) && !due("04:00", "", 5), "fuera");
            Assert.True(!due("04:00", "2026-12-21", 4.1), "ya hecho");
            Assert.True(due("23:50", "", 0.1), "cruza la medianoche");
        }

        [Test] static void SesionIdaYVuelta()
        {
            string f = Path.Combine(Runner.NewDir("sesion"), "session.json");
            var s = new SessionState { OpenedByUs = true, SteamPid = 4, SteamStart = 638000000000000000 };
            s.Requested.Add(new SessionState.Item { Id = 7, Name = "Siete", Kind = "Update" });
            File.WriteAllText(f, s.ToJson());
            var r = SessionState.Load(f);
            Assert.True(r.OpenedByUs && r.SteamStart == s.SteamStart && r.Requested[0].Name == "Siete", "contenido");
            File.WriteAllText(f, "roto");
            Assert.True(SessionState.Load(f).IsEmpty, "un archivo roto no impide arrancar");
        }

        [Test] static void ColaSinSteam()
        {
            string steam = FakeSteam();
            string state = Path.Combine(steam, "session.json");
            var s = new SessionState();
            foreach (int id in new[] { 1, 2, 3 }) s.Paused.Add(new SessionState.Item { Id = id, Name = "J" + id });
            File.WriteAllText(state, s.ToJson());
            var l = new SteamLauncher(steam, new Settings(), state);
            typeof(SteamLauncher).GetMethod("Restore", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(l, null);
            Assert.Equal("1,2,3", string.Join(",", l.GetQueue().Paused.Select(g => g.AppId)));
            l.RemoveFromQueue(2);
            l.SaveNow();
            Assert.Equal(2, SessionState.Load(state).Paused.Count);
        }

        private static string FakeSteam()
        {
            string d = Runner.NewDir("steam");
            Directory.CreateDirectory(Path.Combine(d, @"steamapps\common"));
            Directory.CreateDirectory(Path.Combine(d, "logs"));
            foreach (int id in new[] { 1, 2, 3 })
                File.WriteAllText(Path.Combine(d, @"steamapps\appmanifest_" + id + ".acf"),
                    "\"AppState\" { \"appid\" \"" + id + "\" \"name\" \"J" + id + "\" \"StateFlags\" \"6\" \"installdir\" \"J" + id + "\" }");
            return d;
        }
    }

    internal static class MoverTests
    {
        private static string _a, _b;

        private static void Setup()
        {
            _a = Runner.NewDir("libA");
            _b = Runner.NewDir("libB");
            foreach (string l in new[] { _a, _b }) Directory.CreateDirectory(l + @"\steamapps\common");
            Make(1, "Uno");
            Make(2, "Dos");
        }

        private static void Make(int id, string folder)
        {
            string d = _a + @"\steamapps\common\" + folder;
            Directory.CreateDirectory(d + @"\sub\vacia");
            File.WriteAllBytes(d + @"\x.bin", new byte[300000]);
            if (!File.Exists(d + @"\sub\ro.txt")) { File.WriteAllText(d + @"\sub\ro.txt", "hola"); File.SetAttributes(d + @"\sub\ro.txt", FileAttributes.ReadOnly); }
            File.WriteAllText(_a + @"\steamapps\appmanifest_" + id + ".acf", "\"AppState\" { \"appid\" \"" + id + "\" \"name\" \"J" + id + "\" \"installdir\" \"" + folder + "\" }");
        }

        private static Game G(int id, string folder)
        {
            return new Game { AppId = id, Installed = true, StateFlags = 4, LibraryPath = _a, InstallDir = _a + @"\steamapps\common\" + folder };
        }

        // Mover exige Steam cerrado; con Steam abierto estas pruebas no aplican.
        private static bool Skip { get { return SteamLauncher.IsSteamRunning(); } }

        [Test] static void MueveTodoYLimpia()
        {
            if (Skip) return;
            Setup();
            GameMover.Move(G(1, "Uno"), _b, null);
            Assert.Equal("hola", File.ReadAllText(_b + @"\steamapps\common\Uno\sub\ro.txt"));
            Assert.True(Directory.Exists(_b + @"\steamapps\common\Uno\sub\vacia") && File.Exists(_b + @"\steamapps\appmanifest_1.acf"), "destino");
            Assert.True(!Directory.Exists(_a + @"\steamapps\common\Uno") && !File.Exists(_a + @"\steamapps\appmanifest_1.acf"), "origen");
            Assert.True(Directory.Exists(_a + @"\steamapps\common\Dos"), "lo ajeno sigue");
        }

        [Test] static void RechazaCasosPeligrosos()
        {
            if (Skip) return;
            Setup();
            var bad = G(1, "Uno");
            bad.InstallDir = _a + @"\steamapps\common\";
            Assert.Throws("no está donde", () => GameMover.Move(bad, _b, null));
            Directory.CreateDirectory(_b + @"\steamapps\common\Uno");
            Assert.Throws("ya hay archivos", () => GameMover.Move(G(1, "Uno"), _b, null));
            Make(3, "Dos");
            Assert.Throws("comparte carpeta", () => GameMover.Move(G(2, "Dos"), _b, null));
        }

        [Test] static void UnFalloDejaTodoComoEstaba()
        {
            if (Skip) return;
            Setup();
            using (new FileStream(_a + @"\steamapps\common\Dos\x.bin", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Throws("", () => GameMover.Move(G(2, "Dos"), _b, null));
            Assert.True(File.Exists(_a + @"\steamapps\common\Dos\sub\ro.txt") && File.Exists(_a + @"\steamapps\appmanifest_2.acf"), "origen intacto");
            Assert.True(!Directory.Exists(_b + @"\steamapps\common\Dos") && !File.Exists(_b + @"\steamapps\appmanifest_2.acf"), "destino limpio");
        }
    }
}