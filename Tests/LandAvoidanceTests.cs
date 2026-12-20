using System;
using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The pilot keeps clear of charted land on the way to a destination.</summary>
    [TestFixture]
    public class LandAvoidanceTests
    {
        private const double Arrival = 900, LookAhead = 9000, BeatLookAhead = 1200;

        private static double[] Box(double west, double south, double east, double north) =>
            new[] { west, south, east, south, east, north, west, north };

        private static ChartedLand Land(params double[][] outlines) =>
            new ChartedLand { Name = "land", Outlines = new List<double[]>(outlines) };

        private static bool Avoid(ChartedLand land, double goal, double range, out double bearing,
            AvoidanceWind wind = default(AvoidanceWind), int side = 0) =>
            LandAvoidance.TryAvoid(new[] { land }, goal, goal, range, wind, side, out bearing, out _);

        private static double Turn(double from, double to) => ((to - from) % 360 + 540) % 360 - 180;

        private static double Off(double a, double b) => Math.Abs(Turn(a, b));

        [Test]
        public void OpenWaterIsSailedStraight()
        {
            Assert.That(Avoid(Land(Box(2000, 3000, 3000, 4000)), 0, LookAhead, out double bearing), Is.False, "well to starboard");
            Assert.That(bearing, Is.EqualTo(0));
            Assert.That(Avoid(Land(Box(-500, 6000, 500, 7000)), 0, 4000, out _), Is.False, "beyond the destination");
        }

        [Test]
        public void AnIslandAheadIsPassedOnTheNearerSide()
        {
            Assert.That(Avoid(Land(Box(-300, 4000, 1500, 5000)), 0, LookAhead, out double bearing), Is.True);
            Assert.That(bearing, Is.InRange(330, 355), "west about");
        }

        [Test]
        public void SheKeepsToTheSideSheChose()
        {
            var land = Land(Box(-1000, 4000, 1600, 5000));
            Avoid(land, 0, LookAhead, out double fresh);
            Avoid(land, 0, LookAhead, out double kept, side: 1);
            Assert.That(fresh, Is.GreaterThan(180), "west is a little shorter");
            Assert.That(kept, Is.LessThan(180), "but she had already turned east");
        }

        [Test]
        public void LeavingPortSheMayStandOffTheShore()
        {
            // 50 m off a shore to the south: far inside any berth.
            var land = Land(Box(-2000, -1050, 2000, -50));
            Assert.That(Avoid(land, 0, LookAhead, out _), Is.False);
            Assert.That(Avoid(land, 180, LookAhead, out double bearing), Is.True);
            Assert.That(Off(bearing, 180), Is.GreaterThanOrEqualTo(89.9), "never nearer the shore");
        }

        [Test]
        public void AStraitTooNarrowForTheWidestBerthIsStillSailed()
        {
            var strait = Land(Box(-12000, 3000, -350, 4000), Box(350, 3000, 12000, 4000));
            Assert.That(Avoid(strait, 0, LookAhead, out double bearing), Is.False);
            Assert.That(bearing, Is.EqualTo(0));
        }

        [Test]
        public void ACourseRoundLandIsOneSheCanSail()
        {
            var land = Land(Box(-1500, 4000, 300, 5000));
            Assert.That(Avoid(land, 0, LookAhead, out double free), Is.True);
            Assert.That(free, Is.InRange(5, 30), "east about without the wind");
            // The wind from just past there: the nearer way round is too close to it.
            var wind = new AvoidanceWind { Known = true, From = 60, ShipHeading = 0, Limit = 75 - free, Hysteresis = 11 };
            Assert.That(Avoid(land, 0, LookAhead, out double sailed, wind), Is.True);
            Assert.That(sailed, Is.GreaterThan(180), "west about");
            Assert.That(Off(sailed, wind.From), Is.GreaterThanOrEqualTo(wind.Limit));
        }

        [Test]
        public void BeatingSheGoesAboutBeforeLand()
        {
            // The destination dead upwind, land 1 km ahead on the tack she's on.
            var wind = new AvoidanceWind { Known = true, From = 0, ShipHeading = 50, Limit = 50, Hysteresis = 11 };
            var land = Land(Box(900, -3000, 3000, 3000));
            Assert.That(LandAvoidance.TryAvoid(new[] { land }, 0, 50, BeatLookAhead, wind, 0, out double bearing, out _), Is.True);
            Assert.That(Off(bearing, 360 - 61.1), Is.LessThan(5.1), "close-hauled on the other tack");
        }

        [Test]
        public void TheChartPuttingHerAshoreSaysNothing()
        {
            Assert.That(Avoid(Land(Box(-500, -500, 500, 500)), 0, LookAhead, out _), Is.False);
        }

        [Test]
        public void AnIslandWithoutACoastlineIsTakenAsRound()
        {
            var land = new ChartedLand { East = 0, North = 4000, Radius = 600 };
            Assert.That(Avoid(land, 0, LookAhead, out double bearing), Is.True);
            Assert.That(Off(bearing, 0), Is.InRange(14, 25));
        }

        [Test]
        public void TheMiddleOfABigIslandHasNoApproach()
        {
            Assert.That(LandAvoidance.ApproachBerth(Land(Box(-2000, 3000, 2000, 7000)), 0, 5000, Arrival), Is.EqualTo(0));
            Assert.That(LandAvoidance.ApproachBerth(Land(Box(-2000, 3000, 2000, 7000)), 0, 7000, Arrival), Is.EqualTo(200), "a port on its north shore");
        }

        // ------------------------------------------------------------------ whole passages

        // Sails to the goal as the autopilot does (a look every 5 s, a limited rate of turn); returns the nearest she came to land.
        private static double Sail(ChartedLand[] charted, int own, double goalX, double goalY, double? windFrom, out bool arrived, out double sailed)
        {
            const double speed = 5, limit = 50, hysteresis = 11.25;
            double x = 0, y = 0, heading = Math.Atan2(goalX, goalY) * 180 / Math.PI, nearest = double.PositiveInfinity;
            int side = 0, clearLooks = 0;
            sailed = 0;
            arrived = false;
            for (int look = 0; look < 4000; look++)
            {
                double gx = goalX - x, gy = goalY - y, d = Math.Sqrt(gx * gx + gy * gy);
                if (d <= Arrival)
                {
                    arrived = true;
                    break;
                }
                double goal = Math.Atan2(gx, gy) * 180 / Math.PI;
                var lands = new List<ChartedLand>();
                for (int i = 0; i < charted.Length; i++)
                {
                    var land = new ChartedLand { Outlines = new List<double[]>() };
                    foreach (var o in charted[i].Outlines)
                    {
                        var p = new double[o.Length];
                        for (int k = 0; k < o.Length; k += 2)
                        {
                            p[k] = o[k] - x;
                            p[k + 1] = o[k + 1] - y;
                        }
                        land.Outlines.Add(p);
                    }
                    nearest = Math.Min(nearest, LandAvoidance.DistanceFromShip(land));
                    if (i == own)
                        land.ApproachBerth = LandAvoidance.ApproachBerth(land, gx, gy, Arrival);
                    lands.Add(land);
                }

                var wind = new AvoidanceWind();
                double planned = goal, range = Math.Min(LookAhead, d - Arrival);
                if (windFrom.HasValue)
                {
                    wind = new AvoidanceWind { Known = true, From = windFrom.Value, ShipHeading = heading, Limit = limit, Hysteresis = hysteresis };
                    if (Beats(goal, heading, windFrom.Value, limit, hysteresis, out planned))
                        range = Math.Min(range, BeatLookAhead);
                }
                double steer = planned;
                if (LandAvoidance.TryAvoid(lands, goal, planned, range, wind, side, out double bearing, out _))
                {
                    clearLooks = 0;
                    double offset = Turn(goal, bearing);
                    if (Math.Abs(offset) >= 1)
                        side = offset > 0 ? 1 : -1;
                    steer = bearing;
                    if (windFrom.HasValue)
                        Beats(bearing, heading, windFrom.Value, limit, hysteresis, out steer);
                }
                else if (++clearLooks > 60)
                    side = 0;

                for (int s = 0; s < 5; s++)
                {
                    heading += Math.Max(-4, Math.Min(4, Turn(heading, steer)));
                    x += Math.Sin(heading * Math.PI / 180) * speed;
                    y += Math.Cos(heading * Math.PI / 180) * speed;
                    sailed += speed;
                }
            }
            return nearest;
        }

        private static bool Beats(double goal, double heading, double from, double limit, double hysteresis, out double course)
        {
            var choice = DestinationSteering.Decide((float)Turn(goal, from), (float)Turn(heading, from), (float)limit, (float)hysteresis,
                false, 10f, out int side);
            bool beats = choice == DestinationCourse.Beat;
            course = beats ? from - side * limit : goal;
            return beats;
        }

        [TestCase(null)]
        [TestCase(0.0)]
        [TestCase(40.0)]
        [TestCase(90.0)]
        [TestCase(180.0)]
        [TestCase(300.0)]
        public void APassageAmongIslandsKeepsOffThem(double? windFrom)
        {
            var lands = new[]
            {
                Land(Box(-800, 5000, 900, 6500)),
                Land(Box(1500, 9000, 3500, 10500), Box(900, 10000, 1300, 10400)),
                Land(Box(-2500, 11000, -300, 12000)),
            };
            double nearest = Sail(lands, -1, 0, 18000, windFrom, out bool arrived, out double sailed);
            TestContext.WriteLine("nearest " + nearest.ToString("0") + " m, sailed " + sailed.ToString("0") + " m");
            Assert.That(arrived, Is.True);
            Assert.That(nearest, Is.GreaterThan(110));
            Assert.That(sailed, Is.LessThan(40000));
        }

        [TestCase(null)]
        [TestCase(0.0)]
        [TestCase(180.0)]
        [TestCase(270.0)]
        public void APortOnTheFarSideIsReachedRoundTheIsland(double? windFrom)
        {
            // The port lies in a bay in the north shore of an island 4 km across.
            var island = Land(new double[] { -2000, 6000, 2000, 6000, 2000, 10000, 500, 10000, 300, 9500, -300, 9500, -500, 10000, -2000, 10000 });
            double nearest = Sail(new[] { island }, 0, 0, 9600, windFrom, out bool arrived, out double sailed);
            TestContext.WriteLine("nearest " + nearest.ToString("0") + " m, sailed " + sailed.ToString("0") + " m");
            Assert.That(arrived, Is.True);
            Assert.That(nearest, Is.GreaterThan(90));
        }
    }
}
