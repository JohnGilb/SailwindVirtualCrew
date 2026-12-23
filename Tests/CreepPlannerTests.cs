using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The way alongside by the assist alone, at the made-up quay of <see cref="DockingTests"/>: its face along z = 0, the sea to the north.</summary>
    [TestFixture]
    public class CreepPlannerTests
    {
        private const float Rad = (float)(Math.PI / 180);
        private static readonly DockingShip Ship = new DockingShip();

        private static DockingHarbour Harbour(params MooredVessel[] vessels)
        {
            var h = new HarbourInput { Survey = DockingTests.Island(), Vessels = vessels.ToList() };
            foreach (float x in new[] { -30f, -10f, 10f, 30f }) h.Bollards.Add(new[] { x, -1f });
            return new DockingHarbour(h, Ship);
        }

        private static List<DockingBerth> Berths(DockingHarbour harbour)
        {
            var planner = new DockingPlanner(harbour, Ship, DockingWind.Under(Ship, 0f, 8f, 3, false));
            planner.FindBerths(0f, 0f);
            return planner.Berths;
        }

        private static float Least(DockingHarbour harbour, List<CreepPoint> path)
        {
            float least = 1e9f;
            for (int i = 1; i < path.Count; i++)
            {
                var a = path[i - 1];
                var b = path[i];
                float far = (float)Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
                for (float d = 0f; d <= far; d += 1f)
                    least = Math.Min(least, harbour.HullClearance(a.X + (b.X - a.X) * d / Math.Max(far, 0.01f), a.Z + (b.Z - a.Z) * d / Math.Max(far, 0.01f), b.Heading * Rad));
            }
            return least;
        }

        [Test]
        public void AWayInFromEveryHeading()
        {
            var harbour = Harbour();
            var berth = Berths(harbour).First();
            for (int h = 0; h < 360; h += 45)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var path = new CreepPlanner(harbour).FindIn(new CreepPoint { X = 60f, Z = 200f, Heading = h }, berth);
                Assert.That(path, Is.Not.Null, "from " + h);
                Assert.That(clock.ElapsedMilliseconds, Is.LessThan(3000));
                Assert.That(Least(harbour, path), Is.GreaterThan(0f));
                var last = path.Last();
                Assert.That(Math.Abs(RemoteCourse.Delta(last.Heading, berth.LieHeading)), Is.LessThan(0.01f));
                Assert.That(last.Z, Is.GreaterThan(berth.LieZ + 2f), "off the quay, not in it");
                float length = 0f;
                for (int i = 1; i < path.Count; i++)
                {
                    float dx = path[i].X - path[i - 1].X, dz = path[i].Z - path[i - 1].Z, step = (float)Math.Sqrt(dx * dx + dz * dz);
                    length += step;
                    if (step < 2.1f) continue;
                    bool ahead = Math.Abs(RemoteCourse.Delta((float)(Math.Atan2(dx, dz) / Rad), path[i].Heading)) < 1f;
                    float near = Math.Max(Away(path[i - 1], berth), Away(path[i], berth));
                    Assert.That(ahead || near < 30f, Is.True, "sideways " + near + " m off, from " + h);
                }
                Assert.That(length, Is.LessThan(330f), "from " + h);
            }
        }

        private static float Away(CreepPoint p, DockingBerth b) => (float)Math.Sqrt((p.X - b.LieX) * (p.X - b.LieX) + (p.Z - b.LieZ) * (p.Z - b.LieZ));

        [Test]
        public void RoundAShipInTheWayAndToAnotherBerth()
        {
            var open = Harbour();
            var berth = Berths(open).First();
            var harbour = Harbour(new MooredVessel { X = berth.LieX + 20f, Z = 80f, Heading = 90f, HalfLength = 40f, HalfWidth = 5f });
            var path = new CreepPlanner(harbour).FindIn(new CreepPoint { X = berth.LieX + 20f, Z = 200f, Heading = 180f }, berth);
            Assert.That(path, Is.Not.Null);
            Assert.That(Least(harbour, path), Is.GreaterThan(1.5f));
            Assert.That(CreepPlanner.StillClear(harbour, path, 1, path[0].X, path[0].Z, 1000f), Is.True);
            var taken = Harbour(new MooredVessel { X = berth.LieX, Z = berth.LieZ, Heading = 90f, HalfLength = 10f, HalfWidth = 3f });
            Assert.That(new CreepPlanner(taken).FindIn(new CreepPoint { X = 0f, Z = 200f }, berth), Is.Null);
            Assert.That(Berths(taken).All(b => Math.Abs(b.LieX - berth.LieX) > 10f), Is.True);
            Assert.That(CreepPlanner.StillClear(Harbour(new MooredVessel { X = path[1].X, Z = path[1].Z, HalfLength = 10f, HalfWidth = 5f }), path, 1, path[0].X, path[0].Z, 1000f), Is.False);
        }

        [Test]
        public void OutAgainToOpenWater()
        {
            var harbour = Harbour();
            foreach (var berth in Berths(harbour).Take(4))
            {
                var path = new CreepPlanner(harbour).FindOut(new CreepPoint { X = berth.LieX, Z = berth.LieZ, Heading = berth.LieHeading });
                Assert.That(path, Is.Not.Null);
                Assert.That(harbour.Clearance(path.Last().X, path.Last().Z), Is.GreaterThanOrEqualTo(CreepPlanner.OpenWater));
                Assert.That(Least(harbour, path), Is.GreaterThan(-0.2f));
            }
        }

        [Test]
        public void OutFromATightBerthWithAShoalUnderHerStern()
        {
            // As Brigador lay at the Fort (2026-12-20): hard against the quay face, with a shoal (drawn as a vessel) 1 m past her stern
            // and out to port. At 0.3 m clear no first move was allowed, and she had no way out at all. She is 0.14 m beamier than
            // Brigador: along this grid the face is a whole number of metres off, and so she lies 0.2 m from it.
            var ship = new DockingShip { HalfBeam = 3.8f, Bow = 14f, Stern = 15.43f, Draft = 2.36f };
            var input = new HarbourInput { Survey = DockingTests.Island() };
            foreach (float x in new[] { -30f, -10f, 10f, 30f }) input.Bollards.Add(new[] { x, -1f });
            input.Vessels.Add(new MooredVessel { X = 10f - ship.Stern - 1f - 5f, Z = 9f, Heading = 90f, HalfLength = 5f, HalfWidth = 9f });
            var harbour = new DockingHarbour(input, ship);
            var lying = new CreepPoint { X = 10f, Heading = 90f };
            // The nearest she can lie to the face and not be in it: the grid gives her clearance in steps.
            for (lying.Z = 8f; harbour.HullClearance(lying.X, lying.Z - 0.05f, lying.Heading * Rad) >= 0f; lying.Z -= 0.05f) { }
            float lies = harbour.HullClearance(lying.X, lying.Z, lying.Heading * Rad);
            TestContext.WriteLine("lying " + lying.Z + " off the quay face, " + lies + " m clear");
            Assert.That(lies, Is.LessThan(CreepPlanner.MarginAtQuay), "tighter in than she would be let go");
            var path = new CreepPlanner(harbour).FindOut(lying);
            Assert.That(path, Is.Not.Null);
            Assert.That(harbour.Clearance(path.Last().X, path.Last().Z), Is.GreaterThanOrEqualTo(CreepPlanner.OpenWater));
            Assert.That(Least(harbour, path), Is.GreaterThan(lies - CreepPlanner.StartSlack - 0.01f));
        }

        [Test]
        public void HalfAKilometreIsFoundInGoodTime()
        {
            var harbour = Harbour();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.That(new CreepPlanner(harbour).FindIn(new CreepPoint { X = -250f, Z = 500f, Heading = 10f }, Berths(harbour).First()), Is.Not.Null);
            TestContext.WriteLine("half a kilometre: " + clock.ElapsedMilliseconds + " ms");
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(4000));
        }

        private static string Docs
        {
            get
            {
                var at = new System.IO.DirectoryInfo(TestContext.CurrentContext.TestDirectory);
                while (at != null && !System.IO.File.Exists(System.IO.Path.Combine(at.FullName, "CLAUDE.md"))) at = at.Parent;
                return at == null ? "" : System.IO.Path.Combine(at.FullName, "docs", "docking");
            }
        }

        /// <summary>Real harbours as surveyed in the game (kept out of the repository): Gold Rock, the Fort, Fire Fish and the Lagoon.</summary>
        [Test] public void IntoGoldRock() => Into(1, 1260f, -184f);
        [Test] public void IntoTheFort() => Into(15, 0f, 0f);
        [Test] public void IntoFireFish() => Into(26, 0f, 0f);
        [Test] public void IntoTheLagoon() => Into(28, 0f, 0f);

        private static void Into(int island, float fromX, float fromZ)
        {
            string file = System.IO.Path.Combine(Docs, "surveys", island + ".survey"), bollards = System.IO.Path.Combine(Docs, "bollards.tsv");
            if (!System.IO.File.Exists(file) || !System.IO.File.Exists(bollards)) Assert.Ignore("no survey here");
            var input = new HarbourInput { Survey = IslandSurveyCodec.Decode(System.IO.File.ReadAllBytes(file)), TroughAtDocks = 0.4f };
            float N(string t) => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture);
            foreach (var l in System.IO.File.ReadAllLines(bollards).Select(l => l.Split('\t')).Where(l => l[0] == island.ToString()))
                input.Bollards.Add(new[] { N(l[2]), N(l[4]) });
            var ship = new DockingShip { HalfBeam = 2.9f, Bow = 12f, Stern = 12f, Draft = 1.97f };
            var harbour = new DockingHarbour(input, ship);
            if (!input.Survey.TryPoi("port_trader", out float goalX, out float goalZ)) Assert.Ignore("no trader");
            if (fromX == 0f)
                for (float far = 100f; harbour.Clearance(fromX, fromZ) < 100f || fromX == 0f; far += 20f)
                    for (int a = 0; a < 360 && (fromX == 0f || harbour.Clearance(fromX, fromZ) < 100f); a += 15)
                    {
                        fromX = goalX + far * (float)Math.Sin(a * Rad);
                        fromZ = goalZ + far * (float)Math.Cos(a * Rad);
                    }
            var planner = new DockingPlanner(harbour, ship, DockingWind.Under(ship, 0f, 8f, 3, false));
            planner.FindBerths(goalX, goalZ);
            TestContext.WriteLine("from " + fromX + ", " + fromZ + " (" + harbour.Clearance(fromX, fromZ) + " clear) to " + goalX + ", " + goalZ + ": " + planner.BerthNote);
            var creep = new CreepPlanner(harbour);
            int ways = 0;
            foreach (var b in planner.Berths.OrderBy(b => b.Walk).GroupBy(b => b.LieX.ToString("F0") + b.LieHeading.ToString("F0")).Select(g => g.First()).Take(5))
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var way = creep.FindIn(new CreepPoint { X = fromX, Z = fromZ, Heading = 210f }, b);
                TestContext.WriteLine("  " + b.LieX + ", " + b.LieZ + " heading " + b.LieHeading + " walk " + b.Walk + ": " + (way == null ? "none, slide " + string.Join(" ", Enumerable.Range(1, 8).Select(d => creep.SlideClear(b, d) ? "y" : "n")) + " at berth " + harbour.HullClearance(b.LieX, b.LieZ, b.LieHeading * Rad) : CreepPlanner.Length(way) + " m, " + way.Count + " corners, least " + Least(harbour, way)) + "; " + clock.ElapsedMilliseconds + " ms");
                if (way != null) ways++;
            }
            Assert.That(ways, Is.GreaterThan(0));
        }

        [Test]
        public void NearlyParallelSheGoesInSidewaysNotBowFirst()
        {
            // Brigador lay off her berth 30 degrees round, and was turned 45 the other way to go at the quay ahead.
            var harbour = Harbour();
            int tried = 0;
            foreach (var berth in Berths(harbour))
            {
                var off = CreepPlanner.Off(berth, 20f);
                off.Heading = berth.LieHeading + (berth.Starboard ? -30f : 30f);
                if (harbour.HullClearance(off.X, off.Z, off.Heading * Rad) < CreepPlanner.Margin) continue;
                var way = new CreepPlanner(harbour).FindIn(off, berth);
                if (way == null) continue;
                tried++;
                Assert.That(way.Max(p => Math.Abs(RemoteCourse.Delta(berth.LieHeading, p.Heading))), Is.LessThan(46f), berth.LieX + ", " + berth.LieZ);
            }
            Assert.That(tried, Is.GreaterThan(0));
            TestContext.WriteLine(tried + " berths");
        }

        [Test]
        public void TheHelmKeepsHerOnTheWayAcrossADrift()
        {
            var harbour = Harbour();
            var berth = Berths(harbour).First();
            var path = new CreepPlanner(harbour).FindIn(new CreepPoint { X = 60f, Z = 200f, Heading = 300f }, berth);
            var helm = new CreepHelm(path);
            float x = 60f, z = 200f, heading = 300f, t = 0f, worst = 1e9f, fastest = 0f;
            for (; t < 3000f; t += 0.1f)
            {
                var wish = helm.Step(x, z, heading);
                if (wish.Arrived) break;
                Assert.That(wish.Lost, Is.False);
                // 3 knots bow first, and up to 1 more back to her line.
                float speed = (float)Math.Sqrt(wish.SpeedX * wish.SpeedX + wish.SpeedZ * wish.SpeedZ);
                Assert.That(speed, Is.LessThan(1.65f));
                fastest = Math.Max(fastest, speed);
                heading += Math.Max(-0.5f, Math.Min(0.5f, RemoteCourse.Delta(heading, wish.Heading)));
                x += (wish.SpeedX + 0.1f) * 0.1f;
                z += wish.SpeedZ * 0.1f;
                worst = Math.Min(worst, harbour.HullClearance(x, z, heading * Rad));
            }
            Assert.That(t, Is.LessThan(1500f), "she gets there");
            Assert.That(fastest, Is.GreaterThan(AssistRules.CreepSpeed - 0.05f), "at 3 knots along the long legs");
            Assert.That(worst, Is.GreaterThan(0f));
            // Across a leg the drift holds her 2 m off (0.1 m/s against 0.05 for each metre), and a corner counts from 0.75 m.
            Assert.That(Math.Abs(x - path.Last().X), Is.LessThan(2.75f));
        }

        [TestCase(0.05f)]
        [TestCase(HarbourRails.LongestStep)]
        public void AFrozenShipIsCreptAlongHerWay(float dt)
        {
            var harbour = Harbour();
            var berth = Berths(harbour).First();
            var at = new CreepPoint { X = 60f, Z = 200f, Heading = 300f };
            var path = new CreepPlanner(harbour).FindIn(at, berth);
            var helm = new CreepHelm(path);
            float vx = 0f, vz = 0f, t = 0f, worst = 1e9f;
            for (; t < 3000f; t += dt)
            {
                var wish = helm.Step(at.X, at.Z, at.Heading);
                if (wish.Arrived) break;
                Assert.That(wish.Lost, Is.False);
                at = HarbourRails.Push(dt, at, wish, ref vx, ref vz);
                worst = Math.Min(worst, harbour.HullClearance(at.X, at.Z, at.Heading * Rad));
            }
            Assert.That(t, Is.LessThan(1500f), "she gets there");
            Assert.That(worst, Is.GreaterThan(0f));
            Assert.That(Math.Abs(at.X - path.Last().X) + Math.Abs(at.Z - path.Last().Z), Is.LessThan(1.5f));
        }

        [Test]
        public void SheFindsTheRestOfAQuayAnotherShipHalfFills()
        {
            // As Eastwind was (2026-12-20): five bollards along 46 m of quay, the Captain's dhow made fast at the east end, and
            // Brigador refused for every berth "taken". Measured from her longer end whichever end faced the dhow, and from the
            // middle of each pair of bollards only, there was no room; moved along to the end bollard, lying with whichever end
            // to the dhow, there is, with all the room for bowsprits kept.
            var ship = new DockingShip { HalfBeam = 3.4f, Bow = 12.85f, Stern = 15.43f, Draft = 2.03f };
            var input = new HarbourInput { Survey = DockingTests.Island() };
            foreach (float x in new[] { -30f, -19f, -7.7f, 4.6f, 15.6f }) input.Bollards.Add(new[] { x, -1f });
            var dhow = new MooredVessel { X = 10f, Z = 3f, Heading = 270f, HalfLength = 11.5f, HalfWidth = 3f };
            input.Vessels.Add(dhow);
            var planner = new DockingPlanner(new DockingHarbour(input, ship), ship, DockingWind.Under(ship, 0f, 8f, 3, false));
            planner.FindBerths(0f, 0f);
            Assert.That(planner.Berths, Is.Not.Empty, planner.BerthNote);
            int inLine = 0;
            foreach (var berth in planner.Berths)
            {
                bool bowToHer = Math.Abs(berth.LieHeading - 90f) < 1f || Math.Abs(berth.LieHeading + 270f) < 1f;
                float end = bowToHer ? ship.Bow : ship.Stern;
                // In line with her, 12 m for the bowsprits; lying off her line, they pass beside the hulls and 3 m will do.
                float room = Math.Abs(berth.LieZ - dhow.Z) >= Math.Max(ship.HalfBeam, dhow.HalfWidth) + 1.5f ? 3f : 12f;
                Assert.That(dhow.X - berth.LieX, Is.GreaterThanOrEqualTo(end + dhow.HalfLength + room - 0.01f), "lying " + berth.LieHeading);
                if (room > 3f) inLine++;
                Assert.That(berth.LieX, Is.GreaterThanOrEqualTo(-30f - 0.01f), "between the bollards");
            }
            Assert.That(inLine, Is.GreaterThan(0), "some berths lie in line with her, keeping 12 m");
        }

        [Test]
        public void BesideAShipLyingOffSheKeepsOnlyHullRoom()
        {
            // The dhow lies well out from the quay face, Brigador at it: their middle lines are 8.6 m apart, so each bowsprit
            // passes clear of the other's hull, and 3 m between the hull ends is room enough. In line she keeps 12 m (above).
            var ship = new DockingShip { HalfBeam = 3.4f, Bow = 12.85f, Stern = 15.43f, Draft = 2.03f };
            var input = new HarbourInput { Survey = DockingTests.Island() };
            foreach (float x in new[] { -30f, -19f, -7.7f, 4.6f, 15.6f }) input.Bollards.Add(new[] { x, -1f });
            var dhow = new MooredVessel { X = 10f, Z = 12f, Heading = 270f, HalfLength = 11.5f, HalfWidth = 3f };
            input.Vessels.Add(dhow);
            var planner = new DockingPlanner(new DockingHarbour(input, ship), ship, DockingWind.Under(ship, 0f, 8f, 3, false));
            planner.FindBerths(0f, 0f);
            Assert.That(planner.Berths, Is.Not.Empty, planner.BerthNote);
            float nearest = float.MaxValue;
            foreach (var berth in planner.Berths)
            {
                bool bowToHer = Math.Abs(berth.LieHeading - 90f) < 1f || Math.Abs(berth.LieHeading + 270f) < 1f;
                float ends = Math.Abs(dhow.X - berth.LieX) - (bowToHer ? ship.Bow : ship.Stern) - dhow.HalfLength;
                Assert.That(ends, Is.GreaterThanOrEqualTo(3f - 0.01f), "lying " + berth.LieHeading);
                if (berth.LieX < dhow.X) nearest = Math.Min(nearest, ends);
            }
            Assert.That(nearest, Is.LessThan(12f), "nearer than ships in line keep");
        }
    }
}
