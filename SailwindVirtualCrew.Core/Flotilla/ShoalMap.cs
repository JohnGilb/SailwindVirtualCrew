using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>The ground of one landmass, read coarsely: metres of water at low tide over the highest point of each cell.</summary>
    public sealed class SeaGrid
    {
        /// <summary>The corner of the first cell; x east, z north (metres).</summary>
        public double X0, Z0;
        public float Cell = 25f;
        public int Nx, Nz;
        /// <summary>Row by row to the north; infinite where there is no ground.</summary>
        public float[] Depth;

        public float At(double x, double z)
        {
            int i = (int)Math.Floor((x - X0) / Cell), j = (int)Math.Floor((z - Z0) / Cell);
            return i < 0 || j < 0 || i >= Nx || j >= Nz ? float.PositiveInfinity : Depth[j * Nx + i];
        }
    }

    /// <summary>A place on the sea, metres east and north.</summary>
    public struct SeaPoint
    {
        public double X, Z;

        public SeaPoint(double x, double z)
        {
            X = x;
            Z = z;
        }

        public double To(SeaPoint other) => Math.Sqrt((other.X - X) * (other.X - X) + (other.Z - Z) * (other.Z - Z));
    }

    /// <summary>
    /// Where a ship of one draught can't go (docs/Flotilla.md, Safety): how far any place is from water too shallow for her, and
    /// whether a line keeps clear of it. Made for one planning; all of the world's land fits.
    /// </summary>
    public sealed class ShoalMap
    {
        /// <summary>Distances are right up to this far off a landmass; beyond it they are no less than this.</summary>
        public const double Reach = 400;

        private sealed class Piece
        {
            internal double X0, Z0, X1, Z1; // the shoals' own box
            internal double Px, Pz;         // the corner of the first cell kept
            internal float Cell;
            internal int Nx, Nz;
            internal float[] Off;           // cells to the nearest shoal
            internal List<SeaPoint> Hull;
        }

        private readonly List<Piece> _pieces = new List<Piece>();
        private readonly IList<SeaGrid> _grids;

        /// <param name="need">The water she needs (metres).</param>
        public ShoalMap(IList<SeaGrid> grids, float need)
        {
            _grids = grids;
            Need = need;
            foreach (var g in grids)
            {
                var piece = Make(g, need);
                if (piece != null)
                    _pieces.Add(piece);
            }
        }

        public float Need { get; }
        public int Count => _pieces.Count;

        private static Piece Make(SeaGrid g, float need)
        {
            int i0 = int.MaxValue, i1 = -1, j0 = int.MaxValue, j1 = -1;
            for (int j = 0; j < g.Nz; j++)
                for (int i = 0; i < g.Nx; i++)
                    if (g.Depth[j * g.Nx + i] < need)
                    {
                        i0 = Math.Min(i0, i);
                        i1 = Math.Max(i1, i);
                        j0 = Math.Min(j0, j);
                        j1 = Math.Max(j1, j);
                    }
            if (i1 < 0)
                return null;
            int pad = (int)Math.Ceiling(Reach / g.Cell);
            var p = new Piece
            {
                Cell = g.Cell, Nx = i1 - i0 + 1 + 2 * pad, Nz = j1 - j0 + 1 + 2 * pad,
                X0 = g.X0 + i0 * g.Cell, X1 = g.X0 + (i1 + 1) * g.Cell, Z0 = g.Z0 + j0 * g.Cell, Z1 = g.Z0 + (j1 + 1) * g.Cell,
            };
            p.Px = p.X0 - pad * g.Cell;
            p.Pz = p.Z0 - pad * g.Cell;
            p.Off = new float[p.Nx * p.Nz];
            var corners = new List<SeaPoint>();
            for (int j = 0; j < p.Nz; j++)
            {
                int first = -1, last = -1;
                for (int i = 0; i < p.Nx; i++)
                {
                    int gi = i + i0 - pad, gj = j + j0 - pad;
                    bool shoal = gi >= 0 && gj >= 0 && gi < g.Nx && gj < g.Nz && g.Depth[gj * g.Nx + gi] < need;
                    p.Off[j * p.Nx + i] = shoal ? 0f : 1e6f;
                    if (!shoal)
                        continue;
                    if (first < 0)
                        first = i;
                    last = i;
                }
                if (first < 0)
                    continue;
                for (int up = 0; up < 2; up++)
                {
                    corners.Add(new SeaPoint(p.Px + first * p.Cell, p.Pz + (j + up) * p.Cell));
                    corners.Add(new SeaPoint(p.Px + (last + 1) * p.Cell, p.Pz + (j + up) * p.Cell));
                }
            }
            Spread(p);
            p.Hull = Around(corners);
            return p;
        }

        // Two passes over the cells give each its distance, to within a few parts in a hundred.
        private static void Spread(Piece p)
        {
            const float Side = 1f, Slant = 1.4142f;
            int nx = p.Nx, nz = p.Nz;
            var d = p.Off;
            for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    int k = j * nx + i;
                    float v = d[k];
                    if (i > 0) v = Math.Min(v, d[k - 1] + Side);
                    if (j > 0)
                    {
                        v = Math.Min(v, d[k - nx] + Side);
                        if (i > 0) v = Math.Min(v, d[k - nx - 1] + Slant);
                        if (i < nx - 1) v = Math.Min(v, d[k - nx + 1] + Slant);
                    }
                    d[k] = v;
                }
            for (int j = nz - 1; j >= 0; j--)
                for (int i = nx - 1; i >= 0; i--)
                {
                    int k = j * nx + i;
                    float v = d[k];
                    if (i < nx - 1) v = Math.Min(v, d[k + 1] + Side);
                    if (j < nz - 1)
                    {
                        v = Math.Min(v, d[k + nx] + Side);
                        if (i > 0) v = Math.Min(v, d[k + nx - 1] + Slant);
                        if (i < nx - 1) v = Math.Min(v, d[k + nx + 1] + Slant);
                    }
                    d[k] = v;
                }
        }

        // The convex outline, anticlockwise.
        private static List<SeaPoint> Around(List<SeaPoint> all)
        {
            all.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Z.CompareTo(b.Z));
            var hull = new List<SeaPoint>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int n = 0; n < all.Count; n++)
                {
                    var q = all[pass == 0 ? n : all.Count - 1 - n];
                    while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], q) <= 0)
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(q);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull;
        }

        private static double Cross(SeaPoint a, SeaPoint b, SeaPoint c) => (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);

        /// <summary>Metres of water at low tide; infinite where no ground was read.</summary>
        public float Depth(double x, double z)
        {
            float depth = float.PositiveInfinity;
            foreach (var g in _grids)
                depth = Math.Min(depth, g.At(x, z));
            return depth;
        }

        /// <summary>Metres to the nearest water too shallow for her, and 0 in it. Never too much, and right within <see cref="Reach"/>.</summary>
        public double Clear(double x, double z)
        {
            double clear = 1e9;
            foreach (var p in _pieces)
            {
                double dx = Math.Max(0, Math.Max(p.X0 - x, x - p.X1)), dz = Math.Max(0, Math.Max(p.Z0 - z, z - p.Z1));
                double box = dx == 0 ? dz : dz == 0 ? dx : Math.Sqrt(dx * dx + dz * dz);
                if (box >= clear)
                    continue;
                int i = (int)Math.Floor((x - p.Px) / p.Cell), j = (int)Math.Floor((z - p.Pz) / p.Cell);
                if (i >= 0 && j >= 0 && i < p.Nx && j < p.Nz)
                    box = Math.Max(0, (p.Off[j * p.Nx + i] - 0.5) * p.Cell);
                clear = Math.Min(clear, box);
            }
            return clear;
        }

        /// <summary>The least <see cref="Clear"/> on a line, as far as it matters: 0 as soon as it is less than asked.</summary>
        /// <param name="berth">Metres to keep off, by how far along the line it is.</param>
        public double LineClear(SeaPoint a, SeaPoint b, Func<double, double> berth)
        {
            double length = a.To(b), least = double.MaxValue;
            for (double t = 0; ;)
            {
                double s = length < 1e-6 ? 0 : t / length, ask = berth(t);
                double clear = Clear(a.X + (b.X - a.X) * s, a.Z + (b.Z - a.Z) * s);
                if (clear < ask)
                    return 0;
                least = Math.Min(least, clear);
                if (t >= length)
                    return least;
                t = Math.Min(length, t + Math.Max(12.5, clear - Math.Max(ask, 200)));
            }
        }

        /// <summary>Inside the outline of some landmass: among its shoals, or in a bay or lagoon of it.</summary>
        /// <param name="margin">Or this near it (metres).</param>
        public bool Among(double x, double z, double margin = 0)
        {
            var at = new SeaPoint(x, z);
            foreach (var p in _pieces)
            {
                if (x < p.X0 - margin || x > p.X1 + margin || z < p.Z0 - margin || z > p.Z1 + margin)
                    continue;
                bool inside = true;
                for (int i = 0, n = p.Hull.Count; inside && i < n; i++)
                    inside = Cross(p.Hull[i], p.Hull[(i + 1) % n], at) >= -margin * p.Hull[i].To(p.Hull[(i + 1) % n]);
                if (inside)
                    return true;
            }
            return false;
        }

        /// <summary>The corners of a way round each landmass, a berth off its outline.</summary>
        internal void Corners(double berth, List<SeaPoint> into)
        {
            const int Sides = 16;
            var reach = new double[Sides];
            foreach (var p in _pieces)
            {
                for (int k = 0; k < Sides; k++)
                {
                    double c = Math.Cos(2 * Math.PI * k / Sides), s = Math.Sin(2 * Math.PI * k / Sides), far = double.MinValue;
                    foreach (var h in p.Hull)
                        far = Math.Max(far, h.X * c + h.Z * s);
                    reach[k] = far + berth;
                }
                double sin = Math.Sin(2 * Math.PI / Sides), cos = Math.Cos(2 * Math.PI / Sides);
                for (int k = 0; k < Sides; k++)
                {
                    // Where this side meets the next.
                    double c = Math.Cos(2 * Math.PI * k / Sides), s = Math.Sin(2 * Math.PI * k / Sides);
                    double along = (reach[(k + 1) % Sides] - reach[k] * cos) / sin;
                    into.Add(new SeaPoint(reach[k] * c - along * s, reach[k] * s + along * c));
                }
            }
        }
    }
}
