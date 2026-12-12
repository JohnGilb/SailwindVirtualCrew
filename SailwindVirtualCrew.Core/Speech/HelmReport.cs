using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The pilot's words for how the ship sails (look.pilot.*): the point of sail from the apparent wind angle, the
    /// tack, a qualitative wind strength from the true wind speed, and the helm balance.
    /// </summary>
    public static class HelmReport
    {
        /// <summary>
        /// The point of sail for an apparent wind angle in degrees (0 dead ahead, positive from starboard), the bands
        /// the standing orders use: "irons" (within 10 of dead ahead), "close", "beam", "broad" or "run".
        /// </summary>
        public static string PointOfSail(float apparentAngle)
        {
            float abs = Math.Abs(apparentAngle);
            if (abs < 10f) return "irons";
            if (abs < 60f) return "close";
            if (abs < 115f) return "beam";
            if (abs < 160f) return "broad";
            return "run";
        }

        /// <summary>The tack, named for the side the wind comes over: "starboard" or "port".</summary>
        public static string Tack(float apparentAngle) => apparentAngle >= 0f ? "starboard" : "port";

        /// <summary>
        /// A band for a wind speed in game units: calm, light_air, light, gentle, moderate, fresh, strong, near_gale,
        /// gale or storm. Fitted to the game's range rather than Beaufort: natural wind runs about 4-24 near land
        /// (a base of 6-18 with gusts), 10-40 in the open ocean, and up to about 50 in a storm (Wind.SetNewWindTarget),
        /// so calm and light airs only come from wind forced near zero.
        /// </summary>
        public static string WindBand(float speed)
        {
            if (speed < 1f) return "calm";
            if (speed < 3f) return "light_air";
            if (speed < 6f) return "light";
            if (speed < 9f) return "gentle";
            if (speed < 13f) return "moderate";
            if (speed < 18f) return "fresh";
            if (speed < 24f) return "strong";
            if (speed < 30f) return "near_gale";
            if (speed < 36f) return "gale";
            return "storm";
        }

        /// <summary>Under this many degrees of average rudder either way, the helm is balanced.</summary>
        public const float BalancedDegrees = 1.5f;
        /// <summary>From this many degrees of average rudder, the weather or lee helm is strong.</summary>
        public const float StrongDegrees = 5f;

        /// <summary>
        /// The helm balance for an average bear-away rudder in degrees (<see cref="HelmBalanceTracker"/>): "weather"
        /// (held to bear away: she wants to round up), "lee" (held to come up: she wants to fall off) or "balanced".
        /// </summary>
        public static string Balance(float bearAwayDegrees)
        {
            if (Math.Abs(bearAwayDegrees) < BalancedDegrees) return "balanced";
            return bearAwayDegrees > 0f ? "weather" : "lee";
        }

        /// <summary>How marked a weather or lee helm is: "slight" or "strong" ("slight" when balanced).</summary>
        public static string BalanceStrength(float bearAwayDegrees) =>
            Math.Abs(bearAwayDegrees) >= StrongDegrees ? "strong" : "slight";
    }
}
