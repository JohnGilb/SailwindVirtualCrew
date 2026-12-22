using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// The trading anchorage (docs/flotilla/trading-anchorage.md) off a made-up quay like Eastwind's: land south of z = 0, a strip
    /// of 4 m water along it, a sandbar beyond that ends at x = ±150, and deep water past it. The trader stands ashore.
    /// </summary>
    [TestFixture]
    public class TradingAnchorageTests
    {
        private static readonly DockingShip Ship = new DockingShip();
        private const float Wind = 90f; // from the east: she lies along the quay

        private static HarbourInput Harbour(float strip)
        {
            const float cell = 2f;
            int n = 451;
            var s = new IslandSurvey { X0 = -450, Z0 = -450, Nx = n, Nz = n, Heights = new float[n * n] };
            s.Meta.cell = cell;
            s.Meta.seabed_floor = -20f;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float x = s.X0 + i * cell, z = s.Z0 + j * cell;
                    s.Heights[j * n + i] = z < 0f ? 4f : z < strip ? -4f : z < strip + 40f && Math.Abs(x) < 150f ? -0.5f : -10f;
                }
            return new HarbourInput { Survey = s };
        }

        private static AnchorageQuestion Question(float traderX = 0f)
        {
            var q = new AnchorageQuestion { TraderX = traderX, TraderZ = -10f, WindFrom = Wind, RopeLength = 50f, BowHeight = 2f };
            for (float x = -100f; x <= 100f; x += 5f)
                q.Landings.Add(new[] { x, -2f });
            return q;
        }

        private static float LiesX(AnchorSpot s) => s.X - (float)Math.Sin(Wind * Math.PI / 180) * s.LiesOff;
        private static float LiesZ(AnchorSpot s) => s.Z - (float)Math.Cos(Wind * Math.PI / 180) * s.LiesOff;

        [Test]
        public void FindsASpotInTheStripAlongTheQuay()
        {
            var harbour = new DockingHarbour(Harbour(40f), Ship);
            var spots = TradingAnchorage.Find(harbour, Ship, Question());
            Assert.That(spots, Is.Not.Empty);
            foreach (var s in spots)
            {
                Assert.That(s.Z, Is.InRange(0f, 40f), "in the strip");
                Assert.That(s.ToTrader, Is.LessThanOrEqualTo(TradingAnchorage.TradeReach));
                Assert.That(s.Depth, Is.EqualTo(4f).Within(0.1f));
                // 20 m either side of her and 38 m from anchor to stern: about 25 degrees, so the 15 degree swing.
                Assert.That(s.Swing, Is.EqualTo(15f));
            }
        }

        [Test]
        public void AWiderStripLetsHerSwingFurther()
        {
            var harbour = new DockingHarbour(Harbour(60f), Ship);
            var spots = TradingAnchorage.Find(harbour, Ship, Question());
            Assert.That(spots, Is.Not.Empty);
            Assert.That(spots[0].Swing, Is.EqualTo(35f));
        }

        [Test]
        public void NoneWhereTheStripIsTooNarrowToLieIn()
        {
            var harbour = new DockingHarbour(Harbour(10f), Ship);
            Assert.That(TradingAnchorage.Find(harbour, Ship, Question()), Is.Empty);
        }

        [Test]
        public void NoneWithoutALandingOrOutOfTheTradersReach()
        {
            var harbour = new DockingHarbour(Harbour(40f), Ship);
            var none = Question();
            none.Landings.Clear();
            Assert.That(TradingAnchorage.Find(harbour, Ship, none), Is.Empty);
            // The landings are all 300 m and more from the trader: no anchor near one is near him.
            var far = Question(traderX: 400f);
            Assert.That(TradingAnchorage.Find(harbour, Ship, far), Is.Empty);
        }

        [Test]
        public void ReckonsFromTheAnchorNotTheHull()
        {
            // She lies 24 m astern of her anchor; the anchor, not her middle, is what has to be near a landing.
            var harbour = new DockingHarbour(Harbour(40f), Ship);
            var q = Question();
            q.Landings.Clear();
            q.Landings.Add(new[] { 0f, -2f });
            var spots = TradingAnchorage.Find(harbour, Ship, q);
            Assert.That(spots, Is.Not.Empty);
            foreach (var s in spots)
                Assert.That(Math.Sqrt(s.X * s.X + (s.Z + 2f) * (s.Z + 2f)), Is.LessThanOrEqualTo(TradingAnchorage.LandReach + 0.01f));
            Assert.That(spots.Any(s => Math.Sqrt(LiesX(s) * LiesX(s) + (LiesZ(s) + 2f) * (LiesZ(s) + 2f)) > TradingAnchorage.LandReach), Is.True,
                "some lie with their middle further than a landing reaches");
        }

        [Test]
        public void StaysClearOfAMooredVessel()
        {
            var input = Harbour(40f);
            input.Vessels.Add(new MooredVessel { X = -20f, Z = 20f, Heading = 90f, HalfLength = 12f, HalfWidth = 3f });
            var harbour = new DockingHarbour(input, Ship);
            var spots = TradingAnchorage.Find(harbour, Ship, Question());
            Assert.That(spots, Is.Not.Empty);
            foreach (var s in spots)
                Assert.That(Math.Abs(LiesZ(s) - 20f) > 5f || Math.Abs(LiesX(s) + 20f) > 25f, Is.True, "she doesn't lie on top of it: " + s.X + ", " + s.Z);
        }

        [Test]
        public void HadRatherNotSwingOverAFreeBerth()
        {
            var harbour = new DockingHarbour(Harbour(40f), Ship);
            var q = Question();
            q.FreeBerths.Add(new DockingBerth { LieX = 0f, LieZ = 5f, LieHeading = 90f });
            var spots = TradingAnchorage.Find(harbour, Ship, q);
            Assert.That(spots, Is.Not.Empty);
            Assert.That(spots[0].Blocks, Is.EqualTo(0));
            var all = TradingAnchorage.Find(harbour, Ship, q, most: 1000);
            Assert.That(all.Any(s => s.Blocks > 0), Is.True, "spots over the berth are still there, only later");
        }

        [Test]
        public void RopeLetOutForHighWaterLiesFurtherOutAtLow()
        {
            float high = 8f, low = 6f, rope = AnchorRules.Rope(high, 50f);
            Assert.That(AnchorRules.RunOn(rope, low), Is.GreaterThan(AnchorRules.Run(high, 50f)));
            Assert.That(AnchorRules.RunOn(rope, high), Is.EqualTo(AnchorRules.Run(high, 50f)).Within(0.001f));
        }

        [Test]
        public void TheTideRisingIsCountedInTheSwing()
        {
            // With 2 m of tide the rope is let out for 8 m and she lies further out at low water than without.
            var still = Harbour(40f);
            var tidal = Harbour(40f);
            tidal.HighWater = 2f;
            var a = TradingAnchorage.Find(new DockingHarbour(still, Ship), Ship, Question());
            var b = TradingAnchorage.Find(new DockingHarbour(tidal, Ship), Ship, Question());
            Assert.That(a, Is.Not.Empty);
            Assert.That(b, Is.Not.Empty);
            Assert.That(b[0].LiesOff, Is.GreaterThan(a[0].LiesOff));
        }

        [Test]
        public void EveryPlaceOfferedCanBeStoppedAtToLetGo()
        {
            var harbour = new DockingHarbour(Harbour(40f), Ship);
            foreach (var s in TradingAnchorage.Find(harbour, Ship, Question(), most: 1000))
            {
                var drop = s.Drop(Ship, Wind);
                Assert.That(harbour.HullClearance(drop.X, drop.Z, drop.Heading * (float)Math.PI / 180f), Is.GreaterThanOrEqualTo(TradingAnchorage.LeastClearance), s.X + ", " + s.Z);
            }
        }

        [Test]
        public void SheCanCreepOffWithHerBowOverAShoal()
        {
            // At anchor where she happened to lie, her bow is over the strip's inner edge: tighter than the creep's margin.
            var harbour = new DockingHarbour(Harbour(40f), Ship);
            var from = new CreepPoint { X = -60f, Z = 12f, Heading = 180f };
            float lies = harbour.HullClearance(from.X, from.Z, (float)Math.PI);
            Assert.That(lies, Is.LessThan(CreepPlanner.Margin), "she lies tight: " + lies);
            var drop = TradingAnchorage.Find(harbour, Ship, Question())[0].Drop(Ship, Wind);
            var way = new CreepPlanner(harbour).FindTo(from, drop);
            Assert.That(way, Is.Not.Null);
            // She backs straight off the shoal first (north, astern of her), rather than turning with her bow on it.
            Assert.That(way[1].Heading, Is.EqualTo(from.Heading));
            Assert.That(way[1].X, Is.EqualTo(from.X).Within(0.01f));
            Assert.That(way[1].Z, Is.GreaterThan(from.Z));
            Assert.That(harbour.HullClearance(way[1].X, way[1].Z, (float)Math.PI), Is.GreaterThanOrEqualTo(CreepPlanner.Margin));
        }

        [Test]
        public void SheCanCreepInToLetGo()
        {
            var harbour = new DockingHarbour(Harbour(40f), Ship);
            var spot = TradingAnchorage.Find(harbour, Ship, Question())[0];
            var drop = spot.Drop(Ship, Wind);
            Assert.That(drop.Heading, Is.EqualTo(Wind));
            // From deep water beyond the bar: round its end and back along the strip.
            var way = new CreepPlanner(harbour).FindTo(new CreepPoint { X = 0f, Z = 150f, Heading = 180f }, drop);
            Assert.That(way, Is.Not.Null);
            var last = way[way.Count - 1];
            Assert.That(last.X, Is.EqualTo(drop.X).Within(0.01f));
            Assert.That(last.Heading, Is.EqualTo(Wind).Within(0.01f));
        }
    }
}
