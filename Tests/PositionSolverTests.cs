using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>From lines to a position (docs/CrewApi.md, "Groups: from lines to a position"; step N3).</summary>
    public class PositionSolverTests
    {
        private const double Rad = Math.PI / 180;
        private static readonly (double Latitude, double Longitude) Ship = (32.4, 7.3);
        private static (double, double)? Near(double north, double east) => (Ship.Latitude + north, Ship.Longitude + east);

        /// <summary>The height of a star over (declination, longitude).</summary>
        private static Func<double, double, double> Star(double declination, double longitude) => (lat, lon) =>
            Math.Asin(Math.Sin(lat * Rad) * Math.Sin(declination * Rad) + Math.Cos(lat * Rad) * Math.Cos(declination * Rad) * Math.Cos((lon - longitude) * Rad)) / Rad;

        /// <summary>A star seen this way (true bearing) and this high from the ship.</summary>
        private static Func<double, double, double> StarSeen(double bearing, double height)
        {
            double declination = Math.Asin(Math.Sin(Ship.Latitude * Rad) * Math.Sin(height * Rad) + Math.Cos(Ship.Latitude * Rad) * Math.Cos(height * Rad) * Math.Cos(bearing * Rad)) / Rad;
            double hour = Math.Atan2(Math.Sin(bearing * Rad) * Math.Cos(height * Rad) * Math.Cos(Ship.Latitude * Rad), Math.Sin(height * Rad) - Math.Sin(Ship.Latitude * Rad) * Math.Sin(declination * Rad)) / Rad;
            return Star(declination, Ship.Longitude + hour);
        }

        private static SolverLine Line(MeasurementKind kind, double precision, double off = 0, (double Latitude, double Longitude) target = default((double, double)), Func<double, double, double> at = null)
        {
            var line = new SolverLine { Kind = kind, Precision = precision, Error = precision, TargetLatitude = target.Latitude, TargetLongitude = target.Longitude, At = at, WrapsAt = kind == MeasurementKind.Bearing ? 360 : 0 };
            line.Read = off - line.Residual(Ship.Latitude, Ship.Longitude);
            if (kind == MeasurementKind.Bearing) line.Read = (line.Read + 360) % 360;
            return line;
        }

        private static SolverLine Height(double bearing, double off = 0, double height = 40) => Line(MeasurementKind.Other, 0.05, off, at: StarSeen(bearing, height));
        private static SolverLine Lat(double off = 0) => Line(MeasurementKind.Latitude, 0.05, off);
        private static SolverLine Lon(double off = 0) => Line(MeasurementKind.Longitude, 0.05, off);
        private static SolverLine Bearing(double north, double east, double off = 0) => Line(MeasurementKind.Bearing, 2, off, (Ship.Latitude + north, Ship.Longitude + east));
        private static SolverLine Miles(double north, double east, double off = 0) => Line(MeasurementKind.Distance, 5, off, (Ship.Latitude + north, Ship.Longitude + east));

        private static void AtTheShip(SolvedPosition p, double within = 1e-4)
        {
            Assert.That(p.HasPosition, Is.True);
            Assert.That(p.Latitude, Is.EqualTo(Ship.Latitude).Within(within));
            Assert.That(p.Longitude, Is.EqualTo(Ship.Longitude).Within(within));
        }

        private static IEnumerable<TestCaseData> Exact()
        {
            TestCaseData Case(string name, SightShape shape, params SolverLine[] lines) => new TestCaseData(shape, lines).SetArgDisplayNames(name);
            yield return Case("latitude and longitude", SightShape.Crossing, Lat(), Lon());
            yield return Case("two stars", SightShape.Crossing, Height(20), Height(110));
            yield return Case("three stars", SightShape.Triangle, Height(0), Height(120), Height(240));
            yield return Case("five stars", SightShape.Ring, Height(0), Height(70), Height(140), Height(210), Height(290));
            yield return Case("a star and a latitude", SightShape.Crossing, Height(80), Lat());
            yield return Case("bearing and distance", SightShape.Crossing, Bearing(0.3, 0.2), Miles(0.3, 0.2));
            yield return Case("two bearings", SightShape.Crossing, Bearing(0.3, 0.2), Bearing(-0.1, 0.4));
            yield return Case("two distances", SightShape.Crossing, Miles(0.3, 0.2), Miles(-0.1, 0.4));
            yield return Case("two bearings and a distance", SightShape.Triangle, Bearing(0.4, 0), Bearing(0.1, -0.15), Miles(0.2, -0.11));
            yield return Case("a bearing and a star", SightShape.Crossing, Bearing(0.3, 0), Height(0));
        }

        [TestCaseSource(nameof(Exact))]
        public void ExactReadingsGiveTheExactPlace(SightShape shape, SolverLine[] lines)
        {
            foreach (var estimate in new[] { Near(0, 0), Near(0.3, -0.2), Near(-0.4, 0.3) })
            {
                var p = PositionSolver.Solve(lines, estimate);
                // Two distances fit two places: the poor estimates may be nearer the other.
                if (lines.All(l => l.Kind == MeasurementKind.Distance) && estimate != Near(0, 0))
                {
                    Assert.That(p.HasPosition, Is.True);
                    continue;
                }
                AtTheShip(p);
                Assert.That((p.Shape, p.Spread < 1e-4), Is.EqualTo((shape, true)));
            }
        }

        [Test]
        public void WithNoIdeaWhereTheShipIsTwoPlacesAreNoFix()
        {
            Assert.That(PositionSolver.Solve(new[] { Miles(0.3, 0.2), Miles(-0.1, 0.4) }, null).HasPosition, Is.False);
            Assert.That(PositionSolver.Solve(new[] { Height(20), Height(110) }, null).HasPosition, Is.False);
            Assert.That(PositionSolver.Solve(new[] { Lat(), Miles(-0.2, 0.4) }, null).HasPosition, Is.False);
            AtTheShip(PositionSolver.Solve(new[] { Lat(), Lon() }, null));
            AtTheShip(PositionSolver.Solve(new[] { Bearing(0.3, 0.2), Miles(0.3, 0.2) }, null));
            AtTheShip(PositionSolver.Solve(new[] { Miles(0.3, 0.2), Miles(-0.1, 0.4), Bearing(-0.1, 0.4) }, null));
            AtTheShip(PositionSolver.Solve(new[] { Miles(0.3, 0.2), Miles(-0.1, 0.4), Miles(-0.5, -0.2) }, null));
            AtTheShip(PositionSolver.Solve(new[] { Height(0), Height(120), Height(240) }, null));
        }

        [Test]
        public void OfTwoPlacesTheNavigatorTakesTheNearer()
        {
            // Targets due north and south of each other, the ship east of them: the other place is as far west.
            var lines = new[] { Miles(0.3, -0.4), Miles(-0.3, -0.4) };
            AtTheShip(PositionSolver.Solve(lines, Near(0.2, -0.3)));
            var other = PositionSolver.Solve(lines, Near(0.2, -0.5));
            Assert.That(other.Longitude, Is.EqualTo(Ship.Longitude - 0.8).Within(1e-4));
        }

        [Test]
        public void DistancesThatDontQuiteMeetGiveThePlaceBetween()
        {
            var lines = new[] { Miles(0, -0.5, -3), Miles(0, 0.5, -3), Lat() };
            var p = PositionSolver.Solve(lines, Near(0.05, 0.02));
            AtTheShip(p, 1e-3);
            Assert.That(p.Shape, Is.EqualTo(SightShape.Ring), "the circles touch back to back: too thin for a triangle");
        }

        [Test]
        public void LinesThatRunTogetherAreOneLine()
        {
            var p = PositionSolver.Solve(new[] { Height(90, 0.02), Height(94, -0.02), Height(271) }, Near(0.1, 0.1));
            Assert.That((p.HasPosition, p.Shape), Is.EqualTo((false, SightShape.Line)), "opposite stars give one line too");
            p = PositionSolver.Solve(new[] { Height(90, 0.02), Height(90, -0.02), Height(0, 0.03) }, Near(0.1, 0.1));
            Assert.That((p.Shape, p.Spread < 1e-6), Is.EqualTo((SightShape.Crossing, true)), "two of a kind are one better line, and two lines are exact");
            Assert.That(p.Latitude, Is.EqualTo(Ship.Latitude + 0.03).Within(1e-3));
            Assert.That(p.Longitude, Is.EqualTo(Ship.Longitude).Within(1e-3));
        }

        [TestCase(20, false)]
        [TestCase(28, false)]
        [TestCase(32, true)]
        public void LinesMustCrossAtThirtyDegrees(double angle, bool fix)
        {
            var p = PositionSolver.Solve(new[] { Height(40), Height(40 + angle) }, Near(0.1, 0));
            Assert.That((p.HasPosition, p.Shape), Is.EqualTo((fix, fix ? SightShape.Crossing : SightShape.None)));
            Assert.That(p.Lines.Select(l => l.Known), Is.EqualTo(new[] { true, true }), "each keeps its place");
            Assert.That(PositionSolver.Solve(new[] { Height(40), Height(40 + angle), Height(130) }, Near(0.1, 0)).Shape, Is.EqualTo(fix ? SightShape.Triangle : SightShape.Ring));
        }

        [Test]
        public void TheFixLiesInsideItsTriangle()
        {
            var dice = new Random(4);
            for (int i = 0; i < 300; i++)
            {
                double turn = dice.NextDouble() * 360;
                var bearings = new[] { turn, turn + 60 + dice.NextDouble() * 20, turn + 120 + dice.NextDouble() * 20 };
                var p = PositionSolver.Solve(bearings.Select(b => Height(b, dice.NextDouble() * 0.1 - 0.05)).ToArray(), Near(0.2, 0.2));
                Assert.That(p.Shape, Is.EqualTo(SightShape.Triangle));
                // Inside when the lines' nearest points don't all lie to one side of it.
                var off = p.Lines.Select(l => Math.Atan2(l.Longitude - p.Longitude, l.Latitude - p.Latitude) / Rad).OrderBy(a => a).ToArray();
                double gap = Math.Max(Math.Max(off[1] - off[0], off[2] - off[1]), off[0] + 360 - off[2]);
                Assert.That(gap, Is.LessThan(180.5));
                Assert.That(p.Spread, Is.EqualTo(p.Lines.Max(l => Math.Sqrt(Math.Pow(l.Latitude - p.Latitude, 2) + Math.Pow(l.Longitude - p.Longitude, 2)))).Within(1e-5), "the ring touches the furthest");
            }
        }

        [Test]
        public void ALineIsMovedAlongWithTheShip()
        {
            var early = Height(20);
            early.MovedNorth = 0.2;
            early.MovedEast = -0.1;
            // Read 0.2 south and 0.1 east of where she is now.
            early.Read = early.At(Ship.Latitude - 0.2, Ship.Longitude + 0.1);
            var target = Miles(0.3, 0.2);
            target.MovedNorth = 0.2;
            target.MovedEast = -0.1;
            target.Read = SolverLine.Miles(Ship.Latitude - 0.2, Ship.Longitude + 0.1, target.TargetLatitude, target.TargetLongitude);
            AtTheShip(PositionSolver.Solve(new[] { early, Height(110) }, Near(0.1, 0.1)));
            var p = PositionSolver.Solve(new[] { target, Height(60) }, Near(0.05, 0.05));
            AtTheShip(p);
            Assert.That(p.Lines[0].Latitude, Is.EqualTo(Ship.Latitude - 0.2).Within(1e-4), "kept where it was read");
        }

        [Test]
        public void NothingToGoByGivesNothing()
        {
            Assert.That(PositionSolver.Solve(new SolverLine[0], Near(0, 0)).Shape, Is.EqualTo(SightShape.None));
            var one = PositionSolver.Solve(new[] { Height(20) }, null);
            Assert.That((one.HasPosition, one.Shape, one.Lines.Length), Is.EqualTo((false, SightShape.Line, 0)));
            var broken = Line(MeasurementKind.Other, 1, at: (lat, lon) => double.NaN);
            Assert.That(PositionSolver.Solve(new[] { Height(20), broken }, Near(0, 0)).HasPosition, Is.False);
            var flat = Line(MeasurementKind.Other, 1, at: (lat, lon) => 5);
            Assert.That(PositionSolver.Solve(new[] { Height(20), flat }, Near(0, 0)).HasPosition, Is.False);
            AtTheShip(PositionSolver.Solve(new[] { Height(20), Height(110), flat }, Near(0.1, 0)));
        }

        // ------------------------------------------------------------------ the design's simulation, with this solver

        // Share of 1500 groups, each reading out by up to its precision and starting up to 0.5° out: outside the bound, and far off.
        private static (double Typical, double Outside, double Far) Simulate(Func<Random, SolverLine[]> make)
        {
            var dice = new Random(11);
            var errors = new List<double>();
            int outside = 0, far = 0;
            for (int i = 0; i < 1500; i++)
            {
                var p = PositionSolver.Solve(make(dice), Near(dice.NextDouble() - 0.5, dice.NextDouble() - 0.5));
                if (!p.HasPosition) continue;
                double north = Math.Abs(p.Latitude - Ship.Latitude), east = Math.Abs(p.Longitude - Ship.Longitude);
                errors.Add(Math.Max(north, east) * 60);
                if (Math.Max(north, east) > 0.2) far++;
                else if (north > p.LatitudeError + 1e-3 || east > p.LongitudeError + 1e-3) outside++;
            }
            errors.Sort();
            return (errors[errors.Count / 2], outside / 1500.0, far / 1500.0);
        }

        private static double Out(Random dice, double most) => (dice.NextDouble() * 2 - 1) * most;
        private static (double North, double East) Mark(Random dice, double least = 0.1)
        {
            double angle = dice.NextDouble() * 2 * Math.PI, away = least + dice.NextDouble() * 0.4;
            return (away * Math.Cos(angle), away * Math.Sin(angle));
        }

        [Test]
        public void ThreeStarsStayWithinTheirBound()
        {
            var got = Simulate(d => new[] { 0, 1, 2 }.Select(_ => Height(d.NextDouble() * 360, Out(d, 0.05), 20 + d.NextDouble() * 45)).ToArray());
            TestContext.WriteLine(got);
            Assert.That(got.Typical, Is.LessThan(3));
            Assert.That((got.Outside, got.Far), Is.EqualTo((0.0, 0.0)));
        }

        [Test]
        public void ABearingAndADistanceAreGoodAnywhere()
        {
            var got = Simulate(d => { var (n, e) = Mark(d); return new[] { Bearing(n, e, Out(d, 2)), Miles(n, e, Out(d, 5)) }; });
            TestContext.WriteLine(got);
            Assert.That(got.Typical, Is.LessThan(1.5));
            Assert.That(got.Outside, Is.LessThan(0.02));
            Assert.That(got.Far, Is.EqualTo(0));
        }

        [Test]
        public void TwoLandmarksAreHarder()
        {
            var bearings = Simulate(d => { var (n, e) = Mark(d); var (n2, e2) = Mark(d); return new[] { Bearing(n, e, Out(d, 2)), Bearing(n2, e2, Out(d, 2)) }; });
            var miles = Simulate(d => { var (n, e) = Mark(d); var (n2, e2) = Mark(d); return new[] { Miles(n, e, Out(d, 5)), Miles(n2, e2, Out(d, 5)) }; });
            TestContext.WriteLine("bearings " + bearings + ", distances " + miles);
            Assert.That(bearings.Far, Is.LessThan(0.02), "no worse than the scratch solver's 18 in 1500");
            Assert.That(miles.Far, Is.LessThan(0.3), "two places fit, and the estimate is a coin's toss when it is as far out as they are apart");
        }

        // ------------------------------------------------------------------ choosing

        [Test]
        public void TheBestThreeStarsAreSpreadRound()
        {
            var ways = Enumerable.Range(0, 36).Select(i => (Math.Cos(i * 10 * Rad), Math.Sin(i * 10 * Rad))).ToList();
            var best = PositionSolver.Best(ways, 3, new (double, double)[0]);
            var lines = best.Select(i => i * 10 % 180).OrderBy(a => a).ToArray();
            Assert.That((lines[1] - lines[0], lines[2] - lines[1]), Is.EqualTo((60, 60)));
            var cross = PositionSolver.Best(ways, 1, new[] { (1.0, 0.0) }).Single();
            Assert.That(cross % 18, Is.EqualTo(9), "square to the line already taken");
            Assert.That(PositionSolver.Best(ways, 99, new (double, double)[0]).Count, Is.EqualTo(36));
            Assert.That(PositionSolver.Best(new[] { (double.NaN, 1.0) }, 2, new (double, double)[0]), Is.Empty);
        }

        [TestCase(24, 3)]
        [TestCase(24, 4)]
        [TestCase(24, 5)]
        [TestCase(2000, 3)]
        [TestCase(2000, 12)]
        public void TheBestAreNeverStuckOnALineTwice(int stars, int count)
        {
            // As in game: every way round, slopes east shorter by the latitude. Opposite stars give one line.
            var ways = Enumerable.Range(0, stars).Select(i => (Math.Cos(i * 360.0 / stars * Rad), Math.Sin(i * 360.0 / stars * Rad) * Math.Cos(31 * Rad))).ToList();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var best = PositionSolver.Best(ways, count, new (double, double)[0]);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(150));
            Assert.That(best.Distinct().Count(), Is.EqualTo(count));
            double nn = best.Sum(i => ways[i].Item1 * ways[i].Item1), ee = best.Sum(i => ways[i].Item2 * ways[i].Item2), ne = best.Sum(i => ways[i].Item1 * ways[i].Item2);
            // Spread evenly round, the lines leave as small an area as any can.
            double ideal = count * count / 4.0 * Math.Pow(Math.Cos(31 * Rad), 2);
            Assert.That((nn * ee - ne * ne) / ideal, Is.EqualTo(1).Within(0.01));
        }

        [Test]
        public void BestOfPassesOverWhatCantBeRead()
        {
            Measurement At(string name, double bearing, double highest = 90)
            {
                var star = StarSeen(bearing, 40);
                var m = Measurement.Of(name, 0.05, (lat, lon, time) => star(lat, lon));
                m.Highest = highest;
                return m;
            }
            var all = new[] { At("a", 0), At("b", 5), At("too high", 90, 30), At("c", 100) };
            Assert.That(ApiHost.BestOf(all, 2, null, Ship.Latitude, Ship.Longitude, GameHours.Zero).Select(m => m.Name), Is.EqualTo(new[] { "a", "c" }).Or.EqualTo(new[] { "b", "c" }));
        }

        // ------------------------------------------------------------------ measurements

        [Test]
        public void MeasurementsReadWhatTheySay()
        {
            var bearing = Measurement.BearingTo("the light", 33, 7, 2);
            Assert.That(bearing.At(32, 7, GameHours.Zero), Is.EqualTo(0).Within(1e-9));
            Assert.That(bearing.At(33, 8, GameHours.Zero), Is.EqualTo(270).Within(1e-9), "the light is west of a ship to its east");
            Assert.That((bearing.Kind, bearing.Name, bearing.WrapsAt), Is.EqualTo((MeasurementKind.Bearing, "the light", 360.0)));
            Assert.That(Measurement.MilesTo("the light", 33, 7, 5).At(32, 7, GameHours.Zero), Is.EqualTo(140).Within(1e-9));
            Assert.That(Measurement.Latitude(1).At(32, 7, GameHours.Zero), Is.EqualTo(32));
            Assert.That(Measurement.Of(null, 200, (a, b, t) => t.Value).At(0, 0, new GameHours(5)), Is.EqualTo(5), "its precision may be any size");
            Assert.That(Measurement.Of(null, 1, (a, b, t) => 0).Name, Is.EqualTo("a sight"));
            Assert.Throws<ArgumentNullException>(() => Measurement.Of("x", 1, null));
            Assert.Throws<ArgumentOutOfRangeException>(() => Measurement.Of("x", 0, (a, b, t) => 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Measurement.BearingTo("x", 0, 0, 91));
            Assert.Throws<ArgumentOutOfRangeException>(() => bearing.WrapsAt = -1);
        }

        // ------------------------------------------------------------------ sessions

        private static NavigationResult Sight(Measurement m, double read, Func<double, double, double> at, int claimed = 5) =>
            new NavigationResult(Instruments.Quadrant, 5, 23f, false, 0f, false, 0f)
            {
                TakenBy = "Ann", TakerClaimedIntelligence = claimed, Precision = m.Precision, Measured = m.Name, Line = ApiHost.LineOf(m, read, at),
            };

        private static NavigationResult Sight(string star, double bearing)
        {
            var at = StarSeen(bearing, 40);
            return Sight(Measurement.Of(star, 0.05, (lat, lon, time) => at(lat, lon)), at(Ship.Latitude, Ship.Longitude), at);
        }

        private static SightAids Aids(double knots = 0) => new SightAids { Estimate = Near(0.2, -0.1), Knots = knots };

        [Test]
        public void ASessionOfStarsBecomesAFixAtTheSecond()
        {
            var log = new SightSessionLog();
            var fix = log.Add(Sight("Vega", 40), 130, "ship", false, Aids(), null);
            Assert.That((fix.HasCoordinate, fix.Shape, fix.LinesText), Is.EqualTo((false, SightShape.Line, "A line from Vega")));
            Assert.That(NavigationRules.StillWanted(new[] { Instruments.Quadrant }, fix.Result), Has.Count.EqualTo(1), "a line is no latitude");
            fix = log.Add(Sight("Deneb", 55), 130, "ship", false, Aids(), null);
            Assert.That((fix.HasCoordinate, fix.Shape, fix.LinesText), Is.EqualTo((false, SightShape.None, "No fix yet: Vega, Deneb")));
            fix = log.Add(Sight("Altair", 140), 130, "ship", false, Aids(), null);
            Assert.That((fix.HasPosition, fix.Shape), Is.EqualTo((true, SightShape.Ring)));
            Assert.That(fix.Result.Latitude, Is.EqualTo(Ship.Latitude).Within(1e-3));
            Assert.That(fix.Result.Longitude, Is.EqualTo(Ship.Longitude).Within(1e-3));
            Assert.That(fix.TrackEntry().HasPosition, Is.True);
            Assert.That(fix.TrackEntry().Longitude, Is.EqualTo(Ship.Longitude).Within(1e-3));

            var lines = ApiHost.LinesOf(log.Open);
            Assert.That(lines.Select(l => (l.Kind, l.Name, l.HasPoint, l.HasTarget)), Is.EqualTo(new[] { "Vega", "Deneb", "Altair" }.Select(n => (MeasurementKind.Other, n, true, false))));
            // Square to the star on a globe; the chart is flat, so degrees of longitude are drawn too wide.
            double drawn = Math.Atan2(Math.Sin(40 * Rad) * Math.Cos(Ship.Latitude * Rad), Math.Cos(40 * Rad)) / Rad + 90;
            Assert.That(lines[0].DirectionDegrees, Is.EqualTo(drawn).Within(0.1));
        }

        [Test]
        public void ALatitudeStandsWhenTheOtherLineDoesntCrossIt()
        {
            var log = new SightSessionLog();
            log.Add(new NavigationResult(Instruments.Quadrant, 5, 23f, true, 32.5f, false, 0f) { TakenBy = "Ann" }, 130, "ship", false, Aids(), null);
            var fix = log.Add(Sight("Polaris", 10), 130, "ship", false, Aids(), null);
            Assert.That((fix.Result.HasLatitude, fix.Result.HasLongitude, fix.Result.Latitude), Is.EqualTo((true, false, 32.5f)));
        }

        [Test]
        public void StarsAndOursMakeOneFix()
        {
            var log = new SightSessionLog();
            log.Add(new NavigationResult(Instruments.Quadrant, 5, 23f, true, (float)Ship.Latitude, false, 0f) { TakenBy = "Ann" }, 130, "ship", false, Aids(), null);
            var fix = log.Add(Sight("Altair", 90), 130, "ship", false, Aids(), null);
            Assert.That((fix.HasPosition, fix.Shape), Is.EqualTo((true, SightShape.Crossing)));
            Assert.That(fix.Result.Longitude, Is.EqualTo(Ship.Longitude).Within(1e-2));
        }

        [Test]
        public void TheWayMadeBetweenSightsWidensTheBound()
        {
            float Bound(double knots, IEnumerable<DeadReckoningChainSaveData> legs)
            {
                var log = new SightSessionLog();
                var aids = Aids(knots);
                aids.Chains = legs?.ToList();
                log.Add(Sight("Altair", 90), 130, "ship", false, aids, null);
                return log.Add(Sight("Vega", 0), 132, "ship", false, aids, null).Result.OwnErrorDegrees.Value;
            }
            float still = Bound(0, null);
            Assert.That(still, Is.EqualTo(0.1 / Math.Cos(Ship.Latitude * Rad)).Within(0.002), "0.05 twice over at Intelligence 5, in longitude");
            Assert.That(Bound(7, null) - still, Is.EqualTo(0.1).Within(0.002), "two hours at seven knots are a tenth of a degree");
            var reckoning = new DeadReckoningLog();
            reckoning.OnFix(130, true, 32f, true, 7f, "ship");
            reckoning.AddLeg(131, 8, 7f, "Ann");
            Assert.That(Bound(7, reckoning.Chains) - still, Is.EqualTo(0.05).Within(0.002), "not the hour the reckoning has");
        }

        [Test]
        public void AStarIsKeptThroughASave()
        {
            var log = new SightSessionLog();
            log.Add(Sight("Vega", 40), 130, "ship", false, Aids(), null);
            log.Add(Sight(Measurement.BearingTo("the light", Ship.Latitude + 0.3, Ship.Longitude, 2), 0, null), 130, "ship", false, Aids(), null);
            log.Open.readings.RemoveAt(1);
            var loaded = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { navigatorSessions = log.Snapshot() }));
            var back = new SightSessionLog();
            back.Restore(loaded.navigatorSessions);
            var fix = back.Add(Sight("Altair", 130), 130, "ship", false, Aids(), null);
            Assert.That(fix.HasPosition, Is.True);
            Assert.That(fix.Result.Latitude, Is.EqualTo(Ship.Latitude).Within(3e-3), "straight on from where it was worked out");
            Assert.That(fix.Result.Longitude, Is.EqualTo(Ship.Longitude).Within(3e-3));
        }

        // ------------------------------------------------------------------ one line (N4)

        [Test]
        public void OneLineGivesItsNearestPoint()
        {
            // The light is due north, bearing 0: she is on its meridian, as far south as she was thought to be.
            var p = PositionSolver.Solve(new[] { Bearing(0.3, 0) }, Near(0.05, 0.1));
            Assert.That(p.Nearest.Value.Latitude, Is.EqualTo(Ship.Latitude + 0.05).Within(1e-6));
            Assert.That(p.Nearest.Value.Longitude, Is.EqualTo(Ship.Longitude).Within(1e-6));
            Assert.That(p.Nearest.Value.Error, Is.EqualTo(0.25 * 2 * Rad).Within(1e-6), "2 degrees at a quarter of a degree");
            Assert.That((p.Marks.Single().kind, p.Marks.Single().direction % 180), Is.EqualTo((2, 0f)));
            Assert.That(p.Marks.Single().targetLatitude, Is.EqualTo(Ship.Latitude + 0.3).Within(1e-5));

            // Past the target the line has no more to say than that she is close to it.
            p = PositionSolver.Solve(new[] { Bearing(0.3, 0) }, Near(0.8, 0.1));
            Assert.That(p.Nearest.Value.Latitude, Is.EqualTo(Ship.Latitude + 0.28).Within(1e-6));

            // Straight in or out from the target.
            p = PositionSolver.Solve(new[] { Miles(0, -0.4) }, Near(0, 0.6));
            Assert.That(p.Nearest.Value.Latitude, Is.EqualTo(Ship.Latitude).Within(1e-6));
            Assert.That(p.Nearest.Value.Longitude, Is.EqualTo(Ship.Longitude).Within(1e-6));
            Assert.That(p.Nearest.Value.Error, Is.EqualTo(5 / 140.0).Within(1e-6));

            // A star's curve: on it exactly, even from far off.
            var star = Height(60);
            p = PositionSolver.Solve(new[] { star }, Near(3, 3));
            Assert.That(star.Residual(p.Nearest.Value.Latitude, p.Nearest.Value.Longitude), Is.EqualTo(0).Within(1e-5));

            Assert.That(PositionSolver.Solve(new[] { Height(60) }, null).Nearest, Is.Null, "no idea where she is");
            Assert.That(PositionSolver.Solve(new[] { Height(60), Height(150) }, Near(0, 0)).Nearest, Is.Null, "a fix says it all");
        }

        [Test]
        public void OfLinesThatDontCrossTheNewestCounts()
        {
            var p = PositionSolver.Solve(new[] { Height(40, 0.05), Height(60) }, Near(0.2, 0.1));
            Assert.That(Height(60).Residual(p.Nearest.Value.Latitude, p.Nearest.Value.Longitude), Is.EqualTo(0).Within(1e-4));
            Assert.That(p.Marks, Has.Count.EqualTo(2));
            Assert.That((p.Marks[1].latitude, p.Marks[1].longitude), Is.EqualTo(((float)p.Nearest.Value.Latitude, (float)p.Nearest.Value.Longitude)));
            p = PositionSolver.Solve(new[] { Height(40, 0.04), Height(41) }, Near(0.2, 0.1));
            Assert.That(p.Marks, Has.Count.EqualTo(1), "two that run together are one better line");
            Assert.That(Height(40).Residual(p.Nearest.Value.Latitude, p.Nearest.Value.Longitude), Is.EqualTo(-0.02).Within(2e-3));
        }

        [Test]
        public void ALineMovesTheReckoning()
        {
            var log = new DeadReckoningLog();
            Assert.That(log.OnLine(9, 1f, 1f, "v", 0.1f), Is.False, "nothing to move");
            log.OnFix(10, true, 32f, true, 7f, "v", 0.25f);
            Assert.That(log.TryNow(out _, out _, out _), Is.False, "a fix speaks for itself");
            log.AddLeg(12, 8, 7f, "Ann");
            Assert.That(log.OnLine(12.5, 32.2f, 7.05f, "v", 0.1f), Is.True);
            Assert.That((log.Chains.Count, log.Chains[0].closed, log.Open.corrected), Is.EqualTo((2, true, true)));
            Assert.That(log.TryNow(out float lat, out float lon, out double hours), Is.True, "before any leg of its own");
            Assert.That((lat, lon, hours), Is.EqualTo((32.2f, 7.05f, 12.5)));
            Assert.That(log.Open.anchorErrorDegrees, Is.GreaterThanOrEqualTo(0.25f), "along the line she is no better known");
            log.ArriveAt("scene:1");
            Assert.That(log.OnLine(13, 1f, 1f, "v", 0.1f), Is.False, "moored: the island is the anchor");
        }

        [Test]
        public void ALatitudeAloneKeepsTheReckonedLongitude()
        {
            var log = new DeadReckoningLog();
            log.OnFix(10, true, 32f, true, 7f, "v", 0.25f);
            log.AddLeg(20, 8, 7f, "Ann"); // east, half a degree
            log.OnFix(20.5, true, 32.1f, false, 0f, "v", 0.1f);
            Assert.That(log.TryNow(out _, out float lon, out double hours), Is.True);
            Assert.That(lon, Is.EqualTo(7.5f).Within(1e-4));
            // The last fix has the new latitude, beside the longitude of ten hours ago.
            var fix = new NavigatorFixSaveData { hasLatitude = true, latitude = 32.1f, latitudeHours = 20.5, hasLongitude = true, longitude = 7f, longitudeHours = 10 };
            Assert.That(DeadReckoningLog.IsNewer(hours, fix), Is.True);
            fix.longitudeHours = 20.5;
            Assert.That(DeadReckoningLog.IsNewer(hours, fix), Is.False, "a whole fix, then");
            Assert.That(DeadReckoningLog.IsNewer(hours, null), Is.True);
        }

        [Test]
        public void ASessionOfOneStarGoesOnTheTrackAndTheReckoning()
        {
            var log = new SightSessionLog();
            var fix = log.Add(Sight("Vega", 40), 130, "ship", false, Aids(), null);
            Assert.That((fix.HasCoordinate, fix.CanBeTracked, fix.Nearest.HasValue), Is.EqualTo((false, true, true)));
            var entry = fix.TrackEntry();
            Assert.That((entry.HasLatitude, entry.HasLongitude, entry.marks.Count, NavigationRules.CountsAsFix(entry)), Is.EqualTo((false, false, 1, false)));
            Assert.That(NavigationRules.NoonOfEachDay(new[] { entry }), Is.Empty);
            fix = log.Add(Sight("Altair", 130), 130, "ship", false, Aids(), null);
            Assert.That((fix.Nearest.HasValue, fix.TrackEntry().marks.Count, fix.TrackEntry().shape), Is.EqualTo((false, 2, (int)SightShape.Crossing)));

            var lost = new SightSessionLog().Add(Sight("Vega", 40), 130, "ship", false, new SightAids(), null);
            Assert.That((lost.CanBeTracked, lost.Nearest.HasValue), Is.EqualTo((false, false)), "no idea where she is");
            var ours = new SightSessionLog().Add(new NavigationResult(Instruments.Quadrant, 5, 23f, true, 32f, false, 0f) { TakenBy = "Ann" }, 130, "ship", false, Aids(), null);
            Assert.That((ours.Marks, ours.Nearest.HasValue, ours.TrackEntry().marks), Is.EqualTo(((List<SightMarkSaveData>)null, false, (List<SightMarkSaveData>)null)), "as before");
        }

        [Test]
        public void MarksAreKeptThroughASaveAndMovedWithTheShip()
        {
            var early = Sight("Vega", 0);
            var reckoning = new DeadReckoningLog();
            reckoning.OnFix(130, true, (float)Ship.Latitude, true, (float)Ship.Longitude, "ship");
            reckoning.AddLeg(131, 0, 14f, "Ann"); // a tenth of a degree north
            var log = new SightSessionLog();
            var aids = Aids();
            aids.Chains = reckoning.Chains;
            log.Add(early, 130, "ship", false, aids, null);
            var fix = log.Add(Sight("Altair", 90), 131, "ship", false, aids, null);
            var data = new VirtualCrewSaveData { navigatorVoyageTrack = new List<NavigatorShipLogEntrySaveData> { fix.TrackEntry() } };
            var marks = ModSaveIO.FromJson(ModSaveIO.ToJson(data)).navigatorVoyageTrack.Single().marks;
            Assert.That(marks.Select(m => m.latitude), Is.All.EqualTo(Ship.Latitude + 0.1).Within(2e-3), "both through the fix, where she is now");
            Assert.That(marks[0].direction, Is.EqualTo(90).Within(0.5));
        }

        [TestCase(20.24f, 0.25f, 15, "20°15'N")]
        [TestCase(20.24f, 0.25f, 1, "20°14'N")]
        [TestCase(20.24f, 5f, 15, "about 20 north")]
        [TestCase(20.24f, 5f, 1, "20°14'N")]
        [TestCase(20.24f, 0.25f, 0, "20°15'N")]
        public void PositionsAreSaidToTheDial(float value, float error, int dial, string text) =>
            Assert.That(NavigatorMapRules.SayCoordinate(value, true, error, dial), Is.EqualTo(text));
    }
}
