using System;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class StairwayTraceTests
    {
        // Resting heights measured on the Starling's stern steps (2026-12-30), from 0.7 m behind the hatch's middle on.
        private static readonly float[] Along = { -0.7f, -0.6f, -0.5f, -0.2f, 0f, 0.2f, 0.3f, 0.4f, 0.8f, 0.9f, 1f, 1.1f, 1.2f, 1.3f, 1.4f, 1.5f, 1.6f, 1.7f, 1.8f, 2.6f };
        private static readonly float[] Rest = { 3.58f, 3.5f, 3.24f, 2.94f, 2.64f, 2.33f, 2.24f, 1.74f, 1.42f, 1.21f, 1.14f, 1.07f, 1.01f, 0.95f, 0.89f, 0.83f, 0.78f, 0.73f, 0.69f, 0.69f };

        private static float Steps(float along)
        {
            int i = 1;
            while (i < Along.Length - 1 && along > Along[i]) i++;
            float t = Math.Max(0f, Math.Min(1f, (along - Along[i - 1]) / (Along[i] - Along[i - 1])));
            return Rest[i - 1] + (Rest[i] - Rest[i - 1]) * t;
        }

        private static int Deck(float along, float height) => along < -0.3f ? 1 : along > 1.79f ? 2 : 0;

        [Test]
        public void JoinsTheDecksAtBothEndsOfTheSteps()
        {
            var way = StairwayTrace.Find(Steps(0f), 0.05f, 3f, 0.45f, (a, from) => Steps(a), Deck);
            Assert.That(way, Is.Not.Null);
            Assert.That(way[0].Along, Is.EqualTo(-0.35f).Within(0.01f));
            Assert.That(way[way.Count - 1].Along, Is.EqualTo(1.8f).Within(0.01f));
            Assert.That(StairwayTrace.HeightAt(way, 1.1f), Is.EqualTo(1.07f).Within(0.02f));
        }

        [Test]
        public void StartsWhereTheFirstDeckIsLeftWhenTheHatchIsOnIt()
        {
            var way = StairwayTrace.Find(Steps(0f), 0.05f, 3f, 0.45f, (a, from) => Steps(a), (a, h) => a < 0.52f ? 1 : a > 1.79f ? 2 : 0);
            Assert.That(way[0].Along, Is.EqualTo(0.5f).Within(0.01f));
        }

        [Test]
        public void NoWayPastAWallOrAFall()
        {
            Assert.That(StairwayTrace.Find(Steps(0f), 0.05f, 3f, 0.45f, (a, from) => a > 1f ? (float?)null : Steps(a), Deck), Is.Null);
            Assert.That(StairwayTrace.Find(Steps(0f), 0.05f, 3f, 0.45f, (a, from) => a > 0.5f ? 0.69f : Steps(a), Deck), Is.Null);
        }

        [Test]
        public void NoWayThroughAHatchWithOnlyOneDeckUnderIt() =>
            Assert.That(StairwayTrace.Find(0f, 0.05f, 3f, 0.45f, (a, from) => 0f, (a, h) => 2), Is.Null);
    }
}
