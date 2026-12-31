using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core.Json;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>What New Game Plus takes into a new game, on the fixtures' real saves.</summary>
    [TestFixture]
    public class CrewCarryOverTests
    {
        private static object Stored(string fixture) => MonoSaveReader.Read<object>(
            Path.Combine(ModSaveTests.RepoRoot(), "Harness", "Fixtures", fixture, "save", "mod", "com.zorkinian.virtualcrew.save"));

        public static IEnumerable<string> Fixtures() => ModSaveTests.FixtureModSaves();

        private static VirtualCrewSaveData Prepare(object stored, CrewCarryOver.Request request) =>
            ModSaveIO.FromStored(CrewCarryOver.Prepare(stored, JsonData.Serialize(request)), out _);

        private static int AShip(VirtualCrewSaveData data) =>
            data.vessels.Keys.Where(k => k.StartsWith("vessel#")).Select(k => int.Parse(k.Substring(7))).DefaultIfEmpty(0).First();

        [TestCaseSource(nameof(Fixtures))]
        public void DescribesWhatASaveHolds(string fixture)
        {
            var stored = Stored(fixture);
            var data = ModSaveIO.FromStored(stored, out _);
            var summary = JsonData.Deserialize<CrewCarryOver.Summary>(CrewCarryOver.Describe(stored));
            Assert.That(summary.crew, Is.EqualTo(data.shipCrew.Count));
            Assert.That(summary.crewNames, Is.EqualTo(data.shipCrew.Select(c => c.name)));
            foreach (var ship in summary.ships)
                Assert.That(ship.name, Is.EqualTo(data.vessels["vessel#" + ship.sceneIndex].friendlyName));
        }

        [TestCaseSource(nameof(Fixtures))]
        public void CarriesTheCrewAndOnlyTheirShip(string fixture)
        {
            var stored = Stored(fixture);
            var before = ModSaveIO.FromStored(stored, out _);
            int ship = AShip(before);
            var after = Prepare(stored, new CrewCarryOver.Request { shipIndex = ship, crew = true });

            Assert.That(after.shipCrew.Select(c => c.id), Is.EqualTo(before.shipCrew.Select(c => c.id)));
            Assert.That(after.shipCrew.Select(c => c.appearance), Is.EqualTo(before.shipCrew.Select(c => c.appearance)));
            Assert.That(after.shipCrew.All(c => c.refreshBonus == 0 && c.refreshUntilDay == 0 && c.watchDayOfficers == null));
            Assert.That(after.vessels.Keys, Is.EquivalentTo(ship == 0 ? new string[0] : new[] { "vessel#" + ship }));
            foreach (var kv in after.vessels)
            {
                Assert.That(kv.Value.friendlyName, Is.EqualTo(before.vessels[kv.Key].friendlyName));
                Assert.That(kv.Value.sailGroups.Select(g => g.name), Is.EqualTo(before.vessels[kv.Key].sailGroups.Select(g => g.name)));
                Assert.That(kv.Value.customWorkstationLocations.Keys, Is.EquivalentTo(before.vessels[kv.Key].customWorkstationLocations.Keys));
                Assert.That(kv.Value.navigatorShipLog, Is.Empty);
                Assert.That(kv.Value.keptCargoInstanceIds, Is.Empty, "no items came");
            }
            Assert.That(after.portCrewPools, Is.Null);
            Assert.That(after.piloting, Is.Null);
            Assert.That(after.navigatorIslandMap, Is.Null, "navigator data was not asked for");
            Assert.That(after.navigatorVoyageTrack, Is.Not.Null.And.Empty, "empty, or it is rebuilt from the ship's log");
            Assert.That(after.firstOfficerMaxHeelDegrees, Is.EqualTo(before.firstOfficerMaxHeelDegrees));
            Assert.That(after.maintenanceBailOneDeckhandThresholdPercent, Is.EqualTo(before.maintenanceBailOneDeckhandThresholdPercent));
        }

        [TestCaseSource(nameof(Fixtures))]
        public void NavigatorDataComesWithItsDaysReset(string fixture)
        {
            var stored = Stored(fixture);
            var before = ModSaveIO.FromStored(stored, out _);
            var after = Prepare(stored, new CrewCarryOver.Request { navigatorData = true, modIslands = true });
            Assert.That(after.shipCrew, Is.Null);
            Assert.That(after.vessels, Is.Empty);
            Assert.That(after.visitedPorts?.Count ?? 0, Is.EqualTo(before.visitedPorts?.Count ?? 0));
            Assert.That(after.navigatorIslandMap?.Count ?? 0, Is.EqualTo(before.navigatorIslandMap?.Count ?? 0));
            Assert.That((after.navigatorIslandMap?.Values ?? Enumerable.Empty<NavigatorIslandMapEntrySaveData>())
                .SelectMany(i => i.sights ?? new List<NavigatorIslandSightSaveData>()).All(s => s.day == 0 && s.hours == 0));
        }

        [Test]
        public void ModIslandsStayBehindWhenTheyMoved()
        {
            var data = new VirtualCrewSaveData
            {
                landedIslands = new Dictionary<string, bool> { { "scene:3", true }, { "name:TI_4", true } },
                navigatorIslandMap = new Dictionary<string, NavigatorIslandMapEntrySaveData>
                {
                    { "scene:3", new NavigatorIslandMapEntrySaveData { name = "Gold Rock", latitudeSum = 1f, latitudeCount = 1 } },
                    { "name:TI_4", new NavigatorIslandMapEntrySaveData() },
                },
                navigatorMaps = new List<NavigatorMapSaveData>
                {
                    new NavigatorMapSaveData { instanceId = 5, trackHandledThroughDay = 90, fixes = { new NavigatorMapDrawnFix { localDay = 90 } } },
                    new NavigatorMapSaveData { instanceId = 6 },
                },
                scrollCases = new List<ScrollCaseSaveData>
                {
                    new ScrollCaseSaveData { instanceId = 7, charts = { 5, 6 } },
                    new ScrollCaseSaveData { instanceId = 8 },
                },
            };
            var after = Prepare(data, new CrewCarryOver.Request { navigatorData = true, itemIds = { 5, 7 } });
            Assert.That(after.scrollCases.Single().charts, Is.EqualTo(new[] { 5 }), "a case and the charts in it that came");
            Assert.That(after.landedIslands.Keys, Is.EqualTo(new[] { "scene:3" }));
            Assert.That(after.navigatorIslandMap.Keys, Is.EqualTo(new[] { "scene:3" }));
            Assert.That(after.navigatorIslandMap["scene:3"].Latitude, Is.EqualTo(1f));
            var map = after.navigatorMaps.Single();
            Assert.That(map.instanceId, Is.EqualTo(5), "only maps whose item came");
            Assert.That(map.fixes.Single().localDay, Is.EqualTo(90), "as drawn");
            Assert.That(map.settings.keepCurrent, Is.False);
            Assert.That(map.trackHandledThroughDay, Is.EqualTo(int.MinValue));
            Assert.That(data.navigatorMaps.Count, Is.EqualTo(2), "the source is not changed");
            Assert.That(data.navigatorMaps[0].settings.keepCurrent, Is.True);
        }

        [Test]
        public void CoastlinesStayWithTheirOwnGame()
        {
            var data = new VirtualCrewSaveData { coastlines = new List<CoastlineSaveData> { new CoastlineSaveData { index = 1, positionKey = "old" } } };
            var after = Prepare(data, new CrewCarryOver.Request { navigatorData = true });
            Assert.That(after.coastlines, Is.Null, "the new game bakes its own");

            var live = new VirtualCrewSaveData { coastlines = new List<CoastlineSaveData> { new CoastlineSaveData { index = 2, positionKey = "new" } } };
            Assert.That(CrewCarryOver.MergeInto(live, after).coastlines.Single().positionKey, Is.EqualTo("new"));
        }

        [Test]
        public void ItemRecordsFollowTheItemsAndOldShipKeysAreFound()
        {
            var data = new VirtualCrewSaveData
            {
                crateOwners = new Dictionary<int, string> { { 1, "Steward" }, { 2, "Navigator" } },
                cargoPayRecords = new Dictionary<int, CargoPaySaveData>
                {
                    { 1, new CargoPaySaveData { instanceId = 1, purchaseDay = 40 } },
                    { 2, new CargoPaySaveData { instanceId = 2 } },
                },
                shipCrew = new List<CrewmanSaveData> { new CrewmanSaveData { id = "a", name = "A" } },
                vessels = new Dictionary<string, VesselSaveData>
                {
                    { "dhow", new VesselSaveData { friendlyName = "Petrel", keptCargoInstanceIds = { 1, 2 }, inactiveCrewIds = new List<string> { "a" } } },
                    { "vessel#50", new VesselSaveData { friendlyName = "Other" } },
                },
            };
            var after = Prepare(data, new CrewCarryOver.Request { shipIndex = 20, shipModel = "dhow", itemIds = { 1 } });
            Assert.That(after.crateOwners.Keys, Is.EqualTo(new[] { 1 }));
            Assert.That(after.cargoPayRecords.Keys, Is.EqualTo(new[] { 1 }));
            Assert.That(after.cargoPayRecords[1].purchaseDay, Is.EqualTo(0));
            var ship = after.vessels["vessel#20"];
            Assert.That(ship.friendlyName, Is.EqualTo("Petrel"));
            Assert.That(ship.keptCargoInstanceIds, Is.EqualTo(new[] { 1 }));
            Assert.That(ship.inactiveCrewIds, Is.Null, "the crew stayed behind");
            Assert.That(after.vessels.Count, Is.EqualTo(1));
        }

        [Test]
        public void MergingKeepsTheNewGamesOwnWhereNothingCame()
        {
            var live = new VirtualCrewSaveData
            {
                shipCrew = new List<CrewmanSaveData>(),
                visitedPorts = new Dictionary<string, bool> { { "Gold Rock City", true } },
                portCrewPools = new Dictionary<string, List<CrewmanSaveData>> { { "Gold Rock City", new List<CrewmanSaveData>() } },
                vessels = new Dictionary<string, VesselSaveData> { { "vessel#20", new VesselSaveData() } },
            };
            var crewOnly = CrewCarryOver.MergeInto(live, new VirtualCrewSaveData { shipCrew = new List<CrewmanSaveData> { new CrewmanSaveData { id = "a" } } });
            Assert.That(crewOnly.shipCrew.Count, Is.EqualTo(1));
            Assert.That(crewOnly.visitedPorts.Keys, Is.EqualTo(new[] { "Gold Rock City" }));
            Assert.That(crewOnly.vessels.Keys, Is.EqualTo(new[] { "vessel#20" }));
            Assert.That(crewOnly.portCrewPools, Is.SameAs(live.portCrewPools));

            live.activeVessel = "vessel#20";
            Assert.That(CrewCarryOver.MergeInto(live, new VirtualCrewSaveData { activeVessel = "vessel#50" }).activeVessel, Is.EqualTo("vessel#20"), "the ship of the game being played");

            var charted = CrewCarryOver.MergeInto(live, new VirtualCrewSaveData { visitedPorts = new Dictionary<string, bool> { { "Oasis", true } } });
            Assert.That(charted.shipCrew, Is.SameAs(live.shipCrew));
            Assert.That(charted.visitedPorts.Keys, Is.EquivalentTo(new[] { "Oasis", "Gold Rock City" }));
        }

        [Test]
        public void TheWorldMapIsRememberedWithTheNavigatorsData()
        {
            var seen = new VirtualCrewSaveData { navigatorWorldMapSeen = true };
            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(seen)).navigatorWorldMapSeen, Is.True, "saved");
            Assert.That(Prepare(seen, new CrewCarryOver.Request { navigatorData = true }).navigatorWorldMapSeen, Is.True);
            Assert.That(Prepare(seen, new CrewCarryOver.Request()).navigatorWorldMapSeen, Is.False);
            Assert.That(CrewCarryOver.MergeInto(seen, new VirtualCrewSaveData()).navigatorWorldMapSeen, Is.True, "the new game's own");
        }

        [Test]
        public void AnythingElseIsRefused()
        {
            Assert.That(CrewCarryOver.Describe(null), Is.Null);
            Assert.That(CrewCarryOver.Describe(42), Is.Null);
            Assert.That(CrewCarryOver.Prepare("{\"format\":\"other\"}", "{}"), Is.Null);
        }
    }
}
