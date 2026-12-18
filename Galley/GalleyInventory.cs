using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The galley's things aboard the active vessel (docs/Galley.md): kettles, stoves, firewood, water, tea and coffee,
    /// mugs. Contract goods, held items and our own temporary props never count.
    /// </summary>
    internal static class GalleyInventory
    {
        /// <summary>Bottles this big or bigger are barrels the steward draws water from; mugs are 3 or less.</summary>
        private const float WaterSourceMinCapacity = 5f;
        private const float MugMaxCapacity = 3f;

        internal static bool TryGetVessel(out Transform topBoat, out Transform worldBoat)
        {
            return CrewBoatContextResolver.TryResolveBoatTransforms(out topBoat, out worldBoat) && worldBoat;
        }

        /// <summary>The item is aboard the active vessel (as the steward's own scans decide it).</summary>
        internal static bool IsAboard(ShipItem item)
        {
            if (!item || !TryGetVessel(out var topBoat, out var worldBoat))
                return false;
            if (item.currentActualBoat != null && item.currentActualBoat == worldBoat)
                return true;
            if (item.transform.IsChildOf(worldBoat) || (topBoat && item.transform.IsChildOf(topBoat)))
                return true;

            var vessel = topBoat ? topBoat.GetComponent<SaveableObject>() : null;
            var saveable = item.GetComponent<SaveablePrefab>();
            return saveable != null && vessel != null && saveable.GetParentObject() == vessel.sceneIndex;
        }

        /// <summary>Ours to use: bought, not in anyone's hands, not contract goods, not a prop of ours.</summary>
        internal static bool IsFree(ShipItem item)
        {
            if (!item || !item.sold || item.held != null || CrewTemporaryItems.IsTemporary(item))
                return false;
            var good = item.GetComponent<Good>();
            return good == null || good.GetMissionIndex() == -1;
        }

        internal static bool IsInCrate(ShipItem item)
        {
            var saveable = item ? item.GetComponent<SaveablePrefab>() : null;
            return saveable != null && saveable.currentCrateId > 0;
        }

        /// <summary>The opened crate aboard holding <paramref name="item"/>.</summary>
        internal static bool TryGetOpenCrate(ShipItem item, out CrateInventory crate)
        {
            crate = null;
            var saveable = item ? item.GetComponent<SaveablePrefab>() : null;
            if (saveable == null || saveable.currentCrateId <= 0)
                return false;

            if (!OpenCratesById().TryGetValue(saveable.currentCrateId, out var candidates))
                return false;
            foreach (var candidate in candidates)
            {
                if (candidate != null && candidate.containedItems.Contains(item))
                {
                    crate = candidate;
                    return true;
                }
            }
            return false;
        }

        // The opened crates aboard by save instance id, gathered once a frame: a galley survey asks about every
        // crated food and log, and a scene scan for each one cost ~1 ms apiece (a 200 ms hitch with ~100 crated).
        private static readonly Dictionary<int, List<CrateInventory>> _openCrates = new Dictionary<int, List<CrateInventory>>();
        private static int _openCratesFrame = -1;

        private static Dictionary<int, List<CrateInventory>> OpenCratesById()
        {
            if (_openCratesFrame == Time.frameCount)
                return _openCrates;
            _openCratesFrame = Time.frameCount;
            _openCrates.Clear();
            foreach (var candidate in Object.FindObjectsOfType<CrateInventory>())
            {
                if (candidate == null)
                    continue;
                var crateSaveable = candidate.GetComponent<SaveablePrefab>();
                var shipCrate = candidate.GetComponent<ShipItemCrate>();
                if (crateSaveable == null || shipCrate == null || shipCrate.amount > 0f || !IsAboard(shipCrate))
                    continue;
                if (!_openCrates.TryGetValue(crateSaveable.instanceId, out var list))
                    _openCrates[crateSaveable.instanceId] = list = new List<CrateInventory>(1);
                list.Add(candidate);
            }
            return _openCrates;
        }

        /// <summary>Where an item is to be walked to: itself, the crate it lies in, or the deck it hangs over.</summary>
        internal static Vector3 Where(ShipItem item)
        {
            if (IsInCrate(item) && TryGetOpenCrate(item, out var crate))
                return crate.transform.position;
            if (StoredGoods.IsHanging(item))
                return StoredGoods.DeckBelow(item);
            return item ? item.transform.position : Vector3.zero;
        }

        // ---------------------------------------------------------------- what's aboard

        internal static List<ShipItemKettle> Kettles() =>
            Object.FindObjectsOfType<ShipItemKettle>().Where(k => IsFree(k) && !IsInCrate(k) && IsAboard(k)).ToList();

        /// <summary>Stoves aboard; smokers only when <paramref name="smokers"/>.</summary>
        internal static List<ShipItemStove> Stoves(bool smokers) =>
            Object.FindObjectsOfType<ShipItemStove>()
                .Where(s => IsFree(s) && !IsInCrate(s) && IsAboard(s) && GalleyStove.IsSmoker(s) == smokers)
                .ToList();

        /// <summary>Firewood not yet in a stove, log by log: loose, or in an opened crate. A bundle is listed once for each log in it.</summary>
        internal static List<ShipItemStoveFuel> Firewood() =>
            StoredGoods.EachPiece(Object.FindObjectsOfType<ShipItemStoveFuel>()
                .Where(f => IsFree(f) && f.health > 0f && !IsInserted(f) && CrewStores.MayUse(f, StoreUse.Burn)
                            && (IsInCrate(f) ? TryGetOpenCrate(f, out _) : IsAboard(f))))
                .ToList();

        internal static bool IsInserted(ShipItemStoveFuel fuel)
        {
            var stoveFuel = fuel ? fuel.GetComponent<StoveFuel>() : null;
            return stoveFuel == null || stoveFuel.inserted;
        }

        /// <summary>Barrels and big bottles of fresh water, with at least a unit in them.</summary>
        internal static List<ShipItemBottle> WaterSources() =>
            Object.FindObjectsOfType<ShipItemBottle>()
                .Where(b => IsFree(b) && !IsInCrate(b) && b.GetCapacity() >= WaterSourceMinCapacity && b.health >= 1f
                            && Mathf.RoundToInt(b.amount) == GalleyRules.Water && IsAboard(b) && CrewStores.MayUse(b, StoreUse.Cook))
                .ToList();

        /// <summary>Boxes and barrels of one kind of tea or coffee, with at least a unit in them.</summary>
        internal static List<ShipItemTea> BrewSources(int liquid) =>
            Object.FindObjectsOfType<ShipItemTea>()
                .Where(t => IsFree(t) && !IsInCrate(t) && (int)t.teaType == liquid && t.amount >= 1f && IsAboard(t) && CrewStores.MayUse(t, StoreUse.Cook))
                .ToList();

        /// <summary>Mugs aboard (any contents): what the steward serves from is a copy of one.</summary>
        internal static List<ShipItemBottle> Mugs() =>
            Object.FindObjectsOfType<ShipItemBottle>()
                .Where(b => IsFree(b) && b.GetCapacity() <= MugMaxCapacity && b.GetComponent<Mug>() != null
                            && (IsInCrate(b) ? TryGetOpenCrate(b, out _) : IsAboard(b)))
                .ToList();

        /// <summary>Bottles and barrels (not mugs) of a liquid <paramref name="which"/> accepts, with at least a unit in them.</summary>
        internal static List<ShipItemBottle> Bottles(System.Func<int, bool> which) =>
            Object.FindObjectsOfType<ShipItemBottle>()
                .Where(b => IsFree(b) && !IsInCrate(b) && b.health >= 1f && b.GetComponent<Mug>() == null
                            && which(Mathf.RoundToInt(b.amount)) && IsAboard(b) && CrewStores.MayUse(b, StoreUse.Drink))
                .ToList();

        /// <summary>Soup pots (not bowls) aboard, out of crates.</summary>
        internal static List<ShipItemSoup> Pots() =>
            Object.FindObjectsOfType<ShipItemSoup>()
                .Where(p => IsFree(p) && !IsInCrate(p) && p.GetCapacity() >= SoupRules.PotMinCapacity && IsAboard(p))
                .ToList();

        /// <summary>Food the steward may use: loose aboard, or in an opened crate. A bundle is listed once for each piece in it.</summary>
        internal static List<ShipItemFood> Foods() =>
            StoredGoods.EachPiece(Object.FindObjectsOfType<ShipItemFood>()
                .Where(f => IsFree(f) && f.health > 0f && (IsInCrate(f) ? TryGetOpenCrate(f, out _) : IsAboard(f))
                            && CrewStores.MayUse(f, StoreUse.Cook)))
                .ToList();

        internal static float Units(IEnumerable<ShipItemBottle> bottles) => bottles.Sum(b => Mathf.Floor(b.health));
        internal static float Units(IEnumerable<ShipItemTea> boxes) => boxes.Sum(t => Mathf.Floor(t.amount));

        /// <summary>The one nearest <paramref name="from"/> (null if none).</summary>
        internal static T Nearest<T>(IEnumerable<T> items, Vector3 from) where T : ShipItem =>
            items.Where(i => i).OrderBy(i => (Where(i) - from).sqrMagnitude).FirstOrDefault();
    }

    /// <summary>The parts of a stove the game keeps private: its fire, its smoker flag, its efficiency.</summary>
    internal static class GalleyStove
    {
        private static readonly AccessTools.FieldRef<ShipItemStove, StoveFuelTrigger> FuelTriggerRef =
            AccessTools.FieldRefAccess<ShipItemStove, StoveFuelTrigger>("fuelTrigger");
        private static readonly AccessTools.FieldRef<ShipItemStove, bool> SmokerRef =
            AccessTools.FieldRefAccess<ShipItemStove, bool>("smoker");
        private static readonly AccessTools.FieldRef<ShipItemStove, float> EfficiencyRef =
            AccessTools.FieldRefAccess<ShipItemStove, float>("cookEfficiency");
        private static readonly AccessTools.FieldRef<StoveFuelTrigger, int> CurrentFuelRef =
            AccessTools.FieldRefAccess<StoveFuelTrigger, int>("currentFuel");
        private static readonly AccessTools.FieldRef<StoveFuelTrigger, int> MaxFuelRef =
            AccessTools.FieldRefAccess<StoveFuelTrigger, int>("maxFuel");
        private static readonly AccessTools.FieldRef<StoveFuel, bool> LitRef =
            AccessTools.FieldRefAccess<StoveFuel, bool>("lit");
        private static readonly AccessTools.FieldRef<StoveFuel, StoveFuelTrigger> LitTriggerRef =
            AccessTools.FieldRefAccess<StoveFuel, StoveFuelTrigger>("fuelTrigger");

        internal static StoveFuelTrigger FuelTrigger(ShipItemStove stove) => stove ? FuelTriggerRef(stove) : null;
        internal static bool IsSmoker(ShipItemStove stove) => stove && SmokerRef(stove);
        internal static float Efficiency(ShipItemStove stove) => stove ? EfficiencyRef(stove) : 0.4f;

        /// <summary>Logs the stove takes at once, and logs in it now.</summary>
        internal static int MaxLogs(ShipItemStove stove)
        {
            var trigger = FuelTrigger(stove);
            return trigger ? MaxFuelRef(trigger) : 0;
        }

        internal static int Logs(ShipItemStove stove)
        {
            var trigger = FuelTrigger(stove);
            return trigger ? CurrentFuelRef(trigger) : 0;
        }

        /// <summary>The fuel left in each log burning in the stove.</summary>
        internal static List<float> BurningFuel(ShipItemStove stove)
        {
            var list = new List<float>();
            var trigger = FuelTrigger(stove);
            if (!trigger)
                return list;
            foreach (var fuel in Object.FindObjectsOfType<StoveFuel>())
            {
                if (fuel && fuel.inserted && LitRef(fuel) && LitTriggerRef(fuel) == trigger)
                {
                    var item = fuel.GetComponent<ShipItem>();
                    if (item && item.health > 0f)
                        list.Add(item.health);
                }
            }
            return list;
        }

        /// <summary>A free cooking place on the stove, or null.</summary>
        internal static StoveCookTrigger FreeSlot(ShipItemStove stove)
        {
            if (!stove || stove.slots == null)
                return null;
            foreach (var slot in stove.slots)
                if (slot && slot.currentFood == null)
                    return slot;
            return null;
        }

        /// <summary>The stove a cookable thing sits on now, or null.</summary>
        internal static ShipItemStove StoveOf(CookableFood food)
        {
            var slot = food ? food.GetCurrentCookTrigger() : null;
            return slot ? slot.stove : null;
        }

        /// <summary>Fresh logs the stove needs for <paramref name="vessel"/> to brew <paramref name="brewUnits"/>; -1 if it can't.</summary>
        internal static int LogsToBrew(ShipItemStove stove, CookableFood vessel, float brewUnits)
        {
            if (!stove)
                return -1;
            return LogsToBrew(stove, vessel ? vessel.GetCurrentHeat() : 0f, brewUnits);
        }

        /// <summary>The same, from a given vessel heat (the kettle once filled, before it is on the stove).</summary>
        internal static int LogsToBrew(ShipItemStove stove, float heat, float brewUnits)
        {
            var burning = BurningFuel(stove);
            int free = Mathf.Max(0, MaxLogs(stove) - Logs(stove));
            float timescale = Sun.sun != null ? Sun.sun.timescale : 0.008f;
            return GalleyRules.LogsToBrew(heat, burning, free, Efficiency(stove), timescale, brewUnits, FreshLogFuel());
        }

        /// <summary>The fuel in the firewood the steward would fetch next (the fullest loose log).</summary>
        internal static float FreshLogFuel()
        {
            float best = 0f;
            foreach (var wood in GalleyInventory.Firewood())
                best = Mathf.Max(best, wood.health);
            return best > 0f ? best : GalleyRules.FuelPerLog;
        }
    }
}
