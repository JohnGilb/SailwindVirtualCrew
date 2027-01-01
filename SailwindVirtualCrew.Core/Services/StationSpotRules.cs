using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Which of several places near a winch or pump a crewman works it from.</summary>
    public static class StationSpotRules
    {
        /// <summary>A control is worked from a deck this far below it, give or take.</summary>
        public const float WorkingHeight = 0.9f;
        /// <summary>Hands still reach a control this far above the deck, and feet are never higher over it than this.</summary>
        public const float MaxBelow = 1.7f, MaxAbove = 0.25f;

        private const float HeightWeight = 0.25f, OutOfReachWeight = 2f, OffDeckCost = 1f;

        /// <summary>How far from the middle of a control people stand that is turned from all sides, such as a capstan.</summary>
        public const float BesideRadius = 0.75f;

        private const float TopRadius = 0.4f, TopBelow = 0.3f;

        /// <summary>Whether someone there would stand in the control itself: a capstan is low, and the deck is walkable right under it.</summary>
        /// <param name="away">Distance from the middle of the control, seen from above.</param>
        /// <param name="below">How far the place is below the control.</param>
        public static bool IsOnTop(float away, float below) => away < TopRadius && below < TopBelow;

        /// <summary>
        /// The lower the better. A place out of reach of the control counts for little, so the deck beside it wins over the
        /// one underneath; so does one that is not joined to a deck, where nobody can walk.
        /// </summary>
        /// <param name="aside">Distance from where the crewman should stand, seen from above.</param>
        /// <param name="below">How far the place is below the control.</param>
        public static float Cost(float aside, float below, bool onDeck)
        {
            float outOfReach = Math.Max(0f, Math.Max(below - MaxBelow, -MaxAbove - below));
            return aside + HeightWeight * Math.Abs(below - WorkingHeight) + OutOfReachWeight * outOfReach + (onDeck ? 0f : OffDeckCost);
        }
    }
}
