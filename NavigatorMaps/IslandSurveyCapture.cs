using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Takes an island's survey for a depth chart (docs/NavigatorMaps.md 12.3), a few thousand cells a frame:
    /// <list type="number">
    /// <item>ground heights on a 5 m grid, the higher of the island's terrain heightmaps and its ground colliders (the
    /// coastline bake's notion of ground: layer 14 plus visible rock), in metres above the default sea level;</item>
    /// <item>where that ground is a roof over water the sea runs into (Firefly Grotto's harbour), the cavern's floor and
    /// roof too (<see cref="CoveredWater"/>);</item>
    /// <item>the live town's meshes, top-down, into a 2 px/m class raster (quay or low building, building);</item>
    /// <item>the port trader, the shipyard keeper and the tavern, the region and Simple Tides' tide there.</item>
    /// </list>
    /// Everything is measured from the island's own position, re-read every frame, so a floating-origin shift part-way
    /// moves nothing. Terrain ignores its parents' scale: positions and sizes are world metres. The island must be
    /// fully emerged (IslandHorizon sinks far islands) and its scene loaded (within about 1800 m of the Captain); the
    /// capture stops if either changes. Helper volumes (COL, detectors, debug and range volumes, col_*) and anything
    /// not live are left out.
    /// </summary>
    internal sealed class IslandSurveyCapture
    {
        private const string Phase = "NavigatorMaps";
        private const float Cell = IslandSurveyCodec.DefaultCell;
        private const float Res = IslandSurveyCodec.TownResolution;
        private const float RockSeaLevel = 0.35f;
        private const int CellsPerFrame = 2500;
        private const int TrianglesPerFrame = 25000;
        private const float BuildingAboveGround = 2.5f;
        private const float TownMinTop = 0.3f;

        private static readonly Regex Helper = new Regex(@"(^COL$|detector|debug|trigger|^col_|range|collider)", RegexOptions.IgnoreCase);

        internal static IslandSurveyCapture Current { get; private set; }
        internal static bool Busy => Current != null;

        private readonly IslandHorizon _island;
        private readonly string _key;
        private readonly Action<IslandSurvey> _done;
        private readonly Action<string> _failed;
        private readonly List<Terrain> _terrains;
        private readonly List<Collider> _ground;
        private readonly HashSet<Collider> _groundSet;
        private readonly float _defaultSea;
        private readonly Vector3 _shiftAtStart;
        private readonly float _topRel, _rayLength;
        private readonly IslandSurvey _survey;
        private readonly List<float> _tops = new List<float>();
        private int _nextCell;

        // Town.
        private List<MeshFilter> _meshes;
        private int _nextMesh;
        private int _fullW, _fullH;          // the town lattice over the whole grid (px), as the format places it
        private int _bc0, _br0, _bw, _bh;    // the part allocated: where the town can be
        private bool[] _low, _high;
        private float[] _under;              // the lowest of the town over each pixel: bridges are passed under
        private float _gridX1, _gridZ1;

        internal string Status => _meshes == null
            ? "grid " + _nextCell + "/" + _survey.Heights.Length
            : "town " + _nextMesh + "/" + _meshes.Count;

        private IslandSurveyCapture(IslandHorizon island, Action<IslandSurvey> done, Action<string> failed)
        {
            _island = island;
            _key = LookoutVisibility.GetIslandKey(island);
            _done = done;
            _failed = failed;
            var o = island.transform.position;
            var fom = FloatingOriginManager.instance;
            _shiftAtStart = fom != null ? fom.outCurrentOffset : Vector3.zero;

            var meta = new IslandSurveyMeta { island = island.islandIndex, name = island.name, cell = Cell, region = RegionName(), caverns_read = true };
            _defaultSea = SimpleTidesBridge.DefaultSeaLevel();
            NoteTides(meta);

            _terrains = island.GetComponentsInChildren<Terrain>(true).Where(t => t && t.terrainData).ToList();
            _ground = island.GetComponentsInChildren<Collider>(true)
                .Where(c => c && !c.isTrigger && c.enabled && c.gameObject.activeInHierarchy && c.GetType().Name != "TerrainCollider"
                            && (c.gameObject.layer == 14 || IsRock(c)))
                .ToList();
            _groundSet = new HashSet<Collider>(_ground);

            // The grid covers every terrain and ground collider, 60 m round.
            var bb = new Bounds(o, Vector3.zero);
            foreach (var t in _terrains)
            {
                var p = t.transform.position;
                bb.Encapsulate(p);
                bb.Encapsulate(p + t.terrainData.size);
            }
            foreach (var c in _ground) bb.Encapsulate(c.bounds);
            bb.Expand(new Vector3(60f, 0f, 60f));

            // The seabed model's floor: the lowest point of any heightmap.
            float floor = float.MaxValue;
            foreach (var t in _terrains)
            {
                var d = t.terrainData;
                int r = d.heightmapResolution;
                var hs = d.GetHeights(0, 0, r, r);
                float mn = 1f;
                foreach (float v in hs) if (v < mn) mn = v;
                floor = Mathf.Min(floor, t.transform.position.y + mn * d.size.y - _defaultSea);
            }
            meta.seabed_floor = floor == float.MaxValue ? -20f : floor;

            float x0 = Mathf.Floor((bb.min.x - o.x) / Cell) * Cell, x1 = Mathf.Ceil((bb.max.x - o.x) / Cell) * Cell;
            float z0 = Mathf.Floor((bb.min.z - o.z) / Cell) * Cell, z1 = Mathf.Ceil((bb.max.z - o.z) / Cell) * Cell;
            int nx = Mathf.RoundToInt((x1 - x0) / Cell) + 1, nz = Mathf.RoundToInt((z1 - z0) / Cell) + 1;
            _survey = new IslandSurvey { Meta = meta, X0 = x0, Z0 = z0, Nx = nx, Nz = nz, Heights = new float[nx * nz] };
            _gridX1 = x0 + (nx - 1) * Cell;
            _gridZ1 = z0 + (nz - 1) * Cell;
            _topRel = bb.max.y - o.y + 20f;
            _rayLength = bb.size.y + 60f;
        }

        // ------------------------------------------------------------------ start and tick

        /// <summary>Starts a survey of <paramref name="island"/>; false (with why) when it can't be taken now.</summary>
        internal static bool Begin(IslandHorizon island, Action<IslandSurvey> done, Action<string> failed, out string why)
        {
            why = null;
            if (Current != null) { why = "a survey is already being taken"; return false; }
            if (island == null || island.islandIndex <= 0) { why = "no island"; return false; }
            if (!Ready(island, out why)) return false;
            var capture = new IslandSurveyCapture(island, done, failed);
            if (capture._terrains.Count == 0 && capture._ground.Count == 0) { why = "the island has no ground to survey"; return false; }
            Current = capture;
            CrewDebugLog.Debug(Phase, "Surveying " + capture._key + " (" + island.name + "): " + capture._survey.Nx + "x" + capture._survey.Nz
                + " cells, " + capture._terrains.Count + " terrain(s), " + capture._ground.Count + " ground collider(s).");
            return true;
        }

        /// <summary>Is the island loaded and near enough to stand as high out of the sea as it does close to?</summary>
        internal static bool Ready(IslandHorizon island, out string why)
        {
            why = null;
            if (island.currentDistance > island.fullyEmergedDistance * 0.95f) { why = "the island isn't fully up (" + island.currentDistance.ToString("0") + " m away)"; return false; }
            if (!island.SceneLoaded() || !IslandScenes.Of(island).isLoaded) { why = "the island's scene isn't loaded"; return false; }
            return true;
        }

        internal static void Cancel(string why, bool notify = true)
        {
            var c = Current;
            Current = null;
            if (c != null)
            {
                CrewDebugLog.Debug(Phase, "Survey of " + c._key + " stopped: " + why);
                if (notify) c._failed?.Invoke(why);
            }
        }

        /// <summary>Every frame: a step of the survey under way.</summary>
        internal static void Tick()
        {
            var c = Current;
            if (c == null)
                return;
            try
            {
                string why = "the island is gone";
                if (!c._island || !Ready(c._island, out why))
                {
                    Cancel(why);
                    return;
                }
                if (c._ground.Any(g => !g || !g.enabled) || c._terrains.Any(t => !t))
                {
                    Cancel("the island's ground unloaded");
                    return;
                }
                if (c._meshes == null)
                {
                    if (c.StepGrid())
                    {
                        c.KeepCaverns();
                        c.StartTown();
                    }
                    return;
                }
                if (c.StepTown())
                {
                    Current = null;
                    var survey = c.Finish();
                    CrewDebugLog.Debug(Phase, "Survey of " + c._key + " done.");
                    c._done?.Invoke(survey);
                }
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Survey failed: " + e);
                Cancel("error: " + e.Message);
            }
        }

        // World y read now, as it was when the survey started (the floating origin may shift it).
        private float RealY(float worldY)
        {
            var fom = FloatingOriginManager.instance;
            float dy = fom != null ? fom.outCurrentOffset.y - _shiftAtStart.y : 0f;
            return worldY - dy - _defaultSea;
        }

        private float WorldY(float realY) => realY - RealY(0f);

        // ------------------------------------------------------------------ grid

        private bool StepGrid()
        {
            var o = _island.transform.position;
            var s = _survey;
            int end = Math.Min(s.Heights.Length, _nextCell + CellsPerFrame);
            for (; _nextCell < end; _nextCell++)
            {
                int ix = _nextCell % s.Nx, iz = _nextCell / s.Nx;
                float wx = o.x + s.X0 + ix * Cell, wz = o.z + s.Z0 + iz * Cell;
                float h = float.NaN;
                bool underMesh = false;
                foreach (var t in _terrains)
                {
                    var p = t.transform.position;
                    var d = t.terrainData;
                    float u = (wx - p.x) / d.size.x, v = (wz - p.z) / d.size.z;
                    if (u < 0f || u > 1f || v < 0f || v > 1f) continue;
                    float y = RealY(p.y + d.GetInterpolatedHeight(u, v));
                    if (float.IsNaN(h) || y > h) h = y;
                }
                float terrainTop = h;
                var ray = new Ray(new Vector3(wx, o.y + _topRel, wz), Vector3.down);
                foreach (var c in _ground)
                {
                    var b = c.bounds;
                    if (wx < b.min.x || wx > b.max.x || wz < b.min.z || wz > b.max.z) continue;
                    if (!c.Raycast(ray, out var hit, _rayLength)) continue;
                    float y = RealY(hit.point.y);
                    underMesh |= y > 0f;
                    if (float.IsNaN(h) || y > h) h = y;
                }
                s.Heights[_nextCell] = h;
                if (underMesh)
                    SoundCavern(_nextCell, wx, wz, terrainTop, o.y + _topRel);
            }
            return _nextCell >= s.Heights.Length;
        }

        /// <summary>
        /// Looks under the ground of one cell for a cavern: the lowest space over the sea, or over a floor above it, with
        /// <see cref="CoveredWater.MinHeadroom"/> under a roof. A ray meets only the faces turned to it, so coming down it
        /// finds floors and going up it finds roofs; a point is inside the rock when the next face over it is a floor.
        /// </summary>
        private void SoundCavern(int cell, float wx, float wz, float terrainTop, float fromY)
        {
            _tops.Clear();
            if (!float.IsNaN(terrainTop)) _tops.Add(terrainTop);
            foreach (var c in _ground)
            {
                var b = c.bounds;
                if (wx < b.min.x || wx > b.max.x || wz < b.min.z || wz > b.max.z) continue;
                float y = fromY;
                for (int k = 0; k < 16 && y > b.min.y; k++)
                {
                    if (!c.Raycast(new Ray(new Vector3(wx, y, wz), Vector3.down), out var hit, y - b.min.y + 1f)) break;
                    _tops.Add(RealY(hit.point.y));
                    y = hit.point.y - 0.05f;
                }
            }
            _tops.Sort();
            float bed = float.NaN;
            int next = 0;
            while (next < _tops.Count && _tops[next] <= 0f) bed = _tops[next++];
            // From the sea, then from each floor above it but the topmost, which has the sky over it.
            for (float floor = 0f; next < _tops.Count; floor = _tops[next++])
            {
                float roof = RoofOver(wx, wz, floor + 0.1f);
                if (float.IsNaN(roof)) return;
                if (roof >= _tops[next] || roof - floor < CoveredWater.MinHeadroom) continue;
                var s = _survey;
                if (s.Roof == null)
                {
                    s.Roof = Enumerable.Repeat(float.NaN, s.Heights.Length).ToArray();
                    s.Under = Enumerable.Repeat(float.NaN, s.Heights.Length).ToArray();
                }
                s.Roof[cell] = roof;
                s.Under[cell] = floor > 0f ? floor : bed;
                return;
            }
        }

        private float RoofOver(float wx, float wz, float height)
        {
            float roof = float.NaN;
            var ray = new Ray(new Vector3(wx, WorldY(height), wz), Vector3.up);
            foreach (var c in _ground)
            {
                var b = c.bounds;
                if (wx < b.min.x || wx > b.max.x || wz < b.min.z || wz > b.max.z || !c.Raycast(ray, out var hit, _rayLength)) continue;
                float y = RealY(hit.point.y);
                if (float.IsNaN(roof) || y < roof) roof = y;
            }
            return roof;
        }

        // The grid is done: only caverns the sea runs into are kept.
        private void KeepCaverns()
        {
            var s = _survey;
            if (s.Roof == null) return;
            int kept = CoveredWater.Keep(s.Heights, s.Under, s.Roof, s.Nx, s.Nz);
            if (kept == 0) s.Roof = s.Under = null;
            CrewDebugLog.Debug(Phase, "Survey of " + _key + ": " + kept + " cell(s) in caverns.");
        }

        // The coastline bake's rock rule (Coastlines.IsRockMesh): visible, rising from the sea to 10 m above it, 40 m or more across.
        internal static bool IsRock(Collider col)
        {
            if (!col.gameObject.activeInHierarchy || col.isTrigger || !col.enabled) return false;
            int boatLayer = LayerMask.NameToLayer("BoatCapsule");
            if (boatLayer >= 0 && Physics.GetIgnoreLayerCollision(boatLayer, col.gameObject.layer)) return false;
            var r = col.GetComponent<Renderer>();
            if (r == null || !r.enabled) return false;
            var b = col.bounds;
            float size = Mathf.Max(b.size.x, b.size.z);
            return b.min.y < RockSeaLevel && b.max.y > RockSeaLevel + 10f && size >= 40f && size <= 6000f;
        }

        // ------------------------------------------------------------------ town

        private IEnumerable<GameObject> SceneRoots() => SceneRoots(_island);

        private static IEnumerable<GameObject> SceneRoots(IslandHorizon island)
        {
            var scene = IslandScenes.Of(island);
            return scene.isLoaded ? scene.GetRootGameObjects() : new GameObject[0];
        }

        private void StartTown()
        {
            var o = _island.transform.position;
            _meshes = new List<MeshFilter>();
            var all = _island.GetComponentsInChildren<MeshFilter>(true)
                .Concat(SceneRoots().SelectMany(r => r.GetComponentsInChildren<MeshFilter>(true)));
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            foreach (var mf in all)
            {
                if (!Live(mf)) continue;
                _meshes.Add(mf);
                var b = mf.sharedMesh.bounds;
                for (int k = 0; k < 8; k++)
                {
                    var corner = b.center + Vector3.Scale(b.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                    var w = mf.transform.TransformPoint(corner) - o;
                    minX = Mathf.Min(minX, w.x); maxX = Mathf.Max(maxX, w.x);
                    minZ = Mathf.Min(minZ, w.z); maxZ = Mathf.Max(maxZ, w.z);
                }
            }
            // The lattice over the whole grid (column (x - X0) * Res, row (Z1 - z) * Res), allocated only where the
            // town's meshes reach, clipped to the grid, a couple of pixels round for the closing filter.
            _fullW = (int)((_gridX1 - _survey.X0) * Res);
            _fullH = (int)((_gridZ1 - _survey.Z0) * Res);
            if (_meshes.Count == 0)
            {
                _bw = _bh = 0;
                return;
            }
            int c0 = Mathf.Clamp(Mathf.FloorToInt((minX - _survey.X0) * Res) - 2, 0, _fullW);
            int c1 = Mathf.Clamp(Mathf.CeilToInt((maxX - _survey.X0) * Res) + 2, 0, _fullW);
            int r0 = Mathf.Clamp(Mathf.FloorToInt((_gridZ1 - maxZ) * Res) - 2, 0, _fullH);
            int r1 = Mathf.Clamp(Mathf.CeilToInt((_gridZ1 - minZ) * Res) + 2, 0, _fullH);
            _bc0 = c0; _br0 = r0; _bw = Math.Max(0, c1 - c0); _bh = Math.Max(0, r1 - r0);
            _low = new bool[_bw * _bh];
            _high = new bool[_bw * _bh];
            _under = new float[_bw * _bh];
            for (int i = 0; i < _under.Length; i++) _under[i] = float.PositiveInfinity;
            CrewDebugLog.Debug(Phase, "Survey of " + _key + ": " + _meshes.Count + " town mesh(es), raster " + _bw + "x" + _bh + " px.");
        }

        private bool Live(MeshFilter mf)
        {
            if (!mf) return false;
            var m = mf.sharedMesh;
            if (m == null) return false;
            var c = mf.GetComponent<Collider>();
            if (c != null && _groundSet.Contains(c)) return false;
            if (Helper.IsMatch(mf.name)) return false;
            var r = mf.GetComponent<Renderer>();
            bool live = mf.gameObject.activeInHierarchy && ((r != null && r.enabled) || (c != null && c.enabled && !c.isTrigger));
            if (!live) return false;
            var size = Vector3.Scale(m.bounds.size, mf.transform.lossyScale);
            return Mathf.Max(Mathf.Abs(size.x), Mathf.Abs(size.z)) <= 1000f;
        }

        private bool StepTown()
        {
            var o = _island.transform.position;
            int triangles = 0;
            while (_nextMesh < _meshes.Count && triangles < TrianglesPerFrame)
            {
                var mf = _meshes[_nextMesh++];
                if (!mf || !mf.sharedMesh || _bw == 0) continue;
                triangles += DrawMesh(mf, o);
            }
            return _nextMesh >= _meshes.Count;
        }

        // The ground under a point (unknown = the floor, never below the sea), from the nearest grid cell.
        // In a cavern, its floor; roof is the rock over it (infinite under the sky).
        private float GroundAt(float x, float z, out float roof)
        {
            var s = _survey;
            int ix = Mathf.Clamp(Mathf.RoundToInt((x - s.X0) / Cell), 0, s.Nx - 1);
            int iz = Mathf.Clamp(Mathf.RoundToInt((z - s.Z0) / Cell), 0, s.Nz - 1);
            roof = float.PositiveInfinity;
            if (!s.Covered(ix, iz))
                return Mathf.Max(s.Filled(ix, iz), 0f);
            roof = s.Roof[iz * s.Nx + ix];
            float floor = s.Under[iz * s.Nx + ix];
            return float.IsNaN(floor) ? 0f : Mathf.Max(floor, 0f);
        }

        private int DrawMesh(MeshFilter mf, Vector3 o)
        {
            var m = mf.sharedMesh;
            string key = (mf.name + "~" + m.name).ToLowerInvariant();
            if (m.isReadable)
            {
                bool dock = key.Contains("dock") && !key.Contains("spring");
                var v = m.vertices;
                var t = m.triangles;
                var w = new Vector3[v.Length];
                for (int i = 0; i < v.Length; i++)
                {
                    var p = mf.transform.TransformPoint(v[i]) - o;
                    w[i] = new Vector3(p.x, RealY(p.y + o.y), p.z);
                }
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    Vector3 a = w[t[i]], b = w[t[i + 1]], c = w[t[i + 2]];
                    float top = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                    if (top <= TownMinTop) continue;
                    float above = top - GroundAt((a.x + b.x + c.x) / 3f, (a.z + b.z + c.z) / 3f, out float roof);
                    // Standing on the hill over a cavern: not in the harbour the chart shows there.
                    float bottom = Mathf.Min(a.y, Mathf.Min(b.y, c.y));
                    if (bottom > roof) continue;
                    FillTriangle(dock || above <= BuildingAboveGround ? _low : _high, a, b, c, bottom);
                    // An upright face covers no pixel: a bridge's pier may be no more than such faces.
                    LowerAlong(a, b, bottom);
                    LowerAlong(b, c, bottom);
                    LowerAlong(c, a, bottom);
                }
                return t.Length / 3;
            }
            // Not readable: its bounds, as a box seen from above.
            var bb = m.bounds;
            var corners = new List<float[]>();
            float maxY = float.MinValue, minY = float.MaxValue, sx = 0f, sz = 0f, minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int k = 0; k < 8; k++)
            {
                var corner = bb.center + Vector3.Scale(bb.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                var p = mf.transform.TransformPoint(corner) - o;
                float y = RealY(p.y + o.y);
                maxY = Mathf.Max(maxY, y);
                minY = Mathf.Min(minY, y);
                sx += p.x; sz += p.z;
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
                corners.Add(new[] { p.x, p.z });
            }
            if (Mathf.Max(maxX - minX, maxZ - minZ) > 300f || maxY < TownMinTop) return 1;
            var hull = DepthChartRules.ConvexHull(corners);
            if (hull.Length < 6) return 1;
            float aboveBox = maxY - GroundAt(sx / 8f, sz / 8f, out float over);
            if (minY > over) return 1;
            var target = m.name.ToLowerInvariant().Contains("dock") || aboveBox <= BuildingAboveGround ? _low : _high;
            // The convex outline as a fan from its first point.
            int n = hull.Length / 2;
            var first = new Vector3(hull[0], 0f, hull[1]);
            for (int j = 1; j + 1 < n; j++)
                FillTriangle(target, first, new Vector3(hull[2 * j], 0f, hull[2 * j + 1]), new Vector3(hull[2 * j + 2], 0f, hull[2 * j + 3]), minY);
            return 12;
        }

        /// <summary>
        /// Fills the pixels of the allocated raster whose centres lie in the triangle (x, z island-relative), and the
        /// pixel under each corner, so a triangle smaller than a pixel still marks one. <paramref name="bottom"/>: its lowest point.
        /// </summary>
        private void FillTriangle(bool[] mask, Vector3 a, Vector3 b, Vector3 c, float bottom)
        {
            // To raster pixels (column, row) in the allocated window.
            float ax = (a.x - _survey.X0) * Res - _bc0, ay = (_gridZ1 - a.z) * Res - _br0;
            float bx = (b.x - _survey.X0) * Res - _bc0, by = (_gridZ1 - b.z) * Res - _br0;
            float cx = (c.x - _survey.X0) * Res - _bc0, cy = (_gridZ1 - c.z) * Res - _br0;
            Mark(mask, ax, ay, bottom); Mark(mask, bx, by, bottom); Mark(mask, cx, cy, bottom);
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
            int x1 = Math.Min(_bw - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
            int y1 = Math.Min(_bh - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (Math.Abs(area) < 1e-6f) return;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float w0 = (bx - ax) * (py - ay) - (by - ay) * (px - ax);
                    float w1 = (cx - bx) * (py - by) - (cy - by) * (px - bx);
                    float w2 = (ax - cx) * (py - cy) - (ay - cy) * (px - cx);
                    bool inside = area > 0 ? w0 >= 0 && w1 >= 0 && w2 >= 0 : w0 <= 0 && w1 <= 0 && w2 <= 0;
                    if (!inside) continue;
                    mask[y * _bw + x] = true;
                    if (bottom < _under[y * _bw + x]) _under[y * _bw + x] = bottom;
                }
        }

        private void Mark(bool[] mask, float x, float y, float bottom)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
            if (ix < 0 || iy < 0 || ix >= _bw || iy >= _bh) return;
            mask[iy * _bw + ix] = true;
            if (bottom < _under[iy * _bw + ix]) _under[iy * _bw + ix] = bottom;
        }

        // Lowers the underside along an edge (x, z island-relative). It marks no town of its own.
        private void LowerAlong(Vector3 a, Vector3 b, float bottom)
        {
            float ax = (a.x - _survey.X0) * Res - _bc0, ay = (_gridZ1 - a.z) * Res - _br0;
            float bx = (b.x - _survey.X0) * Res - _bc0, by = (_gridZ1 - b.z) * Res - _br0;
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(bx - ax), Math.Abs(by - ay)) * 2f));
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps;
                int ix = (int)Math.Floor(ax + (bx - ax) * t), iy = (int)Math.Floor(ay + (by - ay) * t);
                if (ix >= 0 && iy >= 0 && ix < _bw && iy < _bh && bottom < _under[iy * _bw + ix]) _under[iy * _bw + ix] = bottom;
            }
        }

        // The underside of a pixel; one the closing filter filled in has the lowest beside it.
        private float UnderAt(int column, int row)
        {
            float own = _under[row * _bw + column];
            if (!float.IsInfinity(own)) return own;
            for (int r = Math.Max(0, row - 1); r <= Math.Min(_bh - 1, row + 1); r++)
                for (int c = Math.Max(0, column - 1); c <= Math.Min(_bw - 1, column + 1); c++)
                    own = Math.Min(own, _under[r * _bw + c]);
            return own;
        }

        // ------------------------------------------------------------------ finish

        private IslandSurvey Finish()
        {
            var s = _survey;
            var o = _island.transform.position;

            // Summit: the highest charted point (unknown = floor).
            int best = 0;
            float top = float.MinValue;
            for (int i = 0; i < s.Heights.Length; i++)
            {
                float h = float.IsNaN(s.Heights[i]) ? s.Meta.seabed_floor : s.Heights[i];
                if (h > top) { top = h; best = i; }
            }
            s.Meta.summit = new[] { s.X0 + (best % s.Nx) * Cell, s.Z0 + (best / s.Nx) * Cell, top };

            // Town: closed (dilate then erode, 3x3), classed (building over quay), cropped to what's drawn.
            s.TownRes = Res;
            if (_bw > 0 && _bh > 0)
            {
                var low = Close(_low, _bw, _bh);
                var high = Close(_high, _bw, _bh);
                int rMin = int.MaxValue, rMax = -1, cMin = int.MaxValue, cMax = -1;
                for (int r = 0; r < _bh; r++)
                    for (int c = 0; c < _bw; c++)
                        if (low[r * _bw + c] || high[r * _bw + c])
                        {
                            rMin = Math.Min(rMin, r); rMax = Math.Max(rMax, r);
                            cMin = Math.Min(cMin, c); cMax = Math.Max(cMax, c);
                        }
                if (rMax >= 0)
                {
                    s.TownW = cMax - cMin + 1;
                    s.TownH = rMax - rMin + 1;
                    s.Town = new byte[s.TownW * s.TownH];
                    s.TownUnder = new float[s.Town.Length];
                    for (int r = 0; r < s.TownH; r++)
                        for (int c = 0; c < s.TownW; c++)
                        {
                            int src = (r + rMin) * _bw + c + cMin;
                            s.Town[r * s.TownW + c] = high[src] ? (byte)2 : low[src] ? (byte)1 : (byte)0;
                            s.TownUnder[r * s.TownW + c] = high[src] || low[src] ? UnderAt(c + cMin, r + rMin) : float.PositiveInfinity;
                        }
                    s.TownX0 = s.X0 + (_bc0 + cMin) / Res;
                    s.TownZ1 = _gridZ1 - (_br0 + rMin) / Res;
                }
            }
            if (s.TownW == 0)
            {
                s.Town = new byte[0];
                s.TownX0 = s.X0;
                s.TownZ1 = _gridZ1;
            }

            // Who's ashore: the port trader, the shipyard keeper, the tavern.
            var transforms = Ashore(_island);
            var keepers = Keepers(transforms);
            foreach (var t in transforms)
            {
                string kind = null;
                if (t.GetComponent("PortDude") != null) kind = "port_trader";
                else if (IsShipyardKeeper(t, keepers)) kind = "shipyard_npc";
                else if (t.GetComponent("Tavern") != null) kind = "tavern";
                if (kind == null || s.Meta.poi.ContainsKey(kind)) continue;
                var p = t.position - o;
                s.Meta.poi[kind] = new[] { p.x, p.z };
            }
            return s;
        }

        /// <summary>Everything on the island and in its town's scene, inactive too.</summary>
        private static List<Transform> Ashore(IslandHorizon island) =>
            island.GetComponentsInChildren<Transform>(true)
                .Concat(SceneRoots(island).SelectMany(r => r.GetComponentsInChildren<Transform>(true))).ToList();

        /// <summary>The keepers the game's shipyard desks name (<see cref="ShipyardDocuments.keeper"/>).</summary>
        private static HashSet<Transform> Keepers(List<Transform> transforms) =>
            new HashSet<Transform>(transforms.Select(t => t.GetComponent<ShipyardDocuments>())
                .Where(d => d != null && d.keeper != null).Select(d => d.keeper.transform));

        /// <summary>
        /// The shipyard keeper: the one a shipyard desk names, else by name. Most are "shipyardkeeper (n)", but Fort
        /// Aestrin's is "shopkeeper (shipyard)".
        /// </summary>
        private static bool IsShipyardKeeper(Transform t, HashSet<Transform> keepers)
        {
            if (keepers.Contains(t)) return true;
            var n = t.name.ToLowerInvariant();
            return n.Contains("keeper") && n.Contains("shipyard");
        }

        /// <summary>
        /// Does the island's town, as loaded now, have a shipyard keeper? A survey kept from before he could be found
        /// lacks him, and is taken again when the vessel lies there.
        /// </summary>
        internal static bool ShowsShipyard(IslandHorizon island)
        {
            if (island == null) return false;
            var transforms = Ashore(island);
            var keepers = Keepers(transforms);
            return transforms.Any(t => IsShipyardKeeper(t, keepers));
        }

        private static bool[] Close(bool[] mask, int w, int h) => Filter(Filter(mask, w, h, true), w, h, false);

        // A 3x3 max (dilate) or min (erode) filter; outside the raster counts as empty for dilation, as full for erosion
        // (as an image filter at the edge keeps it).
        private static bool[] Filter(bool[] src, int w, int h, bool max)
        {
            var row = new bool[src.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    bool v = src[y * w + x];
                    bool l = x > 0 ? src[y * w + x - 1] : v, r = x < w - 1 ? src[y * w + x + 1] : v;
                    row[y * w + x] = max ? v | l | r : v & l & r;
                }
            var dst = new bool[src.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    bool v = row[y * w + x];
                    bool u = y > 0 ? row[(y - 1) * w + x] : v, d = y < h - 1 ? row[(y + 1) * w + x] : v;
                    dst[y * w + x] = max ? v | u | d : v & u & d;
                }
            return dst;
        }

        // ------------------------------------------------------------------ tides and region

        // The tides there now, kept with the survey; a chart looks them up again when it's drawn (SimpleTidesBridge.For).
        private static void NoteTides(IslandSurveyMeta meta)
        {
            meta.tides_mod = SimpleTidesBridge.Installed;
            if (SimpleTidesBridge.TryRegion(meta.region, out float magnitude, out float offset))
            {
                meta.tide_magnitude = magnitude;
                meta.tide_offset = offset;
            }
            meta.island_offset = SimpleTidesBridge.IslandOffset(meta.island);
        }

        private static string RegionName()
        {
            try
            {
                var blender = UnityEngine.Object.FindObjectOfType<RegionBlender>();
                var region = blender != null ? AccessTools.Field(typeof(RegionBlender), "currentTargetRegion")?.GetValue(blender) as Component : null;
                return region != null ? region.name : "-";
            }
            catch
            {
                return "-";
            }
        }
    }
}
