using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What the steward serves, for the Dining Style policy: each kind is either set before the Captain (taken at once,
    /// as water always was) or offered with a hail, to be taken with a click.
    /// </summary>
    public enum DiningCategory
    {
        Water = 0,
        Food = 1,
        Stimulants = 2,
        Alcohol = 3,
        Soup = 4,
    }

    /// <summary>A food item the steward could put in the pot.</summary>
    public struct SoupIngredient
    {
        /// <summary>The caller's key for it.</summary>
        public int Id;
        /// <summary>Its energy in the pot, cooked and not (ShipItemFood.GetActualAndPotentialEnergy x + y).</summary>
        public float Energy;
        /// <summary>The part of it still to cook (y).</summary>
        public float Uncooked;
        /// <summary>FoodState.spoiled, 0-1.</summary>
        public float Spoiled;
        /// <summary>
        /// How fast it is spoiling, relative (0: it isn't). FoodState.Update: (1 - dried) x (1 - smoked) / spoilDuration;
        /// food from an opened crate is dried, and keeps.
        /// </summary>
        public float SpoilRate;
        /// <summary>What it gives the Captain's vitamins and protein.</summary>
        public float Vitamins;
        public float Protein;

        public SoupIngredient(int id, float energy, float uncooked, float spoiled = 0f, float spoilRate = 0f,
                              float vitamins = 0f, float protein = 0f)
        {
            Id = id;
            Energy = energy;
            Uncooked = uncooked;
            Spoiled = spoiled;
            SpoilRate = spoilRate;
            Vitamins = vitamins;
            Protein = protein;
        }
    }

    /// <summary>What goes in the pot for one soup (<see cref="SoupRules.PlanSoup"/>).</summary>
    public sealed class SoupPlan
    {
        /// <summary>Null when it can be made; else "food", "water" or "pot_spoiled".</summary>
        public string Missing;
        public readonly List<int> Ingredients = new List<int>();
        public int WaterToAdd;
        /// <summary>The pot once filled: water, all energy, and the energy still to cook.</summary>
        public float WaterAfter;
        public float EnergyAfter;
        public float UncookedAfter;
        /// <summary>What the whole pot would do for the Captain's hunger once cooked.</summary>
        public float GainAfter;

        public bool Ok => Missing == null;
    }

    /// <summary>
    /// Soup, as Sailwind 0.41.1 makes it (docs/Galley.md): water in a pot, food in the water (no more energy than six
    /// per unit of water, ShipItemSoup.OnItemClick), cooked on a stove (CookableFoodSoup.Cook) and drunk two units of
    /// water a second, the Captain getting 1.5 hunger per unit of cooked energy and up to a quarter more for a soup
    /// all cooked (ShipItemSoup.DrinkOrSpill). Energy not yet cooked does nothing for hunger.
    /// </summary>
    public static class SoupRules
    {
        /// <summary>Most energy a unit of water carries (ShipItemSoup.OnItemClick).</summary>
        public const float EnergyPerWater = 6f;
        /// <summary>Hunger per unit of cooked energy drunk, and the bonus for an all-cooked soup.</summary>
        public const float HungerPerEnergy = 1.5f;
        public const float CookedBonus = 1.25f;
        /// <summary>Water drunk per sip of the Captain's (the game drinks two units a second).</summary>
        public const float WaterPerSip = 2f;
        /// <summary>Food more spoiled than this stays out of the pot; a pot more spoiled than this isn't served.</summary>
        public const float MaxSpoiled = 0.6f;
        /// <summary>The soup is served once no more than this share of its energy is uncooked (and it's hot).</summary>
        public const float ServeUncookedShare = 0.02f;
        /// <summary>Hot enough to serve: the heat a kettle boils at.</summary>
        public const float ServeHeat = GalleyRules.BoilHeat;
        /// <summary>Pots are this big or bigger (bowls are smaller).</summary>
        public const float PotMinCapacity = 5f;
        /// <summary>A unit of water more than the food strictly needs, so the last item always goes in.</summary>
        public const int SpareWater = 1;

        /// <summary>Soup cooking per unit of stove heat and of the pot's own heat (CookableFoodSoup.Cook).</summary>
        public const float CookPerHeat = 0.022f * 0.5f;

        /// <summary>Hunger the Captain gets from <paramref name="cookedEnergy"/> drunk, of a soup this much cooked.</summary>
        public static float HungerOf(float cookedEnergy, float cookedShare = 1f) =>
            cookedEnergy * HungerPerEnergy * (1f + (CookedBonus - 1f) * Clamp01(cookedShare));

        /// <summary>The energy that gives <paramref name="hunger"/> from an all-cooked soup.</summary>
        public static float EnergyFor(float hunger) => hunger / (HungerPerEnergy * CookedBonus);

        public static float Hunger(float captainFood) => Math.Max(0f, 100f - captainFood);

        /// <summary>Below this much of a nutrient, the Captain's soup has food with it in, whatever else (as single items).</summary>
        public const float NutrientLowPercent = StewardRules.NutrientLowPercent;

        /// <summary>
        /// Chooses what goes in the pot, sized to the Captain's hunger now (100 less their food): as much of it as the
        /// soup can fill without overfilling, what's already in the pot counting first. In order:
        /// <list type="number">
        /// <item>short of vitamins or protein (and the pot has none): an item with it, even past the hunger;</item>
        /// <item>food that is spoiling (not dried, smoked or from a crate), the fastest first, the biggest that fit;</item>
        /// <item>the rest, as near the hunger as they come (raw or cooked alike).</item>
        /// </list>
        /// An empty pot gets at least one item, the smallest, even if that overfills. Water is drawn first, enough for
        /// all the food.
        /// </summary>
        public static SoupPlan PlanSoup(float captainFood, float potCapacity, float potWater,
                                        float potEnergy, float potUncooked, float potSpoiledShare,
                                        float waterAvailable, IEnumerable<SoupIngredient> foods,
                                        float captainVitamins = 100f, float captainProtein = 100f,
                                        float potVitamins = 0f, float potProtein = 0f)
        {
            var plan = new SoupPlan();
            if (potEnergy > 0f && potSpoiledShare > MaxSpoiled)
            {
                plan.Missing = "pot_spoiled";
                return plan;
            }

            float wantEnergy = EnergyFor(Hunger(captainFood));

            // The most energy the pot can hold, with the water there is to carry it.
            float maxWater = Math.Min(potCapacity, potWater + (float)Math.Floor(Math.Max(0f, waterAvailable)));
            float maxEnergy = Math.Max(0f, (float)Math.Floor(maxWater) - SpareWater) * EnergyPerWater;
            if (maxEnergy < potEnergy)
                maxEnergy = potEnergy;
            float cap = Math.Min(wantEnergy, maxEnergy);

            var all = (foods ?? Enumerable.Empty<SoupIngredient>())
                .Where(f => f.Energy > 0f && f.Spoiled <= MaxSpoiled)
                .ToList();
            var pool = new List<SoupIngredient>(all);
            var chosen = new List<SoupIngredient>();
            float energy = potEnergy;
            void Take(SoupIngredient f)
            {
                chosen.Add(f);
                energy += f.Energy;
                pool.RemoveAll(p => p.Id == f.Id);
            }

            // 1. A nutrient running low: food with it, the biggest under the hunger, else the smallest that fits the pot.
            var short_ = new List<Func<SoupIngredient, bool>>();
            if (captainVitamins < NutrientLowPercent && potVitamins <= 0f)
                short_.Add(f => f.Vitamins > 0f);
            if (captainProtein < NutrientLowPercent && potProtein <= 0f)
                short_.Add(f => f.Protein > 0f);
            foreach (var has in short_)
            {
                if (chosen.Any(has))
                    continue;
                var providers = pool.Where(has).ToList();
                var pick = providers.Where(f => energy + f.Energy <= cap + 0.01f).OrderByDescending(f => f.Energy)
                               .Cast<SoupIngredient?>().FirstOrDefault()
                           ?? providers.Where(f => energy + f.Energy <= maxEnergy + 0.01f).OrderBy(f => f.Energy)
                               .Cast<SoupIngredient?>().FirstOrDefault();
                if (pick.HasValue)
                    Take(pick.Value);
            }

            // 2. Food that is spoiling: the fastest first, the biggest that still fit.
            foreach (var f in pool.Where(f => f.SpoilRate > 0f).OrderByDescending(f => f.SpoilRate)
                         .ThenByDescending(f => f.Energy).ToList())
                if (energy + f.Energy <= cap + 0.01f)
                    Take(f);

            // 3. The rest, as near the hunger as they come.
            foreach (var f in ClosestFill(pool.Where(f => f.SpoilRate <= 0f).ToList(), cap - energy))
                Take(f);

            bool waterShort = false;
            if (chosen.Count == 0 && potEnergy <= 0f)
            {
                // Nothing fits the hunger: one item all the same, the smallest the water carries (spoiling first).
                var fits = all.Where(f => f.Energy <= maxEnergy).ToList();
                waterShort = fits.Count < all.Count;
                var pick = fits.OrderBy(f => f.Energy).ThenByDescending(f => f.SpoilRate).Cast<SoupIngredient?>().FirstOrDefault();
                if (pick.HasValue)
                    Take(pick.Value);
            }

            energy = potEnergy + chosen.Sum(f => f.Energy);
            float uncooked = potUncooked + chosen.Sum(f => f.Uncooked);
            plan.Ingredients.AddRange(chosen.Select(f => f.Id));

            if (energy <= 0f)
            {
                plan.Missing = waterShort ? "water" : "food";
                return plan;
            }

            int waterNeeded = chosen.Count > 0 ? (int)Math.Ceiling(energy / EnergyPerWater) + SpareWater : 0;
            int room = Math.Max(0, (int)Math.Floor(potCapacity - potWater));
            plan.WaterToAdd = Math.Min(room, Math.Max(0, waterNeeded - (int)Math.Floor(potWater)));
            plan.WaterAfter = potWater + plan.WaterToAdd;
            plan.EnergyAfter = energy;
            plan.UncookedAfter = uncooked;
            plan.GainAfter = HungerOf(energy);
            if (plan.WaterAfter * EnergyPerWater < energy - 0.01f)
                plan.Missing = "water";
            return plan;
        }

        /// <summary>
        /// The share of what is in the pot to serve: as much as the Captain's hunger now takes without overfilling, out
        /// of what the pot gives (all of it when that's no more, or when what would be left is less than a sip).
        /// </summary>
        public static float PortionShare(float captainFood, float potWater, float cookedEnergy, float uncookedEnergy)
        {
            if (potWater <= 0f || cookedEnergy <= 0f)
                return potWater > 0f ? 1f : 0f;
            float total = cookedEnergy + uncookedEnergy;
            float available = HungerOf(cookedEnergy, total > 0f ? cookedEnergy / total : 1f);
            float want = Math.Max(Hunger(captainFood), 1f);
            float share = available <= 0f ? 1f : Math.Min(1f, want / available);
            if (potWater * (1f - share) < 1f)
                share = 1f;
            return share;
        }

        /// <summary>
        /// The items whose energy together comes nearest <paramref name="room"/> without going over (0/1 subset sum, to
        /// a tenth of a unit).
        /// </summary>
        public static List<SoupIngredient> ClosestFill(IList<SoupIngredient> items, float room)
        {
            var result = new List<SoupIngredient>();
            int cap = (int)Math.Floor(room * 10f + 0.1f);
            if (cap <= 0 || items == null || items.Count == 0)
                return result;
            var reached = new bool[cap + 1];
            var byItem = new int[cap + 1];
            reached[0] = true;
            for (int i = 0; i < items.Count; i++)
            {
                int w = (int)Math.Ceiling(items[i].Energy * 10f - 0.001f);
                if (w <= 0 || w > cap)
                    continue;
                for (int c = cap; c >= w; c--)
                    if (!reached[c] && reached[c - w])
                    {
                        reached[c] = true;
                        byItem[c] = i;
                    }
            }
            int best = cap;
            while (best > 0 && !reached[best])
                best--;
            while (best > 0)
            {
                var item = items[byItem[best]];
                result.Add(item);
                best -= (int)Math.Ceiling(item.Energy * 10f - 0.001f);
            }
            return result;
        }

        /// <summary>Ready to serve: hot, and (almost) all cooked.</summary>
        public static bool Ready(float heat, float energy, float uncooked) =>
            energy > 0f && heat >= ServeHeat && uncooked <= Math.Max(0.05f, energy * ServeUncookedShare);

        /// <summary>
        /// Simulates a pot on a stove (heat <paramref name="heat"/>, fire as <see cref="GalleyRules.SecondsAtBoil"/>):
        /// seconds until it is ready to serve, or -1 if this fire never gets it there.
        /// </summary>
        public static float SecondsToReady(float heat, float energy, float uncooked, IList<float> burningFuel, int newLogs,
                                           float cookEfficiency, float timescale, float fuelPerNewLog = GalleyRules.FuelPerLog)
        {
            var fuel = new List<float>();
            if (burningFuel != null)
                foreach (var f in burningFuel)
                    if (f > 0f) fuel.Add(f);
            for (int i = 0; i < newLogs; i++)
                fuel.Add(fuelPerNewLog);

            float burn = Math.Max(0f, GalleyRules.BurnPerTimescale * timescale);
            const float limit = 4f * 3600f;
            for (float t = 0f; t < limit; t += 1f)
            {
                if (Ready(heat, energy, uncooked))
                    return t;
                float burnt = 0f;
                for (int i = 0; i < fuel.Count; i++)
                {
                    float b = Math.Min(burn, fuel[i]);
                    fuel[i] -= b;
                    burnt += b;
                }
                float added = burnt * cookEfficiency;
                // CookableFoodSoup.Cook: cooking at the heat it had, then hotter.
                uncooked = Math.Max(0f, uncooked - added * CookPerHeat * heat);
                heat = Math.Min(GalleyRules.MaxVesselHeat, heat + added * GalleyRules.VesselHeatPerStoveHeat);
                heat = Math.Max(0f, heat - GalleyRules.HeatDecayPerSecond);
                if (burnt <= 0f && heat < ServeHeat)
                    return -1f; // cooling with nothing burning
            }
            return -1f;
        }

        /// <summary>The fewest fresh logs that get the pot ready (0: the fire there will do); -1 if a full stove won't.</summary>
        public static int LogsToCook(float heat, float energy, float uncooked, IList<float> burningFuel, int freeFuelSpaces,
                                     float cookEfficiency, float timescale, float fuelPerNewLog = GalleyRules.FuelPerLog)
        {
            for (int logs = 0; logs <= Math.Max(0, freeFuelSpaces); logs++)
                if (SecondsToReady(heat, energy, uncooked, burningFuel, logs, cookEfficiency, timescale, fuelPerNewLog) >= 0f)
                    return logs;
            return -1;
        }

        // ---------------------------------------------------------------- what to call it

        public static string CategoryName(DiningCategory category)
        {
            switch (category)
            {
                case DiningCategory.Water: return "Water";
                case DiningCategory.Food: return "Single Food Items";
                case DiningCategory.Stimulants: return "Stimulating Drinks";
                case DiningCategory.Alcohol: return "Alcohol";
                default: return "Soups";
            }
        }

        public static readonly DiningCategory[] Categories =
            { DiningCategory.Water, DiningCategory.Food, DiningCategory.Stimulants, DiningCategory.Alcohol, DiningCategory.Soup };

        private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
