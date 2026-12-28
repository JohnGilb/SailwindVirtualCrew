using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Harbours under rock (docs/NavigatorMaps.md 12.3): Firefly Grotto's port lies in a cavern the sea runs into, which
    /// from above is only the hill over it. A survey keeps, beside the ground seen from above, the floor and the roof of
    /// the caverns a vessel could lie in; a chart then draws them with the roof taken off.
    /// </summary>
    public static class CoveredWater
    {
        /// <summary>Less room than this over the sea (or a cavern's floor) is not a cavern: a pier, an arcade, an undercut rock.</summary>
        public const float MinHeadroom = 6f;
        /// <summary>Room kept between a vessel's masthead and the rock.</summary>
        public const float MastRoom = 1f;
        /// <summary>The fewest cells of covered water worth charting (1,000 m² at 5 m): less is an overhanging cliff.</summary>
        public const int MinCells = 40;
        /// <summary>A cavern's walls are drawn no higher than this over the water, so its shore lies at their foot.</summary>
        public const float WallHeight = 10f;
        /// <summary>The sea level the open sea is followed in at: above any tide at which a cavern might open.</summary>
        private const float FloodLevel = 1f;

        /// <summary>
        /// Clears from <paramref name="under"/> and <paramref name="roof"/> (NaN roof: open sky) every covered cell that is
        /// not part of a cavern the open sea reaches by water: sealed hollows, cellars, small overhangs. A cavern keeps its
        /// dry floor too. Returns the covered cells left.
        /// </summary>
        public static int Keep(float[] heights, float[] under, float[] roof, int nx, int nz)
        {
            int n = nx * nz;
            var wet = new bool[n];
            for (int i = 0; i < n; i++)
            {
                float floor = float.IsNaN(roof[i]) ? heights[i] : under[i];
                wet[i] = float.IsNaN(floor) || floor < FloodLevel;
            }
            var sea = new bool[n];
            var queue = new Queue<int>();
            for (int i = 0; i < n; i++)
                if (wet[i] && (i % nx == 0 || i % nx == nx - 1 || i / nx == 0 || i / nx == nz - 1)) { sea[i] = true; queue.Enqueue(i); }
            while (queue.Count > 0)
                foreach (int j in Around(queue.Dequeue(), nx, nz))
                    if (wet[j] && !sea[j]) { sea[j] = true; queue.Enqueue(j); }

            var seen = new bool[n];
            int kept = 0;
            for (int i = 0; i < n; i++)
            {
                if (seen[i] || float.IsNaN(roof[i])) continue;
                var cavern = new List<int> { i };
                seen[i] = true;
                int water = 0;
                for (int k = 0; k < cavern.Count; k++)
                {
                    if (sea[cavern[k]]) water++;
                    foreach (int j in Around(cavern[k], nx, nz))
                        if (!seen[j] && !float.IsNaN(roof[j])) { seen[j] = true; cavern.Add(j); }
                }
                if (water >= MinCells) { kept += cavern.Count; continue; }
                foreach (int j in cavern) under[j] = roof[j] = float.NaN;
            }
            return kept;
        }

        /// <summary>
        /// The survey's heights (unknown as the floor) with the roofs of its caverns taken off, wherever a vessel
        /// <paramref name="mastHeight"/> metres high over the water passes under them at <paramref name="datum"/>; lower
        /// water stays rock. <paramref name="lifted"/> marks the covered water opened up (null when there is none).
        /// </summary>
        public static float[] LiftRoofs(IslandSurvey s, float datum, float mastHeight, out bool[] lifted)
        {
            lifted = null;
            int n = s.Nx * s.Nz;
            var h = new float[n];
            for (int i = 0; i < n; i++) h[i] = float.IsNaN(s.Heights[i]) ? s.Meta.seabed_floor : s.Heights[i];
            if (s.Roof == null) return h;
            float room = Math.Max(MinHeadroom, mastHeight + MastRoom);
            for (int i = 0; i < n; i++)
            {
                if (float.IsNaN(s.Roof[i])) continue;
                float floor = float.IsNaN(s.Under[i]) ? s.Meta.seabed_floor : s.Under[i];
                if (floor < datum)
                {
                    if (s.Roof[i] - datum < room) continue;
                    (lifted ?? (lifted = new bool[n]))[i] = true;
                }
                h[i] = floor;
            }
            if (lifted == null) return h;
            for (int iz = 0; iz < s.Nz; iz++)
                for (int ix = 0; ix < s.Nx; ix++)
                {
                    if (!lifted[iz * s.Nx + ix]) continue;
                    for (int z = Math.Max(0, iz - 2); z <= Math.Min(s.Nz - 1, iz + 2); z++)
                        for (int x = Math.Max(0, ix - 2); x <= Math.Min(s.Nx - 1, ix + 2); x++)
                            h[z * s.Nx + x] = Math.Min(h[z * s.Nx + x], datum + WallHeight);
                }
            return h;
        }

        /// <summary>
        /// The survey as a vessel this tall sees it at <paramref name="datum"/>: the roofs she passes under taken off (<see
        /// cref="LiftRoofs"/>), with no caverns left, and the bridges she passes under left out of the town. The survey itself
        /// when it has neither.
        /// </summary>
        /// <param name="highest">The highest the sea may stand while she is under a bridge, crests included.</param>
        public static IslandSurvey Opened(IslandSurvey s, float datum, float mastHeight, float highest = float.NaN)
        {
            var town = UnderBridges(s, (float.IsNaN(highest) ? datum : Math.Max(datum, highest)) + Math.Max(MinHeadroom, mastHeight + MastRoom));
            if (s.Roof == null && town == s.Town) return s;
            return new IslandSurvey
            {
                Meta = s.Meta, X0 = s.X0, Z0 = s.Z0, Nx = s.Nx, Nz = s.Nz,
                Heights = s.Roof == null ? s.Heights : LiftRoofs(s, datum, mastHeight, out _),
                Town = town, TownUnder = s.TownUnder, TownW = s.TownW, TownH = s.TownH, TownX0 = s.TownX0, TownZ1 = s.TownZ1, TownRes = s.TownRes,
            };
        }

        // The town without what hangs higher than this over the water: the bridges of Dragon Cliffs close every channel to its quays.
        private static byte[] UnderBridges(IslandSurvey s, float height)
        {
            if (s.TownUnder == null || s.TownUnder.Length != s.Town.Length) return s.Town;
            byte[] town = null;
            for (int i = 0; i < s.Town.Length; i++)
                if (s.Town[i] != 0 && s.TownUnder[i] >= height && !float.IsInfinity(s.TownUnder[i]))
                    (town ?? (town = (byte[])s.Town.Clone()))[i] = 0;
            return town ?? s.Town;
        }

        private static IEnumerable<int> Around(int i, int nx, int nz)
        {
            int x = i % nx, z = i / nx;
            if (x > 0) yield return i - 1;
            if (x + 1 < nx) yield return i + 1;
            if (z > 0) yield return i - nx;
            if (z + 1 < nz) yield return i + nx;
        }
    }
}
