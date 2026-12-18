using System.Collections.Generic;
using PolyBridgeCoop.Net;

namespace PolyBridgeCoop.Diagnostics
{
    /// <summary>Counters shown in the debug panel. Game thread only.</summary>
    public sealed class SyncStats
    {
        public readonly Dictionary<MsgType, int> SentCount = new Dictionary<MsgType, int>();
        public readonly Dictionary<MsgType, int> ReceivedCount = new Dictionary<MsgType, int>();
        public long BytesSent;
        public long BytesReceived;
        public int LocalCommits;
        public int RemoteAccepted;
        public int RemoteRejected;
        public int RemoteApplied;
        public int Swaps;
        public float LastRttMs = -1f;
        public float LastMessageAt = -1f;
        public int Serializations;
        public float LastSerializeMs;
        public float LastApplyMs;
        public int LastSaveBytes;

        public void Sent(MsgType type, int bytes)
        {
            SentCount[type] = (SentCount.TryGetValue(type, out var n) ? n : 0) + 1;
            BytesSent += bytes;
        }

        public void Received(MsgType type, int bytes, float now)
        {
            ReceivedCount[type] = (ReceivedCount.TryGetValue(type, out var n) ? n : 0) + 1;
            BytesReceived += bytes;
            LastMessageAt = now;
        }

        public void Reset()
        {
            SentCount.Clear();
            ReceivedCount.Clear();
            BytesSent = BytesReceived = 0;
            LocalCommits = RemoteAccepted = RemoteRejected = RemoteApplied = Swaps = Serializations = 0;
            LastRttMs = -1f;
        }
    }
}
