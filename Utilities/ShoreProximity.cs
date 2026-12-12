using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Is a point on the sea close to land? <c>GameState.distanceToLand</c> can't say: it is the distance to each
    /// island's centre (<c>IslandHorizon.GetPosition</c>), so a quay of a big island can be several hundred metres
    /// "from land". This looks for real ground instead: island terrain (layer 14, under the IslandHorizon) standing
    /// above the sea within the radius, or a dock cleat (an island's <see cref="GPButtonDockMooring"/>, not a boat's).
    /// Answers are cached for a short while; asking every frame is cheap.
    /// </summary>
    internal static class ShoreProximity
    {
        /// <summary>
        /// Swimming this close to ground or a quay, the Captain can make it ashore on their own. Generous on purpose:
        /// a short swim, and a tight edge flickers as the Captain drifts across it.
        /// </summary>
        internal const float NearLandRadius = 200f;

        private const int VanillaTerrainLayer = 14;
        // Vanilla island terrain is on layer 14; Terra Incognita's islands keep theirs on the default layer (0), so
        // that is looked at too, counting only colliders under an IslandHorizon (see IsIslandGround).
        private const int TerrainLayerMask = (1 << VanillaTerrainLayer) | 1;
        // The sea's surface is at world y 0 (the floating origin only shifts sideways); ground must stand this far
        // above it to count as somewhere to climb out.
        private const float AboveSea = 0.5f;
        private const float RayTop = 600f;
        private const float RayLength = 700f;
        // Dock cleats on the sea's level, not the boats' walk-col copies about 200 m up.
        private const float DockBelowSea = 5f, DockAboveSea = 20f;
        private const float CacheSeconds = 0.5f;
        private const float CacheMove = 2f;
        private const int Directions = 16;
        private static readonly float[] RingFractions = { 0.15f, 0.4f, 0.7f, 1f };

        private static readonly Collider[] Overlaps = new Collider[32];
        private static readonly RaycastHit[] Hits = new RaycastHit[16];

        private static float _cachedAt = -1f;
        private static Vector3 _cachedPoint;
        private static float _cachedRadius;
        private static bool _cachedNear;
        private static string _cachedWhat;

        /// <summary>
        /// True if land or a quay is within <paramref name="radius"/> (horizontally) of <paramref name="worldPoint"/>,
        /// a point in the shifting world near the sea's surface. <paramref name="what"/> says what was found.
        /// </summary>
        internal static bool IsNearLand(Vector3 worldPoint, float radius, out string what)
        {
            float now = Time.time;
            if (_cachedAt >= 0f && now - _cachedAt < CacheSeconds && Mathf.Approximately(radius, _cachedRadius)
                && (worldPoint - _cachedPoint).sqrMagnitude < CacheMove * CacheMove)
            {
                what = _cachedWhat;
                return _cachedNear;
            }

            _cachedNear = Find(worldPoint, radius, out _cachedWhat);
            _cachedAt = now;
            _cachedPoint = worldPoint;
            _cachedRadius = radius;
            what = _cachedWhat;
            return _cachedNear;
        }

        internal static bool IsNearLand(Vector3 worldPoint, out string what) =>
            IsNearLand(worldPoint, NearLandRadius, out what);

        internal static void Reset() => _cachedAt = -1f;

        private static bool Find(Vector3 point, float radius, out string what)
        {
            if (NearDock(point, radius, out float dockDistance))
            {
                what = "quay " + dockDistance.ToString("0") + " m";
                return true;
            }
            if (NearGround(point, radius, out float groundDistance))
            {
                what = "shore " + groundDistance.ToString("0") + " m";
                return true;
            }
            what = null;
            return false;
        }

        private static bool NearDock(Vector3 point, float radius, out float distance)
        {
            distance = float.MaxValue;
            foreach (var dock in MooringLocator.KnownDocks())
            {
                if (!dock || !dock.gameObject.activeInHierarchy)
                    continue;
                Vector3 p = dock.transform.position;
                if (p.y < -DockBelowSea || p.y > DockAboveSea)
                    continue;
                float d = new Vector2(p.x - point.x, p.z - point.z).magnitude;
                if (d > radius || d >= distance)
                    continue;
                // A boat's own cleats travel with it: only fixed ones are a quay. (An island cleat has a kinematic
                // Rigidbody of its own, so a Rigidbody alone doesn't mark a boat.)
                if (IsOnBoat(dock.transform))
                    continue;
                distance = d;
            }
            return distance <= radius;
        }

        private static bool IsOnBoat(Transform t)
        {
            if (t.GetComponentInParent<BoatRefs>())
                return true;
            foreach (var rb in t.GetComponentsInParent<Rigidbody>(true))
                if (rb && !rb.isKinematic)
                    return true;
            return false;
        }

        private static bool NearGround(Vector3 point, float radius, out float distance)
        {
            distance = float.MaxValue;
            Vector3 centre = new Vector3(point.x, 0f, point.z);
            // Cheap first look: no terrain collider reaches the sphere, nothing to sample.
            if (Physics.OverlapSphereNonAlloc(centre, radius, Overlaps, TerrainLayerMask, QueryTriggerInteraction.Ignore) == 0)
                return false;

            if (GroundAbove(centre, out _))
            {
                distance = 0f;
                return true;
            }
            foreach (float fraction in RingFractions)
            {
                float r = radius * fraction;
                for (int i = 0; i < Directions; i++)
                {
                    float angle = i * (2f * Mathf.PI / Directions);
                    Vector3 sample = centre + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * r;
                    if (GroundAbove(sample, out _))
                    {
                        distance = r;
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool GroundAbove(Vector3 seaPoint, out float height)
        {
            height = float.MinValue;
            Vector3 from = new Vector3(seaPoint.x, RayTop, seaPoint.z);
            int count = Physics.RaycastNonAlloc(from, Vector3.down, Hits, RayLength, TerrainLayerMask, QueryTriggerInteraction.Ignore);
            for (int h = 0; h < count; h++)
            {
                var hit = Hits[h];
                if (hit.collider && hit.point.y > height && IsIslandGround(hit.collider))
                    height = hit.point.y;
            }
            return height > AboveSea;
        }

        // Layer 14 is island terrain; on the default layer, only what belongs to an island (its terrain, rocks,
        // trees), not boats or loose items lying on it.
        private static bool IsIslandGround(Collider collider)
        {
            if (collider.gameObject.layer == VanillaTerrainLayer)
                return true;
            return collider.GetComponentInParent<IslandHorizon>()
                && !collider.GetComponentInParent<ShipItem>()
                && !collider.GetComponentInParent<ItemRigidbody>();
        }
    }
}
