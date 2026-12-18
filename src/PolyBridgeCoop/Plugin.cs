using BepInEx;
using HarmonyLib;
using PolyBridgeCoop.Coop;
using PolyBridgeCoop.UI;
using UnityEngine;

namespace PolyBridgeCoop
{
    [BepInPlugin(Guid, "Poly Bridge Coop", Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "polybridge.coop";
        public const string Version = "0.1.0";

        private void Awake()
        {
            // Our own object, kept across scene loads, so the game's level switches don't tear us down.
            var host = new GameObject("PolyBridgeCoop");
            Object.DontDestroyOnLoad(host);
            var settings = new Settings(Config);
            var controller = host.AddComponent<CoopController>();
            controller.Init(Logger, settings);
            host.AddComponent<CoopOverlay>().Init(controller);
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            Logger.LogInfo("Poly Bridge Coop " + Version + " loaded. Press " + settings.TogglePanel.Value + " for the panel.");
        }
    }
}
