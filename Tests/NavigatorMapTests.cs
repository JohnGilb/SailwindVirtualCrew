using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Navigator maps and fix reports (docs/NavigatorMaps.md): the core rules.</summary>
    [TestFixture]
    public class NavigatorMapTests
    {
        private static NavigatorShipLogEntrySaveData Day(int day, float lat, float lon, int readings = 1, double hours = 0) =>
            new NavigatorShipLogEntrySaveData
            {
                localDay = day,
                latitudeSum = lat * readings, latitudeCount = readings,
                longitudeSum = lon * readings, longitudeCount = readings,
                lastReadingHours = hours,
            };

        [Test]
        public void AChartGoesByItsNameElseItsKind()
        {
            var depth = new NavigatorMapSaveData
            {
                settings = new NavigatorMapSettings { kind = NavigatorMapKind.IslandDepth },
                depth = new NavigatorDepthChartSaveData { islandName = "Gold Rock City" },
            };
            Assert.That(NavigatorMapRules.ChartName(new NavigatorMapSaveData()), Is.EqualTo("Navigation Chart"));
            Assert.That(NavigatorMapRules.ChartName(depth), Is.EqualTo("Gold Rock City Depth Chart"));
            Assert.That(NavigatorMapRules.ChartName(new NavigatorMapSaveData { name = "  Home   waters " }), Is.EqualTo("Home waters"));
            Assert.That(NavigatorMapRules.ChartName(new NavigatorMapSaveData { name = "  " }), Is.EqualTo("Navigation Chart"));
        }

        [Test]
        public void AScrollCaseGoesByItsNameElseScrollCase()
        {
            Assert.That(ScrollCaseRules.CaseName(new ScrollCaseSaveData()), Is.EqualTo("scroll case"));
            Assert.That(ScrollCaseRules.CaseName(new ScrollCaseSaveData { name = "Al'Ankh Charts" }), Is.EqualTo("Al'Ankh Charts"));
            Assert.That(ScrollCaseRules.GivenName("  Al'Ankh   Charts "), Is.EqualTo("Al'Ankh Charts"));
            Assert.That(ScrollCaseRules.GivenName("  "), Is.Null);
            Assert.That(ScrollCaseRules.GivenName(" scroll case "), Is.Null, "its own name is no name");
        }

        [Test]
        public void ChartsAreSortedByDistanceFromWhereTheShipIsKnownToBe()
        {
            KnownPlace At(double lat, double lon) => new KnownPlace { HasPosition = true, Latitude = lat, Longitude = lon };
            Assert.That(ScrollCaseRules.Distance(At(30, 10), At(33, 14)), Is.EqualTo(5).Within(1e-9));
            // Positions unknown: by the island each is known from, then by what the boards say of the two.
            var ship = new KnownPlace { Island = "a", East = 1 };
            Assert.That(ScrollCaseRules.Distance(ship, new KnownPlace { Island = "a" }), Is.EqualTo(1).Within(1e-9));
            Assert.That(ScrollCaseRules.Distance(ship, new KnownPlace { Island = "b" }), Is.Null);
            bool Between(string from, string to, out double east, out double north) { east = 4; north = 4; return to == "b"; }
            Assert.That(ScrollCaseRules.Distance(ship, new KnownPlace { Island = "b" }, Between), Is.EqualTo(5).Within(1e-9));
            Assert.That(ScrollCaseRules.Distance(ship, new KnownPlace { Island = "c" }, Between), Is.Null);
            Assert.That(ScrollCaseRules.Distance(ship, At(0, 0)), Is.Null);

            var charts = new[] { "unknown", "far", "near", "unknown too" };
            var sorted = ScrollCaseRules.ClosestFirst(charts, c => c == "far" ? 9.0 : c == "near" ? 1.0 : (double?)null);
            Assert.That(sorted, Is.EqualTo(new[] { "near", "far", "unknown", "unknown too" }));
        }

        private static NavigatorMapSaveData Map(float lat, float lon, float span, NavigatorMapSettings settings = null) =>
            new NavigatorMapSaveData { centerLatitude = lat, centerLongitude = lon, spanDegrees = span, settings = settings ?? new NavigatorMapSettings() };

        [Test]
        public void PaperSizesScaleTheSheet()
        {
            Assert.That(NavigatorMapRules.PaperScale(NavigatorMapPaper.Typical), Is.EqualTo(1f));
            Assert.That(NavigatorMapRules.PaperScale(NavigatorMapPaper.Larger), Is.EqualTo(1.5f));
            Assert.That(NavigatorMapRules.PaperScale(NavigatorMapPaper.Huge), Is.EqualTo(2f));
            Assert.That(NavigatorMapRules.PaperScale(NavigatorMapPaper.Small), Is.EqualTo(0.75f));
            Assert.That(NavigatorMapRules.PaperScale(NavigatorMapPaper.Tiny), Is.EqualTo(0.5f));
            Assert.That(NavigatorMapRules.PaperSizes, Is.EquivalentTo((NavigatorMapPaper[])System.Enum.GetValues(typeof(NavigatorMapPaper))));
            Assert.That(NavigatorMapRules.PaperSizes.Select(NavigatorMapRules.PaperScale), Is.Ordered);
            Assert.That((int)NavigatorMapPaper.Huge, Is.EqualTo(2), "saved as numbers");
            Assert.That(NavigatorMapRules.InkScale(1.5f), Is.EqualTo(1.5f));
            Assert.That(NavigatorMapRules.InkScale(0.5f), Is.InRange(0.6f, 0.8f), "a small sheet's ink is smaller, but not in step");
            // Maps from before paper sizes load as the game's sheet, and a copy keeps its paper.
            Assert.That(new NavigatorMapSettings().paper, Is.EqualTo(NavigatorMapPaper.Typical));
            Assert.That(new NavigatorMapSettings { paper = NavigatorMapPaper.Huge }.Clone().paper, Is.EqualTo(NavigatorMapPaper.Huge));
        }

        [TestCase("island 5 A (clear mind)", "Clear Mind", "A", 5)]
        [TestCase("island 6 A  (lion fang)", "Lion Fang", "A", 6)]
        [TestCase("island 23 M oracle", "Oracle", "M", 23)]
        [TestCase("island 30 rock of despair", "Rock of Despair", null, 30)]
        [TestCase("island 31 Lagoon Fisherman", "Fisherman", "Lagoon", 31)]
        [TestCase("island 32 A (hideout)", "Hideout", "A", 32)]
        [TestCase("island 39 E (onsen)", "Onsen", "E", 39)]
        [TestCase("island 18 M (HappyBay)", "Happy Bay", "M", 18)]
        [TestCase("island 7 A (alchemist's island)", "Alchemist's Island", "A", 7)]
        [TestCase("island 36", "Spectral Isle", null, 36)]
        [TestCase("island 36 ()", "Spectral Isle", null, 36)]
        [TestCase("island 36 M (beacon)", "Beacon", "M", 36)]
        [TestCase("island 42", null, null, 42)]
        [TestCase("island 26 lagoon parent terrain (-1)", "Misty Fragments", "Lagoon", 26)]
        [TestCase("island 26 Lagoon Temple", "Temple", "Lagoon", 26)]
        [TestCase("Island", null, null, -1)]
        public void IslandWorkingNamesParse(string working, string name, string region, int index)
        {
            Assert.That(IslandNames.Parse(working, out string r, out int i), Is.EqualTo(name));
            Assert.That(r, Is.EqualTo(region));
            Assert.That(i, Is.EqualTo(index));
        }

        [Test]
        public void AFixDatesFromItsNewestReading()
        {
            Assert.That(NavigationRules.FixHours(new NavigatorShipLogEntrySaveData { localDay = 4, lastReadingHours = 108.25 }), Is.EqualTo(108.25));
            Assert.That(NavigationRules.FixHours(new NavigatorShipLogEntrySaveData { localDay = 2 }), Is.EqualTo(60.0), "old entries read as local noon");
        }

        [Test]
        public void VoyageTrackMergesVesselLogsByDay()
        {
            var a = new List<NavigatorShipLogEntrySaveData> { Day(1, 10, 10), Day(2, 11, 11, readings: 1) };
            var b = new List<NavigatorShipLogEntrySaveData> { Day(2, 12, 12, readings: 3), Day(3, 13, 13) };
            var merged = NavigationRules.MergeShipLogs(new[] { a, b });
            Assert.That(merged.Select(e => e.localDay), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(merged[1].Latitude, Is.EqualTo(12f), "the day with more readings wins");
            Assert.That(merged[1], Is.Not.SameAs(b[0]), "copies, not the vessel's entries");
        }

        [Test]
        public void DexterityScalesDrawingTime()
        {
            Assert.That(NavigatorMapRules.RedrawSeconds(3), Is.EqualTo(60f));
            Assert.That(NavigatorMapRules.RedrawSeconds(6), Is.EqualTo(30f));
            Assert.That(NavigatorMapRules.RedrawSeconds(1), Is.EqualTo(180f));
            Assert.That(NavigatorMapRules.RedrawSeconds(0), Is.EqualTo(180f), "clamped to Dex 1");
            Assert.That(NavigatorMapRules.AppendSeconds(3, 2), Is.EqualTo(10f));
            Assert.That(NavigatorMapRules.AppendSeconds(6, 1), Is.EqualTo(2.5f));
        }

        [Test]
        public void ProjectionPutsTheCentreInTheMiddle()
        {
            var map = Map(20f, 10f, 4f);
            NavigatorMapRules.Project(map, 20f, 10f, out float u, out float v);
            Assert.That((u, v), Is.EqualTo((0.5f, 0.5f)));
            // The face is wider than tall: the span is its height, and it shows span × aspect across.
            float halfLon = 2f * NavigatorMapRules.Aspect;
            NavigatorMapRules.Project(map, 22f, 10f - halfLon, out u, out v);
            Assert.That(u, Is.EqualTo(0f).Within(1e-5f), "west edge");
            Assert.That(v, Is.EqualTo(1f).Within(1e-5f), "north edge");
            Assert.That(NavigatorMapRules.InFrame(map, 22.5f, 10f), Is.False);
            Assert.That(NavigatorMapRules.InFrame(map, 20f, 12.2f), Is.True, "wider than the span east and west");
            Assert.That(NavigatorMapRules.InFrame(map, 20f, 10f + halfLon + 0.1f), Is.False);
        }

        [Test]
        public void FullDrawingKeepsTheHistoryWindowAndTheFrame()
        {
            var track = Enumerable.Range(1, 15).Select(d => Day(d, 20f, 10f)).ToList();
            track.Add(Day(16, 40f, 40f)); // off the map
            var islands = new List<KnownIsland>
            {
                new KnownIsland { Key = "a", Label = "Alpha", Latitude = 20.5f, Longitude = 10.5f, HasOutline = true },
                new KnownIsland { Key = "b", Label = "Far", Latitude = 30f, Longitude = 30f },
            };
            var map = Map(20f, 10f, 4f);
            NavigatorMapRules.DrawFully(map, track, islands, 0);
            Assert.That(map.fixes.Select(f => f.localDay), Is.EqualTo(Enumerable.Range(7, 9)), "ten days back from day 16, in frame");
            Assert.That(map.trackHandledThroughDay, Is.EqualTo(16));
            Assert.That(map.islands.Select(i => i.key), Is.EqualTo(new[] { "a" }));
            Assert.That(map.islands[0].outline, Is.True);

            map.settings.coastlines = false;
            NavigatorMapRules.DrawFully(map, track, islands, 0);
            Assert.That(map.islands[0].outline, Is.False, "coastlines off draws a mark");
        }

        [Test]
        public void SinceLastPortStartsOnThePortDay()
        {
            var track = Enumerable.Range(1, 6).Select(d => Day(d, 20f, 10f, hours: d * 24 + 12)).ToList();
            var map = Map(20f, 10f, 4f, new NavigatorMapSettings { history = NavigatorMapHistory.SinceLastPort });
            NavigatorMapRules.DrawFully(map, track, null, 4 * 24 + 16); // in port on day 4, afternoon
            Assert.That(map.fixes.Select(f => f.localDay), Is.EqualTo(new[] { 4, 5, 6 }));
        }

        [Test]
        public void UpdatesOnlyAddNewDaysAndUndrawnIslands()
        {
            var track = new List<NavigatorShipLogEntrySaveData> { Day(1, 20f, 10f), Day(2, 20.2f, 10.2f) };
            var islands = new List<KnownIsland> { new KnownIsland { Key = "a", Label = "Alpha", Latitude = 20.5f, Longitude = 10.5f } };
            var map = Map(20f, 10f, 4f);
            NavigatorMapRules.DrawFully(map, track, islands, 0);
            Assert.That(NavigatorMapRules.PendingAdditions(map, track, islands).Count, Is.EqualTo(0));

            track.Add(Day(3, 20.4f, 10.4f));
            track.Add(Day(4, 50f, 50f)); // outside: handled, not drawn
            islands.Add(new KnownIsland { Key = "b", Label = "Beta", Latitude = 19f, Longitude = 9f });
            islands[0].Latitude = 21f; // the chart moved it: an update leaves it where it was drawn
            var add = NavigatorMapRules.PendingAdditions(map, track, islands);
            Assert.That(add.Fixes.Select(f => f.localDay), Is.EqualTo(new[] { 3 }));
            Assert.That(add.Islands.Select(i => i.key), Is.EqualTo(new[] { "b" }));
            Assert.That(add.HandledThroughDay, Is.EqualTo(4));
            foreach (var f in add.Fixes) NavigatorMapRules.Apply(map, f);
            foreach (var i in add.Islands) NavigatorMapRules.Apply(map, i);
            map.trackHandledThroughDay = add.HandledThroughDay;
            Assert.That(map.islands.First(i => i.key == "a").latitude, Is.EqualTo(20.5f));
            Assert.That(NavigatorMapRules.PendingAdditions(map, track, islands).Count, Is.EqualTo(0));

            map.settings.keepCurrent = false;
            track.Add(Day(5, 20f, 10f));
            Assert.That(NavigatorMapRules.PendingAdditions(map, track, islands).Fixes, Is.Empty, "not kept current");
        }

        [Test]
        public void OldDaysPileUpUntilARedraw()
        {
            var track = Enumerable.Range(1, 12).Select(d => Day(d, 20f, 10f)).ToList();
            var map = Map(20f, 10f, 4f);
            NavigatorMapRules.DrawFully(map, track, null, 0);
            Assert.That(NavigatorMapRules.StaleFixes(map, track, 0), Is.EqualTo(0));
            for (int d = 13; d <= 15; d++)
            {
                track.Add(Day(d, 20f, 10f));
                foreach (var f in NavigatorMapRules.PendingAdditions(map, track, null).Fixes) NavigatorMapRules.Apply(map, f);
                map.trackHandledThroughDay = d;
            }
            Assert.That(map.fixes.Count, Is.EqualTo(13), "kept: days 3..15");
            Assert.That(NavigatorMapRules.StaleFixes(map, track, 0), Is.EqualTo(3), "days 3, 4 and 5 are older than ten days");
            NavigatorMapRules.DrawFully(map, track, null, 0);
            Assert.That(map.fixes.Count, Is.EqualTo(10));
        }

        private static NavigatorShipLogEntrySaveData Session(string name, int day, double hours, float? lat, float? lon, float? reckoned = null, bool night = false) =>
            new NavigatorShipLogEntrySaveData
            {
                name = name, localDay = day, night = night, number = 1, lastReadingHours = hours,
                latitudeSum = lat ?? 0f, latitudeCount = lat.HasValue ? 1 : 0, longitudeSum = lon ?? 0f, longitudeCount = lon.HasValue ? 1 : 0,
                hasReckoned = reckoned.HasValue, reckoned = reckoned ?? 0f,
            };

        private static void Ink(NavigatorMapSaveData map, MapAdditions add)
        {
            foreach (var f in add.Fixes) NavigatorMapRules.Apply(map, f);
            map.trackHandledThroughDay = add.HandledThroughDay;
            map.trackHandledThroughHours = add.HandledThroughHours;
        }

        [Test]
        public void ASessionIsInkedWhenItsReadingsAreInAndAgainWhenOneJoins()
        {
            var track = new List<NavigatorShipLogEntrySaveData> { Session("D3-Day-1", 3, 81, 20f, 10f) };
            var map = Map(20f, 10f, 4f);
            NavigatorMapRules.DrawFully(map, track, null, 0);
            Assert.That(map.fixes.Single().name, Is.EqualTo("D3-Day-1"));

            track.Add(Session("D3-Day-2", 3, 84, 20.4f, null, 10.4f));
            Assert.That(NavigatorMapRules.PendingAdditions(map, track, null, "D3-Day-2").Fixes, Is.Empty, "a reading is still waiting");
            Ink(map, NavigatorMapRules.PendingAdditions(map, track, null));
            Assert.That(map.fixes.Select(f => (f.name, f.kind)), Is.EqualTo(new[] { ("D3-Day-1", NavigatorMapFixKind.Position), ("D3-Day-2", NavigatorMapFixKind.Latitude) }));
            Assert.That((map.fixes[1].latitude, map.fixes[1].longitude, map.fixes[1].atEdge), Is.EqualTo((20.4f, 10.4f, false)), "where the reckoning puts it");
            Assert.That(NavigatorMapRules.PendingAdditions(map, track, null).Count, Is.EqualTo(0));

            track[1] = Session("D3-Day-2", 3, 85, 20.4f, 10.6f);
            Ink(map, NavigatorMapRules.PendingAdditions(map, track, null));
            Assert.That(map.fixes.Count, Is.EqualTo(2), "in place of the line");
            Assert.That((map.fixes[1].kind, map.fixes[1].longitude), Is.EqualTo((NavigatorMapFixKind.Position, 10.6f)));
        }

        [Test]
        public void ALoneLatitudeWithNoIdeaOfTheLongitudeGoesAtTheEdge()
        {
            var track = new List<NavigatorShipLogEntrySaveData>
            {
                Session("D3-Night-1", 3, 95, 20.4f, null, night: true),
                Session("D4-Night-1", 4, 119, 30f, null, night: true), // off the sheet
                Session("D5-Day-1", 5, 132, null, 10.2f),
            };
            var map = Map(20f, 10f, 4f);
            NavigatorMapRules.DrawFully(map, track, null, 0);
            Assert.That(map.fixes.Select(f => (f.name, f.kind, f.atEdge)), Is.EqualTo(new[]
                { ("D3-Night-1", NavigatorMapFixKind.Latitude, true), ("D5-Day-1", NavigatorMapFixKind.Longitude, true) }));
        }

        [Test]
        public void AMapFromBeforeSessionsGainsOnlyTheNewOnes()
        {
            var track = new List<NavigatorShipLogEntrySaveData> { Day(1, 20f, 10f, hours: 36), Day(2, 20.1f, 10f, hours: 60) };
            var map = Map(20f, 10f, 4f);
            map.trackHandledThroughDay = 2; // as saved by an older build: no hours
            map.fixes.Add(new NavigatorMapDrawnFix { localDay = 2, hours = 60, latitude = 20.1f, longitude = 10f });
            Assert.That(NavigatorMapRules.PendingAdditions(map, track, null).Count, Is.EqualTo(0));
            track.Add(Session("D2-Day-2", 2, 63, 20.2f, 10.1f));
            Ink(map, NavigatorMapRules.PendingAdditions(map, track, null));
            Assert.That(map.fixes.Select(f => f.name), Is.EqualTo(new[] { null, "D2-Day-2" }), "the same day, later");
        }

        [Test]
        public void OnlyANightsLoneLatitudeIsNoFixToReport()
        {
            Assert.That(NavigationRules.CountsAsFix(Session("D3-Night-1", 3, 95, 20f, null, night: true)), Is.False);
            Assert.That(NavigationRules.CountsAsFix(Session("D3-Night-1", 3, 95, 20f, 10f, night: true)), Is.True);
            Assert.That(NavigationRules.CountsAsFix(Session("D3-Day-1", 3, 84, 20f, null)), Is.True);
        }

        [TestCase(0.0, "north")]
        [TestCase(22.5, "north-north-east")]
        [TestCase(30.0, "north-north-east")]
        [TestCase(90.0, "east")]
        [TestCase(200.0, "south-south-west")]
        [TestCase(350.0, "north")]
        public void CompassPoints(double bearing, string name)
        {
            Assert.That(NavigatorMapRules.Compass16(bearing), Is.EqualTo(name));
        }

        [Test]
        public void BearingAndDistance()
        {
            Assert.That(NavigatorMapRules.Bearing(0, 0, 1, 0), Is.EqualTo(0).Within(1e-6));
            Assert.That(NavigatorMapRules.Bearing(0, 0, 0, 1), Is.EqualTo(90).Within(1e-6));
            Assert.That(NavigatorMapRules.Bearing(0, 0, -1, -1), Is.EqualTo(225).Within(1e-6));
            Assert.That(NavigatorMapRules.DistanceMiles(0, 0, 1, 0), Is.EqualTo(140).Within(1e-4), "game miles: one degree is 9000 m, a mile 64.3 m");
        }

        [Test]
        public void CoordinatesAreSaidToTheNavigatorsPrecision()
        {
            Assert.That(NavigatorMapRules.SayCoordinate(22.24f, true, 0f), Is.EqualTo("22°15'N"), "to 15 minutes even without error");
            Assert.That(NavigatorMapRules.SayCoordinate(15.25f, false, 0f), Is.EqualTo("15°15'E"));
            Assert.That(NavigatorMapRules.SayCoordinate(-3.5f, false, 0.25f), Is.EqualTo("3°30'W"));
            Assert.That(NavigatorMapRules.SayCoordinate(22.24f, true, 0.5f), Is.EqualTo("22°15'N"), "to 15 minutes");
            Assert.That(NavigatorMapRules.SayCoordinate(22.13f, true, 0.25f), Is.EqualTo("22°15'N"));
            Assert.That(NavigatorMapRules.SayCoordinate(22.9f, true, 0f), Is.EqualTo("23°00'N"), "rounds up into the next degree");
            Assert.That(NavigatorMapRules.SayCoordinate(22.6f, true, 1f), Is.EqualTo("about 23 north"));
            Assert.That(NavigatorMapRules.SayCoordinate(-0.2f, true, 5f), Is.EqualTo("about 0 south"));
        }

        [Test]
        public void AgesAndSpeedsInWords()
        {
            Assert.That(NavigatorMapRules.SayAge(0.5), Is.EqualTo("within the hour"));
            Assert.That(NavigatorMapRules.SayAge(1.2), Is.EqualTo("an hour ago"));
            Assert.That(NavigatorMapRules.SayAge(3.1), Is.EqualTo("three hours ago"));
            Assert.That(NavigatorMapRules.SayAge(25), Is.EqualTo("yesterday"));
            Assert.That(NavigatorMapRules.SayAge(50), Is.EqualTo("two days ago"));
            Assert.That(NavigatorMapRules.SayKnots(3.4), Is.EqualTo("about 3½ knots"));
            Assert.That(NavigatorMapRules.SayKnots(0.1), Is.EqualTo("barely a knot"));
            Assert.That(NavigatorMapRules.SayKnots(1.1), Is.EqualTo("about 1 knot"));
            Assert.That(NavigatorMapRules.SayKnots(0.46), Is.EqualTo("about half a knot"));
        }
    }
}
