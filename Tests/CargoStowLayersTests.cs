using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Layered stowing: which spots are layered, in which layer, and how stages sort.</summary>
    [TestFixture]
    public class CargoStowLayersTests
    {
        [Test]
        public void StagesSortLayersThenTightThenTheNextLevel()
        {
            int layer0 = CargoStowLayers.Stage(0, true, 0);
            int layer5 = CargoStowLayers.Stage(0, true, 5);
            int tight = CargoStowLayers.Stage(0, false, 0);
            int nextLevel = CargoStowLayers.Stage(1, true, 0);
            Assert.That(layer0, Is.LessThan(layer5));
            Assert.That(layer5, Is.LessThan(tight));
            Assert.That(tight, Is.LessThan(nextLevel));
            Assert.That(CargoStowLayers.IsTight(tight), Is.True);
            Assert.That(CargoStowLayers.IsTight(layer5), Is.False);
            Assert.That(CargoStowLayers.LevelOf(nextLevel), Is.EqualTo(1));
            Assert.That(CargoStowLayers.Describe(layer5), Is.EqualTo("layer 5"));
            Assert.That(CargoStowLayers.Describe(tight), Is.EqualTo("tight"));
        }

        [Test]
        public void TheLayerCountsTheItemsOwnHeights()
        {
            Assert.That(CargoStowLayers.Layer(0f, 0.4f), Is.EqualTo(0));
            Assert.That(CargoStowLayers.Layer(-0.01f, 0.4f), Is.EqualTo(0), "settled a touch into the floor");
            Assert.That(CargoStowLayers.Layer(0.2f, 0.4f), Is.EqualTo(0), "on a low pallet or a step of the floor");
            Assert.That(CargoStowLayers.Layer(0.4f, 0.4f), Is.EqualTo(1), "on top of one like it");
            Assert.That(CargoStowLayers.Layer(0.39f, 0.4f), Is.EqualTo(1));
            Assert.That(CargoStowLayers.Layer(0.8f, 0.4f), Is.EqualTo(2));
            Assert.That(CargoStowLayers.Layer(0.5f, 0f), Is.EqualTo(0), "no height measured");
        }

        [Test]
        public void OpenSpotsAreAlwaysLayered()
        {
            Assert.That(CargoStowLayers.IsLayered(true, roofed: false, layerRoofed: false, rest: 2f, walkLimit: float.PositiveInfinity), Is.True);
        }

        [Test]
        public void RoofedSpotsAreLayeredOnlyWithTheSettingAndHeadroom()
        {
            Assert.That(CargoStowLayers.IsLayered(true, roofed: true, layerRoofed: false, rest: 0f, walkLimit: 1f), Is.False);
            Assert.That(CargoStowLayers.IsLayered(true, roofed: true, layerRoofed: true, rest: 0f, walkLimit: 1f), Is.True);
            Assert.That(CargoStowLayers.IsLayered(true, roofed: true, layerRoofed: true, rest: 1.005f, walkLimit: 1f), Is.True, "rounding");
            Assert.That(CargoStowLayers.IsLayered(true, roofed: true, layerRoofed: true, rest: 1.05f, walkLimit: 1f), Is.False);
        }

        [Test]
        public void TurnedPosesAreNeverLayered()
        {
            Assert.That(CargoStowLayers.IsLayered(false, roofed: false, layerRoofed: true, rest: 0f, walkLimit: float.PositiveInfinity), Is.False);
        }

        [Test]
        public void ClearanceCoversTheMeasuredCapsuleEdge() =>
            Assert.That(CargoStowLayers.WalkClearance, Is.GreaterThanOrEqualTo(1.33f));
    }
}
