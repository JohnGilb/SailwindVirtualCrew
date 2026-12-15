using System;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    public class SwimCourseTests
    {
        private static readonly HullBox Ship = new HullBox(-3f, 3f, -10f, 10f);

        [Test]
        public void AClearWayIsSwumStraight()
        {
            SwimCourse.Aim(Ship, 0f, 12f, 40f, 60f, out float x, out float z);
            Assert.That(new[] { x, z }, Is.EqualTo(new[] { 40f, 60f }));
            Assert.That(SwimCourse.Crosses(Ship, 3f, -10f, 3f, 10f), Is.False, "along her side");
        }

        [TestCase(0f, 12f, 0f, -12f)]
        [TestCase(5f, 0f, -5f, 0f)]
        [TestCase(-5f, 8f, 5f, 8f)]
        [TestCase(1f, 14f, -4f, -9f)]
        public void RoundTheShipWithoutGoingThroughHer(float x, float z, float goalX, float goalZ)
        {
            float far = 0f;
            for (int i = 0; i < 2000; i++)
            {
                SwimCourse.Aim(Ship, x, z, goalX, goalZ, out float ax, out float az);
                float dx = ax - x, dz = az - z, d = (float)Math.Sqrt(dx * dx + dz * dz), step = Math.Min(0.1f, d);
                if (d < 1e-4f) break;
                x += dx / d * step;
                z += dz / d * step;
                far += step;
                Assert.That(Ship.Contains(x, z), Is.False, "at " + x + ", " + z);
            }
            Assert.That(Math.Abs(x - goalX) + Math.Abs(z - goalZ), Is.LessThan(0.01f), "got there");
            Assert.That(far, Is.LessThan(40f), "by a short way");
        }

        [Test]
        public void ASwimmerSheRunsOverIsPutOutByTheNearestSide()
        {
            float x = 2.5f, z = 4f;
            SwimCourse.KeepOut(Ship, ref x, ref z);
            Assert.That(new[] { x, z }, Is.EqualTo(new[] { 3f, 4f }));
            x = 8f;
            SwimCourse.KeepOut(Ship, ref x, ref z);
            Assert.That(x, Is.EqualTo(8f));
        }
    }
}
