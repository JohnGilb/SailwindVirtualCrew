using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>How much rope to ride to, and the room it takes (metres). Heights are from the seabed to the bow at high water.</summary>
    public static class AnchorRules
    {
        /// <summary>The game's anchor sets only with more than 9 m out, and lets go at 8.</summary>
        private const float LeastRope = 14f;
        /// <summary>At twice the height the rope lies at 60 degrees, past which the anchor can't break out.</summary>
        private const float Scope = 2.25f;
        /// <summary>She lies this share of the rope away from it: a little slack.</summary>
        private const float Lies = 0.92f;

        public static float Rope(float height, float ropeLength) =>
            Math.Min(ropeLength * KedgeRules.UsableRopeShare, Math.Max(LeastRope, Scope * height + 1f));

        public static bool Fits(float height, float ropeLength) => height > 0f && Rope(height, ropeLength) >= 2.1f * height;

        /// <summary>From over the anchor to the bow, lying back on it.</summary>
        public static float Run(float height, float ropeLength) => RunOn(Rope(height, ropeLength), height);

        /// <summary>
        /// The same with so much rope out whatever the height: rope let out for high water lies further out as the tide falls.
        /// </summary>
        public static float RunOn(float paidOut, float height)
        {
            float rope = paidOut * Lies;
            return (float)Math.Sqrt(Math.Max(0f, rope * rope - height * height));
        }

        /// <summary>
        /// How far she drops back from over the anchor for it to bite, short of a taut rope. Right above it the game lets it go
        /// again at the least pull, its own weight included: that takes some 12 degrees of slant.
        /// </summary>
        public static float FallBack(float paidOut, float height) => 0.6f * RunOn(paidOut, height);
    }

    /// <summary>A place for her to ride at anchor, or only to lie to.</summary>
    public struct Berth
    {
        public SeaPoint At;
        /// <summary>Metres of water at low tide.</summary>
        public float Depth;
        public bool Anchors;
    }

    /// <summary>What an anchorage is looked for by.</summary>
    public sealed class BerthSearch
    {
        /// <summary>What she is to lie near: the port's quays, else the middle of the island.</summary>
        public SeaPoint Place;
        /// <summary>Quays and bollards, to be left room.</summary>
        public List<SeaPoint> Docks = new List<SeaPoint>();
        /// <summary>Ships at anchor, and berths other ships are bound for.</summary>
        public List<SeaPoint> Taken = new List<SeaPoint>();
        /// <summary>No further than this from the place (metres).</summary>
        public double Within = 1000;
        /// <summary>Half her length, and her bow over the water.</summary>
        public float HalfLength = 10f, Bow = 2f;
        /// <summary>Between low and high water.</summary>
        public float Tide = 1f;
        public float RopeLength = 50f;

        public float Height(float depth) => depth + Tide + Bow;
        /// <summary>The circle she may lie anywhere in.</summary>
        public float Swing(float depth) => AnchorRules.Run(Height(depth), RopeLength) + 2f * HalfLength;
    }

    /// <summary>Where a ship anchors at a place (docs/Flotilla.md, Go to): enough water, off the land and out of the way of the port.</summary>
    public static class Anchorage
    {
        public const float LeastDepth = 5f, MostDepth = 18f, GoodDepth = 8f;
        /// <summary>Metres off land, shoals and docks: the first that finds a place.</summary>
        private static readonly double[] Room = { 150, 100, 70, 45 };
        private const double GoodDistance = 350, BetweenShips = 40, Apart = 120;

        /// <summary>The places to try, the best first; none of them may be reachable.</summary>
        public static List<Berth> Find(ShoalMap map, IList<SeaGrid> grids, BerthSearch search, int most = 6)
        {
            foreach (double room in Room)
            {
                var found = new List<KeyValuePair<double, Berth>>();
                foreach (var g in grids)
                {
                    int i0 = Math.Max(0, (int)((search.Place.X - search.Within - g.X0) / g.Cell)), i1 = Math.Min(g.Nx - 1, (int)((search.Place.X + search.Within - g.X0) / g.Cell));
                    int j0 = Math.Max(0, (int)((search.Place.Z - search.Within - g.Z0) / g.Cell)), j1 = Math.Min(g.Nz - 1, (int)((search.Place.Z + search.Within - g.Z0) / g.Cell));
                    for (int j = j0; j <= j1; j++)
                        for (int i = i0; i <= i1; i++)
                        {
                            float depth = g.Depth[j * g.Nx + i];
                            if (!(depth >= LeastDepth) || depth > MostDepth || depth < map.Need || !AnchorRules.Fits(search.Height(depth), search.RopeLength))
                                continue;
                            var at = new SeaPoint(g.X0 + (i + 0.5) * g.Cell, g.Z0 + (j + 0.5) * g.Cell);
                            double off = at.To(search.Place);
                            if (off > search.Within)
                                continue;
                            float swing = search.Swing(depth);
                            // Another landmass may come up there.
                            if (map.Clear(at.X, at.Z) < Math.Max(room, swing) || map.Depth(at.X, at.Z) < depth)
                                continue;
                            if (search.Docks.Any(d => d.To(at) < Math.Max(room, swing + 10)) || search.Taken.Any(s => s.To(at) < 2 * swing + BetweenShips))
                                continue;
                            double score = Math.Abs(off - GoodDistance) / 300 + Math.Abs(depth - GoodDepth) / 10;
                            found.Add(new KeyValuePair<double, Berth>(score, new Berth { At = at, Depth = depth, Anchors = true }));
                        }
                }
                var picked = new List<Berth>();
                foreach (var b in found.OrderBy(f => f.Key).Select(f => f.Value))
                {
                    if (picked.Count == most)
                        break;
                    if (picked.All(p => p.At.To(b.At) >= Apart))
                        picked.Add(b);
                }
                if (picked.Count > 0)
                    return picked;
            }
            return new List<Berth>();
        }

        /// <summary>No ground to anchor in: the nearest open water to lie to in, a little off the place.</summary>
        public static List<Berth> LieOff(ShoalMap map, BerthSearch search, SeaPoint comingFrom, int most = 6)
        {
            var found = new List<KeyValuePair<double, Berth>>();
            for (int ring = 2; ring <= 16; ring++)
                for (int k = 0; k < 24; k++)
                {
                    double a = 2 * Math.PI * k / 24, r = ring * 125;
                    var at = new SeaPoint(search.Place.X + r * Math.Cos(a), search.Place.Z + r * Math.Sin(a));
                    if (map.Clear(at.X, at.Z) < 250 || map.Among(at.X, at.Z) || search.Taken.Any(s => s.To(at) < 100))
                        continue;
                    found.Add(new KeyValuePair<double, Berth>(r + 0.1 * at.To(comingFrom), new Berth { At = at, Depth = map.Depth(at.X, at.Z) }));
                }
            return found.OrderBy(f => f.Key).Select(f => f.Value).Take(most).ToList();
        }
    }

    public enum NextStep
    {
        /// <summary>As she is.</summary>
        GoOn,
        WaitForOrders,
        GoHome,
        /// <summary>What she gave up is possible again.</summary>
        TakeUpAgain,
    }

    /// <summary>What a ship does with no order she can carry out (docs/Flotilla.md, Out of sight).</summary>
    public static class OutOfSightRules
    {
        /// <summary>Stopped out of sight by something in the way, she waits this long for the Captain, then makes for home.</summary>
        public const double WaitHours = 48;

        /// <param name="inSight">The Captain can see her.</param>
        /// <param name="sinceHours">When she was last in sight; 0: unknown.</param>
        public static NextStep Next(FlotillaOrderSaveData order, bool inSight, double sinceHours, bool hasHome, double nowHours)
        {
            bool expired = FlotillaOrderRules.Expired(order, nowHours);
            if (order == null || !order.finished && !expired)
                return NextStep.GoOn;
            if (inSight)
                return order.lostSight ? NextStep.TakeUpAgain : order.finished ? NextStep.GoOn : NextStep.WaitForOrders;
            if (!hasHome)
                return order.finished ? NextStep.GoOn : NextStep.WaitForOrders;
            // What ended in sight counts from when the Captain sailed away.
            double since = Math.Max(sinceHours, expired ? order.endsAtHours : order.waitsSinceHours);
            double due = order.gaveUp == FlotillaOrderKind.None ? since : since + WaitHours;
            return nowHours >= due ? NextStep.GoHome : order.finished ? NextStep.GoOn : NextStep.WaitForOrders;
        }
    }
}
