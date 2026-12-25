using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Stand first layer on end: which poses are preferred on the floor.</summary>
    [TestFixture]
    public class CargoFirstLayerTests
    {
        [Test]
        public void OnlyCargoRestingOnTheFloorIsTheFirstLayer()
        {
            Assert.That(CargoFirstLayer.IsOnFloor(1f, 1f), Is.True);
            Assert.That(CargoFirstLayer.IsOnFloor(0.97f, 1f), Is.True, "settled into the floor");
            Assert.That(CargoFirstLayer.IsOnFloor(1.1f, 1f), Is.True, "a sloping floor");
            Assert.That(CargoFirstLayer.IsOnFloor(1.3f, 1f), Is.False, "on a low crate");
        }

        [Test]
        public void TheTallestPoseComesFirst()
        {
            var first = new CargoFirstLayer();
            first.AddRoom(0, 0.3f);
            first.AddRoom(0, 0.9f);
            first.AddRoom(0, 0.5f);
            first.AddRoom(0, 0.9f);
            Assert.That(first.Tier(0, 0.9f, lengthwise: true), Is.EqualTo(0));
            Assert.That(first.Tier(0, 0.9f, lengthwise: false), Is.EqualTo(1));
            Assert.That(first.Tier(0, 0.5f, lengthwise: true), Is.EqualTo(2));
            Assert.That(first.Tier(0, 0.3f, lengthwise: false), Is.EqualTo(5));
        }

        [Test]
        public void WithNoRoomToStandTheNextTallestIsPreferred()
        {
            var first = new CargoFirstLayer();
            first.AddRoom(0, 0.3f);
            first.AddRoom(0, 0.5f);
            first.AddRoom(1, 0.9f);
            Assert.That(first.Tier(0, 0.5f, lengthwise: true), Is.EqualTo(0), "a low hold; the deck's room doesn't count");
            Assert.That(first.Tier(0, 0.3f, lengthwise: true), Is.EqualTo(2));
        }

        [Test]
        public void ACubeHasOneHeight()
        {
            var first = new CargoFirstLayer();
            first.AddRoom(0, 0.5f);
            first.AddRoom(0, 0.505f);
            Assert.That(first.Tier(0, 0.5f, lengthwise: true), Is.EqualTo(0));
            Assert.That(first.Tier(0, 0.505f, lengthwise: true), Is.EqualTo(0));
        }
    }
}
