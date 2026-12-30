using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Finds where two patches of a NavMesh lie side by side with only a narrow gap between them: the seam between a pier
    /// and a platform, say, which anyone would step over but which cuts the NavMesh in two (Dragon Cliffs' east dock). The
    /// caller checks nothing stands in the way and links them. Works on the triangles alone, so it can run off the main thread.
    /// </summary>
    public static class NavMeshGaps
    {
        /// <summary>
        /// The widest step from the edge of one patch to the next (m). The NavMesh stops an agent's radius (0.3 m), and up to
        /// a voxel (0.1 m), short of each side of a gap, so this is an opening of about 0.4 m.
        /// </summary>
        public const float MaxStep = 1.15f;

        /// <summary>How much higher or lower the other side may be (m).</summary>
        public const float MaxRise = 0.3f;

        // Along a seam, one crossing about this often, and no more than this many between the same two patches.
        private const float CrossingSpacing = 2f;
        private const int MaxCrossingsPerPair = 8;
        // Crossings are looked for this far apart along the edges.
        private const float SampleSpacing = 0.5f;
        // Vertices this close are the same one.
        private const float Weld = 0.01f;
        // Edges meeting across a NavMesh tile's border: this nearly in line, overlapping by at least this much.
        private const float SeamTolerance = 0.02f;
        // As the bake's agentClimb: tiles join across a step this high.
        private const float SeamClimb = 0.5f;
        private const float GridCell = 2f;

        /// <summary>A way over a gap, from the edge of one patch to the edge of another.</summary>
        public struct Crossing
        {
            public float Ax, Ay, Az, Bx, By, Bz;
            /// <summary>The patches it joins (as numbered by <see cref="Patches"/>), the lower first.</summary>
            public int PatchA, PatchB;
            /// <summary>Level distance across.</summary>
            public float Width;
        }

        private struct Edge
        {
            public float Ax, Ay, Az, Bx, By, Bz;
            public int Triangle;
        }

        /// <summary>
        /// The patch each triangle belongs to: a number shared by every triangle that can be walked to from it.
        /// <paramref name="vertices"/> are x, y, z in turn; <paramref name="triangles"/> three vertex numbers each.
        /// </summary>
        public static int[] Patches(float[] vertices, int[] triangles)
        {
            var edges = BorderEdges(vertices, triangles, out var parent);
            JoinTiles(edges, BuildGrid(edges), parent);
            return Roots(parent);
        }

        /// <summary>
        /// The crossings between patches no more than <paramref name="maxStep"/> apart and <paramref name="maxRise"/> up or
        /// down, the narrowest first, spaced out along each seam.
        /// </summary>
        public static List<Crossing> Find(float[] vertices, int[] triangles, float maxStep = MaxStep, float maxRise = MaxRise)
        {
            var edges = BorderEdges(vertices, triangles, out var parent);
            var grid = BuildGrid(edges);
            JoinTiles(edges, grid, parent);
            var patch = Roots(parent);

            var candidates = new List<Crossing>();
            var nearest = new Dictionary<int, Crossing>();
            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                int from = patch[e.Triangle];
                float length = Length(e.Bx - e.Ax, e.Bz - e.Az);
                int samples = Math.Max(1, (int)Math.Ceiling(length / SampleSpacing));
                for (int s = 0; s <= samples; s++)
                {
                    float t = (float)s / samples;
                    float x = e.Ax + (e.Bx - e.Ax) * t, y = e.Ay + (e.By - e.Ay) * t, z = e.Az + (e.Bz - e.Az) * t;
                    nearest.Clear();
                    foreach (int j in Near(grid, x - maxStep, z - maxStep, x + maxStep, z + maxStep))
                    {
                        int to = patch[edges[j].Triangle];
                        // Each pair is looked at from both sides; the lower-numbered patch keeps the crossing.
                        if (to == from)
                            continue;
                        ClosestOn(edges[j], x, z, out float bx, out float by, out float bz);
                        float width = Length(bx - x, bz - z);
                        if (width > maxStep || Math.Abs(by - y) > maxRise || nearest.TryGetValue(to, out var had) && had.Width <= width)
                            continue;
                        nearest[to] = from < to
                            ? new Crossing { Ax = x, Ay = y, Az = z, Bx = bx, By = by, Bz = bz, PatchA = from, PatchB = to, Width = width }
                            : new Crossing { Ax = bx, Ay = by, Az = bz, Bx = x, By = y, Bz = z, PatchA = to, PatchB = from, Width = width };
                    }
                    candidates.AddRange(nearest.Values);
                }
            }

            candidates.Sort((a, b) => a.Width.CompareTo(b.Width));
            return candidates;
        }

        /// <summary>
        /// Goes through <paramref name="candidates"/> narrowest first and keeps those <paramref name="isClear"/> allows, spaced
        /// out along each seam. A blocked one doesn't use up its stretch of the seam, so the next one along is tried.
        /// </summary>
        public static List<Crossing> Choose(List<Crossing> candidates, Func<Crossing, bool> isClear)
        {
            var kept = new List<Crossing>();
            var byPair = new Dictionary<long, List<Crossing>>();
            foreach (var c in candidates)
            {
                long key = ((long)c.PatchA << 32) | (uint)c.PatchB;
                if (!byPair.TryGetValue(key, out var pair))
                    byPair[key] = pair = new List<Crossing>();
                if (pair.Count >= MaxCrossingsPerPair || pair.Exists(k => Length(k.Ax - c.Ax, k.Az - c.Az) < CrossingSpacing))
                    continue;
                if (!isClear(c))
                    continue;
                pair.Add(c);
                kept.Add(c);
            }
            return kept;
        }

        // ------------------------------------------------------------------ patches

        // The edges with a triangle on one side only; triangles sharing a whole edge are joined in parent.
        private static List<Edge> BorderEdges(float[] v, int[] triangles, out int[] parent)
        {
            int count = triangles.Length / 3;
            parent = new int[count];
            for (int i = 0; i < count; i++)
                parent[i] = i;

            var welded = new Dictionary<(int, int, int), int>();
            var id = new int[v.Length / 3];
            for (int i = 0; i < id.Length; i++)
            {
                var key = (Round(v[i * 3]), Round(v[i * 3 + 1]), Round(v[i * 3 + 2]));
                if (!welded.TryGetValue(key, out id[i]))
                    welded[key] = id[i] = i;
            }

            var first = new Dictionary<long, int>();
            var shared = new HashSet<long>();
            for (int t = 0; t < count; t++)
                for (int k = 0; k < 3; k++)
                {
                    int a = id[triangles[t * 3 + k]], b = id[triangles[t * 3 + (k + 1) % 3]];
                    if (a == b)
                        continue;
                    long key = EdgeKey(a, b);
                    if (first.TryGetValue(key, out int other))
                    {
                        Union(parent, t, other);
                        shared.Add(key);
                    }
                    else
                    {
                        first[key] = t;
                    }
                }

            var edges = new List<Edge>();
            foreach (var pair in first)
            {
                if (shared.Contains(pair.Key))
                    continue;
                int a = (int)(pair.Key >> 32) * 3, b = (int)(pair.Key & 0xffffffff) * 3;
                edges.Add(new Edge { Ax = v[a], Ay = v[a + 1], Az = v[a + 2], Bx = v[b], By = v[b + 1], Bz = v[b + 2], Triangle = pair.Value });
            }
            return edges;
        }

        // The NavMesh is built in tiles that don't share vertices: across a tile's border, edges lie along each other.
        private static void JoinTiles(List<Edge> edges, Dictionary<(int, int), List<int>> grid, int[] parent)
        {
            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                foreach (int j in Near(grid, Math.Min(e.Ax, e.Bx) - SeamTolerance, Math.Min(e.Az, e.Bz) - SeamTolerance,
                    Math.Max(e.Ax, e.Bx) + SeamTolerance, Math.Max(e.Az, e.Bz) + SeamTolerance))
                    if (j > i && AreJoined(e, edges[j]))
                        Union(parent, e.Triangle, edges[j].Triangle);
            }
        }

        private static bool AreJoined(Edge e, Edge o)
        {
            float dx = e.Bx - e.Ax, dz = e.Bz - e.Az;
            float length = Length(dx, dz);
            if (length < SeamTolerance)
                return false;
            dx /= length;
            dz /= length;
            if (Math.Abs((o.Ax - e.Ax) * dz - (o.Az - e.Az) * dx) > SeamTolerance || Math.Abs((o.Bx - e.Ax) * dz - (o.Bz - e.Az) * dx) > SeamTolerance)
                return false;
            float s0 = (o.Ax - e.Ax) * dx + (o.Az - e.Az) * dz, s1 = (o.Bx - e.Ax) * dx + (o.Bz - e.Az) * dz;
            float from = Math.Max(0f, Math.Min(s0, s1)), to = Math.Min(length, Math.Max(s0, s1));
            if (to - from < SeamTolerance)
                return false;
            float middle = (from + to) / 2f;
            float y = e.Ay + (e.By - e.Ay) * middle / length;
            float otherY = o.Ay + (o.By - o.Ay) * (middle - s0) / (s1 - s0);
            return Math.Abs(y - otherY) <= SeamClimb;
        }

        // ------------------------------------------------------------------ helpers

        private static Dictionary<(int, int), List<int>> BuildGrid(List<Edge> edges)
        {
            var grid = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                for (int x = Cell(Math.Min(e.Ax, e.Bx)); x <= Cell(Math.Max(e.Ax, e.Bx)); x++)
                    for (int z = Cell(Math.Min(e.Az, e.Bz)); z <= Cell(Math.Max(e.Az, e.Bz)); z++)
                    {
                        if (!grid.TryGetValue((x, z), out var list))
                            grid[(x, z)] = list = new List<int>();
                        list.Add(i);
                    }
            }
            return grid;
        }

        // The edges in the cells an area touches; one that spans several may come more than once.
        private static IEnumerable<int> Near(Dictionary<(int, int), List<int>> grid, float x0, float z0, float x1, float z1)
        {
            for (int x = Cell(x0); x <= Cell(x1); x++)
                for (int z = Cell(z0); z <= Cell(z1); z++)
                    if (grid.TryGetValue((x, z), out var list))
                        foreach (int i in list)
                            yield return i;
        }

        private static void ClosestOn(Edge e, float x, float z, out float cx, out float cy, out float cz)
        {
            float dx = e.Bx - e.Ax, dz = e.Bz - e.Az;
            float square = dx * dx + dz * dz;
            float t = square < 1e-8f ? 0f : Math.Max(0f, Math.Min(1f, ((x - e.Ax) * dx + (z - e.Az) * dz) / square));
            cx = e.Ax + dx * t;
            cy = e.Ay + (e.By - e.Ay) * t;
            cz = e.Az + dz * t;
        }

        private static int Cell(float v) => (int)Math.Floor(v / GridCell);
        private static int Round(float v) => (int)Math.Round(v / Weld);
        private static float Length(float x, float z) => (float)Math.Sqrt(x * x + z * z);
        private static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        private static int Root(int[] parent, int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }

        private static void Union(int[] parent, int a, int b)
        {
            a = Root(parent, a);
            b = Root(parent, b);
            if (a != b)
                parent[Math.Max(a, b)] = Math.Min(a, b);
        }

        private static int[] Roots(int[] parent)
        {
            var roots = new int[parent.Length];
            for (int i = 0; i < roots.Length; i++)
                roots[i] = Root(parent, i);
            return roots;
        }
    }
}
