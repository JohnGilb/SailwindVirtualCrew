using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class ShoveOffRulesTests
    {
        // A hull with its fairleads 2 m out from the centreline, from 6 m aft to 5 m forward.
        private static bool Beside(float outboard, float along) => ShoveOffRules.IsBeside(outboard, along, 2f, -6f, 5f);

        [Test]
        public void OnlyABollardCloseAlongsideCounts()
        {
            Assert.That(Beside(4f, 0f), Is.True);
            Assert.That(Beside(2f + ShoveOffRules.NearOutboard + 0.1f, 0f), Is.False, "too far off");
            Assert.That(Beside(-4f, 0f), Is.False, "the other side");
            Assert.That(Beside(4f, 5f + ShoveOffRules.NearPastEnds + 0.1f), Is.False, "ahead of her");
            Assert.That(Beside(4f, -6f - ShoveOffRules.NearPastEnds + 0.1f), Is.True, "just past the stern");
        }

        [Test]
        public void ThePushBringsHerToItsSpeedAgainstDrag()
        {
            const float step = 0.02f;
            float v = 0f;
            for (float t = step; t <= ShoveOffRules.Seconds + 0.001f; t += step)
                v += (ShoveOffRules.Acceleration(t, v, step) - 0.5f * v) * step;
            Assert.That(v, Is.EqualTo(ShoveOffRules.TargetSpeed).Within(0.1f));
        }

        [Test]
        public void ItNeverHoldsHerBackAndIsNeverAJolt()
        {
            Assert.That(ShoveOffRules.Acceleration(1f, 5f, 0.02f), Is.EqualTo(0f));
            Assert.That(ShoveOffRules.Acceleration(2f, -3f, 0.02f), Is.EqualTo(ShoveOffRules.MaxAcceleration));
        }
    }
}
