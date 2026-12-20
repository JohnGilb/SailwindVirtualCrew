using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Where each of the Captain's ships goes when she is told to return home, or has nobody left to tell her anything
    /// (docs/Flotilla.md, Home): the port she was bought at, or, for one the Captain had already, the nearest they have been to.
    /// </summary>
    internal static class FlotillaHomes
    {
        private const float LookSeconds = 10f;
        private static float _nextLook;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        /// <summary>The island of her home port; null: she has none yet.</summary>
        internal static string Of(string vesselKey) =>
            vesselKey != null && Manager.Vessels.All.TryGetValue(vesselKey, out var d) ? d?.flotillaHomeKey : null;

        /// <summary>She has a home, and it is in this world.</summary>
        internal static bool Known(string vesselKey) => IslandNaming.FindByKey(Of(vesselKey)) != null;

        internal static void Set(string vesselKey, string islandKey) => Manager.Vessels.GetOrCreate(vesselKey).flotillaHomeKey = islandKey;

        /// <summary>The ports the Captain has been to, by name.</summary>
        internal static List<IslandHorizon> Visited()
        {
            var tracker = IslandDistanceTracker.instance;
            var log = Manager.NavigatorLog;
            return tracker == null || tracker.islands == null ? new List<IslandHorizon>()
                : tracker.islands.Where(i => i && IslandNaming.TryGetPort(i, out var port) && log.HasVisitedPort(port.GetPortName()))
                    .OrderBy(IslandNaming.DisplayName).ToList();
        }

        internal static void Tick()
        {
            if (Time.unscaledTime < _nextLook)
                return;
            _nextLook = Time.unscaledTime + LookSeconds;
            foreach (var ship in VesselIdentity.OwnedVessels())
            {
                string key = VesselIdentity.KeyFor(ship);
                if (string.IsNullOrEmpty(key) || !string.IsNullOrEmpty(Of(key)))
                    continue;
                var near = Visited().OrderBy(i => Far(i, ship)).FirstOrDefault();
                if (!near)
                    continue;
                Set(key, LookoutVisibility.GetIslandKey(near));
                CrewDebugLog.Info("Flotilla", Manager.Vessels.DisplayName(key) + " is at home at " + IslandNaming.DisplayName(near) + ".");
            }
        }

        /// <summary>The Captain has just paid for her.</summary>
        internal static void Bought(Transform ship)
        {
            VesselIdentity.InvalidateOwned();
            string key = VesselIdentity.KeyFor(ship);
            var port = Port.ports?.Where(p => p && p.island && GamePorts.IsReal(p)).OrderBy(p => Vector3.Distance(p.transform.position, ship.position)).FirstOrDefault();
            var island = IslandOf(port);
            if (string.IsNullOrEmpty(key) || !island)
                return;
            Manager.NavigatorLog.VisitPort(port.GetPortName());
            Set(key, LookoutVisibility.GetIslandKey(island));
        }

        internal static IslandHorizon IslandOf(Port port)
        {
            var tracker = IslandDistanceTracker.instance;
            return port && tracker != null && tracker.islands != null ? tracker.islands.FirstOrDefault(i => i && i.economy == port.island) : null;
        }

        private static float Far(IslandHorizon island, Transform ship)
        {
            Vector3 at = IslandNaming.TryGetPort(island, out var port) ? port.transform.position : island.GetPosition();
            return new Vector2(at.x - ship.position.x, at.z - ship.position.z).sqrMagnitude;
        }
    }
}
