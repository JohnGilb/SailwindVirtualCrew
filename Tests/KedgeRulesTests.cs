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
