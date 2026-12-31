using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The game's own charts the Captain has aboard or carries, and where they put islands (<see cref="PrintedCharts"/>).
    /// The world map, once had, is never forgotten (<see cref="NavigatorLog.WorldMapSeen"/>); the regional maps count only
    /// while at hand. Nothing while Scrambled Seas has moved the islands: the charts still show the old map.
    /// </summary>
    internal static class ChartsAboard
    {
        internal sealed class Place
        {
            public string Key, Name;
            public float Latitude, Longitude;
            /// <summary>Named on the world map: exactly there. Else within <see cref="PrintedCharts.ZoneDegrees"/>.</summary>
            public bool Exact;
        }

        private static readonly List<Place> _places = new List<Place>();
        private static string _signature = "";

        internal static IReadOnlyList<Place> Places => _places;
        /// <summary>Changes whenever <see cref="Places"/> does.</summary>
        internal static int Revision { get; private set; }

        internal static bool Has(string key) => key != null && _places.Any(p => p.Key == key);

        /// <summary>Looks over the charts aboard again (every couple of seconds).</summary>
        internal static void Check()
        {
            // While a game loads, neither the charts nor the islands are all there: keep what we have.
            if (GameState.playing && GameState.currentlyLoading) return;
            var charts = new HashSet<int>();
            var log = VirtualCrewManager.Instance?.NavigatorLog;
            if (GameState.playing && !ScrambledSeasCharting.MapScrambled)
                foreach (var map in LocatorUtils.OwnedOnCurrentVessel<ShipItemFoldable>())
                {
                    // Navigators' charts are drawn on the same item as the world map.
                    var saveable = map.GetComponent<SaveablePrefab>();
                    if (map.sold && saveable && !NavigatorMapService.MapOf(map)
                        && NavigatorMapService.Instance?.RecordFor(saveable.instanceId) == null)
                        charts.Add(saveable.prefabIndex);
                }
            if (log != null && GameState.playing && !ScrambledSeasCharting.MapScrambled)
            {
                if (charts.Contains(PrintedCharts.WorldMap)) log.WorldMapSeen = true;
                else if (log.WorldMapSeen) charts.Add(PrintedCharts.WorldMap);
            }

            var islands = IslandDistanceTracker.instance != null ? IslandDistanceTracker.instance.islands : null;
            var found = new List<KeyValuePair<PrintedIsland, IslandHorizon>>();
            if (islands != null && FloatingOriginManager.instance != null)
                foreach (var printed in PrintedCharts.Places(charts))
                {
                    var island = islands.FirstOrDefault(i => i != null && i.islandIndex == printed.Index);
                    if (island != null) found.Add(new KeyValuePair<PrintedIsland, IslandHorizon>(printed, island));
                }
            string signature = string.Join(",", found.Select(f => f.Key.Index + (f.Key.Exact ? "!" : "")).ToArray());
            if (signature != _signature) Take(found, signature);
            // Every time: a load has cleared the log and brought other charts.
            if (log == null || !GameState.playing) return;
            log.SetExact(_places.Where(p => p.Exact)
                .Select(p => new ExactPlace { Key = p.Key, Name = p.Name, Latitude = p.Latitude, Longitude = p.Longitude }).ToList());
            NavigatorMapService.Instance?.CorrectExactIslands();
        }

        private static void Take(List<KeyValuePair<PrintedIsland, IslandHorizon>> found, string signature)
        {
            _signature = signature;
            _places.Clear();
            foreach (var f in found)
            {
                // As the navigator's own chart has it: at the port, else the island's middle.
                Transform at = IslandNaming.TryGetPort(f.Value, out var port) ? port.transform
                    : f.Value.overrideCenter ? f.Value.overrideCenter : f.Value.transform;
                Vector3 globe = FloatingOriginManager.instance.GetGlobeCoords(at);
                _places.Add(new Place { Key = LookoutVisibility.GetIslandKey(f.Value), Name = f.Key.Name, Latitude = globe.z, Longitude = globe.x, Exact = f.Key.Exact });
            }
            Revision++;
            CrewDebugLog.Info("PrintedCharts", "Charts aboard give " + _places.Count(p => p.Exact) + " islands exactly and "
                + _places.Count(p => !p.Exact) + " roughly.");
        }
    }
}
