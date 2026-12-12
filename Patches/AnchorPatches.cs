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
            VirtualCrewManager.Instance?.TryQuartermasterRefillWaterAtOasis(__instance);
        }
    }
}
