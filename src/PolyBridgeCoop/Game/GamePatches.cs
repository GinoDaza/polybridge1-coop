using HarmonyLib;
using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Diagnostics;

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

    /// <summary>Every build, delete, move, undo and redo goes through here: a cheap "bridge changed" signal.</summary>
    [HarmonyPatch(typeof(UndoQueueBehaviourScript), "UpdateCounts")]
    internal static class UndoChangedPatch
    {
        private static void Postfix() => CoopController.Instance?.MarkDirty();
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
