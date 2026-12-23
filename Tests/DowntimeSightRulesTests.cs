using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The game's own things worth looking at, and where from (docs/DowntimeApi.md, Built-in sights).</summary>
    [TestFixture]
    public class DowntimeSightRulesTests
    {
        [Test]
        public void OnlyTheChosenItemsAreSights()
        {
            Assert.That(new[] { 120, 129, 240, 261, 263 }.Select(DowntimeSightRules.KindOf), Is.All.EqualTo(DowntimeSightKind.Painting));
            Assert.That(new[] { 137, 138 }.Select(DowntimeSightRules.KindOf), Is.All.EqualTo(DowntimeSightKind.ModelShip));
            Assert.That(new[] { 83, 84, 85, 160 }.Select(DowntimeSightRules.KindOf), Is.All.EqualTo(DowntimeSightKind.Instrument));
            // Lantern candles, the smaller spyglasses, the bookshelf and a wall shelf.
            Assert.That(new[] { 0, 119, 130, 161, 162, 180, 185, 239, 264 }.Select(DowntimeSightRules.KindOf), Is.All.EqualTo(DowntimeSightKind.None));
        }

        [Test]
        public void AnInstrumentIsLookedAtOnATableNotOnTheDeck()
        {
            Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.Instrument, 0.8f, 0.8f), Is.True);
            Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.Instrument, 0.05f, 1.5f), Is.False);
            Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.ModelShip, 0.47f, 1.1f), Is.True, "a big model on the deck, from a step back");
            Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.ModelShip, 0.47f, 0.5f), Is.False, "straight down at it");
        }

        [Test]
        public void NobodyCranesAtWhatIsOverhead()
        {
            Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.Painting, 2.0f, 1.2f), Is.True);
            Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.Painting, 3.5f, 1.2f), Is.False);
            Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.Painting, 1.5f, 5f), Is.False, "too far off");
        }

        [Test]
        public void TheChosenDistanceIsAlwaysAComfortableOne()
        {
            foreach (float size in new[] { 1.2f, 1.7f, 2.1f })
                Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.Painting, 1.4f, DowntimeSightRules.IdealDistance(DowntimeSightKind.Painting, 1.4f, size, 0.02f)), Is.True);
            for (float h = 0.5f; h <= 1.9f; h += 0.1f)
                Assert.That(DowntimeSightRules.CanLookAt(DowntimeSightKind.Instrument, h, DowntimeSightRules.IdealDistance(DowntimeSightKind.Instrument, h, 0.4f, 0.2f)), Is.True, "height " + h);
        }

        [Test]
        public void SquareOnBeatsFromTheEnd()
        {
            Assert.That(DowntimeSightRules.Penalty(1f, 1f, 0f), Is.LessThan(DowntimeSightRules.Penalty(1.2f, 1f, 1f)));
            Assert.That(DowntimeSightRules.Penalty(1f, 1f, 1f), Is.LessThan(DowntimeSightRules.Penalty(2f, 1f, 0f)), "but not from across the deck");
        }
    }
}
