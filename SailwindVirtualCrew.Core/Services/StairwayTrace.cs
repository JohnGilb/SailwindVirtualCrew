using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Follows a body through a hatch along a straight line, from one deck to another. In the V of a hull the last steps
    /// can be too narrow at the foot to stand on, which leaves no NavMesh there, but a round body rests on the sides and
    /// slides through, as the Captain does.
    /// </summary>
    public static class StairwayTrace
    {
        public struct Point
        {
            /// <summary>Distance along the line from the hatch, negative behind it.</summary>
            public float Along;
            /// <summary>How high the lowest part of the body rests.</summary>
            public float Height;
        }

        /// <summary>
        /// The way from the last point on one deck to the first point on another, or null when the line doesn't join two.
        /// </summary>
        /// <param name="startHeight">Where the body comes to rest in the middle of the hatch.</param>
        /// <param name="reach">How far to look to either side of the hatch.</param>
        /// <param name="maxStep">The largest rise or drop between two points.</param>
        /// <param name="restAt">Resting height at a distance along the line, coming from a height; null when there is no room.</param>
        /// <param name="deckAt">Which deck a body resting there stands on, or 0 when it is on none.</param>
        public static List<Point> Find(float startHeight, float spacing, float reach, float maxStep,
            Func<float, float, float?> restAt, Func<float, float, int> deckAt)
        {
            int count = (int)Math.Floor(reach / spacing + 0.001f);
            var way = new List<Point> { new Point { Along = 0f, Height = startHeight } };
            int first = deckAt(0f, startHeight);

            // Back to the nearest deck.
            for (int i = 1; first == 0; i++)
            {
                if (i > count || !TryStep(way[0], -i * spacing, maxStep, restAt, out var point))
                    return null;
                way.Insert(0, point);
                first = deckAt(point.Along, point.Height);
            }

            // Then forward to the next one.
            for (int i = 1; i <= count; i++)
            {
                if (!TryStep(way[way.Count - 1], i * spacing, maxStep, restAt, out var point))
                    return null;
                way.Add(point);
                int deck = deckAt(point.Along, point.Height);
                if (deck != 0 && deck != first)
                {
                    int leaves = way.FindLastIndex(p => deckAt(p.Along, p.Height) == first);
                    way.RemoveRange(0, leaves);
                    return way;
                }
            }
            return null;
        }

        private static bool TryStep(Point from, float along, float maxStep, Func<float, float, float?> restAt, out Point to)
        {
            float? height = restAt(along, from.Height);
            to = new Point { Along = along, Height = height ?? 0f };
            return height.HasValue && Math.Abs(height.Value - from.Height) <= maxStep;
        }

        /// <summary>The resting height at a distance along a way, between its points; its ends beyond them.</summary>
        public static float HeightAt(IList<Point> way, float along)
        {
            if (along <= way[0].Along)
                return way[0].Height;
            for (int i = 1; i < way.Count; i++)
                if (along <= way[i].Along)
                {
                    float t = (along - way[i - 1].Along) / (way[i].Along - way[i - 1].Along);
                    return way[i - 1].Height + (way[i].Height - way[i - 1].Height) * t;
                }
            return way[way.Count - 1].Height;
        }
    }
}
