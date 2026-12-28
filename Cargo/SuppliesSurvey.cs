using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The supplies aboard, for the quartermaster's window (docs/SuppliesRefresh.md): bought things out of anyone's
    /// hands, loose or in opened crates, never contract cargo. Looks over the whole scene, so not for every frame.
    /// </summary>
    internal sealed class SuppliesSurvey
    {
        internal const float BarrelMinCapacity = 30f;

        internal static readonly AccessTools.FieldRef<ShipItemLanternFuel, float> FullOilBottle =
            AccessTools.FieldRefAccess<ShipItemLanternFuel, float>("initialHealth");

        /// <summary>False when there is no ship to look over.</summary>
        internal bool HasVessel;

        internal float WaterDays, FoodDays, SealedFoodDays;
        internal readonly Fill Water = new Fill(), Alcohol = new Fill(), Oil = new Fill(), Oakum = new Fill();
        internal int Candles, Firewood, Hooks;
        internal int QuartermasterCrates, Slots, FreeSlots;
        /// <summary>Single pieces of food lying about that the quartermaster could pack.</summary>
        internal int LooseFood;
        /// <summary>Other mods' stores (Api.CrewStores) aboard, in the order registered.</summary>
        internal readonly List<KeyValuePair<Api.StockKind, int>> ModStores = new List<KeyValuePair<Api.StockKind, int>>();

        /// <summary>Containers of one supply, and how full they are between them.</summary>
        internal sealed class Fill
        {
            internal int Count;
            internal float Held, Capacity;

            internal int Percent => Capacity > 0f ? Mathf.Clamp(Mathf.FloorToInt(100f * Held / Capacity + 0.001f), 0, 100) : 0;

            internal void Add(float held, float capacity)
            {
                Count++;
                Held += Mathf.Min(held, capacity);
                Capacity += capacity;
            }
        }

        internal static SuppliesSurvey Take()
        {
            var survey = new SuppliesSurvey();
            survey.HasVessel = VirtualCrewManager.TryGetSupplies(out float water, out float food, out float sealedFood, out _, out _);
            if (!survey.HasVessel)
                return survey;
            survey.WaterDays = SuppliesRules.WaterDays(water);
            survey.FoodDays = SuppliesRules.FoodDays(food);
            survey.SealedFoodDays = SuppliesRules.FoodDays(sealedFood);
            var items = OwnedItems.Of<ShipItem>();
            foreach (var item in items)
                survey.Count(item);
            foreach (var kind in Api.CrewStores.StockKinds)
                survey.ModStores.Add(new KeyValuePair<Api.StockKind, int>(kind,
                    items.Where(i => Api.CrewStores.IsStock(kind, i) && IsOurs(i)).Sum(i => StoredGoods.Count(i))));
            return survey;
        }

        private void Count(ShipItem item)
        {
            switch (item)
            {
                case ShipItemBottle bottle:
                    if (bottle.GetCapacity() >= BarrelMinCapacity && IsOurs(bottle))
                        CountBarrel(bottle);
                    break;
                case ShipItemLanternFuel fuel:
                    if (!IsOurs(fuel))
                        break;
                    if (fuel.oilBottle)
                        Oil.Add(fuel.health, FullOilBottle(fuel));
                    else
                        Candles += StoredGoods.Pieces(fuel);
                    break;
                case ShipItemOakum oakum:
                    if (IsOurs(oakum))
                        Oakum.Add(oakum.amount, oakum.maxAmount);
                    break;
                case ShipItemStoveFuel wood:
                    if (wood.health > 0f && !GalleyInventory.IsInserted(wood) && IsOurs(wood))
                        Firewood += StoredGoods.Pieces(wood);
                    break;
                case ShipItemFishingHook hook:
                    if (IsOurs(hook))
                        Hooks += StoredGoods.Count(hook);
                    break;
                case ShipItemFood food:
                    if (SailwindVirtualCrew.LooseFood.CanPack(food))
                        LooseFood++;
                    break;
                case ShipItemCrate crate:
                    if (CrateOwners.OwnerOf(crate) == ShipRole.Quartermaster && CrateOwners.CanAssign(crate))
                    {
                        var inventory = crate.GetComponent<CrateInventory>();
                        int slots = CrateSlots.Visible(inventory);
                        QuartermasterCrates++;
                        Slots += slots;
                        FreeSlots += Mathf.Max(0, slots - inventory.containedItems.Count);
                    }
                    break;
            }
        }

        // By what the barrel is made for: one holding something else is neither water nor drink to be topped up.
        private void CountBarrel(ShipItemBottle barrel)
        {
            int kind = BarrelKinds.MadeFor(barrel);
            if (kind == 0)
                return;
            bool own = barrel.health <= 0f || Mathf.RoundToInt(barrel.amount) == kind;
            if (kind == GalleyRules.Water)
                Water.Add(own ? barrel.health : 0f, barrel.GetCapacity());
            else if (Liquids.GetLiquidAlcohol(kind) > 0)
                Alcohol.Add(own ? barrel.health : 0f, barrel.GetCapacity());
        }

        /// <summary>Bought, out of anyone's hands, aboard (loose or in an opened crate), not contract cargo.</summary>
        internal static bool IsOurs(ShipItem item) =>
            GalleyInventory.IsFree(item)
            && (GalleyInventory.IsInCrate(item) ? GalleyInventory.TryGetOpenCrate(item, out _) : GalleyInventory.IsAboard(item));
    }
}
