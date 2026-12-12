using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Which pitch lines a Breathing Lateens yard up with the mast for a dip.</summary>
    [TestFixture]
    public class LateenAlignTests
    {
        // Seen in play 2026-12-06: the yard pitched right down (-53 deg), Breathing Lateens asked for -77 more (-130),
        // past the -53 limit; the other end of the mast, +50, was in reach (up limit +57).
        [Test]
        public void YardPitchedRightDownUsesTheOtherEndOfTheMast()
        {
            float target = LateenTrim.AlignTargetDegrees(-53.12f, -77.38f, -53.12f, 56.88f);
            Assert.That(target, Is.EqualTo(49.5f).Within(0.1f));
        }

        [Test]
        public void ReachableShortSwingIsKept()
        {
            Assert.That(LateenTrim.AlignTargetDegrees(0f, 40f, -50f, 57f), Is.EqualTo(40f).Within(1e-3f));
            Assert.That(LateenTrim.AlignTargetDegrees(10f, -45f, -50f, 57f), Is.EqualTo(-35f).Within(1e-3f));
        }

        [Test]
        public void NeitherInReachTakesTheNearestToTheLimits()
        {
            // -130 is 80 past the down limit, +50 is 28 past the up limit (22): the up end is nearer.
            Assert.That(LateenTrim.AlignTargetDegrees(-50f, -80f, -50f, 22f), Is.EqualTo(50f).Within(1e-3f));
        }
    }
}
