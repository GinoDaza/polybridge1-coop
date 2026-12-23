using BepInEx;
using HarmonyLib;
using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Diagnostics;
using PolyBridgeCoop.UI;
using UnityEngine;

namespace PolyBridgeCoop
{
    [BepInPlugin(Guid, "Poly Bridge Coop", Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "polybridge.coop";
        public const string Version = "0.5.1";

        private void Awake()
        {
            // Our own object, kept across scene loads, so the game's level switches don't tear us down.
            var host = new GameObject("PolyBridgeCoop");
            Object.DontDestroyOnLoad(host);
            var settings = new Settings(Config);
            if (AutoTest.Args().TryGetValue("coop-name", out var name) && name.Length > 0)
            {
                settings.NameOverride = name;
            }
            CoopLog.Init(Logger, Paths.BepInExRootPath, settings.PlayerName, () => settings.Verbose);
            var controller = host.AddComponent<CoopController>();
            controller.Init(settings);
            host.AddComponent<CoopOverlay>().Init(controller);
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            AutoTest.TryStart(host, controller);
            CoopLog.Info("Poly Bridge Coop " + Version + " (protocol " + Net.Protocol.Version + ") loaded as \"" + settings.PlayerName
                + "\". Panel " + settings.TogglePanel.Value + ", debug " + settings.DebugPanel.Value + ", dump " + settings.Dump.Value
                + ". Log file: " + CoopLog.FilePath);
        }
    }
}
