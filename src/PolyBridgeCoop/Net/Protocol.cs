using System.Collections.Generic;
using System.IO;
using System.Text;
using PolyBridgeCoop.Coop;

namespace PolyBridgeCoop.Net
{
    public enum MsgType : byte
    {
        /// <summary>name, protocol version</summary>
        Hello = 1,
        /// <summary>level key, level display name, viewing slot</summary>
        State = 2,
        /// <summary>level key, slot, epoch, whether it is the full bridge, changed entries</summary>
        Bridge = 3,
        /// <summary>slot, world x, world y</summary>
        Cursor = 4,
        /// <summary>level key: ask the partner to resend every bridge it holds for that level</summary>
        RequestBridges = 5,
        /// <summary>world x, world y: a "look here" ping</summary>
        Ping = 6,
        /// <summary>sender's clock (seconds); answered with HeartbeatAck carrying the same value</summary>
        Heartbeat = 7,
        HeartbeatAck = 8,
        /// <summary>red, green, blue bytes: the sender's cursor and ping color.</summary>
        Color = 9
    }

    public static class Protocol
    {
        public const int Version = 3;

        public static byte[] Hello(string name) => Build(w =>
        {
            w.Write(name ?? string.Empty);
            w.Write(Version);
        });

        public static byte[] State(string levelKey, string levelName, int viewingSlot) => Build(w =>
        {
            w.Write(levelKey ?? string.Empty);
            w.Write(levelName ?? string.Empty);
            w.Write(viewingSlot);
        });

        public static byte[] Bridge(string levelKey, int slot, long epoch, bool full, List<Change> changes) => Build(w =>
        {
            w.Write(levelKey ?? string.Empty);
            w.Write(slot);
            w.Write(epoch);
            w.Write(full);
            w.Write(changes.Count);
            foreach (var change in changes)
            {
                w.Write(change.Key);
                w.Write(change.Version);
                w.Write((byte)change.Author);
                w.Write(change.Data);
            }
        });

        /// <summary>Reads the list at the end of a Bridge message.</summary>
        public static List<Change> ReadChanges(BinaryReader r)
        {
            var count = r.ReadInt32();
            var changes = new List<Change>();
            for (var i = 0; i < count; i++)
            {
                changes.Add(new Change { Key = r.ReadString(), Version = r.ReadInt32(), Author = r.ReadByte(), Data = r.ReadString() });
            }
            return changes;
        }

        public static byte[] Cursor(int slot, float x, float y) => Build(w =>
        {
            w.Write(slot);
            w.Write(x);
            w.Write(y);
        });

        public static byte[] RequestBridges(string levelKey) => Build(w => w.Write(levelKey ?? string.Empty));

        public static byte[] Ping(float x, float y) => Build(w =>
        {
            w.Write(x);
            w.Write(y);
        });

        public static byte[] Color(byte red, byte green, byte blue) => Build(w =>
        {
            w.Write(red);
            w.Write(green);
            w.Write(blue);
        });

        public static byte[] Heartbeat(float time) => Build(w => w.Write(time));

        public static BinaryReader Read(byte[] payload) => new BinaryReader(new MemoryStream(payload), Encoding.UTF8);

        private delegate void WriteAction(BinaryWriter writer);

        private static byte[] Build(WriteAction write)
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, Encoding.UTF8))
                {
                    write(writer);
                }
                return stream.ToArray();
            }
        }
    }
}
