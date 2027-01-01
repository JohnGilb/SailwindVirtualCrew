using System;
using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Kedging: how far the anchor rope reaches, and how close she can be hauled before the anchor lets go.</summary>
    [TestFixture]
    public class KedgeRulesTests
    {
        private const float GameRope = 50f;

        // The table in docs/Kedging.md, section 3.
        [TestCase(5f, 46.2f, 8.7f)]
        [TestCase(10f, 45.4f, 17.3f)]
        [TestCase(20f, 42.0f, 34.6f)]
        public void ReachAndHoldOnTheGamesRope(float height, float furthest, float hold)
        {
            Assert.That(KedgeRules.FurthestDistance(GameRope, height), Is.EqualTo(furthest).Within(0.1f));
            Assert.That(KedgeRules.HoldDistance(height), Is.EqualTo(hold).Within(0.1f));
            Assert.That(KedgeRules.AssuredHaul(furthest, height), Is.EqualTo(furthest - hold).Within(0.2f));
        }

        [Test]
        public void ALongerRopeReachesFurtherAndDeeper()
        {
            Assert.That(KedgeRules.Check(80f, 10f, GameRope), Is.EqualTo(KedgeRefusal.TooFar));
            Assert.That(KedgeRules.Check(80f, 10f, 100f), Is.EqualTo(KedgeRefusal.None));
            Assert.That(KedgeRules.Check(40f, 30f, GameRope), Is.EqualTo(KedgeRefusal.TooDeep));
            Assert.That(KedgeRules.Check(80f, 30f, 100f), Is.EqualTo(KedgeRefusal.None));
        }

        [Test]
        public void ShallowWaterIsLimitedByTheShortestRopeThatHolds()
        {
            // 3 m: 60 degrees would come at 5.2 m off, but the rope is down to 8 m before that, at 7.4 m.
            Assert.That(KedgeRules.HoldDistance(3f), Is.EqualTo(7.42f).Within(0.02f));
            Assert.That(KedgeRules.HoldDistance(0f), Is.EqualTo(KedgeRules.ShortestHoldingRope));
            // Past 8 m the angle alone decides.
            Assert.That(KedgeRules.HoldDistance(9f), Is.EqualTo(15.59f).Within(0.02f));
        }

        [Test]
        public void SpotsTooCloseToBeWorthTheSwimAreRefused()
        {
            Assert.That(KedgeRules.Check(13f, 5f, GameRope), Is.EqualTo(KedgeRefusal.TooClose));
            Assert.That(KedgeRules.Check(14f, 5f, GameRope), Is.EqualTo(KedgeRefusal.None));
            Assert.That(KedgeRules.Check(25f, 15f, GameRope), Is.EqualTo(KedgeRefusal.TooClose), "deeper water needs a longer run");
        }

        [Test]
        public void TooDeepIsSaidWhateverTheDistance()
        {
            foreach (float distance in new[] { 1f, 20f, 40f, 200f })
                Assert.That(KedgeRules.Check(distance, 60f, GameRope), Is.EqualTo(KedgeRefusal.TooDeep), distance + " m off");
            Assert.That(KedgeRules.FurthestDistance(GameRope, 60f), Is.EqualTo(0f));
        }

        [Test]
        public void NoRopeReachesNothing()
        {
            Assert.That(KedgeRules.LongestRun(0f), Is.EqualTo(0f));
            Assert.That(KedgeRules.FurthestDistance(0f, 5f), Is.EqualTo(0f));
            Assert.That(KedgeRules.Check(20f, 5f, 0f), Is.EqualTo(KedgeRefusal.TooDeep));
        }

        [Test]
        public void EveryAcceptedSpotHoldsAtTheStartAndHasRopeToReachTheGround()
        {
            foreach (float rope in new[] { 50f, 75f, 100f })
                for (float height = 1f; height <= 40f; height += 1f)
                    for (float distance = 1f; distance <= 100f; distance += 1f)
                    {
                        if (KedgeRules.Check(distance, height, rope) != KedgeRefusal.None)
                            continue;
                        string at = distance + " m off, " + height + " m down, " + rope + " m of rope";
                        Assert.That(KedgeRules.AssuredHaul(distance, height), Is.GreaterThanOrEqualTo(KedgeRules.LeastAssuredHaul - 0.001f), at);
                        Assert.That(KedgeRules.RopeAngle(distance, height), Is.GreaterThan(KedgeRules.HoldAngleDegrees), at);
                        float run = (float)System.Math.Sqrt(distance * distance + height * height);
                        Assert.That(KedgeRules.RopeToLetGo(distance, height, rope) - run, Is.EqualTo(KedgeRules.SlackMeters).Within(0.01f), at);
                        Assert.That(KedgeRules.RopeToLetGo(distance, height, rope), Is.LessThanOrEqualTo(rope * KedgeRules.UsableRopeShare + 0.001f), at);
                        Assert.That(KedgeRules.RopeToLetGo(distance, height, rope), Is.GreaterThan(9f), at + ": enough out for the anchor to set");
                    }
        }

        // As KedgeSurvey sounds the bearing: every metre from where the swimmer goes in, and at the pick; up to the first place in the way.
        private static KedgeSpot Nearest(float picked, Func<float, float> height, float rope = GameRope, float blockedFrom = float.MaxValue, float hullTo = 2.5f)
        {
            float reach = KedgeRules.LongestRun(rope);
            var distances = new List<float>();
            for (float d = 1f; d <= reach; d += 1f) distances.Add(d);
            if (picked <= reach) distances.Add(picked);
            distances.Sort();
            var soundings = new List<KedgeSounding>();
            bool blocked = false;
            foreach (float d in distances)
            {
                blocked = d >= blockedFrom;
                if (blocked) break;
                soundings.Add(new KedgeSounding(d, height(d), d < hullTo));
            }
            return KedgeRules.NearestSpot(picked, rope, soundings, blocked);
        }

        private static void Goes(KedgeSpot spot, float distance, KedgeLimit limit, string because = null)
        {
            Assert.That(spot.Refusal, Is.EqualTo(KedgeRefusal.None), because);
            Assert.That(spot.Distance, Is.EqualTo(distance).Within(0.01f), because);
            Assert.That(spot.Limit, Is.EqualTo(limit), because);
        }

        [Test]
        public void ASpotTooFarOrTooCloseMovesToTwoMetresInsideTheLimit()
        {
            // 5 m down: 13.7 to 46.2 m work, so 14 to 46 of the soundings.
            foreach (float far in new[] { 46.4f, 47f, 120f, 5000f })
                Goes(Nearest(far, d => 5f), 44f, KedgeLimit.Rope, far + " m");
            foreach (float close in new[] { 0f, 1f, 5f, 13.5f })
                Goes(Nearest(close, d => 5f), 16f, KedgeLimit.Haul, close + " m");
        }

        [Test]
        public void ASpotThatWorksStaysWhereItIsUpToTheLimitItself()
        {
            float nearest = KedgeRules.NearestDistance(5f), furthest = KedgeRules.FurthestDistance(GameRope, 5f);
            foreach (float picked in new[] { nearest, 14.3f, 30.7f, 45.9f, furthest })
                Goes(Nearest(picked, d => 5f), picked, KedgeLimit.None, picked + " m");
            Goes(Nearest(nearest - 0.01f, d => 5f), 16f, KedgeLimit.Haul);
            Goes(Nearest(furthest + 0.01f, d => 5f), 44f, KedgeLimit.Rope);
        }

        [Test]
        public void InANarrowBandItGoesToTheMiddle()
        {
            // 20 m down: 39.6 to 42.0 m.
            Goes(Nearest(10f, d => 20f), 41f, KedgeLimit.Haul);
            Goes(Nearest(100f, d => 20f), 41f, KedgeLimit.Rope);
        }

        [Test]
        public void OnASlopeTheDepthAtEachSpotCounts()
        {
            // 5 m at the bow and a metre deeper every 5 m out: 20.9 to 44.4 m.
            Goes(Nearest(0f, d => 5f + d / 5f), 23f, KedgeLimit.Haul);
            Goes(Nearest(100f, d => 5f + d / 5f), 42f, KedgeLimit.Rope);
            // Falling steeply away past 30 m: the pick is too deep, and nearer in is not.
            var spot = Nearest(40f, d => d <= 30f ? 5f : 40f);
            Goes(spot, 28f, KedgeLimit.Rope);
            Assert.That(spot.Height, Is.EqualTo(5f));
            // Deep under the bow, shoaling outward.
            Goes(Nearest(12f, d => d < 25f ? 40f : 5f), 27f, KedgeLimit.Haul);
        }

        [Test]
        public void TheNearerOfTwoStretchesIsTaken()
        {
            // A hole from 20 to 35 m.
            Func<float, float> hole = d => d > 20f && d < 35f ? 40f : 5f;
            Goes(Nearest(23f, hole), 18f, KedgeLimit.Rope);
            Goes(Nearest(33f, hole), 37f, KedgeLimit.Haul);
        }

        [Test]
        public void TooDeepAllAlongIsRefusedWhereverHeLooked()
        {
            foreach (float picked in new[] { 0f, 20f, 46f, 500f })
                Assert.That(Nearest(picked, d => 60f).Refusal, Is.EqualTo(KedgeRefusal.TooDeep), picked + " m");
            Assert.That(Nearest(20f, d => 60f, blockedFrom: 40f).Refusal, Is.EqualTo(KedgeRefusal.TooDeep), "with land behind it");
            Assert.That(Nearest(20f, d => 5f, rope: 0f).Refusal, Is.EqualTo(KedgeRefusal.TooDeep), "no rope at all");
        }

        [Test]
        public void SomethingBeforeTheFirstSpotThatWorksIsInTheWay()
        {
            foreach (float picked in new[] { 0f, 5f, 12f, 30f, 500f })
                Assert.That(Nearest(picked, d => 5f, blockedFrom: 11f).Refusal, Is.EqualTo(KedgeRefusal.Blocked), picked + " m");
            Assert.That(Nearest(500f, d => 5f, blockedFrom: 0f).Refusal, Is.EqualTo(KedgeRefusal.Blocked), "right at the bow");
        }

        [Test]
        public void FurtherOutItOnlyLimitsHowFarTheAnchorGoes()
        {
            Goes(Nearest(500f, d => 5f, blockedFrom: 31f), 22f, KedgeLimit.Way, "8 m short of it");
            Goes(Nearest(500f, d => 5f, blockedFrom: 18f), 16f, KedgeLimit.Way, "no room for that: the middle");
            Goes(Nearest(5f, d => 5f, blockedFrom: 31f), 16f, KedgeLimit.Haul);
            Goes(Nearest(25f, d => 5f, blockedFrom: 31f), 25f, KedgeLimit.None);
            Assert.That(Nearest(31f, d => 5f, blockedFrom: 31f).Refusal, Is.EqualTo(KedgeRefusal.Blocked), "on it");
            Assert.That(Nearest(40f, d => 5f, blockedFrom: 31f).Refusal, Is.EqualTo(KedgeRefusal.Blocked), "behind it");
        }

        [Test]
        public void AgainstTheHullIsTooClose()
        {
            // Aft along a 30 m hull: the first spots that work lie past the stern.
            Goes(Nearest(20f, d => 5f, hullTo: 31f), 33f, KedgeLimit.Haul);
            Goes(Nearest(500f, d => 5f, hullTo: 31f), 44f, KedgeLimit.Rope);
            Assert.That(Nearest(20f, d => 5f, hullTo: 500f).Refusal, Is.EqualTo(KedgeRefusal.TooClose), "hull as far as the rope goes");
        }

        [Test]
        public void EverySpotItMovesToWorks()
        {
            foreach (float rope in new[] { 30f, 50f, 100f })
                for (float height = 1f; height <= 50f; height += 1f)
                    foreach (float slope in new[] { -0.3f, 0f, 0.3f })
                        for (float picked = 0f; picked <= 130f; picked += 6.5f)
                        {
                            Func<float, float> ground = d => Math.Max(1f, height + slope * d);
                            var spot = Nearest(picked, ground, rope);
                            string at = picked + " m picked, " + height + " m down, slope " + slope + ", " + rope + " m of rope";
                            if (spot.Refusal != KedgeRefusal.None)
                                continue;
                            Assert.That(spot.Height, Is.EqualTo(ground(spot.Distance)).Within(0.001f), at);
                            Assert.That(KedgeRules.Check(spot.Distance, spot.Height, rope), Is.EqualTo(KedgeRefusal.None), at);
                            Assert.That(spot.Limit == KedgeLimit.None, Is.EqualTo(Math.Abs(spot.Distance - picked) < 0.01f), at);
                        }
        }

        [Test]
        public void RopeAngleIsFromTheVertical()
        {
            Assert.That(KedgeRules.RopeAngle(0f, 10f), Is.EqualTo(0f).Within(0.001f));
            Assert.That(KedgeRules.RopeAngle(10f, 10f), Is.EqualTo(45f).Within(0.001f));
            Assert.That(KedgeRules.RopeAngle(10f, 0f), Is.EqualTo(90f).Within(0.001f));
            Assert.That(KedgeRules.RopeAngle(KedgeRules.HoldDistance(12f), 12f), Is.EqualTo(KedgeRules.HoldAngleDegrees).Within(0.01f));
        }

        [Test]
        public void TheRopeLetOutNeverPassesWhatMayBeOut()
        {
            Assert.That(KedgeRules.RopeToLetGo(48f, 10f, GameRope), Is.EqualTo(48.5f).Within(0.001f));
        }

        [Test]
        public void RopeRunsOnlyWhenSheShootsForwardOnAStretchedOne()
        {
            Assert.That(KedgeRules.EaseSurge(40f, 47f, 3f, 100f), Is.EqualTo(47f), "let out to its straight run");
            Assert.That(KedgeRules.EaseSurge(40f, 47f, 1f, 100f), Is.EqualTo(40f), "coming steadily");
            Assert.That(KedgeRules.EaseSurge(48f, 47f, 3f, 100f), Is.EqualTo(48f), "slack already");
            Assert.That(KedgeRules.EaseSurge(48f, 55f, 3f, 50f), Is.EqualTo(48.5f).Within(0.01f), "no more than there is");
        }

        // Runs a haul at 10 steps a second, the anchor rope strained; returns the news with the second it came.
        private static string Haul(KedgeStrain strain, float seconds, ref float distance, float speed, float stretch = 5f)
        {
            string news = "";
            for (int i = 0; i < seconds * 10f; i++)
            {
                distance -= speed * 0.1f;
                var n = strain.Update(0.1f, distance, distance, distance - stretch);
                if (n != KedgeHaulNews.None) news += n + " ";
            }
            return news.Trim();
        }

        [Test]
        public void AStallIsToldOnceThenNowAndThenAndEndsWhenSheComes()
        {
            var strain = new KedgeStrain();
            float distance = 40f;
            Assert.That(Haul(strain, 30f, ref distance, 0.4f), Is.Empty);
            Assert.That(Haul(strain, 7f, ref distance, 0f), Is.Empty);
            Assert.That(Haul(strain, 4f, ref distance, 0f), Is.EqualTo("Stalled"));
            Assert.That(Haul(strain, 60f, ref distance, 0f), Is.Empty);
            Assert.That(Haul(strain, 40f, ref distance, 0f), Is.EqualTo("StillStalled"));
            Assert.That(Haul(strain, 2f, ref distance, 0.4f), Is.Empty, "not a metre yet");
            Assert.That(Haul(strain, 2f, ref distance, 0.4f), Is.EqualTo("Moving"));
            Assert.That(Haul(strain, 10f, ref distance, 0f), Is.EqualTo("Stalled"), "and told again");
        }

        [Test]
        public void TakingInSlackIsNoStall()
        {
            var strain = new KedgeStrain();
            float distance = 40f;
            Assert.That(Haul(strain, 60f, ref distance, 0f, stretch: -1f), Is.Empty);
        }
    }
}
