using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // Shown while Developer Mode is on.
    public sealed class VirtualCrewDebugWindow : KitWindow
    {
        public override string WindowKey => "VirtualCrewDebugWindow";
        protected override string Title => "Virtual Crew Debug";
        protected override Rect DefaultRect => new Rect(20, 660, 360, 170);
        protected override float RefreshSeconds => 0.5f;

        private KitLabel _probeResult;
        private bool _developerMode;

        // Opens when Developer Mode turns on and closes when it turns off; the close box hides it until then.
        protected override void Update()
        {
            bool developer = DeveloperMode.IsEnabled;
            if (developer != _developerMode)
            {
                _developerMode = developer;
                SetVisible(developer);
            }
            base.Update();
        }

        protected override void Build(KitPanel body)
        {
            body.Space(4);

            body.Button("Run API Probe", () => CrewApiProbe.Run());
            _probeResult = body.Label("");

            body.Space(6);
            body.Label("Setup");
            body.Button("Dump Boat Context", () => CrewBoatContextResolver.ResolveAndLog());
            body.Button("Setup Proxy Agent", () => CrewDebugObjects.SetupProxyAgent());
            body.Button("Setup Synced Visual Agent", () => CrewDebugObjects.SetupSyncedAgent());

            body.Space(6);
            body.Label("Stations");
            body.Button("Scan Workstations", () => CrewDebugObjects.ScanWorkstations());
            body.Button("Select Next Station", () => CrewDebugObjects.SelectNextStation());
            body.Button("Assign Crew To Station", () => CrewDebugObjects.AssignCrewToSelectedStation());
            body.Button("Show Station Markers", () => CrewDebugObjects.ShowStationMarkers());

            body.Space(6);
            body.Label("Mooring");
            body.Button("Dump Mooring Scan", () => MooringDebugVisualizer.DumpScan());
            body.Button("Show Mooring Side Markers", () => MooringDebugVisualizer.ShowMarkers());
            body.Button("Clear Mooring Markers", () => MooringDebugVisualizer.ClearMarkers());

            body.Space(6);
            body.Label("Diagnostics");
            body.Button("Dump Stations", () => CrewDebugObjects.DumpStations());
            body.Button("Dump Runtime Nav At Player", () => CrewNavigationCoordinator.Instance.DumpNavDiagnosticsAtPlayer());
            body.Button("Show Runtime Nav Markers At Player", () => CrewNavigationCoordinator.Instance.ShowNavDiagnosticsAtPlayer());
            body.Button("Clear Runtime Nav Markers", () => CrewNavigationCoordinator.Instance.ClearNavDiagnostics());
            body.Button("Dump Agent State", () => CrewDebugObjects.DumpLogicAgentState());
            body.Button("Dump Task State", () => CrewDebugObjects.DumpStationTaskState());
            body.Button("Cancel Current Task", () => CrewDebugObjects.CancelCurrentStationTask());
            body.Button("Pause/Resume Sync", () => CrewDebugObjects.ToggleVisualSyncPause());
            body.Button("Clear Test Objects", () => CrewDebugObjects.Clear());
        }

        protected override void Refresh()
        {
            var result = CrewApiProbe.LastResult;
            _probeResult.Set(result == null ? "Phase 0 probe has not run yet." : result.Summary);
        }
    }
}
