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
            _port = config.Bind("Network", "Port", 7777, "TCP port. Both players must use the same one.");
            _lastAddress = config.Bind("Network", "LastAddress", "26.0.0.1", "Last host address used (e.g. the host's Radmin VPN IP).");
            TogglePanel = config.Bind("Keys", "TogglePanel", KeyCode.F1, "Show or hide the coop panel.");
            SwapBridge = config.Bind("Keys", "SwapBridge", KeyCode.F2, "Switch between your bridge and your partner's.");
            Ping = config.Bind("Keys", "Ping", KeyCode.F3, "Mark the spot under the mouse for your partner.");
        }

        public ConfigEntry<KeyCode> TogglePanel { get; }
        public ConfigEntry<KeyCode> SwapBridge { get; }
        public ConfigEntry<KeyCode> Ping { get; }

        public string PlayerName
        {
            get => _name.Value;
            set => _name.Value = value;
        }

        public int Port => _port.Value;

        public string LastAddress
        {
            get => _lastAddress.Value;
            set => _lastAddress.Value = value;
        }
    }
}
