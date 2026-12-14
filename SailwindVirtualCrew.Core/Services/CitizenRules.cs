using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What a citizen of a port is up to (docs/Citizens.md).</summary>
    public enum CitizenActivity
    {
        None,
        /// <summary>Walks somewhere and looks about.</summary>
        Stroll,
        /// <summary>Stands at an open stall, looking over the goods.</summary>
        Shop,
        /// <summary>In the tavern with a drink, at the bar or on a stool.</summary>
        Tavern,
        /// <summary>Rests on a piece of furniture out of doors.</summary>
        Sit,
        /// <summary>Fetches a crate and carries it somewhere else.</summary>
        Haul,
        /// <summary>Walks up to another citizen for a word.</summary>
        Chat,
    }

    /// <summary>How someone moves cargo. Theirs for good: half walk, some jog, a few run.</summary>
    public enum CitizenGait { Walk, Jog, Run }

    /// <summary>What there is to do at a port just now; decides what citizens pick.</summary>
    public struct CitizenTown
    {
        public int OpenStalls;
        public int Taverns;
        public int FreeSeats;
        public int WaitingCrates;
        public int FreePartners;
        public double Hour;
        /// <summary>How much this is the waterfront, with the player there to see it (<see cref="CitizenRules.Waterfront"/>).</summary>
        public double Waterfront;
    }

    /// <summary>
    /// The numbers behind a port's citizens (docs/Citizens.md): how many are about, what they do at which hour, when one
    /// is too far off to keep, and how they size up the player. Pure; the plugin does the rest.
    /// </summary>
    public static class CitizenRules
    {
        /// <summary>Citizens about in a busy town by day at a density of 1.</summary>
        public const int UsualCrowd = 14;
        /// <summary>A port with this many shops is as busy as the settings allow.</summary>
        public const int BusyTownShops = 9;
        /// <summary>The smallest settlement still has this share of the setting.</summary>
        public const double SmallestTownShare = 0.3;
        /// <summary>Someone in view is kept this much further out than someone who isn't.</summary>
        public const double VisibleCullFactor = 1.35;

        /// <summary>The most citizens a port may have at a density (the Citizens settings, one for hubs and one for the rest).</summary>
        public static int Crowd(double density) => density <= 0 ? 0 : Math.Max(1, (int)Math.Round(UsualCrowd * density));

        /// <summary>The share of the townsfolk out of doors at an hour of the day (0 to 24).</summary>
        public static double HourShare(double hour)
        {
            hour = ((hour % 24) + 24) % 24;
            if (hour >= 7 && hour < 18) return 1.0;
            if (hour >= 18 && hour < 22) return 0.7;
            if (hour >= 5 && hour < 7) return 0.6;
            return 0.3;
        }

        /// <summary>
        /// How many citizens should be about: <paramref name="max"/> in a busy town by day, fewer in a small one, at
        /// night, or with few places for them to be. At least one wherever there's somewhere to be.
        /// </summary>
        public static int Population(int max, int shops, int places, double hour)
        {
            if (max <= 0 || places <= 0)
                return 0;
            double size = Math.Min(1.0, SmallestTownShare + (1.0 - SmallestTownShare) * Math.Max(0, shops) / BusyTownShops);
            int wanted = (int)Math.Ceiling(max * size * HourShare(hour));
            return Math.Max(1, Math.Min(wanted, Math.Max(1, places / 2)));
        }

        /// <summary>Hauling appeals this many times more on the waterfront.</summary>
        public const double WaterfrontHaulFactor = 5;

        /// <summary>
        /// How much the player is on the waterfront, by metres to the nearest mooring bollard: 1 within 20 m, nothing
        /// from 45 m. That's where cargo comes and goes, so the people there carry crates far more often.
        /// </summary>
        public static double Waterfront(double bollardDistance) =>
            Math.Max(0, Math.Min(1, (45 - bollardDistance) / 25));

        /// <summary>50% walk with their crates, 30% jog and 20% run; <paramref name="roll"/> in [0, 1).</summary>
        public static CitizenGait RollGait(double roll) =>
            roll < 0.5 ? CitizenGait.Walk : roll < 0.8 ? CitizenGait.Jog : CitizenGait.Run;

        /// <summary>Metres a second with a crate, or on the way to fetch one.</summary>
        public static double HaulPace(CitizenGait gait, bool loaded) =>
            gait == CitizenGait.Run ? 2.8 : gait == CitizenGait.Jog ? 1.8 : loaded ? 0.95 : 1.25;

        /// <summary>Too far from the player to keep; someone in view goes a little later, so nobody blinks out.</summary>
        public static bool ShouldCull(double distance, bool inView, double cullDistance) =>
            distance > (inView ? cullDistance * VisibleCullFactor : cullDistance);

        /// <summary>How much an activity appeals just now, before <paramref name="last"/> (nobody does the same thing over and over).</summary>
        public static double Weight(CitizenActivity activity, CitizenTown town, CitizenActivity last)
        {
            bool night = town.Hour < 6 || town.Hour >= 20;
            double w;
            switch (activity)
            {
                case CitizenActivity.Stroll: w = night ? 2.0 : 2.5; break;
                case CitizenActivity.Shop: w = town.OpenStalls > 0 ? 4.0 : 0; break;
                case CitizenActivity.Tavern: w = town.Taverns > 0 ? (night ? 4.0 : 1.0) : 0; break;
                case CitizenActivity.Sit: w = town.FreeSeats > 0 ? 1.8 : 0; break;
                case CitizenActivity.Haul: w = town.WaitingCrates > 0 ? (night ? 0.4 : 2.2) * (1 + (WaterfrontHaulFactor - 1) * town.Waterfront) : 0; break;
                case CitizenActivity.Chat: w = town.FreePartners > 0 ? 3.0 : 0; break;
                default: return 0;
            }
            if (activity == last)
                w *= activity == CitizenActivity.Shop ? 0.6
                    : activity == CitizenActivity.Haul ? 0.35 + 0.65 * town.Waterfront : 0.35;   // a cargo is more than one crate
            return w;
        }

        private static readonly CitizenActivity[] Choices =
        {
            CitizenActivity.Stroll, CitizenActivity.Shop, CitizenActivity.Tavern,
            CitizenActivity.Sit, CitizenActivity.Haul, CitizenActivity.Chat,
        };

        /// <summary>Picks by weight with <paramref name="roll"/> in [0, 1). Strolling is always possible.</summary>
        public static CitizenActivity Choose(double roll, CitizenTown town, CitizenActivity last)
        {
            double total = 0;
            foreach (var a in Choices)
                total += Weight(a, town, last);
            double left = roll * total;
            foreach (var a in Choices)
            {
                left -= Weight(a, town, last);
                if (left < 0)
                    return a;
            }
            return CitizenActivity.Stroll;
        }

        // ---------------------------------------------------------------- how they see the player

        /// <summary>
        /// The player's purse as it looks to a bystander: empty, poor, modest, comfortable or rich.
        /// <paramref name="worth"/> is all their coin in the market's base unit (coins divided by the day's rate); a
        /// small dhow costs about 7,000 of them and a large one about 43,000.
        /// </summary>
        public static string PurseBand(double worth) =>
            worth < 100 ? "empty" : worth < 1500 ? "poor" : worth < 10000 ? "modest" : worth < 60000 ? "comfortable" : "rich";

        /// <summary>The player's standing in the region (its reputation level): stranger, known, respected or famous.</summary>
        public static string ReputationBand(int level) =>
            level <= 0 ? "stranger" : level <= 3 ? "known" : level <= 6 ? "respected" : "famous";

        /// <summary>A vessel's size by its hull's mass in kg: small, medium or large.</summary>
        public static string ShipSize(double mass) =>
            mass < 2500 ? "small" : mass < 9000 ? "medium" : "large";
    }
}
