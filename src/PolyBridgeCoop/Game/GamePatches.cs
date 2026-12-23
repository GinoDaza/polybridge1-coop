using HarmonyLib;
using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Diagnostics;
using UnityEngine;

namespace PolyBridgeCoop.Game
{
    /// <summary>
    /// Our IMGUI windows do not stop input from reaching the game: clicks would build under the panel
    /// and typing a name would trigger the game's shortcuts. While that would happen, skip the game's
    /// input-reading updates.
    /// </summary>
    public static class InputBlock
    {
        public static volatile bool MouseOverOverlay;
        public static volatile bool Typing;

        public static bool Allow() => !MouseOverOverlay && !Typing;
    }

    [HarmonyPatch(typeof(WorldBehaviourScript), "Update")]
    internal static class WorldUpdatePatch
    {
        private static bool Prefix() => InputBlock.Allow();
    }

    [HarmonyPatch(typeof(DesktopUIManager), "Update")]
    internal static class DesktopUiUpdatePatch
    {
        private static bool Prefix() => !InputBlock.Typing;
    }

    [HarmonyPatch(typeof(CameraController), "Update")]
    internal static class CameraUpdatePatch
    {
        private static bool Prefix() => !InputBlock.Typing;
    }

    /// <summary>
    /// Unity restores the window size of the last run, which can differ from the size in the game's own
    /// settings (e.g. after a run with -screen-width). The options menu then does nothing, because it only
    /// compares against its own settings. Apply those settings at startup so both agree.
    /// </summary>
    [HarmonyPatch(typeof(SettingsManager), "Start")]
    internal static class RestoreResolutionPatch
    {
        private static void Postfix(SettingsManager __instance)
        {
            foreach (var arg in System.Environment.GetCommandLineArgs())
            {
                if (arg.StartsWith("-screen-", System.StringComparison.OrdinalIgnoreCase))
                {
                    return; // the size was chosen on purpose for this run
                }
            }
            var width = __instance.resolutionWidth;
            var height = __instance.resolutionHeight;
            var fullscreen = __instance.fullscreen > 0;
            if (width < 640 || height < 400
                || (Screen.width == width && Screen.height == height && Screen.fullScreen == fullscreen))
            {
                return;
            }
            CoopLog.Info("Window is " + Screen.width + "x" + Screen.height + ", restoring the saved "
                + width + "x" + height + (fullscreen ? " fullscreen" : " windowed"));
            Screen.SetResolution(width, height, fullscreen);
        }
    }

    /// <summary>Every build, delete, move, undo and redo goes through here: a cheap "bridge changed" signal.</summary>
    [HarmonyPatch(typeof(UndoQueueBehaviourScript), "UpdateCounts")]
    internal static class UndoChangedPatch
    {
        private static void Postfix() => CoopController.Instance?.MarkDirty();
    }

    /// <summary>Gives each player their own ids for new pieces, so both can build on one bridge at once.</summary>
    [HarmonyPatch(typeof(WorldBehaviourScript), "GenerateUniqueObjectID")]
    internal static class PieceIdPatch
    {
        private static void Postfix(ref int __result)
        {
            var coop = CoopController.Instance;
            if (coop != null)
            {
                __result = coop.NextPieceId(__result);
            }
        }
    }

    /// <summary>
    /// The game autosaves the bridge on screen as the player's own solution. While the player is
    /// looking at the partner's bridge, that would replace their own save with the partner's work.
    /// </summary>
    [HarmonyPatch(typeof(WorldBehaviourScript), nameof(WorldBehaviourScript.SaveToAutoSaveSlot))]
    internal static class AutosavePatch
    {
        private static bool Prefix()
        {
            var coop = CoopController.Instance;
            if (coop != null && coop.IsViewingPartner)
            {
                CoopLog.Info("Autosave: saving our own bridge, not the partner's one on screen");
                coop.SaveOwnBridgeAsAutosave();
                return false;
            }
            return true;
        }
    }
}
