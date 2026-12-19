using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>How long the Captain's supplies last and what a piece of food is worth (docs/SuppliesRefresh.md).</summary>
    public static class SuppliesRules
    {
        /// <summary>An automatic resupply comes at most this often per port: 48 game hours.</summary>
        public const int ResupplyCooldownMinutes = 48 * 60;

        /// <summary>The game's clock in whole minutes, from its day and the hour of it.</summary>
        public static int ClockMinutes(int day, float hour) => day * 24 * 60 + (int)(hour * 60f);

        /// <summary>What the Captain uses in a game day, on the game's own 0-100 scales.</summary>
        public const float WaterPerDay = 96f, FoodPerDay = 72f;
        /// <summary>One sip is one unit of a barrel.</summary>
        public const float WaterPerUnit = 10f;
        /// <summary>Food gained per point of a bite's energy.</summary>
        public const float FoodPerEnergy = 1.5f;
        /// <summary>Spoiled beyond this, the game calls food rotten.</summary>
        public const float RottenAbove = 0.9f;

        public static bool IsRotten(float spoiled) => spoiled > RottenAbove;

        public static float WaterDays(float units) => units * WaterPerUnit / WaterPerDay;

        public static float FoodDays(float food) => food / FoodPerDay;

        /// <summary>
        /// The energy the Captain gets from eating a food as it is: raw food gives only
        /// <paramref name="rawFraction"/> of it, burnt food less and less, rotten food none.
        /// </summary>
        /// <param name="cooked">The food's cooking: done at 1, burning from 1.5, charcoal at 1.75.</param>
        public static float EnergyAsEaten(float energy, float rawFraction, float cooked, float spoiled)
        {
            if (IsRotten(spoiled))
                return 0f;
            return cooked < 1.5f
                ? Lerp(energy * rawFraction, energy, (cooked - 0.75f) / 0.25f)
                : Lerp(energy, 0f, (cooked - 1.5f) / 0.25f);
        }

        private static float Lerp(float from, float to, float t) => from + (to - from) * (t < 0f ? 0f : t > 1f ? 1f : t);
    }

    /// <summary>Windows that were renamed: what a save kept under the old key goes to the new one.</summary>
    public static class WindowKeys
    {
        private static readonly Dictionary<string, string> Renamed = new Dictionary<string, string>
        {
            { "MaintenanceWindow", "QuartermasterWindow" },
        };

        /// <summary>The saved values under today's keys (a value already under the new key wins). Null stays null.</summary>
        public static Dictionary<string, T> Current<T>(Dictionary<string, T> saved)
        {
            if (saved == null)
                return null;
            var current = new Dictionary<string, T>(saved);
            foreach (var pair in Renamed)
            {
                if (!current.TryGetValue(pair.Key, out var value))
                    continue;
                current.Remove(pair.Key);
                if (!current.ContainsKey(pair.Value))
                    current[pair.Value] = value;
            }
            return current;
        }
    }
}
