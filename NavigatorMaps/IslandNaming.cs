using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What an island is called and whether it is a port or a regional capital (docs/NavigatorMaps.md 5.5, 5.6).
    /// Port islands go by their port's name. The rest are nameless until the Captain sets foot on one: then a game
    /// island goes by the name in its working GameObject name ("island 5 A (clear mind)" is Clear Mind), and a Terra
    /// Incognita island by the name the Captain gave it, else its type ("Atoll"). Major ports are the game's hub
    /// ports unless the NavigatorMaps.MajorPorts config lists others.
    /// </summary>
    internal static class IslandNaming
    {
        internal static bool TryGetPort(IslandHorizon island, out Port port)
        {
            port = null;
            if (island == null || island.economy == null || Port.ports == null)
                return false;
            foreach (var p in Port.ports)
                if (p != null && p.island == island.economy)
                {
                    port = p;
                    return true;
                }
            return false;
        }

        /// <summary>
        /// What the island is called: a port island by its port's name, always (the boards and charts name ports).
        /// Any other island only once the Captain has set foot on it: a Terra Incognita island by the name the Captain
        /// gave it, else its type ("Atoll"); a game island by its working name ("Clear Mind"). Else null.
        /// </summary>
        internal static string NameOf(IslandHorizon island)
        {
            if (island == null)
                return null;
            if (TryGetPortName(island, out string portName))
                return portName;
            return HasLanded(island) ? LandedName(island) : null;
        }

        /// <summary>A name to show for an island in lists and messages: never empty, never the working name.</summary>
        internal static string DisplayName(IslandHorizon island)
        {
            string name = NameOf(island);
            if (!string.IsNullOrEmpty(name))
                return name;
            return island != null && island.islandIndex > 0 ? "Island #" + island.islandIndex : "Unknown Island";
        }

        private static bool TryGetPortName(IslandHorizon island, out string portName)
        {
            portName = TryGetPort(island, out var port) ? port.GetPortName() : null;
            return !string.IsNullOrEmpty(portName);
        }

        // The name a portless island goes by once landed on.
        private static string LandedName(IslandHorizon island)
        {
            string working = island.gameObject != null ? island.gameObject.name : null;
            string type = IslandNames.TerraIncognitaType(working);
            if (type == null)
                return IslandNames.Parse(working);
            var log = VirtualCrewManager.Instance?.NavigatorLog;
            return log != null && log.TryGetGivenName(LookoutVisibility.GetIslandKey(island), out string given) ? given : type;
        }

        internal static bool IsTerraIncognita(IslandHorizon island) =>
            island != null && island.gameObject != null && IslandNames.IsTerraIncognita(island.gameObject.name);

        /// <summary>The Captain has set foot on the island (<see cref="IslandLandings"/>).</summary>
        internal static bool HasLanded(IslandHorizon island) =>
            island != null && VirtualCrewManager.Instance != null
            && VirtualCrewManager.Instance.NavigatorLog.HasLanded(LookoutVisibility.GetIslandKey(island));

        /// <summary>A Terra Incognita island the Captain has landed on and not yet named: the navigator may record a name.</summary>
        internal static bool AwaitsName(IslandHorizon island) =>
            IsTerraIncognita(island) && HasLanded(island)
            && !VirtualCrewManager.Instance.NavigatorLog.TryGetGivenName(LookoutVisibility.GetIslandKey(island), out _);

        /// <summary>Every island awaiting a name (<see cref="AwaitsName"/>).</summary>
        internal static List<IslandHorizon> AwaitingNames()
        {
            var tracker = IslandDistanceTracker.instance;
            if (tracker == null || tracker.islands == null || VirtualCrewManager.Instance == null)
                return new List<IslandHorizon>();
            return tracker.islands.Where(AwaitsName).ToList();
        }

        /// <summary>The charted islands the pilot can be sent to: not scattered land, whose centre is water among reefs.</summary>
        internal static List<ChartIsland> Destinations(NavigatorLog log) =>
            log.PlottedIslands().Where(i => !IslandNames.IsScatteredLand(i.Key)).ToList();

        internal static bool IsPort(IslandHorizon island) => TryGetPort(island, out _);

        internal static bool IsMajorPort(IslandHorizon island)
        {
            if (!TryGetPort(island, out var port))
                return false;
            var configured = ConfiguredMajorPorts();
            if (configured.Count > 0)
                return configured.Contains(port.GetPortName());
            return port.hubPort;
        }

        private static string _majorPortsSource;
        private static HashSet<string> _majorPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static HashSet<string> ConfiguredMajorPorts()
        {
            string source = Plugin.NavigatorMajorPorts?.Value ?? "";
            if (source != _majorPortsSource)
            {
                _majorPortsSource = source;
                _majorPorts = new HashSet<string>(
                    source.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0),
                    StringComparer.OrdinalIgnoreCase);
            }
            return _majorPorts;
        }

        /// <summary>The island index in a chart key ("scene:12"), else -1.</summary>
        internal static int IndexFromKey(string key)
        {
            if (string.IsNullOrEmpty(key) || !key.StartsWith("scene:", StringComparison.Ordinal))
                return -1;
            return int.TryParse(key.Substring(6), out int index) ? index : -1;
        }

        /// <summary>
        /// The chart region an island is listed under (the First Officer's destinations, the depth chart's islands):
        /// its port's local map and region, else the token in its working name; Distant when it can't be found.
        /// </summary>
        internal static ChartRegion RegionOf(string islandKey)
        {
            var horizon = islandKey != null ? FindByKey(islandKey) : null;
            if (horizon == null)
                return ChartRegion.Distant;
            string localMap = null, portRegion = null;
            if (TryGetPort(horizon, out var port))
            {
                localMap = port.localMap.ToString();
                portRegion = port.region.ToString();
            }
            string token = null;
            if (horizon.gameObject != null)
                IslandNames.Parse(horizon.gameObject.name, out token, out _);
            return ChartRegions.Classify(localMap, portRegion, token);
        }

        internal static IslandHorizon FindByKey(string key)
        {
            var tracker = IslandDistanceTracker.instance;
            if (tracker == null || tracker.islands == null || string.IsNullOrEmpty(key))
                return null;
            foreach (var i in tracker.islands)
                if (i != null && LookoutVisibility.GetIslandKey(i) == key)
                    return i;
            return null;
        }

        /// <summary>The label for a charted island on a map with these name settings, or null for none.</summary>
        internal static string MapLabel(IslandHorizon island, string chartName, NavigatorMapNames names)
        {
            bool port = island != null ? IsPort(island) : !string.IsNullOrEmpty(chartName) && !chartName.StartsWith("Island #", StringComparison.Ordinal);
            switch (names)
            {
                case NavigatorMapNames.MajorPorts:
                    return island != null && IsMajorPort(island) ? NameOf(island) : null;
                case NavigatorMapNames.AllPorts:
                    return port ? (island != null ? NameOf(island) : chartName) : null;
                default:
                    if (island != null)
                        return NameOf(island);
                    return string.IsNullOrEmpty(chartName) || chartName.StartsWith("Island #", StringComparison.Ordinal) || chartName.StartsWith("island ", StringComparison.OrdinalIgnoreCase)
                        ? IslandNames.Parse(chartName)
                        : chartName;
            }
        }
    }
}
