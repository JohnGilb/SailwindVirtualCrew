using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    public class ScatteredLandTests
    {
        [Test]
        public void OnlyTheLagoonBedIsScattered()
        {
            Assert.That(IslandNames.IsScatteredLand("island 26 lagoon parent terrain (-1)"), Is.True);
            Assert.That(IslandNames.IsScatteredLand("name:island 26 lagoon parent terrain (-1)"), Is.True, "its island key");
            Assert.That(IslandNames.IsScatteredLand("island 26 Lagoon Temple"), Is.False);
            Assert.That(IslandNames.IsScatteredLand("scene:26"), Is.False);
            Assert.That(IslandNames.IsScatteredLand(null), Is.False);
        }

        [Test]
        public void EachSquareOfLandGivesItsHighestPoint()
        {
            var heights = new float[5, 4];
            for (int x = 0; x < 5; x++)
                for (int z = 0; z < 4; z++)
                    heights[x, z] = float.NegativeInfinity;
            heights[0, 0] = 3f;
            heights[1, 1] = 8f;
            heights[2, 0] = 0.5f; // awash
            heights[4, 3] = 2f;   // in a square cut short by the edge

            var points = LandHighPoints.Find(heights, 25f, 2, 1f);

            Assert.That(points.Count, Is.EqualTo(2));
            Assert.That(new[] { points[0].X, points[0].Z, points[0].Height }, Is.EqualTo(new[] { 25f, 25f, 8f }));
            Assert.That(new[] { points[1].X, points[1].Z, points[1].Height }, Is.EqualTo(new[] { 100f, 75f, 2f }));
        }

        [Test]
        public void AWarningSilencesOnlyTheReefItWasFor()
        {
            var warnings = new PlaceCooldowns(500f, 1200f);
            Assert.That(warnings.Remaining(0f, 0f, 10f), Is.EqualTo(0f));

            warnings.Start(0f, 0f, 10f);
            Assert.That(warnings.Remaining(300f, 300f, 110f), Is.EqualTo(1100f), "the same reef");
            Assert.That(warnings.Remaining(600f, 0f, 110f), Is.EqualTo(0f), "the next one");
            Assert.That(warnings.Remaining(0f, 0f, 1210f), Is.EqualTo(0f), "run out");

            warnings.Start(600f, 0f, 110f);
            Assert.That(warnings.Remaining(300f, 0f, 210f), Is.EqualTo(1100f), "between the two: the later one");
            warnings.Clear();
            Assert.That(warnings.Remaining(600f, 0f, 210f), Is.EqualTo(0f));
        }
    }
}
