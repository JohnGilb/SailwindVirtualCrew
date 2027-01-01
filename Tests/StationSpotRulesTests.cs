using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    // Places measured on the Starling, 2026-12-30.
    [TestFixture]
    public class StationSpotRulesTests
    {
        [Test]
        public void TheDeckBesideAHalyardWinsOverTheHoldUnderIt() =>
            Assert.That(StationSpotRules.Cost(0.14f, 0.87f, true), Is.LessThan(StationSpotRules.Cost(0f, 3.12f, true)));

        [Test]
        public void TheDeckByTheWindlassWinsOverTheLoosePieceOnTopOfIt() =>
            Assert.That(StationSpotRules.Cost(0.46f, 0.46f, true), Is.LessThan(StationSpotRules.Cost(0.21f, -0.2f, false)));

        [Test]
        public void ASmallPlatformStillWinsOverADeckOutOfReach() =>
            Assert.That(StationSpotRules.Cost(0.1f, 0.9f, false), Is.LessThan(StationSpotRules.Cost(0f, 2.9f, true)));

        // Places measured on the stock ships, 2027-01-01.
        [TestCase(0.02f, 0.11f)]
        [TestCase(0.13f, 0.09f)]
        [TestCase(0.36f, 0.22f)]
        public void NobodyStandsInTheCapstan(float away, float below) => Assert.That(StationSpotRules.IsOnTop(away, below), Is.True);

        [Test]
        public void TheDeckUnderAWinchAtWorkingHeightWillDo() => Assert.That(StationSpotRules.IsOnTop(0.06f, 0.9f), Is.False);

        [Test]
        public void AnAwningOverheadIsNoPlaceToStand() =>
            Assert.That(StationSpotRules.Cost(0.5f, 0.9f, true), Is.LessThan(StationSpotRules.Cost(0f, -1.6f, true)));
    }
}
