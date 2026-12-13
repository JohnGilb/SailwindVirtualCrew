using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The steps of a one-time tack or wear to the Captain's heading (docs/CommandWheelExtensions.md).</summary>
    [TestFixture]
    public class HeadingManoeuvreTests
    {
        private static ManoeuvreStep Next(HeadingManoeuvre m, int side, float goal, float boat) => HeadingManoeuvres.Next(m, side, goal, boat, 10f);

        [TestCase(-50f, ManoeuvreStep.SteerForGoal)]
        [TestCase(-3f, ManoeuvreStep.SteerForGoal)]
        [TestCase(5f, ManoeuvreStep.SteerForGoal)]
        [TestCase(12f, ManoeuvreStep.Done)]
        public void ATackHeadsForTheGoalUntilTheWindIsOnTheNewSide(float boat, ManoeuvreStep expected)
        {
            Assert.That(Next(HeadingManoeuvre.Tack, 1, 50f, boat), Is.EqualTo(expected));
            Assert.That(Next(HeadingManoeuvre.Tack, -1, -50f, -boat), Is.EqualTo(expected), "mirrored");
        }

        [TestCase(-50f, ManoeuvreStep.RunOff)]
        [TestCase(-135f, ManoeuvreStep.RunOff)]
        [TestCase(-141f, ManoeuvreStep.SteerForGoal)]
        [TestCase(-179f, ManoeuvreStep.SteerForGoal)]
        [TestCase(179f, ManoeuvreStep.Done)]
        [TestCase(60f, ManoeuvreStep.Done)]
        public void AWearRunsOffUntilTheShortWayPassesAstern(float boat, ManoeuvreStep expected)
        {
            Assert.That(Next(HeadingManoeuvre.Wear, 1, 50f, boat), Is.EqualTo(expected));
            Assert.That(Next(HeadingManoeuvre.Wear, -1, -50f, -boat), Is.EqualTo(expected), "mirrored");
        }

        [Test]
        public void ANarrowGoalDoesNotKeepHerRunningForever()
        {
            Assert.That(Next(HeadingManoeuvre.Wear, 1, 12f, -165f), Is.EqualTo(ManoeuvreStep.RunOff));
            Assert.That(Next(HeadingManoeuvre.Wear, 1, 12f, -171f), Is.EqualTo(ManoeuvreStep.SteerForGoal));
        }

        [Test]
        public void AWindShiftThatPutsTheGoalOnHerOwnSideEndsIt()
        {
            Assert.That(Next(HeadingManoeuvre.Wear, 1, -15f, -80f), Is.EqualTo(ManoeuvreStep.Done));
            Assert.That(Next(HeadingManoeuvre.None, 1, 50f, -50f), Is.EqualTo(ManoeuvreStep.Done));
        }

        /// <summary>A ship that always turns the short way to what she is told to steer never takes her bow through the wind wearing.</summary>
        [Test]
        public void WearingNeverPutsTheBowThroughTheWind([Values(12f, 34f, 50f, 90f)] float goal, [Values(-15f, -50f, -90f)] float start)
        {
            float boat = start;
            for (int i = 0; i < 400; i++)
            {
                var step = Next(HeadingManoeuvre.Wear, 1, goal, boat);
                if (step == ManoeuvreStep.Done)
                {
                    Assert.That(boat, Is.GreaterThan(90f), "round by the stern");
                    return;
                }
                float target = step == ManoeuvreStep.RunOff ? 180f : goal;
                float turn = ((target - boat) % 360f + 540f) % 360f - 180f;
                boat += System.Math.Max(-2f, System.Math.Min(2f, turn));
                if (boat <= -180f) boat += 360f;
                Assert.That(System.Math.Abs(boat), Is.GreaterThan(10f));
            }
            Assert.Fail("never got round");
        }
    }
}
