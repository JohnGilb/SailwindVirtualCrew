using HarmonyLib;

namespace SailwindVirtualCrew
{
    /// <summary>The anchor bit: off a Terra Incognita oasis, the quartermaster fills the water barrels.</summary>
    [HarmonyPatch(typeof(Anchor), "SetAnchor")]
    class AnchorSetPatches
    {
        [HarmonyPostfix]
        static void Postfix(Anchor __instance)
        {
            // A kedge isn't lying at anchor.
            if (!KedgeOperation.IsKedge(__instance))
                VirtualCrewManager.Instance?.TryQuartermasterRefillWaterAtOasis(__instance);
        }
    }

    /// <summary>
    /// While a deckhand swims the anchor out, the game's own physics for it wait: every step they would let it fall, as
    /// nobody the game knows of is holding it.
    /// </summary>
    [HarmonyPatch(typeof(Anchor), nameof(Anchor.ExtraFixedUpdate))]
    class AnchorCarriedPatches
    {
        [HarmonyPrefix]
        static bool Prefix(Anchor __instance) => !KedgeOperation.IsCarried(__instance);
    }
}
