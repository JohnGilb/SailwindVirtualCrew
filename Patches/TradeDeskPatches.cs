using HarmonyLib;

namespace SailwindVirtualCrew
{
    /// <summary>A trade moves the port's prices: the Supercargo copies them again (<see cref="TradeDesk"/>).</summary>
    [HarmonyPatch(typeof(IslandMarket))]
    internal static class TradeDeskPatches
    {
        [HarmonyPostfix]
        [HarmonyPatch("PurchaseGood")]
        private static void Purchased(IslandMarket __instance) => Moved(__instance);

        [HarmonyPostfix]
        [HarmonyPatch("SellGood")]
        private static void Sold(IslandMarket __instance) => Moved(__instance);

        // The game's mission offices buy too, at every port; only where the Captain is matters.
        private static void Moved(IslandMarket market)
        {
            if (GameState.playing && GameState.lastVisitedPort && GameState.lastVisitedPort == market.GetPort())
                TradeDesk.Traded();
        }
    }
}
