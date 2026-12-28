using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The free part of the painted cargo area, for stowing a trade plan on paper (docs/TradingOpportunities.md, 6): a
    /// grid of columns, each with the open heights left in it. Crates are boxes standing upright on the floor or on other
    /// cargo. The real packing solver needs items that exist and takes seconds a crate; this needs sizes and takes
    /// milliseconds, and errs towards less fitting.
    /// </summary>
    public sealed class TradeHold
    {
        private struct Gap
        {
            public float Floor, Ceiling;
            public CargoKinds Barred;
            public float Height => Ceiling - Floor;
        }

        /// <summary>How uneven the floor under one crate may be: the painted hull curves, and cargo tops differ.</summary>
        private const float FloorStep = 0.2f;
        // The packing solver wants cargo steady, which a crate on a curved or stepped floor is not: at least this much of its
        // base must rest on something, this near its underside. Measured against the solver's own loads of a dhow
        // (docs/TradingOpportunities.md, 8). A barrel needs only its middle held up, so it is let off.
        private const double LeastSupport = 0.5;
        private const float SupportReach = 0.04f;
        // Less height than this holds nothing.
        private const float LeastHeight = 0.15f;
        private const float Ease = 0.02f;

        private readonly float _cell;
        private readonly Dictionary<long, List<Gap>> _columns = new Dictionary<long, List<Gap>>();

        public TradeHold(float cellSize) { _cell = cellSize; }

        private TradeHold(TradeHold other)
        {
            _cell = other._cell;
            foreach (var kv in other._columns)
                _columns[kv.Key] = new List<Gap>(kv.Value);
        }

        private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
        private static int X(long key) => (int)(key >> 32);
        private static int Z(long key) => (int)(uint)key;

        /// <summary>Opens a column of the hold from <paramref name="floor"/> to <paramref name="ceiling"/>, but not to <paramref name="barred"/> kinds.</summary>
        public void Open(int x, int z, float floor, float ceiling, CargoKinds barred = CargoKinds.None)
        {
            if (ceiling - floor < LeastHeight)
                return;
            if (!_columns.TryGetValue(Key(x, z), out var gaps))
                _columns[Key(x, z)] = gaps = new List<Gap>(1);
            gaps.Add(new Gap { Floor = floor, Ceiling = ceiling, Barred = barred });
        }

        /// <summary>Takes out what cargo fills in a column, keeping what is open below it and above it.</summary>
        public void Fill(int x, int z, float bottom, float top)
        {
            if (!_columns.TryGetValue(Key(x, z), out var gaps))
                return;
            for (int i = gaps.Count - 1; i >= 0; i--)
            {
                var gap = gaps[i];
                if (top <= gap.Floor || bottom >= gap.Ceiling)
                    continue;
                gaps.RemoveAt(i);
                if (bottom - gap.Floor >= LeastHeight)
                    gaps.Add(new Gap { Floor = gap.Floor, Ceiling = bottom, Barred = gap.Barred });
                if (gap.Ceiling - top >= LeastHeight)
                    gaps.Add(new Gap { Floor = top, Ceiling = gap.Ceiling, Barred = gap.Barred });
            }
        }

        public double FreeVolume
        {
            get
            {
                double height = 0;
                foreach (var gaps in _columns.Values)
                    foreach (var gap in gaps)
                        height += gap.Height;
                return height * _cell * _cell;
            }
        }

        /// <summary>
        /// The first <paramref name="share"/> (0 to 1) of the free space, counted from the end of the ship stowing starts
        /// from: <paramref name="alongX"/>, <paramref name="alongZ"/> point there.
        /// </summary>
        public TradeHold Share(double share, float alongX, float alongZ)
        {
            if (share >= 1.0)
                return new TradeHold(this);
            var part = new TradeHold(_cell);
            double left = FreeVolume / (_cell * _cell) * Math.Max(0.0, share);
            foreach (var kv in _columns.OrderByDescending(c => X(c.Key) * alongX + Z(c.Key) * alongZ).ThenBy(c => c.Key))
            {
                if (left <= 0)
                    break;
                part._columns[kv.Key] = new List<Gap>(kv.Value);
                left -= kv.Value.Sum(g => g.Height);
            }
            return part;
        }

        /// <summary>
        /// Stows as many of each lot as fit, the biggest crates first, and returns how many of each went in. This hold is
        /// left as it was.
        /// </summary>
        public int[] Stow(IList<TradeGood> goods, IList<int> counts)
        {
            var hold = new TradeHold(this);
            var columns = hold._columns.Keys.OrderBy(X).ThenBy(Z).ToList();
            var placed = new int[goods.Count];
            foreach (int i in Enumerable.Range(0, goods.Count).OrderByDescending(i => goods[i].Volume))
            {
                var good = goods[i];
                placed[i] = hold.Place(columns, good.Width, good.Length, good.Height, good.Round, good.Kinds, counts[i]);
                if (placed[i] < counts[i] && Math.Abs(good.Width - good.Length) > 0.01f)
                    placed[i] += hold.Place(columns, good.Length, good.Width, good.Height, good.Round, good.Kinds, counts[i] - placed[i]);
            }
            return placed;
        }

        // One sweep: at each column, stack until no more fits. A crate only ever takes space, so no spot passed over
        // opens again.
        private int Place(List<long> columns, float sizeX, float sizeZ, float height, bool round, CargoKinds kinds, int count)
        {
            int nx = Cells(sizeX), nz = Cells(sizeZ), placed = 0;
            var used = new int[nx * nz];
            foreach (long key in columns)
                for (int g = 0; placed < count && g < _columns[key].Count; g++)
                    while (placed < count && g < _columns[key].Count && TryPut(X(key), Z(key), nx, nz, g, height, round, kinds, used))
                        placed++;
            return placed;
        }

        private int Cells(float size) => Math.Max(1, (int)Math.Ceiling(size / _cell - 0.05f));

        private bool TryPut(int x, int z, int nx, int nz, int corner, float height, bool round, CargoKinds kinds, int[] used)
        {
            var start = _columns[Key(x, z)][corner];
            float rest = start.Floor, lowest = start.Floor, ceiling = start.Ceiling;
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < nz; j++)
                {
                    if (!_columns.TryGetValue(Key(x + i, z + j), out var gaps))
                        return false;
                    int found = -1;
                    for (int g = 0; g < gaps.Count && found < 0; g++)
                        if (Math.Abs(gaps[g].Floor - start.Floor) <= FloorStep && (gaps[g].Barred & kinds) == 0)
                            found = g;
                    if (found < 0)
                        return false;
                    used[i * nz + j] = found;
                    rest = Math.Max(rest, gaps[found].Floor);
                    lowest = Math.Min(lowest, gaps[found].Floor);
                    ceiling = Math.Min(ceiling, gaps[found].Ceiling);
                }
            if (rest - lowest > FloorStep || rest + height > ceiling + Ease)
                return false;
            if (!round)
            {
                int held = 0;
                for (int i = 0; i < nx; i++)
                    for (int j = 0; j < nz; j++)
                        if (_columns[Key(x + i, z + j)][used[i * nz + j]].Floor >= rest - SupportReach)
                            held++;
                if (held < LeastSupport * used.Length)
                    return false;
            }
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < nz; j++)
                {
                    var gaps = _columns[Key(x + i, z + j)];
                    var gap = gaps[used[i * nz + j]];
                    // Kept even when nothing is left of it, so the other gaps' places in the list hold.
                    gap.Floor = Math.Min(gap.Ceiling, rest + height);
                    gaps[used[i * nz + j]] = gap;
                }
            return true;
        }
    }
}
