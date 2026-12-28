using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // The reserve-bed key asks who the looked-at bed is kept for.
    [HarmonyPatch(typeof(GoPointer), "LateUpdate")]
    internal static class BedReservationInputPatch
    {
        private static readonly AccessTools.FieldRef<GoPointer, GoPointerButton> PointedAtButton =
            AccessTools.FieldRefAccess<GoPointer, GoPointerButton>("pointedAtButton");

        private static void Postfix(GoPointer __instance)
        {
            var key = Plugin.ReserveBedKey;
            if (__instance == null || key == null || key.Value.MainKey == KeyCode.None || !key.Value.IsDown()
                || TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys || GameState.inBed)
                return;

            var bed = BedReservations.FindBed(PointedAtButton(__instance));
            if (bed)
                BedReservationDialog.OpenFor(bed);
        }
    }

    // The Captain lies down in a bed a crewman sleeps in (or is walking to): the crewman gets up at once and finds
    // another bed. The manager's tick does the same, for any way into a bed this misses.
    [HarmonyPatch(typeof(Sleep), nameof(Sleep.EnterBed))]
    internal static class PlayerTakesCrewBedPatch
    {
        private static void Postfix()
        {
            try
            {
                VirtualCrewManager.Instance?.DisplaceCrewFromPlayerBed();
            }
            catch (System.Exception e)
            {
                CrewDebugLog.Warn("Beds", "Waking the crewman in the Captain's bed failed: " + e.Message);
            }
        }
    }

    // Looking at a bed aboard shows whose it is and the key that changes that.
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    internal static class BedReservationLookTextPatch
    {
        private static readonly AccessTools.FieldRef<LookUI, TextMesh> ControlsText =
            AccessTools.FieldRefAccess<LookUI, TextMesh>("controlsText");

        private static void Postfix(LookUI __instance, GoPointerButton button)
        {
            var key = Plugin.ReserveBedKey;
            if (key == null || key.Value.MainKey == KeyCode.None || !Settings.controlsTextEnabled)
                return;

            var bed = BedReservations.FindBed(button);
            if (!BedReservations.CanToggle(bed))
                return;

            var controlsText = ControlsText(__instance);
            if (controlsText == null)
                return;

            string owner = BedReservationDialog.OwnerName(bed);
            LookControlLines.Append(__instance, controlsText, key.Value.MainKey.ToString(),
                owner == null ? "reserve for..." : "reserve for... (now " + owner + ")", onGameItem: true);
        }
    }
}
