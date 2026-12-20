using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SailwindVirtualCrew.Core.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailwindVirtualCrew
{
    /// <summary>An island's coastline: closed polygons in degrees east (x) and north (y) of its chart anchor.</summary>
    internal sealed class CoastlineShape
    {
        internal readonly List<Vector2[]> Polygons = new List<Vector2[]>();
    }

    /// <summary>
    /// Island coastlines for navigator maps (docs/NavigatorMaps.md 5.4). Island meshes can't be read on the CPU, so
    /// the outline comes from a grid of downward raycasts over a loaded island scene: cells whose ground stands
    /// above the sea are land, the edges between land and sea are traced into loops, simplified and smoothed.
    /// Shapes are kept in the save, by island index and real position: another game may place, turn or scale an
    /// island differently (Scrambled Seas moves them), and an island that moved is baked again. Islands the
    /// navigators have charted are baked whenever they are loaded; knowing the shape is not knowing the island
    /// (maps draw charted ones only).
    ///
    /// The anchor is the island's port (where the navigator's readings there are taken), else its centre.
    /// </summary>
    internal static class Coastlines
    {
        private const string Phase = "Coastlines";
        private const int RaysPerFrame = 1500;
        private const float SeaLevel = 0.35f;
        private const float MaxColliderSize = 6000f;
        private const int MaxCellsPerSide = 180;
        private const float MinCell = 6f;
        /// <summary>The layer island terrain colliders are on.</summary>
        private const int TerrainLayer = 14;
        /// <summary>
        /// Which colliders count as ground; a shape baked under an older rule is used until the island loads again,
        /// then baked anew. 1: also visible rock meshes off the terrain layer (see Bake.IsRockMesh).
        /// </summary>
        private const int GroundRule = 1;
        /// <summary>A rock mesh off the terrain layer rises at least this far above the sea, and is this wide.</summary>
        private const float RockMinRise = 10f, RockMinSize = 40f;

        /// <summary>The one cache every game shared before shapes went into the save; read only by <see cref="ImportLegacy"/>.</summary>
        [Serializable]
        public class LegacyFile
        {
            public int version;
            public List<CoastlineSaveData> islands = new List<CoastlineSaveData>();
        }
        private const int LegacyVersion = 2;

        private static readonly Dictionary<int, CoastlineSaveData> _records = new Dictionary<int, CoastlineSaveData>();
        private static readonly Dictionary<int, CoastlineShape> _shapes = new Dictionary<int, CoastlineShape>();
        private static readonly HashSet<int> _wanted = new HashSet<int>();
        private static Bake _bake;
        private static float _scanTimer;

        internal static string LegacyFilePath => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "SailwindVirtualCrew"), "Coastlines.json");

        internal static bool Has(int index) =>
            index >= 0 && _records.ContainsKey(index) && IsCurrent(index);

        internal static CoastlineShape Get(int index)
        {
            if (!Has(index))
                return null;
            if (_shapes.TryGetValue(index, out var shape))
                return shape;
            shape = new CoastlineShape();
            foreach (var flat in _records[index].polygons)
            {
                if (flat == null || flat.Length < 6) continue;
                var pts = new Vector2[flat.Length / 2];
                for (int i = 0; i < pts.Length; i++)
                    pts[i] = new Vector2(flat[2 * i], flat[2 * i + 1]);
                shape.Polygons.Add(pts);
            }
            _shapes[index] = shape;
            return shape;
        }

        /// <summary>
        /// Where the island's coastline is drawn from, in the world: its anchor when the shape was baked, else
        /// <paramref name="centre"/>.
        /// </summary>
        internal static Vector3 AnchorOf(IslandHorizon island, Vector3 centre)
        {
            if (!island || !Has(island.islandIndex))
                return centre;
            var offset = _records[island.islandIndex].anchorOffset;
            return offset != null && offset.Length == 2
                ? island.transform.position + new Vector3(offset[0], 0f, offset[1])
                : centre;
        }

        /// <summary>Bake this island's coastline once it is loaded (no-op when known).</summary>
        internal static void RequestBake(IslandHorizon island)
        {
            if (island != null && island.islandIndex > 0)
                _wanted.Add(island.islandIndex);
        }

        /// <summary>Status for the harness: known shapes, wanted, the bake in progress.</summary>
        internal static string Status()
        {
            return "known " + _records.Count + " [" + string.Join(",", _records.Keys.OrderBy(k => k).Select(k => k.ToString() + (IsCurrent(k) ? "" : " (moved)")).ToArray()) + "]"
                + " wanted [" + string.Join(",", _wanted.OrderBy(k => k).Select(k => k.ToString()).ToArray()) + "]"
                + (_bake != null ? " baking " + _bake.Index + " " + (_bake.Progress * 100f).ToString("0") + "%" : "");
        }

        // Baked under an older ground rule: still drawn, but baked again when the island is up.
        private static bool IsStale(int index) =>
            _records.TryGetValue(index, out var r) && r.groundRule < GroundRule;

        // A moved island (by real position, to 50 m) no longer matches its shape.
        private static bool IsCurrent(int index)
        {
            var island = FindIsland(index);
            if (island == null)
                return true; // can't tell; keep it
            return _records[index].positionKey == PositionKey(island);
        }

        private static string PositionKey(IslandHorizon island)
        {
            Vector3 p = island.transform.position;
            var fom = FloatingOriginManager.instance;
            if (fom != null)
                p = fom.ShiftingPosToRealPos(p);
            return Mathf.RoundToInt(p.x / 50f) + "," + Mathf.RoundToInt(p.z / 50f);
        }

        private static IslandHorizon FindIsland(int index)
        {
            var tracker = IslandDistanceTracker.instance;
            if (tracker == null || tracker.islands == null)
                return null;
            foreach (var i in tracker.islands)
                if (i != null && i.islandIndex == index)
                    return i;
            return null;
        }

        // ------------------------------------------------------------------ tick

        /// <summary>Every frame: charted islands without a shape are wanted; a loaded wanted island is baked, a slice a frame.</summary>
        internal static void Tick()
        {
            if (!GameState.playing)
                return;
            if (_bake != null)
            {
                try
                {
                    if (_bake.Step(RaysPerFrame))
                        Finish(_bake);
                    else if (_bake.Aborted)
                    {
                        // The island sank or unloaded under the bake: try again when it's up (still wanted).
                        CrewDebugLog.Debug(Phase, "Bake of island " + _bake.Index + " interrupted; will retry.");
                        _bake = null;
                    }
                }
                catch (Exception e)
                {
                    CrewDebugLog.Warn(Phase, "Bake of island " + _bake.Index + " failed: " + e.Message);
                    _wanted.Remove(_bake.Index);
                    _bake = null;
                }
                return;
            }
            _scanTimer += Time.deltaTime;
            if (_scanTimer < 3f)
                return;
            _scanTimer = 0f;

            var mgr = VirtualCrewManager.Instance;
            if (mgr != null)
                foreach (var chart in mgr.NavigatorLog.PlottedIslands())
                {
                    int index = IslandNaming.IndexFromKey(chart.Key);
                    if (index > 0 && (!Has(index) || IsStale(index)))
                        _wanted.Add(index);
                }
            foreach (int index in _wanted.ToList())
            {
                if (Has(index) && !IsStale(index)) { _wanted.Remove(index); continue; }
                var island = FindIsland(index);
                if (!IsEmerged(island))
                    continue;
                _bake = Bake.Start(island);
                if (_bake == null)
                    _wanted.Remove(index);
                return;
            }
        }

        /// <summary>Harness: bake a loaded island now (all at once). Returns a summary.</summary>
        internal static string BakeNow(int index)
        {
            var island = FindIsland(index);
            if (island == null) return "no island " + index;
            if (!IsEmerged(island)) return "island " + index + " is not fully up (" + island.currentDistance.ToString("0") + " m away)";
            var bake = Bake.Start(island);
            if (bake == null) return "island " + index + ": no colliders";
            while (!bake.Step(100000))
                if (bake.Aborted) return "island " + index + ": interrupted";
            return Finish(bake);
        }

        // Far islands are sunk below the sea by IslandHorizon; their ground is at its true height only up close.
        private static bool IsEmerged(IslandHorizon island) =>
            island != null && island.currentDistance <= island.fullyEmergedDistance * 0.95f;

        private static string Finish(Bake bake)
        {
            _bake = null;
            _wanted.Remove(bake.Index);
            var record = bake.Result();
            _records[bake.Index] = record;
            _shapes.Remove(bake.Index);
            string summary = "island " + bake.Index + ": " + record.polygons.Count + " polygon(s), "
                + record.polygons.Sum(p => p.Length / 2) + " points, grid " + bake.Cols + "x" + bake.Rows + " at " + bake.Cell.ToString("0.0") + " m, "
                + bake.LandCells + " land cells, " + bake.Colliders;
            CrewDebugLog.Debug(Phase, "Baked " + summary);
            return summary;
        }

        // ------------------------------------------------------------------ save

        /// <summary>This game's shapes, for its save; null when there are none.</summary>
        internal static List<CoastlineSaveData> Capture() =>
            _records.Count > 0 ? _records.Values.OrderBy(r => r.index).ToList() : null;

        /// <summary>A game loading (or a hot reload): its own shapes replace the last game's.</summary>
        internal static void Restore(List<CoastlineSaveData> records)
        {
            _bake = null;
            _records.Clear();
            _shapes.Clear();
            _wanted.Clear();
            if (records != null)
                foreach (var r in records)
                    if (r != null && r.index > 0 && r.polygons != null)
                        _records[r.index] = r;
        }

        /// <summary>
        /// Harness, by hand only: takes shapes from the cache every game shared before shapes went into the save, for
        /// the islands this game has no current shape of, and re-keys each to where its island stands now. That is
        /// right only when the island has merely been moved (not turned or scaled) since that bake: the shapes are
        /// relative to the island's anchor. <paramref name="index"/> 0 takes every island the file has.
        /// </summary>
        internal static string ImportLegacy(int index)
        {
            if (!File.Exists(LegacyFilePath))
                return "no " + LegacyFilePath;
            var file = JsonData.Deserialize<LegacyFile>(File.ReadAllText(LegacyFilePath));
            if (file == null || file.version != LegacyVersion || file.islands == null)
                return "can't read " + LegacyFilePath;
            var done = new List<string>();
            var skipped = new List<string>();
            foreach (var r in file.islands)
            {
                if (r == null || r.index <= 0 || r.polygons == null || (index > 0 && r.index != index))
                    continue;
                if (Has(r.index))
                {
                    skipped.Add(r.index + " (has one)");
                    continue;
                }
                var island = FindIsland(r.index);
                if (island == null)
                {
                    skipped.Add(r.index + " (no island)");
                    continue;
                }
                string key = PositionKey(island);
                done.Add(r.index + (r.positionKey == key ? "" : " (moved " + r.positionKey + " -> " + key + ")"));
                r.positionKey = key;
                _records[r.index] = r;
                _shapes.Remove(r.index);
                _wanted.Remove(r.index);
            }
            if (done.Count > 0)
                CrewDebugLog.Info(Phase, "Imported coastlines from " + LegacyFilePath + ": " + string.Join(", ", done.ToArray()));
            return "imported [" + string.Join(", ", done.ToArray()) + "] skipped [" + string.Join(", ", skipped.ToArray()) + "]";
        }

        internal static void Shutdown()
        {
            _bake = null;
            _shapes.Clear();
        }

        // ------------------------------------------------------------------ baking

        private sealed class Bake
        {
            internal int Index;
            internal int Cols, Rows;
            internal float Cell;
            private Transform _island;
            private IslandHorizon _horizon;
            internal bool Aborted;
            private readonly HashSet<Collider> _ground = new HashSet<Collider>();
            private Vector3 _origin; // world, south-west corner of the grid (at the shifting origin when it started)
            private Vector3 _shiftAtStart;
            private float _top, _depth;
            private bool[] _land;
            private int _next;
            private Vector3 _anchorReal, _islandReal;
            private readonly RaycastHit[] _hits = new RaycastHit[32];

            internal float Progress => _land == null ? 0f : (float)_next / _land.Length;
            internal int LandCells => _land == null ? 0 : _land.Count(b => b);
            internal string Colliders;

            internal static Bake Start(IslandHorizon island)
            {
                // The ground is the island's terrain: colliders under its IslandHorizon on the terrain layer (the
                // island scene holds the town, and big invisible planes that are no coast), and visible rock
                // meshes off that layer (Gold Rock's southern islets and east headland are on layer 0).
                var ground = new List<Collider>();
                foreach (var col in island.GetComponentsInChildren<Collider>(true))
                    if (col && !col.isTrigger && col.enabled && (col.gameObject.layer == TerrainLayer || IsRockMesh(col)))
                        ground.Add(col);
                Bounds? bounds = null;
                foreach (var col in ground)
                {
                    var b = col.bounds;
                    if (b.size.x > MaxColliderSize || b.size.z > MaxColliderSize || b.max.y < SeaLevel) continue;
                    if (bounds.HasValue) { var u = bounds.Value; u.Encapsulate(b); bounds = u; }
                    else bounds = b;
                }
                if (!bounds.HasValue)
                    return null;
                var bb = bounds.Value;
                bb.Expand(new Vector3(40f, 0f, 40f));
                float cell = Mathf.Max(MinCell, Mathf.Max(bb.size.x, bb.size.z) / MaxCellsPerSide);
                var fom = FloatingOriginManager.instance;
                Vector3 shift = fom != null ? fom.outCurrentOffset : Vector3.zero;
                Vector3 anchor = island.GetPosition();
                if (IslandNaming.TryGetPort(island, out var port) && port)
                    anchor = port.transform.position;
                var bake = new Bake
                {
                    Index = island.islandIndex,
                    Cell = cell,
                    Cols = Mathf.CeilToInt(bb.size.x / cell) + 1,
                    Rows = Mathf.CeilToInt(bb.size.z / cell) + 1,
                    _island = island.transform,
                    _horizon = island,
                    _origin = new Vector3(bb.min.x, 0f, bb.min.z),
                    _shiftAtStart = shift,
                    _top = bb.max.y + 20f,
                    _depth = bb.size.y + 60f,
                    _anchorReal = anchor - shift,
                    _islandReal = island.transform.position - shift,
                };
                bake._land = new bool[bake.Cols * bake.Rows];
                foreach (var col in ground) bake._ground.Add(col);
                bake.Colliders = "bounds " + bb.size.x.ToString("0") + "x" + bb.size.z.ToString("0") + "x" + bb.size.y.ToString("0") + " m";
                return bake;
            }

            /// <summary>
            /// A visible collider a boat runs aground on that rises out of the sea like rock: from below sea level
            /// to at least <see cref="RockMinRise"/> above it, and at least <see cref="RockMinSize"/> across.
            /// Docks (barely above the water), walls and bridges (starting above it), seabed and water planes
            /// (never above it) and invisible collision shells are not. Only active colliders count: the bake
            /// can't hit the rest anyway.
            /// </summary>
            private static bool IsRockMesh(Collider col)
            {
                if (!col.gameObject.activeInHierarchy)
                    return false;
                int boatLayer = LayerMask.NameToLayer("BoatCapsule");
                if (boatLayer >= 0 && Physics.GetIgnoreLayerCollision(boatLayer, col.gameObject.layer))
                    return false;
                var renderer = col.GetComponent<Renderer>();
                if (renderer == null || !renderer.enabled)
                    return false;
                var b = col.bounds;
                float size = Mathf.Max(b.size.x, b.size.z);
                return b.min.y < SeaLevel && b.max.y > SeaLevel + RockMinRise && size >= RockMinSize && size <= MaxColliderSize;
            }

            /// <summary>Casts up to <paramref name="budget"/> rays; true when the grid is done.</summary>
            internal bool Step(int budget)
            {
                if (!IsEmerged(_horizon) || _ground.Any(c => !c || !c.enabled))
                {
                    Aborted = true;
                    return false;
                }
                var fom = FloatingOriginManager.instance;
                Vector3 shiftNow = fom != null ? fom.outCurrentOffset : Vector3.zero;
                Vector3 moved = shiftNow - _shiftAtStart; // the world shifted under us since the start
                for (int n = 0; n < budget && _next < _land.Length; n++, _next++)
                {
                    int cx = _next % Cols, cz = _next / Cols;
                    Vector3 from = _origin + moved + new Vector3((cx + 0.5f) * Cell, _top, (cz + 0.5f) * Cell);
                    int count = Physics.RaycastNonAlloc(from, Vector3.down, _hits, _depth, ~0, QueryTriggerInteraction.Ignore);
                    bool land = false;
                    for (int h = 0; h < count && !land; h++)
                    {
                        var hit = _hits[h];
                        if (hit.collider && _ground.Contains(hit.collider) && hit.point.y - moved.y > SeaLevel)
                            land = true;
                    }
                    _land[_next] = land;
                }
                return _next >= _land.Length;
            }

            internal CoastlineSaveData Result()
            {
                var loops = TraceLoops();
                var record = new CoastlineSaveData
                {
                    index = Index,
                    positionKey = PositionKeyFromReal(_islandReal),
                    anchorOffset = new[] { _anchorReal.x - _islandReal.x, _anchorReal.z - _islandReal.z },
                    groundRule = GroundRule,
                };
                Vector3 originReal = _origin - _shiftAtStart;
                foreach (var loop in loops)
                {
                    // Grid corners -> metres -> simplified -> smoothed -> degrees from the anchor.
                    var metres = loop.Select(c => new Vector2(originReal.x + c.x * Cell, originReal.z + c.y * Cell)).ToList();
                    var simple = Simplify(metres, Cell * 0.8f);
                    if (simple.Count < 3) continue;
                    var smooth = Chaikin(simple);
                    var flat = new float[smooth.Count * 2];
                    for (int i = 0; i < smooth.Count; i++)
                    {
                        flat[2 * i] = (smooth[i].x - _anchorReal.x) / 9000f;
                        flat[2 * i + 1] = (smooth[i].y - _anchorReal.z) / 9000f;
                    }
                    record.polygons.Add(flat);
                }
                return record;
            }

            private static string PositionKeyFromReal(Vector3 real) =>
                Mathf.RoundToInt(real.x / 50f) + "," + Mathf.RoundToInt(real.z / 50f);

            private bool Land(int x, int z) => x >= 0 && z >= 0 && x < Cols && z < Rows && _land[z * Cols + x];

            // Edges between land and sea cells, land on the left (counter-clockwise outlines), chained into loops.
            // Inner loops (lakes, clockwise) are dropped: the land is filled whole.
            private List<List<Vector2Int>> TraceLoops()
            {
                var edges = new Dictionary<Vector2Int, List<Vector2Int>>();
                Action<Vector2Int, Vector2Int> add = (a, b) =>
                {
                    if (!edges.TryGetValue(a, out var list)) edges[a] = list = new List<Vector2Int>();
                    list.Add(b);
                };
                for (int z = 0; z < Rows; z++)
                    for (int x = 0; x < Cols; x++)
                    {
                        if (!Land(x, z)) continue;
                        if (!Land(x, z - 1)) add(new Vector2Int(x, z), new Vector2Int(x + 1, z));         // south side, west to east
                        if (!Land(x + 1, z)) add(new Vector2Int(x + 1, z), new Vector2Int(x + 1, z + 1)); // east side, going north
                        if (!Land(x, z + 1)) add(new Vector2Int(x + 1, z + 1), new Vector2Int(x, z + 1)); // north side, east to west
                        if (!Land(x - 1, z)) add(new Vector2Int(x, z + 1), new Vector2Int(x, z));         // west side, going south
                    }
                var loops = new List<List<Vector2Int>>();
                while (edges.Count > 0)
                {
                    var start = edges.Keys.First();
                    var loop = new List<Vector2Int> { start };
                    var at = start;
                    int guard = 1000000;
                    while (guard-- > 0 && edges.TryGetValue(at, out var outs) && outs.Count > 0)
                    {
                        var next = outs[outs.Count - 1];
                        outs.RemoveAt(outs.Count - 1);
                        if (outs.Count == 0) edges.Remove(at);
                        if (next == start) break;
                        loop.Add(next);
                        at = next;
                    }
                    if (loop.Count >= 4 && SignedArea(loop) > 4f)
                        loops.Add(loop);
                }
                return loops;
            }

            private static float SignedArea(List<Vector2Int> loop)
            {
                float a = 0f;
                for (int i = 0; i < loop.Count; i++)
                {
                    var p = loop[i]; var q = loop[(i + 1) % loop.Count];
                    a += p.x * q.y - q.x * p.y;
                }
                return a * 0.5f;
            }

            private static List<Vector2> Simplify(List<Vector2> pts, float tolerance)
            {
                if (pts.Count < 4)
                    return pts;
                // Douglas-Peucker on a closed loop: split at the point farthest from the first.
                int far = 0; float best = -1f;
                for (int i = 1; i < pts.Count; i++)
                {
                    float d = (pts[i] - pts[0]).sqrMagnitude;
                    if (d > best) { best = d; far = i; }
                }
                var a = DouglasPeucker(pts.GetRange(0, far + 1), tolerance);
                var tail = pts.GetRange(far, pts.Count - far);
                tail.Add(pts[0]);
                var b = DouglasPeucker(tail, tolerance);
                var result = new List<Vector2>(a);
                result.AddRange(b.Skip(1).Take(b.Count - 2));
                return result;
            }

            private static List<Vector2> DouglasPeucker(List<Vector2> pts, float tolerance)
            {
                if (pts.Count < 3)
                    return new List<Vector2>(pts);
                int index = 0; float max = 0f;
                Vector2 a = pts[0], b = pts[pts.Count - 1];
                for (int i = 1; i < pts.Count - 1; i++)
                {
                    float d = DistanceToSegment(pts[i], a, b);
                    if (d > max) { max = d; index = i; }
                }
                if (max <= tolerance)
                    return new List<Vector2> { a, b };
                var left = DouglasPeucker(pts.GetRange(0, index + 1), tolerance);
                var right = DouglasPeucker(pts.GetRange(index, pts.Count - index), tolerance);
                left.RemoveAt(left.Count - 1);
                left.AddRange(right);
                return left;
            }

            private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
            {
                Vector2 ab = b - a;
                float len = ab.sqrMagnitude;
                if (len < 1e-6f) return (p - a).magnitude;
                float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len);
                return (p - (a + ab * t)).magnitude;
            }

            private static List<Vector2> Chaikin(List<Vector2> pts)
            {
                var result = new List<Vector2>(pts.Count * 2);
                for (int i = 0; i < pts.Count; i++)
                {
                    Vector2 p = pts[i], q = pts[(i + 1) % pts.Count];
                    result.Add(Vector2.Lerp(p, q, 0.25f));
                    result.Add(Vector2.Lerp(p, q, 0.75f));
                }
                return result;
            }
        }
    }
}
