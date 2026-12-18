using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using PolyBridgeCoop.Diagnostics;
using PolyBridgeCoop.Game;
using PolyBridgeCoop.Net;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace PolyBridgeCoop.Coop
{
    /// <summary>
    /// Two bridges per level: slot 0 belongs to the host, slot 1 to the guest.
    /// Each player sees one of them at a time and can edit whichever one they are looking at.
    /// Whenever the bridge on screen changes, the whole bridge is sent (last change wins).
    /// </summary>
    public sealed class CoopController : MonoBehaviour
    {
        public const int HostSlot = 0;
        public const int GuestSlot = 1;

        private const float SnapshotInterval = 0.25f;
        private const float CursorInterval = 0.1f;
        private const float LevelSettleTime = 1.5f;
        private const float HeartbeatInterval = 1f;
        private const float SilenceWarning = 5f;

        private readonly GameAdapter _game = new GameAdapter();
        private readonly Peer _peer = new Peer();
        private readonly BridgeStore _bridges = new BridgeStore();
        private readonly UndoHistory[] _undo = { null, null };

        private Settings _settings;
        private float _nextHeartbeat;
        private bool _silenceWarned;

        private int _mySlot = HostSlot;
        private string _levelKey;
        private string _levelName;
        private float _levelEnteredAt;
        private int _viewing;
        private string _baseline;
        private bool _rebaseline;
        private string _pendingRemote;
        private float _nextSnapshot;
        private float _nextCursor;
        private Vector2 _lastCursor;
        private string _lastApplied;

        public PartnerInfo Partner { get; } = new PartnerInfo();
        public string Status { get; private set; } = "Desconectado";
        public bool IsConnected => _peer.IsConnected;
        public bool IsActive => _peer.IsActive;
        public bool IsHost => _peer.IsHost;
        public int MySlot => _mySlot;
        public int PartnerSlot => 1 - MySlot;
        public int Viewing => _viewing;
        public string LevelKey => _levelKey;
        public string LevelName => _levelName;
        public bool InLevel => _levelKey != null;
        public Settings Settings => _settings;
        public GameAdapter Game => _game;
        public readonly List<PingMark> Pings = new List<PingMark>();
        public SyncStats Stats { get; } = new SyncStats();
        public bool HasPendingRemote => _pendingRemote != null;
        public bool IsRebaselining => _rebaseline;
        public float SecondsSinceLastMessage => Stats.LastMessageAt < 0 ? -1f : Time.realtimeSinceStartup - Stats.LastMessageAt;

        public void Init(Settings settings)
        {
            _settings = settings;
        }

        public void Host()
        {
            try
            {
                _mySlot = HostSlot;
                _peer.StartHost(_settings.Port);
                Status = "Esperando compañero en el puerto " + _settings.Port;
                CoopLog.Info("Hosting on port " + _settings.Port + " as slot " + _mySlot);
                ResetView();
            }
            catch (Exception e)
            {
                Status = "No se pudo abrir el puerto: " + e.Message;
                CoopLog.Error(e);
            }
        }

        public void Join(string address)
        {
            _settings.LastAddress = address;
            _mySlot = GuestSlot;
            _peer.Connect(address, _settings.Port);
            Status = "Conectando a " + address + "...";
            CoopLog.Info("Joining " + address + ":" + _settings.Port + " as slot " + _mySlot);
            ResetView();
        }

        public void Disconnect()
        {
            CoopLog.Info("Disconnect requested");
            _peer.Stop();
            _mySlot = HostSlot;
            Status = "Desconectado";
            Partner.Clear();
            ResetView();
        }

        /// <summary>Show the other bridge: yours or your partner's.</summary>
        public void SwapView()
        {
            if (!InLevel || _game.IsSnapshotBlocked())
            {
                return;
            }
            FlushLocalChanges();
            var from = _viewing;
            var to = 1 - _viewing;
            var target = GetBridge(to);
            CoopLog.Info("Swap view slot " + from + " -> " + to + " (target v" + (target?.Version ?? 0) + ", " + Pieces(target?.Save) + " pieces)");
            Stats.Swaps++;
            _undo[from] = TimedApply(target?.Save, _undo[to]);
            _undo[to] = null;
            _viewing = to;
            _rebaseline = true;
            _pendingRemote = null;
            SendState();
        }

        /// <summary>Replace the bridge on screen with a copy of the other one.</summary>
        public void CopyOtherBridgeHere()
        {
            if (!InLevel || _game.IsSnapshotBlocked())
            {
                return;
            }
            var other = GetBridge(1 - _viewing);
            if (other?.Save == null)
            {
                return;
            }
            CoopLog.Info("Copy slot " + (1 - _viewing) + " v" + other.Version + " into slot " + _viewing);
            TimedApply(other.Save, _game.CaptureUndo());
            // Not a rebaseline: the next snapshot sends the copy as an ordinary edit.
        }

        public void SendPing()
        {
            if (!InLevel || !_game.TryMouseWorld(out var world))
            {
                return;
            }
            AddPing(world, true);
            Send(MsgType.Ping, Protocol.Ping(world.x, world.y));
        }

        public void GoToPartnerLevel()
        {
            if (Partner.LevelKey != null && _game.IsCampaignLevel(Partner.LevelKey))
            {
                CoopLog.Info("Loading partner level " + Partner.CampaignLevelName());
                _game.LoadCampaignLevel(Partner.CampaignLevelName());
            }
        }

        private void Update()
        {
            try
            {
                HandleNetwork();
                Heartbeat();
                TrackLevel();
                if (InLevel && Time.realtimeSinceStartup - _levelEnteredAt > LevelSettleTime)
                {
                    SyncBridge();
                    SyncCursor();
                }
                Pings.RemoveAll(p => Time.realtimeSinceStartup - p.Time > 3f);
            }
            catch (Exception e)
            {
                CoopLog.Error(e);
            }
        }

        private void OnDestroy() => _peer.Dispose();

        private void OnApplicationQuit() => _peer.Dispose();

        private void TrackLevel()
        {
            var key = _game.LevelKey(out var name);
            if (key == _levelKey)
            {
                return;
            }
            _levelKey = key;
            _levelName = name;
            _levelEnteredAt = Time.realtimeSinceStartup;
            ResetView();
            CoopLog.Info("Level changed: " + (key ?? "(none)") + (name != null ? " \"" + name + "\"" : ""));
            SendState();
            if (key != null)
            {
                Send(MsgType.RequestBridges, Protocol.RequestBridges(key));
            }
        }

        private void ResetView()
        {
            _viewing = MySlot;
            _baseline = null;
            _rebaseline = false;
            _pendingRemote = null;
            _undo[0] = _undo[1] = null;
        }

        private void SyncBridge()
        {
            if (_game.IsSnapshotBlocked())
            {
                return;
            }
            if (_pendingRemote != null && !_game.IsUserBusy())
            {
                var remote = _pendingRemote;
                _pendingRemote = null;
                TimedApply(remote, _game.CaptureUndo());
                Stats.RemoteApplied++;
                CoopLog.Debug("Applied remote bridge on slot " + _viewing + " (" + Pieces(remote) + " pieces, " + Stats.LastApplyMs.ToString("0.0") + " ms)");
                _rebaseline = true;
                _lastApplied = remote;
                _nextSnapshot = Time.realtimeSinceStartup + SnapshotInterval;
                return;
            }
            if (Time.realtimeSinceStartup < _nextSnapshot)
            {
                return;
            }
            _nextSnapshot = Time.realtimeSinceStartup + SnapshotInterval;
            if (_rebaseline)
            {
                // The scene now holds a bridge we loaded: remember it without echoing it back.
                _rebaseline = false;
                _baseline = _game.Serialize();
                if (_lastApplied != null && _baseline != _lastApplied)
                {
                    CoopLog.Debug("Loaded bridge re-serialized differently (" + Pieces(_lastApplied) + " -> " + Pieces(_baseline) + " pieces)");
                }
                _lastApplied = null;
                if (_pendingRemote == null)
                {
                    _bridges.Rebase(_levelKey, _viewing, _baseline);
                }
                return;
            }
            FlushLocalChanges();
        }

        private void FlushLocalChanges()
        {
            if (_rebaseline)
            {
                return;
            }
            var watch = Stopwatch.StartNew();
            var save = _game.Serialize();
            Stats.LastSerializeMs = (float)watch.Elapsed.TotalMilliseconds;
            if (save == _baseline)
            {
                return;
            }
            _baseline = save;
            var copy = _bridges.CommitLocal(_levelKey, _viewing, _mySlot, save);
            Stats.LocalCommits++;
            Stats.LastSaveBytes = save.Length;
            CoopLog.Debug("Local edit slot " + _viewing + " -> v" + copy.Version + " (" + Pieces(save) + " pieces, " + save.Length + " chars, serialize " + Stats.LastSerializeMs.ToString("0.0") + " ms)");
            SendBridge(_levelKey, _viewing, copy);
        }

        private void SyncCursor()
        {
            if (!_peer.IsConnected || Time.realtimeSinceStartup < _nextCursor || !_game.TryMouseWorld(out var world))
            {
                return;
            }
            _nextCursor = Time.realtimeSinceStartup + CursorInterval;
            if ((world - _lastCursor).sqrMagnitude < 0.0001f)
            {
                return;
            }
            _lastCursor = world;
            Send(MsgType.Cursor, Protocol.Cursor(_viewing, world.x, world.y));
        }

        private void HandleNetwork()
        {
            foreach (var e in _peer.Poll())
            {
                switch (e.Kind)
                {
                    case PeerEventKind.Connected:
                        Status = "Conectado (" + e.Text + ")";
                        Stats.Reset();
                        Stats.LastMessageAt = Time.realtimeSinceStartup;
                        _silenceWarned = false;
                        CoopLog.Info("Connected to " + e.Text);
                        OnConnected();
                        break;
                    case PeerEventKind.Disconnected:
                        Status = _peer.IsHost ? "Compañero desconectado, esperando..." : "Desconectado";
                        Partner.Clear();
                        CoopLog.Info("Partner disconnected");
                        break;
                    case PeerEventKind.Error:
                        Status = "Error de red: " + e.Text;
                        CoopLog.Warn("Network error: " + e.Text);
                        break;
                    case PeerEventKind.Message:
                        Stats.Received(e.Type, e.Payload.Length + 5, Time.realtimeSinceStartup);
                        _silenceWarned = false;
                        HandleMessage(e.Type, e.Payload);
                        break;
                }
            }
        }

        private void OnConnected()
        {
            Send(MsgType.Hello, Protocol.Hello(_settings.PlayerName));
            // Resend whatever is on screen, for the slot it belongs to (also right after a reconnect).
            _rebaseline = false;
            _baseline = null;
            SendState();
            if (InLevel)
            {
                Send(MsgType.RequestBridges, Protocol.RequestBridges(_levelKey));
            }
        }

        private void HandleMessage(MsgType type, byte[] payload)
        {
            using (var r = Protocol.Read(payload))
            {
                switch (type)
                {
                    case MsgType.Hello:
                        Partner.Name = r.ReadString();
                        var version = r.ReadInt32();
                        CoopLog.Info("Partner hello: \"" + Partner.Name + "\", protocol " + version);
                        if (version != Protocol.Version)
                        {
                            Status = "Versión distinta del mod (" + version + " vs " + Protocol.Version + ")";
                            CoopLog.Warn(Status);
                        }
                        break;
                    case MsgType.State:
                        Partner.LevelKey = NullIfEmpty(r.ReadString());
                        Partner.LevelName = r.ReadString();
                        Partner.Viewing = r.ReadInt32();
                        CoopLog.Info("Partner state: level " + (Partner.LevelKey ?? "(none)") + ", viewing slot " + Partner.Viewing);
                        break;
                    case MsgType.Bridge:
                        var levelKey = r.ReadString();
                        var slot = r.ReadInt32();
                        var copy = new BridgeCopy { Version = r.ReadInt32(), Author = r.ReadInt32(), Save = r.ReadString() };
                        OnRemoteBridge(levelKey, slot, copy);
                        break;
                    case MsgType.Cursor:
                        Partner.CursorSlot = r.ReadInt32();
                        Partner.Cursor = new Vector2(r.ReadSingle(), r.ReadSingle());
                        Partner.CursorTime = Time.realtimeSinceStartup;
                        break;
                    case MsgType.RequestBridges:
                        var requested = r.ReadString();
                        CoopLog.Debug("Partner requested bridges for " + requested);
                        SendBridgesFor(requested);
                        break;
                    case MsgType.Ping:
                        AddPing(new Vector2(r.ReadSingle(), r.ReadSingle()), false);
                        break;
                    case MsgType.Heartbeat:
                        Send(MsgType.HeartbeatAck, Protocol.Heartbeat(r.ReadSingle()));
                        break;
                    case MsgType.HeartbeatAck:
                        Stats.LastRttMs = (Time.realtimeSinceStartup - r.ReadSingle()) * 1000f;
                        break;
                    default:
                        CoopLog.Warn("Unknown message type " + (int)type);
                        break;
                }
            }
        }

        private void OnRemoteBridge(string levelKey, int slot, BridgeCopy copy)
        {
            if (slot != HostSlot && slot != GuestSlot)
            {
                CoopLog.Warn("Bridge for invalid slot " + slot);
                return;
            }
            var mine = _bridges.Get(levelKey, slot);
            var label = "remote slot " + slot + " v" + copy.Version + "/a" + copy.Author + " (" + (levelKey == _levelKey ? "this level" : levelKey) + ")";
            if (!_bridges.AcceptRemote(levelKey, slot, copy))
            {
                Stats.RemoteRejected++;
                CoopLog.Debug("Rejected " + label + ": ours is v" + mine?.Version + "/a" + mine?.Author);
                return;
            }
            Stats.RemoteAccepted++;
            var onScreen = levelKey == _levelKey && slot == _viewing && copy.Save != _baseline;
            CoopLog.Debug("Accepted " + label + ", " + Pieces(copy.Save) + " pieces" + (onScreen ? ", will apply" : ", stored"));
            if (onScreen)
            {
                _pendingRemote = copy.Save;
            }
        }

        private void SendBridgesFor(string levelKey)
        {
            if (levelKey == _levelKey && !_game.IsSnapshotBlocked())
            {
                FlushLocalChanges();
            }
            // Versions decide on the other side, so sending a stale copy is harmless.
            foreach (var slot in new[] { HostSlot, GuestSlot })
            {
                var copy = _bridges.Get(levelKey, slot);
                if (copy?.Save != null)
                {
                    SendBridge(levelKey, slot, copy);
                }
            }
        }

        private void SendBridge(string levelKey, int slot, BridgeCopy copy) =>
            Send(MsgType.Bridge, Protocol.Bridge(levelKey, slot, copy.Version, copy.Author, copy.Save));

        private void SendState() => Send(MsgType.State, Protocol.State(_levelKey, _levelName, _viewing));

        private void Send(MsgType type, byte[] payload)
        {
            if (!_peer.IsConnected)
            {
                return;
            }
            _peer.Send(type, payload);
            Stats.Sent(type, payload.Length + 5);
        }

        private void Heartbeat()
        {
            if (!_peer.IsConnected)
            {
                return;
            }
            var now = Time.realtimeSinceStartup;
            if (now >= _nextHeartbeat)
            {
                _nextHeartbeat = now + HeartbeatInterval;
                Send(MsgType.Heartbeat, Protocol.Heartbeat(now));
            }
            if (!_silenceWarned && Stats.LastMessageAt > 0 && now - Stats.LastMessageAt > SilenceWarning)
            {
                _silenceWarned = true;
                CoopLog.Warn("No messages from partner for " + SilenceWarning + " s (game frozen or network down?)");
            }
        }

        private UndoHistory TimedApply(string save, UndoHistory restore)
        {
            var watch = Stopwatch.StartNew();
            var before = _game.Apply(save, restore);
            Stats.LastApplyMs = (float)watch.Elapsed.TotalMilliseconds;
            return before;
        }

        private static string Pieces(string save) => CoopLog.Verbose ? GameAdapter.CountPieces(save).ToString() : "?";

        /// <summary>Writes both bridges of the current level as readable JSON, plus the sync state.</summary>
        public string DumpState(string directory)
        {
            Directory.CreateDirectory(directory);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var prefix = Path.Combine(directory, stamp + "-" + (_settings.PlayerName ?? "player"));
            var lines = new List<string>
            {
                "player=" + _settings.PlayerName + " slot=" + _mySlot + " host=" + IsHost + " connected=" + IsConnected,
                "level=" + _levelKey + " viewing=" + _viewing + " pendingRemote=" + (_pendingRemote != null) + " rebaseline=" + _rebaseline,
                "partner=" + Partner.Name + " level=" + Partner.LevelKey + " viewing=" + Partner.Viewing,
                "rtt=" + Stats.LastRttMs.ToString("0") + "ms commits=" + Stats.LocalCommits + " accepted=" + Stats.RemoteAccepted
                    + " rejected=" + Stats.RemoteRejected + " applied=" + Stats.RemoteApplied + " swaps=" + Stats.Swaps
            };
            for (var slot = 0; slot < 2; slot++)
            {
                var copy = GetBridge(slot);
                lines.Add("slot" + slot + ": v" + copy?.Version + "/a" + copy?.Author + " pieces=" + (copy?.Save == null ? 0 : GameAdapter.CountPieces(copy.Save)));
                File.WriteAllText(prefix + "-slot" + slot + ".json", GameAdapter.Decode(copy?.Save));
            }
            if (InLevel && !_game.IsSnapshotBlocked())
            {
                File.WriteAllText(prefix + "-onscreen.json", GameAdapter.Decode(_game.Serialize()));
            }
            File.WriteAllText(prefix + "-state.txt", string.Join(Environment.NewLine, lines.ToArray()));
            CoopLog.Info("Dumped state to " + prefix + "-*");
            foreach (var line in lines)
            {
                CoopLog.Info("  " + line);
            }
            return prefix;
        }

        private void AddPing(Vector2 world, bool mine) =>
            Pings.Add(new PingMark { World = world, Mine = mine, Time = Time.realtimeSinceStartup });

        public BridgeCopy GetBridge(int slot) => _bridges.Get(_levelKey, slot);

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;
    }

    public sealed class PartnerInfo
    {
        public string Name;
        public string LevelKey;
        public string LevelName;
        public int Viewing = -1;
        public int CursorSlot = -1;
        public Vector2 Cursor;
        public float CursorTime = -100f;

        public string CampaignLevelName()
        {
            // Key layout: category/fileType/levelName[/extra]
            var parts = LevelKey?.Split('/');
            return parts != null && parts.Length >= 3 ? parts[2] : null;
        }

        public void Clear()
        {
            Name = null;
            LevelKey = null;
            LevelName = null;
            Viewing = -1;
            CursorSlot = -1;
            CursorTime = -100f;
        }
    }

    public sealed class PingMark
    {
        public Vector2 World;
        public bool Mine;
        public float Time;
    }
}
