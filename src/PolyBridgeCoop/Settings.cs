using BepInEx.Configuration;
using UnityEngine;

namespace PolyBridgeCoop
{
    /// <summary>Stored in BepInEx/config/polybridge.coop.cfg.</summary>
    public sealed class Settings
    {
        private readonly ConfigEntry<string> _name;
        private readonly ConfigEntry<int> _port;
        private readonly ConfigEntry<string> _lastAddress;

        public Settings(ConfigFile config)
        {
            _name = config.Bind("General", "PlayerName", System.Environment.UserName, "Name shown to your partner.");
            _color = config.Bind("General", "Color", AutoColor, "Color of your cursor and pings, as #RRGGBB. \"auto\": blue for the host, orange for the guest.");
            _port = config.Bind("Network", "Port", 7777, "TCP port. Both players must use the same one.");
            _lastAddress = config.Bind("Network", "LastAddress", "26.0.0.1", "Last host address used (e.g. the host's Radmin VPN IP).");
            TogglePanel = config.Bind("Keys", "TogglePanel", KeyCode.F1, "Show or hide the coop panel.");
            SwapBridge = config.Bind("Keys", "SwapBridge", KeyCode.F2, "Switch between your bridge and your partner's.");
            Ping = config.Bind("Keys", "Ping", KeyCode.F3, "Mark the spot under the mouse for your partner.");
            DebugPanel = config.Bind("Keys", "DebugPanel", KeyCode.F4, "Show or hide the sync debug panel.");
            Dump = config.Bind("Keys", "Dump", KeyCode.F5, "Write both bridges and the sync state to BepInEx/coop-dumps.");
            _verbose = config.Bind("Debug", "Verbose", true, "Log every bridge sent, received, rejected and applied.");
        }

        public ConfigEntry<KeyCode> TogglePanel { get; }
        public ConfigEntry<KeyCode> SwapBridge { get; }
        public ConfigEntry<KeyCode> Ping { get; }
        public ConfigEntry<KeyCode> DebugPanel { get; }
        public ConfigEntry<KeyCode> Dump { get; }

        private readonly ConfigEntry<bool> _verbose;
        private readonly ConfigEntry<string> _color;

        private const string AutoColor = "auto";

        /// <summary>The chosen color, or null to use the default of the player's role.</summary>
        public Color? PlayerColor
        {
            get => ColorUtility.TryParseHtmlString(_color.Value, out var color) ? color : (Color?)null;
            set => _color.Value = value.HasValue ? "#" + ColorUtility.ToHtmlStringRGB(value.Value) : AutoColor;
        }

        public bool Verbose
        {
            get => _verbose.Value;
            set => _verbose.Value = value;
        }

        /// <summary>Set from --coop-name: lets two instances on one PC use different names without touching the config.</summary>
        public string NameOverride { get; set; }

        public string PlayerName
        {
            get => NameOverride ?? _name.Value;
            set
            {
                if (NameOverride == null)
                {
                    _name.Value = value;
                }
                else
                {
                    NameOverride = value;
                }
            }
        }

        public int Port => _port.Value;

        public string LastAddress
        {
            get => _lastAddress.Value;
            set => _lastAddress.Value = value;
        }
    }
}
