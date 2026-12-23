using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PolyBridgeCoop.Coop
{
    /// <summary>One entry of a bridge: a joint, a connecting piece or a hydraulics setting.</summary>
    public sealed class BridgeItem
    {
        private const float PositionTolerance = 0.001f;

        public string Key;
        /// <summary>The game's own JSON for this entry.</summary>
        public string Json;
        public int Id;
        public int Type;
        public int AnchorA;
        public int AnchorB;
        public float X;
        public float Y;
        public bool IsStatic;
        public bool IsHydraulics;

        public bool IsAnchor => !IsHydraulics && Type == 0;
        public bool IsConnector => !IsHydraulics && Type != 0;

        /// <summary>The game allows one road and one other piece between the same two joints.</summary>
        public string Span => Math.Min(AnchorA, AnchorB) + "-" + Math.Max(AnchorA, AnchorB) + (Type == 1 ? "r" : "p");

        public static string PieceKey(int id) => "p" + id;

        public static BridgeItem Parse(string json)
        {
            var group = Field(json, "eventGroup");
            if (group != null)
            {
                return new BridgeItem { Key = "h" + group + ":" + Field(json, "segmentId"), Json = json, IsHydraulics = true };
            }
            var id = Int(json, "id");
            return new BridgeItem
            {
                Key = PieceKey(id), Json = json, Id = id, Type = Int(json, "type"),
                AnchorA = Int(json, "anchorAID"), AnchorB = Int(json, "anchorBID"),
                X = Float(json, "x"), Y = Float(json, "y"), IsStatic = Field(json, "isKinematic") == "true"
            };
        }

        public bool SamePlace(BridgeItem other) =>
            Math.Abs(X - other.X) < PositionTolerance && Math.Abs(Y - other.Y) < PositionTolerance;

        /// <summary>
        /// Whether both describe the same entry. A connector's own x/y is derived from its joints and the game
        /// recomputes it after loading, so it never counts. With <paramref name="structureOnly"/>, neither do the
        /// piston rate and split side, which the game also rounds or refills while loading.
        /// </summary>
        public bool Matches(BridgeItem other, bool structureOnly)
        {
            if (Json == other.Json)
            {
                return true;
            }
            if (IsHydraulics || other.IsHydraulics || Type != other.Type)
            {
                return false;
            }
            if (IsAnchor)
            {
                return SamePlace(other) && SameField(other, "splitForDrawBridge");
            }
            return AnchorA == other.AnchorA && AnchorB == other.AnchorB
                && (structureOnly || (SameField(other, "rate") && SameField(other, "splitAID") && SameField(other, "splitBID")));
        }

        public BridgeItem WithAnchors(int a, int b) =>
            a == AnchorA && b == AnchorB ? this : Parse(Json
                .Replace("\"anchorAID\":" + AnchorA + ",", "\"anchorAID\":" + a + ",")
                .Replace("\"anchorBID\":" + AnchorB + ",", "\"anchorBID\":" + b + ","));

        private bool SameField(BridgeItem other, string name) => Field(Json, name) == Field(other.Json, name);

        private static int Int(string json, string name) =>
            int.TryParse(Field(json, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

        private static float Float(string json, string name) =>
            float.TryParse(Field(json, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0f;

        private static string Field(string json, string name)
        {
            var label = "\"" + name + "\":";
            var start = json.IndexOf(label, StringComparison.Ordinal);
            if (start < 0)
            {
                return null;
            }
            start += label.Length;
            var end = json.IndexOfAny(new[] { ',', '}' }, start);
            return end < 0 ? null : json.Substring(start, end - start).Trim();
        }
    }

    /// <summary>
    /// A bridge as a set of independent entries, read from and written to the game's save JSON.
    /// No Unity types here, so it is testable outside the game.
    /// </summary>
    public sealed class BridgeScene
    {
        public readonly Dictionary<string, BridgeItem> Items = new Dictionary<string, BridgeItem>();

        /// <summary>Number of joints and pieces, without the level's fixed joints.</summary>
        public int PieceCount
        {
            get
            {
                var count = 0;
                foreach (var item in Items.Values)
                {
                    if (!item.IsHydraulics && !item.IsStatic)
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public void Add(BridgeItem item) => Items[item.Key] = item;

        public static BridgeScene Parse(string json)
        {
            var scene = new BridgeScene();
            var at = string.IsNullOrEmpty(json) ? -1 : json.IndexOf("\"Objects\":[", StringComparison.Ordinal);
            if (at < 0)
            {
                return scene;
            }
            // Every entry is a flat object; the hydraulics pairs sit one level deeper, so start at the innermost brace.
            while (true)
            {
                var close = json.IndexOf('}', at);
                if (close < 0)
                {
                    return scene;
                }
                var open = json.LastIndexOf('{', close, close - at + 1);
                if (open >= 0)
                {
                    var entry = json.Substring(open, close - open + 1);
                    if (entry.Contains("\"anchorAID\"") || entry.Contains("\"segmentId\""))
                    {
                        scene.Add(BridgeItem.Parse(entry));
                    }
                }
                at = close + 1;
            }
        }

        public string ToJson()
        {
            var anchors = new List<BridgeItem>();
            var connectors = new List<BridgeItem>();
            var hydraulics = new List<BridgeItem>();
            foreach (var item in Items.Values)
            {
                (item.IsHydraulics ? hydraulics : item.IsAnchor ? anchors : connectors).Add(item);
            }
            anchors.Sort((a, b) => a.Id.CompareTo(b.Id));
            connectors.Sort((a, b) => a.Id.CompareTo(b.Id));
            hydraulics.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            anchors.AddRange(connectors); // the game connects pieces as it reads them: joints must come first

            var json = new StringBuilder("{\"DisplayName\":\"\",\"Objects\":[");
            Append(json, anchors);
            json.Append(']');
            if (hydraulics.Count > 0)
            {
                // The game writes this part as an unescaped string inside an array, and reads it back the same way.
                json.Append(",\"hc\":[\"{\"pairs\":[");
                Append(json, hydraulics);
                json.Append("]}\"]");
            }
            return json.Append('}').ToString();
        }

        /// <summary>Keys of the entries added, removed or changed going from this scene to <paramref name="to"/>.</summary>
        public List<string> Diff(BridgeScene to, bool structureOnly)
        {
            var keys = new List<string>();
            foreach (var item in to.Items.Values)
            {
                if (!Items.TryGetValue(item.Key, out var before) || !before.Matches(item, structureOnly))
                {
                    keys.Add(item.Key);
                }
            }
            foreach (var item in Items.Values)
            {
                if (!item.IsStatic && !to.Items.ContainsKey(item.Key))
                {
                    keys.Add(item.Key);
                }
            }
            return keys;
        }

        private static void Append(StringBuilder json, List<BridgeItem> items)
        {
            for (var i = 0; i < items.Count; i++)
            {
                json.Append(i > 0 ? "," : string.Empty).Append(items[i].Json);
            }
        }
    }
}
