using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The First Officer's docking charts (docs/DockingChart.md): sheets like the navigators' charts, on which they sketch the way
    /// in or out they have ordered. Whenever that changes, they walk over to every docking chart set out aboard and draw it anew.
    /// </summary>
    internal static class DockingSketches
    {
        private const string Phase = "DockingChart";
        /// <summary>After a drawing that came to nothing (the chart was moved, or can't be got at), they try again this much later.</summary>
        private const float RetrySeconds = 10f;

        /// <summary>The way ordered now; null when none is.</summary>
        internal static DockingSketch Latest { get; private set; }
        private static float _next;

        /// <summary>A way in or out has been ordered. One that only goes on with the last isn't drawn again.</summary>
        internal static void Ordered(DockingSketch sketch, string islandKey)
        {
            if (sketch == null) return;
            sketch.islandKey = islandKey;
            if (Latest != null && Latest.SameWayAs(sketch)) return;
            var island = DockingSurvey.FindIsland(islandKey);
            sketch.islandName = island != null ? IslandNaming.DisplayName(island) : null;
            Latest = sketch;
            _next = 0f;
            CrewDebugLog.Debug(Phase, "A new way " + (sketch.outward ? "out of " : "in to ") + sketch.islandName + ": " + sketch.coast.Count + " pieces of shore, "
                + (sketch.coast.Sum(c => c.Length) + sketch.route.Length) / 2 + " points.");
        }

        /// <summary>The order is over. What has been drawn stays until the next; a drawing under way is finished.</summary>
        internal static void Over() => Latest = null;

        internal static void Tick()
        {
            if (Latest == null || Time.time < _next) return;
            _next = Time.time + 1f;
            var board = VirtualCrewManager.Instance?.Tasks;
            var service = NavigatorMapService.Instance;
            if (board == null || service == null) return;
            foreach (var chart in service.Items.ToList())
            {
                if (!NavigatorMapRules.IsDockingChart(chart.Record) || !chart.IsOnDisplay || chart.Record.docking == Latest || TaskFor(chart) != null) continue;
                board.Submit(new DockingChartTask(chart), CommandSource.Crew("First Officer"));
            }
        }

        internal static DockingChartTask TaskFor(NavigatorMapItem chart) =>
            VirtualCrewManager.Instance?.Tasks?.OfType<DockingChartTask>().FirstOrDefault(t => t.Chart == chart);

        internal static void Failed() => _next = Time.time + RetrySeconds;

        /// <summary>A docking chart for the Captain to set out: with the way ordered now, or blank until there is one.</summary>
        internal static NavigatorMapItem GiveToPlayer(Crewman officer, NavigatorMapPaper paper) =>
            NavigatorMapService.Instance?.CreateMapForPlayer(new NavigatorMapSaveData
            {
                settings = new NavigatorMapSettings { kind = NavigatorMapKind.Docking, paper = paper, islands = false, coastlines = false, track = false, keepCurrent = false,
                    speculative = false, grid = NavigatorMapGrid.None },
                docking = Latest,
            }, officer);

        internal static bool IsDockingChart(NavigatorMapItem map) => map && NavigatorMapRules.IsDockingChart(map.Record);
    }
}
