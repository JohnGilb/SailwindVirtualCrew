using HarmonyLib;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A shipyard visit replaces sails (and can add or remove them), so the sail map is stale on the way out.
    /// These are the only two places the game sets <see cref="GameState.currentShipyard"/>.
    /// </summary>
    [HarmonyPatch(typeof(Shipyard), "AdmitShip")]
    class ShipyardAdmitPatches
    {
        [HarmonyPostfix]
        static void Postfix() => Plugin.Instance?.OnShipyardEntered();
    }

    [HarmonyPatch(typeof(Shipyard), nameof(Shipyard.DischargeShip))]
    class ShipyardDischargePatches
    {
        [HarmonyPostfix]
        static void Postfix()
        {
            // DischargeShip does nothing while the ship is still being moved in.
            if (GameState.currentShipyard == null)
                Plugin.Instance?.OnShipyardLeft();
        }
    }
}
