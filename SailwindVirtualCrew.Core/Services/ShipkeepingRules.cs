using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A food the steward could bring, as the steward weighs it.</summary>
    public struct FoodOption<T>
    {
        public FoodOption(T item, float energy, float protein, float vitamins, float spoiled = 0f)
        {
            Item = item;
            Energy = energy;
            Protein = protein;
            Vitamins = vitamins;
            Spoiled = spoiled;
        }

        public T Item { get; }
        /// <summary>Energy per bite.</summary>
        public float Energy { get; }
        /// <summary>Protein and vitamins per bite, after spoilage and burning.</summary>
        public float Protein { get; }
        public float Vitamins { get; }
        /// <summary>How far it has spoiled: rotten beyond <see cref="SuppliesRules.RottenAbove"/>.</summary>
        public float Spoiled { get; }
    }

    /// <summary>
    /// The steward's rules (architecture step 6): when the player needs water, food or carrying to bed, and which
    /// food to bring. Finding barrels, food and beds in the world is the caller's.
    /// </summary>
    public static class StewardRules
    {
        /// <summary>Below this much energy the steward carries the player to bed.</summary>
        public const float TuckInEnergyPercent = 5f;
        /// <summary>After the player gets up from being tucked in, no tuck-in for this long.</summary>
        public const float TuckInSuppressGameMinutes = 10f;
        /// <summary>After the steward rouses the player, no tuck-in for this long, however tired they still are.</summary>
        public const float RousedTuckInSuppressGameMinutes = 120f;
        /// <summary>After a search for water, food or a bed finds nothing, the next waits this long.</summary>
        public const float SourceScanCooldownSeconds = 10f;
        /// <summary>Below this much of a nutrient, food with it comes first.</summary>
        public const float NutrientLowPercent = 20f;

        public static bool NeedsWater(float playerWaterPercent, StewardSettings settings) =>
            playerWaterPercent < settings.ThirstLimitPercent;

        public static bool NeedsFood(float playerFoodPercent, StewardSettings settings) =>
            playerFoodPercent < settings.HungerLimitPercent;

        /// <param name="playerCanBeCarried">The player is awake on deck, not in a menu, swimming, climbing or waiting.</param>
        public static bool ShouldTuckIn(StewardSettings settings, float playerEnergyPercent, float gameHours,
                                        float suppressedUntilGameHours, bool playerCanBeCarried) =>
            settings.TuckInEnabled
            && playerEnergyPercent < TuckInEnergyPercent
            && gameHours >= suppressedUntilGameHours
            && playerCanBeCarried;

        /// <summary>
        /// The food to bring: short of vitamins, the most energy with vitamins; else short of protein, the most
        /// energy with protein; else the most energy that tops neither up past 100%; else anything with protein;
        /// else the most energy. Ties go to the first seen. Rotten food is never brought: eating it makes the Captain
        /// hungrier.
        /// </summary>
        public static bool TryChooseFood<T>(IEnumerable<FoodOption<T>> options, float playerProtein, float playerVitamins, out T food)
        {
            bool haveVitamin = false, haveProtein = false, haveSafe = false, haveAny = false;
            FoodOption<T> vitamin = default(FoodOption<T>), protein = default(FoodOption<T>), safe = default(FoodOption<T>), any = default(FoodOption<T>);
            foreach (var o in options)
            {
                if (SuppliesRules.IsRotten(o.Spoiled))
                    continue;
                if (o.Vitamins > 0f && (!haveVitamin || o.Energy > vitamin.Energy)) { vitamin = o; haveVitamin = true; }
                if (o.Protein > 0f && (!haveProtein || o.Energy > protein.Energy)) { protein = o; haveProtein = true; }
                if (playerProtein + o.Protein <= 100f && playerVitamins + o.Vitamins <= 100f && (!haveSafe || o.Energy > safe.Energy))
                {
                    safe = o;
                    haveSafe = true;
                }
                if (!haveAny || o.Energy > any.Energy) { any = o; haveAny = true; }
            }

            food = default(T);
            if (playerVitamins < NutrientLowPercent && haveVitamin) food = vitamin.Item;
            else if (playerProtein < NutrientLowPercent && haveProtein) food = protein.Item;
            else if (haveSafe) food = safe.Item;
            else if (haveProtein) food = protein.Item;
            else if (haveAny) food = any.Item;
            else return false;
            return true;
        }
    }

    /// <summary>
    /// The quartermaster's maintenance rules (architecture step 6): how many deckhands bail at a water level, what
    /// they bail with, when lanterns should burn, how often lanterns are checked, and how much water a port refill
    /// takes. Scans of the boat are the caller's.
    /// </summary>
    public static class MaintenanceRules
    {
        /// <summary>A bail by hand stops at 5%; ordering one below that would finish at once.</summary>
        public const float BailDoneLevel = 0.05f;
        /// <summary>Lowest water level (percent) bailing can start at: by hand, and with a usable bilge pump.</summary>
        public const float MinBailPercentByHand = BailDoneLevel * 100f;
        public const float MinBailPercentWithPump = 1f;
        /// <summary>
        /// A pump that can't quite draw the bilge dry (water still coming in) stops this long after it first gets
        /// the water down to <see cref="PumpNearlyDryLevel"/>.
        /// </summary>
        public const float PumpNearlyDryLevel = 0.001f;
        public const float PumpNearlyDrySeconds = 4f;
        public const float MugUnits = 3f;
        public const float BucketUnits = 10f;
        public const float LanternScanIntervalSeconds = 30f;
        public const float LanternRefillScanIntervalGameHours = 1f;
        public const int WaterRefillCooldownDays = 7;

        /// <summary>
        /// Deckhands wanted bailing at a water level (0-1): all of them at the "all" threshold (and sleeping
        /// deckhands are woken), two (or the one there is) at the "two" threshold, one at the "one" threshold.
        /// At 5% and under only the usable bilge pumps can take up the water: no more deckhands than
        /// <paramref name="pumps"/>, nobody is woken for it, and thresholds under 1% act as 1%.
        /// <paramref name="thresholdScale"/> moves all three thresholds (a mod's urgency): 0.5 bails at half the water.
        /// </summary>
        public static int BailersWanted(float waterLevel, int deckhands, int pumps, MaintenanceSettings settings, out bool wakeSleepers,
            double thresholdScale = 1)
        {
            wakeSleepers = false;
            float all = (float)(settings.BailAllDeckhandsPercent * thresholdScale / 100);
            float two = (float)(settings.BailTwoDeckhandsPercent * thresholdScale / 100);
            float one = (float)(settings.BailOneDeckhandPercent * thresholdScale / 100);
            if (deckhands <= 0)
                return 0;
            if (waterLevel <= BailDoneLevel)
            {
                if (pumps <= 0 || waterLevel < MinBailPercentWithPump / 100f)
                    return 0;
                int wanted = waterLevel >= all ? deckhands : waterLevel >= two ? 2 : waterLevel >= one ? 1 : 0;
                return Math.Min(wanted, Math.Min(deckhands, pumps));
            }
            if (waterLevel >= all)
            {
                wakeSleepers = true;
                return deckhands;
            }
            if (waterLevel >= two)
                return deckhands >= 2 ? 2 : 1;
            if (waterLevel >= one)
                return 1;
            return 0;
        }

        /// <summary>
        /// Whether a pump is done after a frame's pumping: the bilge is dry, or it has been pumped for
        /// <see cref="PumpNearlyDrySeconds"/> since it was first nearly dry. <paramref name="nearlyDryFor"/> is the
        /// caller's clock, 0 when the pumping starts; a little water coming back in doesn't reset it.
        /// </summary>
        public static bool PumpDone(float waterLevel, float dtSeconds, ref float nearlyDryFor)
        {
            if (waterLevel <= 0f)
                return true;
            if (nearlyDryFor > 0f || waterLevel <= PumpNearlyDryLevel)
                nearlyDryFor += dtSeconds;
            return nearlyDryFor >= PumpNearlyDrySeconds;
        }

        /// <summary>A bucket while one is free for the next bailer, else a mug.</summary>
        public static float ScoopUnits(int bucketsAboard, int bucketBailersQueued) =>
            bucketBailersQueued < bucketsAboard ? BucketUnits : MugUnits;

        public static bool LanternsWanted(float localHour, MaintenanceSettings settings) =>
            WatchClock.IsHourInWindow(localHour, settings.LanternLightHour, settings.LanternExtinguishHour);

        public static bool IsRefillScanDue(float lastScanGameHours, float gameHours) =>
            lastScanGameHours < 0f || gameHours - lastScanGameHours >= LanternRefillScanIntervalGameHours;

        /// <summary>A quartermaster refills as many barrels at a port as their charisma.</summary>
        public static int WaterBarrelsPerRefill(int charisma) => Math.Max(0, charisma);

        /// <summary>A caulking quartermaster works oakum into the hull once every this many real seconds.</summary>
        public const float CaulkStepSeconds = 5f;
        /// <summary>Each step uses this share of a full oakum (the game's oakum look text is a percent of its maxAmount).</summary>
        public const float CaulkStepFraction = 0.01f;
        /// <summary>The game's own oakum use refuses amounts this small; the hull counts as caulked below it.</summary>
        public const float CaulkMinUnits = 0.01f;
        /// <summary>How often the hull is looked over for caulking, in real seconds.</summary>
        public const float CaulkScanIntervalSeconds = 30f;

        /// <summary>
        /// The hull damage (0-1) oakum has not covered: the game lets water in in proportion to it
        /// (BoatDamage: intake ∝ hullDamage · (1 − oakum / (hullDamage · capacity)) = hullDamage − oakum / capacity).
        /// Zero for a boat without a bilge.
        /// </summary>
        public static float UncaulkedDamage(float hullDamage, float oakum, float waterUnitsCapacity) =>
            waterUnitsCapacity <= 0f ? 0f : Math.Max(0f, hullDamage - oakum / waterUnitsCapacity);

        /// <summary>Oakum units the hull still takes: the game caps oakum at hullDamage · capacity.</summary>
        public static float OakumNeeded(float hullDamage, float oakum, float waterUnitsCapacity) =>
            waterUnitsCapacity <= 0f ? 0f : Math.Max(0f, hullDamage * waterUnitsCapacity - oakum);

        /// <summary>Whether the quartermaster should start caulking: uncaulked damage at or above the threshold.</summary>
        public static bool CaulkWanted(float hullDamage, float oakum, float waterUnitsCapacity, MaintenanceSettings settings, double thresholdScale = 1) =>
            settings.CaulkEnabled
            && OakumNeeded(hullDamage, oakum, waterUnitsCapacity) > CaulkMinUnits
            && UncaulkedDamage(hullDamage, oakum, waterUnitsCapacity) * 100f >= (float)(settings.CaulkStartDamagePercent * thresholdScale);

        /// <summary>
        /// Oakum units one caulking step moves from the item into the hull: a step's worth of a full oakum, no more
        /// than the item holds or the hull still takes. Zero when that is under <see cref="CaulkMinUnits"/>.
        /// </summary>
        public static float OakumStepUnits(float hullDamage, float oakum, float waterUnitsCapacity, float itemAmount, float itemMaxAmount)
        {
            float units = Math.Min(Math.Max(0f, itemMaxAmount) * CaulkStepFraction,
                Math.Min(Math.Max(0f, itemAmount), OakumNeeded(hullDamage, oakum, waterUnitsCapacity)));
            return units < CaulkMinUnits ? 0f : units;
        }
    }
}
