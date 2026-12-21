using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Steamnt.UI
{
    /// <summary>Atajo de teclado global.</summary>
    internal static class HotKey
    {
        public const int Message = 0x0312;
        private const int Id = 1, NoRepeat = 0x4000;

        public static bool TryParse(string text, out int mods, out Keys key)
        {
            mods = 0;
            key = Keys.None;
            foreach (string raw in (text ?? "").Split('+'))
            {
                string p = raw.Trim();
                switch (p.ToLowerInvariant())
                {
                    case "alt": mods |= 1; continue;
                    case "ctrl": case "control": mods |= 2; continue;
                    case "mayús": case "mayus": case "shift": mods |= 4; continue;
                    case "win": mods |= 8; continue;
                }
                if (key != Keys.None || p.Length == 0) return false;
                if (p.Length == 1 && char.IsDigit(p[0])) p = "D" + p;
                int n;
                if (int.TryParse(p, out n) || !Enum.TryParse(p, true, out key) || !Enum.IsDefined(typeof(Keys), key)) return false;
            }
            return mods != 0 && key != Keys.None; // sin modificador se apropiaría de una tecla normal
        }

        public static bool Register(IntPtr hwnd, string text)
        {
            UnregisterHotKey(hwnd, Id);
            int mods;
            Keys key;
            if (string.IsNullOrWhiteSpace(text)) return true;
            return TryParse(text, out mods, out key) && RegisterHotKey(hwnd, Id, mods | NoRepeat, (int)key);
        }

        public static void Unregister(IntPtr hwnd) { UnregisterHotKey(hwnd, Id); }

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, int mods, int key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
    }

    [Flags]
    internal enum PadButton
    {
        None = 0, Up = 1, Down = 2, Left = 4, Right = 8, Start = 0x10, Back = 0x20, LB = 0x100, RB = 0x200, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
    }

    /// <summary>Lee mandos compatibles con XInput y convierte el estado en pulsaciones, con repetición en las direcciones.</summary>
    internal sealed class Gamepad
    {
        private const PadButton Directions = PadButton.Up | PadButton.Down | PadButton.Left | PadButton.Right;
        private const int Dead = 16000, FirstRepeat = 400, NextRepeat = 110, Rescan = 3000;

        private readonly Func<int, PadButton?> _read;
        private int _pad = -1;
        private long _nextScan;
        private PadButton _last;
        private long _repeatAt;

        public Gamepad() : this(ReadPad) { }

        /// <param name="read">Botones del mando n, o null si no está conectado.</param>
        internal Gamepad(Func<int, PadButton?> read) { _read = read; }

        /// <summary>Botones que hay que atender en esta lectura.</summary>
        public PadButton Poll(long now)
        {
            if (_pad < 0)
            {
                if (now < _nextScan) return PadButton.None; // buscar mandos ausentes es lento
                _nextScan = now + Rescan;
                for (int i = 0; i < 4 && _pad < 0; i++) if (_read(i).HasValue) _pad = i;
                if (_pad < 0) return PadButton.None;
                _last = _read(_pad) ?? PadButton.None; // lo que ya estuviera pulsado no cuenta
                return PadButton.None;
            }
            var state = _read(_pad);
            if (!state.HasValue) { _pad = -1; _last = PadButton.None; return PadButton.None; }

            var s = state.Value;
            var pressed = s & ~_last;
            if ((pressed & Directions) != 0) _repeatAt = now + FirstRepeat;
            else if ((s & Directions) != 0 && now >= _repeatAt) { pressed |= s & Directions; _repeatAt = now + NextRepeat; }
            _last = s;
            return pressed;
        }

        /// <summary>Sin foco: se olvida lo pulsado para no arrastrarlo al volver.</summary>
        public void Skip() { if (_pad >= 0) _last = _read(_pad) ?? PadButton.None; }

        private static PadButton? ReadPad(int i)
        {
            State s;
            try { if (XInputGetState(i, out s) != 0) return null; }
            catch (DllNotFoundException) { return null; }
            var b = (PadButton)s.Buttons;
            if (s.LY > Dead) b |= PadButton.Up;
            if (s.LY < -Dead) b |= PadButton.Down;
            if (s.LX < -Dead) b |= PadButton.Left;
            if (s.LX > Dead) b |= PadButton.Right;
            return b;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct State
        {
            public uint Packet;
            public ushort Buttons;
            public byte LT, RT;
            public short LX, LY, RX, RY;
        }

        [DllImport("xinput1_4.dll")] private static extern int XInputGetState(int index, out State state);
    }
}
