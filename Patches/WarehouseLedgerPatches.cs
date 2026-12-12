using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // A crate the crew sold this frame is still in the world until the frame ends: keep the warehouse from counting it.
    [HarmonyPatch(typeof(IslandMarketWarehouseArea), "OnTriggerEnter")]
    internal static class WarehouseIgnoreSoldGoodsPatch
    {
        private static bool Prefix(Collider other)
        {
            return !other || !WarehouseLedger.IsSold(other.GetComponent<Good>());
        }
    }

    // The game's own sell walks the list and would throw on a destroyed crate: drop those first.
    [HarmonyPatch(typeof(IslandMarketWarehouseArea), "ValidateList")]
    internal static class WarehousePruneOnValidatePatch
    {
        private static void Prefix(IslandMarket ___market)
        {
            WarehouseLedger.Prune(___market);
        }
    }

    // The trade book shows the count: make it match the crates that are really there.
    [HarmonyPatch(typeof(EconomyUI), "RefreshPage")]
    internal static class WarehousePruneOnRefreshPatch
    {
        private static void Prefix(IslandMarket ___currentIsland)
        {
            WarehouseLedger.Prune(___currentIsland);
        }
    }
}
