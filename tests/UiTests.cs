using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Steamnt.Library;
using Steamnt.UI;

namespace Steamnt.Tests
{
    internal static class UiTests
    {
        [Test] static void AtajosDeTeclado()
        {
            int mods;
            Keys key;
            Assert.True(HotKey.TryParse("Ctrl+Alt+S", out mods, out key) && mods == 3 && key == Keys.S, "normal");
            Assert.True(HotKey.TryParse(" mayús + win + 5", out mods, out key) && mods == 12 && key == Keys.D5, "número");
            Assert.True(HotKey.TryParse("ctrl+f9", out mods, out key) && key == Keys.F9, "función");
            foreach (string bad in new[] { "", "S", "Ctrl", "Ctrl+", "Ctrl+A+B", "Ctrl+nada", "Ctrl+65" }) Assert.True(!HotKey.TryParse(bad, out mods, out key), "no vale: " + bad);
        }

        [Test] static void MandoPulsaYRepite()
        {
            PadButton? state = null;
            var pad = new Gamepad(i => i == 1 ? state : null);
            Assert.Equal(PadButton.None, pad.Poll(0));
            state = PadButton.A;
            Assert.Equal(PadButton.None, pad.Poll(100));   // aún no toca volver a buscar
            Assert.Equal(PadButton.None, pad.Poll(3000));  // al conectarse, lo ya pulsado no cuenta
            state = PadButton.None;
            pad.Poll(3050);
            state = PadButton.A;
            Assert.Equal(PadButton.A, pad.Poll(3100));
            Assert.Equal(PadButton.None, pad.Poll(9000));  // A no se repite
            state = PadButton.Down;
            Assert.Equal(PadButton.Down, pad.Poll(9050));
            Assert.Equal(PadButton.None, pad.Poll(9300));
            Assert.Equal(PadButton.Down, pad.Poll(9450));
            Assert.Equal(PadButton.None, pad.Poll(9500));
            Assert.Equal(PadButton.Down, pad.Poll(9560));
            state = null;
            Assert.Equal(PadButton.None, pad.Poll(9600));
        }

        [Test] static void CuadriculaSeleccionaVarios()
        {
            var games = Enumerable.Range(1, 10).Select(i => new Game { AppId = i, Name = "G" + i }).ToList();
            using (var grid = new GameGrid(1f, (id, size) => null) { Size = new Size(700, 600) }) // 4 columnas
            {
                string got = "";
                grid.SelectionChanged += (ids, active) => got = string.Join(",", ids.OrderBy(x => x)) + "/" + active;
                grid.SetGames(games, new[] { 1 }, games[0]);
                grid.Navigate(Keys.Right, false);
                Assert.Equal("2/2", got);
                grid.Navigate(Keys.Down, true);
                Assert.Equal("2,3,4,5,6/6", got);
                grid.Navigate(Keys.Left, true);
                Assert.Equal("2,3,4,5/5", got);
                grid.Navigate(Keys.End, false);
                Assert.Equal("10/10", got);
                got = "";
                grid.Navigate(Keys.Right, false); // no hay más
                Assert.Equal("", got);
                grid.SetGames(new List<Game>(), new int[0], null);
                grid.Navigate(Keys.Down, false);
                Assert.Equal("", got);
            }
        }

        [Test] static void InstalarRespetaDatosYDesinstalarSoloLoSuyo()
        {
            string from = Runner.NewDir("origen"), to = Runner.NewDir("destino");
            File.WriteAllText(from + @"\otro-nombre.exe", "v2");
            File.WriteAllText(from + @"\games.json", "origen");
            File.WriteAllText(from + @"\steamnt.ini", "origen");
            File.WriteAllText(from + @"\vacaciones.jpg", "ajeno");
            Directory.CreateDirectory(from + @"\partidas\5");
            File.WriteAllText(from + @"\partidas\5\a.zip", "z");
            File.WriteAllText(to + @"\games.json", "destino");
            string exe = Installer.CopyTo(from + @"\otro-nombre.exe", from, to);
            Assert.Equal(to + @"\steamnt.exe", exe);
            Assert.Equal("destino", File.ReadAllText(to + @"\games.json"));
            Assert.Equal("origen", File.ReadAllText(to + @"\steamnt.ini"));
            Assert.True(File.Exists(to + @"\partidas\5\a.zip") && !File.Exists(to + @"\vacaciones.jpg"), "solo lo suyo");

            Installer.Remove(to, false);
            Assert.True(!File.Exists(exe) && File.Exists(to + @"\steamnt.ini"), "conserva los datos");
            File.WriteAllText(to + @"\ajeno.txt", "x");
            Installer.Remove(to, true);
            Assert.Equal("ajeno.txt", string.Join(",", Directory.GetFileSystemEntries(to).Select(Path.GetFileName)));
        }

        [Test] static void UnaCopiaSueltaNoSeQuedaElInicio()
        {
            string live = Path.Combine(Runner.NewDir("inicio"), "steamnt.exe"), mine = "\"C:\\otra\\steamnt.exe\" --startup";
            File.WriteAllText(live, "");
            string other = "\"" + live + "\" --startup";
            Assert.True(!Startup.NeedsRefresh(null, mine, true), "desactivado: no se activa solo");
            Assert.True(!Startup.NeedsRefresh(mine, mine, true), "ya es este");
            Assert.True(!Startup.NeedsRefresh(other, mine, false), "la otra copia existe");
            Assert.True(Startup.NeedsRefresh(other, mine, true), "la instalada manda");
            File.Delete(live);
            Assert.True(Startup.NeedsRefresh(other, mine, false), "la otra ya no existe");
        }

        [Test] static void AccesoDirectoSeCrea()
        {
            string d = Runner.NewDir("lnk"), lnk = d + @"\steamn't.lnk";
            Installer.Shortcut(lnk, Environment.GetFolderPath(Environment.SpecialFolder.System) + @"\notepad.exe");
            Assert.True(new FileInfo(lnk).Length > 0, "acceso directo");
        }
    }
}
