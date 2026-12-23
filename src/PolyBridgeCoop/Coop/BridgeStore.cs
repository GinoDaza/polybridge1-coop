using System.Collections.Generic;
using System.Globalization;

namespace PolyBridgeCoop.Coop
{
    /// <summary>The latest known state of one bridge entry. This is also what travels over the network.</summary>
    public sealed class Change
    {
        public string Key;
        public int Version;
        public int Author;
        /// <summary>The entry's JSON; empty when deleted; "=ID" for a joint replaced by another at the same spot.</summary>
        public string Data;

        public bool IsDeleted => Data.Length == 0;
        public bool IsAlias => Data.Length > 0 && Data[0] == '=';
        public bool IsLive => !IsDeleted && !IsAlias;

        /// <summary>Total order shared by both players: higher version wins, ties go to the higher author slot.</summary>
        public bool IsNewerThan(Change other) =>
            other == null || Version > other.Version || (Version == other.Version && Author > other.Author);
    }

    /// <summary>
    /// One bridge both players may edit at once. Every entry has its own version, so edits to different pieces
    /// always merge; only edits to the same piece compete, and both games pick the same winner.
    /// </summary>
    public sealed class BridgeState
    {
        private readonly Dictionary<string, Change> _changes = new Dictionary<string, Change>();

        public BridgeState(long epoch)
        {
            Epoch = epoch;
        }

        /// <summary>
        /// Identifies one lineage of this bridge. Copies from different lineages (a game was restarted) use
        /// unrelated ids and cannot be merged: the newest lineage replaces the older one.
        /// </summary>
        public long Epoch { get; }

        public int Version { get; private set; }
        public int LastAuthor { get; private set; }

        /// <summary>What the owner's scene held when leaving the level, to tell later what changed meanwhile.</summary>
        public BridgeScene LeftScene;

        /// <summary>Highest piece id ever used, deleted pieces included.</summary>
        public int MaxId { get; private set; }

        public List<Change> AllChanges() => new List<Change>(_changes.Values);

        /// <summary>Records what a player changed in their scene. Returns the changes to send.</summary>
        public List<Change> CommitLocal(int author, BridgeScene from, BridgeScene to, bool structureOnly)
        {
            var result = new List<Change>();
            var keys = from.Diff(to, structureOnly);
            if (keys.Count == 0)
            {
                return result;
            }
            var version = Version + 1;
            // Pieces hidden by a merge must not reappear once the edit removes what was hiding them.
            var visible = Compose();
            foreach (var change in AllChanges())
            {
                if (change.IsLive && !visible.Items.ContainsKey(change.Key) && !keys.Contains(change.Key))
                {
                    result.Add(new Change { Key = change.Key, Version = version, Author = author, Data = string.Empty });
                }
            }
            foreach (var key in keys)
            {
                result.Add(new Change
                {
                    Key = key, Version = version, Author = author,
                    Data = to.Items.TryGetValue(key, out var item) ? item.Json : string.Empty
                });
            }
            foreach (var change in result)
            {
                Put(change);
            }
            return result;
        }

        /// <summary>Takes the partner's changes that win over ours. Returns how many were taken.</summary>
        public int Merge(List<Change> changes)
        {
            var taken = 0;
            foreach (var change in changes)
            {
                _changes.TryGetValue(change.Key, out var current);
                if (change.IsNewerThan(current))
                {
                    Put(change);
                    taken++;
                }
            }
            return taken;
        }

        /// <summary>
        /// Both players may create a joint at the same spot before seeing each other's: the pieces would look
        /// connected but fall apart. Redirects the recently created joint to the one already there.
        /// Only one side (the host) may call this, so both don't redirect in opposite directions.
        /// </summary>
        public List<Change> JoinOverlaps(int author, List<Change> recent, HashSet<string> existedBefore)
        {
            var result = new List<Change>();
            var version = Version + 1;
            foreach (var change in recent)
            {
                if (existedBefore.Contains(change.Key) || !change.IsLive || _changes[change.Key] != change)
                {
                    continue;
                }
                var joint = BridgeItem.Parse(change.Data);
                if (!joint.IsAnchor || joint.IsStatic)
                {
                    continue;
                }
                foreach (var other in AllChanges())
                {
                    if (!other.IsLive || other.Author == change.Author)
                    {
                        continue;
                    }
                    var target = BridgeItem.Parse(other.Data);
                    if (target.IsAnchor && target.SamePlace(joint))
                    {
                        result.Add(new Change { Key = change.Key, Version = version, Author = author, Data = "=" + target.Id });
                        break;
                    }
                }
            }
            foreach (var change in result)
            {
                Put(change);
            }
            return result;
        }

        public HashSet<string> Keys() => new HashSet<string>(_changes.Keys);

        /// <summary>
        /// The bridge to show: redirected joints resolved, and no pieces that lost a joint or that double another
        /// piece (the game would not load those). Depends only on the stored changes, so both games agree.
        /// </summary>
        public BridgeScene Compose()
        {
            var scene = new BridgeScene();
            var connectors = new List<BridgeItem>();
            foreach (var change in _changes.Values)
            {
                if (!change.IsLive)
                {
                    continue;
                }
                var item = BridgeItem.Parse(change.Data);
                if (item.IsConnector)
                {
                    connectors.Add(item);
                }
                else
                {
                    scene.Add(item);
                }
            }
            connectors.Sort((a, b) => a.Id.CompareTo(b.Id));
            var spans = new HashSet<string>();
            foreach (var connector in connectors)
            {
                var item = connector.WithAnchors(Resolve(connector.AnchorA), Resolve(connector.AnchorB));
                if (item.AnchorA != item.AnchorB && HasAnchor(scene, item.AnchorA) && HasAnchor(scene, item.AnchorB) && spans.Add(item.Span))
                {
                    scene.Add(item);
                }
            }
            return scene;
        }

        private static bool HasAnchor(BridgeScene scene, int id) =>
            scene.Items.TryGetValue(BridgeItem.PieceKey(id), out var item) && item.IsAnchor;

        private int Resolve(int id)
        {
            for (var hops = 0; hops < 8 && _changes.TryGetValue(BridgeItem.PieceKey(id), out var change) && change.IsAlias; hops++)
            {
                id = int.Parse(change.Data.Substring(1), CultureInfo.InvariantCulture);
            }
            return id;
        }

        private void Put(Change change)
        {
            _changes[change.Key] = change;
            if (change.Version >= Version)
            {
                Version = change.Version;
                LastAuthor = change.Author;
            }
            if (change.Key[0] == 'p' && int.TryParse(change.Key.Substring(1), out var id) && id > MaxId)
            {
                MaxId = id;
            }
        }
    }

    /// <summary>Every known bridge, per level and slot. No Unity types here, so it is testable outside the game.</summary>
    public sealed class BridgeStore
    {
        private readonly Dictionary<string, BridgeState[]> _levels = new Dictionary<string, BridgeState[]>();

        public BridgeState Get(string levelKey, int slot) =>
            levelKey != null && _levels.TryGetValue(levelKey, out var slots) ? slots[slot] : null;

        /// <summary>Starts a bridge from scratch, replacing any copy of an older lineage.</summary>
        public BridgeState Create(string levelKey, int slot, long epoch)
        {
            if (!_levels.TryGetValue(levelKey, out var slots))
            {
                slots = new BridgeState[2];
                _levels[levelKey] = slots;
            }
            return slots[slot] = new BridgeState(epoch);
        }

        public void Clear() => _levels.Clear();
    }

    public static class PieceIds
    {
        /// <summary>
        /// The game numbers pieces "highest + 1", so two players building at once would use the same id for
        /// different pieces. The host takes odd ids and the guest even ones.
        /// </summary>
        public static int Next(int proposed, int highestUsed, int playerSlot)
        {
            var id = proposed > highestUsed ? proposed : highestUsed + 1;
            return id % 2 == (playerSlot == 0 ? 1 : 0) ? id : id + 1;
        }
    }
}
