using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>An island the First Officer can be sent to, and what its position rests on.</summary>
    internal sealed class ChartDestination
    {
        public ChartIsland Island;
        /// <summary>The island whose region it is listed under (<see cref="ScrambledSeasCharting.WatersKey"/>).</summary>
        public string RegionKey;
        /// <summary>Known only to a zone, whose middle this is; <see cref="ChartIsland.TrustDegrees"/> is how far it reaches.</summary>
        public bool Zone;
    }

    /// <summary>
    /// The First Officer's destinations: the islands in the navigators' log (plotted, or given by the world map), and those
    /// the chart solver has down to a single zone (its middle), which do not go into the log.
    /// </summary>
    internal static class ChartDestinations
    {
        private static ScrambledSeasCharting.PencilLayer _layer;
        private static List<ChartDestination> _zones = new List<ChartDestination>();

        /// <summary>By name. The same objects each time until something changes.</summary>
        internal static List<ChartDestination> All(NavigatorLog log)
        {
            var layer = ScrambledSeasCharting.DestinationLayer();
            if (!ReferenceEquals(_layer, layer))
            {
                _layer = layer;
                _zones = layer == null ? new List<ChartDestination>() : layer.Zones.Select(kv =>
                {
                    double mpd = BoardLedger.ChartMilesPerDegree;
                    return MakeZone(BoardLedger.IslandOf(kv.Key), ScrambledSeasCharting.WatersKey(kv.Key),
                        layer.LogNames.TryGetValue(kv.Key, out var n) && !string.IsNullOrEmpty(n) ? n : "???",
                        (float)(layer.Lat0 + kv.Value.Y / mpd), (float)(layer.Lon0 + kv.Value.X / mpd), (float)(kv.Value.Radius / mpd));
                }).ToList();
            }

            // A place in the log is surer than a zone.
            var result = IslandNaming.Destinations(log).Select(i => new ChartDestination { Island = i, RegionKey = i.Key }).ToList();
            var have = new HashSet<string>(result.Select(d => d.Island.Key));
            foreach (var z in _zones)
                if (!IslandNames.IsScatteredLand(z.Island.Key) && have.Add(z.Island.Key)) result.Add(z);
            return result.OrderBy(d => d.Island.DisplayName).ToList();
        }

        private static ChartDestination MakeZone(string key, string regionKey, string name, float latitude, float longitude, float error)
        {
            var island = new ChartIsland(key) { Name = name };
            island.Add(new IslandSight { HasLatitude = true, Latitude = latitude, HasLongitude = true, Longitude = longitude, ErrorDegrees = error });
            return new ChartDestination { Island = island, RegionKey = regionKey, Zone = true };
        }
    }
}
