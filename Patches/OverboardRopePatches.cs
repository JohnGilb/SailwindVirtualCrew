using HarmonyLib;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The man-overboard line (<see cref="ManOverboardRescue"/>): the Captain picks its loop up as any item (click)
    /// and lets go the same way (left click). Holding it means holding on, not carrying it: the game's own handling
    /// of a held mooring rope (dropped past 30 m, thrown back to its cleat on release) is skipped for this rope.
    /// </summary>
    [HarmonyPatch(typeof(PickupableBoatMooringRope))]
    internal static class OverboardRopePatches
    {
        [HarmonyPrefix]
        [HarmonyPatch("Update")]
        private static bool SkipUpdateForRescueLine(PickupableBoatMooringRope __instance) =>
            !ManOverboardRescue.IsRescueRope(__instance);

        [HarmonyPostfix]
        [HarmonyPatch(nameof(PickupableBoatMooringRope.OnPickup))]
        private static void GrabRescueLine(PickupableBoatMooringRope __instance)
        {
            if (ManOverboardRescue.IsRescueRope(__instance))
                ManOverboardRescue.OnGrabbed();
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(PickupableBoatMooringRope.OnDrop))]
        private static bool ReleaseRescueLine(PickupableBoatMooringRope __instance)
        {
            if (!ManOverboardRescue.IsRescueRope(__instance))
                return true;
            ManOverboardRescue.OnReleased();
            return false;
        }
    }
}
