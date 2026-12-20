using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How a remote ship is helped while she sails in to a berth or out from one (docs/Flotilla.md, Docking). The route and the helm
    /// are the flagship's (<see cref="Docking.DockingHelm"/>); the help keeps her on the line, and takes her way off at the end.
    /// Distances in metres, speeds in m/s.
    /// </summary>
    public static class PassageRules
    {
        /// <summary>Her sails come in here at the latest: the help brings her the rest of the way, however little way she has on.</summary>
        public const float StrikeWithin = 60f;
        /// <summary>From here the help alone takes her alongside.</summary>
        public const float TakeOverWithin = 12f;
        /// <summary>With her sails in and stopped short (the help keeps her at 1 knot), another way is looked for; not from further off than this.</summary>
        private const float SlowUnder = 0.3f, SlowWithin = 60f;
        private const float EaseFrom = 300f, EaseSeconds = 70f, LeastUnderSail = 1.5f;
        private const float BrakeFrom = 80f, Braking = 0.12f, LastSpeed = 0.5f;
        /// <summary>The most her way may be checked (m/s²).</summary>
        public const float MostBraking = 0.3f;

        /// <summary>The speed she is to carry sail for; null: all she can make.</summary>
        public static float? SpeedWanted(float remaining) => remaining > EaseFrom ? (float?)null : Math.Max(LeastUnderSail, remaining / EaseSeconds);

        /// <summary>The fastest she may come in; infinite while there is room enough to slow down in.</summary>
        public static float Fastest(float remaining) => remaining > BrakeFrom ? float.PositiveInfinity
            : (float)Math.Sqrt(LastSpeed * LastSpeed + 2f * Braking * Math.Max(0f, remaining - TakeOverWithin));

        /// <summary>The check on her way (m/s², against her) for her speed.</summary>
        public static float Brake(float remaining, float speed) => Math.Max(0f, Math.Min(MostBraking, (speed - Fastest(remaining)) * 0.5f));

        /// <summary>The rest is for the help alone.</summary>
        public static bool TakesOver(float remaining, bool sailsIn, float speed) =>
            remaining < TakeOverWithin || sailsIn && remaining < SlowWithin && speed < SlowUnder;
    }
}
