using System;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Orders for the Captain's other ships, the heading they steer and the help they get (docs/Flotilla.md).</summary>
    [TestFixture]
    public class FlotillaSailingTests
    {
        private const float Limit = 45f;

        // ------------------------------------------------------------------ orders

        [Test]
        public void AnOrderRunsOutOnItsDay()
        {
            var order = FlotillaOrderRules.HoldHeading(-90f, 30, 100);
            Assert.That(order.heading, Is.EqualTo(270f));
            Assert.That(order.endsAtHours, Is.EqualTo(100 + 720));
            Assert.That(FlotillaOrderRules.Expired(order, 819.9), Is.False);
            Assert.That(FlotillaOrderRules.Expired(order, 820), Is.True);
            Assert.That(FlotillaOrderRules.DaysLeft(order, 100), Is.EqualTo(30));
            Assert.That(FlotillaOrderRules.DaysLeft(order, 819), Is.EqualTo(1));
        }

        [Test]
        public void LyingToForTheNextOrderNeverRunsOut()
        {
            var order = FlotillaOrderRules.Waiting(100);
            Assert.That(order.kind, Is.EqualTo(FlotillaOrderKind.Stop));
            Assert.That(FlotillaOrderRules.Expired(order, 1e9), Is.False);
            Assert.That(FlotillaOrderRules.DaysLeft(order, 5), Is.Null);
        }

        [TestCase(0, 1)]
        [TestCase(45, 45)]
        [TestCase(500, 90)]
        public void DaysAreKeptInRange(int asked, int given) => Assert.That(FlotillaOrderRules.ClampDays(asked), Is.EqualTo(given));

        // ------------------------------------------------------------------ the course

        private static float Steer(float order, float heading, float wind, bool wear = false) => new RemoteCourse().Update(order, heading, wind, Limit, wear);

        [TestCase(90f, 0f)]
        [TestCase(180f, 100f)]
        [TestCase(300f, 250f)]
        public void AHeadingClearOfTheWindIsSteeredAsOrdered(float order, float heading) =>
            Assert.That(Steer(order, heading, 0f), Is.EqualTo(order).Within(1e-3));

        [TestCase(20f, 45f)]
        [TestCase(340f, 315f)]
        public void OneTooNearTheWindIsSailedCloseHauledOnItsOwnSide(float order, float steered)
        {
            foreach (float heading in new[] { 90f, 270f })
                Assert.That(Steer(order, heading, 0f), Is.EqualTo(steered).Within(1e-3));
        }

        [Test]
        public void DeadUpwindKeepsTheTackSheIsOn()
        {
            Assert.That(Steer(3f, 270f, 0f), Is.EqualTo(315f).Within(1e-3));
            Assert.That(Steer(-3f, 90f, 0f), Is.EqualTo(45f).Within(1e-3));
        }

        [Test]
        public void AWindThatWandersAcrossTheBowDoesNotTackHer()
        {
            var course = new RemoteCourse();
            course.Update(0f, 45f, 0f, Limit, false);
            foreach (float wind in new[] { 5f, -5f, 7f, -7f })
                Assert.That(course.Update(0f, 45f, wind, Limit, false), Is.EqualTo(RemoteCourse.Compass(wind + 45f)).Within(1e-3));
        }

        [Test]
        public void TackingLastsUntilSheIsAcross()
        {
            var course = new RemoteCourse();
            course.Update(60f, 300f, 0f, Limit, false);
            Assert.That(course.Tacking, Is.True);
            course.Update(60f, 2f, 0f, Limit, false);
            Assert.That(course.Tacking, Is.True);
            course.Update(60f, 15f, 0f, Limit, false);
            Assert.That(course.Tacking, Is.False);
        }

        [Test]
        public void GybingIsNoTack()
        {
            var course = new RemoteCourse();
            course.Update(150f, 210f, 0f, Limit, false);
            Assert.That(course.Tacking, Is.False);
            Assert.That(course.Steer, Is.EqualTo(150f).Within(1e-3));
        }

        // A ship that turns toward what she steers for, at 5 degrees a step.
        private static float SailRound(RemoteCourse course, float order, float heading, bool wear, out bool crossedBow)
        {
            crossedBow = false;
            for (int i = 0; i < 200; i++)
            {
                float steer = course.Update(order, heading, 0f, Limit, wear);
                float before = RemoteCourse.Delta(0f, heading);
                heading = RemoteCourse.Compass(heading + Math.Max(-5f, Math.Min(5f, RemoteCourse.Delta(heading, steer))));
                float after = RemoteCourse.Delta(0f, heading);
                if (Math.Sign(before) != Math.Sign(after) && Math.Abs(after) < 90f)
                    crossedBow = true;
            }
            return heading;
        }

        [TestCase(60f, 300f)]
        [TestCase(300f, 60f)]
        [TestCase(10f, 300f)]
        public void TheWearPolicyGoesRoundByTheStern(float order, float heading)
        {
            float goal = Math.Abs(RemoteCourse.Delta(0f, order)) < Limit ? 45f : order;
            Assert.That(SailRound(new RemoteCourse(), order, heading, true, out bool bow), Is.EqualTo(goal).Within(6f));
            Assert.That(bow, Is.False);
            Assert.That(SailRound(new RemoteCourse(), order, heading, false, out bow), Is.EqualTo(goal).Within(1f));
            Assert.That(bow, Is.True);
        }

        [TestCase(10f, 350f, -20f)]
        [TestCase(350f, 10f, 20f)]
        [TestCase(0f, 180f, 180f)]
        public void DeltaGoesTheShortWay(float from, float to, float by) => Assert.That(RemoteCourse.Delta(from, to), Is.EqualTo(by).Within(1e-4));

        // ------------------------------------------------------------------ the help

        // A hull with drag: what the push does to her speed.
        private static float Push(AssistDrive drive, float seconds, float drag, float wind, out float quickest, float want = AssistRules.Speed)
        {
            float speed = 0f;
            quickest = 0f;
            for (float t = 0f; t < seconds; t += 0.02f)
            {
                float a = drive.Step(want, speed, 0.02f);
                quickest = Math.Max(quickest, Math.Abs(a));
                speed += (a + wind - drag * speed) * 0.02f;
            }
            return speed;
        }

        [Test]
        public void ItEasesHerUpToAKnot()
        {
            var drive = new AssistDrive(0.15f, 0.3f, 0.5f, floor: true);
            Assert.That(Push(drive, 60f, 0.2f, 0f, out float quickest), Is.EqualTo(AssistRules.Speed).Within(0.02));
            Assert.That(quickest, Is.LessThan(0.3f));
        }

        [Test]
        public void ItNeverHoldsBackAShipThatSailsFaster()
        {
            var drive = new AssistDrive(0.15f, 0.3f, 0.5f, floor: true);
            Assert.That(Push(drive, 60f, 0.2f, 0.6f, out _), Is.EqualTo(3f).Within(0.05));
            Assert.That(drive.Push, Is.Zero);
        }

        [Test]
        public void TheTurnEasesOffAsSheComesToHerHeading()
        {
            Assert.That(AssistRules.TurnWanted(90f), Is.EqualTo(5f));
            Assert.That(AssistRules.TurnWanted(-90f), Is.EqualTo(-5f));
            Assert.That(AssistRules.TurnWanted(4f), Is.EqualTo(1f).Within(1e-4));
            Assert.That(AssistRules.TurnHelp(0f), Is.EqualTo(1f));
            Assert.That(AssistRules.TurnHelp(1.75f), Is.EqualTo(0.5f).Within(1e-4));
            Assert.That(AssistRules.TurnHelp(-3f), Is.Zero);
        }

        [Test]
        public void HeelIsOnlyResistedWhenItIsFar()
        {
            Assert.That(AssistRules.Righting(24f, 10f), Is.Zero);
            Assert.That(AssistRules.Righting(27f, 0f), Is.LessThan(0f));
            Assert.That(AssistRules.Righting(-27f, 0f), Is.GreaterThan(0f));
            Assert.That(AssistRules.Righting(27f, 5f), Is.LessThan(AssistRules.Righting(27f, 0f)));
            Assert.That(AssistRules.Righting(27f, -5f), Is.EqualTo(AssistRules.Righting(27f, 0f)));
        }

        [Test]
        public void ASteadyGaleCannotHeelHerPastTheClamp()
        {
            // A hull that rights herself at 1 degree/s² for each degree, in a wind that would lay her at 90, either way.
            foreach (float side in new[] { 1f, -1f })
            {
                float heel = 0f, roll = 0f, worst = 0f;
                for (int i = 0; i < 5000; i++)
                {
                    roll = AssistRules.RollAllowed(heel, roll + (side * 90f - heel - 0.5f * roll + AssistRules.Righting(heel, roll)) * 0.02f);
                    heel += roll * 0.02f;
                    heel += AssistRules.BackToClamp(heel);
                    worst = Math.Max(worst, Math.Abs(heel));
                }
                Assert.That(worst, Is.LessThanOrEqualTo(AssistRules.HeelClamp));
                Assert.That(Math.Abs(heel), Is.GreaterThan(AssistRules.HeelResistedFrom));
            }
        }

        [Test]
        public void TheClampSetsHerBackOnlyPastIt()
        {
            Assert.That(AssistRules.BackToClamp(29.9f), Is.Zero);
            Assert.That(AssistRules.BackToClamp(-30f), Is.Zero);
            Assert.That(AssistRules.BackToClamp(34f), Is.EqualTo(-4f).Within(1e-4));
            Assert.That(AssistRules.BackToClamp(-31f), Is.EqualTo(1f).Within(1e-4));
            Assert.That(AssistRules.RollAllowed(30f, 3f), Is.Zero, "no further out");
            Assert.That(AssistRules.RollAllowed(30f, -3f), Is.EqualTo(-3f), "back up freely");
        }
    }
}
