namespace SailwindVirtualCrew
{
    /// <summary>
    /// Decides which candidate spots are still worth testing, given the best stable spot found so far. Candidates come
    /// sorted by stage (the level, then its walkable layers and tight packing: see CargoStowLayers), then pose tier,
    /// then those likely blocked by cargo last, then starting end first.
    ///
    /// A spot in a later stage never beats one in an earlier stage. Stages are estimated before physics, so a spot can
    /// turn out to rest in a later stage than it was sorted in (on cargo the estimate missed); spots sorted in an
    /// earlier stage than the best are then still tested.
    ///
    /// The best spot in the preferred pose is found first. A later tier (the item turned) may then replace it only with a
    /// spot lying wholly ahead of it, towards the starting end: space no item in a preferred pose can use, such as a
    /// narrow bow or the gap beside a stack. So the hold fills right up to its ends without turned items taking the
    /// room of neatly laid ones.
    /// </summary>
    internal sealed class CargoSpotSearch
    {
        internal enum Step
        {
            Test,
            Skip,
            // Nothing later in the list can beat the best spot.
            Stop
        }

        // Faces this close together count as touching, not overlapping.
        private const float Touch = 0.01f;

        private readonly bool turnToFill;
        private bool found;
        private int bestStage;
        private int bestTier;
        private int bestBand;
        private float bestFront;
        private int searchTier;
        private float aheadOf = float.MinValue;

        /// <param name="turnToFill">Whether later tiers may fill space ahead of the best spot; when false they are only
        /// for when the tiers before them have no spot anywhere.</param>
        internal CargoSpotSearch(bool turnToFill)
        {
            this.turnToFill = turnToFill;
        }

        /// <summary>
        /// What to do with the next candidate. <paramref name="back"/> is its face away from the starting end, measured
        /// along the ship towards that end.
        /// </summary>
        internal Step Next(int stage, int tier, bool likelyBlocked, int band, float back)
        {
            if (!found)
                return Step.Test;
            if (stage > bestStage)
                return Step.Stop;
            if (stage < bestStage)
                return Step.Test;

            Step passOver = turnToFill ? Step.Skip : Step.Stop;
            if (tier != bestTier)
            {
                if (!turnToFill)
                    return Step.Stop;
                if (tier != searchTier)
                {
                    searchTier = tier;
                    aheadOf = bestFront;
                }
            }
            else if (band < bestBand)
            {
                return passOver;
            }

            if (likelyBlocked)
                return passOver;
            return back < aheadOf - Touch ? Step.Skip : Step.Test;
        }

        /// <summary>The candidate just tested is the best spot so far.</summary>
        internal void Found(int stage, int tier, int band, float front)
        {
            if (!found || stage != bestStage)
            {
                searchTier = tier;
                aheadOf = float.MinValue;
            }
            found = true;
            bestStage = stage;
            bestTier = tier;
            bestBand = band;
            bestFront = front;
        }
    }
}
