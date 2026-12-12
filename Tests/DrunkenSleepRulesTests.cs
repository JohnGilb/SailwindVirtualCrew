using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>How long a drink keeps the Captain abed with NANDTweaks' Drunken Sleep (docs/Galley.md).</summary>
    [TestFixture]
    public class DrunkenSleepRulesTests
    {
        private const float Rum = 18f, Wine = 12f, Beer = 6f;

        [Test]
        public void SoberTheBarFillsAtEightAnHour()
        {
            Assert.That(DrunkenSleepRules.HoursAsleep(0f, 100f, 0f), Is.EqualTo(12.5f).Within(0.05f));
            Assert.That(DrunkenSleepRules.HoursAsleep(50f, 100f, 0f), Is.EqualTo(6.25f).Within(0.05f));
        }

        [Test]
        public void AlcoholAddsItsSquareOverTwelveEighty()
        {
            // 100 alcohol takes 100^2/160 = 62.5 from the bar as it wears off: 7.8 hours more abed.
            Assert.That(DrunkenSleepRules.HoursAsleep(50f, 100f, 100f), Is.EqualTo(6.25f + 7.81f).Within(0.1f));
        }

        [Test]
        public void SleepDebtMakesItLonger()
        {
            Assert.That(DrunkenSleepRules.HoursAsleep(0f, 50f, 0f), Is.GreaterThan(DrunkenSleepRules.HoursAsleep(0f, 100f, 0f)));
        }

        [Test]
        public void ExtraSleepIsCountedAgainstGoingToBedWithoutTheDrink()
        {
            // About the same however tired: 100 alcohol buys ~7.8 hours more from a bar of 50 or 90.
            Assert.That(DrunkenSleepRules.ExtraHours(50f, 100f, 0f, 100f), Is.EqualTo(7.81f).Within(0.1f));
            Assert.That(DrunkenSleepRules.ExtraHours(90f, 100f, 0f, 100f), Is.EqualTo(7.81f).Within(0.1f));
            Assert.That(DrunkenSleepRules.ExtraHours(50f, 100f, 0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void TheFewestUnitsThatAddTheHoursArePoured()
        {
            // Rum (18 a unit): two for an hour more, three for two, four for four, five for six.
            Assert.That(DrunkenSleepRules.UnitsFor(1f, 50f, 100f, 0f, Rum, 20), Is.EqualTo(2));
            Assert.That(DrunkenSleepRules.UnitsFor(2f, 50f, 100f, 0f, Rum, 20), Is.EqualTo(3));
            Assert.That(DrunkenSleepRules.UnitsFor(4f, 50f, 100f, 0f, Rum, 20), Is.EqualTo(4));
            Assert.That(DrunkenSleepRules.UnitsFor(6f, 50f, 100f, 0f, Rum, 20), Is.EqualTo(5));
            // "Eight" is all the cap allows: six rums (108, capped), about 7.8 hours.
            Assert.That(DrunkenSleepRules.UnitsFor(8f, 50f, 100f, 0f, Rum, 20), Is.EqualTo(6));
            Assert.That(DrunkenSleepRules.UnitsFor(8f, 50f, 100f, 0f, Beer, 20), Is.EqualTo(17));
            int units = DrunkenSleepRules.UnitsFor(4f, 50f, 100f, 0f, Wine, 40);
            Assert.That(DrunkenSleepRules.ExtraHours(50f, 100f, 0f, Wine * units), Is.GreaterThanOrEqualTo(4f));
            Assert.That(DrunkenSleepRules.ExtraHours(50f, 100f, 0f, Wine * (units - 1)), Is.LessThan(4f));
        }

        [Test]
        public void AlcoholAlreadyTakenCounts()
        {
            // Already tipsy, a drink adds more (the toll grows with the square of the alcohol).
            int sober = DrunkenSleepRules.UnitsFor(4f, 50f, 100f, 0f, Wine, 20);
            int tipsy = DrunkenSleepRules.UnitsFor(4f, 50f, 100f, 40f, Wine, 20);
            Assert.That(tipsy, Is.LessThan(sober));
        }

        [Test]
        public void TooLittleAboardOrPastTheCapIsUnreachable()
        {
            Assert.That(DrunkenSleepRules.UnitsFor(4f, 50f, 100f, 0f, Rum, 3), Is.EqualTo(-1));
            // Past what 100 alcohol buys; and "eight" needs enough aboard to reach the cap.
            Assert.That(DrunkenSleepRules.UnitsFor(7.9f, 50f, 100f, 0f, Beer, 40), Is.EqualTo(-1));
            Assert.That(DrunkenSleepRules.UnitsFor(8f, 50f, 100f, 0f, Rum, 5), Is.EqualTo(-1));
            // Rested, the Captain doesn't sleep at all.
            Assert.That(DrunkenSleepRules.UnitsFor(1f, 100f, 100f, 0f, Rum, 40), Is.EqualTo(-1));
        }

        [Test]
        public void OnlyTheReachableLengthsAreOffered()
        {
            var lengths = DrunkenSleepRules.Reachable(50f, 100f, 0f, Rum, 20).Select(p => p.Key).ToArray();
            Assert.That(lengths, Is.EqualTo(new[] { 1, 2, 4, 6, 8 }));
            lengths = DrunkenSleepRules.Reachable(50f, 100f, 0f, Rum, 3).Select(p => p.Key).ToArray();
            Assert.That(lengths, Is.EqualTo(new[] { 1, 2 }));
        }
    }
}
