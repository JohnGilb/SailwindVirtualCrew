using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A ship's hull from above in her own level frame: the box a swimmer must go round.</summary>
    public struct HullBox
    {
        public float MinX, MaxX, MinZ, MaxZ;

        public HullBox(float minX, float maxX, float minZ, float maxZ)
        {
            MinX = minX;
            MaxX = maxX;
            MinZ = minZ;
            MaxZ = maxZ;
        }

        public HullBox Grown(float by) => new HullBox(MinX - by, MaxX + by, MinZ - by, MaxZ + by);

        public bool Contains(float x, float z) => x > MinX && x < MaxX && z > MinZ && z < MaxZ;
    }

    /// <summary>Which way to swim so as not to go through the ship. Level, in the ship's frame (x and z, metres).</summary>
    public static class SwimCourse
    {
        /// <summary>The nearest spot outside the box; the point itself when it is outside already.</summary>
        public static void KeepOut(HullBox box, ref float x, ref float z)
        {
            if (!box.Contains(x, z))
                return;
            float left = x - box.MinX, right = box.MaxX - x, back = z - box.MinZ, front = box.MaxZ - z;
            float least = Math.Min(Math.Min(left, right), Math.Min(back, front));
            if (least == left) x = box.MinX;
            else if (least == right) x = box.MaxX;
            else if (least == back) z = box.MinZ;
            else z = box.MaxZ;
        }

        /// <summary>
        /// Where to head for now on the way from one spot to another: the goal itself when the straight way is clear of
        /// the box, else the corner that makes the shortest way round. Both ends are taken to be outside the box.
        /// </summary>
        public static void Aim(HullBox box, float x, float z, float goalX, float goalZ, out float aimX, out float aimZ)
        {
            aimX = goalX;
            aimZ = goalZ;
            if (!Crosses(box, x, z, goalX, goalZ))
                return;
            // Corners a hair outside, so that swimming along an edge to one doesn't count as crossing.
            const float hair = 0.05f;
            var xs = new[] { box.MinX - hair, box.MaxX + hair, box.MaxX + hair, box.MinX - hair };
            var zs = new[] { box.MinZ - hair, box.MinZ - hair, box.MaxZ + hair, box.MaxZ + hair };
            // The way on from each corner to the goal: straight, or by the corners next to it.
            var rest = new double[4];
            for (int i = 0; i < 4; i++)
                rest[i] = Crosses(box, xs[i], zs[i], goalX, goalZ) ? double.MaxValue : Distance(xs[i], zs[i], goalX, goalZ);
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < 4; i++)
                    foreach (int j in new[] { (i + 1) % 4, (i + 3) % 4 })
                        if (rest[j] < double.MaxValue)
                            rest[i] = Math.Min(rest[i], Distance(xs[i], zs[i], xs[j], zs[j]) + rest[j]);

            double best = double.MaxValue;
            for (int i = 0; i < 4; i++)
            {
                double to = Distance(x, z, xs[i], zs[i]);
                // Already there: on to the next.
                if (to < 0.01 || rest[i] == double.MaxValue || Crosses(box, x, z, xs[i], zs[i]) || to + rest[i] >= best)
                    continue;
                best = to + rest[i];
                aimX = xs[i];
                aimZ = zs[i];
            }
        }

        /// <summary>Whether the straight way between two spots goes through the inside of the box.</summary>
        public static bool Crosses(HullBox box, float x0, float z0, float x1, float z1)
        {
            double from = 0.0, to = 1.0;
            return Clip(x0, x1 - x0, box.MinX, box.MaxX, ref from, ref to)
                && Clip(z0, z1 - z0, box.MinZ, box.MaxZ, ref from, ref to)
                && to - from > 1e-4;
        }

        private static bool Clip(double start, double step, double min, double max, ref double from, ref double to)
        {
            if (Math.Abs(step) < 1e-9)
                return start > min && start < max;
            double a = (min - start) / step, b = (max - start) / step;
            from = Math.Max(from, Math.Min(a, b));
            to = Math.Min(to, Math.Max(a, b));
            return from < to;
        }

        private static double Distance(double x0, double z0, double x1, double z1) =>
            Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
    }
}
