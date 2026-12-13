using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.AI;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Issue #83: on the brig a deckhand sent to a midstay sheet on the quarterdeck walked to the same spot on the deck
    // below and stood there for good. Work spots are projected onto the NavMesh, so they often lie right on its edge,
    // where the agent's own lookup of its destination can pick the deck underneath.

    [Scenario("movement.stacked_decks_brig", "goldrock_brig_crewed", Tags = "movement,brig")]
    public sealed class StackedDecksBrig : Scenario
    {
        private const float SameSpot = 0.5f;
        private const int MaxEdgeSpots = 400;

        public override string Description => "Issue #83: walks to work spots, and to other spots on the edge of an upper deck, end on that deck and not on the one below.";
        public override float TimeoutSec => 400f;

        public override IEnumerator Run(ScenarioContext s)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            s.Require((bool)H.Call(nav, "EnsureRuntimeReady"), "crew navigation is ready");
            Transform root = ((GameObject)H.Get(nav, "_proxyBoat.Root")).transform;

            var spots = new List<KeyValuePair<string, Vector3>>();
            Vector3? helm = null;
            foreach (object station in (IEnumerable)H.Get(nav, "_stations"))
            {
                if (!(bool)H.Get(station, "Projected")) continue;
                var stand = (Vector3)H.Get(station, "ProjectedLocalStand");
                string key = (string)H.Get(station, "StableKey");
                if (helm == null && key.StartsWith("helm")) helm = stand;
                spots.Add(new KeyValuePair<string, Vector3>(key, stand));
            }
            s.Require(helm.HasValue, "the brig has a helm to start from");
            s.Note("stations", spots.Count);

            s.Step("walks to every work spot");
            object agent = StackedDeckKit.NewAgent(root, helm.Value);
            try
            {
                var wrong = new List<string>();
                yield return Walk(root, agent, helm.Value, spots, wrong, n => s.Note("stationWalksComplete", n));
                s.Note("wrongStations", wrong);
                s.Check(wrong.Count == 0, "every walk to a work spot ends there (" + wrong.Count + " ended elsewhere)");

                s.Step("walks to upper deck edges");
                var edges = EdgeSpotsAboveADeck(root);
                s.Note("edgeSpots", edges.Count);
                s.Require(edges.Count > 20, "the brig has upper deck edges above another deck");
                wrong = new List<string>();
                yield return Walk(root, agent, helm.Value, edges, wrong, n => s.Note("edgeWalksComplete", n));
                s.Note("wrongEdges", wrong);
                s.Check(wrong.Count == 0, "every walk to an upper deck edge ends there (" + wrong.Count + " ended elsewhere)");
            }
            finally
            {
                H.Call(agent, "Destroy");
            }
        }

        // Teleporting is off, so a walk that ends on the wrong deck is seen rather than rescued.
        private static IEnumerator Walk(Transform root, object agent, Vector3 from, List<KeyValuePair<string, Vector3>> spots, List<string> wrong, Action<int> done)
        {
            var body = (NavMeshAgent)H.Get(agent, "_agent");
            int complete = 0;
            foreach (var spot in spots)
            {
                H.Call(agent, "WarpToLocal", from, Quaternion.identity);
                Vector3 target = root.TransformPoint(spot.Value);
                H.Call(agent, "SetDestination", target, spot.Value, false, 0f);
                yield return null;
                for (int i = 0; i < 60 && body.pathPending; i++) yield return null;
                if (body.pathPending || !body.hasPath || body.pathStatus != NavMeshPathStatus.PathComplete)
                    continue; // no way there on foot: teleported to in the game
                complete++;
                float off = Vector3.Distance(body.pathEndPosition, target);
                if (off > SameSpot)
                    wrong.Add(spot.Key + " " + spot.Value.ToString("F3") + " ended " + root.InverseTransformPoint(body.pathEndPosition).ToString("F3"));
            }
            done(complete);
        }

        // Found the way a work spot is: a point off the edge of the deck and above it, projected onto the NavMesh.
        private static List<KeyValuePair<string, Vector3>> EdgeSpotsAboveADeck(Transform root)
        {
            var mesh = NavMesh.CalculateTriangulation();
            var uses = new Dictionary<string, int>();
            string Key(Vector3 a, Vector3 b)
            {
                string x = a.ToString("F2"), y = b.ToString("F2");
                return string.CompareOrdinal(x, y) < 0 ? x + y : y + x;
            }
            for (int i = 0; i < mesh.indices.Length; i++)
            {
                string k = Key(mesh.vertices[mesh.indices[i]], mesh.vertices[mesh.indices[i % 3 == 2 ? i - 2 : i + 1]]);
                uses[k] = uses.TryGetValue(k, out int n) ? n + 1 : 1;
            }

            var spots = new List<KeyValuePair<string, Vector3>>();
            for (int i = 0; i < mesh.indices.Length && spots.Count < MaxEdgeSpots; i++)
            {
                int tri = i - i % 3;
                Vector3 a = mesh.vertices[mesh.indices[i]], b = mesh.vertices[mesh.indices[i % 3 == 2 ? i - 2 : i + 1]];
                if (a.y > -3000f || uses[Key(a, b)] != 1) continue;
                Vector3 c = mesh.vertices[mesh.indices[tri + (i % 3 + 2) % 3]];
                Vector3 outward = Vector3.ProjectOnPlane((a + b) * 0.5f - c, b - a);
                outward.y = 0f;
                if (outward.sqrMagnitude < 1e-6f) continue;
                int steps = Mathf.Max(1, Mathf.RoundToInt(Vector3.Distance(a, b) / 0.25f));
                for (int n = 0; n < steps && spots.Count < MaxEdgeSpots; n++)
                {
                    Vector3 off = Vector3.Lerp(a, b, (n + 0.5f) / steps) + outward.normalized * 0.3f + Vector3.up * 1.4f;
                    if (!NavMesh.SamplePosition(off, out var hit, 4f, NavMesh.AllAreas)) continue;
                    if (Vector3.Distance(hit.position, Vector3.Lerp(a, b, (n + 0.5f) / steps)) > 0.3f) continue;
                    bool below = false;
                    for (float drop = 1.9f; drop <= 3.1f && !below; drop += 0.3f)
                        below = NavMesh.SamplePosition(hit.position + Vector3.down * drop, out var lower, 0.25f, NavMesh.AllAreas)
                            && Vector2.Distance(new Vector2(lower.position.x, lower.position.z), new Vector2(hit.position.x, hit.position.z)) < 0.01f;
                    if (below)
                        spots.Add(new KeyValuePair<string, Vector3>("edge", root.InverseTransformPoint(hit.position)));
                }
            }
            return spots;
        }
    }

    [Scenario("movement.walk_recovery_brig", "goldrock_brig_crewed", Tags = "movement,brig", Dirties = true)]
    public sealed class WalkRecoveryBrig : Scenario
    {
        public override string Description => "Issue #83: deckhands sent to every sheet winch get to work, a walk that stops short is finished by teleport, and a sail order whose walk is lost to a deck rebuild still gets to work.";
        public override float TimeoutSec => 400f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 4);
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            s.Require((bool)H.Call(nav, "EnsureRuntimeReady"), "crew navigation is ready");

            var sheets = new List<GPButtonRopeWinch>();
            foreach (object station in (IEnumerable)H.Get(nav, "_stations"))
                if (H.Get(station, "Control") is GPButtonRopeWinch winch && winch && winch.rope != null && winch.name.Contains("angle"))
                    sheets.Add(winch);
            s.Note("sheets", sheets.Select(w => w.name).ToList());
            s.Require(sheets.Count > 0, "the brig has sheet winches");

            s.Step("an order on every sheet");
            var worked = new HashSet<SailWorkTask>();
            var orders = sheets.Select(w => Order(mgr, w)).ToList();
            yield return TaskKit.WaitQuiet(() =>
            {
                foreach (var o in orders)
                    if (o.Status == CrewTaskStatus.Working || o.Status == CrewTaskStatus.Finished) worked.Add(o);
                return worked.Count == orders.Count;
            }, 150f, 2f);
            var stuck = orders.Where(o => !worked.Contains(o)).Select(o => o.Targets[0].Winch.name + " " + o.Status).ToList();
            s.Note("notWorked", stuck);
            s.Check(stuck.Count == 0, "every sheet order got to work (" + stuck.Count + " did not)");
            foreach (var o in orders.Where(mgr.SailWorkTasks.Contains)) mgr.CancelWorkRequest(o);
            yield return s.Seconds(2f);

            s.Step("a walk that stops short");
            Transform root = ((GameObject)H.Get(nav, "_proxyBoat.Root")).transform;
            var stands = new List<Vector3>();
            foreach (object station in (IEnumerable)H.Get(nav, "_stations"))
                if ((bool)H.Get(station, "Projected")) stands.Add((Vector3)H.Get(station, "ProjectedLocalStand"));
            Vector3 start = stands[0], end = stands.OrderByDescending(p => Vector3.Distance(p, start)).First();
            object agent = StackedDeckKit.NewAgent(root, start);
            try
            {
                H.Call(agent, "SetDestination", root.TransformPoint(end), end, true, 0f);
                ((NavMeshAgent)H.Get(agent, "_agent")).isStopped = true;
                yield return TaskKit.WaitQuiet(() =>
                {
                    H.Call(agent, "Tick");
                    return (bool)H.Get(agent, "HasArrived");
                }, 10f);
                s.Check((bool)H.Get(agent, "HasArrived"), "an agent that stops short is put at its destination");
                s.Check(Vector3.Distance((Vector3)H.Get(agent, "CurrentLocalPosition"), end) < 0.5f, "and is on the right deck");
            }
            finally
            {
                H.Call(agent, "Destroy");
            }

            s.Step("the deck is rebuilt mid-walk");
            var lost = Order(mgr, sheets[0]);
            yield return s.WaitUntil(() => lost.Status == CrewTaskStatus.Positioning, 30f, "a deckhand sets off");
            H.Call(nav, "ResetForNewDeck");
            yield return TaskKit.WaitQuiet(() => lost.Status != CrewTaskStatus.Positioning, 20f);
            s.Check(lost.Status == CrewTaskStatus.Working || lost.Status == CrewTaskStatus.Finished, "the order still gets to work (" + lost.Status + ")");
            if (mgr.SailWorkTasks.Contains(lost)) mgr.CancelWorkRequest(lost);
        }

        private static SailWorkTask Order(VirtualCrewManager mgr, GPButtonRopeWinch winch)
        {
            var order = new SailWorkTask(null, "Sheet " + winch.name, new WinchTarget(winch, winch.rope.currentLength > 0.5f ? 0.2f : 0.8f));
            mgr.AddWorkRequest(order);
            return order;
        }
    }

    internal static class StackedDeckKit
    {
        public static object NewAgent(Transform root, Vector3 startLocal)
        {
            var type = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.ProxyLogicAgent");
            return Activator.CreateInstance(type, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
                new object[] { root, root.TransformPoint(startLocal), "VC_LogicAgent_Harness" }, null);
        }
    }
}
