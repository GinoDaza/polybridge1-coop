using System.Collections.Generic;

namespace PolyBridgeCoop.Coop
{
    public sealed class BridgeCopy
    {
        public string Save;
        public int Version;
        public int Author;

        /// <summary>Total order shared by both players: higher version wins, ties go to the higher author slot.</summary>
        public bool IsNewerThan(BridgeCopy other) =>
            other == null || Version > other.Version || (Version == other.Version && Author > other.Author);
    }

    /// <summary>
    /// Latest known copy of every bridge, per level and slot. Both players apply the same ordering,
    /// so simultaneous edits to one bridge converge on the same winner instead of swapping.
    /// No Unity types here, so it is testable outside the game.
    /// </summary>
    public sealed class BridgeStore
    {
        private readonly Dictionary<string, BridgeCopy[]> _levels = new Dictionary<string, BridgeCopy[]>();

        public BridgeCopy Get(string levelKey, int slot) =>
            levelKey != null && _levels.TryGetValue(levelKey, out var slots) ? slots[slot] : null;

        /// <summary>Records a local edit and returns the copy to send.</summary>
        public BridgeCopy CommitLocal(string levelKey, int slot, int author, string save)
        {
            var current = Get(levelKey, slot);
            var copy = new BridgeCopy { Save = save, Version = (current?.Version ?? 0) + 1, Author = author };
            Put(levelKey, slot, copy);
            return copy;
        }

        /// <summary>
        /// Records the scene's content after loading a copy, without counting it as an edit.
        /// The game may re-serialize a loaded bridge slightly differently; that must not trigger a resend.
        /// </summary>
        public void Rebase(string levelKey, int slot, string save)
        {
            var current = Get(levelKey, slot);
            if (current != null)
            {
                current.Save = save;
            }
            else
            {
                Put(levelKey, slot, new BridgeCopy { Save = save });
            }
        }

        /// <summary>Stores a copy from the partner if it wins over ours. Returns true when it was taken.</summary>
        public bool AcceptRemote(string levelKey, int slot, BridgeCopy copy)
        {
            if (levelKey == null || !copy.IsNewerThan(Get(levelKey, slot)))
            {
                return false;
            }
            Put(levelKey, slot, copy);
            return true;
        }

        private void Put(string levelKey, int slot, BridgeCopy copy)
        {
            if (levelKey == null)
            {
                return;
            }
            if (!_levels.TryGetValue(levelKey, out var slots))
            {
                slots = new BridgeCopy[2];
                _levels[levelKey] = slots;
            }
            slots[slot] = copy;
        }
    }
}
