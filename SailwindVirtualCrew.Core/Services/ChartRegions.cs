using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>The regions the First Officer's Set Destination asks about, in the order they are offered.</summary>
    public enum ChartRegion { AlAnkh, Aestrin, Emerald, Lagoon, Distant }

    /// <summary>
    /// Which region a charted island belongs to. A port island goes by its port's local map (the lagoon has its own,
    /// though its ports trade as Emerald); a port on no local map (Happy Bay, Chronos, Oasis, Mirage Mountain,
    /// Saffron Island) is in the Distant Lands, whatever region it trades as. Without a local map, the port region;
    /// any other island by the region token in its working name
    /// (<see cref="IslandNames.Parse(string, out string, out int)"/>). Anything else is the Distant Lands.
    /// </summary>
    public static class ChartRegions
    {
        public static readonly ChartRegion[] Ordered =
            { ChartRegion.AlAnkh, ChartRegion.Aestrin, ChartRegion.Emerald, ChartRegion.Lagoon, ChartRegion.Distant };

        public static string Name(ChartRegion region)
        {
            switch (region)
            {
                case ChartRegion.AlAnkh: return "Al'Ankh";
                case ChartRegion.Aestrin: return "Aestrin";
                case ChartRegion.Emerald: return "Emerald Archipelago";
                case ChartRegion.Lagoon: return "Fire Fish Lagoon";
                default: return "Distant Lands";
            }
        }

        /// <param name="localMap">The port's LocalMap (alankh, emerald, medi, lagoon, none), or null for no port.</param>
        /// <param name="portRegion">The port's PortRegion (alankh, emerald, medi, none), or null for no port.</param>
        /// <param name="nameToken">The working name's region token (A, E, M, Lagoon), or null.</param>
        public static ChartRegion Classify(string localMap, string portRegion, string nameToken)
        {
            if (TryGame(localMap, out var region))
                return region;
            if (string.Equals(localMap, "none", StringComparison.OrdinalIgnoreCase))
                return ChartRegion.Distant;
            if (TryGame(portRegion, out region))
                return region;
            switch (nameToken)
            {
                case "A": return ChartRegion.AlAnkh;
                case "E": return ChartRegion.Emerald;
                case "M": return ChartRegion.Aestrin;
                case "Lagoon": return ChartRegion.Lagoon;
                default: return ChartRegion.Distant;
            }
        }

        private static bool TryGame(string name, out ChartRegion region)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "alankh": region = ChartRegion.AlAnkh; return true;
                case "medi": region = ChartRegion.Aestrin; return true;
                case "emerald": region = ChartRegion.Emerald; return true;
                case "lagoon": region = ChartRegion.Lagoon; return true;
                default: region = ChartRegion.Distant; return false;
            }
        }

        /// <summary>The regions that have at least one of <paramref name="items"/>, in <see cref="Ordered"/> order.</summary>
        public static List<ChartRegion> Present<T>(IEnumerable<T> items, Func<T, ChartRegion> regionOf)
        {
            var seen = new HashSet<ChartRegion>();
            foreach (var item in items)
                seen.Add(regionOf(item));
            var list = new List<ChartRegion>();
            foreach (var r in Ordered)
                if (seen.Contains(r))
                    list.Add(r);
            return list;
        }
    }
}
