using NUnit.Framework;
using Step = SailwindVirtualCrew.CargoSpotSearch.Step;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Which spots may still beat the best one found, as the cargo solver works down its candidates.</summary>
    [TestFixture]
    public class CargoSpotSearchTests
    {
        private static CargoSpotSearch FoundAt(bool turnToFill, float front = 7f)
        {
            var search = new CargoSpotSearch(turnToFill);
            Assert.That(search.Next(0, 0, false, 28, front - 1f), Is.EqualTo(Step.Test));
            search.Found(0, 0, 28, front);
            return search;
        }

        [Test]
        public void EverythingIsTestedUntilASpotIsFound()
        {
            var search = new CargoSpotSearch(turnToFill: true);
            Assert.That(search.Next(0, 0, true, 3, 0f), Is.EqualTo(Step.Test));
            Assert.That(search.Next(1, 2, false, 3, 0f), Is.EqualTo(Step.Test));
        }

        [Test]
        public void TurnedSpotMustLieWhollyAheadOfTheBestPreferredSpot()
        {
            var search = FoundAt(turnToFill: true);
            Assert.That(search.Next(0, 1, false, 30, 6.9f), Is.EqualTo(Step.Skip));
            Assert.That(search.Next(0, 1, false, 30, 7f), Is.EqualTo(Step.Test));
        }

        [Test]
        public void EachLaterTierMustLieAheadOfTheOneBefore()
        {
            var search = FoundAt(turnToFill: true);
            Assert.That(search.Next(0, 1, false, 32, 7.5f), Is.EqualTo(Step.Test));
            search.Found(0, 1, 32, 8.1f);
            // Same tier: still bounded by the preferred spot, and by the band.
            Assert.That(search.Next(0, 1, false, 32, 6.9f), Is.EqualTo(Step.Skip));
            Assert.That(search.Next(0, 1, false, 32, 7.4f), Is.EqualTo(Step.Test));
            Assert.That(search.Next(0, 1, false, 31, 7.4f), Is.EqualTo(Step.Skip));
            // The next tier: bounded by the turned spot.
            Assert.That(search.Next(0, 2, false, 33, 7.8f), Is.EqualTo(Step.Skip));
            Assert.That(search.Next(0, 2, false, 35, 8.2f), Is.EqualTo(Step.Test));
        }

        [Test]
        public void LaterTierIsStillReachedAfterOneWithNothing()
        {
            var search = FoundAt(turnToFill: true);
            Assert.That(search.Next(0, 0, false, 20, 4f), Is.EqualTo(Step.Skip));
            Assert.That(search.Next(0, 1, false, 20, 4f), Is.EqualTo(Step.Skip));
            Assert.That(search.Next(0, 2, false, 34, 7.9f), Is.EqualTo(Step.Test));
        }

        [Test]
        public void LikelyBlockedAndHigherLevelsNeverBeatAFoundSpot()
        {
            var search = FoundAt(turnToFill: true);
            Assert.That(search.Next(0, 0, true, 30, 7.5f), Is.EqualTo(Step.Skip));
            Assert.That(search.Next(0, 1, true, 30, 7.5f), Is.EqualTo(Step.Skip));
            Assert.That(search.Next(1, 0, false, 36, 8.5f), Is.EqualTo(Step.Stop));
        }

        [Test]
        public void RoundItemsAreNotTurnedWhileTheyCanStand()
        {
            var search = FoundAt(turnToFill: false);
            Assert.That(search.Next(0, 0, false, 28, 5.9f), Is.EqualTo(Step.Test));
            Assert.That(search.Next(0, 0, false, 27, 5.7f), Is.EqualTo(Step.Stop));
            Assert.That(search.Next(0, 1, false, 34, 8f), Is.EqualTo(Step.Stop));
        }
    }
}
