using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.AI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the mod reads from the active boat, in the form it reads it, so a problem on a modded vessel can be
    /// looked at (and rebuilt in the harness) without that mod:
    ///  - walk: every collider under the walk collider, its transform and shape (mesh triangles when readable), and
    ///    why the proxy left it out, if it did;
    ///  - proxy and nav: the proxy's counts and the baked NavMesh's triangles, which is what the crew walk on;
    ///  - stations: every control the station scan looks at, the verdict, and where the crew stand to work it;
    ///  - tree: the boat's objects with their components and those components' plain fields (physics, rudder,
    ///    sails, mod components we don't know about);
    ///  - physics: the hull's rigidbody and every joint, also in the tree, gathered for convenience;
    ///  - origin: which assemblies (and so which plugins) the boat's components come from.
    /// Collision and navigation geometry only: never the visual meshes or textures.
    ///
    /// Frames: walk colliders, NavMesh and stand spots are in the walk collider's frame (the proxy mirrors it);
    /// anchors, requested spots and the tree are boat-local (the world boat). The two match on every vanilla boat.
    /// "hash" covers the structure (walk collider paths, types and verdicts, station verdicts, object paths and
    /// component types), not transforms or live values, so the same boat gives the same hash whenever it is taken.
    /// Switching a boat part option changes it (different colliders are active).
    /// </summary>
    internal sealed class VesselBlueprint
    {
        internal const int FormatVersion = 1;

        // Budgets: past these a section stops and says so ("truncated": true).
        private const int MaxWalkTriangles = 60000;
        private const int MaxNavTriangles = 40000;
        private const int MaxTreeNodes = 4000;
        private const int MaxTreeChars = 1500000;
        private const int MaxFieldsPerComponent = 48;
        private const int MaxArrayItems = 16;
        private const int MaxStringLength = 96;

        internal string Json;
        internal string Obj;
        internal string Hash;
        internal string VesselName;
        internal string VesselKey;
        internal string TimingJson;
        internal DateTime CapturedLocal;
        internal int WalkColliders, WalkSkipped, WalkTriangles, NavTriangles, Stations, StationsRejected, TreeNodes;
        internal bool NavBaked;

        internal string Summary =>
            "vessel blueprint " + Hash + ": " + VesselName + ", walk colliders " + WalkColliders + " (" + WalkSkipped + " left out, "
            + WalkTriangles + " mesh triangles), NavMesh " + (NavBaked ? NavTriangles + " triangles" : "not baked")
            + ", stations " + Stations + " (" + StationsRejected + " rejected), " + TreeNodes + " objects";

        /// <summary>Takes the active vessel's blueprint for a report, or null (with the reason logged) when there is no vessel.</summary>
        internal static VesselBlueprint Capture() => Capture("report", prepare: true, withPreview: true);

        /// <summary>
        /// Takes the active vessel's blueprint, or null (with the reason logged) when there is no vessel.
        /// <paramref name="prepare"/> lets the crew runtime bake the boat's NavMesh first if it hasn't; without it the
        /// blueprint takes what is there. <paramref name="withPreview"/> also builds the OBJ preview.
        /// </summary>
        internal static VesselBlueprint Capture(string reason, bool prepare, bool withPreview)
        {
            var job = Begin(reason, prepare, withPreview, sliceMs: 0);
            while (job != null && !job.Step())
            {
            }
            return job?.Result;
        }

        /// <summary>
        /// Starts taking the active vessel's blueprint a slice at a time (<see cref="Job.Step"/>, one call per frame),
        /// each slice stopping once it has run <paramref name="sliceMs"/> (0: all in one). Null when there is no vessel.
        /// </summary>
        internal static Job Begin(string reason, bool prepare, bool withPreview, double sliceMs) => Begin(reason, prepare, withPreview, sliceMs, null);

        /// <summary>The same for one of the Captain's other ships: no crew walk on her, so there is no NavMesh and there are no work spots.</summary>
        internal static Job BeginFor(Transform topBoat, string reason, double sliceMs)
        {
            var context = CrewBoatContextResolver.ResolveFor(topBoat);
            return context == null ? null : Begin(reason, false, false, sliceMs, context);
        }

        private static Job Begin(string reason, bool prepare, bool withPreview, double sliceMs, CrewBoatContext other)
        {
            try
            {
                var context = other;
                ProxyBoat proxy = null;
                ProxyNavMeshNavigationProvider nav = null;
                IReadOnlyList<CrewStation> stations = null;
                if (other == null)
                    CrewNavigationCoordinator.Instance.GetBlueprintInputs(prepare, out context, out proxy, out nav, out stations);
                if (context == null || !context.TopBoat)
                {
                    CrewDebugLog.Info("Blueprint", "No active vessel to take a blueprint of.");
                    return null;
                }
                string key = other != null ? VesselIdentity.KeyFor(other.TopBoat) : VirtualCrewManager.Instance?.CurrentVesselKey;
                return new Job(new Builder(context, proxy, nav, stations, reason, withPreview, key), sliceMs);
            }
            catch (Exception e)
            {
                CrewDebugLog.Error("Blueprint", "Could not take a vessel blueprint: " + e);
                return null;
            }
        }

        /// <summary>A blueprint being taken in slices. <see cref="Result"/> is set (or left null on failure) once done.</summary>
        internal sealed class Job
        {
            private readonly Builder _builder;
            private readonly IEnumerator<string> _steps;
            private readonly System.Diagnostics.Stopwatch _slice;
            private readonly Dictionary<string, double> _ms = new Dictionary<string, double>();
            private double _total, _longest;
            private int _slices;

            internal VesselBlueprint Result { get; private set; }
            internal bool Done { get; private set; }

            internal Job(Builder builder, double sliceMs)
            {
                _builder = builder;
                _slice = builder.Slice;
                builder.SliceMs = sliceMs > 0 ? sliceMs : double.MaxValue;
                _steps = builder.Steps().GetEnumerator();
            }

            /// <summary>Runs one slice; true when the blueprint is finished (or failed).</summary>
            internal bool Step()
            {
                if (Done)
                    return true;
                try
                {
                    _slice.Reset();
                    _slice.Start();
                    bool more = _steps.MoveNext();
                    double ms = _slice.Elapsed.TotalMilliseconds;
                    _slices++;
                    _total += ms;
                    _longest = Math.Max(_longest, ms);
                    if (more)
                    {
                        string section = _steps.Current ?? "?";
                        _ms.TryGetValue(section, out double sum);
                        _ms[section] = sum + ms;
                        return false;
                    }
                    var timing = DiagJson.Object();
                    foreach (var pair in _ms)
                        timing.Num(pair.Key, pair.Value, 1);
                    timing.Num("total", _total, 1).Num("longestSlice", _longest, 1).Int("slices", _slices);
                    Result = _builder.Finish(timing.ToString());
                }
                catch (Exception e)
                {
                    CrewDebugLog.Error("Blueprint", "Could not take a vessel blueprint: " + e);
                    Result = null;
                }
                Done = true;
                return true;
            }
        }

        internal sealed class Builder
        {
            internal readonly System.Diagnostics.Stopwatch Slice = new System.Diagnostics.Stopwatch();
            internal double SliceMs = double.MaxValue;
            private bool OverSlice => Slice.Elapsed.TotalMilliseconds > SliceMs;
            private string _vesselJson, _walkJson, _proxyJson, _navJson, _stationsJson, _treeJson, _physicsJson, _originJson;
            private readonly CrewBoatContext _ctx;
            private readonly ProxyBoat _proxy;
            private readonly ProxyNavMeshNavigationProvider _nav;
            private readonly IReadOnlyList<CrewStation> _stations;
            private readonly VesselBlueprint _bp = new VesselBlueprint();
            private readonly StringBuilder _structure = new StringBuilder(64 * 1024);
            private readonly StringBuilder _obj = new StringBuilder(256 * 1024);
            private int _objVertex = 1;
            private readonly Dictionary<Assembly, int> _assemblies = new Dictionary<Assembly, int>();

            private readonly string _reason, _key;
            private readonly bool _preview;

            internal Builder(CrewBoatContext ctx, ProxyBoat proxy, ProxyNavMeshNavigationProvider nav, IReadOnlyList<CrewStation> stations,
                string reason, bool preview, string key)
            {
                _key = key;
                _ctx = ctx;
                _proxy = proxy;
                _nav = nav;
                _stations = stations ?? new List<CrewStation>();
                _reason = reason;
                _preview = preview;
            }

            // Each yield ends a slice and names the section it worked on.
            internal IEnumerable<string> Steps()
            {
                var mgr = VirtualCrewManager.Instance;
                _bp.CapturedLocal = DateTime.Now;
                _bp.VesselKey = _key;
                _bp.VesselName = mgr?.Vessels.DisplayName(_key) ?? _ctx.TopBoat.name;
                _obj.Append("# Virtual Crew vessel blueprint preview: walk colliders kept for the NavMesh, and the NavMesh.\n")
                    .Append("# x is mirrored for OBJ's right-handed axes.\n");

                _vesselJson = Vessel(mgr);
                foreach (var _ in Walk())
                    yield return "walk";
                yield return "walk";
                _proxyJson = Proxy();
                _navJson = Nav();
                yield return "nav";
                _stationsJson = Stations();
                yield return "stations";
                foreach (var _ in Tree())
                    yield return "tree";
                yield return "tree";
                _physicsJson = Physics();
                _originJson = Origin();
            }

            internal VesselBlueprint Finish(string timingJson)
            {
                _bp.TimingJson = timingJson;
                string vessel = _vesselJson, walk = _walkJson, proxy = _proxyJson, nav = _navJson, stations = _stationsJson,
                    tree = _treeJson, physics = _physicsJson, origin = _originJson;
                _bp.Hash = BlueprintGeometry.Hash(_structure.ToString());
                _bp.Json = DiagJson.Object()
                    .Int("v", FormatVersion).Str("hash", _bp.Hash)
                    .Str("mod", Plugin.PLUGIN_VERSION).Str("game", Application.version)
                    .Str("captured", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")).Str("reason", _reason)
                    .Raw("ms", _bp.TimingJson)
                    .Raw("vessel", vessel).Raw("origin", origin).Raw("walk", walk).Raw("proxy", proxy).Raw("nav", nav)
                    .Raw("stations", stations).Raw("physics", physics).Raw("tree", tree)
                    .ToString();
                _bp.Obj = _preview ? _obj.ToString() : null;
                return _bp;
            }

            // ---------- vessel ----------

            private string Vessel(VirtualCrewManager mgr)
            {
                var top = _ctx.TopBoat;
                var refs = top.GetComponent<BoatRefs>();
                return DiagJson.Object()
                    .Str("key", _key).Str("name", _bp.VesselName)
                    .Str("top", top.name).Str("world", _ctx.WorldBoat ? CrewStationScanner.GetPath(_ctx.WorldBoat, top) : null)
                    .Str("walkCol", _ctx.WalkCol ? _ctx.WalkCol.name : null)
                    .Str("scene", top.gameObject.scene.name).Int("sceneIndex", _ctx.SaveSceneIndex)
                    .Bool("embarked", _ctx.PlayerEmbarked)
                    .Bool("boatRefs", refs != null).Int("masts", refs != null && refs.masts != null ? refs.masts.Length : -1)
                    .ToString();
            }

            // ---------- walk colliders ----------

            private IEnumerable<bool> Walk()
            {
                var root = _ctx.WalkCol;
                _walkJson = "null";
                if (!root)
                    yield break;

                var colliders = root.GetComponentsInChildren<Collider>(true);
                var meshIds = new Dictionary<Mesh, int>();
                var meshes = new List<Mesh>();
                var meshesWanted = new HashSet<int>();
                var list = new StringBuilder(colliders.Length * 160).Append('[');
                int shipItems = 0, notBoat = 0, triangles = 0, written = 0;
                bool truncated = false;
                Matrix4x4 toRoot = root.worldToLocalMatrix;

                foreach (var c in colliders)
                {
                    if (OverSlice)
                        yield return true;
                    if (!c)
                        continue;
                    // The player (who stands on the walk collider) and our own objects are not the boat.
                    if (c is CharacterController || IsOurs(c.transform, root))
                    {
                        notBoat++;
                        continue;
                    }
                    string skip = ProxyBoatBuilder.SkipReason(c) ?? ProxyBoatBuilder.CopyFailReason(c);
                    // Cargo and other items aboard are the save, not the boat.
                    if (skip == "ship item")
                    {
                        shipItems++;
                        continue;
                    }
                    // Switched-off parts (the other options of a boat part) keep their entry but not their triangles.
                    bool wantTriangles = skip != "inactive" && skip != "disabled";

                    Matrix4x4 m = toRoot * c.transform.localToWorldMatrix;
                    string path = CrewStationScanner.GetPath(c.transform, root);
                    var json = DiagJson.Object().Str("p", path).Str("t", c.GetType().Name).Int("l", c.gameObject.layer);
                    if (skip != null)
                        json.Str("skip", skip);
                    json.Raw("m", BlueprintGeometry.Matrix(m));
                    // Not the transform: doors and other moving parts would change the hash.
                    _structure.Append("W|").Append(path).Append('|').Append(c.GetType().Name).Append('|').Append(skip).Append('\n');

                    switch (c)
                    {
                        case BoxCollider box:
                            json.Raw("c", BlueprintGeometry.Vec(box.center)).Raw("size", BlueprintGeometry.Vec(box.size));
                            if (skip == null)
                                AddBoxToObj("box " + path, box.center, box.size, m);
                            break;
                        case SphereCollider sphere:
                            json.Raw("c", BlueprintGeometry.Vec(sphere.center)).Num("r", sphere.radius, 3);
                            if (skip == null)
                                AddBoxToObj("sphere " + path, sphere.center, Vector3.one * sphere.radius * 2f, m);
                            break;
                        case CapsuleCollider capsule:
                            json.Raw("c", BlueprintGeometry.Vec(capsule.center)).Num("r", capsule.radius, 3).Num("h", capsule.height, 3).Int("dir", capsule.direction);
                            if (skip == null)
                            {
                                Vector3 size = Vector3.one * capsule.radius * 2f;
                                size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
                                AddBoxToObj("capsule " + path, capsule.center, size, m);
                            }
                            break;
                        case MeshCollider meshCollider:
                            json.Bool("convex", meshCollider.convex);
                            var mesh = meshCollider.sharedMesh;
                            if (mesh)
                            {
                                if (!meshIds.TryGetValue(mesh, out int id))
                                {
                                    id = meshes.Count;
                                    meshIds[mesh] = id;
                                    meshes.Add(mesh);
                                }
                                if (wantTriangles)
                                    meshesWanted.Add(id);
                                json.Int("mesh", id);
                                if (skip == null && mesh.isReadable)
                                    AddMeshToObj("mesh " + path, mesh, m);
                            }
                            break;
                    }

                    if (written++ > 0)
                        list.Append(',');
                    list.Append(json.ToString());
                    if (skip != null)
                        _bp.WalkSkipped++;
                }

                var meshJson = new List<string>(meshes.Count);
                for (int i = 0; i < meshes.Count; i++)
                {
                    if (OverSlice)
                        yield return true;
                    meshJson.Add(meshes[i] ? MeshJson(meshes[i], meshesWanted.Contains(i), ref triangles, ref truncated) : "null");
                }

                _bp.WalkColliders = written;
                _bp.WalkTriangles = triangles;
                _walkJson = DiagJson.Object()
                    .Str("root", root.name).Int("shipItemColliders", shipItems).Int("notBoatColliders", notBoat).Bool("truncated", truncated)
                    .Raw("colliders", list.Append(']').ToString())
                    .Raw("meshes", "[" + string.Join(",", meshJson.ToArray()) + "]")
                    .ToString();
            }

            private static bool IsOurs(Transform t, Transform root)
            {
                for (var current = t; current && current != root; current = current.parent)
                    if (current.name.StartsWith("VC_", StringComparison.Ordinal) || current.name.StartsWith("OVRPlayerController", StringComparison.Ordinal)
                        || current.GetComponent<CharacterController>() != null)
                        return true;
                return false;
            }

            private static string MeshJson(Mesh mesh, bool wanted, ref int triangles, ref bool truncated)
            {
                var json = DiagJson.Object().Str("n", mesh.name).Int("vc", mesh.vertexCount).Bool("readable", mesh.isReadable);
                // An unreadable mesh can't be read back (Unity logs an error if we try); the NavMesh still shows its walkable part.
                if (!mesh.isReadable || !wanted)
                    return json.ToString();

                int[] indices = mesh.triangles;
                json.Int("tc", indices.Length / 3);
                if (triangles + indices.Length / 3 > MaxWalkTriangles)
                {
                    truncated = true;
                    return json.Bool("omitted", true).ToString();
                }
                triangles += indices.Length / 3;
                return json.Raw("v", BlueprintGeometry.FlatVectors(mesh.vertices)).Raw("t", BlueprintGeometry.Ints(indices)).ToString();
            }

            private void AddBoxToObj(string name, Vector3 center, Vector3 size, Matrix4x4 m)
            {
                if (!_preview)
                    return;
                BlueprintGeometry.Box(center, size, m, out var vertices, out var indices);
                BlueprintGeometry.AppendObjGroup(_obj, "walk " + name, vertices, indices, ref _objVertex);
            }

            private void AddMeshToObj(string name, Mesh mesh, Matrix4x4 m)
            {
                if (!_preview)
                    return;
                var vertices = mesh.vertices.Select(v => m.MultiplyPoint3x4(v)).ToList();
                BlueprintGeometry.AppendObjGroup(_obj, "walk " + name, vertices, mesh.triangles, ref _objVertex);
            }

            // ---------- proxy and NavMesh ----------

            private string Proxy()
            {
                if (_proxy == null)
                    return "null";
                return DiagJson.Object()
                    .Int("sources", _proxy.SourceColliderCount).Int("copied", _proxy.CopiedColliderCount)
                    .Int("skipped", _proxy.SkippedColliderCount)
                    .Raw("boundsSize", BlueprintGeometry.Vec(_proxy.Bounds.size))
                    .Raw("boundsCenter", BlueprintGeometry.Vec(_proxy.Root.transform.InverseTransformPoint(_proxy.Bounds.center)))
                    .ToString();
            }

            private string Nav()
            {
                var settings = DiagJson.Object()
                    .Num("radius", ProxyNavMeshNavigationProvider.AgentRadius, 3).Num("height", ProxyNavMeshNavigationProvider.AgentHeight, 3)
                    .Num("climb", ProxyNavMeshNavigationProvider.AgentClimb, 3).Num("slope", ProxyNavMeshNavigationProvider.AgentSlope, 1)
                    .Num("minRegion", ProxyNavMeshNavigationProvider.MinRegionArea, 3).ToString();
                _bp.NavBaked = _nav != null && _proxy != null;
                if (!_bp.NavBaked)
                    return DiagJson.Object().Bool("baked", false).Raw("settings", settings).ToString();

                // The triangulation holds every NavMesh loaded (the shore's too); the proxy sits far from all of them.
                var triangulation = NavMesh.CalculateTriangulation();
                Bounds bounds = _proxy.Bounds;
                bounds.Expand(8f);
                Transform root = _proxy.Root.transform;
                BlueprintGeometry.KeepTriangles(triangulation.vertices, triangulation.indices, bounds.Contains,
                    root.InverseTransformPoint, out var vertices, out var indices);

                int count = indices.Count / 3;
                bool truncated = count > MaxNavTriangles;
                _bp.NavTriangles = count;
                var json = DiagJson.Object().Bool("baked", true).Raw("settings", settings).Int("tc", count).Bool("truncated", truncated);
                if (!truncated)
                {
                    json.Raw("v", BlueprintGeometry.FlatVectors(vertices)).Raw("t", BlueprintGeometry.Ints(indices));
                    if (_preview)
                        BlueprintGeometry.AppendObjGroup(_obj, "navmesh", vertices, indices, ref _objVertex);
                }
                return json.ToString();
            }

            // ---------- stations ----------

            private string Stations()
            {
                var boat = _ctx.WorldBoat;
                if (!boat)
                    return "[]";

                var byControl = new Dictionary<Component, CrewStation>();
                foreach (var s in _stations)
                    if (s?.Control)
                        byControl[s.Control] = s;

                var items = new List<string>();
                var seen = new HashSet<CrewStation>();
                foreach (var candidate in CrewStationScanner.Candidates(boat))
                {
                    Component control = candidate.Key;
                    string reject = CrewStationScanner.RejectReason(control);
                    string path = CrewStationScanner.GetPath(control.transform, boat);
                    var json = DiagJson.Object().Str("type", candidate.Value).Str("p", path).Str("comp", control.GetType().FullName);
                    if (reject != null)
                    {
                        json.Str("reject", reject);
                        _bp.StationsRejected++;
                    }
                    json.Raw("anchor", BlueprintGeometry.Vec(boat.InverseTransformPoint(control.transform.position)))
                        .Raw("rot", BlueprintGeometry.Quat(Quaternion.Inverse(boat.rotation) * control.transform.rotation));
                    if (control is GPButtonRopeWinch winch && winch.rope)
                        json.Str("rope", winch.rope.GetType().Name).Str("ropePath", CrewStationScanner.GetPath(winch.rope.transform, boat));

                    if (byControl.TryGetValue(control, out var station))
                    {
                        seen.Add(station);
                        AppendStation(json, station);
                    }
                    else if (reject == null)
                        json.Str("note", "live, but no station (scan not run since)");
                    _structure.Append("S|").Append(candidate.Value).Append('|').Append(path).Append('|').Append(reject).Append('\n');
                    items.Add(json.ToString());
                }

                // Stations from anywhere else (none today, but a future source shouldn't vanish from the blueprint).
                foreach (var s in _stations)
                    if (s != null && !seen.Contains(s))
                    {
                        var json = DiagJson.Object().Str("type", s.TypeName).Str("p", s.TransformPath);
                        AppendStation(json, s);
                        items.Add(json.ToString());
                    }

                _bp.Stations = _stations.Count;
                return "[" + string.Join(",", items.ToArray()) + "]";
            }

            private static void AppendStation(DiagJson json, CrewStation s)
            {
                json.Str("id", s.Id).Str("key", s.StableKey)
                    .Raw("stand", BlueprintGeometry.Vec(s.ProjectedLocalStand))
                    .Raw("requested", BlueprintGeometry.Vec(s.RequestedLocalStand))
                    .Raw("facing", BlueprintGeometry.Quat(s.LocalRotation))
                    .Bool("projected", s.Projected).Bool("custom", s.HasCustomLocation);
            }

            // ---------- object tree ----------

            private IEnumerable<bool> Tree()
            {
                var sb = new StringBuilder(256 * 1024).Append('[');
                int nodes = 0, items = 0;
                bool truncated = false;
                var stack = new Stack<Transform>();
                stack.Push(_ctx.TopBoat);
                while (stack.Count > 0)
                {
                    if (OverSlice)
                        yield return true;
                    var t = stack.Pop();
                    if (!t)
                        continue;
                    // Our own objects, and the player's rig (which rides along while they are aboard), are not the boat.
                    if (t.name.StartsWith("VC_", StringComparison.Ordinal) || t.name.StartsWith("OVRPlayerController", StringComparison.Ordinal)
                        || t.GetComponent<Camera>() != null || t.GetComponent<CharacterController>() != null)
                        continue;
                    if (t != _ctx.TopBoat && (t.GetComponent<ShipItem>() != null || t.GetComponent<ItemRigidbody>() != null))
                    {
                        items++;
                        continue;
                    }
                    if (nodes >= MaxTreeNodes || sb.Length > MaxTreeChars)
                    {
                        truncated = true;
                        break;
                    }

                    if (nodes++ > 0)
                        sb.Append(',');
                    AppendNode(sb, t);
                    for (int i = t.childCount - 1; i >= 0; i--)
                        stack.Push(t.GetChild(i));
                }
                _bp.TreeNodes = nodes;
                _treeJson = DiagJson.Object().Int("nodes", nodes).Int("shipItems", items).Bool("truncated", truncated)
                    .Raw("objects", sb.Append(']').ToString()).ToString();
            }

            private void AppendNode(StringBuilder sb, Transform t)
            {
                string path = t == _ctx.TopBoat ? "" : CrewStationScanner.GetPath(t, _ctx.TopBoat);
                var comps = new List<string>();
                _structure.Append("T|").Append(path);
                foreach (var c in t.GetComponents<Component>())
                {
                    if (c == null)
                    {
                        // A missing script: its type is gone, which is itself worth knowing.
                        comps.Add("{\"t\":\"(missing script)\"}");
                        _structure.Append("|?");
                        continue;
                    }
                    if (c is Transform)
                        continue;
                    Type type = c.GetType();
                    _structure.Append('|').Append(type.FullName);
                    Count(type.Assembly);
                    comps.Add(ComponentJson(c, type));
                }
                _structure.Append('\n');

                var json = DiagJson.Object().Str("p", path);
                if (!t.gameObject.activeSelf)
                    json.Bool("off", true);
                json.Int("l", t.gameObject.layer);
                if (!t.CompareTag("Untagged"))
                    json.Str("tag", t.tag);
                json.Raw("x", "[" + BlueprintGeometry.Vec(t.localPosition) + "," + BlueprintGeometry.Quat(t.localRotation) + ","
                               + BlueprintGeometry.Vec(t.localScale) + "]");
                json.Raw("c", "[" + string.Join(",", comps.ToArray()) + "]");
                sb.Append(json.ToString());
            }

            private void Count(Assembly assembly)
            {
                _assemblies.TryGetValue(assembly, out int n);
                _assemblies[assembly] = n + 1;
            }

            private static string ComponentJson(Component c, Type type)
            {
                var json = DiagJson.Object().Str("t", IsGameOrUnity(type.Assembly) ? type.Name : type.FullName);
                if (c is Behaviour behaviour && !behaviour.enabled)
                    json.Bool("off", true);

                switch (c)
                {
                    case Rigidbody rb:
                        return RigidbodyFields(json, rb).ToString();
                    case Joint joint:
                        return JointFields(json, joint).ToString();
                    case Collider collider:
                        if (!collider.enabled) json.Bool("off", true);
                        if (collider.isTrigger) json.Bool("trigger", true);
                        return json.ToString();
                }

                Assembly asm = type.Assembly;
                if (IsUnity(asm) || asm == typeof(VesselBlueprint).Assembly)
                    return json.ToString();
                if (!IsGameOrUnity(asm))
                    json.Str("asm", asm.GetName().Name);
                string fields = Fields(c, type);
                if (fields != null)
                    json.Raw("f", fields);
                return json.ToString();
            }

            private static DiagJson RigidbodyFields(DiagJson json, Rigidbody rb) =>
                json.Num("mass", rb.mass, 3).Raw("com", BlueprintGeometry.Vec(rb.centerOfMass))
                    .Raw("inertia", BlueprintGeometry.Vec(rb.inertiaTensor)).Raw("inertiaRot", BlueprintGeometry.Quat(rb.inertiaTensorRotation))
                    .Num("drag", rb.drag, 4).Num("angularDrag", rb.angularDrag, 4).Num("maxAngularVelocity", rb.maxAngularVelocity, 3)
                    .Bool("kinematic", rb.isKinematic).Bool("gravity", rb.useGravity).Str("interp", rb.interpolation.ToString())
                    .Str("constraints", rb.constraints.ToString());

            private static DiagJson JointFields(DiagJson json, Joint joint)
            {
                json.Str("connected", joint.connectedBody ? joint.connectedBody.name : null)
                    .Raw("anchor", BlueprintGeometry.Vec(joint.anchor)).Raw("axis", BlueprintGeometry.Vec(joint.axis))
                    .Num("breakForce", joint.breakForce, 1);
                if (joint is HingeJoint hinge)
                {
                    json.Bool("useLimits", hinge.useLimits).Num("min", hinge.limits.min, 2).Num("max", hinge.limits.max, 2)
                        .Bool("useSpring", hinge.useSpring).Num("spring", hinge.spring.spring, 3).Num("damper", hinge.spring.damper, 3)
                        .Num("target", hinge.spring.targetPosition, 2)
                        .Bool("useMotor", hinge.useMotor).Num("motorForce", hinge.motor.force, 2).Num("motorVelocity", hinge.motor.targetVelocity, 2);
                }
                else if (joint is ConfigurableJoint cj)
                {
                    json.Str("motion", cj.xMotion + "," + cj.yMotion + "," + cj.zMotion)
                        .Str("angular", cj.angularXMotion + "," + cj.angularYMotion + "," + cj.angularZMotion)
                        .Num("lowX", cj.lowAngularXLimit.limit, 2).Num("highX", cj.highAngularXLimit.limit, 2)
                        .Num("y", cj.angularYLimit.limit, 2).Num("z", cj.angularZLimit.limit, 2);
                }
                return json;
            }

            // ---------- plain fields of game and mod components ----------

            private static readonly Dictionary<Type, FieldInfo[]> FieldCache = new Dictionary<Type, FieldInfo[]>();

            private static string Fields(Component c, Type type)
            {
                var fields = SerializedFields(type);
                if (fields.Length == 0)
                    return null;
                var json = DiagJson.Object();
                int written = 0;
                foreach (var f in fields)
                {
                    if (written >= MaxFieldsPerComponent)
                        break;
                    object value;
                    try { value = f.GetValue(c); }
                    catch { continue; }
                    string raw = Value(value, f.FieldType, 0);
                    if (raw == null)
                        continue;
                    json.Raw(f.Name, raw);
                    written++;
                }
                return written == 0 ? null : json.ToString();
            }

            // What Unity serializes: public fields and [SerializeField] ones, up to the first Unity base class.
            private static FieldInfo[] SerializedFields(Type type)
            {
                if (FieldCache.TryGetValue(type, out var cached))
                    return cached;
                var list = new List<FieldInfo>();
                var seen = new HashSet<string>();
                for (Type t = type; t != null && !IsUnity(t.Assembly) && t != typeof(object); t = t.BaseType)
                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (f.IsNotSerialized || (!f.IsPublic && !f.IsDefined(typeof(SerializeField), false)))
                            continue;
                        if (seen.Add(f.Name))
                            list.Add(f);
                    }
                return FieldCache[type] = list.ToArray();
            }

            // A field's value as JSON, or null to leave the field out (types we don't describe).
            private static string Value(object value, Type type, int depth)
            {
                if (typeof(UnityEngine.Object).IsAssignableFrom(type))
                {
                    var obj = value as UnityEngine.Object;
                    if (!obj)
                        return "null";
                    return Quote(obj.name + " (" + obj.GetType().Name + ")");
                }
                if (value == null)
                    return "null";
                switch (value)
                {
                    case bool b: return b ? "true" : "false";
                    case float f: return BlueprintGeometry.Num(f, 4);
                    case double d: return BlueprintGeometry.Num(d, 4);
                    case int i: return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    case long l: return l.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    case short s: return s.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    case byte by: return by.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    case string str: return Quote(str.Length > MaxStringLength ? str.Substring(0, MaxStringLength) + "…" : str);
                    case Enum e: return Quote(e.ToString());
                    case Vector3 v3: return BlueprintGeometry.Vec(v3);
                    case Vector2 v2: return "[" + BlueprintGeometry.Num(v2.x) + "," + BlueprintGeometry.Num(v2.y) + "]";
                    case Quaternion q: return BlueprintGeometry.Quat(q);
                    case AnimationCurve curve: return CurveJson(curve);
                }
                if (depth == 0 && value is IList list && !(value is string))
                {
                    Type element = type.IsArray ? type.GetElementType() : type.IsGenericType ? type.GetGenericArguments()[0] : typeof(object);
                    var parts = new List<string>();
                    for (int i = 0; i < list.Count && i < MaxArrayItems; i++)
                    {
                        string part = Value(list[i], element, 1);
                        if (part == null)
                            return null;
                        parts.Add(part);
                    }
                    return "{\"n\":" + list.Count + ",\"items\":[" + string.Join(",", parts.ToArray()) + "]}";
                }
                return null;
            }

            private static string CurveJson(AnimationCurve curve)
            {
                var keys = curve.keys;
                var parts = new List<string>();
                for (int i = 0; i < keys.Length && i < MaxArrayItems; i++)
                    parts.Add("[" + BlueprintGeometry.Num(keys[i].time, 4) + "," + BlueprintGeometry.Num(keys[i].value, 4) + "]");
                return "{\"curve\":[" + string.Join(",", parts.ToArray()) + "]}";
            }

            private static string Quote(string s)
            {
                var sb = new StringBuilder(s.Length + 2);
                DiagJson.AppendString(sb, s);
                return sb.ToString();
            }

            // ---------- physics ----------

            private string Physics()
            {
                var top = _ctx.TopBoat;
                var rb = top.GetComponent<Rigidbody>();
                var joints = top.GetComponentsInChildren<Joint>(true)
                    .Where(j => !j.name.StartsWith("VC_", StringComparison.Ordinal) && j.GetComponentInParent<ShipItem>() == null)
                    .Select(j => JointFields(DiagJson.Object().Str("p", CrewStationScanner.GetPath(j.transform, top)).Str("t", j.GetType().Name), j).ToString())
                    .ToArray();
                return DiagJson.Object()
                    .Raw("rigidbody", rb != null ? RigidbodyFields(DiagJson.Object(), rb).ToString() : "null")
                    .Raw("joints", "[" + string.Join(",", joints) + "]")
                    .ToString();
            }

            // ---------- origin ----------

            private string Origin()
            {
                var plugins = new Dictionary<Assembly, BepInEx.PluginInfo>();
                foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                    if (info.Instance != null)
                        plugins[info.Instance.GetType().Assembly] = info;

                var items = new List<string>();
                foreach (var pair in _assemblies.OrderByDescending(p => p.Value))
                {
                    var asm = pair.Key;
                    if (IsUnity(asm))
                        continue;
                    var name = asm.GetName();
                    var json = DiagJson.Object().Str("asm", name.Name).Str("ver", name.Version?.ToString()).Int("components", pair.Value);
                    if (plugins.TryGetValue(asm, out var plugin))
                        json.Str("plugin", plugin.Metadata.Name).Str("guid", plugin.Metadata.GUID).Str("pluginVer", plugin.Metadata.Version.ToString());
                    else if (asm.GetName().Name == "Assembly-CSharp")
                        json.Str("plugin", "(game)");
                    items.Add(json.ToString());
                }
                return "[" + string.Join(",", items.ToArray()) + "]";
            }

            private static bool IsUnity(Assembly asm)
            {
                string name = asm.GetName().Name;
                return name.StartsWith("UnityEngine", StringComparison.Ordinal) || name.StartsWith("Unity.", StringComparison.Ordinal)
                       || name == "mscorlib" || name == "System" || name.StartsWith("System.", StringComparison.Ordinal);
            }

            private static bool IsGameOrUnity(Assembly asm) => IsUnity(asm) || asm.GetName().Name == "Assembly-CSharp";
        }
    }
}
