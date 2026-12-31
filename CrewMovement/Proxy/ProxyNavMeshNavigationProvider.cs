using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

namespace SailwindVirtualCrew
{
    internal sealed class ProxyNavMeshNavigationProvider
    {
        private const string Phase = "NavMeshBake";
        internal const float AgentRadius = 0.18f, AgentHeight = 1.7f, AgentClimb = 0.45f, AgentSlope = 50f, MinRegionArea = 0.05f;
        private readonly ProxyBoat _proxy;
        private readonly List<NavMeshBuildSource> _sources = new List<NavMeshBuildSource>();
        private NavMeshData _navMeshData;
        private NavMeshDataInstance _navMeshDataInstance;

        /// <summary>Harness: bake as if none of the boat's meshes were CPU-readable, as on some modded boats.</summary>
        internal static bool TreatMeshesAsUnreadable;

        internal ProxyNavMeshNavigationProvider(ProxyBoat proxy)
        {
            _proxy = proxy;
            Stairways = new ProxyStairways(proxy);
        }

        internal bool IsBaked => _navMeshData != null && _navMeshDataInstance.valid;
        internal ProxyBoat Proxy => _proxy;
        internal ProxyStairways Stairways { get; }

        internal bool Bake()
        {
            Clear();

            if (_proxy == null || !_proxy.IsValid)
            {
                CrewDebugLog.Warn(Phase, "No proxy boat exists; create one before baking.");
                return false;
            }

            int layerMask = 1 << _proxy.Root.layer;
            var markups = new List<NavMeshBuildMarkup>();
            NavMeshBuilder.CollectSources(
                _proxy.Root.transform,
                layerMask,
                NavMeshCollectGeometry.PhysicsColliders,
                0,
                markups,
                _sources);

            CrewDebugLog.Debug(Phase, "Build sources=" + _sources.Count);
            DumpBuildSourceSummary();
            if (_sources.Count == 0)
            {
                CrewDebugLog.Error(Phase, "No NavMesh build sources were collected from the proxy.");
                return false;
            }

            var settings = NavMesh.GetSettingsByID(0);
            settings.agentRadius = AgentRadius;
            settings.agentHeight = AgentHeight;
            settings.agentClimb = AgentClimb;
            settings.agentSlope = AgentSlope;
            settings.minRegionArea = MinRegionArea;

            Bounds localBounds = GetExpandedLocalBounds(_proxy);
            Mesh sampled = ReplaceUnreadableSources();
            _navMeshData = NavMeshBuilder.BuildNavMeshData(
                settings,
                _sources,
                localBounds,
                _proxy.Root.transform.position,
                _proxy.Root.transform.rotation);
            if (sampled)
                Object.Destroy(sampled);

            CrewDebugLog.Debug(Phase, "NavMeshData created=" + (_navMeshData != null));
            if (_navMeshData == null)
            {
                CrewDebugLog.Error(Phase, "NavMeshBuilder.BuildNavMeshData returned null.");
                return false;
            }

            _navMeshDataInstance = NavMesh.AddNavMeshData(_navMeshData);
            CrewDebugLog.Debug(Phase, "NavMeshDataInstance valid=" + _navMeshDataInstance.valid);
            DumpTriangulationDiagnostics(Vector3.zero, "after-bake");

            if (_navMeshDataInstance.valid && CountProxyVertices(NavMesh.CalculateTriangulation().vertices) == 0)
                CrewDebugLog.Warn(Phase, "The NavMesh came out empty: the crew have nowhere to walk on this boat.");

            if (_navMeshDataInstance.valid)
                Stairways.Find(count => RandomPointsByArea(new System.Random(1), count));

            return _navMeshDataInstance.valid;
        }

        /// <summary>
        /// Swaps the meshes the builder can't read for one sampled from their colliders. Decided mesh by mesh: a boat
        /// with unreadable decks may still have a readable part (a mod's bowsprit netting), and baking only that would
        /// leave the crew nowhere else to stand. Returns the sampled mesh, to destroy after the build, or null.
        /// </summary>
        private Mesh ReplaceUnreadableSources()
        {
            var unreadable = new List<MeshCollider>();
            _sources.RemoveAll(source =>
            {
                if (!(source.component is MeshCollider collider) || !collider.sharedMesh
                    || (collider.sharedMesh.isReadable && !TreatMeshesAsUnreadable))
                    return false;
                unreadable.Add(collider);
                return true;
            });
            if (unreadable.Count == 0)
                return null;

            var sampler = new UnreadableMeshSampler(_proxy.Root.transform);
            sampler.Sample(unreadable);
            Mesh mesh = sampler.BuildMesh();
            CrewDebugLog.Info(Phase,
                "Sampled " + unreadable.Count + " unreadable walk meshes: quads=" + sampler.Quads
                + " rays=" + sampler.Rays + " ms=" + sampler.ElapsedMilliseconds);
            if (!mesh)
                return null;

            _sources.Add(new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Mesh,
                sourceObject = mesh,
                transform = _proxy.Root.transform.localToWorldMatrix,
                area = 0
            });
            return mesh;
        }

        internal void Clear()
        {
            Stairways.Clear();
            if (_navMeshDataInstance.valid)
                _navMeshDataInstance.Remove();

            _navMeshDataInstance = new NavMeshDataInstance();
            _navMeshData = null;
            _sources.Clear();
        }

        internal bool SampleLocal(Vector3 localPosition, float maxDistance, out NavMeshHit hit)
        {
            hit = new NavMeshHit();
            if (_proxy == null || !_proxy.IsValid)
            {
                CrewDebugLog.Debug(Phase, "No proxy boat exists; cannot sample NavMesh.");
                return false;
            }

            Vector3 world = _proxy.Root.transform.TransformPoint(localPosition);
            bool success = NavMesh.SamplePosition(world, out hit, maxDistance, NavMesh.AllAreas);
            CrewDebugLog.Debug(Phase,
                "SamplePosition local=" + Format(localPosition)
                + " success=" + success
                + " hit=" + Format(hit.position));
            return success;
        }

        internal void DumpSampleDiagnostics(Vector3 localPosition, float maxDistance, string label)
        {
            if (_proxy == null || !_proxy.IsValid)
            {
                CrewDebugLog.Debug(Phase, "Sample diagnostics unavailable; proxy is missing label='" + label + "'");
                return;
            }

            Vector3 proxyWorld = _proxy.Root.transform.TransformPoint(localPosition);
            Bounds localBounds = GetExpandedLocalBounds(_proxy);
            bool withinExpandedBounds = localBounds.Contains(localPosition);
            CrewDebugLog.Debug(Phase,
                "Sample diagnostics label='" + label
                + "' local=" + Format(localPosition)
                + " proxyWorld=" + Format(proxyWorld)
                + " maxDistance=" + maxDistance.ToString("0.000")
                + " proxyBoundsLocalCenter=" + Format(localBounds.center)
                + " proxyBoundsLocalSize=" + Format(localBounds.size)
                + " withinExpandedBounds=" + withinExpandedBounds);

            bool success = NavMesh.SamplePosition(proxyWorld, out var hit, maxDistance, NavMesh.AllAreas);
            CrewDebugLog.Debug(Phase,
                "Sample diagnostics result label='" + label
                + "' success=" + success
                + " hitWorld=" + Format(hit.position)
                + (success ? " hitLocal=" + Format(WorldToProxyLocal(hit.position)) : ""));

            DumpTriangulationDiagnostics(localPosition, label);
        }

        internal bool TryGetWorldOnNavMesh(Vector3 localPosition, float maxDistance, out Vector3 worldPosition)
        {
            worldPosition = Vector3.zero;
            if (!SampleLocal(localPosition, maxDistance, out var hit))
                return false;

            worldPosition = hit.position;
            return true;
        }

        internal bool TryGetWorldOnNavMeshQuiet(Vector3 localPosition, float maxDistance, out Vector3 worldPosition)
        {
            worldPosition = Vector3.zero;
            if (_proxy == null || !_proxy.IsValid)
                return false;

            Vector3 world = _proxy.Root.transform.TransformPoint(localPosition);
            if (!NavMesh.SamplePosition(world, out var hit, maxDistance, NavMesh.AllAreas))
                return false;

            worldPosition = hit.position;
            return true;
        }

        /// <summary>
        /// Whether an agent at <paramref name="fromLocal"/> can walk all the way to <paramref name="toWorld"/> (a point
        /// already on the NavMesh). A partial path, such as to another deck with no way down, is not enough.
        /// </summary>
        internal bool HasCompletePathQuiet(Vector3 fromLocal, Vector3 toWorld, float maxDistance)
        {
            if (_proxy == null || !_proxy.IsValid)
                return false;

            Vector3 from = _proxy.Root.transform.TransformPoint(fromLocal);
            if (!NavMesh.SamplePosition(from, out var fromHit, maxDistance, NavMesh.AllAreas))
                return false;

            var path = new NavMeshPath();
            return NavMesh.CalculatePath(fromHit.position, toWorld, NavMesh.AllAreas, path)
                && path.status == NavMeshPathStatus.PathComplete;
        }

        /// <summary>
        /// Up to <paramref name="count"/> random points (world) on the proxy boat's NavMesh, spread evenly by area, so
        /// every deck gets its share by size (a roof is as likely as the floor under it only when as large).
        /// </summary>
        internal List<Vector3> RandomPointsByArea(System.Random random, int count)
        {
            var points = new List<Vector3>();
            if (random == null || count <= 0 || _proxy == null || !_proxy.IsValid)
                return points;

            var triangulation = NavMesh.CalculateTriangulation();
            var vertices = triangulation.vertices;
            var indices = triangulation.indices;
            if (vertices == null || indices == null || indices.Length < 3)
                return points;

            Bounds bounds = _proxy.Bounds;
            bounds.Expand(1f);
            var tris = new List<int>();
            var cumulative = new List<float>();
            float total = 0f;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = vertices[indices[i]], b = vertices[indices[i + 1]], c = vertices[indices[i + 2]];
                if (!bounds.Contains(a) || !bounds.Contains(b) || !bounds.Contains(c))
                    continue;
                float area = 0.5f * Vector3.Cross(b - a, c - a).magnitude;
                if (area <= 0f)
                    continue;
                total += area;
                tris.Add(i);
                cumulative.Add(total);
            }
            if (tris.Count == 0)
                return points;

            for (int n = 0; n < count; n++)
            {
                float pick = (float)random.NextDouble() * total;
                int k = cumulative.BinarySearch(pick);
                if (k < 0) k = ~k;
                k = Mathf.Min(k, tris.Count - 1);
                int i = tris[k];
                Vector3 a = vertices[indices[i]], b = vertices[indices[i + 1]], c = vertices[indices[i + 2]];
                float u = (float)random.NextDouble(), v = (float)random.NextDouble();
                if (u + v > 1f) { u = 1f - u; v = 1f - v; }
                // Drawn a little toward the middle of the triangle: a spot on the very edge of the NavMesh can
                // resolve to the deck below it.
                Vector3 p = a + (b - a) * u + (c - a) * v;
                points.Add(Vector3.Lerp(p, (a + b + c) / 3f, 0.3f));
            }
            return points;
        }

        /// <summary>
        /// The NavMesh floor under <paramref name="localPosition"/> (within <paramref name="maxHorizontal"/> of it and
        /// at least <paramref name="minDrop"/> lower), the highest such floor first. A point in a bed or hammock is
        /// often nearer the roof over the cabin than its floor; this finds the floor. False when there is none.
        /// </summary>
        internal bool TryGetFloorBelowLocal(Vector3 localPosition, float minDrop, float maxDrop, float maxHorizontal, out Vector3 floorLocal)
        {
            floorLocal = localPosition;
            if (_proxy == null || !_proxy.IsValid)
                return false;

            Transform root = _proxy.Root.transform;
            for (float drop = minDrop; drop <= maxDrop + 0.001f; drop += 0.25f)
            {
                Vector3 probeLocal = localPosition - Vector3.up * drop;
                if (!NavMesh.SamplePosition(root.TransformPoint(probeLocal), out var hit, 0.5f, NavMesh.AllAreas))
                    continue;
                Vector3 local = root.InverseTransformPoint(hit.position);
                Vector2 offset = new Vector2(local.x - localPosition.x, local.z - localPosition.z);
                if (local.y > localPosition.y - minDrop || offset.magnitude > maxHorizontal)
                    continue;
                floorLocal = local;
                return true;
            }
            return false;
        }

        /// <summary>Whether a boat-local point on the NavMesh belongs to a deck, not to a loose piece nobody can walk to.</summary>
        internal bool IsOnDeck(Vector3 local) => Stairways.IsOnDeck(_proxy.Root.transform.TransformPoint(local));

        internal Vector3 WorldToProxyLocal(Vector3 worldPosition)
        {
            if (_proxy == null || !_proxy.IsValid)
                return worldPosition;

            return _proxy.Root.transform.InverseTransformPoint(worldPosition);
        }

        internal bool TryGetNearestNavMeshVertexLocal(Vector3 localPosition, out Vector3 nearestLocal, out float distance)
        {
            nearestLocal = Vector3.zero;
            distance = float.MaxValue;
            if (_proxy == null || !_proxy.IsValid)
                return false;

            var triangulation = NavMesh.CalculateTriangulation();
            if (triangulation.vertices == null || triangulation.vertices.Length == 0)
                return false;

            Bounds proxyBounds = _proxy.Bounds;
            proxyBounds.Expand(8f);
            bool found = false;
            for (int i = 0; i < triangulation.vertices.Length; i++)
            {
                Vector3 world = triangulation.vertices[i];
                if (!proxyBounds.Contains(world))
                    continue;

                Vector3 local = WorldToProxyLocal(world);
                float candidateDistance = Vector3.Distance(localPosition, local);
                if (!found || candidateDistance < distance)
                {
                    found = true;
                    nearestLocal = local;
                    distance = candidateDistance;
                }
            }

            return found;
        }

        /// <summary>
        /// A path over the deck between two boat-local points, as boat-local corners. <paramref name="complete"/> is false
        /// when it stops short (another deck with no way there).
        /// </summary>
        internal bool TryCalculatePathLocal(Vector3 fromLocal, Vector3 toLocal, float snap, List<Vector3> cornersLocal, out bool complete)
        {
            complete = false;
            cornersLocal.Clear();
            if (_proxy == null || !_proxy.IsValid)
                return false;
            Transform root = _proxy.Root.transform;
            if (!NavMesh.SamplePosition(root.TransformPoint(fromLocal), out var fromHit, snap, NavMesh.AllAreas)
                || !NavMesh.SamplePosition(root.TransformPoint(toLocal), out var toHit, snap, NavMesh.AllAreas))
                return false;
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(fromHit.position, toHit.position, NavMesh.AllAreas, path) || path.status == NavMeshPathStatus.PathInvalid)
                return false;
            complete = path.status == NavMeshPathStatus.PathComplete;
            foreach (var corner in path.corners)
                cornersLocal.Add(root.InverseTransformPoint(corner));
            return cornersLocal.Count > 0;
        }

        internal bool CalculateTestPath(Vector3 fromLocal, Vector3 toLocal)
        {
            if (_proxy == null || !_proxy.IsValid)
            {
                CrewDebugLog.Debug(Phase, "No proxy boat exists; cannot calculate path.");
                return false;
            }

            if (!SampleLocal(fromLocal, 6f, out var fromHit) || !SampleLocal(toLocal, 6f, out var toHit))
            {
                CrewDebugLog.Debug(Phase, "Test path endpoints could not be sampled onto the NavMesh.");
                return false;
            }

            var path = new NavMeshPath();
            bool success = NavMesh.CalculatePath(fromHit.position, toHit.position, NavMesh.AllAreas, path);
            CrewDebugLog.Debug(Phase,
                "Test path success=" + success
                + " status=" + path.status
                + " corners=" + path.corners.Length);
            return success && path.status == NavMeshPathStatus.PathComplete;
        }

        private static Bounds GetExpandedLocalBounds(ProxyBoat proxy)
        {
            Vector3 center = proxy.Root.transform.InverseTransformPoint(proxy.Bounds.center);
            Vector3 size = proxy.Bounds.size;
            size.x += 4f;
            size.y += 4f;
            size.z += 4f;
            return new Bounds(center, size);
        }

        private void DumpBuildSourceSummary()
        {
            int boxes = _sources.Count(s => s.shape == NavMeshBuildSourceShape.Box);
            int meshes = _sources.Count(s => s.shape == NavMeshBuildSourceShape.Mesh);
            int capsules = _sources.Count(s => s.shape == NavMeshBuildSourceShape.Capsule);
            int spheres = _sources.Count(s => s.shape == NavMeshBuildSourceShape.Sphere);
            CrewDebugLog.Debug(Phase,
                "Build source summary box=" + boxes
                + " mesh=" + meshes
                + " capsule=" + capsules
                + " sphere=" + spheres);

            var largest = _sources
                .Select((s, i) => new { Source = s, Index = i, Area = Mathf.Abs(s.size.x * s.size.z), Size = s.size })
                .OrderByDescending(x => x.Area)
                .Take(8)
                .ToList();

            foreach (var item in largest)
            {
                Vector3 center = item.Source.transform.MultiplyPoint3x4(Vector3.zero);
                Vector3 centerLocal = _proxy.Root.transform.InverseTransformPoint(center);
                CrewDebugLog.Debug(Phase,
                    "Build source largest[" + item.Index
                    + "] shape=" + item.Source.shape
                    + " size=" + Format(item.Size)
                    + " centerLocal=" + Format(centerLocal)
                    + " areaXZ=" + item.Area.ToString("0.000"));
            }
        }

        private void DumpTriangulationDiagnostics(Vector3 localPosition, string label)
        {
            var triangulation = NavMesh.CalculateTriangulation();
            int vertexCount = triangulation.vertices == null ? 0 : triangulation.vertices.Length;
            int triangleIndexCount = triangulation.indices == null ? 0 : triangulation.indices.Length;
            int proxyVertexCount = CountProxyVertices(triangulation.vertices);
            CrewDebugLog.Debug(Phase,
                "NavMesh triangulation label='" + label
                + "' vertices=" + vertexCount
                + " proxyVertices=" + proxyVertexCount
                + " triangleIndices=" + triangleIndexCount);

            if (TryGetNearestNavMeshVertexLocal(localPosition, out var nearestLocal, out var distance))
            {
                Vector3 delta = nearestLocal - localPosition;
                CrewDebugLog.Debug(Phase,
                    "Nearest proxy NavMesh vertex label='" + label
                    + "' local=" + Format(nearestLocal)
                    + " distance=" + distance.ToString("0.000")
                    + " horizontal=" + new Vector2(delta.x, delta.z).magnitude.ToString("0.000")
                    + " vertical=" + delta.y.ToString("0.000"));
            }
            else
            {
                CrewDebugLog.Debug(Phase, "No proxy NavMesh vertices found for diagnostics label='" + label + "'");
            }
        }

        private int CountProxyVertices(Vector3[] vertices)
        {
            if (vertices == null || _proxy == null || !_proxy.IsValid)
                return 0;

            Bounds proxyBounds = _proxy.Bounds;
            proxyBounds.Expand(8f);
            int count = 0;
            for (int i = 0; i < vertices.Length; i++)
                if (proxyBounds.Contains(vertices[i]))
                    count++;

            return count;
        }

        private static string Format(Vector3 value)
        {
            return "(" + value.x.ToString("0.000") + ", " + value.y.ToString("0.000") + ", " + value.z.ToString("0.000") + ")";
        }
    }
}
