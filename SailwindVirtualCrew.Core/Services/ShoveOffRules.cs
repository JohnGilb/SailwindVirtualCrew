using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Shoving the ship bodily off the dock she has just cast off from: when a bollard is near enough for it to be offered,
    /// and how hard the hands push. No Unity in it.
    /// </summary>
    public static class ShoveOffRules
    {
        /// <summary>How long the hands push.</summary>
        public const float Seconds = 2f;
        /// <summary>How long she takes to gather speed; after that the push holds her at it.</summary>
        public const float RampSeconds = 0.6f;
        /// <summary>
        /// How fast she is pushed sideways (metres a second). The water stops a hull moving sideways within a metre, so
        /// nearly all the room she gains is gained while the push lasts.
        /// </summary>
        public const float TargetSpeed = 2.2f;
        /// <summary>The hardest the push accelerates her (m/s^2); most of it goes against that drag.</summary>
        public const float MaxAcceleration = 15f;

        /// <summary>A bollard no further out from the ship's side than this counts as right beside her.</summary>
        public const float NearOutboard = 5f;
        /// <summary>It may lie this far past her foremost or aftmost fairlead.</summary>
        public const float NearPastEnds = 4f;

        /// <summary>
        /// Whether a bollard is close beside the hull: <paramref name="outboard"/> is how far it lies from the centreline
        /// toward this side, <paramref name="along"/> where it lies fore and aft; the fairleads give the ship's side.
        /// </summary>
        public static bool IsBeside(float outboard, float along, float sideOutboard, float alongMin, float alongMax)
        {
            return outboard > 0f && outboard - sideOutboard <= NearOutboard
                && along >= alongMin - NearPastEnds && along <= alongMax + NearPastEnds;
        }

        /// <summary>
        /// The sideways acceleration to give her now, so that her speed away from the dock climbs evenly to
        /// <see cref="TargetSpeed"/> and stays there, whatever she weighs. Never holds her back.
        /// </summary>
        /// <param name="elapsed">Seconds since the push began, the step being worked included.</param>
        /// <param name="speed">Her speed away from the dock now.</param>
        /// <param name="step">Length of the physics step.</param>
        public static float Acceleration(float elapsed, float speed, float step)
        {
            if (step <= 0f || elapsed <= 0f)
                return 0f;
            float wanted = TargetSpeed * Math.Min(1f, elapsed / RampSeconds);
            return Math.Max(0f, Math.Min(MaxAcceleration, (wanted - speed) / step));
        }
    }
}
