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

        // As the survey has Sage Hills: her channel is too narrow for it, and she lies in what looks like land.
        [Test]
        public void OutOfAHarbourTheSurveyShowsAsLand()
        {
            var map = Map(Draw(0, 0, "########", "########", "########", "########", "########"));
            SeaPoint a = new SeaPoint(400, 220), b = new SeaPoint(9000, 0);
            Assert.That(SeaRoute.Find(map, a, b), Is.Null, "as far as she may sail so near the land, there is no way");
            var exit = SeaRoute.WayOut(map, a, b);
            Assert.That(exit.HasValue);
            Assert.That(map.Clear(exit.Value.At.X, exit.Value.At.Z), Is.GreaterThanOrEqualTo(SeaRoute.Narrowest));
            Assert.That(exit.Value.Metres, Is.InRange(250, 330), "the short way");
            Assert.That(exit.Value.Metres, Is.GreaterThanOrEqualTo(a.To(exit.Value.At) - 1));
            var legs = SeaRoute.Find(map, exit.Value.At, b);
            Assert.That(legs, Is.Not.Null);
            Assert.That(Least(map, exit.Value.At, legs), Is.GreaterThan(25), "and from there she keeps clear");
        }

        [Test]
        public void TheWayOutKeepsToWaterWhereThereIsAny()
        {
            // The sea is nearest to the west, over land; a creek leads south.
            var map = Map(Draw(0, 0, "##########", "##########", "###  #####", "###  #####", "###  #####", "###  #####", "###  #####"));
            var exit = SeaRoute.WayOut(map, new SeaPoint(400, 520), new SeaPoint(400, -9000));
            Assert.That(exit.HasValue);
            Assert.That(exit.Value.At.X, Is.InRange(300, 500));
            Assert.That(exit.Value.Metres, Is.LessThan(100), "only as far as the creek");
        }

        [Test]
        public void WithRoomAboutHerThereIsNoHarbourToLeave()
        {
            var map = Map(Draw(0, 0, "####", "####"));
            Assert.That(SeaRoute.WayOut(map, new SeaPoint(-100, 100), new SeaPoint(-5000, 100)), Is.Null);
        }

        [Test]
        public void NoHarbourIsAsDeepAsALargeIsland()
        {
            var map = Map(Draw(0, 0, Enumerable.Repeat(new string('#', 30), 30).ToArray()));
            Assert.That(SeaRoute.WayOut(map, new SeaPoint(1500, 1500), new SeaPoint(9000, 0)), Is.Null);
        }

        [TestCase(true, false, false, true, TestName = "Frozen and out of sight, she skips the harbour")]
        [TestCase(true, true, true, true, TestName = "The Captain asleep, she skips the harbour")]
        [TestCase(true, false, true, false, TestName = "In sight, she doesn't")]
        [TestCase(false, false, false, false, TestName = "Sailed by the game, she doesn't")]
        public void SkipsTheHarbourUnseen(bool frozen, bool asleep, bool seen, bool skips) =>
            Assert.That(CastOffRules.SkipsHarbour(frozen, asleep, seen), Is.EqualTo(skips));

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
            // Dropped back, the rope slants enough for the anchor to hold, and isn't taut yet.
            for (float h = 3f; h <= 20f; h += 1f)
            {
                float paid = AnchorRules.Rope(h, 50f), back = AnchorRules.FallBack(paid, h);
                Assert.That(Math.Atan2(back, h) * 180 / Math.PI, Is.GreaterThan(25), "height " + h);
                Assert.That(Math.Sqrt(back * back + h * h), Is.LessThan(paid * 0.92f), "height " + h);
            }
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

        // ------------------------------------------------------------------ berthing with the flagship

        private static FlagshipBerth Moored(out FlagshipBerth berth)
        {
            berth = new FlagshipBerth();
            berth.Update(0, false, true, false, 0, 0);
            return berth;
        }

        [Test]
        public void ShiftingHerLinesTheFlagshipHasNotLeft()
        {
            Moored(out var berth);
            Assert.That(berth.Joins, Is.True);
            berth.Update(10, false, false, false, 5, 0);
            berth.Update(35, false, false, false, 5, 10);
            Assert.That(berth.Joins || berth.Left, Is.False);
            berth.Update(36, false, true, false, 5, 10);
            berth.Update(50, false, false, false, 5, 10);
            berth.Update(70, false, false, false, 5, 10);
            Assert.That(berth.Left, Is.False, "counted afresh");
            berth.Update(81, false, false, false, 5, 10);
            Assert.That(berth.Left, Is.True);
        }

        [Test]
        public void InAShipyardTheFlagshipHasNotLeft()
        {
            Moored(out var berth);
            berth.Update(10, false, false, false, 0, 0);
            for (int t = 11; t < 300; t++) berth.InShipyard();
            berth.Update(300, false, false, false, 90, 0);
            berth.Update(320, false, false, false, 90, 5);
            Assert.That(berth.Left, Is.False, "the yard moved her, and she has yet to make fast");
            berth.Update(331, false, false, false, 90, 5);
            Assert.That(berth.Left, Is.True);
        }

        [Test]
        public void TheFlagshipHasLeftWhenSheIsOutOfTheWay()
        {
            Moored(out var berth);
            berth.Update(10, false, false, true, 0, 0);
            berth.Update(100, false, false, true, 0, 40);
            Assert.That(berth.Left, Is.False, "her crew are still taking her out");
            berth.Update(101, false, false, true, 0, 51);
            Assert.That(berth.Left, Is.True);
        }

        [Test]
        public void ADockingTheCaptainTakesOverIsNotGivenUpAtOnce()
        {
            Moored(out var berth);
            berth.Update(10, false, false, false, 0, 60);
            Assert.That(berth.Left, Is.False, "from where she was first seen loose");
            berth.Update(11, false, false, false, 0, 120);
            Assert.That(berth.Left, Is.True);
            berth.Update(500, true, false, false, 5000, 0);
            Assert.That(berth.Joins && !berth.Left, Is.True);
            berth.Update(600, false, false, false, 5200, 0);
            berth.Update(700, false, false, false, 5300, 0);
            Assert.That(berth.Left, Is.False);
            berth.Update(701, false, true, false, 5300, 0);
            Assert.That(berth.Joins, Is.True, "brought in by hand");
            berth.Update(800, false, false, false, 5300, 0);
            berth.Update(831, false, false, false, 5300, 0);
            Assert.That(berth.Left, Is.True);
        }

        [Test]
        public void AGameLoadedLeavesTimeForTheLines()
        {
            var berth = new FlagshipBerth();
            berth.Update(0, false, false, false, 0, 0);
            berth.Update(5, false, false, false, 0, 0);
            Assert.That(berth.Left || berth.Joins, Is.False);
            berth.Update(31, false, false, false, 0, 0);
            Assert.That(berth.Left, Is.True);
        }

        [Test]
        public void InHerBerthAFollowerIsNotUnderWay()
        {
            var order = FlotillaOrderRules.Follow(1);
            Assert.That(FlotillaOrderRules.BerthsWithFlagship(order), Is.False);
            order.berths = true;
            Assert.That(FlotillaOrderRules.UnderWay(order) && FlotillaOrderRules.BerthsWithFlagship(order), Is.True);
            order.arrived = order.docked = true;
            Assert.That(FlotillaOrderRules.UnderWay(order), Is.False);
            Assert.That(OutOfSightRules.Next(order, false, 1, true, 1e6), Is.EqualTo(NextStep.GoOn), "she stays while the flagship does");
            var data = new VirtualCrewSaveData();
            data.vessels["ship"] = new VesselSaveData { flotillaOrder = order };
            string json = ModSaveIO.ToJson(data);
            Assert.That(ModSaveIO.FromJson(json).vessels["ship"].flotillaOrder.berths, Is.True);
            Assert.That(ModSaveIO.FromJson(json.Replace("\"berths\"", "\"unknown\"")).vessels["ship"].flotillaOrder.berths, Is.False, "older saves");
        }

        [TestCase(400f, false, false, true, "near her")]
        [TestCase(611f, true, true, true, "Dragon Cliffs: no water open nearer her")]
        [TestCase(611f, true, false, false, "she is still on her way")]
        [TestCase(611f, false, true, false, "the flagship may yet move on")]
        [TestCase(1600f, true, true, false, "too far off")]
        public void LiesThereWhenFollowingTakesHerNoNearer(float off, bool moored, bool nearest, bool there, string why) =>
            Assert.That(BerthRules.LiesThere(off, moored, nearest), Is.EqualTo(there), why);

        [Test]
        public void SheGivesUpOnAPlaceSheGetsNoNearer()
        {
            var watch = new NearingWatch();
            for (int t = 0; t <= 600; t += 10)
                watch.Update(1500f - 2f * t, t);
            Assert.That(watch.Over, Is.False, "she is nearing it");
            for (int t = 610; t <= 860; t += 10)
                watch.Update(350f + t % 100, t);
            Assert.That(watch.Over, Is.False, "a detour may still take her there");
            for (int t = 870; t <= 960; t += 10)
                watch.Update(350f + t % 100, t);
            Assert.That(watch.Over, Is.True, "round and round");
            watch.Update(100f, 970);
            Assert.That(watch.Over, Is.True, "she lies there now");
            watch.Forget();
            watch.Update(400f, 2000);
            Assert.That(watch.Over, Is.False, "the flagship has moved");
        }

        [Test]
        public void TwoShipsDoNotShareABerth()
        {
            SailwindVirtualCrew.Core.Docking.MooredVessel Ship(float x, float z, float heading) =>
                new SailwindVirtualCrew.Core.Docking.MooredVessel { X = x, Z = z, Heading = heading, HalfLength = 12, HalfWidth = 4 };
            Assert.That(BerthRules.Clash(Ship(0, 0, 0), Ship(0, 0, 180), -1), Is.True);
            Assert.That(BerthRules.Clash(Ship(0, 0, 0), Ship(0, 20, 0), -1), Is.True);
            Assert.That(BerthRules.Clash(Ship(0, 0, 0), Ship(0, 25, 0), -1), Is.False, "bow to stern");
            Assert.That(BerthRules.Clash(Ship(0, 0, 0), Ship(9, 0, 0), -1), Is.False, "side by side");
            Assert.That(BerthRules.Clash(Ship(0, 0, 0), Ship(9, 0, 90), -1), Is.True, "across her");
            Assert.That(BerthRules.Clash(Ship(0, 0, 45), Ship(14, -14, 45), -1), Is.False);
        }

        [Test]
        public void MooredOutOfSightIsInTheSave()
        {
            var data = new VirtualCrewSaveData();
            var order = FlotillaOrderRules.GoTo("a", true, 30, 0);
            order.arrived = order.atPort = order.moored = true;
            data.vessels["ship"] = new VesselSaveData { flotillaOrder = order };
            string json = ModSaveIO.ToJson(data);
            var back = ModSaveIO.FromJson(json).vessels["ship"].flotillaOrder;
            Assert.That(back.moored && back.atPort && !back.docked, Is.True);
            Assert.That(ModSaveIO.FromJson(json.Replace("\"moored\"", "\"unknown\"")).vessels["ship"].flotillaOrder.moored, Is.False, "older saves");
        }

        [Test]
        public void WaitingForTheTideIsInTheSave()
        {
            var data = new VirtualCrewSaveData();
            var order = FlotillaOrderRules.Follow(1);
            order.berths = order.arrived = true;
            order.docksAtHours = 3203.5;
            data.vessels["ship"] = new VesselSaveData { flotillaOrder = order };
            string json = ModSaveIO.ToJson(data);
            Assert.That(ModSaveIO.FromJson(json).vessels["ship"].flotillaOrder.docksAtHours, Is.EqualTo(3203.5));
            Assert.That(ModSaveIO.FromJson(json.Replace("\"docksAtHours\"", "\"unknown\"")).vessels["ship"].flotillaOrder.docksAtHours, Is.Zero, "older saves");
        }

        // ---- sailing in to a berth with help (PassageRules)

        [Test]
        public void SheIsSlowedInTimeForTheBerth()
        {
            // From her best speed in harbour, with the check alone to stop her.
            foreach (float speed in new[] { 1.5f, 3f, 4f })
            {
                float v = speed, left = 120f, t = 0f;
                for (; left > PassageRules.TakeOverWithin && t < 600f; t += 0.1f)
                {
                    v = Math.Max(AssistRules.Speed, v - PassageRules.Brake(left, v) * 0.1f);
                    left -= v * 0.1f;
                }
                Assert.That(v, Is.LessThan(1f), "from " + speed + " m/s");
                Assert.That(t, Is.LessThan(150f), "and doesn't dawdle, from " + speed + " m/s");
            }
            Assert.That(PassageRules.Brake(200f, 6f), Is.Zero, "far out she sails as she can");
            Assert.That(PassageRules.Brake(30f, 0.4f), Is.Zero, "never pushed astern");
        }

        [Test]
        public void SheCarriesLessSailAsSheComesIn()
        {
            Assert.That(PassageRules.SpeedWanted(500f), Is.Null);
            Assert.That(PassageRules.SpeedWanted(280f), Is.GreaterThan(PassageRules.SpeedWanted(150f).Value));
            Assert.That(PassageRules.SpeedWanted(20f), Is.EqualTo(1.5f));
        }

        [Test]
        public void TheHelpTakesOverAtTheBerthOrWhenSheHasNoWayLeft()
        {
            Assert.That(PassageRules.TakesOver(11f, false, 2f), Is.True);
            Assert.That(PassageRules.TakesOver(50f, true, 0.1f), Is.True);
            Assert.That(PassageRules.TakesOver(50f, true, 0.5f), Is.False, "the help keeps her going at 1 knot");
            Assert.That(PassageRules.TakesOver(50f, false, 0.1f), Is.False, "her sails are still up");
            Assert.That(PassageRules.TakesOver(300f, true, 0.1f), Is.False, "too far out");
        }

        // ---- the help among the quays (AssistRules.InHarbour), and her lines (LineRules)

        // Pushed through water that holds her back by drag, with wind against her: how long until half a metre off.
        // The push goes by her speed as she has it averaged over a moment, not as it is.
        private static float PushedIn(float metres, float drag, float wind, out float last, out float fastest, out float steady, float smoothing = AssistRules.HarbourSmoothing)
        {
            var push = AssistRules.InHarbour();
            float left = metres, v = fastest = steady = 0f, seconds = 0f;
            const float dt = 0.02f;
            float want = 0f, seen = 0f;
            for (; seconds < 300f && left > 0.5f; seconds += dt)
            {
                want = Math.Min(want + AssistRules.HarbourPace * dt, Math.Min(AssistRules.Speed, left * 0.12f));
                seen += (v - seen) * (1f - (float)Math.Exp(-dt / smoothing));
                v += (push.Step(want, seen, dt) - wind - drag * v) * dt;
                left -= v * dt;
                fastest = Math.Max(fastest, v);
                if (left > metres * 0.5f) steady = v;
            }
            last = v;
            return seconds;
        }

        [Test]
        public void SheMakesOneKnotSidewaysTooAndNoMore()
        {
            // Sideways and ahead, with and against the wind.
            foreach (float drag in new[] { 3f, 0.01f })
                foreach (float wind in new[] { -0.6f, 0f, 0.6f })
                {
                    PushedIn(40f, drag, wind, out _, out float fastest, out float steady);
                    Assert.That(steady, Is.EqualTo(AssistRules.Speed).Within(0.03f), "drag " + drag + ", wind " + wind);
                    Assert.That(fastest, Is.LessThan(0.68f), "as the wind hits her: drag " + drag + ", wind " + wind);
                }
        }

        [Test]
        public void ByHerSpeedSecondsAgoThePushWouldRockHer()
        {
            // Brigador, 2026-12-20: to and fro along her keel every 5 s, ever harder, to 3.4 knots.
            PushedIn(40f, 0.01f, 0f, out _, out float rocked, out _, 3f);
            Assert.That(rocked, Is.GreaterThan(1.5f));
            PushedIn(40f, 0.01f, 0f, out _, out float now, out _);
            Assert.That(now, Is.LessThan(0.68f));
        }

        [Test]
        public void TheLastOfItTakesHalfAMinute()
        {
            // 8 m sideways took Brigador 94 s, with a push too weak for the water.
            float seconds = PushedIn(8f, 3f, 0.3f, out float last, out _, out _);
            TestContext.WriteLine(seconds + " s");
            Assert.That(seconds, Is.LessThan(45f));
            Assert.That(last, Is.LessThan(0.2f), "and she comes up to the quay gently");
        }

        [Test]
        public void FirstLinesOverAreNotAlongsideYet()
        {
            // Brigador, reloaded on her way in, by lines of 18 and 22 m; and lying properly at the same quay.
            Assert.That(LineRules.Alongside(18.4f), Is.False);
            Assert.That(LineRules.Alongside(3.7f), Is.True);
        }

        [Test]
        public void ALineIsKeptSlackAsFarAsTheGameLetsIt()
        {
            Assert.That(LineRules.KeptLength(10f), Is.GreaterThan(11f));
            Assert.That(LineRules.KeptLength(LineRules.Reach), Is.GreaterThan(LineRules.Reach + 1f), "thrown at its furthest there is room yet");
            Assert.That(LineRules.KeptLength(40f), Is.LessThan(30f));
        }
    }
}
