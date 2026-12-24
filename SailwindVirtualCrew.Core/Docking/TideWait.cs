using System;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>The next tide a ship can go in on.</summary>
    public struct TideChance
    {
        /// <summary>Game hours until she can start.</summary>
        public double Hours;
        /// <summary>The sea level she needs all the way in.</summary>
        public float Sea;
    }

    /// <summary>
    /// A ship with too little water to berth now: how high the tide must stand for her to get in, and when it next does for as
    /// long as that takes (docs/Flotilla.md, Waiting for the tide).
    /// </summary>
    public static class TideWait
    {
        /// <summary>She starts with this much more water than she was found to need, so that the plan made then comes out the same.</summary>
        private const float Spare = 0.03f;
        /// <summary>The level is looked for this closely, metres.</summary>
        private const float Within = 0.1f;
        private const int MostHalvings = 3;

        /// <param name="input">The harbour, at the sea level there was no berth for.</param>
        /// <param name="hoursASecond">Game hours that pass in a second.</param>
        /// <param name="leastSeconds">The soonest she could be made fast.</param>
        /// <param name="secondsIn">How long she takes to be made fast in the harbour given; null: she can't get in.</param>
        /// <returns>Null when no tide within a day will do.</returns>
        public static TideChance? Find(HarbourInput input, DockingShip ship, TideForecast tide, float goalX, float goalZ, double hoursASecond, float leastSeconds,
            Func<DockingHarbour, float?> secondsIn)
        {
            if (tide == null || float.IsNaN(input.HighWater))
                return null;
            var planner = new DockingPlanner(new DockingHarbour(input, ship), ship, DockingWind.Under(ship, 0f, 8f, 3, false));
            planner.FindBerths(goalX, goalZ);
            // With berths she can't get to, it is the way there that is too shallow, if anything is.
            float low = planner.Berths.Count > 0 ? input.SeaLevel + Within : planner.SeaForBerth() + Spare;
            float high = tide.HighestFor(leastSeconds * hoursASecond) - Spare;
            if (float.IsInfinity(low) || low > high)
                return null;
            TideChance? best = null;
            // The least that will do has the longest tide. A level no tide holds long enough is still one she could get in at.
            bool GetsIn(float sea)
            {
                float? seconds = secondsIn(new DockingHarbour(input.At(sea), ship));
                if (!seconds.HasValue)
                    return false;
                double? hours = tide.HoursUntilAbove(sea + Spare, Math.Max(leastSeconds, seconds.Value) * hoursASecond);
                if (hours.HasValue)
                    best = new TideChance { Hours = hours.Value, Sea = sea };
                return true;
            }
            if (GetsIn(low) || high - low < Within || !GetsIn(high))
                return best;
            for (int i = 0; i < MostHalvings && high - low > Within; i++)
            {
                float middle = (low + high) / 2f;
                if (GetsIn(middle)) high = middle;
                else low = middle;
            }
            return best;
        }

        /// <summary>"in about 4 hours", as the Captain is told.</summary>
        public static string In(double hours)
        {
            int whole = (int)Math.Round(hours);
            return hours < 0.75 ? "in less than an hour" : whole <= 1 ? "in about an hour" : "in about " + whole + " hours";
        }
    }
}
