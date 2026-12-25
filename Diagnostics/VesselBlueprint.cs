using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.AI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the mod makes of the active boat, so a problem on a modded vessel can be looked at without that mod. The boat
    /// herself (objects, colliders with their shapes, joints, components and the mods they are from) is in Black Box's own
    /// blueprint, in a report's game/blueprints/; paths here are the same as there. This has:
    ///  - walk: every collider under the walk collider, and why the proxy left it out, if it did;
    ///  - proxy and nav: the proxy's counts and the baked NavMesh's triangles, which is what the crew walk on;
    ///  - stations: every control the station scan looks at, the verdict, and where the crew stand to work it.
    ///
    /// Frames: NavMesh and stand spots are in the walk collider's frame (the proxy mirrors it); anchors and requested spots
    /// are boat-local (the world boat). The two match on every vanilla boat.
    /// "hash" covers the walk collider paths, types and verdicts and the station verdicts, not transforms or live values,
    /// so the same boat gives the same hash whenever it is taken. Switching a boat part option changes it.
    /// </summary>
    internal sealed class VesselBlueprint
    {
        internal const int FormatVersion = 2;

        // Past this the NavMesh is left out and says so ("truncated": true).
        private const int MaxNavTriangles = 40000;

        internal string Json;
        internal string Obj;
        internal string Hash;
        internal string VesselName;
        internal string VesselKey;
        internal string TimingJson;
        internal DateTime CapturedLocal;
        internal int WalkColliders, WalkSkipped, NavTriangles, Stations, StationsRejected;
        internal bool NavBaked;

        internal string Summary =>
            "vessel blueprint " + Hash + ": " + VesselName + ", walk colliders " + WalkColliders + " (" + WalkSkipped + " left out), NavMesh " + (NavBaked ? NavTriangles + " triangles" : "not baked")
            + ", stations " + Stations + " (" + StationsRejected + " rejected)";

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
        internal static Job Begin(string reason, bool prepare, bool withPreview, double sliceMs)
        {
            try
            {
                CrewNavigationCoordinator.Instance.GetBlueprintInputs(prepare, out var context, out var proxy, out var nav, out var stations);
                if (context == null || !context.TopBoat)
                {
                    CrewDebugLog.Info("Blueprint", "No active vessel to take a blueprint of.");
                    return null;
                }
                string key = VirtualCrewManager.Instance?.CurrentVesselKey;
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
            private string _vesselJson, _walkJson, _proxyJson, _navJson, _stationsJson;
            private readonly CrewBoatContext _ctx;
            private readonly ProxyBoat _proxy;
            private readonly ProxyNavMeshNavigationProvider _nav;
            private readonly IReadOnlyList<CrewStation> _stations;
            private readonly VesselBlueprint _bp = new VesselBlueprint();
            private readonly StringBuilder _structure = new StringBuilder(64 * 1024);
            private readonly StringBuilder _obj = new StringBuilder(256 * 1024);
            private int _objVertex = 1;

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
                foreach (var _ in Stations())
                    yield return "stations";
                yield return "stations";
            }

            internal VesselBlueprint Finish(string timingJson)
            {
                _bp.TimingJson = timingJson;
                _bp.Hash = BlueprintGeometry.Hash(_structure.ToString());
                _bp.Json = DiagJson.Object()
                    .Int("v", FormatVersion).Str("hash", _bp.Hash)
                    .Str("mod", Plugin.PLUGIN_VERSION).Str("game", Application.version)
                    .Str("captured", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")).Str("reason", _reason)
                    .Raw("ms", _bp.TimingJson)
                    .Raw("vessel", _vesselJson).Raw("walk", _walkJson).Raw("proxy", _proxyJson).Raw("nav", _navJson)
                    .Raw("stations", _stationsJson)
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
                var list = new StringBuilder(colliders.Length * 160).Append('[');
                int shipItems = 0, notBoat = 0, written = 0;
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
                    string path = CrewStationScanner.GetPath(c.transform, root);
                    var json = DiagJson.Object().Str("p", path).Str("t", c.GetType().Name);
                    if (skip != null)
                        json.Str("skip", skip);
                    // Not the transform: doors and other moving parts would change the hash.
                    _structure.Append("W|").Append(path).Append('|').Append(c.GetType().Name).Append('|').Append(skip).Append('\n');

                    if (_preview && skip == null)
                        AddToObj(c, path, toRoot * c.transform.localToWorldMatrix);

                    if (written++ > 0)
                        list.Append(',');
                    list.Append(json.ToString());
                    if (skip != null)
                        _bp.WalkSkipped++;
                }

                _bp.WalkColliders = written;
                _walkJson = DiagJson.Object()
                    .Str("root", root.name).Int("shipItemColliders", shipItems).Int("notBoatColliders", notBoat)
                    .Raw("colliders", list.Append(']').ToString())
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

            private void AddToObj(Collider c, string path, Matrix4x4 m)
            {
                switch (c)
                {
                    case BoxCollider box:
                        AddBoxToObj("box " + path, box.center, box.size, m);
                        break;
                    case SphereCollider sphere:
                        AddBoxToObj("sphere " + path, sphere.center, Vector3.one * sphere.radius * 2f, m);
                        break;
                    case CapsuleCollider capsule:
                        Vector3 size = Vector3.one * capsule.radius * 2f;
                        size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
                        AddBoxToObj("capsule " + path, capsule.center, size, m);
                        break;
                    case MeshCollider mesh when mesh.sharedMesh && mesh.sharedMesh.isReadable:
                        AddMeshToObj("mesh " + path, mesh.sharedMesh, m);
                        break;
                }
            }

            private void AddBoxToObj(string name, Vector3 center, Vector3 size, Matrix4x4 m)
            {
                BlueprintGeometry.Box(center, size, m, out var vertices, out var indices);
                BlueprintGeometry.AppendObjGroup(_obj, "walk " + name, vertices, indices, ref _objVertex);
            }

            private void AddMeshToObj(string name, Mesh mesh, Matrix4x4 m)
            {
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

            private IEnumerable<bool> Stations()
            {
                _stationsJson = "[]";
                var boat = _ctx.WorldBoat;
                if (!boat)
                    yield break;

                var byControl = new Dictionary<Component, CrewStation>();
                foreach (var s in _stations)
                    if (s?.Control)
                        byControl[s.Control] = s;

                var items = new List<string>();
                var seen = new HashSet<CrewStation>();
                foreach (var candidate in CrewStationScanner.Candidates(boat))
                {
                    if (OverSlice)
                        yield return true;
                    Component control = candidate.Key;
                    if (!control)
                        continue;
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
                _stationsJson = "[" + string.Join(",", items.ToArray()) + "]";
            }

            private static void AppendStation(DiagJson json, CrewStation s)
            {
                json.Str("id", s.Id).Str("key", s.StableKey)
                    .Raw("stand", BlueprintGeometry.Vec(s.ProjectedLocalStand))
                    .Raw("requested", BlueprintGeometry.Vec(s.RequestedLocalStand))
                    .Raw("facing", BlueprintGeometry.Quat(s.LocalRotation))
                    .Bool("projected", s.Projected).Bool("custom", s.HasCustomLocation);
            }
        }
    }
}
