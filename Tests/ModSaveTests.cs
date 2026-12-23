using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Formatters.Binary;
using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// Save compatibility. The mod's data is a BinaryFormatter-serialized VirtualCrewSaveData written by
    /// ModSaveBackups; the fixtures in Harness/Fixtures hold real saves from the developer's game, so they act
    /// as the "old-format payload" corpus: every fixture save must still deserialize.
    /// </summary>
    [TestFixture]
    public class ModSaveTests
    {
        internal static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, "Harness", "Fixtures"))) return dir.FullName;
            throw new DirectoryNotFoundException("repo root with Harness/Fixtures not found above " + TestContext.CurrentContext.TestDirectory);
        }

        public static IEnumerable<string> FixtureModSaves()
        {
            string fixtures = Path.Combine(RepoRoot(), "Harness", "Fixtures");
            return Directory.GetDirectories(fixtures)
                .Select(d => Path.Combine(d, "save", "mod", "com.zorkinian.virtualcrew.save"))
                .Where(File.Exists)
                .Select(p => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(p)))));
        }

        private static VirtualCrewSaveData LoadFixture(string fixture)
        {
            string path = Path.Combine(RepoRoot(), "Harness", "Fixtures", fixture, "save", "mod", "com.zorkinian.virtualcrew.save");
            // Fixtures captured before step 8 hold the BinaryFormatter object; later ones a JSON string.
            return ModSaveIO.FromStored(MonoSaveReader.Read<object>(path), out _);
        }

        internal static T RoundTrip<T>(T value)
        {
            using (var ms = new MemoryStream())
            {
                var bf = new BinaryFormatter();
                bf.Serialize(ms, value);
                ms.Position = 0;
                return (T)bf.Deserialize(ms);
            }
        }

        [Test]
        public void TheActiveVesselIsSaved()
        {
            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { activeVessel = "vessel#20" })).activeVessel, Is.EqualTo("vessel#20"));
            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData())).activeVessel, Is.Null, "none");
        }

        [Test]
        public void ThereAreFixtureSavesToTest()
        {
            Assert.That(FixtureModSaves().Count(), Is.GreaterThanOrEqualTo(1));
        }

        [TestCaseSource(nameof(FixtureModSaves))]
        public void FixtureSaveDeserializes(string fixture)
        {
            VirtualCrewSaveData data = LoadFixture(fixture);
            Assert.That(data.shipCrew, Is.Not.Null.And.Not.Empty, "ship crew");
            Assert.That(data.shipCrew.Select(c => c.id), Is.Unique, "crew ids");
            Assert.That(data.shipCrew.All(c => !string.IsNullOrEmpty(c.name)), "every crewman has a name");
            Assert.That(data.vessels, Is.Not.Null.And.Not.Empty, "vessel data");
        }

        [TestCaseSource(nameof(FixtureModSaves))]
        public void FixtureCrewRestoreThroughTheSaveConstructor(string fixture)
        {
            foreach (CrewmanSaveData d in LoadFixture(fixture).shipCrew)
            {
                Crewman c = ToCrewman(d);
                Assert.That(c.Id, Is.EqualTo(d.id));
                Assert.That(c.CurrentStamina, Is.InRange(0f, c.MaxStamina), d.name + " stamina within [0, max]");
                CrewmanSaveData again = c.ToSaveData();
                Assert.That(again.strength, Is.EqualTo(d.strength));
                Assert.That(again.shift, Is.EqualTo(d.shift));
                Assert.That(again.appearance, Is.EqualTo(d.appearance));
            }
        }

        [TestCaseSource(nameof(FixtureModSaves))]
        public void LegendaryCrewInSavesMatchTheCatalog(string fixture)
        {
            foreach (CrewmanSaveData d in LoadFixture(fixture).shipCrew.Where(c => LegendaryCrewCatalog.IsLegendaryId(c.id)))
            {
                Assert.That(LegendaryCrewCatalog.TryGet(d.id, out var def), Is.True);
                Assert.That(d.name, Is.EqualTo(def.Name), "legendary name");
                Assert.That(d.role, Is.EqualTo(def.Role), "legendary role");
            }
        }

        [TestCaseSource(nameof(FixtureModSaves))]
        public void FixtureSaveSurvivesARoundTrip(string fixture)
        {
            VirtualCrewSaveData data = LoadFixture(fixture);
            VirtualCrewSaveData copy = RoundTrip(data);
            Assert.That(copy.shipCrew.Select(c => c.id), Is.EqualTo(data.shipCrew.Select(c => c.id)));
            Assert.That(copy.vessels.Keys, Is.EquivalentTo(data.vessels.Keys));
        }

        /// <summary>The mod's own restore path (VirtualCrewManager.FromSaveData, private static).</summary>
        internal static Crewman ToCrewman(CrewmanSaveData d) =>
            (Crewman)typeof(VirtualCrewManager).GetMethod("FromSaveData", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Invoke(null, new object[] { d });

        [Test]
        public void CrewmanRoundTripsThroughSaveData()
        {
            var c = new Crewman("Ada", ShipRole.Navigator, new Random(7));
            c.SetShift(CrewShift.Night);
            c.SetAppearance("gender=1;head=2");
            c.DrainStamina(100f);
            c.AdrenalineCrash = true;

            CrewmanSaveData d = RoundTrip(c.ToSaveData());
            Crewman back = ToCrewman(d);

            Assert.That(back.Id, Is.EqualTo(c.Id));
            Assert.That(back.Name, Is.EqualTo("Ada"));
            Assert.That(back.Role, Is.EqualTo(ShipRole.Navigator));
            Assert.That(back.Shift, Is.EqualTo(CrewShift.Night));
            Assert.That(back.ModelIndex, Is.EqualTo(c.ModelIndex));
            Assert.That(back.CurrentStamina, Is.EqualTo(c.CurrentStamina));
            Assert.That(back.AdrenalineCrash, Is.True);
            Assert.That(back.Appearance, Is.EqualTo("gender=1;head=2"));
            Assert.That(back.AdvertisedStatLine(), Is.EqualTo(c.AdvertisedStatLine()));
            Assert.That(back.TrueStatLine(), Is.EqualTo(c.TrueStatLine()));
        }

        [Test]
        public void OldSaveDefaultsAreFilledIn()
        {
            // A CrewmanSaveData as written before stamina, model index, shift and appearance existed.
            var d = new CrewmanSaveData { name = "Old Tom", role = ShipRole.Deckhand, strength = 3, dexterity = 3, constitution = 3, intelligence = 3, wisdom = 3, charisma = 3 };
            Crewman c = ToCrewman(d);
            Assert.That(c.CurrentStamina, Is.EqualTo(c.MaxStamina), "missing stamina means fully rested");
            Assert.That(c.ModelIndex, Is.EqualTo(0), "missing model index");
            Assert.That(c.Shift, Is.EqualTo(CrewShift.AdHoc));
            Assert.That(c.Id, Is.Not.Null.And.Not.Empty, "missing id gets a fresh one");
            Assert.That(c.Appearance, Is.Null);
        }

        [Test]
        public void NewSaveDataHasSafeDefaults()
        {
            var data = new VirtualCrewSaveData();
            Assert.That(data.vessels, Is.Not.Null);
            Assert.That(data.firstOfficerAutoTrimEnabled, Is.True);
            Assert.That(data.maintenanceLanternLightHour, Is.EqualTo(18f));
            Assert.That(data.maintenanceLanternExtinguishHour, Is.EqualTo(6f));
            Assert.DoesNotThrow(() => RoundTrip(data));
        }
    }
}
