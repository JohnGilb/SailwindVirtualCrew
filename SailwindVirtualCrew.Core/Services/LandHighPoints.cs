using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A high point of scattered land: where it lies from the corner of the grid it was found in, and its height.</summary>
    public struct LandHighPoint
    {
        public float X, Z, Height;
    }

    /// <summary>
    /// Picks out what a lookout would see of land scattered over kilometres of sea: the highest point of each square of
    /// it that stands above the water. One point per square, not per piece, as a single ridge can run over a kilometre.
    /// </summary>
    public static class LandHighPoints
    {
        /// <summary>
        /// The high points of a grid of heights <paramref name="step"/> metres apart, one for each square of
        /// <paramref name="squareCells"/> by <paramref name="squareCells"/> with ground above <paramref name="minHeight"/>.
        /// Cells without ground should hold float.NegativeInfinity.
        /// </summary>
        public static List<LandHighPoint> Find(float[,] heights, float step, int squareCells, float minHeight)
        {
            var found = new List<LandHighPoint>();
            int columns = heights.GetLength(0), rows = heights.GetLength(1);
            for (int left = 0; left < columns; left += squareCells)
                for (int bottom = 0; bottom < rows; bottom += squareCells)
                {
                    float best = minHeight;
                    int bestColumn = -1, bestRow = -1;
                    for (int x = left; x < left + squareCells && x < columns; x++)
                        for (int z = bottom; z < bottom + squareCells && z < rows; z++)
                            if (heights[x, z] > best)
                            {
                                best = heights[x, z];
                                bestColumn = x;
                                bestRow = z;
                            }
                    if (bestColumn >= 0)
                        found.Add(new LandHighPoint { X = bestColumn * step, Z = bestRow * step, Height = best });
                }
            return found;
        }
    }
}
