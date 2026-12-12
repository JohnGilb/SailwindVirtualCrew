using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The pilot's course for a destination: decided against the true wind, with hysteresis on changing tack.</summary>
    [TestFixture]
    public class DestinationSteeringTests
    {
        private const float Hysteresis = 11.25f;
        private const float Ahead = 10f;

        private static DestinationCourse Decide(float goal, float boat, float limit, bool wear = false) =>
            DestinationSteering.Decide(goal, boat, limit, Hysteresis, wear, Ahead, out _);

        [Test]
        public void TrueWindLimitIsAftOfTheApparentLimitUnderWay()
        {
            Assert.That(DestinationSteering.TrueWindLimit(45f, 0f, 11f), Is.EqualTo(45f), "stopped: the same");
            // 4.5 m/s in 11 m/s: w sin(t - 45) = v sin 45 -> t = 45 + asin(0.289) = 61.8.
            Assert.That(DestinationSteering.TrueWindLimit(45f, 4.5f, 11f), Is.EqualTo(61.8f).Within(0.1f));
            Assert.That(DestinationSteering.TrueWindLimit(45f, 50f, 1f), Is.EqualTo(135f).Within(0.01f), "clamped, no NaN");
        }

        [Test]
        public void TheReportedFlipFlopBeatsSteadily()
        {
            // From play: true wind from 118, the island bearing 75 (43 off the wind to starboard), the boat on the other
            // tack heading 150-162 at about 4.5 m/s, limit 4 points (45 apparent). Measured against the apparent wind
            // the island read 53-58 off and the choice flipped with her heading. Against the true wind it is upwind.
            float limit = DestinationSteering.TrueWindLimit(45f, 4.5f, 11f);
            foreach (float heading in new[] { 150f, 155f, 160f, 165f, 175f })
            {
                float boat = -(heading - 118f);
                Assert.That(DestinationSteering.Decide(43f, boat, limit, Hysteresis, false, Ahead, out int side),
                    Is.EqualTo(DestinationCourse.Beat), "heading " + heading);
                Assert.That(side, Is.EqualTo(-1), "on the tack she's on");
            }
        }

        [Test]
        public void ChangingTackWaitsForTheHysteresis()
        {
            Assert.That(Decide(60f, -60f, 50f), Is.EqualTo(DestinationCourse.Beat), "across the wind, inside limit + 1 point");
            Assert.That(Decide(62f, -60f, 50f), Is.EqualTo(DestinationCourse.Tack));
            Assert.That(Decide(55f, 60f, 50f), Is.EqualTo(DestinationCourse.Direct), "on her own side: the plain limit");
            Assert.That(Decide(45f, 60f, 50f), Is.EqualTo(DestinationCourse.Beat));
        }

        [Test]
        public void WearRunsOffThenGoesDirectOnceTheShortWayIsAstern()
        {
            Assert.That(Decide(70f, -50f, 50f, wear: true), Is.EqualTo(DestinationCourse.Wear));
            // Running off: still the long way while the bow is the short way round.
            Assert.That(Decide(70f, -100f, 50f, wear: true), Is.EqualTo(DestinationCourse.Wear));
            // Past the point where the short way to the island is across the stern: straight for it.
            Assert.That(Decide(70f, -115f, 50f, wear: true), Is.EqualTo(DestinationCourse.Direct));
            Assert.That(Decide(70f, -170f, 50f, wear: true), Is.EqualTo(DestinationCourse.Direct));
        }

        [Test]
        public void ACommittedTackGoesOnRoundWhateverTheBearingDoes()
        {
            // Ordered onto starboard (+1); the island's bearing then slips back inside the band, or right across.
            Assert.That(DestinationSteering.Decide(55f, -40f, 50f, Hysteresis, false, Ahead, out int side, committedSide: 1),
                Is.EqualTo(DestinationCourse.Tack), "still off the wind on the new tack: straight for it");
            Assert.That(DestinationSteering.Decide(30f, -40f, 50f, Hysteresis, false, Ahead, out side, committedSide: 1),
                Is.EqualTo(DestinationCourse.Beat));
            Assert.That(side, Is.EqualTo(1), "close-hauled on the new tack, not back on the old one");
            Assert.That(DestinationSteering.Decide(-30f, -40f, 50f, Hysteresis, false, Ahead, out side, committedSide: 1),
                Is.EqualTo(DestinationCourse.Beat));
            Assert.That(side, Is.EqualTo(1), "even with the island gone across the wind");
            Assert.That(DestinationSteering.Decide(30f, -40f, 50f, Hysteresis, false, Ahead, out _), Is.EqualTo(DestinationCourse.Beat),
                "uncommitted, the same bearing would keep her on the old tack");
        }

        [Test]
        public void ACommittedWearKeepsRunningOffUntilTheShortWayIsAstern()
        {
            Assert.That(DestinationSteering.Decide(30f, -60f, 50f, Hysteresis, true, Ahead, out _, committedSide: 1),
                Is.EqualTo(DestinationCourse.Wear), "bearing slipped inside the limit: still wearing, to beat on the new tack");
            Assert.That(DestinationSteering.Decide(30f, -140f, 50f, Hysteresis, true, Ahead, out int side, committedSide: 1),
                Is.EqualTo(DestinationCourse.Beat), "run off far enough: up onto the new tack the short way, astern");
            Assert.That(side, Is.EqualTo(1));
        }

        [Test]
        public void OnceAcrossACommittedTackDoesNotChangeBack()
        {
            Assert.That(DestinationSteering.Decide(-80f, 60f, 50f, Hysteresis, false, Ahead, out int side, committedSide: 1),
                Is.EqualTo(DestinationCourse.Beat), "the island well across the wind again: no tack back yet");
            Assert.That(side, Is.EqualTo(1));
            Assert.That(DestinationSteering.Decide(-80f, 60f, 50f, Hysteresis, false, Ahead, out _), Is.EqualTo(DestinationCourse.Tack),
                "uncommitted, she would tack back");
            Assert.That(DestinationSteering.Decide(70f, 60f, 50f, Hysteresis, false, Ahead, out _, committedSide: 1),
                Is.EqualTo(DestinationCourse.Direct), "on her own side the usual choice stands");
        }

        [Test]
        public void HeadToWindTheIslandsSideDecides()
        {
            Assert.That(DestinationSteering.Decide(20f, 3f, 50f, Hysteresis, false, Ahead, out int side), Is.EqualTo(DestinationCourse.Beat));
            Assert.That(side, Is.EqualTo(1));
            Assert.That(Decide(70f, -3f, 50f), Is.EqualTo(DestinationCourse.Direct), "no tack she's on to change");
        }
    }
}
