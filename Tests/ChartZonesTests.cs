using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>What the printed charts give the solver, and which of its zones a course can be set for.</summary>
    public class ChartZonesTests
    {
        private static ChartSolverInput Sheet(params SolverLink[] links) =>
            new ChartSolverInput { Links = links.ToList(), X0 = -600, X1 = 600, Y0 = -600, Y1 = 600, Cell = 6 };

        private static SolverLink Link(string from, string to, double miles, int? sector = null) =>
            new SolverLink { From = from, To = to, Miles = miles, Tolerance = 0.5, Sector = sector };

        private static Dictionary<string, ZoneCentre> Centres(ChartSolverInput input) => ChartSolver.ZoneCentres(ChartSolver.Solve(input), input);

        [Test]
        public void RegionalMapsNeedAWorldMap()
        {
            Assert.That(PrintedCharts.Places(new[] { PrintedCharts.AlAnkhMap, PrintedCharts.EmeraldMap, PrintedCharts.AestrinMap }), Is.Empty);
        }

        [Test]
        public void WorldMapNamesSevenIslandsExactly()
        {
            var places = PrintedCharts.Places(new[] { PrintedCharts.WorldMap });
            Assert.That(places.All(p => p.Exact), Is.True);
            Assert.That(places.Select(p => p.Name), Is.EquivalentTo(new[]
                { "Fort Aestrin", "Mount Malefic", "Happy Bay", "New Port", "Dragon Cliffs", "Gold Rock City", "Oasis" }));
        }

        [Test]
        public void RegionalMapAddsItsOtherIslandsRoughly()
        {
            var places = PrintedCharts.Places(new[] { PrintedCharts.WorldMap, PrintedCharts.EmeraldMap });
            Assert.That(places.Select(p => p.Index), Is.Unique);
            Assert.That(places.Single(p => p.Name == "New Port").Exact, Is.True);
            Assert.That(places.Where(p => !p.Exact).Select(p => p.Name), Is.EquivalentTo(new[]
                { "Sanctuary", "Crab Beach", "Sage Hills", "Serpent Isle", "Dead Cove", "Turtle Island", "Pondering Peak" }));
        }

        [TestCase(119)]
        [TestCase(139)]
        [TestCase(165)]
        public void OtherMapsSayNothing(int prefab)
        {
            Assert.That(PrintedCharts.Places(new[] { PrintedCharts.WorldMap, prefab }).Count, Is.EqualTo(7));
        }

        [Test]
        public void MarkedIslandIsASmallZoneAboutItsPlace()
        {
            var input = Sheet();
            input.TrueSheet = true;
            input.Fixes["gr"] = new SolverFix { X = 0, Y = 0 };
            input.Boxes["nv"] = SolverBox.Around(-83.3, -29.9, 14);
            var centres = Centres(input);
            Assert.That(centres.Keys, Is.EqualTo(new[] { "nv" }), "a fix isn't a zone");
            Assert.That(centres["nv"].X, Is.EqualTo(-83.3).Within(3));
            Assert.That(centres["nv"].Y, Is.EqualTo(-29.9).Within(3));
            Assert.That(centres["nv"].Radius, Is.InRange(8, 18));
        }

        [Test]
        public void MarkedIslandKeepsItsZoneOnACoarseSheet()
        {
            var input = Sheet();
            input.Cell = 60;
            input.TrueSheet = true;
            input.Boxes["nv"] = SolverBox.Around(-83.3, -29.9, 14);
            Assert.That(Centres(input).ContainsKey("nv"), Is.True);
        }

        [Test]
        public void BoardsAndMarksTogetherNarrowAnIsland()
        {
            // Two exact ports and a distance from each: two places; a zone about one of them settles which.
            var input = Sheet(Link("a", "x", 100), Link("b", "x", 100));
            input.TrueSheet = true;
            input.Fixes["a"] = new SolverFix { X = -60, Y = 0 };
            input.Fixes["b"] = new SolverFix { X = 60, Y = 0 };
            Assert.That(Centres(input), Is.Empty, "either side of the line");
            input.Boxes["x"] = SolverBox.Around(0, 80, 60);
            Assert.That(Centres(input)["x"].Y, Is.EqualTo(80).Within(12));
        }

        [Test]
        public void ARingIsNoDestination()
        {
            var input = Sheet(Link("a", "x", 200));
            input.Fixes["a"] = new SolverFix { X = 0, Y = 0, Half = 8 };
            Assert.That(ChartSolver.Solve(input).Regions["x"].Kind, Is.EqualTo(RegionKind.Area));
            Assert.That(Centres(input), Is.Empty);
        }

        [Test]
        public void ADistanceAndAHeadingAre()
        {
            var input = Sheet(Link("a", "x", 200, 4));
            input.Fixes["a"] = new SolverFix { X = 0, Y = 0, Half = 8 };
            var x = Centres(input)["x"];
            Assert.That(x.X, Is.EqualTo(198).Within(8));
            Assert.That(x.Y, Is.EqualTo(0).Within(8));
        }

        [Test]
        public void AZoneOffTheEdgeOfTheSheetIsNot()
        {
            var input = Sheet(new SolverLink { From = "a", To = "x", Sector = 4 });
            input.Fixes["a"] = new SolverFix { X = 0, Y = 0, Half = 8 };
            Assert.That(Centres(input), Is.Empty);
        }

        [Test]
        public void AShapeTurnedByConventionIsNot()
        {
            // One fix, three distances: the shape is known and drawn, but nothing says which way it lies.
            var links = new[] { Link("a", "b", 120), Link("a", "c", 160), Link("b", "c", 200) };
            var input = Sheet(links);
            input.Fixes["a"] = new SolverFix { X = 0, Y = 0, Half = 8 };
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.Regions["b"].Kind, Is.EqualTo(RegionKind.Estimate));
            Assert.That(ChartSolver.ZoneCentres(sol, input), Is.Empty);
        }

        [Test]
        public void ASketchWithNoFixIsNot()
        {
            Assert.That(Centres(Sheet(Link("a", "x", 200, 4))), Is.Empty);
        }
    }
}
