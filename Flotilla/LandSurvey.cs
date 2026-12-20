using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The ground of every landmass in the world, read coarsely for planning voyages (docs/Flotilla.md, Go to). Far off, the game
    /// sinks islands and switches their ground off, but its shape can still be read. A little each frame; once for each island.
    /// </summary>
    internal static class LandSurvey
    {
        private const float Cell = 25f;
        private const int GroundLayer = 14;
        /// <summary>Rock that isn't marked as ground: this large (metres), and out of the water this far.</summary>
        private const float LeastRock = 40f, MostRock = 6000f, RockOverSea = 10f;
        private const float FrameMilliseconds = 3f;
        /// <summary>Low water is taken this far under the calm sea, where there are tides.</summary>
        private const float LowWater = 1f;
        private static readonly FieldInfo InitialHeight = AccessTools.Field(typeof(IslandHorizon), "initialHeight");

        private sealed class Land
        {
            internal IslandHorizon Island;
            internal string Key;
            // From the island's own place; heights over it. NaN: no ground there.
            internal float X0, Z0;
            internal int Nx, Nz;
            internal float[] Heights;
            /// <summary>Some of its ground is nothing the game's own rays could find while it is switched off.</summary>
            internal bool HasRock;
        }

        private static readonly List<Land> Lands = new List<Land>();
        private static IEnumerator<bool> _work;
        private static readonly Stopwatch Clock = new Stopwatch();
        private static double _spent;

        /// <summary>All of it is read.</summary>
        internal static bool Ready { get; private set; }

        internal static float Tide => SimpleTidesBridge.Installed ? 2f * LowWater : 0f;

        internal static void Reset()
        {
            _work?.Dispose();
            _work = null;
            Lands.Clear();
            Ready = false;
        }

        /// <summary>Every frame, while somebody waits for it.</summary>
        internal static void Tick()
        {
            if (Ready || FlotillaSea.Shifting)
                return;
            if (_work == null)
            {
                _spent = 0;
                _work = ReadAll().GetEnumerator();
            }
            Clock.Restart();
            while (Clock.Elapsed.TotalMilliseconds < FrameMilliseconds)
                if (!_work.MoveNext())
                {
                    _work = null;
                    Ready = true;
                    break;
                }
            _spent += Clock.Elapsed.TotalMilliseconds;
            if (Ready)
                CrewDebugLog.Info("Flotilla", "Read the ground of " + Lands.Count + " landmasses, " + Lands.Sum(l => l.Heights.Length) + " cells, in " + _spent.ToString("F0") + " ms.");
        }

        private static float Sunk(IslandHorizon island) =>
            InitialHeight?.GetValue(island) is float initial ? initial - island.transform.localPosition.y : 0f;

        private static IEnumerable<bool> ReadAll()
        {
            foreach (var island in Object.FindObjectsOfType<IslandHorizon>())
            {
                if (!island)
                    continue;
                var land = new Land { Island = island, Key = LookoutVisibility.GetIslandKey(island) };
                foreach (bool _ in Read(land))
                    yield return true;
                if (land.Heights != null)
                    Lands.Add(land);
            }
        }

        private static IEnumerable<bool> Read(Land land)
        {
            Vector3 o = land.Island.transform.position;
            var terrains = land.Island.GetComponentsInChildren<Terrain>(true).Where(t => t && t.terrainData).ToList();
            float over = DockingSurvey.SeaNow() - Sunk(land.Island);
            var rocks = new List<KeyValuePair<MeshCollider, Bounds>>();
            foreach (var c in land.Island.GetComponentsInChildren<MeshCollider>(true))
                if (c && !c.isTrigger && c.sharedMesh && IsGround(c, over, out var b))
                    rocks.Add(new KeyValuePair<MeshCollider, Bounds>(c, new Bounds(b.center - o, b.size)));
            yield return true;

            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            void Take(Vector3 min, Vector3 max)
            {
                x0 = Mathf.Min(x0, min.x);
                z0 = Mathf.Min(z0, min.z);
                x1 = Mathf.Max(x1, max.x);
                z1 = Mathf.Max(z1, max.z);
            }
            foreach (var t in terrains)
                Take(t.transform.position - land.Island.transform.position, t.transform.position - land.Island.transform.position + t.terrainData.size);
            foreach (var r in rocks)
                Take(r.Value.min, r.Value.max);
            if (x1 <= x0)
                yield break;
            land.X0 = x0;
            land.Z0 = z0;
            land.Nx = Mathf.CeilToInt((x1 - x0) / Cell);
            land.Nz = Mathf.CeilToInt((z1 - z0) / Cell);
            var heights = Enumerable.Repeat(float.NaN, land.Nx * land.Nz).ToArray();
            land.HasRock = rocks.Count > 0;

            // The highest of nine places in each cell.
            foreach (var t in terrains)
            {
                Vector3 size = t.terrainData.size;
                for (int j = 0; j < land.Nz; j++)
                {
                    if (!t)
                        break;
                    Vector3 at = t.transform.position - land.Island.transform.position;
                    for (int i = 0; i < land.Nx; i++)
                        for (int k = 0; k < 9; k++)
                        {
                            float u = (x0 + (i + (k % 3 + 0.5f) / 3f) * Cell - at.x) / size.x, v = (z0 + (j + (k / 3 + 0.5f) / 3f) * Cell - at.z) / size.z;
                            if (u >= 0f && u <= 1f && v >= 0f && v <= 1f)
                                Note(heights, j * land.Nx + i, at.y + t.terrainData.GetInterpolatedHeight(u, v));
                        }
                    yield return true;
                }
            }
            foreach (var rock in rocks)
                foreach (bool _ in Cast(land, heights, rock.Key, rock.Value))
                    yield return true;
            land.Heights = heights;
        }

        private static void Note(float[] heights, int at, float height)
        {
            if (!(heights[at] >= height))
                heights[at] = height;
        }

        // A collider that is switched off has no place in the world: a copy of it has, for as long as it takes.
        private static MeshCollider Copy(MeshCollider c)
        {
            var go = new GameObject("VirtualCrew land survey") { layer = LayerMask.NameToLayer("Ignore Raycast") };
            go.transform.SetPositionAndRotation(c.transform.position, c.transform.rotation);
            go.transform.localScale = c.transform.lossyScale;
            var copy = go.AddComponent<MeshCollider>();
            copy.cookingOptions = c.cookingOptions;
            copy.convex = c.convex;
            copy.sharedMesh = c.sharedMesh;
            Physics.SyncTransforms();
            return copy;
        }

        private static bool IsGround(MeshCollider c, float sea, out Bounds bounds)
        {
            bounds = default(Bounds);
            bool ground = c.gameObject.layer == GroundLayer;
            if (!ground)
            {
                int hull = LayerMask.NameToLayer("BoatCapsule");
                var r = c.GetComponent<Renderer>();
                Vector3 mesh = Vector3.Scale(c.sharedMesh.bounds.size, c.transform.lossyScale);
                if (hull >= 0 && Physics.GetIgnoreLayerCollision(hull, c.gameObject.layer) || !r || !r.enabled || !c.enabled
                    || Mathf.Max(Mathf.Abs(mesh.x), Mathf.Abs(mesh.y), Mathf.Abs(mesh.z)) < LeastRock)
                    return false;
            }
            var copy = Copy(c);
            bounds = copy.bounds;
            Object.DestroyImmediate(copy.gameObject);
            if (ground)
                return true;
            float size = Mathf.Max(bounds.size.x, bounds.size.z);
            return size >= LeastRock && size <= MostRock && bounds.min.y < sea + 0.5f && bounds.max.y > sea + RockOverSea;
        }

        private static IEnumerable<bool> Cast(Land land, float[] heights, MeshCollider c, Bounds b)
        {
            int i0 = Mathf.Max(0, Mathf.FloorToInt((b.min.x - land.X0) / Cell)), i1 = Mathf.Min(land.Nx - 1, Mathf.FloorToInt((b.max.x - land.X0) / Cell));
            int j0 = Mathf.Max(0, Mathf.FloorToInt((b.min.z - land.Z0) / Cell)), j1 = Mathf.Min(land.Nz - 1, Mathf.FloorToInt((b.max.z - land.Z0) / Cell));
            int each = Mathf.Max(b.size.x, b.size.z) > 1500f ? 2 : 3;
            MeshCollider copy = null;
            try
            {
                for (int j = j0; j <= j1; j++)
                {
                    if (!c || !land.Island)
                        yield break;
                    if (!copy)
                        copy = Copy(c);
                    Vector3 o = land.Island.transform.position;
                    bool any = false;
                    for (int i = i0; i <= i1; i++)
                        for (int k = 0; k < each * each; k++)
                        {
                            float x = land.X0 + (i + (k % each + 0.5f) / each) * Cell, z = land.Z0 + (j + (k / each + 0.5f) / each) * Cell;
                            if (!copy.Raycast(new Ray(new Vector3(o.x + x, o.y + b.max.y + 5f, o.z + z), Vector3.down), out var hit, b.size.y + 10f))
                                continue;
                            any = true;
                            Note(heights, j * land.Nx + i, hit.point.y - o.y);
                        }
                    // Too small to be met by any ray: where it is, as high as it is.
                    if (!any && i0 == i1 && j0 == j1)
                        Note(heights, j * land.Nx + i0, b.max.y);
                    // Between frames it may not be there.
                    if (j < j1 && Clock.Elapsed.TotalMilliseconds >= FrameMilliseconds)
                    {
                        Object.DestroyImmediate(copy.gameObject);
                        copy = null;
                    }
                    if (j < j1)
                        yield return true;
                }
            }
            finally
            {
                if (copy)
                    Object.DestroyImmediate(copy.gameObject);
            }
            yield return true;
        }

        /// <summary>All the land there is, as <see cref="FlotillaSea"/> gives places.</summary>
        internal static List<SeaGrid> Grids()
        {
            float low = SimpleTidesBridge.DefaultSeaLevel() - Tide / 2f;
            var grids = new List<SeaGrid>();
            foreach (var l in Lands)
            {
                if (!l.Island)
                    continue;
                Vector3 o = l.Island.transform.position;
                Vector2 at = FlotillaSea.Place(o);
                float sea = low - o.y - Sunk(l.Island);
                var depth = new float[l.Heights.Length];
                for (int k = 0; k < depth.Length; k++)
                    depth[k] = float.IsNaN(l.Heights[k]) ? float.PositiveInfinity : sea - l.Heights[k];
                grids.Add(new SeaGrid { X0 = at.x + l.X0, Z0 = at.y + l.Z0, Cell = Cell, Nx = l.Nx, Nz = l.Nz, Depth = depth });
            }
            return grids;
        }

        /// <summary>Whether a place is this near (metres) to the ground read of an island with bare rock; no, when it isn't read yet.</summary>
        internal static bool RockNear(IslandHorizon island, float x, float z, float within)
        {
            if (!Ready)
                return false;
            foreach (var l in Lands)
            {
                if (l.Island != island)
                    continue;
                Vector3 o = island.transform.position;
                x -= o.x;
                z -= o.z;
                return l.HasRock && x > l.X0 - within && x < l.X0 + l.Nx * Cell + within && z > l.Z0 - within && z < l.Z0 + l.Nz * Cell + within;
            }
            return false;
        }

        /// <summary>The height of the rock at a place over the island's own, by the coarse reading; NaN: none, or it isn't read yet.</summary>
        internal static float Height(IslandHorizon island, float x, float z)
        {
            if (!Ready)
                return float.NaN;
            foreach (var l in Lands)
            {
                if (l.Island != island)
                    continue;
                if (!l.HasRock)
                    return float.NaN;
                int i = Mathf.FloorToInt((x - l.X0) / Cell), j = Mathf.FloorToInt((z - l.Z0) / Cell);
                return i < 0 || j < 0 || i >= l.Nx || j >= l.Nz ? float.NaN : l.Heights[j * l.Nx + i];
            }
            return float.NaN;
        }
    }
}
