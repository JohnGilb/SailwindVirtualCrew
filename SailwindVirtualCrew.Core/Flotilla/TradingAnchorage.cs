// No Unity types. x east, z north, metres from the island; headings in degrees, the way the wind comes from.
using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>What a trading anchorage is looked for by (docs/flotilla/trading-anchorage.md).</summary>
    public sealed class AnchorageQuestion
    {
        /// <summary>The port's trader.</summary>
        public float TraderX, TraderZ;
        /// <summary>The wind now: she lies head to it, and is to stay clear as it goes round a little.</summary>
        public float WindFrom;
        /// <summary>The length of her anchor rope, and her bow (where it leaves her) over the water.</summary>
        public float RopeLength = 50f, BowHeight = 2f;
        /// <summary>Where her crew can land with a way to the trader, x, z.</summary>
        public List<float[]> Landings = new List<float[]>();
        /// <summary>Berths at the quays that are free: she had rather not swing over them.</summary>
        public List<DockingBerth> FreeBerths = new List<DockingBerth>();
    }

    /// <summary>A place to let go where her crew can work cargo.</summary>
    public struct AnchorSpot
    {
        /// <summary>The anchor.</summary>
        public float X, Z;
        /// <summary>Metres of water over it at the harbour's sea level (low water).</summary>
        public float Depth;
        /// <summary>How far the wind may go round either way, degrees, with her still clear of everything.</summary>
        public float Swing;
        /// <summary>From the anchor to her middle, the furthest she lies out (low water, on rope let out for high).</summary>
        public float LiesOff;
        /// <summary>Metres from the anchor to the trader.</summary>
        public float ToTrader;
        /// <summary>Free quay berths she would swing over.</summary>
        public int Blocks;

        /// <summary>Where she stops to let go: bow over the anchor, head to wind.</summary>
        public CreepPoint Drop(DockingShip ship, float windFrom)
        {
            float r = windFrom * (float)(Math.PI / 180);
            return new CreepPoint { X = X - (float)Math.Sin(r) * ship.Bow, Z = Z - (float)Math.Cos(r) * ship.Bow, Heading = windFrom };
        }
    }

    /// <summary>
    /// Where a ship with no berth to be had anchors and still trades: the anchor within reach of the trader and of a landing (trade
    /// is reckoned from the anchor, not the hull), in water that holds it, with room for her to swing as the wind goes round.
    /// </summary>
    public static class TradingAnchorage
    {
        public const float Cell = 4f;
        /// <summary>= SupercargoTradeService.PortDudeRange: the anchor this near the trader.</summary>
        public const float TradeReach = 150f;
        /// <summary>= ShoreRoute.MaxLandingDistance: a landing this near the anchor.</summary>
        public const float LandReach = 40f;
        /// <summary>The swings looked for, the widest first; less than the last won't do.</summary>
        public static readonly float[] Swings = { 180f, 90f, 60f, 35f, 15f };
        public const float SwingStep = 5f;
        /// <summary>Her hull this clear of everything (metres), as at a berth.</summary>
        public const float LeastClearance = 0.3f;
        /// <summary>Spots offered no nearer one another than this, so that a few tries cover the harbour.</summary>
        private const float Apart = 12f;

        private const float Rad = (float)(Math.PI / 180);

        /// <summary>The best places, the best first; the caller finds which she can get to.</summary>
        public static List<AnchorSpot> Find(DockingHarbour harbour, DockingShip ship, AnchorageQuestion q, int most = 8)
        {
            var found = new List<AnchorSpot>();
            if (q.Landings.Count == 0)
                return found;
            var landings = new Buckets(q.Landings);
            float rise = float.IsNaN(harbour.HighWater) ? 0f : Math.Max(0f, harbour.HighWater - harbour.SeaLevel);
            for (float z = q.TraderZ - TradeReach; z <= q.TraderZ + TradeReach; z += Cell)
                for (float x = q.TraderX - TradeReach; x <= q.TraderX + TradeReach; x += Cell)
                {
                    float toTrader = Length(x - q.TraderX, z - q.TraderZ);
                    if (toTrader > TradeReach || !landings.Within(x, z, LandReach))
                        continue;
                    float depth = harbour.Depth(x, z);
                    if (!(depth > 0f))
                        continue;
                    float high = depth + rise + q.BowHeight, low = depth + q.BowHeight;
                    if (!AnchorRules.Fits(high, q.RopeLength))
                        continue;
                    float rope = AnchorRules.Rope(high, q.RopeLength);
                    float far = AnchorRules.RunOn(rope, low) + ship.Bow, near = AnchorRules.RunOn(rope, high) + ship.Bow;
                    float swing = SwingClear(harbour, x, z, near, far, q.WindFrom);
                    if (swing < Swings[Swings.Length - 1])
                        continue;
                    // She has to stop there to let go, bow over the anchor, before she falls back on it.
                    float r = q.WindFrom * Rad;
                    if (harbour.HullClearance(x - (float)Math.Sin(r) * ship.Bow, z - (float)Math.Cos(r) * ship.Bow, r) < LeastClearance)
                        continue;
                    found.Add(new AnchorSpot
                    {
                        X = x, Z = z, Depth = depth, Swing = Swings.First(s => s <= swing), LiesOff = far, ToTrader = toTrader,
                        Blocks = q.FreeBerths.Count(b => Length(b.LieX - x, b.LieZ - z) < far + ship.Stern),
                    });
                }
            var picked = new List<AnchorSpot>();
            foreach (var s in found.OrderByDescending(s => s.Swing).ThenBy(s => s.Blocks).ThenBy(s => s.ToTrader))
            {
                if (picked.Count == most)
                    break;
                if (picked.All(p => Length(p.X - s.X, p.Z - s.Z) >= Apart))
                    picked.Add(s);
            }
            return picked;
        }

        /// <summary>
        /// How far either way from <paramref name="windFrom"/> the wind may go round (degrees, up to 180) with her hull clear, lying
        /// head to it anywhere from <paramref name="near"/> to <paramref name="far"/> metres (anchor to middle) astern of the anchor.
        /// </summary>
        public static float SwingClear(DockingHarbour harbour, float x, float z, float near, float far, float windFrom)
        {
            float clear = -SwingStep;
            for (float d = 0f; d <= 180f; d += SwingStep)
            {
                if (!LiesClear(harbour, x, z, near, far, windFrom + d) || d > 0f && d < 180f && !LiesClear(harbour, x, z, near, far, windFrom - d))
                    break;
                clear = d;
            }
            return clear;
        }

        /// <summary>Clear of everything lying back on the anchor at x, z with the wind from <paramref name="from"/>?</summary>
        public static bool LiesClear(DockingHarbour harbour, float x, float z, float near, float far, float from)
        {
            float r = from * Rad, sin = (float)Math.Sin(r), cos = (float)Math.Cos(r);
            return harbour.HullClearance(x - sin * far, z - cos * far, r) >= LeastClearance
                && (far - near < 1f || harbour.HullClearance(x - sin * near, z - cos * near, r) >= LeastClearance);
        }

        private static float Length(float x, float z) => (float)Math.Sqrt(x * x + z * z);

        // Landings by 40 m squares, to ask "any within so far?" without going through them all.
        private sealed class Buckets
        {
            private const float Size = LandReach;
            private readonly Dictionary<long, List<float[]>> _cells = new Dictionary<long, List<float[]>>();

            internal Buckets(IEnumerable<float[]> points)
            {
                foreach (var p in points)
                {
                    long k = Key((int)Math.Floor(p[0] / Size), (int)Math.Floor(p[1] / Size));
                    if (!_cells.TryGetValue(k, out var list))
                        _cells[k] = list = new List<float[]>();
                    list.Add(p);
                }
            }

            internal bool Within(float x, float z, float metres)
            {
                int ci = (int)Math.Floor(x / Size), cj = (int)Math.Floor(z / Size), reach = (int)Math.Ceiling(metres / Size);
                for (int j = cj - reach; j <= cj + reach; j++)
                    for (int i = ci - reach; i <= ci + reach; i++)
                        if (_cells.TryGetValue(Key(i, j), out var list))
                            foreach (var p in list)
                                if ((p[0] - x) * (p[0] - x) + (p[1] - z) * (p[1] - z) <= metres * metres)
                                    return true;
                return false;
            }

            private static long Key(int i, int j) => ((long)(i + 100000) << 32) | (uint)(j + 100000);
        }
    }
}
