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
    /// Whenever the bridge on screen changes, the changed pieces are sent and merged on the other side,
    /// so both players can build on the same bridge at once.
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
        /// <summary>The scene as of the last sync: whatever differs from it is a local edit.</summary>
        private BridgeScene _baseline;
        /// <summary>The baseline was just loaded and the game may still be adjusting derived values.</summary>
        private bool _justLoaded;
        private bool _pendingRemote;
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
        public bool HasPendingRemote => _pendingRemote;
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
            if (!TakeSlot(HostSlot))
            {
                return;
            }
            _reconnectAddress = null;
            try
            {
                _peer.StartHost(_settings.Port);
                Status = "Waiting for partner on port " + _settings.Port;
                CoopLog.Info("Hosting on port " + _settings.Port + " as slot " + _mySlot);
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
            if (string.IsNullOrEmpty(address) || !TakeSlot(GuestSlot))
            {
                return;
            }
            _settings.LastAddress = address;
            _reconnectAddress = address;
            _nextReconnect = Time.realtimeSinceStartup + ReconnectInterval;
            _peer.Connect(address, _settings.Port);
            Status = "Connecting to " + address + "...";
            CoopLog.Info("Joining " + address + ":" + _settings.Port + " as slot " + _mySlot);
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

        /// <summary>Whether another bridge can be loaded now; if not, tells the player why.</summary>
        private bool CanChangeScene()
        {
            var reason = !InLevel ? "Open a level first."
                : !IsSettled ? "Level still loading, try again in a second."
                : _game.IsSimulating ? "Stop the simulation first."
                : _game.IsSnapshotBlocked() ? "Wait for the camera to stop."
                : null;
            if (reason != null)
            {
                Notifications.Warn(reason);
            }
            return reason == null;
        }

        /// <summary>Show the other bridge: yours or your partner's.</summary>
        public void SwapView()
        {
            if (!CanChangeScene())
            {
                return;
            }
            var to = 1 - _viewing;
            var target = GetBridge(to);
            if (target == null)
            {
                // Showing an empty stand-in would let an edit overwrite the real bridge.
                var samePlace = Partner.LevelKey == _levelKey;
                Notifications.Warn(!IsConnected ? "Connect to a partner first."
                    : samePlace ? PartnerName + "'s level is still loading, try again."
                    : PartnerName + " isn't on this level yet.");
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
            if (!CanChangeScene())
            {
                return;
            }
            var other = GetBridge(1 - _viewing);
            if (other == null)
            {
                return;
            }
            CoopLog.Info("Copy slot " + (1 - _viewing) + " v" + other.Version + " into slot " + _viewing);
            SyncLocalEdits();
            // The baseline stays as it was, so the next check sends the copy as an ordinary edit.
            TimedApply(other.Compose(), _game.CaptureUndo());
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
                _game.SaveAsAutosave(GetBridge(_mySlot)?.Compose());
            }
            catch (Exception e)
            {
                CoopLog.Error(e);
            }
        }

        public string PartnerName => string.IsNullOrEmpty(Partner.Name) ? "your partner" : Partner.Name;

        public BridgeState GetBridge(int slot) => _bridges.Get(_levelKey, slot);

        /// <summary>Id for a piece this player is creating. Level loading keeps the game's numbering, equal on both sides.</summary>
        public int NextPieceId(int proposed)
        {
            if (!IsSettled || !_game.IsLevelStable() || _game.LevelKey(out _) != _levelKey)
            {
                return proposed;
            }
            return PieceIds.Next(proposed, GetBridge(_viewing)?.MaxId ?? 0, _mySlot);
        }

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
                LeaveScene();
                _levelKey = key;
                _levelName = name;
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
                LeaveScene();
                return;
            }
            if (_settledAt <= 0f)
            {
                _settledAt = Time.realtimeSinceStartup + LevelSettleTime;
                _dirty = true;
            }
        }

        /// <summary>The scene is about to be replaced: remember what our bridge looked like in it.</summary>
        private void LeaveScene()
        {
            if (_settledAt <= 0f)
            {
                return;
            }
            var mine = GetBridge(_mySlot);
            if (mine != null)
            {
                // While on the partner's bridge, the game's autosave gets our stored copy.
                mine.LeftScene = _viewing == _mySlot && _baseline != null ? _baseline : mine.Compose();
            }
            _settledAt = 0f;
            _baseline = null;
            _justLoaded = false;
            _pendingRemote = false;
            _undo[0] = _undo[1] = null;
            if (_viewing != _mySlot)
            {
                _viewing = _mySlot;
                SendState();
            }
        }

        private void SyncBridge()
        {
            if (_game.IsSnapshotBlocked())
            {
                return;
            }
            var now = Time.realtimeSinceStartup;
            if (_pendingRemote && !_game.IsUserBusy())
            {
                SyncLocalEdits(); // edits made since the last check must survive the reload
                _pendingRemote = false;
                var merged = GetBridge(_viewing)?.Compose();
                if (merged != null && _baseline.Diff(merged, false).Count > 0)
                {
                    LoadScene(merged, _game.CaptureUndo());
                    Stats.RemoteApplied++;
                    CoopLog.Debug("Loaded merged bridge on slot " + _viewing + " (" + merged.PieceCount + " pieces, " + Stats.LastApplyMs.ToString("0.0") + " ms)");
                }
                _nextSnapshot = now + SnapshotInterval;
                return;
            }
            if (now < _nextSnapshot)
            {
                return;
            }
            _nextSnapshot = now + SnapshotInterval;
            // Serializing costs a few ms on big bridges: only when something may have changed,
            // plus a periodic full check for edits we can't observe (e.g. hydraulics settings).
            if (_dirty || _justLoaded || now >= _nextFullCheck)
            {
                _nextFullCheck = now + FullCheckInterval;
                SyncLocalEdits();
            }
        }

        /// <summary>Finds what the player changed on screen since the last check, stores it and sends it.</summary>
        private void SyncLocalEdits()
        {
            if (!IsSettled || _game.IsSnapshotBlocked())
            {
                return;
            }
            _dirty = false;
            var watch = Stopwatch.StartNew();
            var scene = _game.ReadScene();
            Stats.LastSerializeMs = (float)watch.Elapsed.TotalMilliseconds;
            Stats.Serializations++;
            if (_baseline == null)
            {
                EnterScene(scene);
                return;
            }
            var bridge = GetBridge(_viewing);
            var known = bridge.Keys();
            var changes = bridge.CommitLocal(_mySlot, _baseline, scene, _justLoaded);
            _baseline = scene;
            _justLoaded = false;
            if (changes.Count > 0)
            {
                Stats.LocalCommits++;
                CoopLog.Debug("Local edit slot " + _viewing + " -> v" + bridge.Version + " (" + changes.Count + " changes, " + scene.PieceCount + " pieces, read " + Stats.LastSerializeMs.ToString("0.0") + " ms)");
                SendChanges(_levelKey, _viewing, bridge, changes);
                JoinOverlaps(_levelKey, _viewing, bridge, changes, known);
            }
        }

        /// <summary>First look at a freshly loaded level: the scene holds our own bridge, from the game's autosave.</summary>
        private void EnterScene(BridgeScene scene)
        {
            _baseline = scene;
            var bridge = GetBridge(_mySlot);
            if (bridge?.LeftScene != null)
            {
                // We were here before and the partner may have kept building: keep their changes and add ours.
                // An empty scene means the game had no autosave, not that the player deleted everything.
                if (scene.PieceCount > 0)
                {
                    var changes = bridge.CommitLocal(_mySlot, bridge.LeftScene, scene, true);
                    if (changes.Count > 0)
                    {
                        SendChanges(_levelKey, _mySlot, bridge, changes);
                    }
                }
                bridge.LeftScene = null;
                _pendingRemote = true;
                return;
            }
            var epoch = Math.Max(DateTime.UtcNow.Ticks, (bridge?.Epoch ?? 0) + 1);
            bridge = _bridges.Create(_levelKey, _mySlot, epoch);
            bridge.CommitLocal(_mySlot, new BridgeScene(), scene, false);
            CoopLog.Debug("Own bridge starts from the scene (" + scene.PieceCount + " pieces)");
            SendFullBridge(_levelKey, _mySlot);
        }

        /// <summary>The host merges joints both players created at the same spot.</summary>
        private void JoinOverlaps(string levelKey, int slot, BridgeState bridge, List<Change> recent, HashSet<string> known)
        {
            if (_mySlot != HostSlot)
            {
                return;
            }
            var joined = bridge.JoinOverlaps(_mySlot, recent, known);
            if (joined.Count > 0)
            {
                CoopLog.Debug("Joined " + joined.Count + " overlapping joints on slot " + slot);
                SendChanges(levelKey, slot, bridge, joined);
                _pendingRemote |= levelKey == _levelKey && slot == _viewing;
            }
        }

        /// <summary>Puts a bridge in the scene and takes it as the new baseline. Returns the undo history it replaced.</summary>
        private UndoHistory LoadScene(BridgeScene bridge, UndoHistory undo)
        {
            UndoHistory before = null;
            try
            {
                before = TimedApply(bridge, undo);
            }
            finally
            {
                // What the game really loaded: a piece it refused must not look like the player deleted it.
                _baseline = _game.ReadScene();
                _justLoaded = true;
                var missing = bridge.Diff(_baseline, true).Count;
                if (missing > 0)
                {
                    CoopLog.Warn("The game loaded " + missing + " entries differently");
                }
            }
            return before;
        }

        /// <summary>Loads the given slot's bridge into the scene, keeping each bridge's undo history.</summary>
        private void ShowSlot(int to)
        {
            SyncLocalEdits();
            var target = GetBridge(to);
            if (target == null)
            {
                return;
            }
            var from = _viewing;
            var scene = target.Compose();
            CoopLog.Info("Swap view slot " + from + " -> " + to + " (target v" + target.Version + ", " + scene.PieceCount + " pieces)");
            Stats.Swaps++;
            _viewing = to;
            _pendingRemote = false;
            _undo[from] = LoadScene(scene, _undo[to] ?? new UndoHistory());
            _undo[to] = null;
            SendState();
        }

        /// <summary>Put this player's own bridge back on screen.</summary>
        private void ReturnToOwnBridge()
        {
            if (IsViewingPartner && IsSettled && !_game.IsSnapshotBlocked())
            {
                ShowSlot(_mySlot);
            }
        }

        /// <summary>Switches between the host and guest roles. False if it can't be done right now.</summary>
        private bool TakeSlot(int slot)
        {
            ReturnToOwnBridge();
            if (slot == _mySlot)
            {
                return true;
            }
            if (IsViewingPartner)
            {
                Notifications.Warn("Stop the simulation first.");
                return false;
            }
            // Everything stored belongs to the old roles; what is on screen is our own bridge.
            _bridges.Clear();
            _mySlot = _viewing = slot;
            _baseline = null;
            _justLoaded = _pendingRemote = false;
            _undo[0] = _undo[1] = null;
            _dirty = true;
            return true;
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
            SendState();
            if (InLevel)
            {
                SendBridgesFor(_levelKey);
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
                        var epoch = r.ReadInt64();
                        var full = r.ReadBoolean();
                        OnRemoteBridge(levelKey, slot, epoch, full, Protocol.ReadChanges(r));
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

        private void OnRemoteBridge(string levelKey, int slot, long epoch, bool full, List<Change> changes)
        {
            if (slot != HostSlot && slot != GuestSlot)
            {
                CoopLog.Warn("Bridge for invalid slot " + slot);
                return;
            }
            var bridge = _bridges.Get(levelKey, slot);
            var label = (full ? "full bridge" : "changes") + " for slot " + slot + " (" + changes.Count + " entries, " + (levelKey == _levelKey ? "this level" : levelKey) + ")";
            if (bridge != null && epoch < bridge.Epoch)
            {
                Stats.RemoteRejected++;
                CoopLog.Debug("Ignored " + label + ": we have a newer bridge");
                return;
            }
            if (bridge == null || epoch > bridge.Epoch)
            {
                if (!full)
                {
                    CoopLog.Debug("Got " + label + " for a bridge we don't have, asking for all of it");
                    Send(MsgType.RequestBridges, Protocol.RequestBridges(levelKey));
                    return;
                }
                bridge = _bridges.Create(levelKey, slot, epoch);
            }
            var known = bridge.Keys();
            var taken = bridge.Merge(changes);
            if (taken == 0)
            {
                Stats.RemoteRejected++;
                return;
            }
            Stats.RemoteAccepted++;
            CoopLog.Debug("Merged " + taken + " of " + label + " -> v" + bridge.Version);
            JoinOverlaps(levelKey, slot, bridge, changes, known);
            if (levelKey != _levelKey || slot != _viewing || _baseline == null)
            {
                return;
            }
            _pendingRemote = true;
            if (slot == _mySlot && !full && Time.realtimeSinceStartup - _lastEditToast > EditToastCooldown)
            {
                _lastEditToast = Time.realtimeSinceStartup;
                Notifications.Info(PartnerName + " is editing your bridge");
            }
        }

        private void SendBridgesFor(string levelKey)
        {
            if (levelKey == _levelKey)
            {
                SyncLocalEdits();
            }
            // Versions decide on the other side, so sending a stale copy is harmless.
            SendFullBridge(levelKey, HostSlot);
            SendFullBridge(levelKey, GuestSlot);
        }

        private void SendFullBridge(string levelKey, int slot)
        {
            var bridge = _bridges.Get(levelKey, slot);
            if (bridge != null)
            {
                Send(MsgType.Bridge, Protocol.Bridge(levelKey, slot, bridge.Epoch, true, bridge.AllChanges()));
            }
        }

        private void SendChanges(string levelKey, int slot, BridgeState bridge, List<Change> changes) =>
            Send(MsgType.Bridge, Protocol.Bridge(levelKey, slot, bridge.Epoch, false, changes));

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
            if (_reconnectAddress == null || _peer.IsConnected || _peer.IsConnecting || Time.realtimeSinceStartup < _nextReconnect)
            {
                return;
            }
            _nextReconnect = Time.realtimeSinceStartup + ReconnectInterval;
            CoopLog.Debug("Reconnecting to " + _reconnectAddress);
            _peer.Connect(_reconnectAddress, _settings.Port);
        }

        // ---- Helpers --------------------------------------------------------------------------

        private UndoHistory TimedApply(BridgeScene bridge, UndoHistory restore)
        {
            var watch = Stopwatch.StartNew();
            var before = _game.Apply(bridge, restore);
            Stats.LastApplyMs = (float)watch.Elapsed.TotalMilliseconds;
            return before;
        }

        private void AddPing(Vector2 world, bool mine)
        {
            Pings.RemoveAll(p => p.Mine == mine); // only the latest ping of each player matters
            Pings.Add(new PingMark { World = world, Mine = mine, Time = Time.realtimeSinceStartup });
            _game.PlayPingSound();
        }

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
                "level=" + _levelKey + " settled=" + IsSettled + " viewing=" + _viewing + " pendingRemote=" + _pendingRemote + " justLoaded=" + _justLoaded,
                "partner=" + Partner.Name + " level=" + Partner.LevelKey + " viewing=" + Partner.Viewing,
                "rtt=" + Stats.LastRttMs.ToString("0") + "ms commits=" + Stats.LocalCommits + " accepted=" + Stats.RemoteAccepted
                    + " rejected=" + Stats.RemoteRejected + " applied=" + Stats.RemoteApplied + " swaps=" + Stats.Swaps
            };
            for (var slot = 0; slot < 2; slot++)
            {
                var copy = GetBridge(slot);
                lines.Add("slot" + slot + ": v" + copy?.Version + "/a" + copy?.LastAuthor + " pieces=" + (copy?.Compose().PieceCount ?? 0));
                File.WriteAllText(prefix + "-slot" + slot + ".json", copy?.Compose().ToJson() ?? string.Empty);
            }
            if (InLevel && !_game.IsSnapshotBlocked())
            {
                File.WriteAllText(prefix + "-onscreen.json", _game.ReadScene().ToJson());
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
        public const float Lifetime = 1.8f;

        public Vector2 World;
        public bool Mine;
        public float Time;
    }
}
