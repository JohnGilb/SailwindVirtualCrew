using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>What dockhands charge next to the port's porters, by the Supercargo's charisma.</summary>
    [TestFixture]
    public class DockhandRulesTests
    {
        [TestCase(1, 150)]
        [TestCase(2, 125)]
        [TestCase(3, 100)]
        [TestCase(4, 75)]
        [TestCase(5, 50)]
        [TestCase(6, 25)]
        [TestCase(7, 1)]
        public void CharismaSetsThePrice(int charisma, int coins) =>
            Assert.That(DockhandRules.Price(100, charisma), Is.EqualTo(coins));

        [Test]
        public void StatsOutsideTheTableUseItsEnds()
        {
            Assert.That(DockhandRules.Price(100, 0), Is.EqualTo(150));
            Assert.That(DockhandRules.Price(100, 9), Is.EqualTo(1));
        }

        [Test]
        public void HalvesRoundUpAndNobodyWorksForNothing()
        {
            Assert.That(DockhandRules.Price(5, 5), Is.EqualTo(3));
            Assert.That(DockhandRules.Price(1, 6), Is.EqualTo(1));
            Assert.That(DockhandRules.Price(0, 3), Is.EqualTo(1));
            Assert.That(DockhandRules.Price(0, 7), Is.EqualTo(1));
        }

        [TestCase(1, "50% over the porters' price")]
        [TestCase(3, "the porters' price")]
        [TestCase(6, "75% under the porters' price")]
        [TestCase(7, "1 coin an item")]
        public void ThePriceIsPutInWords(int charisma, string words) =>
            Assert.That(DockhandRules.Describe(charisma), Is.EqualTo(words));
    }
}
