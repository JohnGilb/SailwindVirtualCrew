using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Player report 2026-12-11: on the modded Caelanor, whose hull and deck meshes are not CPU-readable, the crew all
    // stood on a mod's bowsprit netting. The netting was the only mesh the NavMesh builder could read, so it was the only
    // place they could stand. These bake a vanilla boat as if none of its meshes were readable, with such a net added.

    public abstract class UnreadableDeckScenario : Scenario
    {
        public override string Description => "Bakes the boat normally, then as if its meshes were not CPU-readable and with a readable netting off the bow: the NavMesh still covers the decks, work spots stay where they were, and the helm can still be reached from the other work spots.";
        public override float TimeoutSec => 180f;

        public override IEnumerator Run(ScenarioContext s)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            s.Require(nav != null, "crew navigation exists");

            s.Step("normal bake");
            Rebake(nav);
            yield return null;
            var normal = Samples(out float normalArea);
            var normalStands = Stands(nav, out Transform root);
            int normalReach = Reachable(normalStands, root);
            s.Note("normalArea", normalArea);
            s.Note("stations", normalStands.Count);
            s.Note("reachableFromHelm", normalReach);
            s.Require(normal.Count > 50 && normalStands.Count > 0, "the normal bake has decks and work spots");

            var walkCol = (Transform)H.Get(nav, "_context.WalkCol");
            var bounds = (Bounds)H.Get(nav, "_proxyBoat.Bounds");
            var net = new GameObject("harness netting");
            net.transform.SetParent(walkCol, false);
            net.transform.localPosition = root.InverseTransformPoint(new Vector3(bounds.max.x + 3f, bounds.center.y, bounds.center.z));
            net.AddComponent<BoxCollider>().size = new Vector3(3f, 0.1f, 3f);
            try
            {
                s.Step("bake with unreadable meshes and a readable net");
                H.Set("SailwindVirtualCrew.ProxyNavMeshNavigationProvider.TreatMeshesAsUnreadable", true);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Rebake(nav);
                s.Note("rebakeMs", sw.ElapsedMilliseconds);
                yield return null;

                var sampled = Samples(out float sampledArea);
                var stands = Stands(nav, out root);
                float covered = normal.Count(Near) / (float)normal.Count;
                s.Note("sampledArea", sampledArea);
                s.Note("covered", covered);
                s.Check(covered >= 0.9f, "at least 90% of the normal NavMesh is still there (" + covered.ToString("P0") + ")");

                var moved = normalStands.Where(p => !stands.TryGetValue(p.Key, out var now) || Vector3.Distance(now, p.Value) > 0.6f)
                    .Select(p => p.Key + " " + p.Value.ToString("F2") + " -> " + (stands.TryGetValue(p.Key, out var now) ? now.ToString("F2") : "none")).ToList();
                s.Note("movedStations", moved);
                s.Check(moved.Count <= normalStands.Count / 10, "work spots stay put (" + moved.Count + " of " + normalStands.Count + " moved)");
                int reach = Reachable(stands, root);
                s.Note("sampledReachableFromHelm", reach);
                s.Check(reach >= normalReach, "as many work spots reachable from the helm (" + reach + ", was " + normalReach + ")");
            }
            finally
            {
                H.Set("SailwindVirtualCrew.ProxyNavMeshNavigationProvider.TreatMeshesAsUnreadable", false);
                Object.DestroyImmediate(net);
                Rebake(nav);
            }
        }

        private static void Rebake(object nav)
        {
            H.Call(nav, "ResetForNewDeck");
            H.Call(nav, "EnsureRuntimeReady");
        }

        private static bool Near(Vector3 p) => NavMesh.SamplePosition(p, out _, 0.35f, NavMesh.AllAreas);

        // The proxy boat is far below the world (y -5000); any shore NavMesh is not.
        private static List<Vector3> Samples(out float area)
        {
            var mesh = NavMesh.CalculateTriangulation();
            var random = new System.Random(1);
            var points = new List<Vector3>();
            area = 0f;
            for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
            {
                Vector3 a = mesh.vertices[mesh.indices[i]], b = mesh.vertices[mesh.indices[i + 1]], c = mesh.vertices[mesh.indices[i + 2]];
                if (a.y > -3000f) continue;
                float size = Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                area += size;
                for (int n = Mathf.CeilToInt(size * 10f); n > 0; n--)
                {
                    float u = (float)random.NextDouble(), v = (float)random.NextDouble();
                    if (u + v > 1f) { u = 1f - u; v = 1f - v; }
                    points.Add(a + (b - a) * u + (c - a) * v);
                }
            }
            return points;
        }

        private static Dictionary<string, Vector3> Stands(object nav, out Transform root)
        {
            root = ((GameObject)H.Get(nav, "_proxyBoat.Root")).transform;
            var stands = new Dictionary<string, Vector3>();
            foreach (object station in (IEnumerable)H.Get(nav, "_stations"))
                if ((bool)H.Get(station, "Projected") && !(bool)H.Get(station, "HasCustomLocation"))
                    stands[(string)H.Get(station, "StableKey")] = (Vector3)H.Get(station, "ProjectedLocalStand");
            return stands;
        }

        private static int Reachable(Dictionary<string, Vector3> stands, Transform root)
        {
            string helm = stands.Keys.FirstOrDefault(k => k.StartsWith("helm"));
            if (helm == null || !NavMesh.SamplePosition(root.TransformPoint(stands[helm]), out var from, 0.6f, NavMesh.AllAreas))
                return 0;
            int count = 0;
            foreach (var p in stands)
            {
                var path = new NavMeshPath();
                if (NavMesh.SamplePosition(root.TransformPoint(p.Value), out var to, 0.6f, NavMesh.AllAreas)
                    && NavMesh.CalculatePath(from.position, to.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete)
                    count++;
            }
            return count;
        }
    }

    [Scenario("movement.unreadable_decks_dhow", "at_sea_crewed", Tags = "quick,movement")]
    public sealed class UnreadableDecksDhow : UnreadableDeckScenario { }

    [Scenario("movement.unreadable_decks_brig", "at_sea_brig", Tags = "movement")]
    public sealed class UnreadableDecksBrig : UnreadableDeckScenario { }

    [Scenario("movement.unreadable_decks_junk", "at_sea_junk", Tags = "movement")]
    public sealed class UnreadableDecksJunk : UnreadableDeckScenario { }
}
