using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using PolyBridgeCoop.Diagnostics;
using PolyBridgeCoop.Game;
using PolyBridgeCoop.Net;
using UnityEngine;

namespace PolyBridgeCoop.Coop
{
    /// <summary>
    /// Two bridges per level: slot 0 belongs to the host, slot 1 to the guest.
    /// Each player sees one of them at a time and can edit whichever one they are looking at.
    /// Whenever the bridge on screen changes, the whole bridge is sent; versions make both games
    /// settle on the same copy when both edit at once.
    /// </summary>
    public sealed class CoopController : MonoBehaviour
    {
        public const int HostSlot = 0;
        public const int GuestSlot = 1;

        private const float SnapshotInterval = 0.25f;
        private const float FullCheckInterval = 2f;
        private const float CursorInterval = 0.1f;
        private const float LevelSettleTime = 1.5f;
        private const float HeartbeatInterval = 1f;
        private const float SilenceWarning = 5f;
        private const float SilenceTimeout = 15f;
        private const float ReconnectInterval = 3f;
        private const float EditToastCooldown = 8f;

        private readonly GameAdapter _game = new GameAdapter();
        private readonly Peer _peer = new Peer();
        private readonly BridgeStore _bridges = new BridgeStore();
        private readonly UndoHistory[] _undo = { null, null };

        private Settings _settings;
        private int _mySlot = HostSlot;
        private string _levelKey;
        private string _levelName;
        private float _settledAt;
        private int _viewing;
        private string _baseline;
        private bool _rebaseline;
        private string _pendingRemote;
        private string _lastApplied;
        private bool _dirty = true;
        private float _nextSnapshot;
        private float _nextFullCheck;
        private float _nextCursor;
        private Vector2 _lastCursor;
        private float _nextHeartbeat;
        private bool _silenceWarned;
        private bool _protocolMismatch;
        private string _reconnectAddress;
        private float _nextReconnect;
        private float _lastEditToast = -100f;

        public static CoopController Instance { get; private set; }

        public PartnerInfo Partner { get; } = new PartnerInfo();
        public SyncStats Stats { get; } = new SyncStats();
        public Notifications Notifications { get; } = new Notifications();
        public readonly List<PingMark> Pings = new List<PingMark>();

        public string Status { get; private set; } = "Disconnected";
        public bool IsConnected => _peer.IsConnected;
        public bool IsActive => _peer.IsActive || _reconnectAddress != null;
        public bool IsHost => _peer.IsHost;
        public bool IsReconnecting => _reconnectAddress != null && !_peer.IsConnected;
        public int MySlot => _mySlot;
        public int PartnerSlot => 1 - _mySlot;
        public int Viewing => _viewing;
        public bool IsViewingPartner => InLevel && _viewing != _mySlot;
        public string LevelKey => _levelKey;
        public string LevelName => _levelName;
        public bool InLevel => _levelKey != null;
        public bool IsSettled => InLevel && _settledAt > 0 && Time.realtimeSinceStartup >= _settledAt;
        public Settings Settings => _settings;
        public GameAdapter Game => _game;
        public bool HasPendingRemote => _pendingRemote != null;
        public bool IsRebaselining => _rebaseline;
        public bool ProtocolMismatch => _protocolMismatch;
        public float SecondsSinceLastMessage => Stats.LastMessageAt < 0 ? -1f : Time.realtimeSinceStartup - Stats.LastMessageAt;

        public void Init(Settings settings)
        {
            _settings = settings;
            Instance = this;
        }

        /// <summary>Something in the scene may have changed: check the bridge at the next tick.</summary>
        public void MarkDirty() => _dirty = true;

        // ---- Player actions -------------------------------------------------------------------

        public void Host()
        {
            ReturnToOwnBridge();
            _reconnectAddress = null;
            try
            {
                _mySlot = HostSlot;
                _peer.StartHost(_settings.Port);
                Status = "Waiting for partner on port " + _settings.Port;
                CoopLog.Info("Hosting on port " + _settings.Port + " as slot " + _mySlot);
                AdoptSceneAsOwnBridge();
            }
            catch (Exception e)
            {
                Status = "Could not open port " + _settings.Port + ": " + e.Message;
                Notifications.Error(Status);
                CoopLog.Error(e);
            }
        }

        public void Join(string address)
        {
            if (string.IsNullOrEmpty(address))
            {
                return;
            }
            ReturnToOwnBridge();
            _settings.LastAddress = address;
            _mySlot = GuestSlot;
            _reconnectAddress = address;
            _nextReconnect = Time.realtimeSinceStartup + ReconnectInterval;
            _peer.Connect(address, _settings.Port);
            Status = "Connecting to " + address + "...";
            CoopLog.Info("Joining " + address + ":" + _settings.Port + " as slot " + _mySlot);
            AdoptSceneAsOwnBridge();
        }

        public void Disconnect()
        {
            CoopLog.Info("Disconnect requested");
            _reconnectAddress = null;
            _peer.Stop();
            Status = "Disconnected";
            Partner.Clear();
            ReturnToOwnBridge();
        }

        /// <summary>Show the other bridge: yours or your partner's.</summary>
        public void SwapView()
        {
            if (!InLevel || !IsSettled || _game.IsSnapshotBlocked())
            {
                Notifications.Warn("Can't switch bridges right now (stop the simulation first).");
                return;
            }
            var to = 1 - _viewing;
            var target = GetBridge(to);
            if (to != _mySlot && target?.Save == null)
            {
                // Showing an empty stand-in would let an edit overwrite the real bridge.
                Notifications.Warn(IsConnected ? "Your partner's bridge hasn't arrived yet." : "Connect to a partner first.");
                if (IsConnected)
                {
                    Send(MsgType.RequestBridges, Protocol.RequestBridges(_levelKey));
                }
                return;
            }
            ShowSlot(to);
            Notifications.Info(to == _mySlot ? "Back on your bridge" : "Now on " + PartnerName + "'s bridge");
        }

        /// <summary>Replace the bridge on screen with a copy of the other one.</summary>
        public void CopyOtherBridgeHere()
        {
            if (!InLevel || !IsSettled || _game.IsSnapshotBlocked())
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
            _dirty = true;
            Notifications.Info("Copied");
        }

        public void SendPing()
        {
            if (!InLevel || !_game.TryMouseWorld(out var world))
            {
                return;
            }
            SendPing(world);
        }

        public void SendPing(Vector2 world)
        {
            AddPing(world, true);
            Send(MsgType.Ping, Protocol.Ping(world.x, world.y));
        }

        public Color MyColor => _settings.PlayerColor ?? DefaultColor(_mySlot);

        public Color PartnerColor => Partner.Color ?? DefaultColor(PartnerSlot);

        /// <summary>Null goes back to the default color of this player's role.</summary>
        public void SetColor(Color? color)
        {
            _settings.PlayerColor = color;
            SendColor();
        }

        private void SendColor()
        {
            if (_peer.IsConnected)
            {
                Color32 c = MyColor;
                Send(MsgType.Color, Protocol.Color(c.r, c.g, c.b));
            }
        }

        private static Color DefaultColor(int slot) =>
            slot == HostSlot ? new Color(0.2f, 0.75f, 1f) : new Color(1f, 0.55f, 0.1f);

        public bool CanGoToPartnerLevel =>
            Partner.LevelKey != null && Partner.LevelKey != _levelKey && _game.IsCampaignLevel(Partner.LevelKey);

        public void GoToPartnerLevel()
        {
            if (!CanGoToPartnerLevel)
            {
                return;
            }
            ReturnToOwnBridge();
            CoopLog.Info("Loading partner level " + Partner.CampaignLevelName());
            _game.LoadCampaignLevel(Partner.CampaignLevelName());
        }

        public void SaveOwnBridgeAsAutosave()
        {
            try
            {
                _game.SaveAsAutosave(GetBridge(_mySlot)?.Save);
            }
            catch (Exception e)
            {
                CoopLog.Error(e);
            }
        }

        public string PartnerName => string.IsNullOrEmpty(Partner.Name) ? "your partner" : Partner.Name;

        public BridgeCopy GetBridge(int slot) => _bridges.Get(_levelKey, slot);

        // ---- Frame loop -----------------------------------------------------------------------

        private void Update()
        {
            try
            {
                HandleNetwork();
                Heartbeat();
                Reconnect();
                TrackLevel();
                if (IsSettled)
                {
                    SyncBridge();
                    SyncCursor();
                }
                if (Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1))
                {
                    _dirty = true;
                }
                Pings.RemoveAll(p => Time.realtimeSinceStartup - p.Time > PingMark.Lifetime);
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
            if (key != _levelKey)
            {
                _levelKey = key;
                _levelName = name;
                _settledAt = 0f;
                _viewing = _mySlot;
                _undo[0] = _undo[1] = null;
                _pendingRemote = null;
                _rebaseline = false;
                CoopLog.Info("Level changed: " + (key ?? "(none)") + (name != null ? " \"" + name + "\"" : ""));
                SendState();
                if (key != null)
                {
                    Send(MsgType.RequestBridges, Protocol.RequestBridges(key));
                }
            }
            if (key == null)
            {
                return;
            }
            if (!_game.IsLevelStable())
            {
                // Still switching levels: the scene may hold the previous bridge.
                _settledAt = 0f;
                return;
            }
            if (_settledAt <= 0f)
            {
                _settledAt = Time.realtimeSinceStartup + LevelSettleTime;
                // The scene's bridge (from the game's autosave) is ours until the partner's copy says otherwise.
                _baseline = null;
                _dirty = true;
            }
        }

        private void SyncBridge()
        {
            if (_game.IsSnapshotBlocked())
            {
                return;
            }
            var now = Time.realtimeSinceStartup;
            if (_pendingRemote != null && !_game.IsUserBusy())
            {
                var remote = _pendingRemote;
                _pendingRemote = null;
                TimedApply(remote, _game.CaptureUndo());
                Stats.RemoteApplied++;
                CoopLog.Debug("Applied remote bridge on slot " + _viewing + " (" + Pieces(remote) + " pieces, " + Stats.LastApplyMs.ToString("0.0") + " ms)");
                _rebaseline = true;
                _lastApplied = remote;
                _nextSnapshot = now + SnapshotInterval;
                return;
            }
            if (now < _nextSnapshot)
            {
                return;
            }
            _nextSnapshot = now + SnapshotInterval;
            if (_rebaseline)
            {
                // The scene now holds a bridge we loaded: remember it without echoing it back.
                _rebaseline = false;
                _dirty = false;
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
            // Serializing costs a few ms on big bridges: only when something may have changed,
            // plus a periodic full check for edits we can't observe (e.g. hydraulics settings).
            if (_dirty || now >= _nextFullCheck)
            {
                _nextFullCheck = now + FullCheckInterval;
                _dirty = false;
                FlushLocalChanges();
            }
        }

        private void FlushLocalChanges()
        {
            if (_rebaseline || !IsSettled || _game.IsSnapshotBlocked())
            {
                return;
            }
            var watch = Stopwatch.StartNew();
            var save = _game.Serialize();
            Stats.LastSerializeMs = (float)watch.Elapsed.TotalMilliseconds;
            Stats.Serializations++;
            if (save == _baseline)
            {
                return;
            }
            _baseline = save;
            if (_protocolMismatch)
            {
                return;
            }
            var copy = _bridges.CommitLocal(_levelKey, _viewing, _mySlot, save);
            Stats.LocalCommits++;
            Stats.LastSaveBytes = save.Length;
            CoopLog.Debug("Local edit slot " + _viewing + " -> v" + copy.Version + " (" + Pieces(save) + " pieces, " + save.Length + " chars, serialize " + Stats.LastSerializeMs.ToString("0.0") + " ms)");
            SendBridge(_levelKey, _viewing, copy);
        }

        /// <summary>Loads the given slot's bridge into the scene, keeping each bridge's undo history.</summary>
        private void ShowSlot(int to)
        {
            FlushLocalChanges();
            var from = _viewing;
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

        /// <summary>Before the role changes, put this player's own bridge back on screen.</summary>
        private void ReturnToOwnBridge()
        {
            if (IsViewingPartner && IsSettled && !_game.IsSnapshotBlocked())
            {
                ShowSlot(_mySlot);
            }
        }

        /// <summary>Whatever is on screen now is this player's bridge for the current slot.</summary>
        private void AdoptSceneAsOwnBridge()
        {
            _viewing = _mySlot;
            _baseline = null;
            _rebaseline = false;
            _pendingRemote = null;
            _undo[0] = _undo[1] = null;
            _dirty = true;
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

        // ---- Network --------------------------------------------------------------------------

        private void HandleNetwork()
        {
            foreach (var e in _peer.Poll())
            {
                switch (e.Kind)
                {
                    case PeerEventKind.Connected:
                        Status = "Connected (" + e.Text + ")";
                        Stats.Reset();
                        Stats.LastMessageAt = Time.realtimeSinceStartup;
                        _silenceWarned = false;
                        _protocolMismatch = false;
                        CoopLog.Info("Connected to " + e.Text);
                        OnConnected();
                        break;
                    case PeerEventKind.Disconnected:
                        Status = _peer.IsHost ? "Partner left, waiting..." : (_reconnectAddress != null ? "Connection lost, retrying..." : "Disconnected");
                        if (Partner.Name != null)
                        {
                            Notifications.Warn(PartnerName + " disconnected");
                        }
                        Partner.Clear();
                        CoopLog.Info("Partner disconnected");
                        break;
                    case PeerEventKind.Error:
                        if (!IsReconnecting)
                        {
                            Status = "Network error: " + e.Text;
                        }
                        CoopLog.Warn("Network error: " + e.Text);
                        break;
                    case PeerEventKind.Message:
                        Stats.Received(e.Type, e.Payload.Length + 5, Time.realtimeSinceStartup);
                        _silenceWarned = false;
                        try
                        {
                            HandleMessage(e.Type, e.Payload);
                        }
                        catch (Exception ex)
                        {
                            CoopLog.Warn("Bad " + e.Type + " message (" + e.Payload.Length + " bytes): " + ex.Message);
                        }
                        break;
                }
            }
        }

        private void OnConnected()
        {
            Send(MsgType.Hello, Protocol.Hello(_settings.PlayerName));
            SendColor();
            // Resend whatever is on screen, for the slot it belongs to.
            _baseline = null;
            _dirty = true;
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
                if (type == MsgType.Hello)
                {
                    Partner.Name = r.ReadString();
                    var version = r.ReadInt32();
                    CoopLog.Info("Partner hello: \"" + Partner.Name + "\", protocol " + version);
                    _protocolMismatch = version != Protocol.Version;
                    if (_protocolMismatch)
                    {
                        Status = "Different mod version (theirs " + version + ", mine " + Protocol.Version + "): update both";
                        Notifications.Error(Status);
                        CoopLog.Warn(Status);
                    }
                    else
                    {
                        Notifications.Info(PartnerName + " joined");
                    }
                    return;
                }
                if (_protocolMismatch && type != MsgType.Heartbeat && type != MsgType.HeartbeatAck)
                {
                    return;
                }
                switch (type)
                {
                    case MsgType.State:
                        var previousViewing = Partner.Viewing;
                        var previousLevel = Partner.LevelKey;
                        Partner.LevelKey = NullIfEmpty(r.ReadString());
                        Partner.LevelName = r.ReadString();
                        Partner.Viewing = r.ReadInt32();
                        CoopLog.Info("Partner state: level " + (Partner.LevelKey ?? "(none)") + ", viewing slot " + Partner.Viewing);
                        AnnouncePartnerState(previousLevel, previousViewing);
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
                        if (InLevel && Partner.LevelKey == _levelKey)
                        {
                            AddPing(new Vector2(r.ReadSingle(), r.ReadSingle()), false);
                        }
                        break;
                    case MsgType.Color:
                        Partner.Color = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), 255);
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

        private void AnnouncePartnerState(string previousLevel, int previousViewing)
        {
            if (Partner.LevelKey != previousLevel && Partner.LevelKey != null)
            {
                Notifications.Info(Partner.LevelKey == _levelKey ? PartnerName + " is on your level" : PartnerName + " is on " + Partner.LevelName);
            }
            if (Partner.LevelKey == _levelKey && Partner.Viewing != previousViewing && previousViewing >= 0)
            {
                Notifications.Info(Partner.Viewing == _mySlot ? PartnerName + " is looking at your bridge" : PartnerName + " went back to their bridge");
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
                if (slot == _mySlot && copy.Author != _mySlot && Time.realtimeSinceStartup - _lastEditToast > EditToastCooldown)
                {
                    _lastEditToast = Time.realtimeSinceStartup;
                    Notifications.Info(PartnerName + " is editing your bridge");
                }
            }
        }

        private void SendBridgesFor(string levelKey)
        {
            if (levelKey == _levelKey)
            {
                FlushLocalChanges();
            }
            // Versions decide on the other side, so sending a stale copy is harmless.
            foreach (var slot in new[] { HostSlot, GuestSlot })
            {
                var copy = _bridges.Get(levelKey, slot);
                if (copy?.Save != null && copy.Version > 0)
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
            var silence = Stats.LastMessageAt > 0 ? now - Stats.LastMessageAt : 0f;
            if (!_silenceWarned && silence > SilenceWarning)
            {
                _silenceWarned = true;
                CoopLog.Warn("No messages from partner for " + SilenceWarning + " s (game frozen or network down?)");
            }
            if (silence > SilenceTimeout)
            {
                // A VPN can leave a dead TCP link open for minutes: drop it so the guest reconnects.
                CoopLog.Warn("Partner silent for " + SilenceTimeout + " s, dropping the connection");
                Stats.LastMessageAt = now;
                _peer.Kick();
            }
        }

        private void Reconnect()
        {
            if (_reconnectAddress == null || _peer.IsConnected || Time.realtimeSinceStartup < _nextReconnect)
            {
                return;
            }
            _nextReconnect = Time.realtimeSinceStartup + ReconnectInterval;
            CoopLog.Debug("Reconnecting to " + _reconnectAddress);
            _peer.Connect(_reconnectAddress, _settings.Port);
        }

        // ---- Helpers --------------------------------------------------------------------------

        private UndoHistory TimedApply(string save, UndoHistory restore)
        {
            var watch = Stopwatch.StartNew();
            var before = _game.Apply(save, restore);
            Stats.LastApplyMs = (float)watch.Elapsed.TotalMilliseconds;
            return before;
        }

        private void AddPing(Vector2 world, bool mine)
        {
            Pings.RemoveAll(p => p.Mine == mine); // only the latest ping of each player matters
            Pings.Add(new PingMark { World = world, Mine = mine, Time = Time.realtimeSinceStartup });
            _game.PlayPingSound();
        }

        private static string Pieces(string save) => CoopLog.Verbose ? GameAdapter.CountPieces(save).ToString() : "?";

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

        /// <summary>Writes both bridges of the current level as readable JSON, plus the sync state.</summary>
        public string DumpState(string directory)
        {
            Directory.CreateDirectory(directory);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var prefix = Path.Combine(directory, stamp + "-" + (_settings.PlayerName ?? "player"));
            var lines = new List<string>
            {
                "player=" + _settings.PlayerName + " slot=" + _mySlot + " host=" + IsHost + " connected=" + IsConnected,
                "level=" + _levelKey + " settled=" + IsSettled + " viewing=" + _viewing + " pendingRemote=" + (_pendingRemote != null) + " rebaseline=" + _rebaseline,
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
        public Color? Color;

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
            Color = null;
        }
    }

    public sealed class PingMark
    {
        public const float Lifetime = 4f;

        public Vector2 World;
        public bool Mine;
        public float Time;
    }
}
