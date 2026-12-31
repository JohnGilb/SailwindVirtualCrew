using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Navigator maps (docs/NavigatorMaps.md): the voyage track and last port the navigators keep as one team, the
    /// records of the map items they drew, and the work that keeps those maps current.
    ///
    /// A navigator map is an ordinary game map item (the ocean map, prefab 115) that the game saves as such; its
    /// record here is keyed by the item's <c>SaveablePrefab.instanceId</c> and a <see cref="NavigatorMapItem"/> on
    /// the item draws its face. Without the mod the save simply holds a blank ocean map.
    ///
    /// When a sight session has a fix and no reading is waiting (or an island is charted and its instrument's window
    /// closes) every map on display aboard with something new in its frame gets an update task; a redraw is asked for from the map's look text.
    /// </summary>
    internal sealed class NavigatorMapService
    {
        internal static NavigatorMapService Instance => CrewRuntime.Current?.NavigatorMaps;

        internal const int MapPrefabIndex = 115;
        internal const string ChartingKitItemName = "charting kit";
        internal const string MapItemName = "navigator's chart";
        /// <summary>The "chart's getting crowded" remark after an update. Off until it's clear which charts are really too busy.</summary>
        internal const bool CrowdedBarkEnabled = false;
        private const string Phase = "NavigatorMaps";
        private const float TickInterval = 1f;
        private const float SweepInterval = 5f;
        private const float PortCheckInterval = 10f;

        private readonly List<NavigatorShipLogEntrySaveData> _track = new List<NavigatorShipLogEntrySaveData>();
        private NavigatorLastPortSaveData _lastPort;
        private readonly Dictionary<int, NavigatorMapSaveData> _maps = new Dictionary<int, NavigatorMapSaveData>();
        private readonly Dictionary<int, NavigatorMapItem> _items = new Dictionary<int, NavigatorMapItem>();
        // Maps whose update was interrupted (preempted) and should be offered again; redraws interrupted, with the
        // seconds of drawing already done.
        private readonly HashSet<int> _updateRetry = new HashSet<int>();
        private readonly Dictionary<int, float> _redrawDone = new Dictionary<int, float>();
        // Maps seen on display at the last tick (a map newly set out gets an update if it needs one).
        private readonly HashSet<int> _displayed = new HashSet<int>();
        // When the records were restored (real time), for pruning records whose map no longer exists.
        private float _restoredAt = -1f;
        private bool _pruned;
        private float _nextSlowScan;
        private const float PruneAfterSeconds = 60f;

        private float _tickTimer, _sweepTimer, _portTimer;
        /// <summary>The track gained or reworked a fix: offered to the maps once no reading is waiting.</summary>
        private bool _trackChanged;
        private Instrument _pendingIslandInstrument;
        /// <summary>
        /// A new leg or fix waits for maps that were busy when it came (their update had already listed what to ink): offered
        /// again every <see cref="UpdateRetrySeconds"/> until no map on display is at work.
        /// </summary>
        private bool _updateWaiting;
        private float _updateRetryTimer;
        private const float UpdateRetrySeconds = 10f;

        /// <summary>The navigators' dead reckoning (docs/DeadReckoning.md), which follows the Captain like the track.</summary>
        internal readonly DeadReckoningService Reckoning = new DeadReckoningService();

        /// <summary>The scroll cases the navigators gave out, and the charts in them.</summary>
        internal readonly ScrollCaseService Cases;

        internal NavigatorMapService() { Cases = new ScrollCaseService(this); }

        internal IReadOnlyList<NavigatorShipLogEntrySaveData> Track => _track;
        internal double LastPortHours => _lastPort?.gameHours ?? 0;
        internal string LastPortName => _lastPort?.portName;
        internal IReadOnlyDictionary<int, NavigatorMapSaveData> Maps => _maps;
        internal IEnumerable<NavigatorMapItem> Items => _items.Values.Where(i => i);
        internal NavigatorMapItem ItemFor(int instanceId) => _items.TryGetValue(instanceId, out var item) && item ? item : null;

        // ------------------------------------------------------------------ save

        internal void Capture(VirtualCrewSaveData data)
        {
            data.navigatorVoyageTrack = _track.Select(t => t.Clone()).ToList();
            data.navigatorLastPort = _lastPort == null ? null : new NavigatorLastPortSaveData { portName = _lastPort.portName, gameHours = _lastPort.gameHours };
            data.navigatorMaps = _maps.Values.ToList();
            data.islandSurveys = _surveys.Count > 0 ? new Dictionary<string, string>(_surveys) : null;
            data.coastlines = Coastlines.Capture();
            data.navigatorSessions = VirtualCrewManager.Instance?.NavigatorLog.Sessions.Snapshot();
            Reckoning.Capture(data);
            Cases.Capture(data);
        }

        internal void Restore(VirtualCrewSaveData data)
        {
            _track.Clear();
            if (data.navigatorVoyageTrack != null)
                _track.AddRange(data.navigatorVoyageTrack.Where(e => e != null).OrderBy(e => e.localDay));
            else if (data.vessels != null)
            {
                // A save from before the voyage track: build it from every vessel's ship log.
                _track.AddRange(NavigationRules.MergeShipLogs(data.vessels.Values.Where(v => v != null).Select(v => (IEnumerable<NavigatorShipLogEntrySaveData>)v.navigatorShipLog)));
                if (_track.Count > 0)
                    CrewDebugLog.Debug(Phase, "Built the voyage track from " + data.vessels.Count + " vessel log(s): " + _track.Count + " day(s).");
            }
            _lastPort = data.navigatorLastPort;
            _surveys.Clear();
            _decodedSurveys.Clear();
            if (data.islandSurveys != null)
                foreach (var kv in data.islandSurveys)
                    if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                        _surveys[kv.Key] = kv.Value;
            Coastlines.Restore(data.coastlines);
            Reckoning.Restore(data);
            VirtualCrewManager.Instance?.NavigatorLog.Sessions.Restore(data.navigatorSessions);
            _updateWaiting = false;
            _trackChanged = false;
            _maps.Clear();
            if (data.navigatorMaps != null)
                foreach (var m in data.navigatorMaps)
                    if (m != null && m.instanceId != 0)
                    {
                        m.settings = m.settings ?? new NavigatorMapSettings();
                        m.islands = m.islands ?? new List<NavigatorMapDrawnIsland>();
                        m.fixes = m.fixes ?? new List<NavigatorMapDrawnFix>();
                        m.reckoning = m.reckoning ?? new List<NavigatorMapDrawnReckoning>();
                        _maps[m.instanceId] = m;
                    }
            // Items already in the scene (hot reload) pick up their records.
            foreach (var item in _items.Values.ToList())
                if (item && _maps.TryGetValue(item.InstanceId, out var record))
                    item.Bind(record);
            Cases.Restore(data);
            _sweepTimer = SweepInterval;
            _displayed.Clear();
            _restoredAt = Time.realtimeSinceStartup;
            _pruned = false;
            // For the Crew API's CrewNavigatorRecordsChanged: the island log and reckoning are restored by now.
            CrewRuntime.Publish(new NavigatorRecordsChanged { What = "loaded" });
        }

        /// <summary>A game loading: forget the previous game's track, port and maps (its save restores its own).</summary>
        internal void Clear()
        {
            if (IslandSurveyCapture.Busy)
                IslandSurveyCapture.Cancel("a game is loading", notify: false);
            Restore(new VirtualCrewSaveData());
            _updateRetry.Clear();
            _redrawDone.Clear();
            _pendingIslandInstrument = null;
        }

        // ------------------------------------------------------------------ island surveys (depth charts)

        // Island surveys by island key (docs/NavigatorMaps.md 12.3): kept encoded as saved, decoded once when drawn.
        private readonly Dictionary<string, string> _surveys = new Dictionary<string, string>();
        private readonly Dictionary<string, IslandSurvey> _decodedSurveys = new Dictionary<string, IslandSurvey>();

        internal bool HasSurvey(string islandKey) => !string.IsNullOrEmpty(islandKey) && _surveys.ContainsKey(islandKey);

        internal IEnumerable<string> SurveyedIslands => _surveys.Keys;

        /// <summary>The stored survey's size in bytes as saved (base64 characters), or 0.</summary>
        internal int SurveySize(string islandKey) => !string.IsNullOrEmpty(islandKey) && _surveys.TryGetValue(islandKey, out var s) ? s.Length : 0;

        /// <summary>The island's survey, decoded (and kept); null when none is stored or it won't decode.</summary>
        internal IslandSurvey Survey(string islandKey)
        {
            if (string.IsNullOrEmpty(islandKey))
                return null;
            if (_decodedSurveys.TryGetValue(islandKey, out var survey))
                return survey;
            if (!_surveys.TryGetValue(islandKey, out var text))
                return null;
            try
            {
                survey = IslandSurveyCodec.FromBase64(text);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Survey of " + islandKey + " won't decode: " + e.Message);
                survey = null;
            }
            _decodedSurveys[islandKey] = survey;
            return survey;
        }

        /// <summary>Keeps a survey just taken; later depth charts of the island are drawn from it.</summary>
        internal void StoreSurvey(string islandKey, IslandSurvey survey)
        {
            if (string.IsNullOrEmpty(islandKey) || survey == null)
                return;
            string text = IslandSurveyCodec.ToBase64(survey);
            _surveys[islandKey] = text;
            _decodedSurveys[islandKey] = survey;
            CrewDebugLog.Debug(Phase, "Stored the survey of " + islandKey + ": " + survey.Nx + "x" + survey.Nz + " cells, town "
                + survey.TownW + "x" + survey.TownH + " px, " + text.Length + " characters.");
        }

        // ------------------------------------------------------------------ knowledge

        internal void RecordOnTrack(NavigatorShipLogEntrySaveData entry)
        {
            NavigationRules.RecordInShipLog(_track, entry);
            _trackChanged = true;
        }

        private static bool ReadingWaiting() =>
            VirtualCrewManager.Instance?.NavigateTasks.Any(t => !t.Instrument.MeasuresSpeed) ?? false;

        /// <summary>The open session's name while another reading is waiting or being taken: its fix isn't drawn half-taken.</summary>
        private static string SessionUnderWay() =>
            ReadingWaiting() ? VirtualCrewManager.Instance.NavigatorLog.Sessions.Open?.name : null;

        internal void OnIslandCharted(IslandHorizon island, Instrument instrument)
        {
            _pendingIslandInstrument = instrument;
            if (island != null && IslandNaming.TryGetPort(island, out var port))
                MarkInPort(port.GetPortName());
            Coastlines.RequestBake(island);
        }

        internal void MarkInPort(string portName)
        {
            if (string.IsNullOrEmpty(portName))
                return;
            _lastPort = new NavigatorLastPortSaveData { portName = portName, gameHours = CrewReactions.GameHoursNow };
        }

        /// <summary>The latest fix on the voyage track (<see cref="NavigationRules.CountsAsFix"/>), or null.</summary>
        internal NavigatorShipLogEntrySaveData LatestFix(bool needPosition = false)
        {
            for (int i = _track.Count - 1; i >= 0; i--)
            {
                var e = _track[i];
                if (needPosition ? e != null && e.HasPosition : NavigationRules.CountsAsFix(e))
                    return e;
            }
            return null;
        }

        /// <summary>The charted islands as a map with these settings would draw them.</summary>
        internal List<KnownIsland> KnownIslands(NavigatorMapSettings settings)
        {
            var result = new List<KnownIsland>();
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return result;
            foreach (var chart in mgr.NavigatorLog.PlottedIslands())
            {
                var island = IslandNaming.FindByKey(chart.Key);
                int index = island != null ? island.islandIndex : IslandNaming.IndexFromKey(chart.Key);
                result.Add(new KnownIsland
                {
                    Key = chart.Key,
                    Label = IslandNaming.MapLabel(island, chart.Name, settings.names),
                    Latitude = chart.Latitude,
                    Longitude = chart.Longitude,
                    IslandIndex = index,
                    HasOutline = Coastlines.Has(index),
                });
            }
            return result;
        }

        /// <summary>
        /// Everything the navigators know, as lat/lon points, for framing limits; with nothing of their own, what the
        /// charts aboard show.
        /// </summary>
        internal IEnumerable<KeyValuePair<float, float>> KnownPoints()
        {
            var own = OwnPoints().ToList();
            return own.Count > 0 ? own : ChartsAboard.Places.Select(p => new KeyValuePair<float, float>(p.Latitude, p.Longitude));
        }

        private IEnumerable<KeyValuePair<float, float>> OwnPoints()
        {
            foreach (var e in _track)
                if (e != null && e.HasPosition)
                    yield return new KeyValuePair<float, float>(e.Latitude, e.Longitude);
            var mgr = VirtualCrewManager.Instance;
            if (mgr != null)
                foreach (var i in mgr.NavigatorLog.PlottedIslands())
                    yield return new KeyValuePair<float, float>(i.Latitude, i.Longitude);
        }

        /// <summary>Every chart has the islands the world map names where that has them, also those inked before.</summary>
        internal void CorrectExactIslands()
        {
            var exact = VirtualCrewManager.Instance?.NavigatorLog.Islands.Values.Where(i => i.Exact).ToList();
            if (exact == null || exact.Count == 0) return;
            foreach (var kv in _maps)
            {
                int moved = exact.Count(i => NavigatorMapRules.Correct(kv.Value, i.Key, i.Latitude, i.Longitude));
                if (moved == 0) continue;
                foreach (var item in _items.Values)
                    if (item && item.InstanceId == kv.Key) item.MarkDirty();
                CrewDebugLog.Debug(Phase, "Map #" + kv.Key + ": " + moved + " island(s) moved to the world map's place.");
            }
        }

        /// <summary>A full drawing of a map from what is known now (commission, redraw).</summary>
        internal void DrawFully(NavigatorMapSaveData map, string by)
        {
            NavigatorMapRules.DrawFully(map, _track, KnownIslands(map.settings), LastPortHours, SessionUnderWay(), ReckoningFor);
            map.drawnHours = CrewReactions.GameHoursNow;
            if (string.IsNullOrEmpty(map.sketchReference) && map.settings != null && map.settings.speculative)
                map.sketchReference = ScrambledSeasCharting.SketchReferenceHere();
            if (!string.IsNullOrEmpty(by))
                map.drawnBy = by;
        }

        internal MapAdditions PendingAdditions(NavigatorMapSaveData map) =>
            NavigatorMapRules.PendingAdditions(map, _track, KnownIslands(map.settings), SessionUnderWay(), ReckoningFor(map));

        /// <summary>The dead-reckoning chains <paramref name="map"/> shows, placed as it would draw them now.</summary>
        internal List<NavigatorMapDrawnReckoning> ReckoningFor(NavigatorMapSaveData map)
        {
            if (map?.settings == null || map.settings.reckoning == NavigatorMapReckoning.None)
                return new List<NavigatorMapDrawnReckoning>();
            bool sketch = NavigatorMapRenderer.IsSketch(map, out string reference);
            return NavigatorMapRules.ReckoningFor(map, Reckoning.Log.Chains, CrewReactions.GameHoursNow,
                (DeadReckoningChainSaveData chain, out bool onSketch, out float lat, out float lon) =>
                    AnchorOn(map, chain, sketch, reference, out onSketch, out lat, out lon));
        }

        /// <summary>
        /// Where a chain starts on a map (docs/DeadReckoning.md 5): on a sketch, only a chain from its reference island
        /// (at the centre); otherwise the island it left as drawn there, else the anchor's latitude and longitude.
        /// </summary>
        private static bool AnchorOn(NavigatorMapSaveData map, DeadReckoningChainSaveData chain, bool sketch, string reference,
                                     out bool onSketch, out float lat, out float lon)
        {
            onSketch = false;
            lat = lon = 0f;
            if (sketch)
            {
                onSketch = !string.IsNullOrEmpty(chain.anchorIsland) && chain.anchorIsland == reference;
                return onSketch;
            }
            var drawn = string.IsNullOrEmpty(chain.anchorIsland) ? null : map.islands.FirstOrDefault(i => i != null && i.key == chain.anchorIsland);
            if (drawn != null)
            {
                lat = drawn.latitude;
                lon = drawn.longitude;
                return true;
            }
            if (!chain.anchorAbsolute)
                return false;
            lat = chain.anchorLatitude;
            lon = chain.anchorLongitude;
            return true;
        }

        // ------------------------------------------------------------------ items

        internal NavigatorMapSaveData RecordFor(int instanceId) =>
            _maps.TryGetValue(instanceId, out var record) ? record : null;

        internal static int InstanceIdOf(Component item)
        {
            var saveable = item ? item.GetComponent<SaveablePrefab>() : null;
            return saveable != null ? saveable.instanceId : 0;
        }

        /// <summary>A map item registered with the save (loaded or bought): binds its record if it is a navigator map.</summary>
        internal void OnItemRegistered(ShipItem item)
        {
            Cases.OnItemRegistered(item);
            if (!(item is ShipItemFoldable map))
                return;
            int id = InstanceIdOf(map);
            if (id == 0 || !_maps.TryGetValue(id, out var record))
                return;
            Attach(map, record);
        }

        private NavigatorMapItem Attach(ShipItemFoldable map, NavigatorMapSaveData record)
        {
            var component = map.GetComponent<NavigatorMapItem>() ?? map.gameObject.AddComponent<NavigatorMapItem>();
            component.Bind(record);
            _items[record.instanceId] = component;
            return component;
        }

        internal void Forget(NavigatorMapItem item)
        {
            if (item != null && _items.TryGetValue(item.InstanceId, out var have) && have == item)
                _items.Remove(item.InstanceId);
        }

        internal static NavigatorMapItem MapOf(Component c) => c ? c.GetComponent<NavigatorMapItem>() : null;

        internal static bool HasChartingKitAboard() => LocatorUtils.FindItemOnCurrentVessel(ChartingKitItemName) != null;

        internal static ShipItem ChartingKitAboard() => LocatorUtils.FindItemOnCurrentVessel(ChartingKitItemName);

        /// <summary>The navigators aboard (any navigator can draw; only the posted one takes fixes).</summary>
        internal static IEnumerable<Crewman> Navigators() =>
            VirtualCrewManager.Instance?.Crew.Where(c => c.Role == ShipRole.Navigator) ?? Enumerable.Empty<Crewman>();

        /// <summary>
        /// Makes the commissioned map: an ocean map item in the Captain's hands (or at their feet), drawn now with
        /// <paramref name="draft"/>'s settings and frame. Null when the game can't make one.
        /// </summary>
        internal NavigatorMapItem CreateMapForPlayer(NavigatorMapSaveData draft, Crewman by)
        {
            var dir = PrefabsDirectory.instance != null ? PrefabsDirectory.instance.directory : null;
            if (dir == null || MapPrefabIndex >= dir.Length || !dir[MapPrefabIndex])
            {
                CrewDebugLog.Warn(Phase, "No ocean map prefab (" + MapPrefabIndex + ").");
                return null;
            }
            var cam = Camera.main;
            Vector3 at = cam ? cam.transform.position + cam.transform.forward * 0.8f - Vector3.up * 0.2f : Vector3.zero;
            var go = UnityEngine.Object.Instantiate(dir[MapPrefabIndex], at, cam ? Quaternion.LookRotation(-cam.transform.forward) : Quaternion.identity);
            var map = go.GetComponent<ShipItemFoldable>();
            var saveable = go.GetComponent<SaveablePrefab>();
            if (!map || !saveable)
            {
                UnityEngine.Object.Destroy(go);
                return null;
            }
            map.sold = true;
            saveable.RegisterToSave();
            var record = draft;
            record.instanceId = saveable.instanceId;
            DrawFully(record, by?.Name);
            _maps[record.instanceId] = record;
            var item = Attach(map, record);

            var pointer = PlayerPointer();
            if (pointer != null && pointer.GetHeldItem() == null)
            {
                try { pointer.PickUpItem(map); }
                catch (Exception e) { CrewDebugLog.Warn(Phase, "Couldn't hand the map over: " + e.Message); }
            }
            CrewDebugLog.Debug(Phase, "Commissioned map #" + record.instanceId + " by " + (by?.Name ?? "?") + ": centre "
                + record.centerLatitude.ToString("0.00") + "," + record.centerLongitude.ToString("0.00") + " span " + record.spanDegrees.ToString("0.0")
                + ", " + record.islands.Count + " island(s), " + record.fixes.Count + " fix(es).");
            return item;
        }

        /// <summary>The Captain hands a navigator map back: the item goes and its record with it.</summary>
        internal bool ReturnMap(NavigatorMapItem item)
        {
            if (!item || !item.Item)
                return false;
            var pointer = PlayerPointer();
            if (pointer != null && pointer.GetHeldItem() == item.Item)
                pointer.DropItem();
            int id = item.InstanceId;
            CancelTasksFor(item, "map returned");
            _maps.Remove(id);
            _items.Remove(id);
            _updateRetry.Remove(id);
            _redrawDone.Remove(id);
            item.Item.DestroyItem();
            CrewDebugLog.Debug(Phase, "Map #" + id + " returned.");
            return true;
        }

        private static GoPointer _pointer;

        internal static GoPointer PlayerPointer()
        {
            if (_pointer && _pointer.isActiveAndEnabled)
                return _pointer;
            _pointer = UnityEngine.Object.FindObjectsOfType<GoPointer>().FirstOrDefault(p => p.isActiveAndEnabled && p.type == GoPointer.PointerType.crosshairMouse);
            return _pointer;
        }

        /// <summary>The navigator map in the Captain's hand, or null.</summary>
        internal static NavigatorMapItem HeldMap()
        {
            var pointer = PlayerPointer();
            var held = pointer != null ? pointer.GetHeldItem() : null;
            return held ? held.GetComponent<NavigatorMapItem>() : null;
        }

        // ------------------------------------------------------------------ work

        internal NavigatorMapTask TaskFor(NavigatorMapItem item) =>
            VirtualCrewManager.Instance?.Tasks?.OfType<NavigatorMapTask>().FirstOrDefault(t => t.Map == item);

        private void CancelTasksFor(NavigatorMapItem item, string reason)
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board == null) return;
            foreach (var t in board.OfType<NavigatorMapTask>().Where(t => t.Map == item).ToList())
                board.Cancel(t, reason);
        }

        /// <summary>The Captain asks for a redraw. False (with why) when it can't be done.</summary>
        internal bool RequestRedraw(NavigatorMapItem item, out string reason)
        {
            reason = null;
            var board = VirtualCrewManager.Instance?.Tasks;
            if (!item || board == null) { reason = "no map"; return false; }
            if (NavigatorMapRules.IsDockingChart(item.Record)) { reason = "the First Officer draws this one"; return false; }
            if (!Navigators().Any()) { reason = "no navigator aboard"; return false; }
            if (!item.IsOnDisplay) { reason = "the map must be unfolded and set up aboard"; return false; }
            var existing = TaskFor(item);
            if (existing != null)
            {
                if (existing.IsRedraw) { reason = "already being redrawn"; return false; }
                board.Cancel(existing, "redraw asked for");
            }
            board.Submit(new NavigatorMapTask(item, redraw: true), CommandSource.Player());
            CrewDebugLog.Debug(Phase, "Redraw asked for map #" + item.InstanceId + ".");
            return true;
        }

        /// <summary>Queues an update for every map on display aboard with something new in its frame.</summary>
        internal int QueueUpdates(string why)
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board == null || !Navigators().Any())
                return 0;
            int queued = 0;
            foreach (var item in Items.ToList())
                if (QueueUpdate(item, board))
                    queued++;
            if (queued > 0)
                CrewDebugLog.Debug(Phase, "Queued " + queued + " map update(s) (" + why + ").");
            return queued;
        }

        private bool QueueUpdate(NavigatorMapItem item, TaskBoard board)
        {
            if (!item.IsOnDisplay || item.Record == null || TaskFor(item) != null)
                return false;
            var add = PendingAdditions(item.Record);
            if (add.Count == 0)
            {
                // Fixes that fell outside the frame are handled too.
                item.Record.trackHandledThroughDay = Math.Max(item.Record.trackHandledThroughDay, add.HandledThroughDay);
                item.Record.trackHandledThroughHours = Math.Max(item.Record.trackHandledThroughHours, add.HandledThroughHours);
                return false;
            }
            board.Submit(new NavigatorMapTask(item, redraw: false), CommandSource.System("navigator maps"));
            return true;
        }

        internal void OnTaskEnded(NavigatorMapTask task, CrewTaskResult result, float redrawSecondsDone)
        {
            var item = task.Map;
            if (!item)
                return;
            int id = item.InstanceId;
            NavigatorMapsHarness.RecordOutcome(id, (task.IsRedraw ? "Redraw " : "Update ") + result);
            bool preempted = result.Outcome == CrewTaskOutcome.Abandoned;
            if (task.IsRedraw)
            {
                if (result.Outcome == CrewTaskOutcome.Completed) _redrawDone.Remove(id);
                else if (preempted) _redrawDone[id] = redrawSecondsDone;
                else _redrawDone.Remove(id);
            }
            else
            {
                if (preempted) _updateRetry.Add(id);
                else _updateRetry.Remove(id);
            }
            if (CrowdedBarkEnabled && result.Outcome == CrewTaskOutcome.Completed && item.Record != null && !item.Record.crowdedMentioned
                && NavigatorMapRules.StaleFixes(item.Record, _track, LastPortHours) > 0)
            {
                item.Record.crowdedMentioned = true;
                var by = task.Assigned.FirstOrDefault() as Crewman;
                if (by != null)
                    ChatterSystem.TrySay(by, "nav.map.crowded", CrewChats.Situation(), 1.0, null, 0, force: true);
            }
        }

        /// <summary>Seconds of an interrupted redraw already done (resumed by the next redraw task).</summary>
        internal float RedrawSecondsDone(NavigatorMapItem item) =>
            item && _redrawDone.TryGetValue(item.InstanceId, out float s) ? s : 0f;

        // ------------------------------------------------------------------ tick

        internal void Tick()
        {
            if (VirtualCrewManager.Instance == null || !GameState.playing)
                return;
            // A depth chart's island survey under way: a step every frame.
            IslandSurveyCapture.Tick();
            Cases.Tick();
            _tickTimer += Time.deltaTime;
            if (_tickTimer < TickInterval)
                return;
            _tickTimer = 0f;

            _sweepTimer += TickInterval;
            if (_sweepTimer >= SweepInterval)
            {
                _sweepTimer = 0f;
                Sweep();
            }

            _portTimer += TickInterval;
            if (_portTimer >= PortCheckInterval)
            {
                _portTimer = 0f;
                CheckInPort();
            }

            // Dead reckoning: a chain ending (new anchor, arrival) shows at once, and so does each new leg, so a map
            // kept current gets its arrow after every chip reading (hourly, with a first officer ordering them).
            Reckoning.Tick(TickInterval);
            if (Reckoning.ChainEnded || Reckoning.LegAdded)
            {
                string why = Reckoning.ChainEnded ? "reckoning chain ended" : "reckoning leg";
                Reckoning.ChainEnded = false;
                Reckoning.LegAdded = false;
                OfferUpdates(why);
            }
            else if (_updateWaiting)
            {
                _updateRetryTimer += TickInterval;
                if (_updateRetryTimer >= UpdateRetrySeconds)
                    OfferUpdates("after other chart work");
            }

            // A fix, once every reading ordered with it is in: a later one inks it again.
            if (_trackChanged && !ReadingWaiting())
            {
                _trackChanged = false;
                OfferUpdates("a fix worked out");
            }

            // An island charted: once its instrument's window is over (at once for a mod's without one).
            if (_pendingIslandInstrument != null)
            {
                var mgr = VirtualCrewManager.Instance;
                if ((_pendingIslandInstrument.AnyHour || !mgr.IsInstrumentInTimeWindow(_pendingIslandInstrument)) && !mgr.NavigateTasks.Any())
                {
                    _pendingIslandInstrument = null;
                    QueueUpdates("island charted");
                }
            }

            // A map set out aboard (unfolded, hung up, after a load or a hot reload) catches up on what it missed
            // while folded or stowed, or while its work was lost with the tasks.
            var board0 = VirtualCrewManager.Instance.Tasks;
            foreach (var item in Items.ToList())
            {
                bool shown = item.IsOnDisplay;
                bool was = _displayed.Contains(item.InstanceId);
                if (shown && !was)
                {
                    _displayed.Add(item.InstanceId);
                    if (board0 != null && Navigators().Any() && !_redrawDone.ContainsKey(item.InstanceId) && QueueUpdate(item, board0))
                        CrewDebugLog.Debug(Phase, "Queued an update for map #" + item.InstanceId + " (set out aboard).");
                }
                else if (!shown && was)
                    _displayed.Remove(item.InstanceId);
            }

            // Interrupted work offered again.
            if (_updateRetry.Count > 0 || _redrawDone.Count > 0)
            {
                var board = VirtualCrewManager.Instance.Tasks;
                foreach (var item in Items.ToList())
                {
                    if (!item.IsOnDisplay || TaskFor(item) != null || board == null)
                        continue;
                    if (_redrawDone.ContainsKey(item.InstanceId))
                        board.Submit(new NavigatorMapTask(item, redraw: true), CommandSource.System("navigator maps"));
                    else if (_updateRetry.Remove(item.InstanceId) && PendingAdditions(item.Record).Count > 0)
                        board.Submit(new NavigatorMapTask(item, redraw: false), CommandSource.System("navigator maps"));
                }
            }
        }

        /// <summary>
        /// Offers the maps the track and reckoning as they now are. A map already at work listed its ink before the new
        /// leg or fix, so that waits and is offered again once its work is done.
        /// </summary>
        private void OfferUpdates(string why)
        {
            _updateRetryTimer = 0f;
            bool busy = Items.Any(i => i.IsOnDisplay && TaskFor(i) != null);
            QueueUpdates(why);
            _updateWaiting = busy && Navigators().Any();
        }

        // Items whose component went missing (loaded before the record, or a hot reload) get one.
        private void Sweep()
        {
            foreach (var id in _items.Where(kv => !kv.Value).Select(kv => kv.Key).ToList())
                _items.Remove(id);
            if (_maps.Count == _items.Count)
                return;
            // Long after loading, a map still not found is ashore somewhere unloaded: look only now and then.
            if (_pruned && Time.realtimeSinceStartup < _nextSlowScan)
                return;
            _nextSlowScan = Time.realtimeSinceStartup + 30f;
            foreach (var map in OwnedItems.Of<ShipItemFoldable>())
            {
                int id = InstanceIdOf(map);
                if (id != 0 && _maps.TryGetValue(id, out var record) && !_items.ContainsKey(id))
                    Attach(map, record);
            }
            // A minute after loading every item has registered: a record still without its map is for a map that is
            // gone (sold, lost overboard). Forget it, once, so the scene isn't searched for it forever.
            if (!_pruned && _restoredAt >= 0f && Time.realtimeSinceStartup - _restoredAt > PruneAfterSeconds)
            {
                _pruned = true;
                // Only ids the game no longer knows: an item ashore may simply not be loaded.
                var known = SaveablePrefab.existingInstanceIds;
                foreach (int id in _maps.Keys.Where(k => !_items.ContainsKey(k) && (known == null || !known.Contains(k))).ToList())
                {
                    _maps.Remove(id);
                    _updateRetry.Remove(id);
                    _redrawDone.Remove(id);
                    CrewDebugLog.Debug(Phase, "Forgot map #" + id + ": its item is gone.");
                }
            }
        }

        // Moored or anchored by a port: that is "the last port" for the track.
        private void CheckInPort()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!VirtualCrewManager.IsCurrentBoatMooredOrAnchored())
                return;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            var tracker = IslandDistanceTracker.instance;
            if (!boat || tracker == null || tracker.islands == null)
                return;
            foreach (var island in tracker.islands)
            {
                if (island == null || !IslandNaming.TryGetPort(island, out var port))
                    continue;
                Vector3 d = island.GetPosition() - boat.position;
                d.y = 0f;
                if (d.magnitude < 1500f)
                {
                    MarkInPort(port.GetPortName());
                    return;
                }
            }
        }

        internal void Shutdown()
        {
            if (IslandSurveyCapture.Busy)
                IslandSurveyCapture.Cancel("shutting down", notify: false);
            foreach (var item in _items.Values)
                if (item) item.ReleaseTexture();
            _items.Clear();
        }
    }
}
