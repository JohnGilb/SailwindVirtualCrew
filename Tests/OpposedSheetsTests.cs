using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Sheet lengths the crew can haul a two-sheet sail to.</summary>
    [TestFixture]
    public class OpposedSheetsTests
    {
        // A square sail braced 79 degrees either way: the left sheet's limit less the right one's.
        private static bool Square(float port, float starboard, float toPort, float toStarboard) =>
            OpposedSheets.Reachable(new[] { port, starboard }, new[] { toPort, toStarboard }, 158f * (toPort + toStarboard - 1f));

        // Player report 2026-12-15: each of these trims of a mizzen spritsail square never finished.
        [TestCase(0.81f, 0.25f, 0.65f, 0.25f)]
        [TestCase(0.74f, 0.25f, 0.64f, 0.25f)]
        [TestCase(0.74f, 0.25f, 0.70f, 0.27f)]
        [TestCase(0.72f, 0.28f, 0.70f, 0.28f)]
        public void SheetsCannotBeHauledPastEachOther(float port, float starboard, float toPort, float toStarboard)
        {
            Assert.That(Square(port, starboard, toPort, toStarboard), Is.False);
        }

        [TestCase(0.72f, 0.28f, 0.68f, 0.32f)]
        [TestCase(0.81f, 0.25f, 0.75f, 0.25f)]
        [TestCase(0.56f, 0.44f, 0.76f, 0.24f)]
        public void OneSheetIsHauledAsTheOtherIsEased(float port, float starboard, float toPort, float toStarboard)
        {
            Assert.That(Square(port, starboard, toPort, toStarboard), Is.True);
        }

        [Test]
        public void TautSheetsCanStayOrBeEased()
        {
            Assert.That(Square(0.74f, 0.25f, 0.74f, 0.25f), Is.True, "stay put");
            Assert.That(Square(0.70f, 0.25f, 0.72f, 0.25f), Is.True, "ease");
        }
    }
}
