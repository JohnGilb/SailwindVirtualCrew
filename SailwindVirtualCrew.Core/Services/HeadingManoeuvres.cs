using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>How the Captain wants her brought round to one ordered heading (docs/CommandWheelExtensions.md).</summary>
    public enum HeadingManoeuvre
    {
        None,
        /// <summary>The short way, bow through the wind.</summary>
        Tack,
        /// <summary>The long way, stern through the wind.</summary>
        Wear,
    }

    /// <summary>What a manoeuvre calls for now.</summary>
    public enum ManoeuvreStep
    {
        /// <summary>Over, or no longer needed: the order is steered as any other.</summary>
        Done,
        /// <summary>Steer for the ordered heading; the short way there is the right one.</summary>
        SteerForGoal,
        /// <summary>Wearing: steer dead downwind first.</summary>
        RunOff,
    }

    /// <summary>
    /// The steps of a one-time tack or wear to an ordered heading. Angles are signed angles off the wind: 0 head to wind,
    /// positive with the wind to starboard.
    /// </summary>
    public static class HeadingManoeuvres
    {
        /// <summary>Wearing, the way round by the stern must be shorter by this before she is turned up for the goal.</summary>
        public const float RunOffMargin = 10f;
        /// <summary>Run off this far is far enough for any goal.</summary>
        public const float RunOffEnough = 170f;

        /// <summary>
        /// <paramref name="newSide"/> is the side of the wind the order lies on (+1 starboard, -1 port) and
        /// <paramref name="aheadBand"/> how near head to wind she is on neither side. It takes no memory: each step
        /// follows from where she is.
        /// </summary>
        public static ManoeuvreStep Next(HeadingManoeuvre manoeuvre, int newSide, float goalAngle, float boatAngle, float aheadBand)
        {
            if (manoeuvre == HeadingManoeuvre.None || newSide == 0)
                return ManoeuvreStep.Done;
            // Round, or the wind has shifted and the order no longer lies across it.
            if (boatAngle * newSide >= aheadBand || goalAngle * newSide <= 0f)
                return ManoeuvreStep.Done;
            if (manoeuvre == HeadingManoeuvre.Tack)
                return ManoeuvreStep.SteerForGoal;
            float off = Math.Abs(boatAngle);
            return off >= RunOffEnough || off + Math.Abs(goalAngle) >= 180f + RunOffMargin ? ManoeuvreStep.SteerForGoal : ManoeuvreStep.RunOff;
        }
    }
}
