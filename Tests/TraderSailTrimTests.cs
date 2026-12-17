using System;
using NUnit.Framework;
using UnityEngine;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>How far Economy Overhaul's posed sails are swung (SailTrimSolver.IdealSwing).</summary>
    [TestFixture]
    public class TraderSailTrimTests
    {
        private const int Most = 80;

        // An upright sail: a boom swung out to leeward by the angle, or a yard braced round from square.
        private static Vector3[] Push(int side, bool square)
        {
            var push = new Vector3[Most + 1];
            for (int a = 0; a <= Most; a++)
            {
                double r = (square ? 90 - a : a) * Math.PI / 180;
                push[a] = new Vector3((float)(side * Math.Cos(r)), 0f, (float)Math.Sin(r));
            }
            return push;
        }

        private static int Boom(float awa, int side = 1, int reach = Most, int closest = 0) =>
            SailTrimSolver.IdealSwing(Push(side, false), closest, a => a <= reach, awa, side, 0.5f);

        private static int Brace(float awa, int side = 1, int reach = Most) =>
            SailTrimSolver.IdealSwing(Push(side, true), 0, a => a <= reach, awa, side, 0.25f);

        [TestCase(60f)]
        [TestCase(90f)]
        [TestCase(120f)]
        [TestCase(150f)]
        public void ABoomGoesOutAboutHalfTheWindAngle(float awa)
        {
            Assert.That(Boom(awa), Is.EqualTo(awa / 2f).Within(5f));
            Assert.That(Boom(awa, -1), Is.EqualTo(Boom(awa)));
        }

        [TestCase(60f)]
        [TestCase(90f)]
        [TestCase(120f)]
        [TestCase(150f)]
        public void AYardSplitsTheAngleBetweenWindAndKeel(float awa)
        {
            Assert.That(Brace(awa), Is.EqualTo(90f - awa / 2f).Within(5f));
            Assert.That(Brace(awa, -1), Is.EqualTo(Brace(awa)));
        }

        [Test]
        public void BeforeTheWindYardsAreSquareAndBoomsRightOut()
        {
            Assert.That(Brace(180f), Is.LessThanOrEqualTo(5));
            Assert.That(Boom(180f), Is.EqualTo(Most));
        }

        [Test]
        public void CloseHauledKeepsClearOfLuffing()
        {
            // Half the wind angle would leave the sail 20 degrees to the wind, and luffing after a small shift.
            Assert.That(40f - Boom(40f), Is.GreaterThanOrEqualTo(24f));
        }

        [Test]
        public void HeadToWindIsHauledInAsFarAsItGoes()
        {
            Assert.That(Boom(5f), Is.EqualTo(0));
            Assert.That(Boom(5f, 1, Most, 16), Is.EqualTo(16));
        }

        [Test]
        public void TheRiggingIsMindedWhereTheSailDraws()
        {
            Assert.That(Boom(160f, 1, 40), Is.EqualTo(40));
            Assert.That(Brace(110f, 1, 25), Is.EqualTo(25));
            // At 25 degrees the yard would be aback.
            Assert.That(Brace(60f, 1, 25), Is.GreaterThan(50));
            // And at 45, all but luffing.
            Assert.That(Brace(60f, 1, 45), Is.GreaterThan(50));
        }
    }
}
