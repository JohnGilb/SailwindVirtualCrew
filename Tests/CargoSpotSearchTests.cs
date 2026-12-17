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
        public void ALaterStageNeverBeatsAnEarlierOne()
        {
            // Found in layer 0 of level 0: layer 1, tight packing and the next level all wait.
            var search = FoundAt(turnToFill: true);
            Assert.That(search.Next(CargoStowLayers.Stage(0, true, 1), 0, false, 40, 9f), Is.EqualTo(Step.Stop));
            Assert.That(search.Next(CargoStowLayers.Stage(0, false, 0), 0, false, 40, 9f), Is.EqualTo(Step.Stop));
        }

        [Test]
        public void SpotsSortedEarlierAreStillTestedWhenTheBestLandedAStageUp()
        {
            // The first spot, sorted as layer 0, really rested a layer up (on cargo the estimate missed).
            var search = new CargoSpotSearch(turnToFill: true);
            int layer0 = CargoStowLayers.Stage(0, true, 0), layer1 = CargoStowLayers.Stage(0, true, 1);
            Assert.That(search.Next(layer0, 0, false, 28, 6f), Is.EqualTo(Step.Test));
            search.Found(layer1, 0, 28, 7f);
            // Behind it in band, and a later tier, but in an earlier stage: still worth testing.
            Assert.That(search.Next(layer0, 0, false, 20, 4f), Is.EqualTo(Step.Test));
            Assert.That(search.Next(layer0, 1, false, 20, 4f), Is.EqualTo(Step.Test));
            // In its own stage the usual rules apply.
            Assert.That(search.Next(layer1, 0, false, 20, 4f), Is.EqualTo(Step.Skip));
        }

        [Test]
        public void ANewStageStartsItsOwnTurnedSpotBounds()
        {
            // Found again in an earlier stage: a turned spot there is not bounded by the later stage's best spot.
            var lower = new CargoSpotSearch(turnToFill: true);
            lower.Found(CargoStowLayers.Stage(0, true, 1), 0, 28, 7f);
            lower.Found(CargoStowLayers.Stage(0, true, 0), 0, 10, 3f);
            Assert.That(lower.Next(CargoStowLayers.Stage(0, true, 0), 1, false, 12, 3.5f), Is.EqualTo(Step.Test));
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
