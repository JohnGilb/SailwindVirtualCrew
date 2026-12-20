using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Go to and home (docs/Flotilla.md): the way over the sea, the anchorage, and what she does out of sight.</summary>
    [TestFixture]
    public class FlotillaVoyageTests
    {
        private const float Need = 4f;

        // Land where the drawing has '#', shelving ground of 8 m at '.', none elsewhere. A letter is 100 m; the first row is the northernmost.
        private static SeaGrid Draw(double x0, double z0, params string[] rows)
        {
            const int Each = 4;
            int nx = rows[0].Length * Each, nz = rows.Length * Each;
            var g = new SeaGrid { X0 = x0, Z0 = z0, Nx = nx, Nz = nz, Depth = new float[nx * nz] };
            for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    char c = rows[rows.Length - 1 - j / Each][i / Each];
                    g.Depth[j * nx + i] = c == '#' ? -5f : c == '.' ? 8f : float.PositiveInfinity;
                }
            return g;
        }

        private static ShoalMap Map(params SeaGrid[] grids) => new ShoalMap(grids, Need);

        private static double Length(SeaPoint from, List<RouteLeg> legs)
        {
            double sum = 0;
            foreach (var l in legs)
            {
                sum += from.To(l.To);
                from = l.To;
            }
            return sum;
        }

        // The nearest the route comes to the shoals.
        private static double Least(ShoalMap map, SeaPoint from, List<RouteLeg> legs)
        {
            double least = double.MaxValue;
            foreach (var l in legs)
            {
                for (double t = 0; t <= 1; t += 5 / Math.Max(5, from.To(l.To)))
                    least = Math.Min(least, map.Clear(from.X + (l.To.X - from.X) * t, from.Z + (l.To.Z - from.Z) * t));
                from = l.To;
            }
            return least;
        }

        [Test]
        public void StraightOverOpenWater()
        {
            var map = Map(Draw(0, 5000, "##", "##"));
            SeaPoint a = new SeaPoint(-10000, 0), b = new SeaPoint(20000, 0);
            var legs = SeaRoute.Find(map, a, b);
            Assert.That(legs.Count, Is.EqualTo(1));
            Assert.That(legs[0].HalfWidth, Is.EqualTo(1500));
        }

        [Test]
        public void RoundAnIslandWithRoom()
        {
            var map = Map(Draw(-500, -500, "##########", "##########", "##########", "##########", "##########", "##########", "##########", "##########", "##########", "##########"));
            SeaPoint a = new SeaPoint(-9000, 30), b = new SeaPoint(9000, 0);
            var legs = SeaRoute.Find(map, a, b);
            Assert.That(Least(map, a, legs), Is.GreaterThan(280));
            Assert.That(Length(a, legs), Is.LessThan(18400));
        }

        [Test]
        public void AStraitThatIsNarrowIsStillTakenWhenTheWayRoundIsClosed()
        {
            // Two long walls, 400 m between.
            var map = Map(Draw(-100, 200, Enumerable.Repeat("##", 300).ToArray()), Draw(-100, -30200, Enumerable.Repeat("##", 300).ToArray()));
            SeaPoint a = new SeaPoint(-5000, 0), b = new SeaPoint(5000, 0);
            var legs = SeaRoute.Find(map, a, b);
            Assert.That(Length(a, legs), Is.GreaterThan(30000), "with sea room, round");
            var closed = Map(Draw(-100, 200, Enumerable.Repeat("##", 300).ToArray()), Draw(-100, -30200, Enumerable.Repeat("##", 300).ToArray()),
                Draw(-40000, 30200, new string('#', 800), new string('#', 800)), Draw(-40000, -30400, new string('#', 800), new string('#', 800)),
                Draw(-40200, -30400, Enumerable.Repeat("##", 608).ToArray()), Draw(40000, -30400, Enumerable.Repeat("##", 608).ToArray()));
            legs = SeaRoute.Find(closed, a, b);
            Assert.That(legs, Is.Not.Null);
            Assert.That(Length(a, legs), Is.LessThan(10300), "shut in by walls, through");
        }

        [Test]
        public void OutOfABay()
        {
            var map = Map(Draw(0, 0,
                "################",
                "##            ##",
                "##            ##",
                "##            ##",
                "##     #########",
                "##     #########"));
            SeaPoint a = new SeaPoint(1200, 350), b = new SeaPoint(9000, 400);
            var legs = SeaRoute.Find(map, a, b);
            Assert.That(legs, Is.Not.Null);
            Assert.That(Least(map, a, legs), Is.GreaterThan(80));
            var back = SeaRoute.Find(map, b, a);
            Assert.That(back.Last().To.To(a), Is.LessThan(1));
            Assert.That(Length(b, back), Is.EqualTo(Length(a, legs)).Within(400));
        }

        [Test]
        public void NoWayOutOfAClosedLagoon()
        {
            var map = Map(Draw(0, 0, "########", "#      #", "#      #", "#      #", "########"));
            Assert.That(SeaRoute.Find(map, new SeaPoint(400, 250), new SeaPoint(9000, 0)), Is.Null);
        }

        [Test]
        public void OffTheLandSheLiesCloseTo()
        {
            var map = Map(Draw(0, 0, "####", "####"));
            SeaPoint a = new SeaPoint(-20, 100), b = new SeaPoint(5000, 100);
            var legs = SeaRoute.Find(map, a, b);
            Assert.That(legs, Is.Not.Null);
            Assert.That(Length(a, legs), Is.LessThan(5900));
        }

        [Test]
        public void ShoalsCountOnlyForAShipThatDrawsMore()
        {
            var bank = Draw(-1000, -1000, Enumerable.Repeat(new string('.', 20), 20).ToArray());
            Assert.That(new ShoalMap(new[] { bank }, 4f).Count, Is.EqualTo(0));
            Assert.That(new ShoalMap(new[] { bank }, 9f).Clear(0, 0), Is.EqualTo(0));
        }

        [Test]
        public void ManyIslandsArePlannedQuickly()
        {
            var rnd = new Random(5);
            var grids = new List<SeaGrid>();
            for (int i = 0; i < 80; i++)
                grids.Add(Draw(rnd.NextDouble() * 60000, rnd.NextDouble() * 60000, "..########..", "############", "############", "..########..", "...######..."));
            var clock = Stopwatch.StartNew();
            var map = new ShoalMap(grids, Need);
            int found = 0;
            for (int i = 0; i < 10; i++)
            {
                SeaPoint a = new SeaPoint(-1000, rnd.NextDouble() * 60000), b = new SeaPoint(62000, rnd.NextDouble() * 60000);
                var legs = SeaRoute.Find(map, a, b);
                Assert.That(legs, Is.Not.Null);
                Assert.That(Least(map, a, legs), Is.GreaterThan(100));
                Assert.That(Length(a, legs), Is.LessThan(a.To(b) * 1.15));
                found++;
            }
            TestContext.WriteLine(found + " routes in " + clock.ElapsedMilliseconds + " ms");
            Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(20));
        }

        // ------------------------------------------------------------------ following it

        private static RouteFollower Follower(double half, params double[] xz)
        {
            var legs = new List<RouteLeg>();
            for (int i = 0; i < xz.Length; i += 2)
                legs.Add(new RouteLeg { To = new SeaPoint(xz[i], xz[i + 1]), HalfWidth = half });
            return new RouteFollower(legs, new SeaPoint(0, 0));
        }

        [Test]
        public void CornersArePassedInTurn()
        {
            var f = Follower(1500, 0, 1000, 1000, 1000);
            f.Update(0, 100);
            Assert.That((f.Leg, f.Steer), Is.EqualTo((0, 0f)));
            Assert.That(f.Left, Is.EqualTo(1900).Within(1));
            f.Update(20, 870);
            Assert.That(f.Leg, Is.EqualTo(1));
            Assert.That(f.Steer, Is.EqualTo(90).Within(10));
            f.Update(990, 1000);
            Assert.That(f.Leg, Is.EqualTo(1), "the last is hers to arrive at");
        }

        [Test]
        public void ACornerCutShortIsPassedToo()
        {
            var f = Follower(1500, 0, 1000, 1000, 1000);
            f.Update(400, 900);
            Assert.That(f.Leg, Is.EqualTo(1));
        }

        [Test]
        public void SheIsTurnedBackOnceAtEachEdge()
        {
            var f = Follower(300, 0, 5000);
            f.Update(100, 500);
            Assert.That(f.TurnBack, Is.EqualTo(0));
            f.Update(310, 600);
            Assert.That(f.TurnBack, Is.EqualTo(-1), "too far right: back to the left");
            f.Update(320, 620);
            Assert.That(f.TurnBack, Is.EqualTo(0), "told once");
            f.Update(-305, 1200);
            Assert.That(f.TurnBack, Is.EqualTo(1));
        }

        // ------------------------------------------------------------------ anchoring

        [Test]
        public void TheAnchorHoldsAtAnyDepthItFits()
        {
            foreach (float rope in new[] { 50f, 100f })
                for (float h = 3f; h < 60f; h += 0.5f)
                    if (AnchorRules.Fits(h, rope))
                    {
                        float out_ = AnchorRules.Rope(h, rope);
                        Assert.That(out_, Is.GreaterThan(9f).And.LessThanOrEqualTo(rope));
                        Assert.That(Math.Acos(h / out_) * 180 / Math.PI, Is.GreaterThan(60), "drawn taut, " + h + " m up");
                        Assert.That(AnchorRules.Run(h, rope), Is.GreaterThan(5f).And.LessThan(out_));
                    }
            Assert.That(AnchorRules.Fits(18f, 50f), Is.True);
            Assert.That(AnchorRules.Fits(30f, 50f), Is.False);
        }

        [Test]
        public void SheAnchorsOffThePortAndClearOfEverything()
        {
            var port = Draw(0, 0,
                "...........",
                "...........",
                "...........",
                "...........",
                "...........",
                "###########",
                "###########");
            var map = Map(port);
            var search = new BerthSearch { Place = new SeaPoint(550, 200) };
            search.Docks.Add(new SeaPoint(550, 200));
            var berths = Anchorage.Find(map, new[] { port }, search);
            Assert.That(berths.Count, Is.GreaterThan(1));
            foreach (var b in berths)
            {
                Assert.That(b.Anchors);
                Assert.That(map.Clear(b.At.X, b.At.Z), Is.GreaterThanOrEqualTo(150));
            }
            search.Taken.Add(berths[0].At);
            Assert.That(Anchorage.Find(map, new[] { port }, search).All(b => b.At.To(berths[0].At) > 80), "two ships, two berths");
        }

        [Test]
        public void WithNoGroundToAnchorInSheLiesOff()
        {
            var rock = Draw(0, 0, "####", "####");
            var map = Map(rock);
            var search = new BerthSearch { Place = new SeaPoint(200, 100) };
            Assert.That(Anchorage.Find(map, new[] { rock }, search), Is.Empty);
            var off = Anchorage.LieOff(map, search, new SeaPoint(5000, 0));
            Assert.That(off, Is.Not.Empty);
            Assert.That(off[0].Anchors, Is.False);
            Assert.That(map.Clear(off[0].At.X, off[0].At.Z), Is.GreaterThanOrEqualTo(250));
            Assert.That(off[0].At.To(search.Place), Is.LessThan(1000));
        }

        // ------------------------------------------------------------------ orders out of sight

        [Test]
        public void APortHasNoTimeLimitAndOtherLandHas()
        {
            Assert.That(FlotillaOrderRules.GoTo("a", true, 30, 100).endsAtHours, Is.EqualTo(0));
            Assert.That(FlotillaOrderRules.GoTo("a", false, 30, 100).endsAtHours, Is.EqualTo(820));
            var order = FlotillaOrderRules.GoTo("a", true, 30, 100);
            Assert.That(FlotillaOrderRules.UnderWay(order), Is.True);
            order.arrived = true;
            Assert.That(FlotillaOrderRules.UnderWay(order), Is.False);
        }

        [Test]
        public void WithTimeUpOutOfSightSheGoesHomeAtOnce()
        {
            var order = FlotillaOrderRules.HoldHeading(90, 1, 0);
            Assert.That(OutOfSightRules.Next(order, false, 1, true, 23), Is.EqualTo(NextStep.GoOn));
            Assert.That(OutOfSightRules.Next(order, false, 1, true, 24), Is.EqualTo(NextStep.GoHome));
            Assert.That(OutOfSightRules.Next(order, true, 24, true, 24), Is.EqualTo(NextStep.WaitForOrders));
            Assert.That(OutOfSightRules.Next(order, false, 1, false, 24), Is.EqualTo(NextStep.WaitForOrders), "no home to go to");
        }

        [Test]
        public void StoppedBySomethingInTheWaySheWaitsTwoDays()
        {
            var order = FlotillaOrderRules.Waiting(100, FlotillaOrderKind.HoldHeading, "land");
            Assert.That(OutOfSightRules.Next(order, false, 50, true, 147), Is.EqualTo(NextStep.GoOn));
            Assert.That(OutOfSightRules.Next(order, false, 50, true, 148), Is.EqualTo(NextStep.GoHome));
            Assert.That(OutOfSightRules.Next(order, false, 120, true, 160), Is.EqualTo(NextStep.GoOn), "counted from when the Captain sailed away");
            Assert.That(OutOfSightRules.Next(order, true, 160, true, 160), Is.EqualTo(NextStep.GoOn));
        }

        [Test]
        public void SheFollowsAgainWhenTheFlagshipIsBack()
        {
            var order = FlotillaOrderRules.Waiting(100, FlotillaOrderKind.Follow, "lost you");
            Assert.That(OutOfSightRules.Next(order, true, 110, true, 110), Is.EqualTo(NextStep.GoOn), "given up for something else");
            order.lostSight = true;
            Assert.That(OutOfSightRules.Next(order, true, 110, true, 110), Is.EqualTo(NextStep.TakeUpAgain));
            Assert.That(OutOfSightRules.Next(order, false, 110, true, 110), Is.EqualTo(NextStep.GoOn));
        }

        [Test]
        public void AtAPortSheStays()
        {
            var order = FlotillaOrderRules.GoTo("a", true, 30, 0);
            order.arrived = order.atPort = true;
            Assert.That(OutOfSightRules.Next(order, false, 1, true, 1e6), Is.EqualTo(NextStep.GoOn));
            var elsewhere = FlotillaOrderRules.GoTo("b", false, 30, 0);
            elsewhere.arrived = true;
            Assert.That(OutOfSightRules.Next(elsewhere, false, 1, true, 721), Is.EqualTo(NextStep.GoHome));
        }
    }
}
