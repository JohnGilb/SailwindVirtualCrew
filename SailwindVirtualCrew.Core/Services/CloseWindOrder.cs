using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The Captain's order to sail closer to the wind than the Pilot's Wind Response policy allows. It is carried out as
    /// given and the pilot puts up with it for <see cref="PatienceHours"/>; after that she falls off to the policy's limit
    /// like any heading the wind has come round onto. Times are game hours since day 0.
    /// </summary>
    public sealed class CloseWindOrder
    {
        public const double PatienceHours = 2.0;

        /// <summary>When the pilot's patience runs out; null with no such order.</summary>
        public double? Until { get; private set; }

        public bool Standing => Until.HasValue;

        public void Begin(double nowHours) => Until = nowHours + PatienceHours;

        /// <summary>From a save; 0 or less is none.</summary>
        public void Restore(double untilHours) => Until = untilHours > 0 ? untilHours : (double?)null;

        public void Clear() => Until = null;

        /// <summary>True once, when the time is up; the order then no longer stands.</summary>
        public bool TakeLapse(double nowHours)
        {
            if (!Until.HasValue || nowHours < Until.Value)
                return false;
            Until = null;
            return true;
        }

        /// <summary>How many points (to the half) nearer the wind one angle off it is than another; negative when further.</summary>
        public static double PointsCloser(double fromAngle, double toAngle) =>
            CompassWords.Points(Math.Abs(fromAngle) - Math.Abs(toAngle));
    }
}
