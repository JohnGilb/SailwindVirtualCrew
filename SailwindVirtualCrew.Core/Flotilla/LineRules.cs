using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The lines of a remote ship going alongside (docs/Flotilla.md, Docking): they go over as soon as a bollard is in reach, with
    /// her still on her way in. Metres, seconds.
    /// </summary>
    public static class LineRules
    {
        /// <summary>The furthest a line is thrown. The game lets a line out to 30 m.</summary>
        public const float Reach = 28f;
        /// <summary>Lines aren't thrown from a ship going faster than this.</summary>
        public const float MostSpeedToThrow = 2.2f;
        /// <summary>A ship alongside has at least one line shorter than this; with none she is still on her way in.</summary>
        private const float ShortWhenAlongside = 12f;
        private const float LongestLine = 29.5f, Slack = 3f;

        /// <summary>Made fast at a quay, rather than caught with her first lines over.</summary>
        public static bool Alongside(float shortestLine) => shortestLine < ShortWhenAlongside;

        /// <summary>
        /// The length a line is kept at until she lies in her berth: always slack, as a taut one is a hard spring that would jerk her.
        /// </summary>
        public static float KeptLength(float run) => Math.Min(LongestLine, run + Slack);
    }
}
