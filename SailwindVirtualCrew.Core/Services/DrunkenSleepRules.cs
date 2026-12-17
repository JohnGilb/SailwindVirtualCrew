using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How long a drink keeps the Captain abed, with NANDTweaks' Drunken Sleep (docs/Galley.md): asleep, the sleep bar
    /// gains 8 an hour (a fifth of that while sleep debt is owed) and alcohol takes 0.15 x alcohol an hour from it, as
    /// the game takes it awake; alcohol wears off at 12 an hour and tops out at 100. The hours are counted as extra sleep:
    /// how much longer than going to bed as the Captain is, without the drink, before the bar is full again (and the
    /// Captain woken).
    /// </summary>
    public static class DrunkenSleepRules
    {
        /// <summary>
        /// The extra sleep the steward offers, in game hours. The last, <see cref="Fullest"/>, is as much as the cap buys
        /// (about 7.8 hours), called 8: close enough.
        /// </summary>
        public static readonly int[] Lengths = { 1, 2, 4, 6, 8 };
        public const int Fullest = 8;
        /// <summary>How far short of <see cref="Fullest"/> the cap may fall and still be offered as it.</summary>
        public const float FullestShortfall = 0.5f;

        public const float AlcoholCap = 100f;
        public const float SleepGain = 8f;
        public const float DebtShare = 0.2f;
        public const float AlcoholDrain = 0.15f;
        public const float AlcoholFade = 12f;
        /// <summary>The bar at which the game wakes a sleeper in bed (Sleep.Update).</summary>
        public const float Rested = 99.99f;
        /// <summary>Longest sleep worked out (hours); a sleep that would run longer counts as this.</summary>
        public const float MaxHours = 48f;
        private const float Step = 0.01f;

        /// <summary>
        /// Game hours asleep, from now, until the sleep bar is full again: PlayerNeeds.LateUpdate asleep, then the
        /// Drunken Sleep postfix, stepped.
        /// </summary>
        public static float HoursAsleep(float sleep, float sleepDebt, float alcohol)
        {
            float s = Clamp(sleep, 0f, 100f), d = Clamp(sleepDebt, 0f, 100f), a = Clamp(alcohol, 0f, AlcoholCap);
            float t = 0f;
            while (s < Rested && t < MaxHours)
            {
                StepAsleep(ref s, ref d, ref a);
                t += Step;
            }
            return t;
        }

        /// <summary>Game hours of one <see cref="StepAsleep"/>.</summary>
        public const float StepHours = Step;

        /// <summary>One step (<see cref="StepHours"/>) of the bars asleep: the game's PlayerNeeds.LateUpdate, then the Drunken Sleep postfix.</summary>
        public static void StepAsleep(ref float s, ref float d, ref float a)
        {
            float gain = SleepGain * Step;
            if (d < 100f)
            {
                d += gain;
                gain *= DebtShare;
            }
            s = Math.Min(100f, s + gain);
            d = Math.Min(100f, d);
            s -= AlcoholDrain * a * Step;
            if (s <= 0f)
            {
                d += s * 0.5f;
                s = 0f;
            }
            d = Clamp(d, 0f, 100f);
            a = Math.Max(0f, a - AlcoholFade * Step);
        }

        /// <summary>Hours more asleep with <paramref name="added"/> alcohol drunk now than going to bed without it.</summary>
        public static float ExtraHours(float sleep, float sleepDebt, float alcohol, float added) =>
            HoursAsleep(sleep, sleepDebt, Math.Min(AlcoholCap, alcohol + added)) - HoursAsleep(sleep, sleepDebt, alcohol);

        /// <summary>
        /// The fewest units (at least one) of a drink giving <paramref name="alcoholPerUnit"/> each that add
        /// <paramref name="hours"/> or more of sleep, out of <paramref name="available"/>; -1 if none will (not enough
        /// aboard, or past what 100 alcohol can do).
        /// </summary>
        public static int UnitsFor(float hours, float sleep, float sleepDebt, float alcohol, float alcoholPerUnit, int available)
        {
            if (alcoholPerUnit <= 0f || available < 1)
                return -1;
            float sober = HoursAsleep(sleep, sleepDebt, alcohol);
            if (hours >= Fullest)
            {
                // All the cap allows: the fewest units that reach it, if that buys near enough the hours.
                int toCap = Math.Max(1, (int)Math.Ceiling((AlcoholCap - alcohol) / alcoholPerUnit - 0.0001f));
                if (toCap > available || HoursAsleep(sleep, sleepDebt, AlcoholCap) - sober < hours - FullestShortfall)
                    return -1;
                return toCap;
            }
            for (int units = 1; units <= available; units++)
            {
                float after = Math.Min(AlcoholCap, alcohol + alcoholPerUnit * units);
                if (HoursAsleep(sleep, sleepDebt, after) - sober >= hours)
                    return units;
                if (after >= AlcoholCap)
                    return -1; // more would be wasted on the cap
            }
            return -1;
        }

        /// <summary>The extra sleep that can be had, each length with the units it takes.</summary>
        public static List<KeyValuePair<int, int>> Reachable(float sleep, float sleepDebt, float alcohol, float alcoholPerUnit, int available)
        {
            var result = new List<KeyValuePair<int, int>>();
            foreach (int hours in Lengths)
            {
                int units = UnitsFor(hours, sleep, sleepDebt, alcohol, alcoholPerUnit, available);
                if (units > 0)
                    result.Add(new KeyValuePair<int, int>(hours, units));
            }
            return result;
        }

        private static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
