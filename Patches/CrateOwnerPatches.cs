using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // The crate owner key gives the looked-at opened crate to the next owner.
    [HarmonyPatch(typeof(GoPointer), "LateUpdate")]
    internal static class CrateOwnerInputPatch
    {
        private static void Postfix(GoPointer __instance)
        {
            var key = Plugin.CrateOwnerKey;
            if (__instance == null || key == null || key.Value.MainKey == KeyCode.None || !key.Value.IsDown()
                || __instance.GetHeldItem() != null || TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys)
                return;

            var item = __instance.GetPointedAtItem();
            if (item && CrateOwners.Offered)
                CrateOwners.TryAssignNext(item);
        }
    }

    // Looking at an opened crate aboard shows whose it is and whose the key would make it.
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    internal static class CrateOwnerLookTextPatch
    {
        private static readonly AccessTools.FieldRef<LookUI, TextMesh> ControlsText =
            AccessTools.FieldRefAccess<LookUI, TextMesh>("controlsText");

        private static void Postfix(LookUI __instance, GoPointerButton button)
        {
            var key = Plugin.CrateOwnerKey;
            if (key == null || key.Value.MainKey == KeyCode.None || !Settings.controlsTextEnabled || !button)
                return;

            var item = button.GetComponent<ShipItem>();
            if (!item || !CrateOwners.Offered || !CrateOwners.CanAssign(item))
                return;

            var controlsText = ControlsText(__instance);
            if (controlsText != null)
                LookControlLines.Append(__instance, controlsText, key.Value.MainKey.ToString(), CrateOwners.Prompt(item), onGameItem: true);
        }
    }

    // The game unregisters an item only as it destroys it (sold, or used up): its owner entry goes with it.
    [HarmonyPatch(typeof(SaveablePrefab), nameof(SaveablePrefab.Unregister))]
    internal static class CrateOwnerForgetPatch
    {
        private static void Postfix(SaveablePrefab __instance)
        {
            if (__instance)
                CrateOwners.Forget(__instance.instanceId);
        }
    }
}
