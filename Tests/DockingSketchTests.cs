using SailwindVirtualCrew.Core;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class DockingSketchTests
    {
        private const float Aspect = 1.18f;

        [Test]
        public void ADrawnChartIsSavedAsItIs()
        {
            var data = new VirtualCrewSaveData { navigatorMaps = new List<NavigatorMapSaveData> { new NavigatorMapSaveData
            {
                instanceId = 7, settings = new NavigatorMapSettings { kind = NavigatorMapKind.Docking },
                docking = DockingSketch.In(Harbour(), Way(-150f, 100f, 0f, 90f, 0f, 40f), Aspect),
            } } };
            string json = ModSaveIO.ToJson(data);
            var back = ModSaveIO.FromJson(json).navigatorMaps[0];
            Assert.That(back.docking.route, Is.EqualTo(data.navigatorMaps[0].docking.route));
            Assert.That(back.docking.coast.Count, Is.GreaterThan(0).And.EqualTo(data.navigatorMaps[0].docking.coast.Count));
            Assert.That(ModSaveIO.ToJson(ModSaveIO.FromJson(json)), Is.EqualTo(json), "lossless");
        }

        // 400 m square, 2 m to a cell; a square island 60 m wide in the middle, and what else is asked for.
        private static HarbourPicture Harbour()
        {
            var h = new HarbourPicture(-200f, -200f, 2f, 200, 200);
            Fill(h, -30f, -30f, 30f, 30f, HarbourGround.Land);
            Fill(h, 60f, 60f, 90f, 90f, HarbourGround.Shallow);
            Fill(h, -90f, -90f, -80f, -60f, HarbourGround.Vessel);
            return h;
        }

        private static void Fill(HarbourPicture h, float x0, float z0, float x1, float z1, HarbourGround what)
        {
            for (int j = 0; j < h.Height; j++)
                for (int i = 0; i < h.Width; i++)
                {
                    float x = h.X0 + h.Cell * (i + 0.5f), z = h.Z0 + h.Cell * (j + 0.5f);
                    if (x > x0 && x < x1 && z > z0 && z < z1) h.Cells[j * h.Width + i] = what;
                }
        }

        private static DockingRoute Way(params float[] xz)
        {
            var route = new DockingRoute { Berth = new DockingBerth { LieX = xz[xz.Length - 2], LieZ = xz[xz.Length - 1], LieHeading = 90f }, Ship = new DockingShip(),
                Wind = new DockingWind { From = 45f, Speed = 6f } };
            for (int i = 0; i < xz.Length; i += 2) route.Points.Add(new RoutePoint { X = xz[i], Z = xz[i + 1] });
            return route;
        }

        // Positive: anticlockwise, the inside to the left.
        private static float Area(float[] line)
        {
            float area = 0f;
            for (int i = 0; i + 3 < line.Length; i += 2) area += line[i] * line[i + 3] - line[i + 2] * line[i + 1];
            return area / 2f;
        }

        [Test]
        public void OnlyTheShoreIsDrawnWithTheLandToItsLeft()
        {
            var shore = DockingSketch.Shore(Harbour(), -200f, -200f, 200f, 200f, 1f, 10f);
            Assert.That(shore.Count, Is.EqualTo(1), "neither the shallows nor the vessel");
            Assert.That(shore[0].Take(2), Is.EqualTo(shore[0].Skip(shore[0].Length - 2)), "it closes");
            Assert.That(Area(shore[0]), Is.InRange(2900f, 3700f));
        }

        [Test]
        public void AShoreThatLeavesTheFrameStaysOpen()
        {
            var shore = DockingSketch.Shore(Harbour(), -100f, 0f, 100f, 100f, 1f, 10f);
            Assert.That(shore.Count, Is.EqualTo(1));
            Assert.That(shore[0][1], Is.LessThan(2f));
            Assert.That(shore[0][shore[0].Length - 1], Is.LessThan(2f));
            Assert.That(shore[0].Where((v, i) => i % 2 == 1).Max(), Is.EqualTo(30f).Within(2f));
        }

        [Test]
        public void IsletsTooSmallToMatterAreLeftOut()
        {
            var h = Harbour();
            Fill(h, 100f, -100f, 104f, -96f, HarbourGround.Land);
            Assert.That(DockingSketch.Shore(h, -200f, -200f, 200f, 200f, 1f, 30f).Count, Is.EqualTo(1));
            Assert.That(DockingSketch.Shore(h, -200f, -200f, 200f, 200f, 1f, 2f).Count, Is.EqualTo(2));
        }

        [Test]
        public void LandThatTouchesOnlyAtACornerIsFollowedToTheEnd()
        {
            var h = new HarbourPicture(0f, 0f, 1f, 20, 20);
            Fill(h, 5f, 5f, 10f, 10f, HarbourGround.Land);
            Fill(h, 10f, 10f, 15f, 15f, HarbourGround.Land);
            Assert.That(DockingSketch.Shore(h, 0f, 0f, 20f, 20f, 0.5f, 1f).Sum(Area), Is.InRange(35f, 55f));
        }

        [Test]
        public void TheWholeWayIsOnTheSheet()
        {
            var sketch = DockingSketch.In(Harbour(), Way(-150f, 100f, 0f, 90f, 0f, 40f), Aspect);
            for (int i = 0; i < sketch.route.Length; i += 2)
            {
                Assert.That(System.Math.Abs(sketch.route[i] - sketch.frameX), Is.LessThan(sketch.frameHeight * Aspect / 2f));
                Assert.That(System.Math.Abs(sketch.route[i + 1] - sketch.frameZ), Is.LessThan(sketch.frameHeight / 2f));
            }
            Assert.That(sketch.outward, Is.False);
            Assert.That(sketch.shipZ, Is.EqualTo(40f));
        }

        [Test]
        public void ATackIsOneMark()
        {
            var way = Way(0f, 100f, 10f, 100f, 20f, 100f, 30f, 100f, 40f, 90f, 40f, 40f);
            foreach (int i in new[] { 1, 2, 3 }) way.Points[i] = new RoutePoint { X = way.Points[i].X, Z = way.Points[i].Z, Tack = true };
            Assert.That(DockingSketch.In(Harbour(), way, Aspect).tacks, Is.EqualTo(new[] { 20f, 100f }));
        }

        [Test]
        public void TheRestOfTheSameWayNeedsNoNewDrawing()
        {
            var drawn = DockingSketch.In(Harbour(), Way(-150f, 100f, 0f, 90f, 0f, 40f), Aspect);
            Assert.That(drawn.SameWayAs(DockingSketch.In(Harbour(), Way(-70f, 97f, 0f, 92f, 0f, 41f), Aspect)), Is.True);
            Assert.That(drawn.SameWayAs(DockingSketch.In(Harbour(), Way(-150f, 100f, -80f, 0f, 0f, 40f), Aspect)), Is.False, "another way to the berth");
            Assert.That(drawn.SameWayAs(DockingSketch.In(Harbour(), Way(-150f, 100f, 0f, 90f, 40f, 40f), Aspect)), Is.False, "another berth");
            Assert.That(drawn.SameWayAs(null), Is.False);
        }

        [Test]
        public void TheSameWayInAnotherWindIsDrawnAgain()
        {
            DockingSketch Wind(float from)
            {
                var sketch = DockingSketch.In(Harbour(), Way(-150f, 100f, 0f, 90f, 0f, 40f), Aspect);
                sketch.windFrom = from;
                return sketch;
            }
            Assert.That(Wind(45f).SameWayAs(Wind(105f)), Is.False);
            Assert.That(Wind(350f).SameWayAs(Wind(5f)), Is.True, "across north");
        }

        [Test]
        public void TheWayOutIsDrawnFromTheQuay()
        {
            var route = new DepartureRoute { Start = new DepartureStart { X = 0f, Z = 40f, Heading = 270f }, Ship = new DockingShip(),
                Points = new List<RoutePoint> { new RoutePoint { X = 0f, Z = 45f }, new RoutePoint { X = -150f, Z = 120f } } };
            var sketch = DockingSketch.Out(Harbour(), route, Aspect);
            Assert.That((sketch.outward, sketch.shipX, sketch.shipZ, sketch.shipHeading), Is.EqualTo((true, 0f, 40f, 270f)));
        }
    }
}
