namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The hatching that tells one island's zone on a chart from another's: each zone takes the next angle, the
    /// plainest first, then finer steps between them.
    /// </summary>
    public static class ChartHatch
    {
        /// <summary>Degrees counter-clockwise from level: the diagonals, level, upright, then 22.5 degree and 11.25 degree steps.</summary>
        private static readonly double[] Angles =
        {
            45, 135, 0, 90,
            22.5, 67.5, 112.5, 157.5,
            11.25, 33.75, 56.25, 78.75, 101.25, 123.75, 146.25, 168.75,
        };

        /// <summary>How many zones have an angle of their own.</summary>
        public static int Count => Angles.Length;

        /// <summary>The angle of the <paramref name="index"/>th zone; past <see cref="Count"/> they come round again (<see cref="Spacing"/> widens).</summary>
        public static double Angle(int index) => Angles[index % Angles.Length];

        /// <summary>The space between the lines: wider each time the angles come round.</summary>
        public static float Spacing(int index, float first) => first * (1f + 0.6f * (index / Angles.Length));
    }
}
