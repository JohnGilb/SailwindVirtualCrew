using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>A crewman's lateen trim: a step toward the best trim.</summary>
    [TestFixture]
    public class LateenTrimPlanTests
    {
        private const float Margin = 0.17f;

        // Seen in play 2026-12-26: both lateens eased right out by a downwind order, apparent wind 74 degrees off the bow.
        // Sheet 80% still luffed, so trims found no gain and ordered nothing.
        [Test]
        public void AnEasedOutSailGetsToTheIdealTwentyPercentAtATime()
        {
            var trim = new[] { 1f, 0f, 0.5f };
            var ideal = new[] { 0.5f, 0.8f, 0.2f };

            trim = LateenTrimPlan.StepToward(trim, ideal, 0.2f);
            Assert.That(trim, Is.EqualTo(new[] { 0.8f, 0.2f, 0.3f }).Within(1e-4f));

            for (int i = 0; i < 3; i++)
                trim = LateenTrimPlan.StepToward(trim, ideal, 0.2f);
            Assert.That(trim, Is.EqualTo(ideal).Within(1e-4f));
        }

        [Test]
        public void ALuffingSailIsHauledInThoughTheStepGainsNothing()
        {
            Assert.That(LateenTrimPlan.StepIsWorthTaking(-0.24f, -0.24f, 14.6f, Margin), Is.True);
            Assert.That(LateenTrimPlan.StepIsWorthTaking(-0.24f, -0.60f, 14.6f, Margin), Is.True);
        }

        [Test]
        public void ASailThatDrawsWellIsNotMadeWorseOnTheWay()
        {
            Assert.That(LateenTrimPlan.StepIsWorthTaking(12f, 3f, 17f, Margin), Is.False);
            Assert.That(LateenTrimPlan.StepIsWorthTaking(12f, 14f, 17f, Margin), Is.True);
        }

        [Test]
        public void NoStepTowardAnIdealThatIsNoBetter()
        {
            Assert.That(LateenTrimPlan.StepIsWorthTaking(17f, 17f, 17.1f, Margin), Is.False);
            Assert.That(LateenTrimPlan.StepIsWorthTaking(-0.3f, -0.3f, -0.3f, Margin), Is.False);
        }
    }
}
