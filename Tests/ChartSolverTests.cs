using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// The board solver on the slot 12 save's three boards (Gold Rock City, Al'Ankh Academy, Neverdin, day 8), as in
    /// docs/mockups/ScrambledSeasCharting.html.
    /// </summary>
    public class ChartSolverTests
    {
        private const double Mpd = 140;
        private static readonly Dictionary<string, double[]> Ports = new Dictionary<string, double[]>
        {
            { "gr", new[] { 25.7208, -2.7356 } }, { "ac", new[] { 26.1549, -2.5357 } }, { "nv", new[] { 24.4873, -2.5330 } },
            { "an", new[] { 24.2493, -2.2608 } }, { "ab", new[] { 25.8543, -2.0467 } }, { "al", new[] { 24.8628, -2.4011 } },
            { "oa", new[] { 25.0824, -3.2620 } }, { "hb", new[] { 26.2479, -5.9741 } }, { "ch", new[] { 41.5581, -6.1472 } },
            { "ff", new[] { 38.2910, -8.7628 } },
        };

        // destination, miles shown, SS heading degrees
        private static readonly Dictionary<string, object[][]> Boards = new Dictionary<string, object[][]>
        {
            { "gr", new[] { B("ac", 67, 24.7), B("ab", 98, 79.0), B("oa", 116, 219.5), B("al", 129, 158.7), B("nv", 175, 170.7), B("an", 216, 162.1),
                            B("hb", 459, 279.2), B("ff", 1951, 334.4), B("ch", 2267, 347.8) } },
            { "ac", new[] { B("gr", 67, 204.7), B("ab", 80, 121.6), B("oa", 181, 214.1), B("al", 182, 174.1), B("nv", 233, 179.9), B("an", 269, 171.8) } },
            { "nv", new[] { B("an", 51, 131.2), B("al", 56, 19.3), B("oa", 132, 309.2), B("gr", 175, 350.7), B("ab", 203, 19.6), B("ac", 233, 359.9) } },
        };

        private static object[] B(string d, int mi, double deg) => new object[] { d, mi, deg };

        private static double X(string id) => (Ports[id][1] - Ports["gr"][1]) * Mpd;
        private static double Y(string id) => (Ports[id][0] - Ports["gr"][0]) * Mpd;

        private static ChartSolverInput Input(bool distances = true, bool headings = false, params string[] boards)
        {
            var input = new ChartSolverInput();
            foreach (var o in boards)
                foreach (var e in Boards[o])
                    input.Links.Add(new SolverLink
                    {
                        From = o, To = (string)e[0], Miles = distances ? (double?)(int)e[1] : null, Tolerance = 0.5,
                        Sector = headings ? (int?)((int)System.Math.Round((double)e[2] / 22.5) % 16) : null,
                    });
            return input;
        }

        private static void Fix(ChartSolverInput input, string id, double half, double ex = 0, double ey = 0) =>
            input.Fixes[id] = new SolverFix { X = X(id) + ex, Y = Y(id) + ey, Half = half };

        [Test]
        public void OneBoardIsRings()
        {
            var sol = ChartSolver.Solve(Input(true, false, "gr"));
            Assert.That(sol.Absolute, Is.False);
            Assert.That(sol.Reference, Is.EqualTo("gr"));
            Assert.That(sol.Regions["nv"].Kind, Is.EqualTo(RegionKind.Area));
            Assert.That(sol.Regions["ch"].Kind, Is.EqualTo(RegionKind.Off), "2,267 miles is off the sheet");
            Assert.That(sol.CantSolve, Is.Empty);
            var g = IslandGuessRules.Describe(ChartSolver.GuessFrom(sol, Input(true, false, "gr"), "gr", "ab"));
            Assert.That((g.Kind, g.Distance), Is.EqualTo((IslandGuessKind.DistanceOnly, "98 miles")));
        }

        [Test]
        public void HonestFixesSolveWithoutComplaint()
        {
            double b = 35;   // Intelligence 5: ±0.25°
            var input = Input(true, false, "gr", "ac", "nv");
            Fix(input, "gr", b, 0.9 * b, -0.7 * b);
            Fix(input, "ac", b, -0.8 * b, 0.95 * b);
            Fix(input, "nv", b, 0.6 * b, 0.85 * b);
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.CantSolve, Is.Empty);
            // Good enough for north, not for the mirror: these errors throw Al'Ankh Academy to its mirror image's side.
            Assert.That(sol.NorthKnown && sol.NorthByFixes && !sol.HandednessKnown, Is.True);
            var g = IslandGuessRules.Describe(ChartSolver.GuessFrom(sol, input, "gr", "nv"));
            Assert.That((g.Kind, g.Direction, g.Distance), Is.EqualTo((IslandGuessKind.Toward, "south", "175 miles")).Or.EqualTo((IslandGuessKind.Toward, "south-southeast", "175 miles")));
        }

        [Test]
        public void ThreeSureFixesSettleTheMirror()
        {
            var input = Input(true, false, "gr", "ac", "nv");
            foreach (var id in new[] { "gr", "ac", "nv" }) Fix(input, id, 4);
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.CantSolve, Is.Empty);
            Assert.That(sol.NorthKnown && sol.HandednessKnown, Is.True);
            foreach (var id in new[] { "ab", "oa", "al", "an" })
                Assert.That(NearestTo(sol, id, X(id), Y(id)), Is.LessThan(15), id);
        }

        /// <summary>Miles from a point to the nearest cell of an island's zone.</summary>
        private static double NearestTo(ChartSolution sol, string id, double x, double y)
        {
            double near = double.MaxValue;
            var m = sol.Masks[id];
            for (int i = 0; i < m.Length; i++)
                if (m[i]) near = System.Math.Min(near, System.Math.Sqrt(System.Math.Pow(sol.CellX(i) - x, 2) + System.Math.Pow(sol.CellY(i) - y, 2)));
            return near;
        }

        private static double SquareMiles(ChartSolution sol, string id) => sol.Masks[id].Count(v => v) * sol.Cell * sol.Cell;

        [TestCase(new[] { "gr" }, 73)]
        [TestCase(new[] { "gr", "ac" }, 73)]
        [TestCase(new[] { "gr", "nv" }, 43)]
        [TestCase(new[] { "gr", "ac", "nv" }, 35)]
        public void FixesNeverSmearTheSketch(string[] fixedPorts, double half)
        {
            // Rough fixes move the whole shape; they don't widen any island's zone within it.
            ChartSolverInput Make()
            {
                var input = Input(true, false, "gr", "ac", "nv");
                input.PreferredReference = "gr";
                Bearing(input, "ac", "gr");
                input.X0 = input.Y0 = -600; input.X1 = input.Y1 = 600; input.Cell = 6;
                return input;
            }
            var sketch = ChartSolver.Solve(Make());
            var withFixes = Make();
            foreach (var id in fixedPorts) Fix(withFixes, id, half, half * 0.8, -half * 0.7);
            var sol = ChartSolver.Solve(withFixes);
            Assert.That(sol.Absolute, Is.True);
            Assert.That(sol.CantSolve, Is.Empty);
            foreach (var id in new[] { "ab", "oa", "al", "an" })
                Assert.That(SquareMiles(sol, id), Is.LessThanOrEqualTo(SquareMiles(sketch, id) * 1.25 + 400), id);
            // All the fixes are off the same way, so the shape is too, and says by how much it may be.
            Assert.That(sol.PlacementError, Is.InRange(half * 0.9, half * 2));
            Assert.That(sol.Regions["gr"].X, Is.EqualTo(half * 0.8).Within(12));
            Assert.That(sol.Regions["gr"].Y, Is.EqualTo(-half * 0.7).Within(12));
        }

        [Test]
        public void AFixOnALooselyHeldIslandDoesNotSpoilTheBearings()
        {
            // Lookouts settle north and the mirror between them. An island known only to lie on an arc 500 miles off
            // is fixed near one end of it: the arc's middle isn't where the fix has it, so the line between the fixes
            // must not be weighed against them as a sure one.
            ChartSolverInput Make()
            {
                var input = Book();
                input.Links.Add(new SolverLink { From = "gr", To = "loose", Miles = 500, Tolerance = 0.5 });
                input.Links.Add(new SolverLink { From = "an", To = "loose", MaxMiles = 434 });   // 60 degrees either side of Al'Nilem
                return input;
            }
            Assert.That(ChartSolver.Solve(Make()).HandednessByBearing, Is.True, "the case needs bearings that settle the mirror");
            foreach (double bearing in new[] { 110.0, 162, 214 })
            {
                var input = Make();
                Fix(input, "gr", 43);
                double t = bearing * System.Math.PI / 180;
                input.Fixes["loose"] = new SolverFix { X = input.Fixes["gr"].X + 500 * System.Math.Sin(t), Y = input.Fixes["gr"].Y + 500 * System.Math.Cos(t), Half = 43 };
                var sol = ChartSolver.Solve(input);
                Assert.That(sol.HandednessByBearing && sol.NorthByBearing, Is.True, "loose island fixed at " + bearing);
                Assert.That(sol.CantSolve, Is.Empty, "loose island fixed at " + bearing);
            }
        }

        [Test]
        public void TheMirrorIsWarnedOfOnlyWhenOneSideIsDrawn()
        {
            foreach (bool fixedToo in new[] { false, true })
            {
                // Two boards: each island shows both its sides, so the chart is its own mirror image.
                var both = Input(true, false, "gr", "nv");
                both.PreferredReference = "gr";
                Bearing(both, "ac", "gr");
                if (fixedToo) Fix(both, "gr", 43);
                var sol = ChartSolver.Solve(both);
                Assert.That(sol.NorthKnown && !sol.HandednessKnown && !sol.MayBeMirrored, Is.True);
                double ux = sol.AxisUx, uy = sol.AxisUy;
                foreach (var id in new[] { "ab", "oa" })
                {
                    var m = sol.Masks[id];
                    var side = Enumerable.Range(0, m.Length).Where(i => m[i]).Select(i => ux * (sol.CellY(i) - sol.AxisY) - uy * (sol.CellX(i) - sol.AxisX)).ToList();
                    Assert.That(side.Any(v => v > 12) && side.Any(v => v < -12), Is.True, id + " shows on both sides");
                }

                // A third board off their line: a side is picked, and the other isn't drawn.
                var one = Input(true, false, "gr", "nv", "ac");
                one.PreferredReference = "gr";
                one.Links.Add(new SolverLink { From = "oa", To = "gr", Miles = 116, Tolerance = 0.5 });
                one.Links.Add(new SolverLink { From = "oa", To = "ab", Miles = 202, Tolerance = 0.5 });
                Bearing(one, "ac", "gr");
                if (fixedToo) Fix(one, "gr", 43);
                sol = ChartSolver.Solve(one);
                Assert.That(sol.MirroredBy, Is.Not.Null);
                Assert.That(sol.MayBeMirrored, Is.True);
            }
        }

        [Test]
        public void FarClustersAreEachSetDownOnTheirOwnFixes()
        {
            // Fire Fish Town's waters, 1,951 miles off, hang on its own fix, not on a ring from Gold Rock City.
            var input = Input(true, false, "gr", "ac", "nv");
            input.PreferredReference = "gr";
            input.Links.Add(new SolverLink { From = "ff", To = "kb", Miles = 101, Tolerance = 0.5 });
            input.Links.Add(new SolverLink { From = "ff", To = "kb", Sector = 6, Sectors = 16, MaxMiles = 466.7 });
            input.Links.Add(new SolverLink { From = "ff", To = "ch", Miles = 586, Tolerance = 0.5 });
            Fix(input, "gr", 43, 20, 10);
            Fix(input, "ff", 43, -25, 30);
            ChartSheet.Apply(input, "gr");
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.CantSolve, Is.Empty);
            // Kicia Bay: 101 miles south-east of where the fix has Fire Fish Town.
            double fx = X("ff") - 25, fy = Y("ff") + 30, side = 101 / System.Math.Sqrt(2);
            Assert.That(NearestTo(sol, "kb", fx + side, fy - side), Is.LessThan(12));
            Assert.That(SquareMiles(sol, "kb"), Is.LessThan(5000));

            // A chart of those waters alone says the same.
            var fine = ChartSolver.Refine(sol, input, fx - 300, fx + 300, fy - 300, fy + 300, 6);
            Assert.That(NearestTo(fine, "kb", fx + side, fy - side), Is.LessThan(12));
        }

        [Test]
        public void AnIslandRingedFromTwoClustersAllowsForBothFixes()
        {
            // Chronos by boards from either end, each far past one shape's reach: the two fixes' errors mustn't empty it.
            var input = Input(true, false, "gr", "nv");
            input.PreferredReference = "gr";
            input.Links.RemoveAll(l => l.To == "ff");
            input.Links.Add(new SolverLink { From = "ff", To = "ch", Miles = 2267 - 1500, Tolerance = 0.5 });
            input.Links.Add(new SolverLink { From = "gr", To = "ff", Miles = 1500, Tolerance = 0.5 });
            input.Fixes["gr"] = new SolverFix { X = 0, Y = -40, Half = 43 };
            input.Fixes["ff"] = new SolverFix { X = 0, Y = 1540, Half = 43 };   // 80 miles too far apart for exact rings to meet
            ChartSheet.Apply(input, "gr");
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.CantSolve, Is.Empty);
            Assert.That(sol.Regions["ch"].Kind, Is.Not.EqualTo(RegionKind.Off));
        }

        [Test]
        public void EveryHatchIsItsOwn()
        {
            Assert.That(Enumerable.Range(0, 5).Select(ChartHatch.Angle), Is.EqualTo(new[] { 45, 135, 0, 90, 22.5 }));
            var all = Enumerable.Range(0, ChartHatch.Count).Select(ChartHatch.Angle).ToList();
            Assert.That(all, Is.Unique);
            Assert.That(all.Take(8).All(a => a % 22.5 == 0) && all.Skip(8).All(a => a % 22.5 != 0 && a % 11.25 == 0), Is.True);
            Assert.That(all, Is.All.InRange(0, 179));
            Assert.That(ChartHatch.Spacing(ChartHatch.Count, 9f), Is.GreaterThan(ChartHatch.Spacing(0, 9f)), "coming round again, spaced wider");
        }

        [Test]
        public void ALyingNavigatorShowsUp()
        {
            var input = Input(true, false, "gr", "ac", "nv");
            Fix(input, "gr", 35, 100, -60);      // really Intelligence 3: up to ±105 mi
            Fix(input, "ac", 35, -90, 80);
            Fix(input, "nv", 35, 70, 95);
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.CantSolve, Is.Not.Empty);
        }

        [Test]
        public void HonestFixesAtEverySkillLeaveNoCantSolve()
        {
            foreach (int intel in new[] { 7, 6, 5, 4, 3, 2 })
            {
                double b = NavigationRules.MaxErrorDegrees(intel) * Mpd;
                double half = b + 8; // as the game asks: a port may stand off its island's middle (PortOffsetMiles)
                var input = Input(true, false, "gr", "ac", "nv");
                Fix(input, "gr", half, -b, b);
                Fix(input, "ac", half, b, b);
                Fix(input, "nv", half, b, -b);
                var sol = ChartSolver.Solve(input);
                // Intelligence 2 (±140 mi) can spread a port over most of the sheet: that is "could be anywhere".
                if (intel >= 3)
                    Assert.That(sol.CantSolve.Where(id => sol.Regions[id].Kind != RegionKind.CantSolve || input.Fixes.ContainsKey(id)), Is.Empty, "Intelligence " + intel);
            }
        }

        /// <summary>
        /// A chart's window refined from a coarse sheet: never loses a place the fine sheet keeps (the far rings reach
        /// beyond the window and only take part through the seed), and pins the near islands tighter than the coarse cells.
        /// </summary>
        [Test]
        public void ARefinedWindowIsSoundAndFiner()
        {
            ChartSolverInput Make(double half, double cell)
            {
                var input = Input(true, false, "gr", "ac", "nv");
                Fix(input, "gr", 35, 20, -10);
                Fix(input, "ac", 35, -15, 25);
                Fix(input, "nv", 35, 10, 20);
                input.X0 = input.Y0 = -half;
                input.X1 = input.Y1 = half;
                input.Cell = cell;
                return input;
            }
            var coarseIn = Make(600, 24);
            var coarse = ChartSolver.Solve(coarseIn);
            var direct = ChartSolver.Solve(Make(600, 6));
            const double w = 264;
            var fine = ChartSolver.Refine(coarse, coarseIn, -w, w, -w, w, 6);
            Assert.That((fine.Cell, fine.NX, fine.X0), Is.EqualTo((6.0, 88, -w)));
            Assert.That(fine.NorthKnown, Is.EqualTo(coarse.NorthKnown));

            foreach (var id in new[] { "ab", "oa", "al", "an" })
            {
                var m = fine.Masks[id];
                var d = direct.Masks[id];
                int finer = 0, coarser = 0;
                for (int i = 0; i < d.Length; i++)
                {
                    if (!d[i]) continue;
                    double x = direct.CellX(i), y = direct.CellY(i);
                    if (x <= -w || x >= w || y <= -w || y >= w) continue;
                    int k = (int)((y - fine.Y0) / 6) * fine.NX + (int)((x - fine.X0) / 6);
                    Assert.That(m[k], Is.True, id + " lost (" + x + ", " + y + "), kept by the fine sheet");
                }
                for (int i = 0; i < m.Length; i++) if (m[i]) finer++;
                var cm = coarse.Masks[id];
                for (int i = 0; i < cm.Length; i++)
                    if (cm[i] && System.Math.Abs(coarse.CellX(i)) < w && System.Math.Abs(coarse.CellY(i)) < w) coarser += 16;
                Assert.That(finer, Is.LessThan(coarser), id + ": refined " + finer + " fine cells vs coarse " + coarser);
            }
        }

        [Test]
        public void TwoFixesLeaveTheMirror()
        {
            var input = Input(true, false, "gr", "ac", "nv");
            Fix(input, "gr", 4);    // a navigator of Intelligence 7: fixes to the cell
            Fix(input, "nv", 4);
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.NorthKnown && !sol.HandednessKnown, Is.True);
            Assert.That(sol.HasAxis, Is.True);
            var g = IslandGuessRules.Describe(ChartSolver.GuessFrom(sol, input, "gr", "ab"));
            Assert.That(g.Kind, Is.EqualTo(IslandGuessKind.Either), g.Direction + " / " + g.Direction2);
        }

        [Test]
        public void HeadingOnlyGivesDirectionsWithoutDistance()
        {
            var input = Input(false, true, "gr", "ac", "nv");
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.NorthKnown, Is.True);
            var g = IslandGuessRules.Describe(ChartSolver.GuessFrom(sol, input, "gr", "ab"));
            Assert.That((g.Kind, g.Direction), Is.EqualTo((IslandGuessKind.TowardFar, "east")));
        }

        /// <summary>A lookout's bearing from port, as LookoutBearings records it: a 16-point sector, no further than land can be seen.</summary>
        private static void Bearing(ChartSolverInput input, string from, string to) =>
            input.Links.Add(new SolverLink
            {
                From = from, To = to, Sectors = 16, MaxMiles = 155,
                Sector = (int)System.Math.Round(Deg(X(to) - X(from), Y(to) - Y(from)) / 22.5) % 16,
            });

        private static double Deg(double dx, double dy)
        {
            double d = System.Math.Atan2(dx, dy) * 180 / System.Math.PI;
            return d < 0 ? d + 360 : d;
        }

        [Test]
        public void OneBearingTurnsTheSketchTowardNorth()
        {
            // The boards alone make a crisp sketch; one lookout bearing (Al'Ankh Academy to Gold Rock City) mustn't
            // smear it into rings: it turns the sketch to north, and the mirror is still open.
            var input = Input(true, false, "gr", "ac", "nv");
            input.PreferredReference = "ac";
            Bearing(input, "ac", "gr");
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.Absolute, Is.False);
            Assert.That(sol.RotatedBy, Is.Not.Null, "a rotation was chosen");
            Assert.That(sol.NorthKnown && !sol.HandednessKnown, Is.True);
            Assert.That(sol.CantSolve, Is.Empty);
            // Every board port is drawn as tightly as in the sketch without the bearing (turned, not smeared).
            var plainInput = Input(true, false, "gr", "ac", "nv");
            plainInput.PreferredReference = "ac";
            var plain = ChartSolver.Solve(plainInput);
            foreach (var id in new[] { "ab", "oa", "al", "an" })
            {
                int with = sol.Masks[id].Count(v => v), without = plain.Masks[id].Count(v => v);
                Assert.That(with, Is.LessThanOrEqualTo(without * 1.5 + 10), id + ": " + with + " cells against " + without);
            }
            // Gold Rock City lies on the bearing's point from the reference, 67 miles off.
            var gr = sol.Regions["gr"];
            double gx = gr.X - sol.Regions["ac"].X, gy = gr.Y - sol.Regions["ac"].Y;
            Assert.That(System.Math.Sqrt(gx * gx + gy * gy), Is.EqualTo(67).Within(8));
            double truth = Deg(X("gr") - X("ac"), Y("gr") - Y("ac"));
            double off = System.Math.Abs(((Deg(gx, gy) - truth) % 360 + 540) % 360 - 180);
            Assert.That(off, Is.LessThan(11.25 + 6), "within the point (and a cell)");
        }

        [TestCase("ac", 0, 0)]
        [TestCase("gr", 0, 0)]
        [TestCase("nv", 0, 0)]
        [TestCase("gr", 2400, 6)]
        public void TwoBearingsTellTheSketchFromItsMirror(string reference, double half, double cell)
        {
            // Bearings to Gold Rock City from Al'Ankh Academy (south-southwest) and Albacore Town (west): turned to one,
            // the mirror image would put the other some 135 degrees off. Whichever side the convention picks, the
            // sketch comes out true, the right way round.
            var input = Input(true, false, "gr", "ac", "nv");
            input.PreferredReference = reference;
            // The one sheet as the widest book makes it: as wide as the boards reach, in the same cells.
            if (half > 0) { input.X0 = -half; input.X1 = half; input.Y0 = -half; input.Y1 = half; input.Cell = cell; }
            Bearing(input, "ac", "gr");
            Bearing(input, "ab", "gr");
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.NorthKnown && sol.HandednessKnown && sol.HandednessByBearing, Is.True);
            Assert.That(sol.CantSolve, Is.Empty);
            // Each island's zone reaches where it truly lies (zones far out are wide arcs, so their centres say little).
            var r = sol.Regions[reference];
            foreach (var id in new[] { "gr", "ac", "nv", "ab", "oa", "al", "an" })
            {
                if (id == reference) continue;
                double ex = X(id) - X(reference), ey = Y(id) - Y(reference), far = System.Math.Sqrt(ex * ex + ey * ey);
                double near = double.MaxValue;
                var m = sol.Masks[id];
                for (int i = 0; i < m.Length; i++)
                    if (m[i]) near = System.Math.Min(near, System.Math.Sqrt(System.Math.Pow(sol.CellX(i) - r.X - ex, 2) + System.Math.Pow(sol.CellY(i) - r.Y - ey, 2)));
                // The turn is good to about a third of a point (some six degrees) at the far island, and a cell or two.
                Assert.That(near, Is.LessThan(far * 0.1 + 15), id + ": nearest of its zone is " + near.ToString("F0") + " miles from where it lies");
            }
        }

        [Test]
        public void OneBearingLeavesTheMirrorOpen()
        {
            var input = Input(true, false, "gr", "ac", "nv");
            Bearing(input, "ac", "gr");
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.NorthKnown && !sol.HandednessKnown && !sol.HandednessByBearing, Is.True);
        }

        /// <summary>The slot's own book (2026-12-05): seven ports' boards and four lookout bearings that settle the mirror.</summary>
        private static ChartSolverInput Book()
        {
            var input = new ChartSolverInput { X0 = -600, X1 = 600, Y0 = -600, Y1 = 600, PreferredReference = "gr" };
            // The book's distance boards, in its order (from, to, miles).
            var boards = new (string, string, int)[]
            {
                ("gr", "ac", 67), ("gr", "oa", 116), ("gr", "ab", 98), ("gr", "al", 129), ("gr", "nv", 175), ("gr", "an", 216), ("gr", "hb", 459),
                ("oa", "nv", 132), ("oa", "gr", 116), ("oa", "al", 124), ("oa", "an", 182), ("oa", "ab", 202), ("oa", "ac", 181),
                ("nv", "an", 51), ("nv", "al", 56), ("nv", "oa", 132), ("nv", "gr", 175), ("nv", "ab", 203), ("nv", "ac", 233),
                ("al", "nv", 56), ("al", "an", 88), ("al", "oa", 124), ("al", "gr", 129), ("al", "ab", 147), ("al", "ac", 182), ("al", "hb", 536),
                ("ac", "ab", 80), ("ac", "gr", 67), ("ac", "oa", 181), ("ac", "al", 182), ("ac", "an", 269), ("ac", "nv", 233),
                ("ab", "ac", 80), ("ab", "gr", 98), ("ab", "al", 147), ("ab", "oa", 202), ("ab", "nv", 203), ("ab", "an", 227),
                ("an", "nv", 51), ("an", "al", 88), ("an", "oa", 182), ("an", "gr", 216), ("an", "ab", 227), ("an", "ac", 270),
            };
            foreach (var (from, to, mi) in boards)
                input.Links.Add(new SolverLink { From = from, To = to, Miles = mi, Tolerance = 0.5 });
            // The lookout's bearings, as the book holds them.
            foreach (var (from, to, sector) in new[] { ("ac", "gr", 9), ("ab", "gr", 12), ("an", "nv", 14), ("an", "gr", 15) })
                input.Links.Add(new SolverLink { From = from, To = to, Sector = sector, Sectors = 16, MaxMiles = 466.7 });
            return input;
        }

        [Test]
        public void TwoFixesTakeTheMirrorFromABearing()
        {
            // The slot's own book (2026-12-05): fixes at Gold Rock City and Al'Nilem, Old Ankh Town's board first, and the
            // lookout's bearing from Albacore Town (west) to Gold Rock City. The convention puts Old Ankh Town east of
            // the line between the fixes, but it lies west: the bearing must choose the side, or Gold Rock City
            // empties into "can't solve".
            var input = Book();
            // The navigator's two sights, each some 30 miles out (Gold Rock City north, Al'Nilem south).
            input.Fixes["gr"] = new SolverFix { X = 0, Y = 0, Half = 43 };
            input.Fixes["an"] = new SolverFix { X = 74.5, Y = -268.4, Half = 43 };
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.CantSolve, Is.Empty);
            Assert.That(sol.HandednessKnown && sol.HandednessByBearing, Is.True);
            Assert.That(sol.Regions["oa"].X, Is.LessThan(sol.Regions["gr"].X), "Old Ankh Town lies west of Gold Rock City");
            Assert.That(sol.Regions["ab"].X, Is.GreaterThan(sol.Regions["gr"].X), "Albacore Town lies east of Gold Rock City");
        }

        [Test]
        public void SketchWithoutFixesHasNoNorth()
        {
            var input = Input(true, false, "gr", "ac", "nv");
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.NorthKnown, Is.False);
            Assert.That(sol.RotatedBy, Is.Not.Null);
            // Al'Ankh Academy is the board port set due east by convention: its place is known, its direction not.
            var g = IslandGuessRules.Describe(ChartSolver.GuessFrom(sol, input, "gr", "ac"));
            Assert.That((g.Kind, g.Distance), Is.EqualTo((IslandGuessKind.NoNorth, "67 miles")));
        }
    }
}
