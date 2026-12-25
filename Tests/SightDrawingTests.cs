using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Ticks, triangles and rings on the chart (docs/CrewApi.md, "On the chart"; step N4b).</summary>
    public class SightDrawingTests
    {
        private const double PerPixel = 1 / 250.0; // a small sheet showing 4 degrees
        private const double Rad = Math.PI / 180;

        private static SightMarkSaveData Straight(double direction, double off = 0) => new SightMarkSaveData
        {
            kind = 4, direction = (float)direction, latitude = (float)(-off * Math.Sin(direction * Rad)), longitude = (float)(off * Math.Cos(direction * Rad)),
        };

        private static SightMarkSaveData To(MeasurementKind kind, double bearing, double away) => new SightMarkSaveData
        {
            kind = (int)kind, direction = (float)((kind == MeasurementKind.Bearing ? bearing : bearing + 90) % 180),
            targetLatitude = (float)(away * Math.Cos(bearing * Rad)), targetLongitude = (float)(away * Math.Sin(bearing * Rad)),
        };

        private static NavigatorMapDrawnFix Fix(SightShape shape, params SightMarkSaveData[] marks) => new NavigatorMapDrawnFix
        {
            name = "D5-Night-1", shape = (int)shape, marks = marks.ToList(),
            kind = shape == SightShape.Line || shape == SightShape.None ? NavigatorMapFixKind.Lines : NavigatorMapFixKind.Position,
        };

        private static double Length((double Latitude, double Longitude)[] line) =>
            Enumerable.Range(1, line.Length - 1).Sum(i => Math.Sqrt(Math.Pow(line[i].Latitude - line[i - 1].Latitude, 2) + Math.Pow(line[i].Longitude - line[i - 1].Longitude, 2))) / PerPixel;

        [Test]
        public void NothingNewForOurOwnFixes()
        {
            var drawing = SightDrawing.Of(new NavigatorMapDrawnFix { latitude = 3 }, PerPixel);
            Assert.That((drawing.Lines.Count, drawing.Ring), Is.EqualTo((0, 0.0)));
        }

        [Test]
        public void TwoLinesAreTicksThroughTheDot()
        {
            var drawing = SightDrawing.Of(Fix(SightShape.Crossing, Straight(20), Straight(110)), PerPixel);
            Assert.That(drawing.Lines, Has.Count.EqualTo(2));
            foreach (var line in drawing.Lines)
            {
                Assert.That(Length(line), Is.EqualTo(40).Within(0.01));
                Assert.That((line[0].Latitude + line[1].Latitude, line[0].Longitude + line[1].Longitude), Is.EqualTo((0.0, 0.0)));
            }
            Assert.That(drawing.Ring, Is.EqualTo(0));
        }

        [Test]
        public void ThreeLinesAreTheirTriangle()
        {
            var marks = new[] { Straight(0, 0.1), Straight(60, -0.1), Straight(120, 0.1) };
            var drawing = SightDrawing.Of(Fix(SightShape.Triangle, marks), PerPixel);
            Assert.That(drawing.Lines, Has.Count.EqualTo(3));
            // Closed: each corner belongs to two sides, and each side lies along its line.
            var corners = drawing.Lines.SelectMany(l => new[] { l.First(), l.Last() }).GroupBy(c => (Math.Round(c.Latitude, 6), Math.Round(c.Longitude, 6))).ToList();
            Assert.That(corners.Select(c => c.Count()), Is.EqualTo(new[] { 2, 2, 2 }));
            for (int i = 0; i < 3; i++)
                foreach (var c in drawing.Lines[i])
                    Assert.That((c.Latitude - marks[i].latitude) * Math.Sin(marks[i].direction * Rad) - (c.Longitude - marks[i].longitude) * Math.Cos(marks[i].direction * Rad), Is.EqualTo(0).Within(1e-6));
        }

        [Test]
        public void ATriangleUnderTheDotIsTicks()
        {
            var drawing = SightDrawing.Of(Fix(SightShape.Triangle, Straight(0, 0.01), Straight(60, -0.01), Straight(120, 0.01)), PerPixel);
            Assert.That(drawing.Lines.Select(Length), Is.All.EqualTo(40).Within(0.01));
            drawing = SightDrawing.Of(Fix(SightShape.Triangle, Straight(0, 0.01), Straight(60, -0.01), Straight(120, 0.01)), PerPixel / 10);
            Assert.That(drawing.Lines.Select(Length).Max(), Is.GreaterThan(6), "zoomed in, it shows");
        }

        [Test]
        public void ADistancesSideIsCurved()
        {
            var circle = To(MeasurementKind.Distance, 0, 0.3); // round a place to the north: runs east and west here
            var drawing = SightDrawing.Of(Fix(SightShape.Triangle, circle, Straight(30, 0.15), Straight(150, -0.15)), PerPixel);
            Assert.That(drawing.Lines, Has.Count.EqualTo(3));
            Assert.That(drawing.Lines[0].Length, Is.GreaterThan(3));
            foreach (var p in drawing.Lines[0])
                Assert.That(Math.Sqrt(Math.Pow(p.Latitude - 0.3, 2) + p.Longitude * p.Longitude), Is.EqualTo(0.3).Within(1e-5));
            Assert.That(drawing.Lines[1].Concat(drawing.Lines[2]).Min(c => Math.Abs(c.Latitude - drawing.Lines[0][0].Latitude) + Math.Abs(c.Longitude - drawing.Lines[0][0].Longitude)), Is.LessThan(1e-5), "the corners meet");
        }

        [Test]
        public void FourOrMoreHaveARingThatTouchesTheFurthest()
        {
            var fix = Fix(SightShape.Ring, Straight(0, 0.1), Straight(50, 0.03), Straight(90, -0.05), Straight(140, 0.12));
            var drawing = SightDrawing.Of(fix, PerPixel);
            Assert.That((drawing.Lines.Count, Math.Round(drawing.Ring, 5)), Is.EqualTo((4, 0.12)));
            Assert.That(SightDrawing.Of(fix, PerPixel * 10).Ring, Is.EqualTo(0), "lost under the dot");
        }

        [Test]
        public void ALineAloneIsShownForWhatItIs()
        {
            var star = SightDrawing.Of(Fix(SightShape.Line, Straight(70)), PerPixel).Lines.Single();
            Assert.That(Length(star), Is.EqualTo(40).Within(0.01));
            var bearing = SightDrawing.Of(Fix(SightShape.Line, To(MeasurementKind.Bearing, 45, 0.5)), PerPixel).Lines.Single();
            Assert.That(bearing[0].Latitude, Is.EqualTo(0.5 * Math.Cos(45 * Rad)).Within(1e-6), "from the target");
            Assert.That(Length(bearing), Is.EqualTo(125 + 20).Within(0.01), "to a little past the ship");
            var arc = SightDrawing.Of(Fix(SightShape.Line, To(MeasurementKind.Distance, 0, 1)), PerPixel).Lines.Single();
            Assert.That(Length(arc), Is.EqualTo(250 * 30 * Rad).Within(0.5), "30 degrees of it");
            var small = SightDrawing.Of(Fix(SightShape.Line, To(MeasurementKind.Distance, 0, 0.02)), PerPixel).Lines.Single();
            Assert.That(Math.Abs(small.First().Latitude - small.Last().Latitude) + Math.Abs(small.First().Longitude - small.Last().Longitude), Is.LessThan(1e-9), "a circle that small is drawn whole");
        }

        [Test]
        public void ALineOnTheTrackIsInkedAndThenReplacedByTheFix()
        {
            var map = new NavigatorMapSaveData { centerLatitude = 0, centerLongitude = 0, spanDegrees = 4 };
            var line = new NavigatorShipLogEntrySaveData { name = "D5-Night-1", localDay = 5, night = true, number = 1, lastReadingHours = 140, marks = new List<SightMarkSaveData> { Straight(70) }, shape = 1 };
            var track = new List<NavigatorShipLogEntrySaveData> { line };
            var drawn = NavigatorMapRules.PendingAdditions(map, track, null).Fixes.Single();
            Assert.That((drawn.kind, drawn.name, drawn.atEdge, drawn.marks.Count), Is.EqualTo((NavigatorMapFixKind.Lines, "D5-Night-1", false, 1)));
            NavigatorMapRules.Apply(map, drawn);
            map.trackHandledThroughHours = 140;
            var fixedNow = line.Clone();
            fixedNow.latitudeSum = 0.1f; fixedNow.latitudeCount = 1; fixedNow.longitudeSum = 0.1f; fixedNow.longitudeCount = 1;
            fixedNow.marks = new List<SightMarkSaveData> { Straight(70), Straight(160) }; fixedNow.shape = 2; fixedNow.lastReadingHours = 141;
            NavigationRules.RecordInShipLog(track, fixedNow);
            NavigatorMapRules.Apply(map, NavigatorMapRules.PendingAdditions(map, track, null).Fixes.Single());
            Assert.That(map.fixes.Select(f => (f.kind, f.marks.Count)), Is.EqualTo(new[] { (NavigatorMapFixKind.Position, 2) }));
            NavigatorMapRules.DrawFully(map, track, null, 0);
            Assert.That(map.fixes.Single().marks, Has.Count.EqualTo(2), "a redraw has them too");
        }
    }
}
