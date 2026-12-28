using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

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

        // A hold (roofed, y 0), a deck over it (open, y 2.3), and a locker apart from both (roofed, y 0).
        private static CargoArea Ship()
        {
            var area = new CargoArea();
            for (int x = 0; x < 10; x++)
                for (int z = 0; z < 10; z++)
                {
                    area.AddRun(x, z, R(0f, 2.0f));
                    area.AddRun(x, z, R(2.3f, 7f, capped: true));
                }
            for (int x = 20; x < 26; x++)
                for (int z = 0; z < 6; z++)
                    area.AddRun(x, z, R(0f, 2.0f));
            return area;
        }

        private static string Names(CargoArea area) => string.Join(", ", area.Zones.ConvertAll(z => z.Level + " " + z.Name).ToArray());

        [Test]
        public void ZonesFillLowestFirstUntilThePlayerOrdersThem()
        {
            var area = Ship();
            Assert.That(Names(area), Is.EqualTo("0 Below deck, 0 Below deck 2, 1 On deck"));

            area.RenameZone(area.ZoneAt(22, 2, 0f), "  Locker ");
            Assert.That(Names(area), Is.EqualTo("0 Below deck, 0 Locker, 1 On deck"));

            area.MoveZone(area.ZoneAt(0, 0, 2.3f), -1);
            Assert.That(Names(area), Is.EqualTo("0 Below deck, 1 On deck, 2 Locker"));
            Assert.That(area.GetLevel(22, 2, 0f), Is.EqualTo(2));
            Assert.That(area.GetLevelFloor(1), Is.EqualTo(2.3f).Within(0.0005f));

            area.ClearZoneOrder();
            Assert.That(Names(area), Is.EqualTo("0 Below deck, 0 Locker, 1 On deck"));
        }

        [Test]
        public void ZonesTurnAwayTheKindsTheyAreTold()
        {
            var area = Ship();
            var deck = area.ZoneAt(5, 5, 2.3f);
            int version = area.Version;
            area.SetZoneTakes(deck, CargoKinds.WaterSensitive, false);
            Assert.That(area.Version, Is.GreaterThan(version), "the solver starts afresh");
            Assert.That(area.Takes(0, 0, 2.3f, CargoKinds.WaterSensitive | CargoKinds.Heavy), Is.False);
            Assert.That(area.Takes(0, 0, 2.3f, CargoKinds.Heavy), Is.True);
            Assert.That(area.Takes(0, 0, 0f, CargoKinds.WaterSensitive), Is.True);
            Assert.That(area.Restricts(CargoKinds.WaterSensitive), Is.True);
            Assert.That(area.Restricts(CargoKinds.Loose), Is.False);

            area.SetZoneTakes(area.ZoneAt(5, 5, 2.3f), CargoKinds.WaterSensitive, true);
            Assert.That(area.Restricts(CargoKinds.WaterSensitive), Is.False);
        }

        [Test]
        public void ZoneSettingsOutliveSavingAndRepainting()
        {
            var area = Ship();
            area.RenameZone(area.ZoneAt(5, 5, 2.3f), "Deck");
            area.SetZoneTakes(area.ZoneAt(5, 5, 2.3f), CargoKinds.Loose, false);
            area.MoveZone(area.ZoneAt(5, 5, 2.3f), -1);
            area.MoveZone(area.ZoneAt(5, 5, 2.3f), -1);

            var data = new VesselSaveData { cargoArea = area.ToSaveString() };
            area.WriteZones(data);
            var back = CargoArea.FromSaveString(data.cargoArea);
            back.ReadZones(data);
            Assert.That(Names(back), Is.EqualTo("0 Deck, 1 Below deck, 2 Below deck 2"));

            // The middle of the deck, where its cell is, is erased and what is left of it still goes by its name.
            for (int x = 3; x < 7; x++)
                for (int z = 3; z < 7; z++)
                    back.EraseRuns(x, z, 2.3f, 7f);
            Assert.That(back.ZoneAt(0, 0, 2.3f).Name, Is.EqualTo("Deck"));
            Assert.That(back.Takes(0, 0, 2.3f, CargoKinds.Loose), Is.False);

            back.Clear();
            Assert.That(back.Restricts(CargoKinds.Loose), Is.False);
            Assert.That(back.ZonesOrdered, Is.False);
        }

        [Test]
        public void CargoOutsideThePaintGoesByTheHighestFloorUnderItWhateverTheOrder()
        {
            var area = Ship();
            area.MoveZone(area.ZoneAt(5, 5, 2.3f), -1);
            area.MoveZone(area.ZoneAt(5, 5, 2.3f), -1);
            Assert.That(area.LevelOfCargo(new UnityEngine.Vector3(1.5f, 2.6f, 0f), 2.3f), Is.EqualTo(0), "on deck, which fills first");
        }

        [Test]
        public void AnAreaPaintedByAnOlderVersionHasItsDeckOnDeck()
        {
            var area = new CargoArea();
            for (int x = 0; x < 10; x++)
                for (int z = 0; z < 10; z++)
                {
                    area.AddRun(x, z, new CargoArea.Run { FloorY = -0.6f, CeilingY = 1f, Capped = true, LegacyCap = true });
                    area.AddRun(x, z, new CargoArea.Run { FloorY = 1.2f, CeilingY = 2.7f, Capped = true, LegacyCap = true });
                }
            Assert.That(Names(area), Is.EqualTo("0 Below deck, 1 On deck"));
        }

        private static readonly CargoDensity[] Goods =
        {
            new CargoDensity("sulfur", 120f), new CargoDensity("copper", 280f), new CargoDensity("sculptures", 146f),
            new CargoDensity("tea", 54f), new CargoDensity("books", 173f), new CargoDensity("tea", 60f),
        };

        [TestCase("sculptures", 146f)]
        [TestCase(" Copper ", 280f)]
        [TestCase("tea", 54f, TestName = "Of two goods with one name, the lighter")]
        [TestCase("moon rock", HeavyCargo.FallbackDensity, TestName = "Goods of a mod that is gone")]
        [TestCase(null, HeavyCargo.FallbackDensity)]
        public void HeavyStartsAtTheGoodsThePlayerChose(string startsAt, float line) =>
            Assert.That(HeavyCargo.Line(Goods, startsAt), Is.EqualTo(line));

        [Test]
        public void GoodsAreListedDensestFirst() =>
            Assert.That(string.Join(",", HeavyCargo.Sorted(Goods).ConvertAll(g => g.Name).ToArray()), Is.EqualTo("copper,books,sculptures,sulfur,tea,tea"));
    }
}
