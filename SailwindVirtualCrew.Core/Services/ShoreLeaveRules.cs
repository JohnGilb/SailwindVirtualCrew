using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Shore leave's numbers (docs/ShoreLeave.md): how far ashore the crew may roam, how fast leave rests them, and
    /// the refreshment a long enough leave gives every stat afterwards.
    /// </summary>
    public static class ShoreLeaveRules
    {
        /// <summary>Crew pick places no further than this walking distance (m) from where they landed.</summary>
        public const float MaxWalkMetres = 150f;

        /// <summary>Stamina regained ashore as a share of the sleep rate (a full bar in 8 game hours at 1).</summary>
        public const float RestShareOfSleep = 1f;

        /// <summary>Game minutes a sleeping crewman takes to go from empty to full stamina (SleepTask).</summary>
        public const float SleepMinutesToFull = 480f;

        /// <summary>What a leave of some length gives: tier 0 is nothing.</summary>
        public struct Refreshment
        {
            public int Tier;
            public int Bonus;
            public int Days;

            public override string ToString() => Tier == 0 ? "none" : "tier " + Tier + ": +" + Bonus + " for " + Days + " days";
        }

        private static readonly Refreshment[] Tiers =
        {
            new Refreshment { Tier = 3, Bonus = 2, Days = 14 },
            new Refreshment { Tier = 2, Bonus = 1, Days = 7 },
            new Refreshment { Tier = 1, Bonus = 1, Days = 3 },
        };

        private static readonly double[] TierMinutes = { 48 * 60, 24 * 60, 8 * 60 };

        /// <summary>The highest tier a leave of <paramref name="minutesAshore"/> game minutes reached.</summary>
        public static Refreshment ForMinutesAshore(double minutesAshore)
        {
            for (int i = 0; i < Tiers.Length; i++)
                if (minutesAshore >= TierMinutes[i])
                    return Tiers[i];
            return new Refreshment();
        }

        /// <summary>Game minutes ashore needed for <paramref name="tier"/> (1..3).</summary>
        public static double MinutesFor(int tier) =>
            tier >= 1 && tier <= 3 ? TierMinutes[3 - tier] : 0;

        /// <summary>
        /// Whether a new refreshment (<paramref name="bonus"/> until <paramref name="untilDay"/>) should replace the
        /// current one: one that has run out counts as none; otherwise a larger bonus wins, and an equal bonus wins
        /// only by lasting longer. A short leave never cuts a long refreshment short.
        /// </summary>
        public static bool Replaces(int bonus, double untilDay, int currentBonus, double currentUntilDay, double nowDay)
        {
            if (bonus <= 0)
                return false;
            if (currentBonus <= 0 || currentUntilDay <= nowDay)
                return true;
            if (bonus != currentBonus)
                return bonus > currentBonus;
            return untilDay > currentUntilDay;
        }

        /// <summary>Applies the refreshment a leave of <paramref name="minutesAshore"/> earned, if it beats the current one. Returns the tier reached (0: none).</summary>
        public static Refreshment Apply(Crewman crewman, double minutesAshore, double nowDay)
        {
            var r = ForMinutesAshore(minutesAshore);
            if (crewman == null || r.Tier == 0)
                return r;
            double until = nowDay + r.Days;
            if (Replaces(r.Bonus, until, crewman.RefreshBonus, crewman.RefreshUntilDay, nowDay))
                crewman.SetRefreshment(r.Bonus, until);
            return r;
        }

        /// <summary>Stamina a crewman regains in <paramref name="gameMinutes"/> ashore.</summary>
        public static float StaminaRestored(Crewman crewman, float gameMinutes) =>
            crewman == null || gameMinutes <= 0f ? 0f : crewman.MaxStamina / SleepMinutesToFull * RestShareOfSleep * gameMinutes;

        /// <summary>"Refreshed +1 (3 days)" for the roster and the look status, or null without one.</summary>
        public static string Tag(Crewman crewman, double nowDay)
        {
            if (crewman == null || crewman.RefreshBonus <= 0)
                return null;
            int days = (int)Math.Ceiling(Math.Max(0, crewman.RefreshUntilDay - nowDay));
            return "Refreshed +" + crewman.RefreshBonus + " (" + days + (days == 1 ? " day)" : " days)");
        }
    }
}
