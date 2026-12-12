using HarmonyLib;

namespace SailwindVirtualCrew
{
    // While a mod text box has keyboard focus (renaming a boat, sail, crewman, group or favourite), the keys typed
    // into it must not also move, jump, crouch or pick up. The game reads those through GameInput (keyed by
    // InputName), so every key query answers false while typing. Last priority, so it also overrides any other
    // postfix that ORs presses in (the harness's VirtualInput).
    [HarmonyPatch]
    internal static class GameInputSuppressionPatches
    {
        [HarmonyPatch(typeof(GameInput), nameof(GameInput.GetKeyDown), new[] { typeof(InputName) })]
        [HarmonyPatch(typeof(GameInput), nameof(GameInput.GetKey), new[] { typeof(InputName) })]
        [HarmonyPatch(typeof(GameInput), nameof(GameInput.GetKeyUp), new[] { typeof(InputName) })]
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void SuppressKey(ref bool __result)
        {
            if (__result && TextInputHotkeySuppressor.IsTyping)
                __result = false;
        }
    }

    // The inventory slot keys (1-5) are read straight from Input, not through GameInput.
    [HarmonyPatch(typeof(InventoryHotkeys), "Update")]
    internal static class InventoryHotkeysSuppressionPatch
    {
        private static bool Prefix() => !TextInputHotkeySuppressor.IsTyping;
    }
}
