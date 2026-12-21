using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Steamnt.Launcher;
using Steamnt.Library;
using Steamnt.Updates;

namespace Steamnt.Tests
{
    internal static class ServiceTests
    {
        [Test] static void HistorialDesdeElRegistro()
        {
            const string log = "[2026-12-21 10:00:00] AppID 5 state changed : Fully Installed,App Running,\n[2026-12-21 10:30:00] AppID 5 state changed : Fully Installed,Update Queued,App Running,\n"
                + "[2026-12-21 11:00:00] AppID 5 state changed : Fully Installed,\n[2026-12-21 12:00:00] AppID 6 state changed : Fully Installed,App Running,\n"
                + "[2026-12-21 12:20:00] AppID 7 state changed : Fully Installed,\n[2026-12-21 20:00:00] Client version: 1\n";
            var s = PlayHistory.Read(new StringReader(log));
            Assert.Equal(2, s.Count);
            Assert.Equal(3600L, s[0].End - s[0].Start);
            Assert.Equal(1200L, s[1].End - s[1].Start); // cierre brusco: hasta la última traza
        }

        [Test] static void HistorialNoDuplicaYReparteSemanas()
        {
            string f = Path.Combine(Runner.NewDir("hist"), "s.json");
            var h = new PlayHistory(f);
            var sunday = new DateTime(2026, 12, 20, 23, 0, 0);
            h.Add(1, sunday, sunday.AddHours(2));
            h.Add(1, sunday, sunday.AddHours(2));
            h.Add(1, sunday, sunday.AddSeconds(5));
            Assert.Equal(1, new PlayHistory(f).All().Count);
            var w = PlayHistory.Weekly(h.All(), new DateTime(2026, 12, 21, 12, 0, 0), 2);
            Assert.Equal(new DateTime(2026, 12, 21), w[1].Key);
            Assert.Equal(1.0, w[0].Value);
            Assert.Equal(1.0, w[1].Value);
        }

        [Test] static void EpicSoloJuegosInstalados()
        {
            string d = Runner.NewDir("epic"), game = Runner.NewDir("juego");
            Func<string, string, string, string> item = (app, main, loc) => "{\"AppName\":\"" + app + "\",\"MainGameAppName\":\"" + main + "\",\"DisplayName\":\"N" + app
                + "\",\"InstallLocation\":\"" + loc.Replace("\\", "\\\\") + "\",\"LaunchExecutable\":\"bin/a.exe\",\"CatalogNamespace\":\"ns\",\"CatalogItemId\":\"it\",\"bIsApplication\":true}";
            File.WriteAllText(d + "\\1.item", item("A", "A", game));
            File.WriteAllText(d + "\\2.item", item("DLC", "A", game));
            File.WriteAllText(d + "\\3.item", item("B", "B", game + "-no-existe"));
            File.WriteAllText(d + "\\4.item", "roto");
            var g = ExternalGames.FindEpic(d).Single();
            Assert.Equal("com.epicgames.launcher://apps/ns%3Ait%3AA?action=launch&silent=true", g.Target);
            Assert.Equal(Path.Combine(game, @"bin\a.exe"), g.Exe);
        }

        [Test] static void ExternosNoRepitenIds()
        {
            string f = Path.Combine(Runner.NewDir("ext"), "e.json");
            var e = new ExternalGames(f);
            var a = e.AddExe(@"C:\Juegos\A\a.exe", "A");
            Assert.True(e.AddExe(@"C:\juegos\a\A.EXE", "A2") == null, "repetido");
            e.Remove(a.Id);
            var b = new ExternalGames(f).AddExe(@"C:\Juegos\B\b.exe", "B");
            Assert.Equal(-2, b.Id);
            var g = ExternalGames.ToGame(b);
            Assert.True(!g.IsSteam && !g.UpdatePending && g.Installed, "juego externo");
        }

        [Test] static void CarpetaVigiladaNuncaEsCompartida()
        {
            string desk = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            Assert.True(ExternalGames.SafeDir(Path.Combine(desk, "x.exe")) == null, "escritorio");
            Assert.True(ExternalGames.SafeDir(@"C:\x.exe") == null, "raíz");
            Assert.True(ExternalGames.SafeDir(@"C:\Windows\System32\notepad.exe") == null, "Windows");
            Assert.Equal(@"C:\Juegos\A", ExternalGames.SafeDir(@"C:\Juegos\A\x.exe"));
        }

        [Test] static void NovedadesEnTextoPlano()
        {
            string t = SteamWeb.PlainText("[h2]Hola &amp; adiós[/h2][p]Uno [b]dos[/b][/p][img]http://x/y.png[/img][list][*]A[/*][*]B[/*][/list][url=http://z]enlace[/url] [url=\"http://a\"]b[/url]");
            Assert.Equal("Hola & adiós\n\nUno dos\n•  A\n•  B\nenlace b", t);
        }

        [Test] static void NovedadesMarcaParches()
        {
            var n = SteamWeb.ParseNews(Json.Parse("{\"appnews\":{\"newsitems\":[{\"title\":\"P\",\"date\":1,\"contents\":\"x\",\"tags\":[\"patchnotes\"]},{\"title\":\"Q\",\"date\":2,\"contents\":\"y\"}]}}"));
            Assert.True(n[0].Patch && !n[1].Patch, "etiquetas");
        }

        [Test] static void LogrosSeLeen()
        {
            var a = SteamWeb.ParseAchievements(Json.Parse("{\"playerstats\":{\"achievements\":[{\"apiname\":\"X\",\"achieved\":1,\"unlocktime\":100,\"name\":\"Uno\"},{\"apiname\":\"Y\",\"achieved\":0,\"unlocktime\":0}]}}"));
            Assert.True(a[0].Done && a[0].Name == "Uno" && a[0].Unlocked.HasValue, "conseguido");
            Assert.True(!a[1].Done && a[1].Name == "Y" && !a[1].Unlocked.HasValue, "pendiente");
        }

        [Test] static void RestosSoloLoQueNoTieneManifiesto()
        {
            string l = Runner.NewDir("restos"), s = l + @"\steamapps\";
            foreach (string d in new[] { @"common\Vivo", @"common\Muerto", @"common\Steam Controller Configs", @"shadercache\10", @"shadercache\20", @"workshop\content\20" }) Directory.CreateDirectory(s + d);
            File.WriteAllText(s + @"common\Muerto\a", "12345");
            File.WriteAllText(s + "appmanifest_10.acf", "\"AppState\" { \"appid\" \"10\" \"installdir\" \"vivo\" }");
            var r = DiskCleanup.Find(l);
            Assert.Equal("20,20,Muerto", string.Join(",", r.Select(x => Path.GetFileName(x.Path)).OrderBy(x => x)));
            Assert.Equal(5L, r[0].Size);
            File.WriteAllText(s + "appmanifest_30.acf", "");
            Assert.Throws("no se entiende", () => DiskCleanup.Find(l));
        }

        [Test] static void CopiaYRestauraPartidas()
        {
            string root = Runner.NewDir("copias"), a = Runner.NewDir("partA"), b = Runner.NewDir("partB");
            Directory.CreateDirectory(a + @"\sub");
            File.WriteAllText(a + @"\sub\ñandú.sav", "uno");
            File.WriteAllText(b + @"\b.sav", "dos");
            var s = new SaveBackup(root);
            string zip = s.Create(7, new[] { a, b, a + "-no-existe" }, "");
            File.WriteAllText(a + @"\sub\ñandú.sav", "cambiado");
            File.Delete(b + @"\b.sav");
            File.WriteAllText(b + @"\nuevo.sav", "tres");
            s.Restore(7, zip);
            Assert.Equal("uno", File.ReadAllText(a + @"\sub\ñandú.sav"));
            Assert.Equal("dos", File.ReadAllText(b + @"\b.sav"));
            Assert.Equal("tres", File.ReadAllText(b + @"\nuevo.sav"));
            Assert.True(s.List(7).Any(f => f.Name.Contains("antes de restaurar")), "copia de seguridad previa");
            Assert.True(s.Create(8, new[] { Runner.NewDir("vacia") }, "") == null, "nada que copiar");
        }

        [Test] static void RestaurarRechazaRutasExternas()
        {
            string root = Runner.NewDir("copias"), a = Runner.NewDir("part"), zip = Path.Combine(root, "malo.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("steamnt-carpetas.txt").Open())) w.WriteLine(a);
                using (var w = new StreamWriter(z.CreateEntry("0/../../fuera.txt").Open())) w.Write("x");
            }
            Assert.Throws("no permitida", () => new SaveBackup(root).Restore(1, zip));
        }

        [Test] static void SoloSeGuardanLasUltimasCopias()
        {
            string root = Runner.NewDir("copias"), a = Runner.NewDir("part");
            File.WriteAllText(a + @"\x", "x");
            var s = new SaveBackup(root);
            Directory.CreateDirectory(s.FolderOf(1));
            for (int i = 0; i < 15; i++) File.WriteAllText(Path.Combine(s.FolderOf(1), "2020-01-" + (i + 10) + ".zip"), "");
            string last = s.Create(1, new[] { a }, "");
            Assert.Equal(SaveBackup.Keep, s.List(1).Count);
            Assert.Equal(last, s.List(1)[0].FullName);
        }

        [Test] static void PerfilSeAplicaYSeDeshace()
        {
            var plan = PowerPlans.Current;
            Assert.True(plan != Guid.Empty && PowerPlans.All().Any(p => p.Key == plan && p.Value.Length > 0), "planes de energía");
            string f = Path.Combine(Runner.NewDir("perfil"), "p.json");
            new ProfileRunner(f).Apply(3, new GameProfile { PowerPlan = plan.ToString() }); // el que ya está activo: no cambia nada
            Assert.True(new ProfileRunner(f).Active, "queda anotado en disco");
            new ProfileRunner(f).Restore();
            Assert.True(!new ProfileRunner(f).Active && PowerPlans.Current == plan, "deshecho");
            var m = Display.Modes();
            Assert.True(m.Count > 0 && Display.CanSet(m[0][0], m[0][1], m[0][2]) && !Display.CanSet(123, 45, 0), "resoluciones");
        }

        [Test] static void VersionNuevaExigeHuella()
        {
            string asset = "{\"name\":\"steamnt.exe\",\"browser_download_url\":\"https://github.com/x/steamnt.exe\"";
            var ok = SelfUpdate.Parse(Json.Parse("{\"tag_name\":\"v99.0\",\"body\":\"n\",\"assets\":[" + asset + ",\"digest\":\"sha256:AB\"}]}"));
            Assert.True(SelfUpdate.IsNewer(ok) && ok.Sha256 == "AB", "nueva");
            Assert.True(SelfUpdate.Parse(Json.Parse("{\"tag_name\":\"v99.0\",\"assets\":[" + asset + "}]}")) == null, "sin huella no vale");
            Assert.True(!SelfUpdate.IsNewer(SelfUpdate.Parse(Json.Parse("{\"tag_name\":\"v" + SelfUpdate.Current.ToString(3) + "\",\"assets\":[" + asset + ",\"digest\":\"sha256:AB\"}]}"))), "la misma no es nueva");
        }

        [Test] static void SustituirElExeComprueba()
        {
            string d = Runner.NewDir("exe"), exe = d + @"\a.exe", n = exe + ".new";
            File.WriteAllText(exe, "viejo");
            File.WriteAllText(n, "nuevo");
            Assert.Throws("no coincide", () => SelfUpdate.Swap(n, exe, "00"));
            Assert.Equal("viejo", File.ReadAllText(exe));
            File.WriteAllText(n, "nuevo");
            string h;
            using (var s = SHA256.Create()) h = BitConverter.ToString(s.ComputeHash(File.ReadAllBytes(n))).Replace("-", "").ToLowerInvariant();
            SelfUpdate.Swap(n, exe, h);
            Assert.Equal("nuevo", File.ReadAllText(exe));
        }
    }
}
