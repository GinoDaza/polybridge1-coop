using System;
using System.Collections.Generic;
using BepInEx.Logging;
using PolyBridgeCoop.Game;
using PolyBridgeCoop.Net;
using UnityEngine;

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

        private readonly GameAdapter _game = new GameAdapter();
        private readonly Peer _peer = new Peer();
        private readonly BridgeStore _bridges = new BridgeStore();
        private readonly UndoHistory[] _undo = { null, null };

        private ManualLogSource _log;
        private Settings _settings;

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

        public void Init(ManualLogSource log, Settings settings)
        {
            _log = log;
            _settings = settings;
        }

        public void Host()
        {
            try
            {
                _mySlot = HostSlot;
                _peer.StartHost(_settings.Port);
                Status = "Esperando compañero en el puerto " + _settings.Port;
                ResetView();
            }
            catch (Exception e)
            {
                Status = "No se pudo abrir el puerto: " + e.Message;
                _log.LogError(e);
            }
        }

        public void Join(string address)
        {
            _settings.LastAddress = address;
            _mySlot = GuestSlot;
            _peer.Connect(address, _settings.Port);
            Status = "Conectando a " + address + "...";
            ResetView();
        }

        public void Disconnect()
        {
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
            _undo[from] = _game.Apply(GetBridge(to)?.Save, _undo[to]);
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
            _game.Apply(other.Save, _game.CaptureUndo());
            // Not a rebaseline: the next snapshot sends the copy as an ordinary edit.
        }

        public void SendPing()
        {
            if (!InLevel || !_game.TryMouseWorld(out var world))
            {
                return;
            }
            AddPing(world, true);
            _peer.Send(MsgType.Ping, Protocol.Ping(world.x, world.y));
        }

        public void GoToPartnerLevel()
        {
            if (Partner.LevelKey != null && _game.IsCampaignLevel(Partner.LevelKey))
            {
                _game.LoadCampaignLevel(Partner.CampaignLevelName());
            }
        }

        private void Update()
        {
            try
            {
                HandleNetwork();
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
                _log.LogError(e);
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
            _log.LogInfo("Level: " + (key ?? "(none)"));
            SendState();
            if (key != null)
            {
                _peer.Send(MsgType.RequestBridges, Protocol.RequestBridges(key));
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
                _game.Apply(remote, _game.CaptureUndo());
                _rebaseline = true;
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
            var save = _game.Serialize();
            if (save == _baseline)
            {
                return;
            }
            _baseline = save;
            var copy = _bridges.CommitLocal(_levelKey, _viewing, _mySlot, save);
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
            _peer.Send(MsgType.Cursor, Protocol.Cursor(_viewing, world.x, world.y));
        }

        private void HandleNetwork()
        {
            foreach (var e in _peer.Poll())
            {
                switch (e.Kind)
                {
                    case PeerEventKind.Connected:
                        Status = "Conectado (" + e.Text + ")";
                        _log.LogInfo(Status);
                        OnConnected();
                        break;
                    case PeerEventKind.Disconnected:
                        Status = _peer.IsHost ? "Compañero desconectado, esperando..." : "Desconectado";
                        Partner.Clear();
                        _log.LogInfo(Status);
                        break;
                    case PeerEventKind.Error:
                        Status = "Error de red: " + e.Text;
                        _log.LogWarning(Status);
                        break;
                    case PeerEventKind.Message:
                        HandleMessage(e.Type, e.Payload);
                        break;
                }
            }
        }

        private void OnConnected()
        {
            _peer.Send(MsgType.Hello, Protocol.Hello(_settings.PlayerName));
            // Resend whatever is on screen, for the slot it belongs to (also right after a reconnect).
            _rebaseline = false;
            _baseline = null;
            SendState();
            if (InLevel)
            {
                _peer.Send(MsgType.RequestBridges, Protocol.RequestBridges(_levelKey));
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
                        if (version != Protocol.Version)
                        {
                            Status = "Versión distinta del mod (" + version + " vs " + Protocol.Version + ")";
                        }
                        break;
                    case MsgType.State:
                        Partner.LevelKey = NullIfEmpty(r.ReadString());
                        Partner.LevelName = r.ReadString();
                        Partner.Viewing = r.ReadInt32();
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
                        SendBridgesFor(r.ReadString());
                        break;
                    case MsgType.Ping:
                        AddPing(new Vector2(r.ReadSingle(), r.ReadSingle()), false);
                        break;
                }
            }
        }

        private void OnRemoteBridge(string levelKey, int slot, BridgeCopy copy)
        {
            if (slot != HostSlot && slot != GuestSlot)
            {
                return;
            }
            if (!_bridges.AcceptRemote(levelKey, slot, copy))
            {
                return;
            }
            if (levelKey == _levelKey && slot == _viewing && copy.Save != _baseline)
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
            _peer.Send(MsgType.Bridge, Protocol.Bridge(levelKey, slot, copy.Version, copy.Author, copy.Save));

        private void SendState() => _peer.Send(MsgType.State, Protocol.State(_levelKey, _levelName, _viewing));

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
