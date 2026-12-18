using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the posted lookout is calling: the nearest islands, whether anything is in focus, and the land sighted
    /// (named when the lookout can identify it, which is also when the name is remembered). Moved out of
    /// LookoutWindow.OnGUI (architecture step 2), where islands were only identified while the window was open;
    /// ticked by CrewRuntime, twice a second, whether or not any window exists.
    /// </summary>
    internal sealed class LookoutReport
    {
        internal static LookoutReport Instance => CrewRuntime.Current?.LookoutReport;

        internal const string ScanningText = "Scanning the horizon";
        private const float UpdateIntervalSeconds = 0.5f;
        private const int TrackedIslands = 8;

        private static readonly string[] CompassPoints =
        {
            "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE",
            "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"
        };

        /// <summary>The report line, e.g. "Land Sighted: Gold Rock City (NE)".</summary>
        internal string Text { get; private set; } = ScanningText;
        internal IslandHorizon ReportedIsland { get; private set; }
        /// <summary>The nearest islands to the observer, nearest first.</summary>
        internal IReadOnlyList<(IslandHorizon island, float dist)> Nearest => _nearest;
        internal float SpyglassZoom { get; private set; } = 1f;
        internal bool HasIslands => _nearest.Count > 0;

        private List<(IslandHorizon island, float dist)> _nearest = new List<(IslandHorizon island, float dist)>();
        private float _nextUpdate;

        internal void Tick()
        {
            if (Time.time < _nextUpdate)
                return;
            _nextUpdate = Time.time + UpdateIntervalSeconds;
            Refresh();
        }

        /// <summary>Recomputes the report now (the window calls this when it opens so it never shows a stale line).</summary>
        internal void Refresh()
        {
            var manager = VirtualCrewManager.Instance;
            var lookout = manager.Lookout;
            ReportedIsland = null;
            Text = ScanningText;
            if (lookout == null)
            {
                _nearest.Clear();
                return;
            }

            SpyglassZoom = manager.GetLookoutSpyglassZoom();
            var tracker = IslandDistanceTracker.instance;
            if (tracker == null || tracker.islands == null || tracker.islands.Count == 0)
            {
                _nearest.Clear();
                return;
            }

            Vector3 playerPos = GetPlayerPosition();
            Vector3 observerPos = GetObservationEyePosition(lookout);
            _nearest = tracker.islands
                .Where(i => i != null)
                .Select(i => (island: i, dist: Vector3.Distance(ScatteredLand.PositionOf(i, observerPos), observerPos)))
                .OrderBy(x => x.dist)
                .Take(TrackedIslands)
                .ToList();

            bool hasAnyCertainty = false;
            foreach (var (island, _) in _nearest)
            {
                bool ignored = manager.IsLookoutIgnored(island);
                float certainty = manager.GetLookoutCertainty(island);
                if (!ignored && certainty > 0f)
                    hasAnyCertainty = true;

                if (ignored || certainty < 1f)
                    continue;

                string bearing = GetBearing(playerPos, ScatteredLand.PositionOf(island, playerPos));
                if (LookoutIslandKnowledge.TryIdentifyIsland(island, observerPos, lookout, SpyglassZoom, out string islandName, out _))
                {
                    manager.RememberLookoutIslandName(island, islandName);
                    Text = $"Land Sighted: {islandName} ({bearing})";
                }
                else if (manager.TryGetRememberedLookoutIslandName(island, out islandName))
                {
                    Text = $"Land Sighted: {islandName} ({bearing})";
                }
                else
                {
                    Text = $"Land Sighted: {bearing}";
                }
                ReportedIsland = island;
                break;
            }

            if (ReportedIsland == null && hasAnyCertainty)
                Text = "Focusing on something.";
        }

        // ------------------------------------------------------------------ geometry shared with the window

        internal static string GetBearing(Vector3 from, Vector3 to)
        {
            Vector3 dir = to - from;
            float bearing = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            if (bearing < 0f) bearing += 360f;
            int index = Mathf.RoundToInt(bearing / 22.5f) % 16;
            return CompassPoints[index];
        }

        internal static Vector3 GetPlayerPosition()
        {
            if (Refs.observerMirror != null) return Refs.observerMirror.transform.position;
            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (worldBoat != null) return worldBoat.transform.position;
            return Vector3.zero;
        }

        internal static Vector3 GetObservationEyePosition(Crewman lookout)
        {
            return CrewNavigationCoordinator.Instance.TryGetLookoutEyeWorldPosition(lookout, out var eyeWorld)
                ? eyeWorld
                : GetPlayerEyePosition();
        }

        internal static Vector3 GetPlayerEyePosition()
        {
            if (Refs.ovrCameraRig != null) return Refs.ovrCameraRig.position;
            if (Refs.observerMirror != null) return Refs.observerMirror.transform.position + Vector3.up * 1.7f;
            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (worldBoat != null) return worldBoat.transform.position + Vector3.up * 2f;
            return Vector3.up * 2f;
        }
    }
}
