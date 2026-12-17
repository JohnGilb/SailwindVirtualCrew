using System.Collections.Generic;
using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>How a freshly painted run combines with the runs already stored in its column.</summary>
    [TestFixture]
    public class CargoAreaTests
    {
        private static CargoArea.Run R(float floor, float ceiling, bool capped = false)
        {
            return new CargoArea.Run { FloorY = floor, CeilingY = ceiling, Capped = capped };
        }

        private static List<CargoArea.Run> Column(CargoArea area)
        {
            Assert.That(area.TryGetColumn(0, 0, out var stored), Is.True);
            var runs = new List<CargoArea.Run>(stored);
            runs.Sort((a, b) => a.FloorY.CompareTo(b.FloorY));
            return runs;
        }

        [Test]
        public void FreshFloorReplacesStaleLowerFloor()
        {
            // Painted before a probing fix: floor taken from the hull skin under the planks.
            var area = new CargoArea();
            area.AddRun(0, 0, R(-1.226f, 0.5f, capped: true));
            area.AddRun(0, 0, R(-1.1f, 0.2f, capped: true));

            var runs = Column(area);
            Assert.That(runs, Has.Count.EqualTo(1));
            Assert.That(runs[0].FloorY, Is.EqualTo(-1.1f).Within(0.0005f));
            // The space above a capped top, painted earlier with a higher limit, is kept.
            Assert.That(runs[0].CeilingY, Is.EqualTo(0.5f).Within(0.0005f));
            Assert.That(runs[0].Capped, Is.True);
            Assert.That(area.RunCount, Is.EqualTo(1));
        }

        [Test]
        public void FreshRealTopTrimsStoredRunAboveIt()
        {
            var area = new CargoArea();
            area.AddRun(0, 0, R(-1.1f, 1.0f, capped: true));
            area.AddRun(0, 0, R(-1.1f, 0.4f));

            var runs = Column(area);
            Assert.That(runs, Has.Count.EqualTo(1));
            Assert.That(runs[0].CeilingY, Is.EqualTo(0.4f).Within(0.0005f));
            Assert.That(runs[0].Capped, Is.False);
        }

        [Test]
        public void HigherFreshCapRaisesStoredTop()
        {
            var area = new CargoArea();
            area.AddRun(0, 0, R(-1.1f, 0.2f, capped: true));
            area.AddRun(0, 0, R(-1.1f, 0.9f, capped: true));

            var runs = Column(area);
            Assert.That(runs, Has.Count.EqualTo(1));
            Assert.That(runs[0].CeilingY, Is.EqualTo(0.9f).Within(0.0005f));
        }

        [Test]
        public void RunsTouchingAcrossSingleSidedFloorStaySeparate()
        {
            var area = new CargoArea();
            area.AddRun(0, 0, R(-1.6f, -1.1f));
            area.AddRun(0, 0, R(-1.1f, 0.2f, capped: true));

            var runs = Column(area);
            Assert.That(runs, Has.Count.EqualTo(2));
            Assert.That(runs[0].CeilingY, Is.EqualTo(-1.1f).Within(0.0005f));
            Assert.That(runs[1].FloorY, Is.EqualTo(-1.1f).Within(0.0005f));
            Assert.That(area.RunCount, Is.EqualTo(2));
        }

        [Test]
        public void CappedTopContinuesIntoTouchingRunAbove()
        {
            var area = new CargoArea();
            area.AddRun(0, 0, R(0.2f, 1.4f));
            area.AddRun(0, 0, R(-1.1f, 0.2f, capped: true));

            var runs = Column(area);
            Assert.That(runs, Has.Count.EqualTo(1));
            Assert.That(runs[0].FloorY, Is.EqualTo(-1.1f).Within(0.0005f));
            Assert.That(runs[0].CeilingY, Is.EqualTo(1.4f).Within(0.0005f));
            Assert.That(runs[0].Capped, Is.False);
        }

        [Test]
        public void RepaintingSameRunLeavesVersionAlone()
        {
            var area = new CargoArea();
            area.AddRun(0, 0, R(-1.1f, 0.2f, capped: true));
            int version = area.Version;

            area.AddRun(0, 0, R(-1.1f, 0.2f, capped: true));
            Assert.That(area.Version, Is.EqualTo(version));

            // A lower cap than what is stored changes nothing either.
            area.AddRun(0, 0, R(-1.1f, 0.0f, capped: true));
            Assert.That(area.Version, Is.EqualTo(version));
            Assert.That(Column(area)[0].CeilingY, Is.EqualTo(0.2f).Within(0.0005f));
        }

        [Test]
        public void HoldPaintedUpTheCompanionwayStaysBelowTheOpenDeck()
        {
            var area = new CargoArea();
            // Hold under the deck (x 0-9), stairs open to the sky climbing 0.3m a column (x 10-16), open deck (x 17-30).
            for (int x = 0; x < 10; x++)
                area.AddRun(x, 0, R(0f, 2.0f));
            for (int x = 10; x < 17; x++)
                area.AddRun(x, 0, R((x - 9) * 0.3f, 7f, capped: true));
            for (int x = 17; x < 31; x++)
                area.AddRun(x, 0, R(2.3f, 7f, capped: true));

            Assert.That(area.GetLevel(0, 0, 0f), Is.EqualTo(0));
            Assert.That(area.GetLevel(25, 0, 2.3f), Is.EqualTo(1), "the open deck");
            Assert.That(area.GetLevel(10, 0, 0.3f), Is.EqualTo(1), "the stairs go with the deck they lead to");
            Assert.That(area.FindIslands(), Has.Count.EqualTo(2));
            Assert.That(area.GetLevelFloor(0), Is.EqualTo(0f));
            Assert.That(area.GetLevelFloor(1), Is.EqualTo(0.3f).Within(0.0005f), "layers on the deck count from the foot of the stairs");
        }

        [Test]
        public void OpenHatchFootSharesTheHoldsLevel()
        {
            var area = new CargoArea();
            for (int x = 0; x < 10; x++)
                area.AddRun(x, 0, x >= 4 && x < 6 ? R(0f, 7f, capped: true) : R(0f, 2.0f));

            Assert.That(area.FindIslands(), Has.Count.EqualTo(3));
            Assert.That(area.GetLevel(5, 0, 0f), Is.EqualTo(0));
            Assert.That(area.GetLevel(0, 0, 0f), Is.EqualTo(0));
            Assert.That(area.GetLevel(9, 0, 0f), Is.EqualTo(0));
        }

        [Test]
        public void EffectiveCeilingIsTheLowerOfTopAndStackHeight()
        {
            var area = new CargoArea { StackHeight = 2.5f };

            // A real deck 2m up stops the stack there.
            Assert.That(area.EffectiveCeiling(R(0f, 2f)), Is.EqualTo(2f).Within(0.0005f));
            // A high deck leaves the stack height in charge.
            Assert.That(area.EffectiveCeiling(R(0f, 4f)), Is.EqualTo(2.5f).Within(0.0005f));
            // A capped top is the end of the probed space: above it was never checked, so nothing above it is offered.
            Assert.That(area.EffectiveCeiling(R(0f, 1.5f, capped: true)), Is.EqualTo(1.5f).Within(0.0005f));
            Assert.That(area.EffectiveCeiling(R(0f, 6f, capped: true)), Is.EqualTo(2.5f).Within(0.0005f));
            // A legacy cap is ignored, as it was when painted.
            var legacy = R(0f, 1.5f, capped: true);
            legacy.LegacyCap = true;
            Assert.That(area.EffectiveCeiling(legacy), Is.EqualTo(2.5f).Within(0.0005f));
        }

        [Test]
        public void VolumeCountsOnlyUsableHeight()
        {
            var area = new CargoArea { StackHeight = 2f };
            area.AddRun(0, 0, R(0f, 6f, capped: true));
            Assert.That(area.VolumeCubicMeters, Is.EqualTo(2f * CargoArea.CellSize * CargoArea.CellSize).Within(1e-5f));
        }

        [Test]
        public void Version2CappedTopsLoadAsLegacyCaps()
        {
            string data;
            using (var stream = new System.IO.MemoryStream())
            using (var writer = new System.IO.BinaryWriter(stream))
            {
                writer.Write((byte)2);
                writer.Write((short)2500);
                writer.Write(2);
                writer.Write((short)0); writer.Write((short)0); writer.Write((short)0); writer.Write((short)1500); writer.Write((byte)1);
                writer.Write((short)1); writer.Write((short)0); writer.Write((short)0); writer.Write((short)1200); writer.Write((byte)0);
                writer.Flush();
                data = System.Convert.ToBase64String(stream.ToArray());
            }

            var area = CargoArea.FromSaveString(data);
            Assert.That(area.RunCount, Is.EqualTo(2));
            var capped = Column(area)[0];
            Assert.That(capped.Capped, Is.True);
            Assert.That(capped.LegacyCap, Is.True);
            Assert.That(area.TryGetColumn(1, 0, out var real), Is.True);
            Assert.That(real[0].LegacyCap, Is.False);
        }

        [Test]
        public void SaveRoundTripKeepsCapFlags()
        {
            var area = new CargoArea { StackHeight = 3f };
            area.AddRun(0, 0, R(0f, 6f, capped: true));
            var legacy = R(0f, 1.5f, capped: true);
            legacy.LegacyCap = true;
            area.AddRun(1, 0, legacy);
            area.AddRun(2, 0, R(0f, 1.2f));

            var loaded = CargoArea.FromSaveString(area.ToSaveString());
            Assert.That(loaded.StackHeight, Is.EqualTo(3f).Within(0.0005f));
            Assert.That(loaded.TryGetColumn(0, 0, out var a) && a[0].Capped && !a[0].LegacyCap, Is.True);
            Assert.That(loaded.TryGetColumn(1, 0, out var b) && b[0].Capped && b[0].LegacyCap, Is.True);
            Assert.That(loaded.TryGetColumn(2, 0, out var c) && !c[0].Capped && !c[0].LegacyCap, Is.True);
        }

        [Test]
        public void FreshProbedRunReplacesLegacyCap()
        {
            var area = new CargoArea();
            var legacy = R(-1.1f, 0.4f, capped: true);
            legacy.LegacyCap = true;
            area.AddRun(0, 0, legacy);
            area.AddRun(0, 0, R(-1.1f, 0.9f));

            var runs = Column(area);
            Assert.That(runs, Has.Count.EqualTo(1));
            Assert.That(runs[0].LegacyCap, Is.False);
            Assert.That(runs[0].CeilingY, Is.EqualTo(0.9f).Within(0.0005f));
        }
    }
}
