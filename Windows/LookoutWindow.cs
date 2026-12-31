using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Lookout window: a view of <see cref="LookoutReport"/> (which computes the report and identifies islands
    /// whether or not the window is open), the station and spyglass controls, and in developer mode the visibility
    /// debugger. The "Ignored Land" list is its own window, <see cref="LookoutIgnoredLandWindow"/>, shown with this one, and so is
    /// the choice of the Captain's own ships to ignore, <see cref="LookoutIgnoredShipsWindow"/>.
    /// </summary>
    public sealed class LookoutWindow : KitWindow
    {
        private const float LookoutEyeMarkerDiameter = 0.2f;
        private const float SampleMarkerDiameter = 0.2f;
        private const float MarkerUpdateInterval = 0.25f;
        private const float RendererDumpNearbyRadius = 5000f;
        private const int RendererDumpMaxNearbyEntries = 25;
        private const int RendererDumpMaxLocalRendererEntries = 40;
        private const int RendererDumpMaxSceneRoots = 12;

        public override string WindowKey => "LookoutWindow";
        protected override string Title => "Lookout";
        protected override string CurrentTitle => DeveloperMode.IsEnabled ? "Lookout [Debug]" : "Lookout";
        protected override Rect DefaultRect => new Rect(20, 300, DeveloperMode.IsEnabled ? 500f : 280f, 400);
        // Developer mode adds the debug section; whether a lookout is posted is checked in Refresh (it is a task
        // scan, too dear for every frame) and rebuilds from there.
        protected override int StructureVersion => DeveloperMode.IsEnabled ? 1 : 0;

        private bool showIgnoredWindow = false;
        private LookoutIgnoredLandWindow _ignoredWindow;
        private bool _ignoredShown;
        private bool showIgnoredShipsWindow = false;
        private LookoutIgnoredShipsWindow _ignoredShipsWindow;
        private bool _ignoredShipsShown;

        private readonly List<GameObject> _losSampleMarkers = new List<GameObject>();
        private readonly List<LookoutWaveSample> _losDebugSamples = new List<LookoutWaveSample>();
        private GameObject _lookoutEyeMarker;
        private float _nextMarkerUpdateTime;

        // Widgets. Built for "no lookout" or "lookout posted"; the debug ones only in developer mode.
        private bool _builtWithLookout;
        private bool _builtDeveloper;
        private KitButton _assign;
        private KitLabel _noLookout;
        private KitLabel _lookoutLine, _spyglass, _noLand, _report, _things;
        private KitLabel _station;
        private KitButton _stationButton;
        private KitToggle _shipBell, _shipReports, _nearestOnly;
        private KitButton _ignoredShips;
        private KitPanel _ignoreRow;
        private KitButton _ignore, _showIgnored;
        private KitPanel _debug, _islandRowsPanel;
        private KitLabel _cameraLine, _thresholdLine, _waveLine, _groundingLine;
        private KitButton _groundingRay, _dumpClosest;
        private readonly List<IslandRow> _islandRows = new List<IslandRow>();

        private sealed class IslandRow
        {
            internal KitPanel Root;
            internal KitLabel Title;
            internal KitLabel Drop, Identify, WaveScan, WaveBlock;
            internal IslandHorizon Island;
        }

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // ------------------------------------------------------------------ Unity

        protected override void Awake()
        {
            base.Awake();
            _ignoredWindow = GetComponent<LookoutIgnoredLandWindow>();
            if (_ignoredWindow == null)
                _ignoredWindow = gameObject.AddComponent<LookoutIgnoredLandWindow>();
            _ignoredShipsWindow = GetComponent<LookoutIgnoredShipsWindow>();
            if (_ignoredShipsWindow == null)
                _ignoredShipsWindow = gameObject.AddComponent<LookoutIgnoredShipsWindow>();
        }

        protected override void Update()
        {
            base.Update();
            SyncSubWindow(_ignoredWindow, ref showIgnoredWindow, ref _ignoredShown);
            SyncSubWindow(_ignoredShipsWindow, ref showIgnoredShipsWindow, ref _ignoredShipsShown);

            // The developer line-of-sight markers, as before: only while the window is open in developer mode.
            if (!showWindow || !DeveloperMode.IsEnabled)
            {
                ClearLineOfSightMarkers();
                return;
            }

            if (Time.time >= _nextMarkerUpdateTime)
            {
                _nextMarkerUpdateTime = Time.time + MarkerUpdateInterval;
                UpdateLineOfSightMarkers();
            }
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            ClearLineOfSightMarkers();
        }

        /// <summary>An ignored list shows while this window does and the player has asked for it.</summary>
        private void SyncSubWindow(KitWindow window, ref bool asked, ref bool shown)
        {
            if (window == null)
                return;
            if (shown && !window.IsVisible)
                asked = false; // closed with its own close button
            bool want = showWindow && asked;
            if (window.IsVisible != want)
                window.SetVisible(want);
            shown = want;
        }

        // ------------------------------------------------------------------ build

        protected override void Build(KitPanel body)
        {
            ClearHandles();
            var manager = Manager;
            bool developer = DeveloperMode.IsEnabled;
            _builtDeveloper = developer;
            _builtWithLookout = manager.Lookout != null;

            // The width follows developer mode; re-apply the rect so a change takes effect now.
            var position = GetPosition();
            SetPosition(position[0], position[1], position[2]);

            if (!_builtWithLookout)
            {
                _assign = body.Button("Assign freshest Lookout", AssignFreshestLookout);
                _noLookout = body.Label("No lookout in crew.");
                BuildStationControls(body);
                return;
            }

            _lookoutLine = body.Label("");
            body.Button("Scan for Spyglass", ScanForSpyglass);
            _spyglass = body.Label("");
            BuildStationControls(body);

            // What other mods ask the lookout to watch for, in sight now (docs/CrewApi.md, Lookout: sighting sources).
            _things = body.Label("");
            _noLand = body.Label("No land sighted.");
            _report = body.Label("");
            _ignoreRow = body.Row();
            _ignore = _ignoreRow.Button("Ignore for 24h", IgnoreReportedIsland);
            _showIgnored = _ignoreRow.Button("Show Ignored", () => showIgnoredWindow = !showIgnoredWindow);

            if (!developer)
                return;

            // ── Developer debug section ───────────────────────────────────────
            _debug = body.Column();
            _debug.Space(4);
            _cameraLine = _debug.Label("");
            _thresholdLine = _debug.Label("");
            _waveLine = _debug.Label("");
            _groundingLine = _debug.Label("");
            var grounding = _debug.Row();
            grounding.Button("Sample Grounding", LookoutGroundingRisk.ForceSample);
            grounding.Button("Dump Grounding", LookoutGroundingRisk.DumpLatest);
            _groundingRay = grounding.Button("Show Grounding Ray", ToggleGroundingRay);
            _debug.Space(4);
            _islandRowsPanel = _debug.Column();
            _debug.Space(4);
            _dumpClosest = _debug.Button("Dump closest renderers", DumpClosestRenderers);
        }

        private void ClearHandles()
        {
            _assign = null;
            _noLookout = _lookoutLine = _spyglass = _noLand = _report = _things = _station = null;
            _stationButton = null;
            _shipBell = null;
            _ignoreRow = null;
            _ignore = _showIgnored = null;
            _debug = _islandRowsPanel = null;
            _cameraLine = _thresholdLine = _waveLine = _groundingLine = null;
            _groundingRay = _dumpClosest = null;
            _islandRows.Clear();
        }

        private void BuildStationControls(KitPanel body)
        {
            body.Space(4);
            _station = body.Label("Station: none");
            _stationButton = body.Button("Set Lookout Station Here", ToggleLookoutStation);
            // The Policies, also set by talking to a lookout (LookoutPoliciesDialog).
            _shipBell = body.Toggle("Ring the bell for ships", Manager.Settings.Lookout.RingBellForShips,
                v => Manager.Settings.Lookout.RingBellForShips = v);
            _shipReports = body.Toggle("Include ships in reports", !Manager.Settings.Lookout.LeaveShipsOut,
                v => Manager.Settings.Lookout.LeaveShipsOut = !v);
            _nearestOnly = body.Toggle("Report only the nearest of each", Manager.Settings.Lookout.NearestOnly,
                v => Manager.Settings.Lookout.NearestOnly = v);
            _ignoredShips = body.Button("", () => showIgnoredShipsWindow = !showIgnoredShipsWindow);
        }

        private IslandRow AddIslandRow()
        {
            var row = new IslandRow();
            row.Root = _islandRowsPanel.Column(4f);
            var head = row.Root.Row();
            var group = head.Go.GetComponent<HorizontalLayoutGroup>();
            if (group != null)
                group.childForceExpandWidth = false;
            row.Title = head.Label("");
            row.Title.Size(flexibleWidth: 1f);
            head.Button("Dump Renderers", () =>
            {
                if (row.Island != null)
                    DumpRenderers(row.Island);
            }, 120f);
            row.Drop = row.Root.Label("");
            row.Identify = row.Root.Label("");
            row.WaveScan = row.Root.Label("");
            row.WaveBlock = row.Root.Label("");
            row.Root.Space(2);
            _islandRows.Add(row);
            return row;
        }

        // ------------------------------------------------------------------ refresh

        protected override void Refresh()
        {
            var manager = Manager;
            var lookout = manager.Lookout;
            if ((lookout != null) != _builtWithLookout || DeveloperMode.IsEnabled != _builtDeveloper)
            {
                RequestRebuild();
                return;
            }

            if (lookout == null)
            {
                var freshest = manager.FreshestCrewman(ShipRole.Lookout);
                _assign.Set(freshest != null ? $"Assign freshest Lookout ({freshest.Name})" : "Assign freshest Lookout");
                _assign.Interactable = freshest != null;
                _noLookout.Visible = freshest == null;
                RefreshStationControls(manager);
                return;
            }

            bool developer = DeveloperMode.IsEnabled;
            _lookoutLine.Set(developer
                ? $"Lookout: {lookout.Name}  [{lookout.FatigueTag}]   D{lookout.Dexterity}  W{lookout.Wisdom}"
                : $"Lookout: {lookout.Name}  [{lookout.FatigueTag}]   D{lookout.AdvertisedStatText("D")}  W{lookout.AdvertisedStatText("W")}");

            // ── Spyglass ─────────────────────────────────────────────────────
            var report = LookoutReport.Instance;
            float spyglassZoom = report != null ? report.SpyglassZoom : 1f;
            _spyglass.Visible = manager.LookoutSpyglassScanned;
            if (manager.LookoutSpyglassScanned)
                _spyglass.Set(spyglassZoom > 1f
                    ? $"Spyglass: {spyglassZoom:F1}x effective zoom"
                    : "Spyglass: none");

            RefreshStationControls(manager);

            var things = ModSightings.Instance?.InSight;
            _things.Visible = things != null && things.Count > 0;
            if (_things.Visible)
                _things.Set("In sight: " + string.Join("; ", things.Select(t => t.Thing + ", " + Core.CompassWords.Point16(t.Bearing) + " "
                    + (t.Distance >= 1000 ? (t.Distance / 1000).ToString("0.0") + " km" : Mathf.RoundToInt((float)t.Distance) + " m")).ToArray()));

            var tracker = IslandDistanceTracker.instance;
            bool hasLand = tracker != null && tracker.islands != null && tracker.islands.Count > 0;
            _noLand.Visible = !hasLand;
            _report.Visible = hasLand;
            _ignoreRow.Visible = hasLand;
            if (_debug != null)
                _debug.Visible = hasLand;
            if (!hasLand)
                return;

            // The report (and island identification) is computed by LookoutReport, window or not.
            var reportedIsland = report?.ReportedIsland;
            _report.Set(report != null ? report.Text : LookoutReport.ScanningText);
            RefreshIgnoreControls(manager, reportedIsland);

            if (!developer || _debug == null)
                return;

            // ── Developer debug section ───────────────────────────────────────
            float threshold = LookoutVisibility.GetBaseVisibilityThreshold(lookout);
            _cameraLine.Set($"Camera Y: {GetCameraY():F1}  Islands tracked: {tracker.islands.Count}");
            _thresholdLine.Set($"Threshold: {threshold:F2} deg  Effective: {LookoutVisibility.GetEffectiveVisibilityThreshold(lookout, spyglassZoom):F2} deg  Zoom: {spyglassZoom:F1}x");
            _waveLine.Set($"Wave LOS: first {LookoutVisibility.MaxWaveOcclusionDistance:F0}m  step ~{LookoutVisibility.WaveSampleSpacing:F1}m  clearance {LookoutVisibility.WaveOcclusionClearance:F1}m");
            RefreshGroundingRiskDebug();

            var sorted = report != null ? report.Nearest : null;
            int count = sorted != null ? sorted.Count : 0;
            while (_islandRows.Count < count)
                AddIslandRow();
            for (int i = 0; i < _islandRows.Count; i++)
            {
                var row = _islandRows[i];
                row.Root.Visible = i < count;
                if (i < count)
                    RefreshIslandVisibilityRow(row, sorted[i].island, sorted[i].dist, lookout);
                else
                    row.Island = null;
            }
            _dumpClosest.Visible = count > 0;
        }

        private void RefreshGroundingRiskDebug()
        {
            var risk = LookoutGroundingRisk.LastResult;
            string hitTag = risk.HasHit
                ? $"hit {risk.HitColliderName} @ {risk.HitDistance:F0}m"
                : risk.Reason;
            string cooldownTag = risk.CooldownRemainingSeconds > 0f
                ? $" cooldown {risk.CooldownRemainingSeconds / 60f:F1}m"
                : "";
            _groundingLine.Set($"Grounding: {risk.Speed:F1}m/s  {risk.ProjectedDistance:F0}m/60s  {hitTag}{cooldownTag}");
            _groundingRay.Set(LookoutGroundingRisk.DebugVisualsEnabled ? "Hide Grounding Ray" : "Show Grounding Ray");
        }

        private void RefreshIgnoreControls(VirtualCrewManager manager, IslandHorizon reportedIsland)
        {
            _ignore.Interactable = reportedIsland != null;

            bool hasIgnored = manager.HasIgnoredLookoutIslands();
            if (!hasIgnored)
                showIgnoredWindow = false;
            _showIgnored.Interactable = hasIgnored || showIgnoredWindow;
            _showIgnored.Set(showIgnoredWindow ? "Hide Ignored" : "Show Ignored");
        }

        private void RefreshStationControls(VirtualCrewManager manager)
        {
            _shipBell.Value = manager.Settings.Lookout.RingBellForShips;
            _shipReports.Value = !manager.Settings.Lookout.LeaveShipsOut;
            _nearestOnly.Value = manager.Settings.Lookout.NearestOnly;
            _ignoredShips.Set(showIgnoredShipsWindow ? "Hide Ignored Ships" : "Show Ignored Ships");
            bool hasStation = manager.TryGetLookoutStation(out var station);
            if (hasStation)
            {
                Vector3 local = ToVector3(station.localPosition);
                string stationLabel = "Station: " + (station.isCrowsNest ? "Crow's Nest" : "Deck");
                if (DeveloperMode.IsEnabled)
                    stationLabel += "  " + Format(local);
                _station.Set(stationLabel);
            }
            else
            {
                _station.Set("Station: none");
            }
            _stationButton.Set(hasStation ? "Clear Lookout Station" : "Set Lookout Station Here");
        }

        private void RefreshIslandVisibilityRow(IslandRow row, IslandHorizon island, float dist, Crewman lookout)
        {
            row.Island = island;
            if (!LookoutVisibility.TryEvaluate(island, GetObservationEyePosition(lookout), lookout, GetLookoutSpyglassZoom(), out var visibility))
            {
                row.Title.Set($"{GetIslandName(island)} ({dist:F0}m)  [no-peak]");
                row.Drop.Visible = false;
                row.Identify.Visible = false;
                row.WaveScan.Visible = false;
                row.WaveBlock.Visible = false;
                return;
            }

            string waveTag = visibility.WaveBlocked
                ? $"WAVE BLOCK {visibility.WaveBlockDistance:F0}m"
                : "waves clear";
            float certainty = GetLookoutCertainty(island);
            float ignoreRemaining = Manager.GetLookoutIgnoreRemainingHours(island);
            var idInfo = LookoutIslandKnowledge.GetIdentificationInfo(island, GetObservationEyePosition(lookout), lookout, GetLookoutSpyglassZoom());
            string visitedTag = idInfo.HasVisited ? "visited" : "unvisited";
            string identifiedTag = idInfo.Identified
                ? "identified"
                : Manager.TryGetRememberedLookoutIslandName(island, out _)
                    ? "remembered"
                    : "unidentified";
            string clearTag = idInfo.CurrentlyVisible ? "clear" : "blocked";
            string ignoreTag = ignoreRemaining > 0f ? $"IGNORED {ignoreRemaining:F1}h" : "";
            row.Title.Set($"{GetIslandName(island)} ({dist:F0}m)  certainty:{certainty:F2}  [{(island.SceneLoaded() ? "scene" : "horizon")}]  {(certainty >= 1f ? "SIGHTED" : "")} {ignoreTag}");
            row.Drop.Visible = true;
            row.Drop.Set($"  drop:{visibility.CurrentDrop:F1}m (you {visibility.PlayerDrop:F1}m)  peak:{visibility.PeakAboveRoot:F0}m  angle:{visibility.AngleDeg:F2} deg  {waveTag}");
            row.Identify.Visible = true;
            row.Identify.Set($"  name:{identifiedTag}  visit:{visitedTag}  current:{clearTag}  identify angle:{idInfo.EffectiveAngleDeg:F2}>{LookoutIslandKnowledge.IdentificationAngleDeg:F1} deg");
            row.WaveScan.Visible = true;
            row.WaveScan.Set(visibility.WaveSampleCount > 0
                ? $"  wave scan:{visibility.WaveSampleCount} samples / {visibility.WaveSampleMaxDistance:F0}m  spacing:{visibility.WaveSampleSpacing:F1}m"
                : "  wave scan: skipped before wave test");
            row.WaveBlock.Visible = visibility.WaveBlocked;
            if (visibility.WaveBlocked)
                row.WaveBlock.Set($"  wave:{visibility.WaveBlockHeight:F1}m  sightline:{visibility.SightlineHeightAtBlock:F1}m");
        }

        // ------------------------------------------------------------------ commands

        private void AssignFreshestLookout()
        {
            var freshest = Manager.FreshestCrewman(ShipRole.Lookout);
            if (freshest != null)
                CrewCommands.PostLookout(SailwindVirtualCrew.Core.CommandSource.Player("Lookout window"), freshest);
        }

        private void ToggleLookoutStation()
        {
            if (Manager.TryGetLookoutStation(out _))
                CrewNavigationCoordinator.Instance.ClearLookoutStation();
            else
                CrewNavigationCoordinator.Instance.SetLookoutStationAtPlayer();
        }

        private void IgnoreReportedIsland()
        {
            var reportedIsland = LookoutReport.Instance?.ReportedIsland;
            if (reportedIsland != null)
                Manager.IgnoreLookoutIsland(reportedIsland, 24f);
        }

        private static void ToggleGroundingRay()
        {
            if (LookoutGroundingRisk.DebugVisualsEnabled)
                LookoutGroundingRisk.ClearDebugVisuals();
            else
                LookoutGroundingRisk.ShowDebugVisuals();
        }

        private static void DumpClosestRenderers()
        {
            var sorted = LookoutReport.Instance?.Nearest;
            if (sorted != null && sorted.Count > 0)
                DumpRenderers(sorted[0].island);
        }

        private void ScanForSpyglass()
        {
            VirtualCrewManager.Instance.ScanLookoutSpyglass();
        }

        // ------------------------------------------------------------------ helpers

        internal static float GetLookoutSpyglassZoom()
        {
            return VirtualCrewManager.Instance.GetLookoutSpyglassZoom();
        }

        internal static string GetBearing(Vector3 from, Vector3 to) => LookoutReport.GetBearing(from, to);

        private static void DumpRenderers(IslandHorizon island)
        {
            string name = GetIslandName(island);
            Vector3 islandPos = island.transform.position;
            CrewDebugLog.Debug("Lookout", $"Renderer dump for {name} (islandIndex={island.islandIndex})");
            CrewDebugLog.Debug("Lookout", $"  islandGO={island.gameObject.name} activeSelf={island.gameObject.activeSelf} activeInHierarchy={island.gameObject.activeInHierarchy} pos={FormatVector(islandPos)} scene={FormatScene(island.gameObject.scene)} path={GetPath(island.transform)}");
            CrewDebugLog.Debug("Lookout", $"  SceneLoaded()={island.SceneLoaded()} loadedSceneCount={SceneManager.sceneCount}");
            DumpSceneList(island);

            var childRenderers = island.GetComponentsInChildren<Renderer>(true);
            var childTerrains = island.GetComponentsInChildren<Terrain>(true);
            CrewDebugLog.Debug("Lookout", $"  child scan: renderers={childRenderers.Length} activeRenderers={childRenderers.Count(IsActiveRenderer)} terrains={childTerrains.Length}");
            DumpRendererCollection("child", childRenderers, islandPos, RendererDumpMaxLocalRendererEntries);
            foreach (var terrain in childTerrains)
                DumpTerrain("child-terrain", terrain, islandPos);

            if (island.islandIndex > 0 && island.SceneLoaded())
            {
                var scene = IslandScenes.Of(island);
                CrewDebugLog.Debug("Lookout", $"  build-index scene: {FormatScene(scene)} rootCount={(scene.isLoaded ? scene.rootCount.ToString() : "n/a")}");
                if (scene.isLoaded)
                {
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        CrewDebugLog.Debug("Lookout", $"  [scene-root] {root.name} activeSelf={root.activeSelf} activeInHierarchy={root.activeInHierarchy} children={root.transform.childCount} pos={FormatVector(root.transform.position)}");
                        DumpRendererCollection("scene", root.GetComponentsInChildren<Renderer>(true), islandPos, RendererDumpMaxLocalRendererEntries);
                        foreach (var terrain in root.GetComponentsInChildren<Terrain>(true))
                            DumpTerrain("scene-terrain", terrain, islandPos);
                    }
                }
            }
            else
            {
                CrewDebugLog.Debug("Lookout", $"  build-index scene skipped: islandIndex={island.islandIndex} SceneLoaded()={island.SceneLoaded()}");
            }

            DumpNearbySceneObjects(island);

            CrewDebugLog.Debug("Lookout", $"End dump for {name}");
        }

        private static void DumpSceneList(IslandHorizon island)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                string marker = IslandScenes.Of(island) == scene ? " target-build-index" : "";
                string roots = "";
                if (scene.isLoaded)
                {
                    var rootNames = scene.GetRootGameObjects()
                        .Take(RendererDumpMaxSceneRoots)
                        .Select(root => root.name)
                        .ToArray();
                    roots = $" roots=[{string.Join(", ", rootNames)}{(scene.rootCount > RendererDumpMaxSceneRoots ? ", ..." : "")}]";
                }

                CrewDebugLog.Debug("Lookout", $"  [loaded-scene] slot={i} {FormatScene(scene)} rootCount={(scene.isLoaded ? scene.rootCount.ToString() : "n/a")}{marker}{roots}");
            }
        }

        private static void DumpNearbySceneObjects(IslandHorizon island)
        {
            Vector3 islandPos = island.transform.position;
            var nearbyRenderers = Resources.FindObjectsOfTypeAll<Renderer>()
                .Where(r => r != null && IsSceneObject(r.gameObject))
                .Select(r => new { Renderer = r, Distance = DistanceXZ(islandPos, r.bounds.center) })
                .Where(x => x.Distance <= RendererDumpNearbyRadius)
                .OrderByDescending(x => x.Renderer.bounds.max.y)
                .Take(RendererDumpMaxNearbyEntries)
                .ToArray();

            CrewDebugLog.Debug("Lookout", $"  nearby loaded-scene renderers within {RendererDumpNearbyRadius:F0}m of island position: showing {nearbyRenderers.Length}");
            foreach (var item in nearbyRenderers)
                DumpRenderer("nearby", item.Renderer, islandPos);

            var nearbyTerrains = Resources.FindObjectsOfTypeAll<Terrain>()
                .Where(t => t != null && IsSceneObject(t.gameObject))
                .Select(t => new { Terrain = t, Bounds = GetTerrainWorldBounds(t) })
                .Select(x => new { x.Terrain, x.Bounds, Distance = DistanceXZ(islandPos, x.Bounds.center) })
                .Where(x => x.Distance <= RendererDumpNearbyRadius)
                .OrderByDescending(x => x.Bounds.max.y)
                .Take(RendererDumpMaxNearbyEntries)
                .ToArray();

            CrewDebugLog.Debug("Lookout", $"  nearby loaded-scene terrains within {RendererDumpNearbyRadius:F0}m of island position: showing {nearbyTerrains.Length}");
            foreach (var item in nearbyTerrains)
                DumpTerrain("nearby-terrain", item.Terrain, islandPos, item.Bounds);
        }

        private static void DumpRendererCollection(string source, Renderer[] renderers, Vector3 islandPos, int maxEntries)
        {
            if (renderers == null || renderers.Length == 0)
                return;

            int modularNpcSkipped = renderers.Count(IsModularNpcRenderer);
            var shown = renderers
                .Where(r => r != null && !IsModularNpcRenderer(r))
                .OrderByDescending(IsActiveRenderer)
                .ThenByDescending(r => r.bounds.max.y)
                .Take(maxEntries)
                .ToArray();

            CrewDebugLog.Debug("Lookout", $"  [{source}] renderer details: showing {shown.Length}/{renderers.Length} maxY-sorted non-NPC entries; skippedModularNPC={modularNpcSkipped}");
            foreach (var renderer in shown)
                DumpRenderer(source, renderer, islandPos);
        }

        private static void DumpRenderer(string source, Renderer renderer, Vector3 islandPos)
        {
            Bounds bounds = renderer.bounds;
            CrewDebugLog.Debug("Lookout", $"  [{source}] {renderer.gameObject.name} ({renderer.GetType().Name}) enabled={renderer.enabled} activeSelf={renderer.gameObject.activeSelf} activeInHierarchy={renderer.gameObject.activeInHierarchy} scene={FormatScene(renderer.gameObject.scene)} distXZ={DistanceXZ(islandPos, bounds.center):F0} minY={bounds.min.y:F1} maxY={bounds.max.y:F1} center={FormatVector(bounds.center)} path={GetPath(renderer.transform)}");
        }

        private static void DumpTerrain(string source, Terrain terrain, Vector3 islandPos)
        {
            DumpTerrain(source, terrain, islandPos, GetTerrainWorldBounds(terrain));
        }

        private static void DumpTerrain(string source, Terrain terrain, Vector3 islandPos, Bounds bounds)
        {
            CrewDebugLog.Debug("Lookout", $"  [{source}] {terrain.gameObject.name} (Terrain) enabled={terrain.enabled} activeSelf={terrain.gameObject.activeSelf} activeInHierarchy={terrain.gameObject.activeInHierarchy} scene={FormatScene(terrain.gameObject.scene)} distXZ={DistanceXZ(islandPos, bounds.center):F0} minY={bounds.min.y:F1} maxY={bounds.max.y:F1} center={FormatVector(bounds.center)} path={GetPath(terrain.transform)}");
        }

        private static Bounds GetTerrainWorldBounds(Terrain terrain)
        {
            return LookoutVisibility.GetTerrainWorldBounds(terrain);
        }

        private static bool IsActiveRenderer(Renderer renderer)
        {
            return renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy;
        }

        private static bool IsModularNpcRenderer(Renderer renderer)
        {
            return renderer != null && GetPath(renderer.transform).Contains("/Modular NPC/");
        }

        private static bool IsSceneObject(GameObject gameObject)
        {
            return gameObject != null && gameObject.scene.IsValid() && gameObject.scene.isLoaded;
        }

        private static float DistanceXZ(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static string FormatVector(Vector3 value)
        {
            return $"({value.x:F1}, {value.y:F1}, {value.z:F1})";
        }

        private static string FormatScene(Scene scene)
        {
            return scene.IsValid()
                ? $"{scene.name}(buildIndex={scene.buildIndex}, loaded={scene.isLoaded})"
                : "<invalid>";
        }

        private static string GetPath(Transform t)
        {
            string path = t.name;
            while (t.parent != null) { t = t.parent; path = t.name + "/" + path; }
            return path;
        }

        private static string GetIslandName(IslandHorizon island)
        {
            if (LookoutIslandKnowledge.TryGetPortName(island, out string portName))
                return portName;

            string goName = island.gameObject.name;
            if (!string.IsNullOrEmpty(goName) && goName != "Island")
                return goName;
            return island.islandIndex >= 0 ? $"Island #{island.islandIndex}" : "Unknown Island";
        }

        internal static Vector3 GetPlayerPosition() => LookoutReport.GetPlayerPosition();

        private static float GetCameraY()
        {
            if (Refs.ovrCameraRig != null) return Refs.ovrCameraRig.position.y;
            return 3f;
        }

        private void UpdateLineOfSightMarkers()
        {
            var lookout = VirtualCrewManager.Instance.Lookout;
            if (lookout == null || !TryGetLookoutEyePosition(lookout, out var eyeWorld))
            {
                ClearLineOfSightMarkers();
                return;
            }

            EnsureMarker(ref _lookoutEyeMarker, "VC_Lookout_Debug_ModelTop", Color.cyan, LookoutEyeMarkerDiameter);
            _lookoutEyeMarker.transform.position = eyeWorld;

            var tracker = IslandDistanceTracker.instance;
            if (tracker == null || tracker.islands == null || tracker.islands.Count == 0)
            {
                SetSampleMarkerCount(0);
                return;
            }

            var closest = tracker.islands
                .Where(i => i != null)
                .OrderBy(i => Vector3.Distance(ScatteredLand.PositionOf(i, eyeWorld), eyeWorld))
                .FirstOrDefault();
            if (closest == null
                || !LookoutVisibility.TryEvaluate(closest, eyeWorld, lookout, GetLookoutSpyglassZoom(), out _, _losDebugSamples))
            {
                SetSampleMarkerCount(0);
                return;
            }

            SetSampleMarkerCount(_losDebugSamples.Count);
            for (int i = 0; i < _losDebugSamples.Count; i++)
            {
                var sample = _losDebugSamples[i];
                var marker = _losSampleMarkers[i];
                marker.transform.position = sample.SightlineWorldPosition;
                marker.transform.localScale = Vector3.one * SampleMarkerDiameter;
                SetMarkerColor(marker, sample.BlocksLineOfSight ? Color.red : Color.yellow);
            }
        }

        private void SetSampleMarkerCount(int count)
        {
            while (_losSampleMarkers.Count < count)
            {
                GameObject marker = null;
                EnsureMarker(ref marker, "VC_Lookout_Debug_WaveSample", Color.yellow, SampleMarkerDiameter);
                _losSampleMarkers.Add(marker);
            }

            while (_losSampleMarkers.Count > count)
            {
                int last = _losSampleMarkers.Count - 1;
                if (_losSampleMarkers[last])
                    Destroy(_losSampleMarkers[last]);
                _losSampleMarkers.RemoveAt(last);
            }
        }

        private static void EnsureMarker(ref GameObject marker, string name, Color color, float diameter)
        {
            if (marker)
                return;

            marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = name;
            marker.transform.localScale = Vector3.one * diameter;

            var collider = marker.GetComponent<Collider>();
            if (collider)
                Destroy(collider);

            SetMarkerColor(marker, color);
        }

        private static void SetMarkerColor(GameObject marker, Color color)
        {
            if (!marker)
                return;

            var renderer = marker.GetComponent<Renderer>();
            if (renderer)
                renderer.material.color = color;
        }

        private void ClearLineOfSightMarkers()
        {
            if (_lookoutEyeMarker)
                Destroy(_lookoutEyeMarker);
            _lookoutEyeMarker = null;

            if (_losSampleMarkers.Count > 0)
            {
                foreach (var marker in _losSampleMarkers)
                    if (marker)
                        Destroy(marker);
                _losSampleMarkers.Clear();
            }
            _losDebugSamples.Clear();
        }

        internal static Vector3 GetObservationEyePosition(Crewman lookout) => LookoutReport.GetObservationEyePosition(lookout);

        private static bool TryGetLookoutEyePosition(Crewman lookout, out Vector3 eyeWorld)
        {
            return CrewNavigationCoordinator.Instance.TryGetLookoutEyeWorldPosition(lookout, out eyeWorld);
        }

        private static float GetLookoutCertainty(IslandHorizon island)
        {
            return VirtualCrewManager.Instance.GetLookoutCertainty(island);
        }

        private static Vector3 ToVector3(float[] values)
        {
            return values != null && values.Length >= 3
                ? new Vector3(values[0], values[1], values[2])
                : Vector3.zero;
        }

        private static string Format(Vector3 value)
        {
            return "(" + value.x.ToString("0.000") + ", " + value.y.ToString("0.000") + ", " + value.z.ToString("0.000") + ")";
        }

        internal static Vector3 GetPlayerEyePosition() => LookoutReport.GetPlayerEyePosition();
    }

    /// <summary>
    /// The "Ignored Land" list the Lookout window opens: each ignored landmass (named once the lookout identifies
    /// it), with the hours left; clicking one stops ignoring it. Shown and hidden by <see cref="LookoutWindow"/>.
    /// </summary>
    public sealed class LookoutIgnoredLandWindow : KitWindow
    {
        public override string WindowKey => "LookoutIgnoredLandWindow";
        protected override string Title => "Ignored Land";
        protected override Rect DefaultRect => new Rect(540, 300, 280, 260);

        private KitLabel _empty;
        private KitPanel _list;
        private readonly List<KitButton> _buttons = new List<KitButton>();
        private readonly List<IslandHorizon> _slotIslands = new List<IslandHorizon>();
        private readonly List<Entry> _entries = new List<Entry>();

        private struct Entry
        {
            internal IslandHorizon Island;
            internal float Remaining;
            internal string Bearing;
        }

        protected override void Build(KitPanel body)
        {
            _empty = body.Label("No ignored landmasses.");
            _list = body.Column();
            _buttons.Clear();
            _slotIslands.Clear();
        }

        protected override void Refresh()
        {
            var manager = VirtualCrewManager.Instance;
            var tracker = IslandDistanceTracker.instance;
            _entries.Clear();
            if (tracker != null && tracker.islands != null)
            {
                Vector3 playerPos = LookoutWindow.GetPlayerPosition();
                foreach (var island in tracker.islands)
                {
                    if (island == null || !manager.IsLookoutIgnored(island))
                        continue;
                    float remaining = manager.GetLookoutIgnoreRemainingHours(island);
                    if (remaining <= 0f)
                        continue;
                    _entries.Add(new Entry { Island = island, Remaining = remaining, Bearing = LookoutWindow.GetBearing(playerPos, ScatteredLand.PositionOf(island, playerPos)) });
                }
                // By bearing text (a stable sort, as OrderBy was).
                var comparer = Comparer<string>.Default;
                for (int i = 1; i < _entries.Count; i++)
                {
                    var item = _entries[i];
                    int j = i - 1;
                    while (j >= 0 && comparer.Compare(_entries[j].Bearing, item.Bearing) > 0)
                    {
                        _entries[j + 1] = _entries[j];
                        j--;
                    }
                    _entries[j + 1] = item;
                }
            }

            _empty.Visible = _entries.Count == 0;
            _slotIslands.Clear();

            var lookout = manager.Lookout;
            Vector3 observerPos = lookout != null
                ? LookoutWindow.GetObservationEyePosition(lookout)
                : LookoutWindow.GetPlayerEyePosition();
            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                IslandHorizon island = entry.Island;
                string label = entry.Bearing;
                if (lookout != null
                    && LookoutIslandKnowledge.TryIdentifyIsland(island, observerPos, lookout, LookoutWindow.GetLookoutSpyglassZoom(), out string islandName, out _))
                {
                    manager.RememberLookoutIslandName(island, islandName);
                    label = $"{islandName} ({entry.Bearing})";
                }
                else if (manager.TryGetRememberedLookoutIslandName(island, out islandName))
                {
                    label = $"{islandName} ({entry.Bearing})";
                }

                if (i >= _buttons.Count)
                {
                    int slot = i;
                    _buttons.Add(_list.Button("", () => ClearIgnore(slot)));
                }
                _slotIslands.Add(island);
                _buttons[i].Visible = true;
                _buttons[i].Set($"{label}  {entry.Remaining:F1}h");
            }
            for (int i = _entries.Count; i < _buttons.Count; i++)
                _buttons[i].Visible = false;
        }

        private void ClearIgnore(int slot)
        {
            if (slot < _slotIslands.Count && _slotIslands[slot] != null)
                VirtualCrewManager.Instance.ClearLookoutIgnore(_slotIslands[slot]);
        }
    }

    /// <summary>
    /// The "Ignored Ships" list the Lookout window opens: the Captain's ships, each with a checkbox. The lookout never
    /// calls or reports a checked one until she is unchecked here (<see cref="VesselRecords.SetLookoutIgnored"/>).
    /// Shown and hidden by <see cref="LookoutWindow"/>.
    /// </summary>
    public sealed class LookoutIgnoredShipsWindow : KitWindow
    {
        public override string WindowKey => "LookoutIgnoredShipsWindow";
        protected override string Title => "Ignored Ships";
        protected override Rect DefaultRect => new Rect(540, 570, 280, 260);

        private List<string> _keys = new List<string>();
        private List<string> _names = new List<string>();
        private readonly List<KitToggle> _toggles = new List<KitToggle>();
        private float _nextLook;
        private int _shape;

        private static VesselRecords Vessels => VirtualCrewManager.Instance.Vessels;

        // A ship bought or renamed changes the rows.
        protected override int StructureVersion
        {
            get
            {
                if (Time.unscaledTime >= _nextLook)
                {
                    _nextLook = Time.unscaledTime + 1f;
                    var keys = VesselIdentity.OwnedVessels().Select(VesselIdentity.KeyFor).Where(k => !string.IsNullOrEmpty(k)).Distinct().ToList();
                    var names = keys.Select(Vessels.DisplayName).ToList();
                    if (!keys.SequenceEqual(_keys) || !names.SequenceEqual(_names))
                    {
                        _keys = keys;
                        _names = names;
                        _shape++;
                    }
                }
                return _shape;
            }
        }

        protected override void Build(KitPanel body)
        {
            _toggles.Clear();
            if (_keys.Count == 0)
            {
                body.Label("You have no ships.");
                return;
            }
            body.Label("The lookout says nothing of the ships checked here.");
            for (int i = 0; i < _keys.Count; i++)
            {
                string key = _keys[i];
                _toggles.Add(body.Toggle(_names[i], Vessels.IsLookoutIgnored(key), v => Vessels.SetLookoutIgnored(key, v)));
            }
        }

        protected override void Refresh()
        {
            for (int i = 0; i < _toggles.Count && i < _keys.Count; i++)
                _toggles[i].Value = Vessels.IsLookoutIgnored(_keys[i]);
        }
    }
}
