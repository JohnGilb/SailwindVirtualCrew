using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The game's island sinking, worked out for the lookout's eye rather than the player's camera.</summary>
    [TestFixture]
    public class LookoutHorizonTests
    {
        private const float FullyEmerged = 1000f;
        private const float MaxDrop = -20f;

        [Test]
        public void MatchesTheGameForThePlayersCamera()
        {
            // Measured in play (Terra Incognita MesaPlateau): camera 20.4 m up at 7916 m, sunk 19.8 m; camera
            // 0.5 m below the sea at 7546 m, sunk 56.1 m.
            Assert.That(LookoutHorizon.Drop(7916f, 20.44f, FullyEmerged, MaxDrop), Is.EqualTo(19.8f).Within(0.2f));
            Assert.That(LookoutHorizon.Drop(7546f, -0.5f, FullyEmerged, MaxDrop), Is.EqualTo(56.1f).Within(0.2f));
        }

        [Test]
        public void AHigherEyeSeesMoreOfTheIsland()
        {
            float deck = LookoutHorizon.Drop(8000f, 3f, FullyEmerged, MaxDrop);
            float aloft = LookoutHorizon.Drop(8000f, 18f, FullyEmerged, MaxDrop);
            Assert.That(deck - aloft, Is.EqualTo(30f).Within(0.01f), "twice the 15 m climb");
        }

        [Test]
        public void FadesInFromFullyEmergedToTwoAndAQuarterTimesIt()
        {
            Assert.That(LookoutHorizon.Drop(900f, 0f, FullyEmerged, MaxDrop), Is.EqualTo(0f));
            float full = 1625f * 1625f / (2f * LookoutHorizon.HorizonRadius);
            Assert.That(LookoutHorizon.Drop(1625f, 0f, FullyEmerged, MaxDrop), Is.EqualTo(full * 0.5f).Within(0.001f));
        }

        [Test]
        public void NeverRaisesAnIslandPastMaxDrop()
        {
            Assert.That(LookoutHorizon.Drop(3000f, 40f, FullyEmerged, MaxDrop), Is.EqualTo(MaxDrop));
        }
    }
}
