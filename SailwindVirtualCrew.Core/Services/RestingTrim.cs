using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How a vessel lies at rest in flat water (docs/NavigatorMaps.md 12.4), worked out rather than measured. The game
    /// floats a hull on force points (Crest's BoatProbes): each pushes straight up by
    /// 1000 x g x its depth x its share of the weights x the boat's force multiplier, and nothing when dry. That is a
    /// spring per point, so at rest the points' lift equals the mass and their moments about the centre of mass cancel;
    /// g cancels out. The rest attitude is the lowest of the potential energy (over the mass)
    ///   E(n, d) = n.c - d + 1/2 sum k_i max(0, d - n.p_i)^2
    /// with n the sky's direction and d the water's height along it, both in the hull's frame.
    /// Vectors are x, y (up), z in metres in one hull-fixed frame.
    /// </summary>
    public sealed class RestingTrim
    {
        private const double WaterDensity = 1000.0;
        /// <summary>The sky's direction is never taken further than this from the hull's up (about 53 degrees).</summary>
        private const double MinUp = 0.6;

        /// <summary>The sky's direction in the hull's frame: (0, 1, 0) on an even keel.</summary>
        public float UpX { get; private set; }
        public float UpY { get; private set; }
        public float UpZ { get; private set; }
        /// <summary>The still water's height along the sky's direction, from the frame's origin.</summary>
        public float Waterline { get; private set; }

        /// <summary>How deep a hull point lies in still water; negative above it.</summary>
        public float Depth(float x, float y, float z) => Waterline - (UpX * x + UpY * y + UpZ * z);

        /// <summary>The lean from an even keel, degrees (heel and trim together).</summary>
        public float LeanDegrees => (float)(Math.Acos(Math.Min(1.0, UpY)) * 180.0 / Math.PI);

        /// <summary>
        /// Solves the rest state: <paramref name="points"/> are x, y, z, weight per force point,
        /// <paramref name="centreOfMass"/> x, y, z. Null when nothing floats it or it has no steady attitude near upright.
        /// </summary>
        public static RestingTrim Solve(float mass, float[] centreOfMass, IEnumerable<float[]> points, float forceMultiplier)
        {
            if (points == null || centreOfMass == null || centreOfMass.Length < 3 || !(mass > 0f) || !(forceMultiplier > 0f))
                return null;
            var p = points.Where(q => q != null && q.Length >= 4 && q[3] > 0f).Select(q => q.Select(v => (double)v).ToArray()).ToList();
            double total = p.Sum(q => q[3]);
            if (p.Count == 0 || !(total > 0.0))
                return null;
            // Lift per metre of depth, over the weight.
            var k = p.Select(q => WaterDensity * forceMultiplier * q[3] / total / mass).ToArray();
            var c = centreOfMass.Select(v => (double)v).ToArray();

            var at = new[] { 0.0, 0.0, LevelWaterline(p, k) };
            double energy = Energy(p, k, c, at);
            double damping = 1e-6;
            for (int step = 0; step < 500; step++)
            {
                var g = Gradient(p, k, c, at);
                if (Math.Sqrt(g[0] * g[0] + g[1] * g[1] + g[2] * g[2]) < 1e-7)
                    return new RestingTrim { UpX = (float)at[0], UpY = (float)Up(at), UpZ = (float)at[1], Waterline = (float)at[2] };
                var h = new double[3, 3];
                for (int j = 0; j < 3; j++)
                {
                    const double e = 1e-6;
                    var a = (double[])at.Clone(); a[j] += e;
                    var b = (double[])at.Clone(); b[j] -= e;
                    var ga = Gradient(p, k, c, a);
                    var gb = Gradient(p, k, c, b);
                    for (int i = 0; i < 3; i++) h[i, j] = (ga[i] - gb[i]) / (2 * e);
                }
                // Newton, damped until the energy falls (Levenberg).
                bool moved = false;
                for (int tries = 0; tries < 40 && !moved; tries++)
                {
                    var d = Newton(h, g, damping);
                    var next = d == null ? null : new[] { at[0] + d[0], at[1] + d[1], at[2] + d[2] };
                    if (next != null && next[0] * next[0] + next[1] * next[1] < 1.0 - MinUp * MinUp)
                    {
                        double there = Energy(p, k, c, next);
                        if (there <= energy + 1e-13)
                        {
                            at = next;
                            energy = there;
                            damping = Math.Max(1e-9, damping * 0.1);
                            moved = true;
                            break;
                        }
                    }
                    damping *= 10.0;
                }
                if (!moved)
                    return null;
            }
            return null;
        }

        /// <summary>
        /// How hard the hull stands up to heel: the righting moment, N·m, over the sine of the heel, taken at
        /// <paramref name="degrees"/> to either side and averaged, the waterline settling at each. Trim is held level. 0 when nothing floats it.
        /// </summary>
        public static float RightingStiffness(float mass, float[] centreOfMass, IEnumerable<float[]> points, float forceMultiplier, float degrees = 12f)
        {
            if (points == null || centreOfMass == null || centreOfMass.Length < 3 || !(mass > 0f) || !(forceMultiplier > 0f))
                return 0f;
            var p = points.Where(q => q != null && q.Length >= 4 && q[3] > 0f).Select(q => q.Select(v => (double)v).ToArray()).ToList();
            double total = p.Sum(q => q[3]);
            if (p.Count == 0 || !(total > 0.0))
                return 0f;
            var k = p.Select(q => WaterDensity * forceMultiplier * q[3] / total / mass).ToArray();
            var c = centreOfMass.Select(v => (double)v).ToArray();

            // Energy over the weight with the sky this far over to the hull's starboard, at the waterline that floats her.
            double Heeled(double angle)
            {
                double sx = Math.Sin(angle), up = Math.Cos(angle), lo = -100.0, hi = 100.0;
                for (int i = 0; i < 100; i++)
                {
                    double mid = (lo + hi) / 2, lift = 0;
                    for (int j = 0; j < p.Count; j++) lift += k[j] * Math.Max(0.0, mid - (sx * p[j][0] + up * p[j][1]));
                    if (lift < 1.0) lo = mid; else hi = mid;
                }
                return Energy(p, k, c, new[] { sx, 0.0, (lo + hi) / 2 });
            }
            double a = degrees * Math.PI / 180.0, h = 1e-3;
            double plus = (Heeled(a + h) - Heeled(a - h)) / (2 * h), minus = (Heeled(-a + h) - Heeled(-a - h)) / (2 * h);
            const double G = 9.81;
            return (float)Math.Max(0.0, mass * G * (plus - minus) / (2 * Math.Sin(a)));
        }

        // On an even keel: the lift grows with the water's height, so the height that carries the weight is found by halving.
        private static double LevelWaterline(List<double[]> p, double[] k)
        {
            double lo = p.Min(q => q[1]), hi = p.Max(q => q[1]) + 1.0 / k.Sum();
            for (int i = 0; i < 80; i++)
            {
                double mid = (lo + hi) / 2, lift = 0;
                for (int j = 0; j < p.Count; j++) lift += k[j] * Math.Max(0.0, mid - p[j][1]);
                if (lift < 1.0) lo = mid; else hi = mid;
            }
            return (lo + hi) / 2;
        }

        // at: the sky's x and z in the hull's frame, then the waterline.
        private static double Up(double[] at) => Math.Sqrt(Math.Max(1e-12, 1.0 - at[0] * at[0] - at[1] * at[1]));

        private static double Energy(List<double[]> p, double[] k, double[] c, double[] at)
        {
            double up = Up(at), e = at[0] * c[0] + up * c[1] + at[1] * c[2] - at[2];
            for (int i = 0; i < p.Count; i++)
            {
                double depth = at[2] - (at[0] * p[i][0] + up * p[i][1] + at[1] * p[i][2]);
                if (depth > 0) e += 0.5 * k[i] * depth * depth;
            }
            return e;
        }

        private static double[] Gradient(List<double[]> p, double[] k, double[] c, double[] at)
        {
            double up = Up(at), sx = at[0] / up, sz = at[1] / up;
            var g = new[] { c[0] - sx * c[1], c[2] - sz * c[1], -1.0 };
            for (int i = 0; i < p.Count; i++)
            {
                double depth = at[2] - (at[0] * p[i][0] + up * p[i][1] + at[1] * p[i][2]);
                if (depth <= 0) continue;
                double lift = k[i] * depth;
                g[0] -= lift * (p[i][0] - sx * p[i][1]);
                g[1] -= lift * (p[i][2] - sz * p[i][1]);
                g[2] += lift;
            }
            return g;
        }

        // -(H + damping I)^-1 g; null unless that goes downhill.
        private static double[] Newton(double[,] h, double[] g, double damping)
        {
            double a = h[0, 0] + damping, b = (h[0, 1] + h[1, 0]) / 2, c = (h[0, 2] + h[2, 0]) / 2;
            double d = h[1, 1] + damping, e = (h[1, 2] + h[2, 1]) / 2, f = h[2, 2] + damping;
            double A = d * f - e * e, B = c * e - b * f, C = b * e - c * d;
            double det = a * A + b * B + c * C;
            if (Math.Abs(det) < 1e-300) return null;
            double D = a * f - c * c, E = b * c - a * e, F = a * d - b * b;
            var s = new[]
            {
                -(A * g[0] + B * g[1] + C * g[2]) / det,
                -(B * g[0] + D * g[1] + E * g[2]) / det,
                -(C * g[0] + E * g[1] + F * g[2]) / det,
            };
            return s[0] * g[0] + s[1] * g[1] + s[2] * g[2] < 0 ? s : null;
        }
    }
}
