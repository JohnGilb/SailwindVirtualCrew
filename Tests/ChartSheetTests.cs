using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The one sheet the board book is solved on: fixed cells, as wide as the book can bound an island.</summary>
    public class ChartSheetTests
    {
        private static SolverLink Miles(string a, string b, double mi) => new SolverLink { From = a, To = b, Miles = mi, Tolerance = 0.5 };

        [Test]
        public void ReachesTheFurthestIslandTheBoardsBound()
        {
            var input = new ChartSolverInput();
            input.Links.Add(Miles("gr", "ac", 67));
            input.Links.Add(Miles("ac", "ab", 80));
            input.Links.Add(Miles("gr", "ch", 900));
            // The shortest path bounds an island: ab is within 98 of gr however the 67 and 80 go.
            input.Links.Add(Miles("gr", "ab", 98));
            Assert.That(ChartSheet.HalfFor(input, "gr"), Is.EqualTo(900.5 + ChartSheet.Margin).Within(1e-6));

            ChartSheet.Apply(input, "gr");
            Assert.That((input.Cell, input.X0 % ChartSheet.Cell, input.X1 >= 960), Is.EqualTo((ChartSheet.Cell, 0.0, true)));
        }

        [Test]
        public void NeverNarrowerThanTheLeastNorWiderThanTheMost()
        {
            var input = new ChartSolverInput();
            input.Links.Add(Miles("gr", "ac", 67));
            Assert.That(ChartSheet.HalfFor(input, "gr"), Is.EqualTo(ChartSheet.MinHalf));
            // Bound only beyond the widest sheet (the globe): left off it, not widening it.
            input.Links.Add(Miles("gr", "far", 90000));
            Assert.That(ChartSheet.HalfFor(input, "gr"), Is.EqualTo(ChartSheet.MinHalf));
        }

        [Test]
        public void AnIslandReachingInFromBeyondTakesTheWidestSheet()
        {
            var input = new ChartSolverInput();
            input.Fixes["gr"] = new SolverFix { X = 450, Y = -70, Half = 43 };
            input.Links.Add(Miles("gr", "ac", 67));
            // Bound out to ~2770, past the fine sheet: the sheet reaches it, in coarser cells, rather than cutting its ring short.
            input.Links.Add(Miles("gr", "ch", 2268));
            Assert.That(ChartSheet.HalfFor(input, "gr"), Is.EqualTo(450 + 43 + 2268.5 + ChartSheet.Margin).Within(1e-6));
            ChartSheet.Apply(input, "gr");
            Assert.That(input.Cell, Is.EqualTo(2 * ChartSheet.Cell));
            Assert.That(input.X1 % input.Cell, Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void ReachesGlobalScaleInCoarserCells()
        {
            var input = new ChartSolverInput();
            input.Links.Add(Miles("gr", "far", 9000));
            ChartSheet.Apply(input, "gr");
            Assert.That(input.X1, Is.GreaterThanOrEqualTo(9060));
            // About as many cells as the fine sheet at its widest: the solve costs no more.
            Assert.That(input.X1 / input.Cell, Is.LessThanOrEqualTo(ChartSheet.FineHalf / ChartSheet.Cell + 1));
        }

        [Test]
        public void OnlyANarrowViewOfACoarseSheetIsRefined()
        {
            // A fine sheet needs nothing more.
            Assert.That(ChartSheet.Window(-900, 900, -900, 900, ChartSheet.Cell, 0, 0, 100, 80, out _, out _, out _, out _), Is.False);
            // A harbour chart off-centre on a coarse sheet: its view and room, out to whole coarse cells, inside the sheet.
            Assert.That(ChartSheet.Window(-3504, 3504, -3504, 3504, 12, 500, -200, 120, 100, out double x0, out double x1, out double y0, out double y1), Is.True);
            Assert.That(x0 <= 500 - 120 && x1 >= 500 + 120 && y0 <= -300 && y1 >= -100, Is.True);
            Assert.That(((x0 + 3504) % 12, (x1 - x0) % 12, (y1 - y0) % 12), Is.EqualTo((0.0, 0.0, 0.0)));
            // An ocean chart: the coarse sheet's cells suit it.
            Assert.That(ChartSheet.Window(-3504, 3504, -3504, 3504, 12, 0, 0, 2800, 2400, out _, out _, out _, out _), Is.False);
        }

        [Test]
        public void BearingsBoundBySightAndHeadingsAloneDont()
        {
            var input = new ChartSolverInput();
            input.Links.Add(new SolverLink { From = "gr", To = "seen", Sector = 4, MaxMiles = 155 });
            input.Links.Add(new SolverLink { From = "seen", To = "beyond", Sector = 4 });
            input.Links.Add(Miles("beyond", "further", 3000));
            Assert.That(ChartSheet.HalfFor(input, "gr"), Is.EqualTo(ChartSheet.MinHalf));
        }

        [Test]
        public void FixesAnchorTheSheet()
        {
            var input = new ChartSolverInput();
            input.Fixes["gr"] = new SolverFix { X = 700, Y = -100, Half = 10 };
            input.Links.Add(Miles("gr", "ac", 67));
            // From the fix (700 + 10 out) and on along the link; the reference doesn't matter once fixes are in.
            Assert.That(ChartSheet.HalfFor(input, "elsewhere"), Is.EqualTo(710 + 67.5 + ChartSheet.Margin).Within(1e-6));
        }
    }
}
