using System;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    public class OarStrokeTests
    {
        [TestCase(0f, -1f, 0f)]    // the catch
        [TestCase(0.5f, 0f, 0f)]   // mid pull, blade in the water
        [TestCase(1f, 1f, 0f)]     // the finish
        [TestCase(1.5f, 0f, 1f)]   // half way back, lifted clear
        [TestCase(4.5f, 0f, 0f)]   // a later cycle
        public void SweepAndLift(float elapsed, float sweep, float lift)
        {
            OarStroke.At(elapsed, 1f, 1f, out float s, out float l);
            Assert.That(s, Is.EqualTo(sweep).Within(1e-4f));
            Assert.That(l, Is.EqualTo(lift).Within(1e-4f));
        }

        [Test]
        public void TheBladeNeverJumpsAndIsInTheWaterWhilePulling()
        {
            OarStroke.At(0f, 1f, 1f, out float last, out float lastLift);
            for (float t = 0.01f; t < 4f; t += 0.01f)
            {
                OarStroke.At(t, 1f, 1f, out float s, out float l);
                Assert.That(Math.Abs(s - last), Is.LessThan(0.05f), "sweep at " + t);
                Assert.That(Math.Abs(l - lastLift), Is.LessThan(0.05f), "lift at " + t);
                if (OarStroke.IsPulling(t, 1f, 1f))
                {
                    Assert.That(l, Is.EqualTo(0f));
                    Assert.That(s, Is.GreaterThanOrEqualTo(-1f));
                }
                last = s;
                lastLift = l;
            }
        }
    }
}
