using System;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Lookout bearings from port in the board book, and the solver's sight limit on them.</summary>
    public class LookoutBearingTests
    {
        private static BoardSightingSaveData Bearing(string from, string to, int sector, float maxMiles = 155) => new BoardSightingSaveData
        {
            source = BoardLedger.LookoutSource, hint = "Heading", sectors = 16, sector = sector, miles = -1, maxMiles = maxMiles,
            originIsland = from, destinationIsland = to, originPort = -1, destinationPort = -1, originName = from, destinationName = to,
        };

        [Test]
        public void BearingsAreKeptByIslandNotPort()
        {
            var ledger = new BoardLedger();
            // Two islands with no port: both are kept, though their port indexes match.
            ledger.Record(Bearing("scene:1", "scene:2", 2));
            ledger.Record(Bearing("scene:1", "scene:3", 6));
            ledger.Record(new BoardSightingSaveData { source = "Board", originPort = 4, destinationPort = 5, miles = 30 });
            Assert.That(ledger.Count, Is.EqualTo(3));
            Assert.That(ledger.LookoutCount, Is.EqualTo(2));

            // Called again on another point: replaced, not added.
            ledger.Record(Bearing("scene:1", "scene:2", 3));
            Assert.That(ledger.Count, Is.EqualTo(3));
            Assert.That(ledger.Find(Bearing("scene:1", "scene:2", 0)).sector, Is.EqualTo(3));

            // An island can't bear on itself.
            ledger.Record(Bearing("scene:1", "scene:1", 0));
            Assert.That(ledger.Count, Is.EqualTo(3));

            var restored = new BoardLedger();
            restored.Restore(ledger.Snapshot());
            Assert.That((restored.Count, restored.LookoutCount), Is.EqualTo((3, 2)));
        }

        [Test]
        public void AddToUsesIslandKeysAndTheFilter()
        {
            var ledger = new BoardLedger();
            ledger.Record(Bearing("scene:1", "scene:2", 2));
            ledger.Record(new BoardSightingSaveData { source = "Board", originPort = 4, destinationPort = 5, miles = 30, hint = "None" });
            var input = new ChartSolverInput();
            ledger.AddTo(input, p => "port:" + p, 0, 0, BoardLedger.IsLookout);
            Assert.That(input.Links.Count, Is.EqualTo(1), "board entries left out by the filter");
            var l = input.Links[0];
            Assert.That((l.From, l.To, l.Sector, l.Sectors, l.Miles), Is.EqualTo(("scene:1", "scene:2", (int?)2, 16, (double?)null)));
            Assert.That(l.MaxMiles, Is.EqualTo(155).Within(1e-3));

            input = new ChartSolverInput();
            ledger.AddTo(input, p => "port:" + p, 0, 0);
            Assert.That(input.Links.Select(x => x.From), Is.EquivalentTo(new[] { "scene:1", "port:4" }));
        }

        [Test]
        public void BearingFromAFixedPortIsAWedgeWithinSight()
        {
            var input = new ChartSolverInput();
            input.Fixes["here"] = new SolverFix { X = 0, Y = 0, Half = 8 };
            // North-east (sector 2 of 16), no further than 155 chart miles (10 km).
            input.Links.Add(new SolverLink { From = "here", To = "seen", Sector = 2, Sectors = 16, MaxMiles = 155 });
            var sol = ChartSolver.Solve(input);
            Assert.That(sol.Absolute && sol.NorthKnown, Is.True);
            var mask = sol.Masks["seen"];
            Assert.That(mask, Is.Not.Null);
            int cells = 0;
            for (int i = 0; i < mask.Length; i++)
            {
                if (!mask[i]) continue;
                cells++;
                double x = sol.CellX(i), y = sol.CellY(i), d = Math.Sqrt(x * x + y * y);
                Assert.That(d, Is.LessThan(155 + 25), "no further than land can be seen, give or take the grid's slack");
                // Well clear of the port, whose fix box (and the grid's slack) widens the wedge close in.
                if (d > 100)
                {
                    double deg = Math.Atan2(x, y) * 180 / Math.PI;
                    Assert.That(deg, Is.InRange(45 - 11.25 - 15, 45 + 11.25 + 15), "on the north-east point");
                }
            }
            Assert.That(cells, Is.GreaterThan(0));
        }
    }
}
