using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core.Json;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class JsonDataTests
    {
        public enum Colour { Red, Green }

        public class Inner
        {
            public string name;
            public float[] position;
        }

        public class Outer
        {
            public int count = 7;
            public bool flag;
            public double ratio;
            public float small;
            public long big;
            public string text;
            public Colour colour;
            public Inner inner;
            public List<Inner> list;
            public Dictionary<string, float> byName;
            public Dictionary<int, string> byId;
            public Dictionary<string, List<int>> nested;
            [NonSerialized] public int skipped = 3;
        }

        [Test]
        public void RoundTripsPlainDataClasses()
        {
            var value = new Outer
            {
                count = 42,
                flag = true,
                ratio = 1.0 / 3.0,
                small = 0.1f,
                big = long.MaxValue,
                text = "quote \" backslash \\ newline \n tab \t unicode é \u0001",
                colour = Colour.Green,
                inner = new Inner { name = "deck", position = new[] { 1.5f, -2.25f, 1e-7f } },
                list = new List<Inner> { new Inner { name = "a" }, null },
                byName = new Dictionary<string, float> { { "z", 1f }, { "a", float.MaxValue } },
                byId = new Dictionary<int, string> { { 12, "twelve" }, { -3, null } },
                nested = new Dictionary<string, List<int>> { { "k", new List<int> { 1, 2 } } },
                skipped = 99,
            };

            string json = JsonData.Serialize(value);
            var back = JsonData.Deserialize<Outer>(json);

            Assert.That(back.count, Is.EqualTo(42));
            Assert.That(back.flag, Is.True);
            Assert.That(back.ratio, Is.EqualTo(1.0 / 3.0), "doubles round-trip exactly");
            Assert.That(back.small, Is.EqualTo(0.1f), "floats round-trip exactly");
            Assert.That(back.big, Is.EqualTo(long.MaxValue));
            Assert.That(back.text, Is.EqualTo(value.text));
            Assert.That(back.colour, Is.EqualTo(Colour.Green));
            Assert.That(back.inner.position, Is.EqualTo(new[] { 1.5f, -2.25f, 1e-7f }));
            Assert.That(back.list.Count, Is.EqualTo(2));
            Assert.That(back.list[1], Is.Null);
            Assert.That(back.byName["a"], Is.EqualTo(float.MaxValue));
            Assert.That(back.byId[12], Is.EqualTo("twelve"));
            Assert.That(back.byId[-3], Is.Null);
            Assert.That(back.nested["k"], Is.EqualTo(new[] { 1, 2 }));
            Assert.That(back.skipped, Is.EqualTo(3), "[NonSerialized] fields are not written");
            Assert.That(json, Does.Contain("\"colour\":\"Green\""), "enums by name");
            Assert.That(JsonData.Serialize(back), Is.EqualTo(json), "stable: the same data writes the same text");
        }

        [Test]
        public void MissingMembersKeepDefaultsAndUnknownOnesAreIgnored()
        {
            var back = JsonData.Deserialize<Outer>("{ \"flag\": true, \"fromTheFuture\": [1, {\"x\": null}], \"inner\": {} }");
            Assert.That(back.count, Is.EqualTo(7), "initialiser default kept");
            Assert.That(back.flag, Is.True);
            Assert.That(back.inner, Is.Not.Null);
            Assert.That(back.inner.name, Is.Null);
        }

        [Test]
        public void ParsesStandardJson()
        {
            var tree = (Dictionary<string, object>)JsonData.Parse(" {\"a\": [1, -2.5, 3e2, true, false, null, \"\\u00e9\\/\"]} ");
            var a = (List<object>)tree["a"];
            Assert.That(a[0], Is.EqualTo(1L));
            Assert.That(a[1], Is.EqualTo(-2.5));
            Assert.That(a[2], Is.EqualTo(300.0));
            Assert.That(a[3], Is.EqualTo(true));
            Assert.That(a[5], Is.Null);
            Assert.That(a[6], Is.EqualTo("é/"));
        }

        [TestCase("{")]
        [TestCase("[1,]")]
        [TestCase("{\"a\" 1}")]
        [TestCase("\"unterminated")]
        [TestCase("{} extra")]
        [TestCase("nul")]
        public void RejectsMalformedJson(string json)
        {
            Assert.Throws<FormatException>(() => JsonData.Parse(json));
        }

        [Test]
        public void IndentedOutputParsesToTheSameData()
        {
            var value = new Outer { inner = new Inner { name = "x", position = new float[0] }, list = new List<Inner>() };
            var compact = JsonData.Serialize(value);
            var indented = JsonData.Serialize(value, indented: true);
            Assert.That(indented, Does.Contain("\n"));
            Assert.That(JsonData.Serialize(JsonData.Deserialize<Outer>(indented)), Is.EqualTo(compact));
        }
    }

    /// <summary>The JSON save (architecture step 8) against every real save in the fixtures.</summary>
    [TestFixture]
    public class JsonSaveTests
    {
        private static VirtualCrewSaveData LoadLegacy(string fixture) =>
            ModSaveIO.FromStored(MonoSaveReader.Read<object>(Path.Combine(ModSaveTests.RepoRoot(), "Harness", "Fixtures", fixture, "save", "mod", "com.zorkinian.virtualcrew.save")), out _);

        [TestCaseSource(typeof(ModSaveTests), nameof(ModSaveTests.FixtureModSaves))]
        public void LegacySaveConvertsToJsonAndBack(string fixture)
        {
            VirtualCrewSaveData legacy = LoadLegacy(fixture);
            string json = ModSaveIO.ToJson(legacy);
            VirtualCrewSaveData back = ModSaveIO.FromJson(json);

            Assert.That(ModSaveIO.ToJson(back), Is.EqualTo(json), "JSON -> data -> JSON is lossless");
            Assert.That(back.shipCrew.Select(c => c.id), Is.EqualTo(legacy.shipCrew.Select(c => c.id)), "crew ids");
            Assert.That(back.shipCrew.Select(c => c.role), Is.EqualTo(legacy.shipCrew.Select(c => c.role)), "roles");
            Assert.That(back.shipCrew.Select(c => c.currentStamina), Is.EqualTo(legacy.shipCrew.Select(c => c.currentStamina)), "stamina, exactly");
            Assert.That(back.vessels.Keys, Is.EquivalentTo(legacy.vessels.Keys), "vessels");
            foreach (var key in legacy.vessels.Keys)
            {
                Assert.That(back.vessels[key].cargoArea, Is.EqualTo(legacy.vessels[key].cargoArea), key + " cargo area");
                Assert.That(back.vessels[key].sailGroups?.Count, Is.EqualTo(legacy.vessels[key].sailGroups?.Count), key + " sail groups");
                Assert.That(back.vessels[key].favoriteActions?.Count, Is.EqualTo(legacy.vessels[key].favoriteActions?.Count), key + " favorites");
            }
            Assert.That(back.portCrewPools?.Count, Is.EqualTo(legacy.portCrewPools?.Count), "port pools");
            Assert.That(back.piloting == null, Is.EqualTo(legacy.piloting == null), "piloting");
            Assert.That(back.panicRemainingSeconds, Is.EqualTo(legacy.panicRemainingSeconds));
            TestContext.WriteLine(fixture + ": " + json.Length + " characters of JSON");
        }

        /// <summary>Standing orders saved by sail (up to 0.4.8) become the sail groups', every sail keeping what it had.</summary>
        [TestCaseSource(typeof(ModSaveTests), nameof(ModSaveTests.FixtureModSaves))]
        public void StandingOrdersBySailMoveToTheGroups(string fixture)
        {
            int checkedOrders = 0;
            foreach (var vessel in LoadLegacy(fixture).vessels)
            {
                var record = vessel.Value;
                if (record.standingOrders == null)
                    continue;
                var groups = VesselRecords.GroupsOf(record.sailGroups);
                var old = record.standingOrders.Where(c => c.trigger == null)
                    .SelectMany(c => c.sails.Select(o => new { c.windState, o.sailIdentifier, Targets = StandingOrderTargets.FromSaveData(o) })).ToList();
                string KindOf(string id)
                {
                    var all = old.Where(o => o.sailIdentifier == id).Select(o => o.Targets).ToList();
                    return all.Any(t => t.HasSimpleSheet) ? Core.StandingOrderSail.OneSheet : all.Any(t => t.HasPortSheet) ? "dual:Jib" : null;
                }
                var sails = old.Select(o => o.sailIdentifier).Distinct().ToDictionary(id => id, id => new Core.StandingOrderSail(id, KindOf(id)));
                var book = new Core.StandingOrderBook(() => record.standingOrders, () => groups, () => sails.Values);
                foreach (var order in old)
                {
                    string where = vessel.Key + " " + order.windState + " " + order.sailIdentifier;
                    bool any = book.TryGet(order.windState, sails[order.sailIdentifier], out var now);
                    Assert.That(any, Is.EqualTo(order.Targets.HasAny), where);
                    if (!any)
                        continue;
                    Assert.That(now.Except(order.Targets).HasAny || order.Targets.Except(now).HasAny, Is.False, where + ": other settings");
                    Assert.That(now.SharedWith(order.Targets).Except(order.Targets).HasAny, Is.False, where);
                    Assert.That(order.Targets.Except(now.SharedWith(order.Targets)).HasAny, Is.False, where + ": other values");
                    checkedOrders++;
                }
                Assert.That(record.standingOrders.All(c => c.sails.Count == 0), Is.True, vessel.Key + ": nothing left by sail");
            }
            TestContext.WriteLine(fixture + ": " + checkedOrders + " orders");
        }

        [Test]
        public void LookoutsMarkRoundTripsAndOlderSavesHaveNone()
        {
            var data = new VirtualCrewSaveData { piloting = new PilotingSaveData { holdDestination = true, destinationKey = "scene:1", destinationIsMark = true } };
            string json = ModSaveIO.ToJson(data);
            Assert.That(ModSaveIO.FromJson(json).piloting.destinationIsMark, Is.True);

            Assert.That(json, Does.Contain("destinationIsMark"));
            string older = System.Text.RegularExpressions.Regex.Replace(json, "\"destinationIsMark\"\\s*:\\s*true\\s*,?", "");
            older = System.Text.RegularExpressions.Regex.Replace(older, ",(\\s*})", "$1");
            Assert.That(older, Does.Not.Contain("destinationIsMark"));
            var back = ModSaveIO.FromJson(older);
            Assert.That(back.piloting.holdDestination, Is.True);
            Assert.That(back.piloting.destinationIsMark, Is.False);
        }

        [Test]
        public void NavigatorMapsRoundTripInTheirSections()
        {
            var data = new VirtualCrewSaveData
            {
                navigatorVoyageTrack = new List<NavigatorShipLogEntrySaveData>
                {
                    new NavigatorShipLogEntrySaveData { localDay = 3, latitudeSum = 20f, latitudeCount = 1, longitudeSum = -4f, longitudeCount = 1, lastReadingHours = 84.5 },
                    new NavigatorShipLogEntrySaveData { name = "D3-Night-1", localDay = 3, night = true, number = 1, latitudeSum = 20.5f, latitudeCount = 1, lastReadingHours = 95, hasReckoned = true, reckoned = -4.5f },
                },
                navigatorLastPort = new NavigatorLastPortSaveData { portName = "Gold Rock City", gameHours = 80.25 },
                navigatorSessions = new SightSessionsSaveData
                {
                    lastDay = 3, lastNight = true, lastNumber = 1,
                    open = new SightSessionSaveData
                    {
                        name = "D3-Night-1", day = 3, night = true, number = 1, startHours = 95, vessel = "vessel#80", navigator = "Pytheas",
                        readings = { new SightReadingSaveData { hours = 95, method = "Quadrant", hasLatitude = true, latitude = 20.5f, claimedIntelligence = 5 } },
                    },
                },
                navigatorMaps = new List<NavigatorMapSaveData>
                {
                    new NavigatorMapSaveData
                    {
                        instanceId = 123456,
                        name = "Home waters",
                        settings = new NavigatorMapSettings { names = NavigatorMapNames.AllLand, history = NavigatorMapHistory.SinceLastPort, grid = NavigatorMapGrid.QuarterDegree, coastlines = false },
                        centerLatitude = 31.1f, centerLongitude = -4.8f, spanDegrees = 1.5f,
                        islands = new List<NavigatorMapDrawnIsland> { new NavigatorMapDrawnIsland { key = "scene:1", label = "Gold Rock City", latitude = 31.1f, longitude = -4.85f, islandIndex = 1, outline = true } },
                        fixes = new List<NavigatorMapDrawnFix> { new NavigatorMapDrawnFix { localDay = 3, latitude = 20f, longitude = -4f } },
                        trackHandledThroughDay = 3,
                        drawnBy = "Pytheas",
                        sketchReference = "scene:1",
                    },
                },
                scrollCases = new List<ScrollCaseSaveData> { new ScrollCaseSaveData { instanceId = 7, charts = { 123456, 8 }, name = "Al'Ankh Charts" } },
            };
            string json = ModSaveIO.ToJson(data);
            Assert.That(json, Does.Contain("\"navigatorMaps\":{"), "maps have a section of their own");
            var back = ModSaveIO.FromJson(json);
            Assert.That(ModSaveIO.ToJson(back), Is.EqualTo(json), "lossless");
            Assert.That(back.navigatorVoyageTrack[0].lastReadingHours, Is.EqualTo(84.5));
            Assert.That((back.navigatorVoyageTrack[1].name, back.navigatorVoyageTrack[1].reckoned), Is.EqualTo(("D3-Night-1", -4.5f)));
            Assert.That(back.navigatorSessions.open.readings.Single().latitude, Is.EqualTo(20.5f));
            Assert.That(back.navigatorLastPort.portName, Is.EqualTo("Gold Rock City"));
            var map = back.navigatorMaps.Single();
            Assert.That((map.instanceId, map.settings.names, map.settings.history, map.settings.grid, map.settings.coastlines),
                Is.EqualTo((123456, NavigatorMapNames.AllLand, NavigatorMapHistory.SinceLastPort, NavigatorMapGrid.QuarterDegree, false)));
            Assert.That(map.islands.Single().label, Is.EqualTo("Gold Rock City"));
            Assert.That(map.trackHandledThroughDay, Is.EqualTo(3));
            Assert.That(map.sketchReference, Is.EqualTo("scene:1"));
            Assert.That(map.name, Is.EqualTo("Home waters"));
            Assert.That(back.scrollCases.Single().charts, Is.EqualTo(new[] { 123456, 8 }));
            Assert.That(back.scrollCases.Single().name, Is.EqualTo("Al'Ankh Charts"));

            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { stewardColdPillowEnabled = true })).stewardColdPillowEnabled, Is.True);
            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { stewardWakeUpCallEnabled = true })).stewardWakeUpCallEnabled, Is.True);
            Assert.That(ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { stewardThrowOutRotten = false })).stewardThrowOutRotten, Is.False);

            // A save from before navigator maps has none of them: the track is built from the vessel logs on load.
            var old = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData()));
            Assert.That(old.navigatorVoyageTrack, Is.Null);
            Assert.That(old.navigatorMaps, Is.Null);
        }

        [Test]
        public void StoredValueIsJsonOrLegacy()
        {
            string fixture = ModSaveTests.FixtureModSaves().First(f => f != "goldrock_dhow_json");
            VirtualCrewSaveData legacy = LoadLegacy(fixture);
            Assert.That(ModSaveIO.FromStored(legacy, out string kind), Is.SameAs(legacy), fixture);
            Assert.That(kind, Is.EqualTo("legacy binary"));
            Assert.That(ModSaveIO.FromStored(ModSaveIO.ToJson(legacy), out kind).shipCrew.Count, Is.EqualTo(legacy.shipCrew.Count));
            Assert.That(kind, Is.EqualTo("json"));
            Assert.That(ModSaveIO.FromStored(42, out kind), Is.Null);
            var json = MonoSaveReader.Read<object>(Path.Combine(ModSaveTests.RepoRoot(), "Harness", "Fixtures", "goldrock_dhow_json", "save", "mod", "com.zorkinian.virtualcrew.save"));
            Assert.That(json, Is.InstanceOf<string>(), "a save written since step 8 is stored as JSON text");
            Assert.That(ModSaveIO.FromStored(json, out kind).shipCrew, Is.Not.Empty);
            Assert.That(kind, Is.EqualTo("json"));
            Assert.Throws<FormatException>(() => ModSaveIO.FromJson("{\"format\":\"SomethingElse\",\"version\":1}"));
        }
        [Test]
        public void VersionTwoKeepsEachServiceInItsSection()
        {
            var fields = typeof(VirtualCrewSaveData).GetFields().Select(f => f.Name).ToList();
            var laidOut = ModSaveIO.SectionLayout.Values.SelectMany(m => m).ToList();
            Assert.That(laidOut, Is.EquivalentTo(fields), "every member of the save is in exactly one section");

            string fixture = ModSaveTests.FixtureModSaves().First(f => f != "goldrock_dhow_json");
            VirtualCrewSaveData data = LoadLegacy(fixture);
            string v2 = ModSaveIO.ToJson(data);
            var tree = (Dictionary<string, object>)JsonData.Parse(v2);
            Assert.That(tree["version"], Is.EqualTo(2L));
            var sections = (Dictionary<string, object>)tree["data"];
            Assert.That(sections.Keys, Is.EquivalentTo(ModSaveIO.SectionLayout.Keys));
            Assert.That(((Dictionary<string, object>)sections["roster"]).ContainsKey("shipCrew"), Is.True);

            // The same data written flat as version 1 reads back the same.
            var flat = new Dictionary<string, object> { { "format", "SailwindVirtualCrew" }, { "version", 1 }, { "data", SaveSections.ToTree(data) } };
            Assert.That(ModSaveIO.ToJson(ModSaveIO.FromJson(JsonData.Serialize(flat))), Is.EqualTo(v2));
        }

        [Test]
        public void SectionsThisBuildDoesNotKnowAreWrittenBack()
        {
            string fixture = ModSaveTests.FixtureModSaves().First(f => f != "goldrock_dhow_json");
            var tree = (Dictionary<string, object>)JsonData.Parse(ModSaveIO.ToJson(LoadLegacy(fixture)));
            ((Dictionary<string, object>)tree["data"])["someOtherMod"] = new Dictionary<string, object> { { "cannons", 4L } };
            var loaded = ModSaveIO.FromJson(JsonData.Serialize(tree));
            var again = (Dictionary<string, object>)JsonData.Parse(ModSaveIO.ToJson(loaded));
            var kept = (Dictionary<string, object>)((Dictionary<string, object>)again["data"])["someOtherMod"];
            Assert.That(kept["cannons"], Is.EqualTo(4L));
            ModSaveIO.FromJson(ModSaveIO.ToJson(LoadLegacy(fixture))); // forget it again for other tests
        }
    }
    [TestFixture]
    public class SaveSectionsTests
    {
        private static readonly Dictionary<string, string[]> Layout = new Dictionary<string, string[]>
        {
            { "a", new[] { "x", "y" } },
            { "b", new[] { "z" } },
        };

        [Test]
        public void MembersNoSectionNamesGoInOtherAndComeBack()
        {
            var flat = new Dictionary<string, object> { { "x", 1L }, { "z", "q" }, { "stray", true } };
            var sections = SaveSections.Split(flat, Layout);
            Assert.That(sections.Keys, Is.EquivalentTo(new[] { "a", "b", SaveSections.OtherSection }));
            var back = SaveSections.Merge(sections, Layout, out var unknown);
            Assert.That(back, Is.EquivalentTo(flat));
            Assert.That(unknown, Is.Empty);
        }

        [Test]
        public void UnknownSectionsAreHandedBackAndKeptOnTheNextSplit()
        {
            var sections = new Dictionary<string, object>
            {
                { "a", new Dictionary<string, object> { { "x", 1L } } },
                { "mod", new Dictionary<string, object> { { "k", 2L } } },
            };
            var flat = SaveSections.Merge(sections, Layout, out var unknown);
            Assert.That(flat.Keys, Is.EquivalentTo(new[] { "x" }));
            Assert.That(unknown.Keys, Is.EquivalentTo(new[] { "mod" }));
            var again = SaveSections.Split(flat, Layout, unknown);
            Assert.That(again.Keys, Is.EquivalentTo(new[] { "a", "mod" }));
        }
    }
}
