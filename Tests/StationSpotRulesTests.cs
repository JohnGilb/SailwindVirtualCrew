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

        [Test]
        public void AnAwningOverheadIsNoPlaceToStand() =>
            Assert.That(StationSpotRules.Cost(0.5f, 0.9f, true), Is.LessThan(StationSpotRules.Cost(0f, -1.6f, true)));
    }
}
