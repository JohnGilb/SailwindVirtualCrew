using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The land the First Officer can send the pilot to because the lookout is tracking it (docs/LookoutDestination.md):
    /// taken once, when the Captain is asked, and not changed by anything the lookout sees afterwards.
    /// </summary>
    internal sealed class LookoutMark
    {
        /// <summary>What the mark is called while the lookout can't put a name to it.</summary>
        internal const string UnknownName = "the lookout's mark";

        /// <summary>She has arrived this near the mark's shore.</summary>
        internal const float ArrivalMetres = 300f;

        /// <summary>No island's shore is further from its centre than this, so beyond it there is none to look for.</summary>
        private const float FarthestShore = 3000f;
        /// <summary>Rays cast round the ship for the shore: one every 10 degrees, 52 m apart at their ends.</summary>
        private const int Rays = 36;
        /// <summary>Above the mean sea level: clear of shoals awash, low enough for a flat shore.</summary>
        private const float RayHeight = 1f;
        /// <summary>The layer island terrain colliders are on.</summary>
        private const int TerrainLayer = 14;

        internal string Key { get; private set; }
        /// <summary>The island's name, when the lookout has identified it; else null.</summary>
        internal string Name { get; private set; }
        /// <summary>Its direction from the ship, in words ("northeast").</summary>
        internal string Direction { get; private set; }

        internal bool Named => !string.IsNullOrEmpty(Name);
        internal string DestinationName => Named ? Name : UnknownName;

        /// <summary>"Gold Rock City, northeast" or "land to the northeast".</summary>
        internal string Description => Named ? Name + ", " + Direction : "land to the " + Direction;

        /// <summary>What the lookout on watch is tracking now (the land their report calls); null when nothing.</summary>
        internal static LookoutMark Current()
        {
            var mgr = VirtualCrewManager.Instance;
            var report = LookoutReport.Instance;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (mgr == null || mgr.Lookout == null || report == null || !boat)
                return null;
            report.Refresh();
            var island = report.ReportedIsland;
            if (!island)
                return null;
            return new LookoutMark
            {
                Key = LookoutVisibility.GetIslandKey(island),
                Name = mgr.TryGetRememberedLookoutIslandName(island, out string name) ? name : null,
                Direction = DirectionOf(island, boat.position),
            };
        }

        private static string DirectionOf(IslandHorizon island, Vector3 ship)
        {
            Vector3 to = ScatteredLand.PositionOf(island, ship) - ship;
            to.y = 0f;
            return CompassWords.Point16(ShipWatch.Bearing(to));
        }

        /// <summary>The same mark, with its direction from where the ship is now.</summary>
        internal void SightAgain()
        {
            var island = DockingSurvey.FindIsland(Key);
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (island && boat) Direction = DirectionOf(island, boat.position);
        }

        /// <summary>
        /// Whether a ship at <paramref name="ship"/> is within <see cref="ArrivalMetres"/> of <paramref name="island"/>'s
        /// shore. The game's own distance is to the island's centre, which on the larger islands is up to 2 km inland.
        /// </summary>
        internal static bool Reached(IslandHorizon island, Vector3 ship)
        {
            if (!island)
                return false;
            Vector3 toCentre = island.GetPosition() - ship;
            toCentre.y = 0f;
            float centre = toCentre.magnitude;
            // The centre counts too, for an island whose ground the rays miss; scattered land's is open water.
            return centre <= ArrivalMetres && !ScatteredLand.Is(island) || centre <= FarthestShore && ShoreDistance(island, ship, ArrivalMetres) <= ArrivalMetres;
        }

        /// <summary>
        /// Metres to the nearest ground of <paramref name="island"/> standing above the sea, looking all round as far as
        /// <paramref name="range"/>; infinity when there is none. Only that island's own ground counts: terrain and
        /// visible rock (as for the coastlines), not docks, other vessels or other land on the way.
        /// </summary>
        internal static float ShoreDistance(IslandHorizon island, Vector3 ship, float range)
        {
            var from = new Vector3(ship.x, DockingSurvey.SeaNow() + RayHeight, ship.z);
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < Rays; i++)
            {
                var direction = Quaternion.Euler(0f, i * 360f / Rays, 0f) * Vector3.forward;
                foreach (var hit in Physics.RaycastAll(from, direction, Mathf.Min(range, nearest), ~0, QueryTriggerInteraction.Ignore))
                    if (hit.distance < nearest && IsGround(hit.collider) && hit.collider.GetComponentInParent<IslandHorizon>() == island)
                        nearest = hit.distance;
            }
            return nearest;
        }

        private static bool IsGround(Collider collider) =>
            collider && (collider.gameObject.layer == TerrainLayer || IslandSurveyCapture.IsRock(collider));
    }
}
