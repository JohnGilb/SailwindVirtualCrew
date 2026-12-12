using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What the pilot does this evaluation, steering for a destination.</summary>
    public enum DestinationCourse
    {
        /// <summary>Straight for the island, on the tack she's on (or across the stern: a gybe).</summary>
        Direct,
        /// <summary>The island is too near the wind: close-hauled at the limit, on <c>side</c>.</summary>
        Beat,
        /// <summary>Straight for the island, putting the bow through the wind.</summary>
        Tack,
        /// <summary>The island lies across the wind and the policy is to wear: run off downwind first.</summary>
        Wear,
    }

    /// <summary>
    /// The pilot's choice of course for a First Officer destination, decided against the TRUE wind.
    /// <para>
    /// The apparent wind moves with the boat's heading and speed: heading up pulls it forward, bearing away lets it go
    /// aft. Measured against it, the island's angle off the wind changes as the pilot turns, so a turn made because of
    /// it can undo its own reason (in play: heading up to tack made the island read inside the limit again, so the pilot
    /// bore away, so it read outside again, every few seconds). The true wind doesn't move with the boat, so the choice
    /// is stable; the policy's limit, which is in apparent wind (what the sails feel), is converted to the true-wind
    /// angle of that close-hauled course at the boat's speed (<see cref="TrueWindLimit"/>).
    /// </para>
    /// Angles are signed angles off the wind, as the game reports apparent wind: 0 head to wind, positive to starboard.
    /// </summary>
    public static class DestinationSteering
    {
        /// <summary>
        /// The true-wind angle of a course whose apparent wind is <paramref name="apparentLimit"/> degrees off the bow,
        /// at <paramref name="boatSpeed"/> in <paramref name="windSpeed"/>. The boat's own way pulls the apparent wind
        /// forward, so the true wind is further aft: windSpeed · sin(true − apparent) = boatSpeed · sin(apparent).
        /// </summary>
        public static float TrueWindLimit(float apparentLimit, float boatSpeed, float windSpeed)
        {
            if (windSpeed <= 0.01f || boatSpeed <= 0f)
                return apparentLimit;
            double l = apparentLimit * Math.PI / 180.0;
            double s = Math.Min(1.0, boatSpeed / windSpeed * Math.Sin(l));
            return (float)(apparentLimit + Math.Asin(s) * 180.0 / Math.PI);
        }

        /// <summary>
        /// The course for an island <paramref name="goalAngle"/> off the true wind, the boat heading
        /// <paramref name="boatAngle"/> off it, with the close-hauled limit <paramref name="limit"/> (true wind degrees).
        /// <list type="bullet">
        /// <item>The tack she's on is the side of <paramref name="boatAngle"/>; within <paramref name="aheadBand"/> of
        /// head to wind she's on neither, and the island's side decides.</item>
        /// <item>An island within the limit is beaten for on the tack she's on, so a bearing that wavers about dead upwind
        /// doesn't swing her across the wind each time.</item>
        /// <item>An island across the wind must clear the limit by <paramref name="hysteresis"/> before she changes tack
        /// for it.</item>
        /// <item>Changing tack the short way round through the bow is a tack, or, with <paramref name="wear"/>, a run off
        /// downwind first. Once she has run off far enough that the short way passes astern, it is Direct (a gybe):
        /// the second leg of the wear, without remembering that she was wearing.</item>
        /// <item>With <paramref name="committedSide"/> (the tack a recent change of tack is bound for), she keeps coming
        /// round onto it whatever the island's bearing does, still wearing if that is the policy, and once across she
        /// doesn't change back: an order to tack or wear holds for a while (the autopilot's TackCommitSeconds).</item>
        /// </list>
        /// <paramref name="side"/> is the tack to beat on, or the island's side.
        /// </summary>
        public static DestinationCourse Decide(float goalAngle, float boatAngle, float limit, float hysteresis, bool wear,
            float aheadBand, out int side, int committedSide = 0)
        {
            int goalSide = goalAngle >= 0f ? 1 : -1;
            int boatSide = Math.Abs(boatAngle) >= aheadBand ? (boatAngle >= 0f ? 1 : -1) : 0;

            // Committed to a change of tack onto committedSide (the pilot ordered one a short while ago): she goes on
            // round whatever the island's bearing does meanwhile, and doesn't change back once across.
            if (committedSide != 0)
            {
                if (boatSide != committedSide)
                {
                    // Still coming round: for the island if it lies off the wind on the new tack, else close-hauled on it.
                    side = committedSide;
                    bool beat = goalSide != committedSide || Math.Abs(goalAngle) < limit;
                    float target = beat ? limit : Math.Abs(goalAngle);
                    if (wear && boatSide != 0 && Math.Abs(boatAngle) + target < 180f)
                        return DestinationCourse.Wear;
                    if (beat)
                        return DestinationCourse.Beat;
                    return boatSide != 0 ? DestinationCourse.Tack : DestinationCourse.Direct;
                }
                // Across: the usual choice, but no changing back yet.
                var settled = Decide(goalAngle, boatAngle, limit, hysteresis, wear, aheadBand, out side);
                if (settled == DestinationCourse.Tack || settled == DestinationCourse.Wear)
                {
                    side = committedSide;
                    return DestinationCourse.Beat;
                }
                return settled;
            }

            bool acrossWind = boatSide != 0 && goalSide != boatSide;
            float beatLimit = acrossWind ? limit + hysteresis : limit;

            if (Math.Abs(goalAngle) < beatLimit)
            {
                side = boatSide != 0 ? boatSide : goalSide;
                return DestinationCourse.Beat;
            }
            side = goalSide;
            if (acrossWind && Math.Abs(boatAngle) + Math.Abs(goalAngle) < 180f)
                return wear ? DestinationCourse.Wear : DestinationCourse.Tack;
            return DestinationCourse.Direct;
        }
    }
}
