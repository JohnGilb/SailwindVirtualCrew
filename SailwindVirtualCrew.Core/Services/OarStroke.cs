using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Where an oar is in its stroke. The blade sweeps from the catch (-1) to the finish (+1) through the water while
    /// the boat is pulled, then swings back, lifted clear, during the rest.
    /// </summary>
    public static class OarStroke
    {
        /// <summary>Seconds into the current pull-and-rest cycle.</summary>
        private static float InCycle(float elapsed, float pull, float rest)
        {
            float cycle = pull + rest;
            return elapsed - (float)Math.Floor(elapsed / cycle) * cycle;
        }

        /// <summary>Whether the oars are pulling this many seconds after the rowing began.</summary>
        public static bool IsPulling(float elapsed, float pull, float rest) =>
            pull + rest <= 0f || InCycle(elapsed, pull, rest) < pull;

        /// <param name="sweep">-1 at the catch, +1 at the finish.</param>
        /// <param name="lift">0 with the blade in the water, 1 at the top of the swing back.</param>
        public static void At(float elapsed, float pull, float rest, out float sweep, out float lift)
        {
            sweep = -1f;
            lift = 0f;
            if (pull <= 0f || rest <= 0f)
                return;

            float t = InCycle(elapsed, pull, rest);
            if (t < pull)
            {
                sweep = -1f + 2f * Smooth(t / pull);
                return;
            }

            float back = (t - pull) / rest;
            sweep = 1f - 2f * Smooth(back);
            lift = (float)Math.Sin(Math.PI * back);
        }

        private static float Smooth(float t) => t * t * (3f - 2f * t);
    }
}
