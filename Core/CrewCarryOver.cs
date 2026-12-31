using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core.Json;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Carries the crew into a brand new game, for the New Game Plus mod (its docs/Design.md). That mod finds this class
    /// by name and passes only strings and what ModSaveBackups stored, so neither mod needs the other to build and only
    /// this one knows the save format. Do not change a signature without raising <see cref="ApiVersion"/>.
    ///
    /// A new game has a new calendar, so anything dated is cleared or moved to day 0.
    /// </summary>
    public static class CrewCarryOver
    {
        public const int ApiVersion = 1;

        private const string VesselKeyPrefix = "vessel#";
        /// <summary>Islands added by mods are keyed by name (LookoutVisibility.GetIslandKey).</summary>
        private const string ModIslandPrefix = "name:";

        /// <summary>What to carry. Read from JSON; a missing member keeps its default.</summary>
        public sealed class Request
        {
            /// <summary>The carried ship's SaveableObject.sceneIndex; 0 for none.</summary>
            public int shipIndex;
            /// <summary>The carried ship's model name, which keyed its record before save indexes.</summary>
            public string shipModel;
            /// <summary>SaveablePrefab.instanceId of every item that comes along.</summary>
            public List<int> itemIds = new List<int>();
            public bool crew;
            /// <summary>The islands are where they were, so what is known of them still holds.</summary>
            public bool navigatorData;
            /// <summary>The islands mods add (Terra Incognita) are where they were too.</summary>
            public bool modIslands;
        }

        /// <summary>What a save holds, for New Game Plus to offer.</summary>
        public sealed class Summary
        {
            public int crew;
            public List<string> crewNames = new List<string>();
            /// <summary>Only ships the player named.</summary>
            public List<NamedShip> ships = new List<NamedShip>();
            public bool navigatorData;
        }

        public sealed class NamedShip
        {
            public int sceneIndex;
            public string name;
        }

        /// <summary>A <see cref="Summary"/> as JSON; null when the stored object is not a crew save.</summary>
        public static string Describe(object storedModSave)
        {
            var data = Read(storedModSave);
            if (data == null) return null;
            var summary = new Summary
            {
                navigatorData = Any(data.navigatorIslandMap) || Any(data.landedIslands) || Any(data.visitedPorts)
                                || Any(data.navigatorMaps) || Any(data.navigatorBoardLedger) || Any(data.islandSurveys),
            };
            if (data.shipCrew != null)
            {
                summary.crew = data.shipCrew.Count;
                summary.crewNames = data.shipCrew.Select(c => c.name).ToList();
            }
            if (data.vessels != null)
                foreach (var v in data.vessels)
                    if (v.Value != null && !string.IsNullOrEmpty(v.Value.friendlyName) && v.Key.StartsWith(VesselKeyPrefix, StringComparison.Ordinal)
                        && int.TryParse(v.Key.Substring(VesselKeyPrefix.Length), out int index))
                        summary.ships.Add(new NamedShip { sceneIndex = index, name = v.Value.friendlyName });
            return JsonData.Serialize(summary);
        }

        /// <summary>
        /// The new game's crew save, as text for ModSaveBackups to hold: only what the <see cref="Request"/> asks for.
        /// Reads and writes no live state. Null when the stored object is not a crew save.
        /// </summary>
        public static string Prepare(object storedModSave, string requestJson)
        {
            var request = JsonData.Deserialize<Request>(requestJson) ?? throw new ArgumentException("empty request", nameof(requestJson));
            var data = Read(storedModSave);
            if (data == null) return null;
            var items = new HashSet<int>(request.itemIds ?? new List<int>());

            CarryCrew(data, request);
            CarryShip(data, request, items);
            CarryNavigator(data, request, items);

            data.crateOwners = data.crateOwners?.Where(o => items.Contains(o.Key)).ToDictionary(o => o.Key, o => o.Value);
            data.cargoPayRecords = data.cargoPayRecords?.Where(r => r.Value != null && !r.Value.sold && items.Contains(r.Key)).ToDictionary(r => r.Key, r => r.Value);
            if (data.cargoPayRecords != null)
                foreach (var record in data.cargoPayRecords.Values)
                    record.purchaseDay = 0;

            // The old world's, or under way when it was saved.
            data.portCrewPools = null;
            data.lastPortCrewRefreshDay = -1;
            data.quartermasterResupplyNextAllowedMinute = null;
            data.quartermasterWaterRefillNextAllowedDay = null;
            data.piloting = null;
            data.panicRemainingSeconds = 0f;
            data.shoreLeave = null;
            data.dispatches = null;
            data.activeVessel = null;
            data.tendedMooringLines = null;
            data.firstOfficerStandingOrdersEnabled |= data.firstOfficerStandingOrdersStoodDown; // the old berth's
            data.firstOfficerStandingOrdersStoodDown = false;
            data.lookoutCertainties = null;
            data.lookoutIgnoredUntil = null;
            data.navigatorToolScan = null; // the navigator looks again
            return Write(data);
        }

        /// <summary>
        /// Adds prepared data to the running game: the crew replace the roster, and settings and navigator data replace
        /// the new game's. False when no game is being played or the text is not a crew save.
        /// </summary>
        public static bool ImportLive(string preparedJson)
        {
            if (!GameState.playing || CrewRuntime.Current == null) return false;
            var carried = Read(preparedJson);
            if (carried == null) return false;
            ModSaveIO.Restore(MergeInto(ModSaveIO.Capture(), carried));
            CrewRuntime.Current.RequestEmbarkedVesselScan();
            return true;
        }

        /// <summary>The running game's data with the carried data in place of its own, and the rest as it was.</summary>
        internal static VirtualCrewSaveData MergeInto(VirtualCrewSaveData live, VirtualCrewSaveData carried)
        {
            carried.vessels = live.vessels;
            carried.activeVessel = live.activeVessel;
            carried.portCrewPools = live.portCrewPools;
            carried.lastPortCrewRefreshDay = live.lastPortCrewRefreshDay;
            carried.quartermasterResupplyNextAllowedMinute = live.quartermasterResupplyNextAllowedMinute;
            carried.quartermasterWaterRefillNextAllowedDay = live.quartermasterWaterRefillNextAllowedDay;
            carried.piloting = live.piloting;
            carried.panicRemainingSeconds = live.panicRemainingSeconds;
            carried.shoreLeave = live.shoreLeave;
            carried.dispatches = live.dispatches;
            carried.tendedMooringLines = live.tendedMooringLines;
            carried.lookoutCertainties = live.lookoutCertainties;
            carried.lookoutIgnoredUntil = live.lookoutIgnoredUntil;
            carried.navigatorToolScan = live.navigatorToolScan;
            carried.crateOwners = live.crateOwners;
            carried.cargoPayRecords = live.cargoPayRecords;
            carried.navigatorVoyageTrack = live.navigatorVoyageTrack;
            carried.navigatorLastPort = live.navigatorLastPort;
            carried.navigatorReckoning = live.navigatorReckoning;
            carried.navigatorSessions = live.navigatorSessions;
            carried.navigatorWorldMapSeen |= live.navigatorWorldMapSeen;
            carried.navigatorMaps = live.navigatorMaps;
            carried.scrollCases = live.scrollCases;
            carried.coastlines = live.coastlines;
            if (carried.shipCrew == null) carried.shipCrew = live.shipCrew;
            if (carried.visitedPorts == null)
            {
                // No navigator data came: the new game's stays.
                carried.visitedPorts = live.visitedPorts;
                carried.landedIslands = live.landedIslands;
                carried.givenIslandNames = live.givenIslandNames;
                carried.lookoutIdentifiedNames = live.lookoutIdentifiedNames;
                carried.navigatorIslandMap = live.navigatorIslandMap;
                carried.islandSurveys = live.islandSurveys;
                carried.navigatorBoardLedger = live.navigatorBoardLedger;
            }
            else if (live.visitedPorts != null)
                // The port the new game began at.
                foreach (var port in live.visitedPorts)
                    if (port.Value) carried.visitedPorts[port.Key] = true;
            return carried;
        }

        // ------------------------------------------------------------------ parts

        private static void CarryCrew(VirtualCrewSaveData data, Request request)
        {
            if (!request.crew || data.shipCrew == null)
            {
                data.shipCrew = null;
                data.totalSalaryPay = 0;
                data.totalSalaryPayByCurrency = null;
                data.totalSharePayByCurrency = null;
                return;
            }
            foreach (var c in data.shipCrew)
            {
                // Both are kept against the old game's days.
                c.refreshBonus = 0;
                c.refreshUntilDay = 0;
                c.watchDayShift = -1;
                c.watchDaySpoiled = false;
                c.watchDayOfficers = null;
            }
        }

        private static void CarryShip(VirtualCrewSaveData data, Request request, HashSet<int> items)
        {
            string key = VesselKeyPrefix + request.shipIndex;
            VesselSaveData ship = null;
            if (request.shipIndex > 0 && data.vessels != null
                && !data.vessels.TryGetValue(key, out ship) && !string.IsNullOrEmpty(request.shipModel))
                data.vessels.TryGetValue(request.shipModel, out ship);
            data.vessels = new Dictionary<string, VesselSaveData>();
            if (ship == null) return;

            data.vessels[key] = ship;
            ship.navigatorShipLog = new List<NavigatorShipLogEntrySaveData>();
            ship.lastNavigatorFix = null;
            ship.chipLogKnots = 0f;
            ship.chipLogHours = 0;
            ship.heelReefedSails = null;
            ship.flotillaOrder = null;
            ship.flotillaState = null;
            ship.keptCargoInstanceIds = (ship.keptCargoInstanceIds ?? new List<int>()).Where(items.Contains).ToList();
            if (!request.crew)
            {
                ship.crewRestLocations = new Dictionary<string, CrewRestLocationSaveData>();
                ship.inactiveCrewIds = null;
                ship.postedCrewIds = null;
            }
        }

        private static void CarryNavigator(VirtualCrewSaveData data, Request request, HashSet<int> items)
        {
            // A case is an item like any other: it and the charts in it come if their items do.
            data.scrollCases = data.scrollCases?.Where(c => c != null && items.Contains(c.instanceId)).ToList();
            if (data.scrollCases != null)
                foreach (var scrollCase in data.scrollCases)
                    scrollCase.charts?.RemoveAll(id => !items.Contains(id));

            // Tied to the old calendar. An empty track, not a missing one: that would be rebuilt from the ship's log.
            data.navigatorVoyageTrack = new List<NavigatorShipLogEntrySaveData>();
            data.navigatorLastPort = null;
            data.navigatorReckoning = null;
            data.navigatorSessions = null;
            // The new game may place, turn or scale its islands differently: it bakes its own.
            data.coastlines = null;

            if (!request.navigatorData)
            {
                data.visitedPorts = null;
                data.landedIslands = null;
                data.givenIslandNames = null;
                data.lookoutIdentifiedNames = null;
                data.navigatorIslandMap = null;
                data.navigatorWorldMapSeen = false;
                data.islandSurveys = null;
                data.navigatorBoardLedger = null;
                data.navigatorMaps = null;
                return;
            }

            bool Known(string island) => request.modIslands || island == null || !island.StartsWith(ModIslandPrefix, StringComparison.Ordinal);
            Dictionary<string, T> OfKnown<T>(Dictionary<string, T> byIsland) => byIsland?.Where(e => Known(e.Key)).ToDictionary(e => e.Key, e => e.Value);

            // Never null when navigator data is carried: MergeInto tells by it.
            data.visitedPorts = data.visitedPorts ?? new Dictionary<string, bool>();
            data.landedIslands = OfKnown(data.landedIslands);
            data.givenIslandNames = OfKnown(data.givenIslandNames);
            data.lookoutIdentifiedNames = OfKnown(data.lookoutIdentifiedNames);
            data.islandSurveys = OfKnown(data.islandSurveys);
            data.navigatorIslandMap = OfKnown(data.navigatorIslandMap);
            if (data.navigatorIslandMap != null)
                foreach (var sight in data.navigatorIslandMap.Values.Where(i => i?.sights != null).SelectMany(i => i.sights).Where(s => s != null))
                {
                    sight.day = 0;
                    sight.hours = 0;
                    sight.session = null;
                }
            data.navigatorBoardLedger = data.navigatorBoardLedger?.Where(b => b != null && Known(b.originIsland) && Known(b.destinationIsland)).ToList();
            if (data.navigatorBoardLedger != null)
                foreach (var entry in data.navigatorBoardLedger)
                    entry.day = 0;

            data.navigatorMaps = data.navigatorMaps?.Where(m => m != null && items.Contains(m.instanceId) && Known(m.depth?.islandKey)).ToList();
            if (data.navigatorMaps != null)
                foreach (var map in data.navigatorMaps)
                {
                    map.trackHandledThroughDay = int.MinValue;
                    map.trackHandledThroughHours = 0;
                    if (!request.modIslands)
                        map.islands?.RemoveAll(i => i != null && !Known(i.key));
                    // Its days are the old game's, and would be taken for this one's as the new voyage is added: it
                    // stays as drawn until it is redrawn.
                    if (map.settings != null && (Any(map.fixes) || Any(map.reckoning)))
                        map.settings.keepCurrent = false;
                }
        }

        // ------------------------------------------------------------------ format

        /// <summary>As ModSaveIO.FromStored, but without remembering the sections it does not know for the next save.</summary>
        private static VirtualCrewSaveData Read(object stored)
        {
            // A legacy object is copied through the save format, so the caller's is not changed.
            if (stored is VirtualCrewSaveData legacy)
                return (VirtualCrewSaveData)JsonData.FromTree(SaveSections.ToTree(legacy), typeof(VirtualCrewSaveData));
            if (!(stored is string json)) return null;
            var envelope = JsonData.Deserialize<ModSaveIO.SaveEnvelope>(json);
            if (envelope == null || envelope.format != ModSaveIO.SaveFormat || !(envelope.data is Dictionary<string, object> tree))
                return null;
            if (envelope.version >= 2)
                tree = SaveSections.Merge(tree, ModSaveIO.SectionLayout, out _);
            return (VirtualCrewSaveData)JsonData.FromTree(tree, typeof(VirtualCrewSaveData));
        }

        private static string Write(VirtualCrewSaveData data) => JsonData.Serialize(new ModSaveIO.SaveEnvelope
        {
            format = ModSaveIO.SaveFormat,
            version = ModSaveIO.SaveVersion,
            data = SaveSections.Split(SaveSections.ToTree(data), ModSaveIO.SectionLayout),
        });

        private static bool Any<T>(ICollection<T> items) => items != null && items.Count > 0;
    }
}
