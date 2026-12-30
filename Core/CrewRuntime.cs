using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Composition root and lifecycle owner. Creates the windows on a host object of its own, runs every
    /// per-frame system in a fixed order and times each one, and tears the mod down completely so that a new
    /// generation (hot reload) can start in the same process.
    ///
    /// Plugin stays the BepInEx entry point: it binds config, applies patches, then builds the runtime.
    /// </summary>
    internal sealed class CrewRuntime
    {
        internal const string HostName = "VC_Runtime";
        private const float ManagerTickInterval = 1f;

        internal static CrewRuntime Current { get; private set; }

        /// <summary>The object that carries the windows. BepInEx plugins share one manager object, so the mod's
        /// own components live here instead, where teardown can destroy them.</summary>
        internal GameObject Host { get; private set; }

        internal IReadOnlyList<RuntimeSystem> Systems => _systems;

        /// <summary>The core (events, commands, trace); see SailwindVirtualCrew.Core.</summary>
        internal CrewCore Core { get; }

        /// <summary>
        /// Opens a command scope for an automatic action (shift changes, the first officer keeping the watch), so the
        /// trace says who did it. Null without a runtime; `using` accepts null.
        /// </summary>
        internal static CommandScope BeginCommand(CommandSource source, string name, string detail = null) =>
            Current?.Core.Commands.Begin(source, name, detail);

        /// <summary>Publishes on the current runtime's event bus; does nothing without a runtime (unit tests).</summary>
        internal static void Publish<T>(T e) where T : ICrewEvent => Current?.Core.Events.Publish(e);

        // Services that used to live inside windows (architecture step 2). They run with or without windows.
        internal Autopilot Autopilot { get; } = new Autopilot();
        internal DockingOrder Docking { get; } = new DockingOrder();
        internal PutToSeaOrder PutToSea { get; } = new PutToSeaOrder();
        internal SailWatch SailWatch { get; } = new SailWatch();
        internal NavigatorTools NavigatorTools { get; } = new NavigatorTools();
        internal LookoutReport LookoutReport { get; } = new LookoutReport();
        internal LookoutShips LookoutShips { get; } = new LookoutShips();
        /// <summary>What other mods ask the lookout to watch for (Crew API step G).</summary>
        internal ModSightings ModSightings { get; } = new ModSightings();
        internal NavigatorMapService NavigatorMaps { get; } = new NavigatorMapService();
        internal bool IsTornDown { get; private set; }

        internal const string NoWindowsArgument = "-vcNoWindows";
        /// <summary>False when launched with -vcNoWindows: the mod runs with no windows at all.</summary>
        internal bool HasWindows { get; private set; }

        private readonly List<RuntimeSystem> _systems = new List<RuntimeSystem>();
        private float _managerTickTimer;
        private bool _vesselScanRequested;
        private string _lastScannedVesselKey;

        private readonly GameCrewmanRules _crewmanRules = new GameCrewmanRules();
        // The pay facts every line may test (unpaid, pay_outlook...); kept to clear only our own at teardown.
        private readonly System.Func<LineContext> _ambientLineFacts = PayWatch.Ambient;

        internal CrewRuntime()
        {
            Current = this;
            Core = new CrewCore(new UnityGameClock());
            Core.Warning += message => CrewDebugLog.WarnKeyed("Core", message, message);
            Core.Events.Subscribe<CommandRejected>(OnCommandRejected);
            Core.Tasks.Roster = new CrewRosterAdapter();
            // Sail orders and the rescue line take a crewman off other work; everything below waits for one to come free.
            Core.Tasks.PreemptFromPriority = SailWorkTask.PrioritySailWork;
            BuiltInRoles.RegisterAll(Core.Roles);
            Crewman.Rules = _crewmanRules;
            LineContext.Ambient = _ambientLineFacts;

            Host = new GameObject(HostName);
            // Not hidden: hidden objects are invisible to FindObjectOfType, which tools (and other mods) use to find
            // the windows, as they did on BepInEx's manager object.
            Object.DontDestroyOnLoad(Host);

            Host.AddComponent<CrewSoundPlayer>();
            Host.AddComponent<FlotillaPhysics>();
            // Asking a navigator for a chart (and the look hints for it) works with or without windows.
            Host.AddComponent<NavigatorMapDialog>();
            Host.AddComponent<FirstOfficerDestinationDialog>();
            Host.AddComponent<FirstOfficerPoliciesDialog>();
            Host.AddComponent<StewardOrderDialog>();
            Host.AddComponent<StewardPoliciesDialog>();
            Host.AddComponent<QuartermasterSupplyDialog>();
            Host.AddComponent<QuartermasterPoliciesDialog>();
            Host.AddComponent<SupercargoPoliciesDialog>();
            Host.AddComponent<SupercargoTradeDialog>();
            Host.AddComponent<PilotPoliciesDialog>();
            Host.AddComponent<LookoutPoliciesDialog>();
            Host.AddComponent<NavigatorPoliciesDialog>();
            Host.AddComponent<HiringDialog>();
            Host.AddComponent<DispatchDialog>();
            Host.AddComponent<CrewSearchDialog>();
            Host.AddComponent<IslandLogDialog>();
            Host.AddComponent<NameIslandDialog>();
            Host.AddComponent<ScrollCaseNameDialog>();
            Host.AddComponent<BedReservationDialog>();
            Host.AddComponent<ScrambledSeasCharting>();

            // -vcNoWindows: run the mod with no windows at all, to prove nothing depends on them (validation harness).
            HasWindows = !Environment.GetCommandLineArgs().Any(a => string.Equals(a, NoWindowsArgument, StringComparison.OrdinalIgnoreCase));
            if (HasWindows)
            {
                AddWindows();
                UI.WindowLayoutStore.Start();
                Add("WindowLayoutStore.Tick", UI.WindowLayoutStore.Tick);
            }

            // Order matters: the manager's 1 s tick assigns work before the per-frame systems move crew.
            Add("VirtualCrewManager.Tick", TickManager);
            Add("VirtualCrewManager.TrimTick", () => VirtualCrewManager.Instance.TrimTick());
            // Shore leave: who goes ashore, the recall, a boat no longer held; after the tasks' frames, before crew movement.
            Add("ShoreLeave.Tick", ShoreLeave.Tick);
            // The galley's order (brewing, serving): issues and watches steward tasks once a second.
            Add("Galley.Tick", Galley.Tick);
            // The quartermaster buys supplies at a port without being asked (a policy): looks once a second.
            Add("AutoResupply.Tick", AutoResupply.Tick);
            // The supercargo copies the port's prices into the price book: looks once a second.
            Add("TradeDesk.Tick", TradeDesk.Tick);
            Add("TradeErrand.Tick", TradeErrand.Tick);
            Add("LateenTrimPlanner.Tick", LateenTrimPlanner.Tick);
            Add("Autopilot.Tick", Autopilot.Tick);
            // After the autopilot: the pilot's and the Captain's hands on the helm are known for this frame.
            Add("DockingOrder.Tick", Docking.Tick);
            Add("PutToSeaOrder.Tick", PutToSea.Tick);
            Add("SailWatch.Tick", SailWatch.Tick);
            Add("HelmAlarm.Tick", HelmAlarm.Tick);
            Add("Flotilla.Tick", FlotillaService.Tick);
            Add("RemoteCrew.Tick", RemoteCrew.Tick);
            Add("NavigatorTools.Tick", NavigatorTools.Tick);
            Add("LookoutReport.Tick", LookoutReport.Tick);
            Add("LookoutShips.Tick", LookoutShips.Tick);
            Add("ModSightings.Tick", ModSightings.Tick);
            Add("NavigatorMaps.Tick", NavigatorMaps.Tick);
            Add("DockingSketches.Tick", DockingSketches.Tick);
            Add("IslandLandings.Tick", IslandLandings.Tick);
            Add("Coastlines.Tick", Coastlines.Tick);
            Add("CrewDebugObjects.Tick", CrewDebugObjects.Tick, () => DeveloperMode.IsEnabled);
            // Before crew movement: dockhands stepping ashore.
            Add("Dockhands.Tick", Dockhands.Tick);
            // Before crew movement: the rescue line's loop and a Captain holding it move with the ship this frame.
            Add("ManOverboardRescue.Tick", ManOverboardRescue.Tick);
            Add("CrewNavigationCoordinator.Tick", () => CrewNavigationCoordinator.Instance.Tick());
            Add("CargoControllerPortCargoHotkey.Tick", CargoControllerPortCargoHotkey.Tick);
            Add("PlayerWaitingState.Tick", PlayerWaitingState.Tick);
            Add("CargoAreaPainter.Tick", CargoAreaPainter.Tick);
            Add("CargoPackingSolver.Tick", CargoPackingSolver.Tick);
            Add("CargoLoadService.Tick", CargoLoadService.Tick);
            Add("RemoteCargo.Tick", RemoteCargo.Tick);
            Add("CargoLoadPlanner.Tick", CargoLoadPlanner.Tick);
            Add("ShoreNavMesh.Tick", ShoreNavMesh.Tick);
            // Voice samples load in the background and the lines files are read; recruits (and later crew) speak.
            Add("CrewSpeech.Tick", CrewSpeech.Tick);
            Add("PortRecruits.Tick", PortRecruits.Tick);
            // A port's people: after the shore NavMesh they walk on, before the balloons are laid out.
            Add("Citizens.Tick", Citizens.Tick);
            Add("ShoreNavMeshProbe.Tick", ShoreNavMeshProbe.Tick);
            // After crew movement and the recruits, so speech is placed over where bodies are this frame.
            Add("Chatter.Tick", ChatterSystem.Tick);
            Add("CrewNameTags.Tick", CrewNameTags.Tick);
            Add("CrewLookHint.Tick", CrewLookHint.Tick);
            Add("DiagnosticRecorder.Tick", DiagnosticRecorder.Tick);
            Add("FreeMouseMode.Tick", FreeMouseMode.Tick);
            Add("CommandWheel.Tick", UI.CommandWheelController.Tick);
            Add("Hotkeys", TickHotkeys);
            Add("VesselScanner", TickVesselScan);

            AttachApi();
        }

        // The Crew API for other mods (docs/CrewApi.md): live once everything above exists, so a mod's Ready handler
        // can register roles before a save loads.
        private void AttachApi()
        {
            Core.Alerts.Changed += (before, after, change) => VirtualCrewManager.Instance?.OnAlertChanged(before, after, change);
            Core.Tasks.ControlsOf = Api.CrewControls.ControlsOf;
            Core.Controls.Changed += OnControlChanged;
            Core.Operations.FirstOfficerOnDuty = () => VirtualCrewManager.Instance?.FirstOfficerOnDuty ?? false;
            Core.Operations.Speak = OperationLines.Say;
            Core.Operations.Failed = ApiHost.ReportFailure;
            Core.Operations.Log += line => CrewDebugLog.Info(OperationLines.Phase, line);
            ApiHost.HandlerFailed += OnApiHandlerFailed;
            Core.Roles.HireFilterFailed += OnHireFilterFailed;
            var crew = new CrewQueryService(
                () => VirtualCrewManager.Instance?.Crew,
                () => Core.Tasks.Roster,
                c => VirtualCrewManager.Instance != null && VirtualCrewManager.Instance.IsDeckhandCapable(c))
            {
                Speak = OperationLines.SayFor,
            };
            Core.Operations.Crew = crew;
            ApiHost.Attach(Core, crew);
        }

        // A hold taken stops the work it blocks at once, not at the next tick; every change is logged.
        private void OnControlChanged(ControlChanged e)
        {
            CrewDebugLog.Info("Controls", e.ToString() + (e.Reason != null ? ": " + e.Reason : ""));
            if (e.Strength == (int)Api.HoldStrength.Block && (e.How == "taken" || e.How == "renewed"))
            {
                int ended = Core.Tasks.EndBlocked();
                if (ended > 0)
                    CrewDebugLog.Info("Controls", "Stopped " + ended + " piece(s) of work on it.");
            }
        }

        private static void OnApiHandlerFailed(string who, Exception ex) =>
            CrewDebugLog.WarnKeyed("Api", "api:" + who + ":" + ex.GetType().Name,
                "A handler from " + who + " threw (the crew carry on): " + ex);

        private static void OnHireFilterFailed(RoleDefinition role, Exception ex) =>
            CrewDebugLog.WarnKeyed("Api", "hirefilter:" + role.Id,
                "The hire filter of role '" + role.Id + "' (" + role.OwnerModId + ") threw; the role isn't offered: " + ex);

        /// <summary>
        /// A refused order: the Captain's own say why on screen and in the log; automatic ones (standing orders, auto
        /// trim, the first officer), which can be refused every tick, go to the debug log only.
        /// </summary>
        private static void OnCommandRejected(CommandRejected e)
        {
            if (e.Source.Kind != CommandSourceKind.Player)
            {
                CrewDebugLog.Debug("Command", e.ToString());
                return;
            }
            CrewDebugLog.Info("Command", e.ToString());
            if (!string.IsNullOrEmpty(e.Reason))
                NotificationUi.instance?.ShowNotification(char.ToUpperInvariant(e.Reason[0]) + e.Reason.Substring(1));
        }

        private void AddWindows()
        {
            Host.AddComponent<WindowLauncherWindow>();
            Host.AddComponent<DeveloperWindow>();
            Host.AddComponent<VirtualCrewDebugWindow>();
            Host.AddComponent<CrewWindow>();
            Host.AddComponent<SailGroupsWindow>();
            Host.AddComponent<SailGroupMembersWindow>();
            Host.AddComponent<SailsNowWindow>();
            Host.AddComponent<HeavyCargoWindow>();
            Host.AddComponent<WorkRequestsWindow>();
            Host.AddComponent<NavigatorWindow>();
            Host.AddComponent<NavigatorMapWindow>();
            Host.AddComponent<NavigatorShipLogWindow>();
            Host.AddComponent<QuartermasterWindow>();
            Host.AddComponent<SupercargoWindow>();
            Host.AddComponent<StewardWindow>();
            Host.AddComponent<FirstOfficerWindow>();
            Host.AddComponent<StandingOrdersWindow>();
            Host.AddComponent<FirstOfficerDestinationWindow>();
            Host.AddComponent<PilotingWindow>();
            Host.AddComponent<SkullingWindow>();
            Host.AddComponent<CrewRosterWindow>();
            Host.AddComponent<ShipManagementWindow>();
            Host.AddComponent<FlotillaWindow>();
            Host.AddComponent<CrewAppearanceWindow>();
            Host.AddComponent<LookoutWindow>();
            Host.AddComponent<WorkstationCustomizerWindow>();
            Host.AddComponent<DockingChartWindow>();
            Host.AddComponent<FavoriteActionsWindow>();
        }

        private void Add(string name, Action tick, Func<bool> enabled = null)
        {
            _systems.Add(new RuntimeSystem(name, tick, enabled));
        }

        // ------------------------------------------------------------------ update loop

        internal void Update()
        {
            if (IsTornDown)
                return;

            PerformanceInstrumentation.Update();
            PlayClock.Tick();
            using (PerformanceInstrumentation.Measure("Plugin.Update"))
            {
                for (int i = 0; i < _systems.Count; i++)
                {
                    RuntimeSystem system = _systems[i];
                    if (system.Enabled != null && !system.Enabled())
                        continue;

                    long start = Stopwatch.GetTimestamp();
                    using (PerformanceInstrumentation.Measure(system.Name))
                        system.Tick();
                    system.Record(Stopwatch.GetTimestamp() - start);
                }
            }
        }

        private void TickManager()
        {
            _managerTickTimer += Time.deltaTime;
            if (_managerTickTimer < ManagerTickInterval)
                return;
            _managerTickTimer -= ManagerTickInterval;
            VirtualCrewManager.Instance.Tick();
        }

        private void TickHotkeys()
        {
            bool typing = TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys;
            if (!typing && Plugin.ResetWindowPositions.Value.IsDown())
                ResetAllWindowPositions();

            CrewReport.Tick();
            BlueprintWatcher.Tick();
            if (!typing && Plugin.PanicAllHands.Value.IsDown())
                VirtualCrewManager.Instance.ActivatePanic();

            // Favorite actions' hotkeys (moved out of FavoriteActionsWindow, so they work without the window).
            var favorites = Window<FavoriteActionsWindow>();
            if ((favorites == null || !favorites.IsCapturingHotkey) && !TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys)
            {
                if (CrewKeys.Down(Plugin.ToggleStandingOrdersKey.Value))
                    FirstOfficerPoliciesDialog.ToggleStandingOrdersByKey();

                var mgr = VirtualCrewManager.Instance;
                var actions = mgr.FavoriteActions;
                List<FavoriteAction> pressed = null; // invoking can change the list, so collect first
                for (int i = 0; i < actions.Count; i++)
                {
                    var action = actions[i];
                    if (action.Key != KeyCode.None && Input.GetKeyDown(action.Key))
                        (pressed ?? (pressed = new List<FavoriteAction>())).Add(action);
                }
                if (pressed != null)
                    foreach (var action in pressed)
                        mgr.InvokeFavoriteAction(action);
            }
        }

        // ------------------------------------------------------------------ vessel scan

        internal bool IsVesselScanPending => _vesselScanRequested;

        /// <summary>Scans run by this generation; a scan replaces every sail object even when the count stays.</summary>
        internal int VesselScanCount { get; private set; }

        internal void RequestVesselScan() => _vesselScanRequested = true;

        internal void RequestEmbarkedVesselScan()
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.PlayerEmbarked || !context.WorldBoat)
                return;

            string vesselKey = VesselIdentity.KeyFor(context.TopBoat);
            if (!string.IsNullOrEmpty(vesselKey) && vesselKey != _lastScannedVesselKey)
                _vesselScanRequested = true;
        }

        // The game has several ways aboard (only one is patched) and a mod's boat may use its own, so once a second
        // the active vessel is checked too: boarding another of the player's vessels rescans and changes who is aboard.
        // So does being given one ashore, by a load (VesselIdentity.Remembered). The game switches ships off beyond 10 km,
        // and nothing would be found on one of those: she is scanned once she is back.
        private float _nextVesselPoll;
        private string _lastPolledVesselKey;

        private void PollActiveVessel()
        {
            if (Time.unscaledTime < _nextVesselPoll)
                return;
            _nextVesselPoll = Time.unscaledTime + 1f;
            if (!CrewBoatContextResolver.TryGetActiveVessel(out var topBoat, out var worldBoat, out bool embarked)
                || (!embarked && !worldBoat.gameObject.activeInHierarchy))
                return;
            string key = VesselIdentity.KeyFor(topBoat);
            if (string.IsNullOrEmpty(key) || key == _lastPolledVesselKey)
                return;
            _lastPolledVesselKey = key;
            if (key != _lastScannedVesselKey)
                _vesselScanRequested = true;
        }

        // A shipyard visit replaces sails (and can add or remove them), so the sail map is stale on the way out: hold
        // scans while the boat is in the yard and rescan once it has left, as Force Rescan would (ShipyardPatches).
        private const float ShipyardExitScanDelay = 1f;
        private float _shipyardExitScanAt = -1f;

        internal void OnShipyardEntered() => _shipyardExitScanAt = -1f;

        internal void OnShipyardLeft() => _shipyardExitScanAt = Time.unscaledTime + ShipyardExitScanDelay;

        private void TickVesselScan()
        {
            if (GameState.currentShipyard != null)
                return;
            if (_shipyardExitScanAt >= 0f && Time.unscaledTime >= _shipyardExitScanAt)
            {
                _shipyardExitScanAt = -1f;
                CrewDebugLog.Debug("VesselScan", "Left the shipyard: rescanning the vessel");
                _vesselScanRequested = true;
            }

            PollActiveVessel();
            bool rigChanged = RigWatch.NeedsScan();
            if (!_vesselScanRequested && !rigChanged)
                return;
            _vesselScanRequested = false;
            VesselScanCount++;
            string key = VesselScanner.Scan();
            if (key != null)
                _lastScannedVesselKey = key;
            if (rigChanged)
                VirtualCrewManager.Instance.ReissueMissedStandingOrders();
        }

        // ------------------------------------------------------------------ windows

        internal T Window<T>() where T : Component => Host ? Host.GetComponent<T>() : null;

        internal IEnumerable<IWindowPosition> WindowPositions =>
            Host ? Host.GetComponents<IWindowPosition>() : Enumerable.Empty<IWindowPosition>();

        internal void ResetAllWindowPositions()
        {
            foreach (var window in WindowPositions)
            {
                var position = window.GetDefaultPosition();
                if (position == null || position.Length < 2)
                    continue;

                window.SetPosition(position[0], position[1], position.Length >= 3 ? position[2] : 0f,
                    position.Length >= 4 ? position[3] : 0f);
            }
        }

        // ------------------------------------------------------------------ teardown

        /// <summary>
        /// Leaves the game as if this generation of the mod had never run its update loop again: settles crew
        /// work that holds player items, restores time and the cursor, stops background work, and destroys every
        /// GameObject and component the mod created. Harmony patches are removed by Plugin.Teardown.
        /// State in static fields is left as it is: nothing of this generation runs afterwards.
        /// </summary>
        internal List<string> Teardown()
        {
            var report = new List<string>();
            if (IsTornDown)
                return report;
            IsTornDown = true;

            Step(report, "settle carried cargo and steward hand-offs", () => VirtualCrewManager.Instance.SettleHaulSellRequestsForSave());
            Step(report, "end galley work (kettle and firewood put back, mug copy removed)", Galley.Shutdown);
            Step(report, "release frozen cargo", FrozenCargo.ReleaseAll);
            Step(report, "stop loading and selling aboard the Captain's other ships", RemoteCargo.StopAll);
            Step(report, "end player waiting (time scale)", PlayerWaitingState.ForceEnd);
            Step(report, "stow the man-overboard line", () => ManOverboardRescue.Abort("teardown"));
            Step(report, "end kedging (the anchor back at the bow if it was being carried)", () => KedgeOperation.Current?.Abort("teardown"));
            Step(report, "free mouse off", FreeMouseMode.Disable);
            Step(report, "restore the game's rudder spring", Autopilot.RestoreRudderSpring);
            Step(report, "close the command wheel", UI.CommandWheelController.Shutdown);
            Step(report, "stop buying by the trade plan", TradeErrand.Clear);
            Step(report, "end shore leave", ShoreLeave.Shutdown);
            Step(report, "keep the window layout", UI.WindowLayoutStore.Flush);
            Step(report, "stop diagnostic session", DiagnosticRecorder.Shutdown);
            Step(report, "take this copy's blueprints out of the reports", ReportBuffers.Blueprints.Clear);
            Step(report, "stop lateen trim planning (restores nothing: sandboxes end within a frame)", LateenTrimPlanner.Clear);
            Step(report, "stop profiling session", PerformanceInstrumentation.StopSession);
            Step(report, "leave the wheels and winches of the Captain's other ships", () => { FlotillaService.Reset(); RemoteWinches.Clear(); });
            Step(report, "send dockhands home", () => Dockhands.DismissAll("the mod is stopping"));
            Step(report, "release crew movement (proxy boat, NavMesh)", () => CrewNavigationCoordinator.Instance.Shutdown());
            Step(report, "remove crew waiting at the port trader", PortRecruits.Shutdown);
            Step(report, "send the port's citizens home", Citizens.Shutdown);
            Step(report, "stop crew chatter (speakers, bubbles, subscriptions)", ChatterSystem.Shutdown);
            Step(report, "remove crew name tags", CrewNameTags.Shutdown);
            Step(report, "remove crew look hint", CrewLookHint.Shutdown);
            Step(report, "stop crew speech (voice samples, lines)", CrewSpeech.Shutdown);
            Step(report, "take the Crew API offline (mods' subscriptions dropped)", () =>
            {
                ApiHost.Detach();
                ApiHost.HandlerFailed -= OnApiHandlerFailed;
            });
            Step(report, "stop the pause-aware clock", PlayClock.Shutdown);
            Step(report, "release navigator map faces", () => { NavigatorMaps.Shutdown(); Coastlines.Shutdown(); });

            int destroyed = 0;
            Step(report, "destroy mod objects", () => destroyed = DestroyModObjects());
            report.Add("destroyed " + destroyed + " objects/components");

            Host = null;
            if (Current == this)
                Current = null;
            // Only our own: after a hot reload the next generation may already have set its rules.
            if (ReferenceEquals(Crewman.Rules, _crewmanRules))
                Crewman.Rules = null;
            if (ReferenceEquals(LineContext.Ambient, _ambientLineFacts))
                LineContext.Ambient = null;
            return report;
        }

        private static void Step(List<string> report, string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                report.Add(what + " failed: " + e.Message);
                CrewDebugLog.Error("Teardown", what + " failed: " + e);
            }
        }

        /// <summary>
        /// Every GameObject the mod creates is named VC_ (crew bodies, proxy boats, markers, overlays, the Deck
        /// Orders canvas, the runtime host), and the mod's own components can also sit on game objects. Destroy
        /// both kinds, in loaded scenes and DontDestroyOnLoad.
        /// </summary>
        private int DestroyModObjects()
        {
            int count = 0;
            var modAssembly = typeof(CrewRuntime).Assembly;

            foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (!go || !IsSceneObject(go) || !go.name.StartsWith("VC_", StringComparison.Ordinal))
                    continue;
                // Destroying a VC_ parent takes its VC_ children with it.
                Transform parent = go.transform.parent;
                if (parent && parent.name.StartsWith("VC_", StringComparison.Ordinal))
                    continue;
                Object.Destroy(go);
                count++;
            }

            foreach (var behaviour in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (!behaviour || behaviour.GetType().Assembly != modAssembly || !IsSceneObject(behaviour.gameObject))
                    continue;
                if (behaviour is Plugin)
                    continue; // Plugin.Teardown destroys itself last
                Object.Destroy(behaviour);
                count++;
            }

            if (Host)
            {
                Object.Destroy(Host);
                count++;
            }
            return count;
        }

        private static bool IsSceneObject(GameObject go)
        {
            // FindObjectsOfTypeAll also returns prefabs and other assets; those have no valid scene.
            return go.scene.IsValid();
        }
    }

    /// <summary>One per-frame system and its running cost.</summary>
    internal sealed class RuntimeSystem
    {
        internal readonly string Name;
        internal readonly Action Tick;
        internal readonly Func<bool> Enabled;

        internal long Calls { get; private set; }
        internal long TotalTicks { get; private set; }
        internal double LastMs { get; private set; }
        internal double MaxMs { get; private set; }
        internal double MeanMs => Calls > 0 ? TotalTicks * 1000.0 / Stopwatch.Frequency / Calls : 0;

        internal RuntimeSystem(string name, Action tick, Func<bool> enabled)
        {
            Name = name;
            Tick = tick;
            Enabled = enabled;
        }

        internal void Record(long ticks)
        {
            Calls++;
            TotalTicks += ticks;
            LastMs = ticks * 1000.0 / Stopwatch.Frequency;
            if (LastMs > MaxMs)
                MaxMs = LastMs;
        }

        internal void ResetTimings()
        {
            Calls = 0;
            TotalTicks = 0;
            LastMs = 0;
            MaxMs = 0;
        }
    }
}
