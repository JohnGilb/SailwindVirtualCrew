using HarmonyLib;

namespace SailwindVirtualCrew.Patches
{
    /// <summary>A ship's home is the port she is bought at (docs/Flotilla.md, Home). Loading a game doesn't come this way.</summary>
    [HarmonyPatch(typeof(PurchasableBoat), nameof(PurchasableBoat.PurchaseBoat))]
    internal static class HomeAtPurchase
    {
        private static void Postfix(PurchasableBoat __instance)
        {
            if (!__instance.isHouse)
                FlotillaHomes.Bought(__instance.transform);
        }
    }
}
