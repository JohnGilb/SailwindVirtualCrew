using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // The trade book's "your goods in storage area" is IslandMarket.currentPlayerGoods, which the game keeps equal,
    // per good, to the crates its warehouse trigger holds (IslandMarketWarehouseArea.goodsInArea). Unity sends no
    // OnTriggerExit for a destroyed crate, so a crate sold any way but the game's own Sell button stays in that list:
    // the book then offers goods that are gone, and selling one throws on the destroyed crate. Keep the two in step.
    internal static class WarehouseLedger
    {
        private static readonly AccessTools.FieldRef<IslandMarketWarehouseArea, List<Good>> GoodsInArea =
            AccessTools.FieldRefAccess<IslandMarketWarehouseArea, List<Good>>("goodsInArea");

        // Crates the crew sold: destroyed only at the end of the frame, so the warehouse must not count them before then.
        private static readonly HashSet<Good> soldGoods = new HashSet<Good>();

        // A crate the crew just sold at this market: drop it from the warehouse's list (if it is there) and recount.
        internal static void ForgetSold(IslandMarket market, ShipItem item)
        {
            var good = item ? item.GetComponent<Good>() : null;
            if (good)
            {
                soldGoods.RemoveWhere(g => !g);
                soldGoods.Add(good);
            }

            var goods = GetGoods(market);
            if (goods == null)
                return;

            goods.RemoveAll(g => !g || g == good);
            Recount(market, goods);
        }

        internal static bool IsSold(Good good)
        {
            return good && soldGoods.Contains(good);
        }

        // ---------------------------------------------------------------- crates the crew carry

        // A crewman's carry switches the crate's colliders off, and Unity sends no OnTriggerExit for a collider switched
        // off inside a trigger: carried out of the warehouse that way, the crate would stay in the trade book's count and
        // in CargoController's "Goods :: Port" list. These stand in for the trigger events the carry suppresses.

        private static readonly Action<IslandMarketWarehouseArea, Good> RemoveGoodFromArea =
            AccessTools.MethodDelegate<Action<IslandMarketWarehouseArea, Good>>(
                AccessTools.Method(typeof(IslandMarketWarehouseArea), "RemoveGood"));

        // Invoked rather than bound to a delegate so that every Harmony patch on it (CargoController's, ours) runs, as
        // it would for a real trigger enter. It is idempotent: a crate already counted is not counted twice.
        private static readonly MethodInfo AreaTriggerEnter =
            AccessTools.Method(typeof(IslandMarketWarehouseArea), "OnTriggerEnter");

        private static bool trackerResolved;
        private static IList[] trackerLists;

        /// <summary>
        /// The crate is being lifted with its colliders off: drop it from every warehouse that counts it, as the
        /// trigger exit it won't get would. Call before (or just after) the colliders go off.
        /// </summary>
        internal static void NoteCarriedAway(ShipItem item)
        {
            var good = item ? item.GetComponent<Good>() : null;
            if (!good)
                return;

            int removed = 0;
            if (RemoveGoodFromArea != null)
            {
                foreach (var area in UnityEngine.Object.FindObjectsOfType<IslandMarketWarehouseArea>())
                {
                    var goods = GoodsInArea(area);
                    if (goods == null || !goods.Contains(good))
                        continue;
                    try
                    {
                        RemoveGoodFromArea(area, good);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        CrewDebugLog.Warn("Warehouse", "Could not take '" + good.name + "' off the warehouse count: " + ex.Message);
                    }
                }
            }

            // CargoController keeps its own lists from the same trigger events, mission goods included.
            foreach (var list in GetTrackerLists())
            {
                if (list != null && list.Contains(good))
                {
                    list.Remove(good);
                    removed++;
                }
            }

            if (removed > 0)
                CrewDebugLog.Debug("Warehouse", "Carried '" + good.name + "' out of the warehouse area.");
        }

        /// <summary>
        /// The crate has been set down with its colliders back on: if it is inside a warehouse area, enter it there as
        /// the trigger would. Call after the colliders are back on.
        /// </summary>
        internal static void NoteSetDown(ShipItem item)
        {
            var good = item ? item.GetComponent<Good>() : null;
            var goodCollider = good ? good.GetComponent<Collider>() : null;
            if (!goodCollider || AreaTriggerEnter == null)
                return;

            Bounds bounds = goodCollider.enabled ? goodCollider.bounds : new Bounds(item.transform.position, Vector3.zero);
            foreach (var area in UnityEngine.Object.FindObjectsOfType<IslandMarketWarehouseArea>())
            {
                if (!IsInside(area, bounds))
                    continue;
                try
                {
                    AreaTriggerEnter.Invoke(area, new object[] { goodCollider });
                    CrewDebugLog.Debug("Warehouse", "Set '" + good.name + "' down in the warehouse area of '" + area.name + "'.");
                }
                catch (Exception ex)
                {
                    CrewDebugLog.Warn("Warehouse", "Could not enter '" + good.name + "' in the warehouse area: "
                        + (ex.InnerException?.Message ?? ex.Message));
                }
            }
        }

        // Whether a crate with these bounds overlaps one of the area's live triggers (near enough: its centre within
        // its smallest half-extent of the trigger).
        private static bool IsInside(IslandMarketWarehouseArea area, Bounds bounds)
        {
            float slack = Mathf.Min(bounds.extents.x, Mathf.Min(bounds.extents.y, bounds.extents.z));
            foreach (var trigger in area.GetComponents<Collider>())
            {
                if (!trigger || !trigger.enabled || !trigger.isTrigger)
                    continue;
                if (!trigger.bounds.Intersects(bounds) && !trigger.bounds.Contains(bounds.center))
                    continue;
                if ((trigger.ClosestPoint(bounds.center) - bounds.center).sqrMagnitude <= slack * slack + 1e-6f)
                    return true;
            }

            return false;
        }

        private static IList[] GetTrackerLists()
        {
            if (!trackerResolved)
            {
                trackerResolved = true;
                trackerLists = new IList[0];
                try
                {
                    var tracker = AccessTools.TypeByName("CargoController.IslandMarketWarehouseAreaTracker");
                    if (tracker != null)
                    {
                        var lists = new List<IList>();
                        foreach (var name in new[] { "allGoodsInArea", "missionGoodsInArea", "nonMissionGoodsInArea" })
                            if (AccessTools.Field(tracker, name)?.GetValue(null) is IList list)
                                lists.Add(list);
                        trackerLists = lists.ToArray();
                    }
                }
                catch (Exception ex)
                {
                    CrewDebugLog.Warn("Warehouse", "CargoController's warehouse lists not found: " + ex.Message);
                }
            }

            return trackerLists;
        }

        // Drops crates that no longer exist from the market's warehouse and recounts when any went.
        internal static void Prune(IslandMarket market)
        {
            var goods = GetGoods(market);
            if (goods == null || goods.RemoveAll(g => !g) == 0)
                return;

            Recount(market, goods);
        }

        private static List<Good> GetGoods(IslandMarket market)
        {
            var area = market ? market.GetComponent<IslandMarketWarehouseArea>() : null;
            return area ? GoodsInArea(area) : null;
        }

        private static void Recount(IslandMarket market, List<Good> goods)
        {
            var counts = market.currentPlayerGoods;
            if (counts == null)
                return;

            for (int i = 0; i < counts.Length; i++)
                counts[i] = 0;

            foreach (var good in goods)
            {
                var saveable = good.GetComponent<SaveablePrefab>();
                if (!saveable)
                    continue;

                int goodIndex = PrefabsDirectory.ItemToGoodIndex(saveable.prefabIndex);
                if (goodIndex >= 0 && goodIndex < counts.Length)
                    counts[goodIndex]++;
            }
        }
    }
}
