using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Steamnt.Launcher
{
    /// <summary>Lo que steamn't tenía entre manos, para retomarlo si se cierra y se vuelve a abrir (session.json).</summary>
    public sealed class SessionState
    {
        public sealed class Item
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Kind { get; set; }
        }

        public int SteamPid { get; set; }
        public long SteamStart { get; set; }
        public bool OpenedByUs { get; set; }
        public bool CloseAfterGame { get; set; }
        public List<Item> Requested { get; set; }
        public List<Item> Queue { get; set; }
        public List<Item> Paused { get; set; }
        public List<int> Playing { get; set; }

        public SessionState()
        {
            Requested = new List<Item>();
            Queue = new List<Item>();
            Paused = new List<Item>();
            Playing = new List<int>();
        }

        public bool IsEmpty
        {
            get { return !OpenedByUs && Requested.Count == 0 && Queue.Count == 0 && Paused.Count == 0 && Playing.Count == 0; }
        }

        public string ToJson() { return new JavaScriptSerializer().Serialize(this); }

        public static SessionState Load(string path)
        {
            try
            {
                if (File.Exists(path))
                    return new JavaScriptSerializer().Deserialize<SessionState>(File.ReadAllText(path, Encoding.UTF8)) ?? new SessionState();
            }
            catch (Exception ex) { Log.Error("Leer session.json", ex); }
            return new SessionState();
        }
    }

    /// <summary>Cómo está la cola de actualizaciones en un momento dado.</summary>
    public sealed class QueueSnapshot
    {
        public Library.Game Current;
        public List<Library.Game> Waiting = new List<Library.Game>();
        public List<Library.Game> Paused = new List<Library.Game>();
        public int Count { get { return (Current != null ? 1 : 0) + Waiting.Count + Paused.Count; } }
    }
}