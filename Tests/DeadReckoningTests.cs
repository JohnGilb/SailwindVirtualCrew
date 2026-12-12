using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Dead reckoning (docs/DeadReckoning.md): points, legs, chains and their anchors, and how maps take them.</summary>
    public class DeadReckoningTests
    {
        private const float Deg = 1f / NavigatorMapRules.MilesPerDegree;

        [Test]
        public void HeadingsRoundToThe32Points()
        {
            Assert.That(DeadReckoningRules.CompassPoint(0), Is.EqualTo(0));
            Assert.That(DeadReckoningRules.CompassPoint(5.6), Is.EqualTo(0));
            Assert.That(DeadReckoningRules.CompassPoint(5.7), Is.EqualTo(1));
            Assert.That(DeadReckoningRules.CompassPoint(90), Is.EqualTo(8));
            Assert.That(DeadReckoningRules.CompassPoint(355), Is.EqualTo(0));
            Assert.That(DeadReckoningRules.CompassPoint(-90), Is.EqualTo(24));
            Assert.That(DeadReckoningRules.PointDegrees(4), Is.EqualTo(45.0).Within(1e-9));
        }

        [Test]
        public void AKnotForAGameHourIsAMile()
        {
            DeadReckoningRules.LegOffset(8, 7, 2, out double east, out double north);
            Assert.That(east, Is.EqualTo(14 * Deg).Within(1e-6));
            Assert.That(north, Is.EqualTo(0).Within(1e-9));
            DeadReckoningRules.LegOffset(16, 5, 1, out east, out north);
            Assert.That(north, Is.EqualTo(-5 * Deg).Within(1e-6));
        }

        [Test]
        public void EachReadingCoversTheTimeSinceTheLast()
        {
            var log = new DeadReckoningLog();
            Assert.That(log.AddLeg(10, 0, 5, "Ann"), Is.False, "no chain without an anchor");
            log.OnFix(10, true, 20f, true, 30f, "v");
            Assert.That(log.AddLeg(11, 0, 7, "Ann"), Is.True);
            Assert.That(log.AddLeg(14, 8, 7, "Ann"), Is.True, "a long gap is one long leg");
            Assert.That(log.AddLeg(14, 8, 7, "Ann"), Is.False, "no time has passed");
            var chain = log.Open;
            Assert.That(chain.legs.Select(l => (l.startHours, l.endHours)), Is.EqualTo(new[] { (10.0, 11.0), (11.0, 14.0) }));
            Assert.That(DeadReckoningRules.TryPosition(chain, out float lat, out float lon), Is.True);
            Assert.That(lat, Is.EqualTo(20f + 7 * Deg).Within(1e-5));
            Assert.That(lon, Is.EqualTo(30f + 21 * Deg).Within(1e-5));
        }

        [Test]
        public void AReckonedPositionIsTrustedByItsRun()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v", 0.25f);
            Assert.That(DeadReckoningRules.ErrorDegrees(log.Open), Is.EqualTo(0.25f + 3f * Deg).Within(1e-5), "no run yet: the fix and a few miles");
            log.AddLeg(2, 0, 6, "Ann");
            log.AddLeg(4, 16, 6, "Ann");   // back where it started: still 24 miles run
            Assert.That(DeadReckoningRules.MilesRun(log.Open), Is.EqualTo(24.0).Within(1e-9));
            Assert.That(DeadReckoningRules.ErrorDegrees(log.Open), Is.EqualTo(0.25f + (3f + 6f) * Deg).Within(1e-5));
        }

        [Test]
        public void AnAnchorWithNoKnownErrorKeepsTheOldBound()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v");
            log.AddLeg(1, 0, 6, "Ann");
            Assert.That(DeadReckoningRules.ErrorDegrees(log.Open), Is.EqualTo(DeadReckoningRules.UnknownAnchorErrorDegrees));
            log.ArriveAt("a");
            log.CastOff(2, "v", true, 21f, 31f, 0.5f);
            Assert.That(log.Open.anchorErrorKnown, Is.True);
            Assert.That(log.Open.anchorErrorDegrees, Is.EqualTo(0.5f));
            log.ArriveAt("b");
            log.CastOff(3, "v", false, 0f, 0f, 0.5f);
            Assert.That(log.Open.anchorErrorKnown, Is.False, "an uncharted island has no position to be off");
        }

        [Test]
        public void AOneAxisFixKeepsTheReckonedAxisError()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v", 0.1f);
            log.AddLeg(10, 8, 7, "Ann");   // 70 miles: 3 + 17.5 miles of reckoning
            float reckoned = DeadReckoningRules.ErrorDegrees(log.Open);
            Assert.That(log.OnFix(11, true, 20.5f, false, 0f, "v", 0.1f), Is.True);
            Assert.That(log.Open.anchorErrorDegrees, Is.EqualTo(reckoned).Within(1e-6), "the longitude is still the reckoned one");
        }

        [Test]
        public void AFullFixStartsANewChain()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v");
            log.AddLeg(1, 0, 7, null);
            var first = log.Open;
            Assert.That(log.OnFix(2, true, 21f, true, 31f, "v"), Is.True);
            Assert.That(first.closed, Is.True);
            Assert.That(log.Open.anchorLatitude, Is.EqualTo(21f));
            Assert.That(log.Open.startHours, Is.EqualTo(2.0));
            Assert.That(log.Open.id, Is.GreaterThan(first.id));
        }

        [Test]
        public void APartialFixKeepsTheReckonedOtherCoordinate()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v");
            log.AddLeg(2, 4, 10, null); // north-east, 20 miles
            DeadReckoningRules.TryPosition(log.Open, out _, out float reckonedLon);
            Assert.That(log.OnFix(2, true, 25f, false, 0f, "v"), Is.True);
            Assert.That(log.Open.anchorLatitude, Is.EqualTo(25f));
            Assert.That(log.Open.anchorLongitude, Is.EqualTo(reckonedLon).Within(1e-5));
        }

        [Test]
        public void APartialFixWithNothingReckonedDoesNothing()
        {
            var log = new DeadReckoningLog();
            Assert.That(log.OnFix(0, true, 20f, false, 0f, "v"), Is.False);
            Assert.That(log.Open, Is.Null);
            // Nor does it help a chain known only relative to an island.
            log.ArriveAt("isle:a");
            log.CastOff(1, "v", false, 0f, 0f);
            Assert.That(log.OnFix(2, true, 20f, false, 0f, "v"), Is.False);
            Assert.That(log.Open.anchorIsland, Is.EqualTo("isle:a"));
        }

        [Test]
        public void IslandsAnchorFromCastingOff()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v");
            log.AddLeg(3, 0, 6, null);
            var arrived = log.ArriveAt("isle:b");
            Assert.That(arrived, Is.Not.Null);
            Assert.That(arrived.closed, Is.True);
            Assert.That(log.Open, Is.Null);
            Assert.That(log.ArriveAt("isle:b"), Is.Null, "already there");
            Assert.That(log.AddLeg(5, 0, 0, null), Is.False, "moored: no legs");
            Assert.That(log.OnFix(6, true, 1f, true, 1f, "v"), Is.False, "moored: the island is the anchor");

            Assert.That(log.CastOff(9, "v", true, 21f, 31f), Is.True);
            var chain = log.Open;
            Assert.That((chain.anchorIsland, chain.anchorAbsolute, chain.startHours), Is.EqualTo(("isle:b", true, 9.0)));
            Assert.That(log.PendingIsland, Is.Null);
            log.AddLeg(10, 8, 4, null);
            Assert.That(chain.legs[0].startHours, Is.EqualTo(9.0), "the first leg runs from casting off");
        }

        [Test]
        public void ReadingsWithNoCompassBlindTheReckoningUntilTheNextLeg()
        {
            var log = new DeadReckoningLog();
            Assert.That(log.NoteNoCompass(1), Is.False, "nothing to blind without a chain");
            log.OnFix(0, true, 20f, true, 30f, "v");
            log.AddLeg(1, 0, 5, null);
            Assert.That(log.NoteNoCompass(2), Is.True);
            log.NoteNoCompass(3);
            Assert.That(log.NoCompassSince, Is.EqualTo(2.0), "since the first blind reading");

            var copy = new DeadReckoningLog();
            copy.Restore(log.Snapshot());
            Assert.That(copy.NoCompassSince, Is.EqualTo(2.0));

            // The compass is back: the next leg covers the blind stretch, on the heading then.
            log.AddLeg(4, 8, 5, null);
            Assert.That(log.NoCompassSince, Is.EqualTo(0.0));
            Assert.That(log.Open.legs.Last().startHours, Is.EqualTo(1.0));

            log.NoteNoCompass(5);
            log.OnFix(6, true, 21f, true, 31f, "v");
            Assert.That(log.NoCompassSince, Is.EqualTo(0.0), "a new chain sees again");
            log.NoteNoCompass(7);
            log.ArriveAt("isle:a");
            Assert.That(log.NoCompassSince, Is.EqualTo(0.0), "the island is the anchor now");
        }

        [Test]
        public void AChangeOfVesselEndsTheChain()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v");
            Assert.That(log.EndChain(), Is.True);
            Assert.That(log.Open, Is.Null);
            Assert.That(log.AddLeg(1, 0, 5, null), Is.False);
            Assert.That(log.EndChain(), Is.False);
        }

        [Test]
        public void SegmentsMergeRunsOnOnePoint()
        {
            var chain = new DeadReckoningChainSaveData();
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 0, endHours = 1, point = 0, knots = 7 });
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 1, endHours = 2, point = 0, knots = 7 });
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 2, endHours = 3, point = 8, knots = 0 }); // no way made
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 3, endHours = 4, point = 8, knots = 14 });
            var pts = DeadReckoningRules.Segments(chain);
            Assert.That(pts.Length, Is.EqualTo(4));
            Assert.That(pts[0], Is.EqualTo(0f).Within(1e-6));
            Assert.That(pts[1], Is.EqualTo(14 * Deg).Within(1e-6));
            Assert.That(pts[2], Is.EqualTo(14 * Deg).Within(1e-6));
            Assert.That(pts[3], Is.EqualTo(14 * Deg).Within(1e-6));
        }

        [Test]
        public void SegmentsMarkEveryLegInsideARun()
        {
            var chain = new DeadReckoningChainSaveData();
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 0, endHours = 1, point = 0, knots = 7 });
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 1, endHours = 2, point = 0, knots = 7 });
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 2, endHours = 3, point = 0, knots = 7 });
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 3, endHours = 4, point = 8, knots = 0 }); // no way made
            chain.legs.Add(new DeadReckoningLegSaveData { startHours = 4, endHours = 5, point = 8, knots = 14 });
            var pts = DeadReckoningRules.Segments(chain, out float[] ticks, out int[] counts);
            Assert.That(pts.Length, Is.EqualTo(4));
            Assert.That(counts, Is.EqualTo(new[] { 2, 0 }), "two readings inside the northward run, none in the eastward one");
            Assert.That(ticks.Length, Is.EqualTo(4));
            Assert.That(ticks[0], Is.EqualTo(0f).Within(1e-6));
            Assert.That(ticks[1], Is.EqualTo(7 * Deg).Within(1e-6));
            Assert.That(ticks[3], Is.EqualTo(14 * Deg).Within(1e-6));
            Assert.That(pts[1], Is.EqualTo(21 * Deg).Within(1e-6));
            // One time a drawn point (segment end or mark), so a chart can count readings between track days.
            Assert.That(DeadReckoningRules.PointHours(chain), Is.EqualTo(new double[] { 1, 2, 3, 5 }));
        }

        [Test]
        public void PruneForgetsOnlyOldClosedChains()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 0f, true, 0f, "v");
            log.AddLeg(5, 0, 5, null);
            log.OnFix(1000, true, 0f, true, 0f, "v");
            log.AddLeg(1001, 0, 5, null);
            Assert.That(log.Prune(1001, 720), Is.EqualTo(1));
            Assert.That(log.Chains.Count, Is.EqualTo(1));
            Assert.That(log.Prune(5000, 720), Is.EqualTo(0), "the open chain stays");
        }

        [Test]
        public void SnapshotRoundTrips()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 1f, true, 2f, "v");
            log.AddLeg(1, 3, 4, "Ann");
            log.ArriveAt("isle:c");
            var copy = new DeadReckoningLog();
            copy.Restore(log.Snapshot());
            Assert.That(copy.Chains.Count, Is.EqualTo(1));
            Assert.That(copy.PendingIsland, Is.EqualTo("isle:c"));
            copy.CastOff(2, "v", false, 0f, 0f);
            Assert.That(copy.Open.id, Is.EqualTo(2));
        }

        private static NavigatorMapSaveData Map(NavigatorMapReckoning reckoning, bool keepCurrent = true) => new NavigatorMapSaveData
        {
            centerLatitude = 20f, centerLongitude = 30f, spanDegrees = 1f,
            settings = new NavigatorMapSettings { reckoning = reckoning, keepCurrent = keepCurrent },
        };

        private static bool AtAnchor(DeadReckoningChainSaveData c, out bool sketch, out float lat, out float lon)
        {
            sketch = false;
            lat = c.anchorLatitude;
            lon = c.anchorLongitude;
            return c.anchorAbsolute;
        }

        [Test]
        public void MapsShowChainsInTheirWindowAndFrame()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v");
            log.AddLeg(2, 0, 5, null);
            log.OnFix(200, true, 20f, true, 30f, "v");
            log.AddLeg(201, 8, 5, null);
            log.OnFix(202, true, 50f, true, 50f, "v"); // far outside the frame
            log.AddLeg(203, 8, 5, null);
            log.OnFix(204, true, 20f, true, 30f, "v"); // no way made yet

            var three = NavigatorMapRules.ReckoningFor(Map(NavigatorMapReckoning.ThreeDays), log.Chains, 204, AtAnchor);
            Assert.That(three.Select(r => r.chainId), Is.EqualTo(new[] { 2 }));
            var ten = NavigatorMapRules.ReckoningFor(Map(NavigatorMapReckoning.TenDays), log.Chains, 204, AtAnchor);
            Assert.That(ten.Select(r => r.chainId), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(NavigatorMapRules.ReckoningFor(Map(NavigatorMapReckoning.None), log.Chains, 204, AtAnchor), Is.Empty);
        }

        [Test]
        public void UpdatesRedrawAGrownChainAsOneItem()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v");
            log.AddLeg(1, 0, 5, null);
            var map = Map(NavigatorMapReckoning.ThreeDays);
            NavigatorMapRules.DrawFully(map, null, null, 0, int.MaxValue, m => NavigatorMapRules.ReckoningFor(m, log.Chains, 1, AtAnchor));
            Assert.That(map.reckoning.Count, Is.EqualTo(1));

            var placed = NavigatorMapRules.ReckoningFor(map, log.Chains, 1, AtAnchor);
            Assert.That(NavigatorMapRules.PendingAdditions(map, null, null, int.MaxValue, placed).Count, Is.EqualTo(0));

            log.AddLeg(2, 8, 5, null);
            log.AddLeg(3, 16, 5, null);
            placed = NavigatorMapRules.ReckoningFor(map, log.Chains, 3, AtAnchor);
            var add = NavigatorMapRules.PendingAdditions(map, null, null, int.MaxValue, placed);
            Assert.That(add.Reckonings.Count, Is.EqualTo(1), "one item however many legs");
            NavigatorMapRules.Apply(map, add.Reckonings[0]);
            Assert.That(map.reckoning.Count, Is.EqualTo(1));
            Assert.That(map.reckoning[0].points.Length, Is.EqualTo(6));

            var fixedMap = Map(NavigatorMapReckoning.ThreeDays, keepCurrent: false);
            Assert.That(NavigatorMapRules.PendingAdditions(fixedMap, null, null, int.MaxValue, placed).Count, Is.EqualTo(0));
        }

        [Test]
        public void AChainInkedWithoutLegMarksIsInkedOnceMore()
        {
            var log = new DeadReckoningLog();
            log.OnFix(0, true, 20f, true, 30f, "v");
            log.AddLeg(1, 0, 5, null);
            log.AddLeg(2, 0, 5, null);
            var map = Map(NavigatorMapReckoning.ThreeDays);
            NavigatorMapRules.DrawFully(map, null, null, 0, int.MaxValue, m => NavigatorMapRules.ReckoningFor(m, log.Chains, 2, AtAnchor));
            var placed = NavigatorMapRules.ReckoningFor(map, log.Chains, 2, AtAnchor);
            Assert.That(placed[0].tickCounts, Is.EqualTo(new[] { 1 }));
            Assert.That(NavigatorMapRules.PendingAdditions(map, null, null, int.MaxValue, placed).Count, Is.EqualTo(0));

            // As a save from before leg marks were kept loads it.
            map.reckoning[0].ticks = new float[0];
            map.reckoning[0].tickCounts = new int[0];
            var add = NavigatorMapRules.PendingAdditions(map, null, null, int.MaxValue, placed);
            Assert.That(add.Reckonings.Count, Is.EqualTo(1));
            NavigatorMapRules.Apply(map, add.Reckonings[0]);
            Assert.That(NavigatorMapRules.PendingAdditions(map, null, null, int.MaxValue, placed).Count, Is.EqualTo(0));
        }

        [Test]
        public void ReckoningEntriesStandWithoutTheBoards()
        {
            var ledger = new BoardLedger();
            var e = new BoardSightingSaveData
            {
                source = BoardLedger.ReckoningSource, hint = "Heading", sectors = 16, sector = 4, miles = 40,
                metresPerMile = (float)(BoardLedger.MetresPerDegree / BoardLedger.ChartMilesPerDegree),
                originIsland = "isle:a", destinationIsland = "isle:b", originPort = -1, destinationPort = -1,
            };
            ledger.Record(e);
            ledger.Record(new BoardSightingSaveData { source = BoardLedger.LookoutSource, hint = "Heading", sectors = 16, sector = 4, miles = -1,
                originIsland = "isle:a", destinationIsland = "isle:b", originPort = -1, destinationPort = -1 });
            Assert.That(ledger.Count, Is.EqualTo(2), "a bearing and a reckoning between the same islands both hold");
            Assert.That(ledger.LookoutCount, Is.EqualTo(2));

            var input = new ChartSolverInput();
            ledger.AddTo(input, p => "port:" + p, 0, 0, BoardLedger.IsReckoning);
            var link = input.Links.Single();
            Assert.That(link.Miles, Is.EqualTo(40).Within(1e-6));
            Assert.That(link.Tolerance, Is.EqualTo(13).Within(1e-6));
            Assert.That(link.Sector, Is.EqualTo(4));
        }
    }
}
