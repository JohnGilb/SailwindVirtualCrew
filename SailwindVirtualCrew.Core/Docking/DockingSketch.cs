using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// What the First Officer draws on a docking chart (docs/DockingChart.md): the shore round the way in or out, and the way
    /// itself. Saved with the chart. Places are metres from the island, x east and z north, one after the other.
    /// </summary>
    [Serializable]
    public sealed class DockingSketch
    {
        public string islandKey, islandName;
        /// <summary>The way out to sea; otherwise the way in to a berth.</summary>
        public bool outward;
        /// <summary>The middle of the sheet, and the metres it shows from bottom to top.</summary>
        public float frameX, frameZ, frameHeight;
        /// <summary>The shoreline in pieces, land to the left of each.</summary>
        public List<float[]> coast = new List<float[]>();
        /// <summary>The way, from where she was, and the places where she tacks.</summary>
        public float[] route, tacks;
        /// <summary>How she lies: at the berth on the way in, at the quay on the way out.</summary>
        public float shipX, shipZ, shipHeading;
        public float bow, stern, halfBeam;
        public float windFrom, windSpeed;

        /// <summary>The least a sheet shows from bottom to top, and the room left round the way.</summary>
        private const float LeastHeight = 160f, Room = 1.3f;
        private const int SmoothRounds = 1;
        /// <summary>So far may the wind on the sheet be off, in degrees. She plans again for as much.</summary>
        private const float WindOff = 20f;

        public static DockingSketch In(HarbourPicture harbour, DockingRoute route, float aspect)
        {
            var berth = route.Berth;
            return Draw(harbour, route.Points, route.Ship, route.Wind, false, berth.LieX, berth.LieZ, berth.LieHeading, aspect);
        }

        public static DockingSketch Out(HarbourPicture harbour, DepartureRoute route, float aspect) =>
            Draw(harbour, route.Points, route.Ship, route.Wind, true, route.Start.X, route.Start.Z, route.Start.Heading, aspect);

        private static DockingSketch Draw(HarbourPicture harbour, List<RoutePoint> points, DockingShip ship, DockingWind wind, bool outward,
            float lieX, float lieZ, float lieHeading, float aspect)
        {
            var sketch = new DockingSketch
            {
                outward = outward, shipX = lieX, shipZ = lieZ, shipHeading = lieHeading,
                bow = ship.Bow, stern = ship.Stern, halfBeam = ship.HalfBeam, windFrom = wind.From, windSpeed = wind.Speed,
            };
            var xs = points.Select(p => p.X).Concat(new[] { lieX }).ToList();
            var zs = points.Select(p => p.Z).Concat(new[] { lieZ }).ToList();
            sketch.frameX = (xs.Min() + xs.Max()) / 2f;
            sketch.frameZ = (zs.Min() + zs.Max()) / 2f;
            sketch.frameHeight = Math.Max(LeastHeight, Room * Math.Max(zs.Max() - zs.Min(), (xs.Max() - xs.Min()) / aspect));
            sketch.route = Flat(Thin(points.Select(p => new[] { p.X, p.Z }).ToList(), sketch.frameHeight / 800f));
            sketch.tacks = Flat(Tacks(points));
            float halfHeight = sketch.frameHeight / 2f, halfWidth = halfHeight * aspect;
            sketch.coast = Shore(harbour, sketch.frameX - halfWidth, sketch.frameZ - halfHeight, sketch.frameX + halfWidth, sketch.frameZ + halfHeight,
                sketch.frameHeight / 500f, sketch.frameHeight / 40f);
            return sketch;
        }

        /// <summary>
        /// Is <paramref name="other"/> the same way as this, or the rest of it? She plans again as she goes, mostly to find the way she
        /// is on already, and that needs no new drawing unless the wind on it is no longer right.
        /// </summary>
        public bool SameWayAs(DockingSketch other)
        {
            if (other == null || other.islandKey != islandKey || other.outward != outward || route == null || other.route == null || other.route.Length < 2) return false;
            if (Math.Abs(DockingHelm.Delta(windFrom, other.windFrom)) > WindOff) return false;
            float near = Math.Max(10f, frameHeight * 0.03f);
            if (!outward && (Math.Abs(shipX - other.shipX) > near / 2f || Math.Abs(shipZ - other.shipZ) > near / 2f)) return false;
            for (int i = 0; i + 1 < other.route.Length; i += 2)
                if (Off(route, other.route[i], other.route[i + 1]) > near) return false;
            // Both end in the same place, or one stops short of where the other goes.
            return Off(other.route, route[route.Length - 2], route[route.Length - 1]) <= 2f * near;
        }

        private static float Off(float[] line, float x, float z)
        {
            float best = float.MaxValue;
            if (line.Length == 2) return Distance(line[0], line[1], line[0], line[1], x, z);
            for (int i = 0; i + 3 < line.Length; i += 2) best = Math.Min(best, Distance(line[i], line[i + 1], line[i + 2], line[i + 3], x, z));
            return best;
        }

        // From a spot to the nearest of a stretch.
        private static float Distance(float ax, float az, float bx, float bz, float x, float z)
        {
            float dx = bx - ax, dz = bz - az, length = dx * dx + dz * dz;
            float t = length <= 0f ? 0f : Math.Max(0f, Math.Min(1f, ((x - ax) * dx + (z - az) * dz) / length));
            float ox = ax + dx * t - x, oz = az + dz * t - z;
            return (float)Math.Sqrt(ox * ox + oz * oz);
        }

        // A tack is a run of points: its middle.
        private static List<float[]> Tacks(List<RoutePoint> points)
        {
            var tacks = new List<float[]>();
            for (int i = 0; i < points.Count; i++)
            {
                if (!points[i].Tack) continue;
                int from = i;
                while (i + 1 < points.Count && points[i + 1].Tack) i++;
                var middle = points[(from + i) / 2];
                tacks.Add(new[] { middle.X, middle.Z });
            }
            return tacks;
        }

        private static float[] Flat(List<float[]> points) => points.SelectMany(p => p).Select(v => (float)Math.Round(v, 1)).ToArray();

        // ------------------------------------------------------------------ the shore

        /// <summary>
        /// The edge of the land within a frame, in lines with the land to their left; one that closes ends where it began.
        /// Corners closer to the line than <paramref name="detail"/> are left out, and islets less than <paramref name="least"/> round.
        /// </summary>
        public static List<float[]> Shore(HarbourPicture harbour, float x0, float z0, float x1, float z1, float detail, float least)
        {
            var lines = new List<float[]>();
            if (harbour == null) return lines;
            int i0 = Cell(x0, harbour.X0, harbour.Cell, harbour.Width) - 1, i1 = Cell(x1, harbour.X0, harbour.Cell, harbour.Width);
            int j0 = Cell(z0, harbour.Z0, harbour.Cell, harbour.Height) - 1, j1 = Cell(z1, harbour.Z0, harbour.Cell, harbour.Height);
            // Between the middles of four neighbouring cells, from the middle of one side to that of another. In half cells.
            var next = new Dictionary<long, long>();
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    int which = (Land(harbour, i, j) ? 1 : 0) | (Land(harbour, i + 1, j) ? 2 : 0) | (Land(harbour, i + 1, j + 1) ? 4 : 0) | (Land(harbour, i, j + 1) ? 8 : 0);
                    if (which == 0 || which == 15) continue;
                    long s = Key(2 * i + 1, 2 * j), e = Key(2 * i + 2, 2 * j + 1), n = Key(2 * i + 1, 2 * j + 2), w = Key(2 * i, 2 * j + 1);
                    switch (which)
                    {
                        case 1: next[s] = w; break;
                        case 2: next[e] = s; break;
                        case 4: next[n] = e; break;
                        case 8: next[w] = n; break;
                        case 3: next[e] = w; break;
                        case 6: next[n] = s; break;
                        case 12: next[w] = e; break;
                        case 9: next[s] = n; break;
                        case 14: next[w] = s; break;
                        case 13: next[s] = e; break;
                        case 11: next[e] = n; break;
                        case 7: next[n] = w; break;
                        case 5: next[s] = w; next[n] = e; break;
                        case 10: next[e] = s; next[w] = n; break;
                    }
                }
            // First those that come in over the edge of the frame, then those that close.
            var led = new HashSet<long>(next.Values);
            foreach (long start in next.Keys.Where(k => !led.Contains(k)).ToList()) Follow(start);
            while (next.Count > 0) Follow(next.Keys.First());
            return lines;

            void Follow(long start)
            {
                var line = new List<float[]> { Place(harbour, start) };
                for (long at = start; next.TryGetValue(at, out long to); at = to)
                {
                    next.Remove(at);
                    line.Add(Place(harbour, to));
                }
                float round = 0f;
                for (int k = 1; k < line.Count; k++) round += Length(line[k - 1], line[k]);
                if (round < least) return;
                line = Thin(line, Math.Max(detail, harbour.Cell * 0.7f));
                for (int k = 0; k < SmoothRounds; k++) line = Smooth(line);
                lines.Add(Flat(line));
            }
        }

        private static int Cell(float at, float origin, float size, int count) => Math.Max(0, Math.Min(count - 1, (int)Math.Floor((at - origin) / size)));

        private static bool Land(HarbourPicture h, int i, int j) =>
            i >= 0 && j >= 0 && i < h.Width && j < h.Height && h.Cells[j * h.Width + i] == HarbourGround.Land;

        private static long Key(int x, int z) => ((long)(x + 4) << 32) | (uint)(z + 4);

        private static float[] Place(HarbourPicture h, long key) => new[]
        {
            h.X0 + h.Cell * (((int)(key >> 32) - 4) / 2f + 0.5f),
            h.Z0 + h.Cell * (((int)(key & 0xffffffff) - 4) / 2f + 0.5f),
        };

        private static float Length(float[] a, float[] b) => (float)Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));

        /// <summary>Leaves out the points that lie within <paramref name="detail"/> of the line without them (Douglas-Peucker). Keeps the ends.</summary>
        private static List<float[]> Thin(List<float[]> line, float detail)
        {
            if (line.Count < 3) return line;
            var keep = new bool[line.Count];
            keep[0] = keep[line.Count - 1] = true;
            var spans = new Stack<int[]>();
            spans.Push(new[] { 0, line.Count - 1 });
            while (spans.Count > 0)
            {
                var span = spans.Pop();
                float worst = detail;
                int at = -1;
                for (int i = span[0] + 1; i < span[1]; i++)
                {
                    float off = Distance(line[span[0]][0], line[span[0]][1], line[span[1]][0], line[span[1]][1], line[i][0], line[i][1]);
                    if (off <= worst) continue;
                    worst = off;
                    at = i;
                }
                if (at < 0) continue;
                keep[at] = true;
                spans.Push(new[] { span[0], at });
                spans.Push(new[] { at, span[1] });
            }
            return line.Where((p, i) => keep[i]).ToList();
        }

        /// <summary>Cuts the corners, as a hand would (Chaikin).</summary>
        private static List<float[]> Smooth(List<float[]> line)
        {
            if (line.Count < 3) return line;
            bool closed = Length(line[0], line[line.Count - 1]) < 0.01f;
            var smooth = new List<float[]>();
            if (!closed) smooth.Add(line[0]);
            for (int i = 0; i + 1 < line.Count; i++)
            {
                if (closed || i > 0) smooth.Add(Between(line[i], line[i + 1], 0.25f));
                if (closed || i + 2 < line.Count) smooth.Add(Between(line[i], line[i + 1], 0.75f));
            }
            smooth.Add(closed ? smooth[0] : line[line.Count - 1]);
            return smooth;
        }

        private static float[] Between(float[] a, float[] b, float t) => new[] { a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t };
    }
}
