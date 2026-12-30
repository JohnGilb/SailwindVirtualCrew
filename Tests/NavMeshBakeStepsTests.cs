using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>A shore bake is spread over steps that end on the edges between NavMesh tiles.</summary>
    public class NavMeshBakeStepsTests
    {
        [Test]
        public void EndsLieOnTileEdgesAndTheLastCoversEverything()
        {
            CollectionAssert.AreEqual(new[] { -100f, 0f, 100f, 180f }, NavMeshBakeSteps.Ends(-170f, 180f, 100f));
        }

        [Test]
        public void AnAreaInsideOneTileIsOneStep()
        {
            CollectionAssert.AreEqual(new[] { 90f }, NavMeshBakeSteps.Ends(10f, 90f, 100f));
        }

        [Test]
        public void AnAreaThatStartsOnAnEdgeHasNoEmptyFirstStep()
        {
            CollectionAssert.AreEqual(new[] { 0f, 100f }, NavMeshBakeSteps.Ends(-100f, 100f, 100f));
        }

        [Test]
        public void SliversGoWithTheirNeighbour()
        {
            CollectionAssert.AreEqual(new[] { 100f, 202f }, NavMeshBakeSteps.Ends(-2f, 202f, 100f));
        }

        [Test]
        public void WorkersAreOneLessThanTheProcessors()
        {
            Assert.AreEqual(15, NavMeshBakeSteps.Workers(16, 0));
            Assert.AreEqual(15, NavMeshBakeSteps.Workers(16, 0xFFFF));
            Assert.AreEqual(1, NavMeshBakeSteps.Workers(1, 1));
        }

        [Test]
        public void ProcessorsTheGameMayNotUseDoNotCount()
        {
            Assert.AreEqual(3, NavMeshBakeSteps.Workers(24, 0xF0));
        }

        [Test]
        public void FewWorkersHoldBackEveryFrameOfAStep()
        {
            foreach (int workers in new[] { 1, 3, 7 })
            {
                Assert.AreEqual(20, NavMeshBakeSteps.HoldBack(0, workers));
                // Three frames cover a step of about 0.1 s, a dozen even one of a second.
                Assert.That(Enumerable.Range(0, 3).Sum(f => NavMeshBakeSteps.HoldBack(f, workers)), Is.GreaterThanOrEqualTo(80));
                Assert.That(NavMeshBakeSteps.HoldBack(50, workers), Is.LessThanOrEqualTo(80));
            }
        }

        [Test]
        public void PlentyOfWorkersHoldBackOnlyAStepThatDragsOn()
        {
            for (int frame = 0; frame < 3; frame++)
                Assert.AreEqual(0, NavMeshBakeSteps.HoldBack(frame, 23));
            Assert.That(NavMeshBakeSteps.HoldBack(3, 23), Is.GreaterThan(0));
        }

        [Test]
        public void EndsAlwaysGrow()
        {
            for (float min = -300f; min < 300f; min += 7.3f)
            {
                var ends = NavMeshBakeSteps.Ends(min, min + 350f, 102.4f);
                Assert.AreEqual(min + 350f, ends.Last());
                Assert.IsTrue(ends[0] > min);
                for (int i = 1; i < ends.Count; i++)
                    Assert.IsTrue(ends[i] > ends[i - 1]);
                Assert.IsTrue(ends.Count <= 5);
            }
        }
    }
}
