using System;
using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Heave In and line tending: line roles, haul steps, drift, and keeping the reach through a tide.</summary>
    [TestFixture]
    public class MooringHeaveRulesTests
    {
        private static Func<int, int, float> AlongCost(IList<float> lines, IList<float> cleats) =>
            (i, j) => Math.Abs(lines[i] - cleats[j]);

        [Test]
        public void LinesKeepTheirForeAndAftOrderEvenWhenNearestWouldCross()
        {
            // Bow line at +5, stern at -5; both free cleats lie ahead. Nearest-first ties the bow line to +4, leaving
            // the stern line to reach past it to +9. The plan keeps order: stern -> +4, bow -> +9.
            var lines = new List<float> { -5f, 5f };
            var cleats = new List<float> { 9f, 4f };
            var plan = MooringHeaveRules.PlanUncrossedLines(lines, cleats, AlongCost(lines, cleats));
            Assert.That(plan, Is.EqualTo(new[] { 1, 0 }));
        }

        [Test]
        public void ACrossedPairIsNeverChosenEvenIfCheaper()
        {
            // Crossing (line 0 -> cleat 1, line 1 -> cleat 0) would cost 0; the uncrossed plan is taken instead.
            var lines = new List<float> { 0f, 1f };
            var cleats = new List<float> { 0f, 1f };
            var plan = MooringHeaveRules.PlanUncrossedLines(lines, cleats, (i, j) => i == j ? 10f : 0f);
            Assert.That(plan, Is.EqualTo(new[] { 0, 1 }));
        }

        [Test]
        public void SpareCleatsAreSkippedAndTheNearestOnesUsed()
        {
            var lines = new List<float> { -4f, 4f };
            var cleats = new List<float> { -20f, -3f, 0f, 5f, 20f };
            var plan = MooringHeaveRules.PlanUncrossedLines(lines, cleats, AlongCost(lines, cleats));
            Assert.That(plan, Is.EqualTo(new[] { 1, 3 }));
        }

        [Test]
        public void WithOneCleatOnlyTheNearestLineIsTied()
        {
            var lines = new List<float> { -5f, 0f, 5f };
            var cleats = new List<float> { 4f };
            var plan = MooringHeaveRules.PlanUncrossedLines(lines, cleats, AlongCost(lines, cleats));
            Assert.That(plan, Is.EqualTo(new[] { -1, -1, 0 }));
        }

        [Test]
        public void NoCleatsTiesNothing()
        {
            var plan = MooringHeaveRules.PlanUncrossedLines(new List<float> { 1f }, new List<float>(), (i, j) => 0f);
            Assert.That(plan, Is.EqualTo(new[] { -1 }));
        }

        [Test]
        public void DockAlongsideIsOnTheSideWithMostCleats()
        {
            var cleats = new List<(float, float)> { (-4f, 5f), (-4.5f, -6f), (3f, 0f) };
            var facing = MooringHeaveRules.ChooseFacing(cleats, halfBeam: 1.6f, halfLength: 6.5f);
            Assert.That(facing.Beam, Is.True);
            Assert.That(facing.Sign, Is.EqualTo(-1));
        }

        [Test]
        public void CleatsWellAheadMeanTheVesselLiesEndOn()
        {
            var cleats = new List<(float, float)> { (1f, 11f), (-1f, 11.5f) };
            var facing = MooringHeaveRules.ChooseFacing(cleats, halfBeam: 1.6f, halfLength: 6.5f);
            Assert.That(facing.Beam, Is.False);
            Assert.That(facing.Sign, Is.EqualTo(1));
        }

        [Test]
        public void AHullSurgedPastItsCleatsLooksEndOnButCanBeFacedAlongside()
        {
            // The medium dhow moored to port at Gold Rock, slid forward along the dock: both cleats lie astern, just
            // off the port side. The cleats alone say end-on; the survey then finds no dock astern and asks for the beam.
            var cleats = new List<(float, float)> { (3.01f, -27.83f), (3.91f, -18.89f) };
            var chosen = MooringHeaveRules.ChooseFacing(cleats, halfBeam: 2.9f, halfLength: 17.7f);
            Assert.That(chosen.Beam, Is.False);
            Assert.That(chosen.Sign, Is.EqualTo(-1));

            var other = MooringHeaveRules.Facing(cleats, beam: true);
            Assert.That(other.Beam, Is.True);
            Assert.That(other.Sign, Is.EqualTo(1));
        }

        [Test]
        public void SheIsWarpedBackTheWayHerLinesLead()
        {
            // Both lines lead aft along the dock (the dhow surged forward past her cleats): warp her aft by both.
            var aft = new List<(float, float)> { (-0.99f, 15.1f), (-0.99f, 22.2f) };
            int direction = MooringHeaveRules.WarpDirection(aft);
            Assert.That(direction, Is.EqualTo(-1));
            Assert.That(MooringHeaveRules.Warps(-0.99f, direction), Is.True);

            // A short spring forward against two long lines aft: aft wins, and the forward spring is only held.
            var mixed = new List<(float, float)> { (0.98f, 3f), (-0.97f, 12f), (-0.95f, 9f) };
            direction = MooringHeaveRules.WarpDirection(mixed);
            Assert.That(direction, Is.EqualTo(-1));
            Assert.That(MooringHeaveRules.Warps(0.98f, direction), Is.False);
        }

        [Test]
        public void ACleatFarAheadSaysNothingAboutTheGap()
        {
            // The large dhow tied up short of the quay at Fort Aestrin: her cleats were 25-30 m ahead, level with her side.
            Assert.That(MooringHeaveRules.CleatShowsGap(cleatAlong: 18.3f, fairleadAlong: -6.6f, halfSpan: 19.8f), Is.False);
            Assert.That(MooringHeaveRules.CleatShowsGap(cleatAlong: 9f, fairleadAlong: 4.5f, halfSpan: 19.8f), Is.True);
        }

        [Test]
        public void NoLineLeadingAlongTheDockMeansNoWarp()
        {
            Assert.That(MooringHeaveRules.WarpDirection(new List<(float, float)> { (0.1f, 10f), (-0.2f, 8f) }), Is.EqualTo(0));
            Assert.That(MooringHeaveRules.WarpDirection(new List<(float, float)>()), Is.EqualTo(0));
            Assert.That(MooringHeaveRules.Warps(0.9f, 0), Is.False);
        }

        [Test]
        public void WarpedLinesAreHauledHeldAndEasedAreNot()
        {
            Assert.That(MooringHeaveRules.IsHauled(HeaveLineRole.Haul), Is.True);
            Assert.That(MooringHeaveRules.IsHauled(HeaveLineRole.Warp), Is.True);
            Assert.That(MooringHeaveRules.IsHauled(HeaveLineRole.Hold), Is.False);
            Assert.That(MooringHeaveRules.IsHauled(HeaveLineRole.Ease), Is.False);
        }

        [Test]
        public void SnuggingTakesOutLooseSlackButLeavesANearlyTautLine()
        {
            // 22 m of line on a 15 m run: down to just over the run.
            Assert.That(MooringHeaveRules.SnugLength(22f, 15f, 1f), Is.EqualTo(15f + MooringHeaveRules.TendSlack).Within(1e-4));
            // Within the slack threshold: left alone.
            Assert.That(MooringHeaveRules.SnugLength(15.2f, 15f, 1f), Is.EqualTo(15.2f));
            // Never shorter than the height it spans.
            Assert.That(MooringHeaveRules.SnugLength(5f, 0.5f, 2f), Is.EqualTo(2f).Within(1e-4));
        }

        [Test]
        public void ATieGoesToTheSideWithTheLargerOffset()
        {
            var cleats = new List<(float, float)> { (5f, 3f), (-3f, -3f) };
            Assert.That(MooringHeaveRules.ChooseFacing(cleats, 1.6f, 6.5f).Sign, Is.EqualTo(1));
        }

        [TestCase(0.9f, HeaveLineRole.Haul)]
        [TestCase(0.2f, HeaveLineRole.Haul)]   // a long spring still brings her in a little
        [TestCase(0.05f, HeaveLineRole.Hold)]  // straight along the dock
        [TestCase(-0.1f, HeaveLineRole.Hold)]
        [TestCase(-0.6f, HeaveLineRole.Ease)]  // crossed to the far side
        public void LinesAreSortedByTheirLead(float towardDock, HeaveLineRole role)
        {
            Assert.That(MooringHeaveRules.Classify(towardDock), Is.EqualTo(role));
        }

        [Test]
        public void SlackIsTakenUpQuicklyButNeverPastTheLinesRun()
        {
            float next = MooringHeaveRules.NextHaulLength(length: 9f, distance: 6f, minLength: 1f, haulRate: 0.3f, dt: 1f, paused: false);
            Assert.That(next, Is.EqualTo(9f - MooringHeaveRules.SlackTakeUpRate).Within(1e-4));
            next = MooringHeaveRules.NextHaulLength(length: 6.5f, distance: 6f, minLength: 1f, haulRate: 0.3f, dt: 1f, paused: false);
            Assert.That(next, Is.EqualTo(6f).Within(1e-4));
        }

        [Test]
        public void ATautLineIsHauledAtTheDeckhandsRate()
        {
            float next = MooringHeaveRules.NextHaulLength(6f, 6.1f, 1f, 0.3f, 0.5f, paused: false);
            Assert.That(next, Is.EqualTo(5.85f).Within(1e-4));
        }

        [Test]
        public void AStrainingLineIsHeldWhileTheVesselComes()
        {
            Assert.That(MooringHeaveRules.NextHaulLength(6f, 6.9f, 1f, 0.3f, 1f, paused: false), Is.EqualTo(6f));
        }

        [Test]
        public void APausedLineOnlyTakesUpSlack()
        {
            Assert.That(MooringHeaveRules.NextHaulLength(6f, 6f, 1f, 0.3f, 1f, paused: true), Is.EqualTo(6f));
            Assert.That(MooringHeaveRules.NextHaulLength(8f, 6f, 1f, 0.3f, 1f, paused: true), Is.LessThan(8f));
        }

        [Test]
        public void ALineIsNeverHauledShorterThanTheHeightItSpans()
        {
            float min = MooringHeaveRules.MinLength(-2.5f);
            Assert.That(min, Is.EqualTo(2.5f + MooringHeaveRules.VerticalSpare).Within(1e-4));
            Assert.That(MooringHeaveRules.NextHaulLength(min + 0.05f, min + 0.05f, min, 0.3f, 1f, false), Is.EqualTo(min).Within(1e-4));
            // Already shorter (the player made it so): left alone, not lengthened.
            Assert.That(MooringHeaveRules.NextHaulLength(1f, 1f, min, 0.3f, 1f, false), Is.EqualTo(1f));
        }

        [Test]
        public void HeldLinesPayOutRatherThanFight()
        {
            Assert.That(MooringHeaveRules.HoldLength(6f, 6.2f), Is.EqualTo(6f));
            Assert.That(MooringHeaveRules.HoldLength(6f, 7f), Is.EqualTo(7f / MooringHeaveRules.HoldTaut).Within(1e-4));
            Assert.That(MooringHeaveRules.HoldLength(6f, 7f), Is.GreaterThan(6f), "paying out never shortens it");
        }

        [Test]
        public void EasedLinesKeepSlack()
        {
            Assert.That(MooringHeaveRules.EaseLength(6f, 6f), Is.EqualTo(6f + MooringHeaveRules.EaseSlack).Within(1e-4));
            Assert.That(MooringHeaveRules.EaseLength(9f, 6f), Is.EqualTo(9f));
            Assert.That(MooringHeaveRules.EaseLength(30f, 31f), Is.EqualTo(MooringHeaveRules.GameMaxLength));
        }

        [Test]
        public void SurgingPausesOnlyTheLinesPullingHerFurther()
        {
            Assert.That(MooringHeaveRules.PausedForDrift(drift: 0.3f, along: 0.9f), Is.False, "within allowance");
            Assert.That(MooringHeaveRules.PausedForDrift(drift: 1.0f, along: 0.9f), Is.True);
            Assert.That(MooringHeaveRules.PausedForDrift(drift: 1.0f, along: -0.9f), Is.False, "pulls her back");
            Assert.That(MooringHeaveRules.PausedForDrift(drift: -1.0f, along: 0.1f), Is.False, "a breast line");
            Assert.That(MooringHeaveRules.PausedForDrift(drift: 1.0f, along: 0.9f, heldBack: false), Is.False,
                "every line leads the same way: nothing would bring her back");
        }

        [TestCase(6f, 5f)]
        [TestCase(5f, 6f)]
        [TestCase(6f, 6f)]
        public void ChangeForMatchesTheGamesSquaredStep(float from, float to)
        {
            float c = MooringHeaveRules.ChangeFor(from, to);
            float squared = from * from + c * Math.Abs(c);
            Assert.That(Math.Sqrt(squared), Is.EqualTo(to).Within(1e-3));
        }

        [Test]
        public void TendingKeepsTheReachThroughAFullTide()
        {
            // Cleat 1.5 m above the fairlead at low water, 4 m reach across: the Medi East range of 4 m.
            float reach = MooringHeaveRules.ReachFromLength(Hypot(4f, 1.5f) + MooringHeaveRules.TendSlack, 1.5f);
            Assert.That(reach, Is.EqualTo(4f).Within(1e-3));
            for (float rise = 0f; rise <= 4f; rise += 0.5f)
            {
                float height = 1.5f - rise;              // the hull rises with the water
                float length = MooringHeaveRules.TendLength(reach, height, heaveAmplitude: 0f);
                float wanted = Math.Max(MooringHeaveRules.MinLength(height), Hypot(reach, height) + MooringHeaveRules.TendSlack);
                Assert.That(length, Is.EqualTo(wanted).Within(1e-3), "rise " + rise);
                Assert.That(length, Is.GreaterThanOrEqualTo(Math.Abs(height)), "never hangs the hull");
            }
        }

        [Test]
        public void TheSwellGetsItsOwnAllowance()
        {
            float calm = MooringHeaveRules.TendLength(4f, 1f, 0f);
            float swell = MooringHeaveRules.TendLength(4f, 1f, 0.8f);
            Assert.That(swell, Is.GreaterThan(calm));
            Assert.That(swell, Is.EqualTo(Hypot(4f, 1.8f) + MooringHeaveRules.TendSlack).Within(1e-3));
        }

        [Test]
        public void TheTenderLeavesSmallDifferencesAlone()
        {
            Assert.That(MooringHeaveRules.ShouldTend(5f, 5.03f), Is.False);
            Assert.That(MooringHeaveRules.ShouldTend(5f, 5.2f), Is.True);
        }

        [Test]
        public void AHeaveThatGetsNowhereStalls()
        {
            var p = new HeaveProgress();
            Assert.That(p.Record(0f, 3f), Is.False);
            Assert.That(p.Record(4f, 2.5f), Is.False);
            Assert.That(p.Record(10f, 2.48f), Is.False, "the window restarted at 4 s");
            Assert.That(p.Record(14.1f, 2.47f), Is.True);
        }

        [Test]
        public void PausingRestartsTheStallWindow()
        {
            var p = new HeaveProgress();
            p.Record(0f, 3f);
            p.Pause(9f);
            Assert.That(p.Record(15f, 3f), Is.False);
            Assert.That(p.Record(19.5f, 3f), Is.True);
        }

        private static float Hypot(float a, float b) => (float)Math.Sqrt(a * a + b * b);
    }
}
