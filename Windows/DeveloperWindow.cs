using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class DeveloperWindow : KitWindow
    {
        private WorkstationCustomizerWindow _workstationCustomizerWindow;
        private DeveloperLegendaryWindow _legendaryWindow;
        private CargoArea _cargoIslandsArea;
        private int _cargoIslandsVersion = -1;
        private int _cargoIslandCount;
        private float _cargoVolume;

        // The height the IMGUI window gave itself (until the player resizes it).
        private float _defaultHeight = 130f;
        // What the widgets were built for: developer mode, an active cargo area, shore navigation shown, report lines.
        private int _builtKey = int.MinValue;

        private KitButton _modeButton, _workstationButton;
        private KitButton _paint, _erase, _off;
        private KitLabel _paintHeading;
        private KitSlider _brush, _heightCap, _stack;
        private KitToggle _overlay;
        private KitLabel _areaStats, _lastStroke, _lastProblem;
        private KitLabel _solverHeading, _solverStats, _solverMessage;
        private KitButton _place, _resolve, _probeMoves;
        private KitLabel _shoreStatus;
        private KitButton _retest;
        private KitToggle _shoreEnabled, _showMesh, _showStandIns;
        private readonly List<KitLabel> _shoreReport = new List<KitLabel>();
        private readonly List<KitLabel> _pathReport = new List<KitLabel>();
        private KitButton _configButton, _startSession, _stopSession, _flush;
        private KitLabel _instrumentStatus, _optInOff, _output, _lastError;

        public override string WindowKey => "DeveloperWindow";
        protected override string Title => "Developer Tools";
        protected override Rect DefaultRect => new Rect(20, 20, 300, _defaultHeight);

        protected override void Awake()
        {
            base.Awake();
            // "Reticulate Splines" was a second IMGUI window drawn by this component; it is its own kit window now.
            _legendaryWindow = GetComponent<DeveloperLegendaryWindow>() ?? gameObject.AddComponent<DeveloperLegendaryWindow>();
        }

        private int ComputeKey()
        {
            if (!DeveloperMode.IsEnabled)
                return 0;
            int key = 1;
            key = key * 2 + (GetWorkstationCustomizerWindow() != null ? 1 : 0);
            key = key * 2 + (CargoAreaPainter.GetActiveArea() != null ? 1 : 0);
            key = key * 2 + (ShoreNavMeshProbe.Enabled ? 1 : 0);
            if (ShoreNavMeshProbe.Enabled)
                key = (key * 1009 + ShoreNavMesh.Report.Count) * 1009 + ShoreNavMeshProbe.PathReport.Count;
            return key;
        }

        private float ComputeDefaultHeight()
        {
            float height = 100f + 30f; // title bar + activate button
            if (DeveloperMode.IsEnabled)
                height += 30f * (41 + (ShoreNavMeshProbe.Enabled ? ShoreNavMesh.Report.Count + ShoreNavMeshProbe.PathReport.Count : 0)); // developer actions, cargo painting, shore nav and instrumentation controls
            // The IMGUI window could run off the bottom of the screen; this one scrolls instead.
            return Mathf.Min(height, Mathf.Max(130f, Screen.height - 40f));
        }

        protected override void Build(KitPanel body)
        {
            ClearHandles();
            _builtKey = ComputeKey();

            float height = ComputeDefaultHeight();
            if (!Mathf.Approximately(height, _defaultHeight))
            {
                _defaultHeight = height;
                var p = GetPosition();
                SetPosition(p[0], p[1], p[2]); // re-applies the default height unless the player sized the window
            }

            _modeButton = body.Button("", () =>
            {
                DeveloperMode.IsEnabled = !DeveloperMode.IsEnabled;
                RequestRebuild();
            });

            if (!DeveloperMode.IsEnabled)
                return;

            body.Button("Add Basic Crew", AddBasicCrew);
            body.Button("Post Minimum Crew to This Ship", PostMinimumCrew);
            body.Button("Add Steward", () =>
                VirtualCrewManager.Instance.AddToRoster(VirtualCrewManager.Instance.CreateRandomCrewman(ShipRole.Steward)));
            body.Button("Reticulate Splines", () => _legendaryWindow?.ToggleRequested());
            body.Button("Docking Chart", () => GetComponent<DockingChartWindow>()?.ToggleRequested());
            body.Button("Refresh Crew at Ports", () => VirtualCrewManager.Instance.RefreshPortCrewPools());
            // Picks up edits to the crew's lines files without restarting; problems go to the BepInEx log.
            body.Button("Reload Crew Lines", () =>
            {
                var lines = CrewSpeech.ReloadLines();
                NotificationUi.instance?.ShowNotification("Crew lines: " + lines.SectionCount + " sections, " + lines.Warnings.Count + " warnings");
            });
            // Temporary, for reviewing lines: every bark is said.
            body.Button("Force All Barks (toggle)", () =>
            {
                Plugin.ChatterForceAllBarks.Value = !Plugin.ChatterForceAllBarks.Value;
                NotificationUi.instance?.ShowNotification("Force all barks: " + (Plugin.ChatterForceAllBarks.Value ? "on" : "off"));
            });
            body.Button("Fill Water Barrels", () =>
            {
                int refilled = VirtualCrewManager.Instance.FillAllWaterBarrelsOnActiveVessel();
                NotificationUi.instance?.ShowNotification(
                    refilled > 0
                        ? "Filled " + refilled + " water barrel" + (refilled == 1 ? "" : "s")
                        : "No empty water barrels found");
            });
            body.Button("Refill Lantern Fuel Boxes", () =>
            {
                var result = CrewLanternService.RefillLanternFuelBoxesOnCurrentVessel();
                int total = result.BoxesRefilled + result.OilBottlesRefilled;
                NotificationUi.instance?.ShowNotification(
                    total > 0
                        ? "Refilled " + result.BoxesRefilled + " fuel box" + (result.BoxesRefilled == 1 ? "" : "es")
                            + " and " + result.OilBottlesRefilled + " oil bottle" + (result.OilBottlesRefilled == 1 ? "" : "s")
                        : "No lantern fuel boxes needed refilling");
            });
            body.Button("Drain 60 Stamina (All Crew)", () =>
            {
                foreach (var c in VirtualCrewManager.Instance.Crew)
                    c.DrainStamina(60f);
            });
            body.Button("Restore 60 Stamina (All Crew)", () =>
            {
                foreach (var c in VirtualCrewManager.Instance.Crew)
                    c.RestoreStamina(60f);
            });
            // Downtime only reaches idle crew with a rest location, as in play.
            body.Button("Light Wander Now (Idle Crew)", () =>
                NotifyDowntimeForced(CrewNavigationCoordinator.Instance.ForceDowntime(CrewDowntimeLevel.LightWander, 0f), "light wander"));
            body.Button("Major Wander Now (Idle Crew, 1s Apart)", () =>
                NotifyDowntimeForced(CrewNavigationCoordinator.Instance.ForceDowntime(CrewDowntimeLevel.MajorWander, 1f), "major wander"));

            if (GetWorkstationCustomizerWindow() != null)
                _workstationButton = body.Button("", () => GetWorkstationCustomizerWindow()?.ToggleWindow());

            BuildCargoPaintingControls(body);
            BuildShoreNavControls(body);
            BuildInstrumentationControls(body);
        }

        private void ClearHandles()
        {
            _modeButton = _workstationButton = null;
            _paint = _erase = _off = null;
            _paintHeading = null;
            _brush = _heightCap = _stack = null;
            _overlay = null;
            _areaStats = _lastStroke = _lastProblem = null;
            _solverHeading = _solverStats = _solverMessage = null;
            _place = _resolve = _probeMoves = null;
            _shoreStatus = null;
            _retest = null;
            _shoreEnabled = _showMesh = _showStandIns = null;
            _shoreReport.Clear();
            _pathReport.Clear();
            _configButton = _startSession = _stopSession = _flush = null;
            _instrumentStatus = _optInOff = _output = _lastError = null;
        }

        private static void NotifyDowntimeForced(int count, string label)
        {
            NotificationUi.instance?.ShowNotification(count > 0
                ? count + " crew set to " + label
                : "No idle crew with a rest location to set to " + label);
        }

        private void BuildCargoPaintingControls(KitPanel body)
        {
            body.Space(8);
            _paintHeading = body.Label("");

            var modes = body.Row();
            _paint = modes.Button("Paint", () => CargoAreaPainter.SetMode(CargoPaintMode.Paint));
            _erase = modes.Button("Erase", () => CargoAreaPainter.SetMode(CargoPaintMode.Erase));
            _off = modes.Button("Off", () => CargoAreaPainter.SetMode(CargoPaintMode.Off));

            _brush = body.Slider(null, 0.3f, 3f, CargoAreaPainter.BrushRadius, v => CargoAreaPainter.BrushRadius = v,
                v => "Brush " + v.ToString("0.0") + "m");
            _heightCap = body.Slider(null, 0.5f, 3f, CargoAreaPainter.EraseHeight, v => CargoAreaPainter.EraseHeight = v,
                v => "Erase height " + v.ToString("0.0") + "m");

            var tools = body.Row();
            _overlay = tools.Toggle("Show overlay", CargoAreaPainter.ShowOverlay, v => CargoAreaPainter.ShowOverlay = v);
            tools.Button("Clear", CargoAreaPainter.ClearActiveArea);
            tools.Button("Log", CargoAreaPainter.LogActiveArea);
            tools.Button("Inspect", CargoAreaPainter.InspectUnderPlayer);

            var area = CargoAreaPainter.GetActiveArea();
            if (area == null)
            {
                body.Label("No active vessel.");
                return;
            }

            _stack = body.Slider(null, CargoArea.MinStackHeight, CargoArea.MaxStackHeight, area.StackHeight, v =>
            {
                var active = CargoAreaPainter.GetActiveArea();
                if (active != null)
                    active.StackHeight = v;
            }, v => "Stack " + v.ToString("0.0") + "m");

            _areaStats = body.Label("");
            _lastStroke = body.Label("");
            _lastProblem = body.Label("");

            BuildCargoSolverControls(body);
        }

        private void BuildCargoSolverControls(KitPanel body)
        {
            body.Space(4);
            _solverHeading = body.Label("");

            var row = body.Row();
            _place = row.Button("Place", () => CargoPackingSolver.PlaceSelected());
            _resolve = row.Button("Re-solve", () =>
            {
                var selected = CargoPackingSolver.SelectedItem;
                if (selected)
                    CargoPackingSolver.Solve(selected);
            });
            row.Button("Clear", CargoPackingSolver.ClearPreview);

            _solverStats = body.Label("");
            _solverMessage = body.Label("");

            _probeMoves = body.Button("", () => CargoPackingSolver.UseRigidbodyMoves = !CargoPackingSolver.UseRigidbodyMoves);
        }

        // Shore pathfinding: the port NavMesh the crew walk on, and test walks from the dock.
        private void BuildShoreNavControls(KitPanel body)
        {
            body.Space(8);
            _shoreStatus = body.Label("");

            var row = body.Row();
            row.Button("Rebake Port", ShoreNavMesh.Rebake);
            _retest = row.Button("Retest Walks", ShoreNavMeshProbe.Retest);

            _shoreEnabled = body.Toggle("Show shore navigation", ShoreNavMeshProbe.Enabled, v =>
            {
                ShoreNavMeshProbe.Enabled = v;
                RequestRebuild();
            });
            if (!ShoreNavMeshProbe.Enabled)
                return;

            _showMesh = body.Toggle("NavMesh overlay", ShoreNavMeshProbe.ShowMesh, v => ShoreNavMeshProbe.ShowMesh = v);
            _showStandIns = body.Toggle("Building stand-ins", ShoreNavMeshProbe.ShowStandIns, v => ShoreNavMeshProbe.ShowStandIns = v);
            for (int i = 0; i < ShoreNavMesh.Report.Count; i++)
                _shoreReport.Add(body.Label(""));
            for (int i = 0; i < ShoreNavMeshProbe.PathReport.Count; i++)
                _pathReport.Add(body.Label(""));
        }

        private void BuildInstrumentationControls(KitPanel body)
        {
            body.Space(8);
            body.Label("Instrumentation");

            _configButton = body.Button("", () =>
            {
                Plugin.InstrumentationEnabled.Value = !Plugin.InstrumentationEnabled.Value;
                if (!Plugin.InstrumentationEnabled.Value)
                    PerformanceInstrumentation.StopSession();
            });

            _instrumentStatus = body.Label("");
            _optInOff = body.Label("Config opt-in is off.");

            _startSession = body.Button("Start Profiling Session", () => PerformanceInstrumentation.StartSession());
            _stopSession = body.Button("Stop Profiling Session", PerformanceInstrumentation.StopSession);
            _flush = body.Button("Flush Profiling Data", PerformanceInstrumentation.FlushNow);

            _output = body.Label("");
            _lastError = body.Label("");
        }

        protected override void Refresh()
        {
            if (ComputeKey() != _builtKey)
            {
                RequestRebuild();
                return;
            }

            _modeButton.Set(DeveloperMode.IsEnabled ? "Deactivate Developer Mode" : "Activate Developer Mode");
            if (!DeveloperMode.IsEnabled)
                return;

            var workstationCustomizer = GetWorkstationCustomizerWindow();
            if (_workstationButton != null && workstationCustomizer != null)
                _workstationButton.Set(workstationCustomizer.IsVisible ? "Hide Workstation Customizer" : "Show Workstation Customizer");

            RefreshCargoPainting();
            RefreshShoreNav();
            RefreshInstrumentation();
        }

        private void RefreshCargoPainting()
        {
            _paintHeading.Set("Cargo Area Painting (" + Plugin.CargoPaintCycleModeKey.Value + " cycles mode)");
            var mode = CargoAreaPainter.Mode;
            _paint.Set(mode == CargoPaintMode.Paint ? "[Paint]" : "Paint");
            _erase.Set(mode == CargoPaintMode.Erase ? "[Erase]" : "Erase");
            _off.Set(mode == CargoPaintMode.Off ? "[Off]" : "Off");
            _brush.Value = CargoAreaPainter.BrushRadius;
            _heightCap.Value = CargoAreaPainter.EraseHeight;
            _overlay.Value = CargoAreaPainter.ShowOverlay;

            var area = CargoAreaPainter.GetActiveArea();
            if (area == null || _stack == null)
                return;

            _stack.Value = area.StackHeight;

            if (area.Version != _cargoIslandsVersion || area != _cargoIslandsArea)
            {
                _cargoIslandCount = area.FindIslands().Count;
                _cargoVolume = area.VolumeCubicMeters;
                _cargoIslandsVersion = area.Version;
                _cargoIslandsArea = area;
            }

            _areaStats.Set(area.FloorAreaSquareMeters.ToString("0.0") + " sq m floor, "
                + _cargoVolume.ToString("0.0") + " cu m, "
                + _cargoIslandCount + " island" + (_cargoIslandCount == 1 ? "" : "s")
                + ", " + CargoAreaPainter.RejectedCount + " closed edges");

            bool painting = mode != CargoPaintMode.Off;
            _lastStroke.Visible = painting;
            if (painting)
                _lastStroke.Set("Last stroke: " + CargoAreaPainter.LastStampQueries + " queries, "
                    + CargoAreaPainter.LastStampRejected + " rejected, "
                    + CargoAreaPainter.LastStampMilliseconds.ToString("0.0") + " ms, "
                    + CargoAreaPainter.CachedColumnCount + " columns cached");
            bool problem = painting && !string.IsNullOrEmpty(CargoAreaPainter.LastProblem);
            _lastProblem.Visible = problem;
            if (problem)
                _lastProblem.Set(CargoAreaPainter.LastProblem);

            RefreshCargoSolver();
        }

        private void RefreshCargoSolver()
        {
            _solverHeading.Set("Packing Solver (" + Plugin.CargoSolverKey.Value + " on an item: preview, again: place; "
                + Plugin.CargoSolverClaimKey.Value + ": claim its spot works)");

            bool selected = CargoPackingSolver.SelectedItem;
            _place.Interactable = selected && CargoPackingSolver.HasPlacement;
            _resolve.Interactable = selected;

            bool candidates = CargoPackingSolver.CandidateCount > 0;
            _solverStats.Visible = candidates;
            if (candidates)
                _solverStats.Set(CargoPackingSolver.CandidateCount + " candidates, "
                    + CargoPackingSolver.PhysicsEvaluated + " tested ("
                    + CargoPackingSolver.CountOf(CargoPackingSolver.Outcome.Valid) + " ok, "
                    + CargoPackingSolver.CountOf(CargoPackingSolver.Outcome.NoRoom) + " no room, "
                    + (CargoPackingSolver.CountOf(CargoPackingSolver.Outcome.NoSurface) + CargoPackingSolver.CountOf(CargoPackingSolver.Outcome.Hanging)) + " no support, "
                    + CargoPackingSolver.CountOf(CargoPackingSolver.Outcome.Unstable) + " unstable), "
                    + CargoPackingSolver.LastSolveMilliseconds.ToString("0") + " ms");
            bool message = !string.IsNullOrEmpty(CargoPackingSolver.LastMessage);
            _solverMessage.Visible = message;
            if (message)
                _solverMessage.Set(CargoPackingSolver.LastMessage);

            _probeMoves.Set("Probe moves: " + (CargoPackingSolver.UseRigidbodyMoves ? "Rigidbody" : "Transform + Sync"));
        }

        private void RefreshShoreNav()
        {
            _shoreStatus.Set("Shore NavMesh: " + ShoreNavMesh.StatusLabel);
            _retest.Interactable = ShoreNavMesh.IsReady && ShoreNavMeshProbe.Enabled;
            _shoreEnabled.Value = ShoreNavMeshProbe.Enabled;
            if (_showMesh != null)
                _showMesh.Value = ShoreNavMeshProbe.ShowMesh;
            if (_showStandIns != null)
                _showStandIns.Value = ShoreNavMeshProbe.ShowStandIns;
            var report = ShoreNavMesh.Report;
            for (int i = 0; i < _shoreReport.Count && i < report.Count; i++)
                _shoreReport[i].Set(report[i]);
            var paths = ShoreNavMeshProbe.PathReport;
            for (int i = 0; i < _pathReport.Count && i < paths.Count; i++)
                _pathReport[i].Set(paths[i]);
        }

        private void RefreshInstrumentation()
        {
            bool configEnabled = PerformanceInstrumentation.IsCollectionAllowed;
            bool running = PerformanceInstrumentation.IsRunning;
            _configButton.Set(configEnabled ? "Disable Instrumentation Config" : "Enable Instrumentation Config");
            _instrumentStatus.Set(running
                ? "Status: Running, " + PerformanceInstrumentation.EventCount + " events, " + PerformanceInstrumentation.ElapsedSeconds.ToString("0.0") + "s"
                : "Status: Stopped");
            _optInOff.Visible = !configEnabled;
            _startSession.Interactable = configEnabled && !running;
            _stopSession.Interactable = running;
            _flush.Interactable = running;

            bool output = !string.IsNullOrEmpty(PerformanceInstrumentation.OutputDirectory);
            _output.Visible = output;
            if (output)
                _output.Set("Output: " + PerformanceInstrumentation.OutputDirectory);
            bool error = !string.IsNullOrEmpty(PerformanceInstrumentation.LastError);
            _lastError.Visible = error;
            if (error)
                _lastError.Set("Last error: " + PerformanceInstrumentation.LastError);
        }

        // The ship underfoot, not the one last aboard: ashore it would be a guess.
        private static void PostMinimumCrew()
        {
            var ship = GameState.currentBoat ? GameState.currentBoat.parent : null;
            string key = ship && VesselIdentity.OwnedVessels().Contains(ship) ? VesselIdentity.KeyFor(ship) : null;
            if (string.IsNullOrEmpty(key))
            {
                NotificationUi.instance?.ShowNotification("Board one of your own ships first.");
                return;
            }
            var mgr = VirtualCrewManager.Instance;
            int made = mgr.MakeUpMinimumCrew(key, out int leftOff);
            NotificationUi.instance?.ShowNotification(mgr.Vessels.DisplayName(key) + ": " + made + " crew added, " + leftOff + " of yours left off");
        }

        private static void AddBasicCrew()
        {
            var mgr = VirtualCrewManager.Instance;
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Deckhand));
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Deckhand));
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Deckhand));
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Pilot));
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Navigator));
            if (!mgr.Roster.All.Exists(c => c.Role == ShipRole.ChiefOfficer))
                mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.ChiefOfficer));
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Lookout));
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Quartermaster));
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Supercargo));
            mgr.AddToRoster(mgr.CreateRandomCrewman(ShipRole.Steward));
        }

        private WorkstationCustomizerWindow GetWorkstationCustomizerWindow()
        {
            if (_workstationCustomizerWindow == null)
                _workstationCustomizerWindow = GetComponent<WorkstationCustomizerWindow>();
            return _workstationCustomizerWindow;
        }
    }

    /// <summary>
    /// "Reticulate Splines": adds legendary crew to the roster. Opened from Developer Tools and shown only while
    /// developer mode is on (it was a second IMGUI window of <see cref="DeveloperWindow"/>).
    /// </summary>
    public sealed class DeveloperLegendaryWindow : KitWindow
    {
        private bool _requested;
        private bool _applied;
        private readonly List<KitButton> _addButtons = new List<KitButton>();
        private readonly List<KitLabel> _reasons = new List<KitLabel>();

        public override string WindowKey => "DeveloperLegendaryWindow";
        protected override string Title => "Reticulate Splines";
        protected override Rect DefaultRect =>
            new Rect(340, 20, 360, 68f + LegendaryCrewCatalog.All.Count * 48f);

        protected override int StructureVersion => LegendaryCrewCatalog.All.Count;

        /// <summary>The Developer Tools "Reticulate Splines" button: open or close this window.</summary>
        internal void ToggleRequested() => _requested = !_requested;

        protected override void Update()
        {
            // Closed with its own x (or hidden by anything else) while shown: forget the request.
            if (_applied && !showWindow)
                _requested = false;
            bool want = _requested && DeveloperMode.IsEnabled;
            if (showWindow != want)
                SetVisible(want);
            _applied = want;
            base.Update();
        }

        protected override void Build(KitPanel body)
        {
            _addButtons.Clear();
            _reasons.Clear();
            var mgr = VirtualCrewManager.Instance;
            foreach (var legendary in mgr.LegendaryCrewDefinitions)
            {
                var definition = legendary;
                body.Label(definition.Name + " - " + definition.Role.DisplayName() + " at " + definition.HomePort);
                _addButtons.Add(body.Button("Add " + definition.Name, () =>
                {
                    string reason;
                    VirtualCrewManager.Instance.AddLegendaryCrewToRoster(definition.Id, out reason);
                }));
                _reasons.Add(body.Label(""));
            }

            body.Button("Close", () => _requested = false);
        }

        protected override void Refresh()
        {
            var mgr = VirtualCrewManager.Instance;
            var definitions = mgr.LegendaryCrewDefinitions;
            for (int i = 0; i < definitions.Count && i < _addButtons.Count; i++)
            {
                string reason;
                bool canAdd = mgr.CanAddLegendaryCrewToRoster(definitions[i], out reason);
                _addButtons[i].Interactable = canAdd;
                _reasons[i].Visible = !canAdd;
                if (!canAdd)
                    _reasons[i].Set(reason);
            }
        }
    }
}
