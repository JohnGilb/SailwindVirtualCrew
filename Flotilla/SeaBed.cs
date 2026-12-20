using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The depth of water anywhere near the Captain, sounded as it is wanted and kept (docs/Flotilla.md, Safety). Read from
    /// the land itself, not a chart: islands wherever another mod has put them, and shoals that belong to none.
    /// </summary>
    internal static class SeaBed
    {
        private const float Cell = 10f;
        /// <summary>Land whose middle is nearer the Captain than this is looked over (metres), and looked over again this often.</summary>
        private const float Near = 8000f, AgainSeconds = 120f;
        private const float IslandsSeconds = 60f;
        private const int ReadsEachSecond = 1500;
        private const int GroundLayer = 14;
        private static readonly FieldInfo InitialHeight = AccessTools.Field(typeof(IslandHorizon), "initialHeight");

        private sealed class Ground
        {
            internal IslandHorizon Island;
            internal List<Terrain> Terrains;
            internal List<Collider> Solid;
            /// <summary>From the island's own place.</summary>
            internal Bounds Bounds;
            internal bool Any;
            internal float LookedAt = float.NegativeInfinity;
            // Heights over the island's own; NaN: no ground there.
            internal readonly Dictionary<long, float> Cells = new Dictionary<long, float>();
        }

        private static readonly List<Ground> Lands = new List<Ground>();
        private static float _nextIslands, _sea;
        private static int _reads;

        internal static void Reset()
        {
            Lands.Clear();
            _nextIslands = 0f;
        }

        /// <summary>Another second of sailing, and soundings to go with it.</summary>
        internal static void Refill() => _reads = ReadsEachSecond;

        /// <summary>Once a second, before any sounding.</summary>
        /// <param name="ships">Where land matters, beside where the Captain is.</param>
        internal static void Tick(IList<Vector3> ships)
        {
            Refill();
            _sea = DockingSurvey.SeaNow();
            if (Time.time >= _nextIslands)
            {
                _nextIslands = Time.time + IslandsSeconds;
                Lands.RemoveAll(g => !g.Island);
                foreach (var island in Object.FindObjectsOfType<IslandHorizon>())
                    if (Lands.All(g => g.Island != island))
                        Lands.Add(new Ground { Island = island });
            }
            var captain = Camera.main;
            if (!captain)
                return;
            // The nearest that is due, one at a time: it takes a moment.
            Ground next = null;
            float nearest = Near;
            foreach (var g in Lands)
            {
                if (!g.Island || Time.time - g.LookedAt < AgainSeconds)
                    continue;
                float off = Off(g, captain.transform.position);
                foreach (var ship in ships)
                    off = Mathf.Min(off, Off(g, ship));
                if (off >= nearest)
                    continue;
                nearest = off;
                next = g;
            }
            if (next != null)
                LookOver(next);
        }

        private static float Off(Ground g, Vector3 from)
        {
            Vector3 to = g.Island.transform.position - from;
            return new Vector2(to.x, to.z).magnitude;
        }

        private static void LookOver(Ground g)
        {
            g.LookedAt = Time.time;
            var terrains = g.Island.GetComponentsInChildren<Terrain>(true).Where(t => t && t.terrainData).ToList();
            var solid = g.Island.GetComponentsInChildren<Collider>().Where(c => c && c.enabled && !c.isTrigger && c.GetType().Name != "TerrainCollider"
                && (c.gameObject.layer == GroundLayer || IslandSurveyCapture.IsRock(c))).ToList();
            // More of it may be loaded now than before. With less, what was sounded still stands.
            if (g.Solid != null && solid.Count <= g.Solid.Count(c => c) && terrains.Count <= g.Terrains.Count(x => x))
                return;
            g.Terrains = terrains;
            g.Solid = solid;
            g.Cells.Clear();
            g.Any = false;
            Vector3 o = g.Island.transform.position;
            void Take(Bounds b)
            {
                b.center -= o;
                if (g.Any) g.Bounds.Encapsulate(b);
                else g.Bounds = b;
                g.Any = true;
            }
            foreach (var t in terrains)
                Take(new Bounds(t.transform.position + t.terrainData.size / 2f, t.terrainData.size));
            foreach (var c in solid)
                Take(c.bounds);
        }

        /// <summary>Whether any land's ground comes this near a place (metres).</summary>
        internal static bool LandNear(Vector3 world, float within)
        {
            foreach (var g in Lands)
                if (g.Island && (g.Any && Over(g, world.x, world.z, within) || LandSurvey.RockNear(g.Island, world.x, world.z, within)))
                    return true;
            return false;
        }

        private static bool Over(Ground g, float x, float z, float margin)
        {
            Vector3 o = g.Island.transform.position, min = g.Bounds.min, max = g.Bounds.max;
            x -= o.x;
            z -= o.z;
            return x > min.x - margin && x < max.x + margin && z > min.z - margin && z < max.z + margin;
        }

        /// <summary>Metres of water there now; infinite where there is no ground, or none sounded yet.</summary>
        internal static float Depth(float x, float z)
        {
            float depth = float.PositiveInfinity;
            foreach (var g in Lands)
            {
                if (!g.Island)
                    continue;
                Vector3 o = g.Island.transform.position;
                // Land sinks with its distance from the Captain: taken as high as it stands close to.
                float sunk = InitialHeight?.GetValue(g.Island) is float initial ? initial - g.Island.transform.localPosition.y : 0f;
                // Its rock is switched off this far from the Captain: the coarse reading has it.
                if (g.Solid == null || g.Solid.Count == 0)
                {
                    float rock = LandSurvey.Height(g.Island, x - o.x, z - o.z);
                    if (!float.IsNaN(rock))
                        depth = Mathf.Min(depth, _sea - (o.y + sunk + rock));
                }
                if (!g.Any || !Over(g, x, z, 0f))
                    continue;
                int i = Mathf.FloorToInt((x - o.x) / Cell), j = Mathf.FloorToInt((z - o.z) / Cell);
                long key = ((long)i << 32) | (uint)j;
                if (!g.Cells.TryGetValue(key, out float height))
                {
                    if (_reads <= 0)
                        continue;
                    _reads--;
                    g.Cells[key] = height = Sound(g, o.x + (i + 0.5f) * Cell, o.z + (j + 0.5f) * Cell);
                }
                if (float.IsNaN(height))
                    continue;
                depth = Mathf.Min(depth, _sea - (o.y + sunk + height));
            }
            return depth;
        }

        private static float Sound(Ground g, float x, float z)
        {
            float top = float.NaN, island = g.Island.transform.position.y;
            foreach (var t in g.Terrains)
            {
                if (!t)
                    continue;
                Vector3 p = t.transform.position, size = t.terrainData.size;
                float u = (x - p.x) / size.x, v = (z - p.z) / size.z;
                if (u >= 0f && u <= 1f && v >= 0f && v <= 1f)
                    top = Higher(top, p.y + t.terrainData.GetInterpolatedHeight(u, v) - island);
            }
            foreach (var c in g.Solid)
            {
                if (!c)
                    continue;
                var b = c.bounds;
                if (x < b.min.x || x > b.max.x || z < b.min.z || z > b.max.z)
                    continue;
                if (c.Raycast(new Ray(new Vector3(x, b.max.y + 5f, z), Vector3.down), out var hit, b.size.y + 10f))
                    top = Higher(top, hit.point.y - island);
            }
            return top;
        }

        private static float Higher(float a, float b) => float.IsNaN(a) || b > a ? b : a;

        // ------------------------------------------------------------------ what stands in the water

        private static readonly RaycastHit[] Hits = new RaycastHit[64];
        private static readonly HashSet<string> Named = new HashSet<string>();
        private static int _mask;

        /// <summary>Metres to the first dock, wall or rock on a heading; <paramref name="look"/> when there is none. Ships are not counted.</summary>
        internal static float Solid(Vector3 from, float heading, float halfWidth, float look)
        {
            if (_mask == 0)
            {
                int hull = LayerMask.NameToLayer("BoatCapsule"), water = LayerMask.NameToLayer("Water");
                for (int layer = 0; layer < 32; layer++)
                    if (layer != water && (hull < 0 || !Physics.GetIgnoreLayerCollision(hull, layer)))
                        _mask |= 1 << layer;
            }
            var turn = Quaternion.Euler(0f, heading, 0f);
            from.y = _sea + 0.6f;
            // A thin box at the surface: the seabed is sounded, and would stop a ball of this width in good water.
            int n = Physics.BoxCastNonAlloc(from, new Vector3(halfWidth, 0.4f, 1f), turn * Vector3.forward, Hits, turn, look, _mask, QueryTriggerInteraction.Ignore);
            float nearest = look;
            for (int i = 0; i < n; i++)
            {
                var c = Hits[i].collider;
                // Ships, anchors and things adrift all have a body; what is built has none.
                if (!c || c.attachedRigidbody || c.GetComponentInParent<BoatRefs>())
                    continue;
                nearest = Mathf.Min(nearest, Hits[i].distance);
                if (Named.Add(c.name))
                    CrewDebugLog.Debug("Flotilla", "In the water: " + c.name + " on layer " + LayerMask.LayerToName(c.gameObject.layer) + ".");
            }
            return nearest;
        }
    }
}
