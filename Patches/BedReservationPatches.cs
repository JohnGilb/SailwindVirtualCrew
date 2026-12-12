using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // The reserve-bed key toggles the looked-at bed between the player's own and the crew's.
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
                BedReservations.TryToggle(bed);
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

    // Looking at a bed aboard shows whether it is reserved and the key that toggles it.
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    internal static class BedReservationLookTextPatch
    {
        private const string ReservePrompt = "reserve for yourself";
        private const string ReleasePrompt = "open to crew (reserved)";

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

            // ShowLookText runs every frame; drop the line added last frame before adding this one.
            controlsText.text = LookControlLines.RemoveLines(controlsText.text, line =>
                line.EndsWith(ReservePrompt, System.StringComparison.Ordinal)
                || line.EndsWith(ReleasePrompt, System.StringComparison.Ordinal));
            LookControlLines.Append(__instance, controlsText, key.Value.MainKey.ToString(),
                BedReservations.IsReserved(bed) ? ReleasePrompt : ReservePrompt);
        }
    }
}
