using HarmonyLib;

namespace PolyBridgeCoop.Game
{
    /// <summary>
    /// Our IMGUI panel does not stop clicks from reaching the game, so the world would build under it.
    /// While the mouse is over the panel, the world's input/update step is skipped.
    /// </summary>
    [HarmonyPatch(typeof(WorldBehaviourScript), "Update")]
    internal static class InputBlockPatch
    {
        public static volatile bool MouseOverOverlay;

        private static bool Prefix() => !MouseOverOverlay;
    }
}
