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

        private static BoardSightingSaveData Offer(int from, int to, int day, string source = "Board") =>
            new BoardSightingSaveData { source = source, originPort = from, destinationPort = to, miles = 100, day = day };

        [Test]
        public void AFreshBoardIsCopiedOnlyWhereItGrew()
        {
            var ledger = new BoardLedger();
            var board = new[] { Offer(1, 2, 4), Offer(1, 3, 4) };
            Assert.That(ledger.ToCopy(board, 1, 4, 3).Count, Is.EqualTo(2), "never copied: all of it");
            foreach (var e in board) ledger.Record(e);
            Assert.That(ledger.ToCopy(board, 1, 5, 3), Is.Empty);

            // Price reports came in: far ports are offered the next day.
            var grown = new[] { Offer(1, 2, 5), Offer(1, 3, 5), Offer(1, 20, 5) };
            Assert.That(ledger.ToCopy(grown, 1, 5, 3).Select(e => e.destinationPort), Is.EqualTo(new[] { 20 }));

            // The Captain's own reading counts as held, even where it replaced the navigator's entry.
            ledger.Record(Offer(1, 20, 5, "CaptainNotes"));
            ledger.Record(Offer(1, 2, 5, "CaptainNotes"));
            Assert.That(ledger.ToCopy(grown, 1, 5, 3), Is.Empty);

            Assert.That(ledger.IsFresh(1, 6, 3), Is.True);
            Assert.That(ledger.IsFresh(1, 7, 3), Is.False);
            Assert.That(ledger.ToCopy(grown, 1, 7, 3).Count, Is.EqualTo(3), "stale: all of it again");
        }

        [Test]
        public void CopyingTheSameEntryAgainOnlyMovesItsDay()
        {
            var ledger = new BoardLedger();
            var first = Offer(1, 2, 4);
            first.observer = ""; // as a loaded save may have it
            ledger.Record(first);
            int revision = ledger.Revision;
            ledger.Record(Offer(1, 2, 9));
            Assert.That(ledger.Revision, Is.EqualTo(revision), "says the same");
            Assert.That(ledger.LastCopied(1), Is.EqualTo(9), "but the board is fresh again");
        }

        [Test]
        public void AnyOtherFieldThatChangesCountsAsAChange()
        {
            foreach (var field in typeof(BoardSightingSaveData).GetFields().Where(f => f.Name != "day"))
            {
                var ledger = new BoardLedger();
                ledger.Record(Offer(1, 2, 4));
                int revision = ledger.Revision;
                var e = Offer(1, 2, 4);
                field.SetValue(e, field.FieldType == typeof(string) ? "other" : Convert.ChangeType(7, field.FieldType));
                ledger.Record(e);
                Assert.That(ledger.Revision, Is.GreaterThan(revision), field.Name);
            }
        }

        [Test]
        public void SolvesRunOneAtATimeAndOncePerReference()
        {
            var queue = new SolveQueue();
            for (int i = 0; i < 20; i++) { queue.Want("a"); queue.Want("b"); }
            Assert.That(queue.Next(true, false, r => true), Is.Null, "one is running");
            Assert.That(queue.Next(false, false, r => true), Is.EqualTo("a"));
            queue.Want("a"); // the data changed while it was being solved
            Assert.That(queue.Next(false, false, r => true), Is.EqualTo("b"));
            Assert.That(queue.Next(false, false, r => true), Is.EqualTo("a"));
            Assert.That(queue.Next(false, false, r => true), Is.Null);
        }

        [Test]
        public void TheOneTheCaptainWaitsForGoesFirst()
        {
            var queue = new SolveQueue();
            queue.Want("chart");
            queue.Want("here");
            for (int i = 0; i < 3; i++) queue.Want("here", true); // asked every frame
            queue.Want("here");
            Assert.That(queue.Count, Is.EqualTo(2));
            Assert.That(queue.Next(false, false, r => true), Is.EqualTo("here"));
            Assert.That(queue.Next(false, false, r => true), Is.EqualTo("chart"));
        }

        [Test]
        public void WhileABoardIsCopiedOnlyAReferenceWithNothingToShowIsSolved()
        {
            var queue = new SolveQueue();
            queue.Want("old");
            queue.Want("new");
            Assert.That(queue.Next(false, true, r => r == "old"), Is.EqualTo("new"));
            Assert.That(queue.Next(false, true, r => r == "old"), Is.Null);
            Assert.That(queue.Next(false, false, r => r == "old"), Is.EqualTo("old"), "once the copy is done");
        }

        [Test]
        public void TheCaptainsNotesAloneDontMakeABoardFresh()
        {
            var ledger = new BoardLedger();
            ledger.Record(Offer(1, 2, 4, "CaptainNotes"));
            Assert.That(ledger.IsFresh(1, 4, 3), Is.False);
            Assert.That(ledger.ToCopy(new[] { Offer(1, 2, 4), Offer(1, 3, 4) }, 1, 4, 3).Count, Is.EqualTo(2));
        }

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

        private static string PortKey(int port) => port == 1 ? "scene:1" : port == 2 ? "scene:2" : "port:" + port;

        /// <summary>Port 1's board lists port 2 sixty miles off, and its lookout sees port 2's island west-northwest.</summary>
        private static BoardLedger BoardAndBearing()
        {
            var ledger = new BoardLedger();
            ledger.Record(new BoardSightingSaveData { source = "Board", originPort = 1, destinationPort = 2, miles = 60, hint = "None" });
            ledger.Record(Bearing("scene:1", "scene:2", 13, 467));
            return ledger;
        }

        private static ChartSolution SolveFrom(BoardLedger ledger, Func<string, bool> identified)
        {
            var input = new ChartSolverInput { PreferredReference = "scene:1" };
            ledger.AddTo(input, PortKey, 0, 0, null, identified);
            ChartSheet.Apply(input, "scene:1");
            return ChartSolver.Solve(input);
        }

        [Test]
        public void UnidentifiedLandIsNotJoinedToTheBoard()
        {
            var sol = SolveFrom(BoardAndBearing(), k => k != "scene:2");
            // The board's port is somewhere on its ring: cells on every side of us.
            var ring = sol.Masks["scene:2"];
            foreach (var side in new Func<double, double, bool>[] { (x, y) => x > 40, (x, y) => x < -40, (x, y) => y > 40, (x, y) => y < -40 })
                Assert.That(Enumerable.Range(0, ring.Length).Any(i => ring[i] && side(sol.CellX(i), sol.CellY(i))), Is.True, "a whole ring");
            // The land in sight is a wedge of its own, with no distance to hold it.
            string seen = sol.Regions.Keys.Single(BoardLedger.IsSightedKey);
            var wedge = sol.Masks[seen];
            Assert.That(Enumerable.Range(0, wedge.Length).Any(i => wedge[i] && sol.CellX(i) < -300), Is.True, "out to the sight limit");
            Assert.That(Enumerable.Range(0, wedge.Length).Any(i => wedge[i] && sol.CellX(i) > 60), Is.False, "only on its bearing");
        }

        [Test]
        public void IdentifiedLandJoinsTheBoard()
        {
            var sol = SolveFrom(BoardAndBearing(), k => true);
            Assert.That(sol.Regions.Keys, Is.EquivalentTo(new[] { "scene:1", "scene:2" }));
            Assert.That(sol.Regions["scene:2"].Kind, Is.EqualTo(RegionKind.Estimate));
            Assert.That(sol.Regions["scene:2"].X, Is.LessThan(-40));
            Assert.That(sol.Regions["scene:2"].Y, Is.GreaterThan(0));
        }

        [Test]
        public void OnlyTheLookoutsLandGoesUnidentified()
        {
            Func<string, bool> none = k => false;
            var board = new BoardSightingSaveData { source = "Board", originPort = 1, destinationPort = 2, miles = 60 };
            var run = new BoardSightingSaveData { source = BoardLedger.ReckoningSource, originIsland = "scene:1", destinationIsland = "scene:4", miles = 30 };
            Assert.That(BoardLedger.ToKey(board, PortKey, none), Is.EqualTo("scene:2"), "a board names its ports");
            Assert.That(BoardLedger.ToKey(run, PortKey, none), Is.EqualTo("scene:4"), "a reckoned run ended there");
            // The same land from two ports goes by one key, so the bearings cross.
            string a = BoardLedger.ToKey(Bearing("scene:1", "scene:3", 2), PortKey, none), b = BoardLedger.ToKey(Bearing("scene:2", "scene:3", 6), PortKey, none);
            Assert.That(BoardLedger.IsSightedKey(a) && a == b, Is.True);

            var ledger = new BoardLedger();
            foreach (var e in new[] { board, run, Bearing("scene:5", "scene:3", 2) }) ledger.Record(e);
            Assert.That(ledger.LainAt(PortKey), Is.EquivalentTo(new[] { "scene:1", "scene:4", "scene:5" }), "not where a board or a bearing only points");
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
