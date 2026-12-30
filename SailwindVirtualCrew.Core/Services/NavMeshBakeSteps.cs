using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How a shore bake is spread out. Unity builds every tile of a bake at once and gives them all of its worker threads,
    /// which leaves none for the jobs of the frame. So the baked area grows a row of tiles at a time: tiles that are
    /// done are kept, and only the new row is built. Where even a row takes all the workers there are, the frames are held
    /// back so that few of them pass before it's done.
    /// </summary>
    public static class NavMeshBakeSteps
    {
        /// <summary>
        /// Where the baked area ends in each step, from just past <paramref name="min"/> up to <paramref name="max"/>.
        /// Every end but the last is on an edge between tiles, which Unity counts from zero: a tile cut short would be built twice.
        /// </summary>
        public static List<float> Ends(float min, float max, float tileMetres)
        {
            if (!(tileMetres > 0f))
                throw new ArgumentOutOfRangeException(nameof(tileMetres));
            var ends = new List<float>();
            // A sliver of a row isn't worth a step of its own.
            float sliver = tileMetres * 0.05f;
            for (int edge = (int)Math.Floor(min / tileMetres) + 1; edge * tileMetres < max - sliver; edge++)
                if (edge * tileMetres > min + sliver)
                    ends.Add(edge * tileMetres);
            ends.Add(max);
            return ends;
        }

        /// <summary>
        /// With this many workers (12 processors) a row of tiles leaves the frame's jobs enough. Measured 2026-12-30 with the
        /// workers cut down: jobs held up too long at 3 and 5, none at 11, and none at any number with the frames held back.
        /// </summary>
        public const int PlentyOfWorkers = 11;

        // Unity allows a job's memory 4 frames.
        private const int FramesToSpare = 3;

        /// <summary>The workers Unity has to itself: one for each processor it may use but one, which the game's own thread takes.</summary>
        /// <param name="processors">Those in the computer.</param>
        /// <param name="allowed">A bit for each the game is kept to; 0 if unknown.</param>
        public static int Workers(int processors, ulong allowed)
        {
            int usable = 0;
            for (; allowed != 0; allowed &= allowed - 1)
                usable++;
            if (usable > 0 && usable < processors)
                processors = usable;
            return Math.Max(1, processors - 1);
        }

        /// <summary>
        /// How long to hold back a frame (ms) while a step is being built. Longer the longer the step takes, so that a slow
        /// computer gets through one in a few frames too. With plenty of workers, only if a step drags on.
        /// </summary>
        /// <param name="frame">Frames since the step was started, from 0.</param>
        public static int HoldBack(int frame, int workers)
        {
            if (workers >= PlentyOfWorkers)
                frame -= FramesToSpare;
            if (frame < 0)
                return 0;
            return frame < 2 ? 20 : frame == 2 ? 40 : 80;
        }
    }
}
