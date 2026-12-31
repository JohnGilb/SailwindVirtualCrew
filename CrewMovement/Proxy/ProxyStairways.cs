using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.AI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Steps through a hatch that a body can take but the NavMesh leaves out, as links between the two decks. The Starling's
    /// stern steps end in the V of her hull: flat floor a few centimetres wide, though there is room for a body above it.
    /// A link is there only while its hatch is open.
    /// </summary>
    internal sealed class ProxyStairways
    {
        private const string Phase = "NavStairs";
        private const float Spacing = 0.05f;
        private const float Reach = 3f;
        // Head room over the resting body: crew duck a little under a hatch's edge.
        private const float HeadRoom = 1.5f;
        // Leaves of one hatch are within this distance of each other.
        private const float LeafSpread = 1.8f;
        private const float SideCheck = 0.1f;
        // A piece of NavMesh counts as a deck when it holds this many of the points spread over the boat by area.
        private const int DeckSamples = 60, DeckMinSamples = 3;
        // How far past the edge of each deck a link's ends are put.
        private const float EndInset = 0.1f;
        // A link someone is on, or was a moment ago, is not taken away under them.
        private const float InUseSeconds = 0.5f;

        private sealed class Stairway
        {
            internal List<Collider> Leaves;
            internal Vector3 Hatch, Direction;
            internal List<StairwayTrace.Point> Way;
            internal NavMeshLinkData Link;
            internal NavMeshLinkInstance Placed;
            internal float LastUsed = float.MinValue;

            internal Vector3 At(StairwayTrace.Point point)
            {
                Vector3 local = Hatch + Direction * point.Along;
                local.y = point.Height;
                return local;
            }
        }

        private readonly ProxyBoat _proxy;
        private readonly List<Stairway> _stairways = new List<Stairway>();
        private readonly List<Vector3> _decks = new List<Vector3>();

        internal ProxyStairways(ProxyBoat proxy)
        {
            _proxy = proxy;
        }

        private Transform Root => _proxy.Root.transform;
        private int Mask => 1 << _proxy.Root.layer;

        /// <summary>Looks for steps through each hatch. <paramref name="samples"/> are points (world) spread over the NavMesh by area.</summary>
        internal void Find(System.Func<int, List<Vector3>> samples)
        {
            Clear();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            FindDecks(samples(DeckSamples));
            if (_decks.Count > 1 && _proxy.MovingHatches.Count > 0)
                foreach (var leaves in HatchLeaves())
                {
                    var stairway = Trace(leaves);
                    if (stairway != null)
                        _stairways.Add(stairway);
                }
            CrewDebugLog.Debug(Phase, "decks=" + _decks.Count + " stairways=" + _stairways.Count + " ms=" + timer.ElapsedMilliseconds);
            Refresh();
        }

        internal void Clear()
        {
            foreach (var stairway in _stairways)
                if (stairway.Placed.valid)
                    stairway.Placed.Remove();
            _stairways.Clear();
            _decks.Clear();
        }

        /// <summary>Opens or closes each way as its hatch is now.</summary>
        internal void Refresh()
        {
            foreach (var stairway in _stairways)
            {
                bool open = IsOpen(stairway);
                if (open == stairway.Placed.valid || (!open && Time.time - stairway.LastUsed < InUseSeconds))
                    continue;
                if (open)
                    stairway.Placed = NavMesh.AddLink(stairway.Link, Vector3.zero, Quaternion.identity);
                else
                    stairway.Placed.Remove();
                CrewDebugLog.Debug(Phase, "hatch at " + stairway.Hatch.ToString("F2") + (open ? " open: steps linked, placed=" + stairway.Placed.valid : " closed: steps unlinked"));
            }
        }

        /// <summary>How high a crewman on a link stands (boat-local), and which way the steps run.</summary>
        internal bool TryStand(Vector3 local, out float height, out Vector3 direction)
        {
            Stairway nearest = null;
            float best = 0.5f, bestAlong = 0f;
            foreach (var stairway in _stairways)
            {
                Vector3 from = local - stairway.Hatch;
                float along = Vector3.Dot(from, stairway.Direction);
                Vector3 off = from - stairway.Direction * along;
                off.y = 0f;
                if (off.magnitude >= best
                    || along < stairway.Way[0].Along - 0.5f || along > stairway.Way[stairway.Way.Count - 1].Along + 0.5f)
                    continue;
                best = off.magnitude;
                bestAlong = along;
                nearest = stairway;
            }
            height = nearest != null ? StairwayTrace.HeightAt(nearest.Way, bestAlong) : 0f;
            direction = nearest != null ? nearest.Direction : Vector3.zero;
            if (nearest != null)
                nearest.LastUsed = Time.time;
            return nearest != null;
        }

        /// <summary>Whether a point (world) on the NavMesh is joined to one of the decks. True when none were made out.</summary>
        internal bool IsOnDeck(Vector3 world) => _decks.Count == 0
            || NavMesh.SamplePosition(world, out var hit, 0.3f, NavMesh.AllAreas) && _decks.Any(d => Joined(d, hit.position));

        // ------------------------------------------------------------------ finding them
        private void FindDecks(List<Vector3> points)
        {
            var counts = new List<int>();
            var found = new List<Vector3>();
            foreach (var point in points)
            {
                if (!NavMesh.SamplePosition(point, out var hit, 0.3f, NavMesh.AllAreas))
                    continue;
                int deck = found.FindIndex(d => Joined(d, hit.position));
                if (deck >= 0)
                {
                    counts[deck]++;
                    continue;
                }
                found.Add(hit.position);
                counts.Add(1);
            }
            for (int i = 0; i < found.Count; i++)
                if (counts[i] >= DeckMinSamples)
                    _decks.Add(found[i]);
        }

        private static bool Joined(Vector3 a, Vector3 b)
        {
            var path = new NavMeshPath();
            return NavMesh.CalculatePath(a, b, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete;
        }

        private List<List<Collider>> HatchLeaves()
        {
            var hatches = new List<List<Collider>>();
            foreach (var leaf in _proxy.MovingHatches)
            {
                Vector3 at = LeafLocal(leaf);
                var hatch = hatches.FirstOrDefault(h => h.Any(l => Vector3.Distance(LeafLocal(l), at) < LeafSpread));
                if (hatch != null)
                    hatch.Add(leaf);
                else
                    hatches.Add(new List<Collider> { leaf });
            }
            return hatches;
        }

        private Vector3 LeafLocal(Collider leaf) => _proxy.WalkCol.InverseTransformPoint(leaf.transform.position);

        private Stairway Trace(List<Collider> leaves)
        {
            Vector3 hatch = Vector3.zero;
            foreach (var leaf in leaves)
                hatch += LeafLocal(leaf) / leaves.Count;

            Vector3 above = hatch + Vector3.up * 1f;
            if (!TryRest(above, out float start))
                return null;

            Stairway best = null;
            foreach (var direction in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
            {
                var way = StairwayTrace.Find(start, Spacing, Reach, ProxyNavMeshNavigationProvider.AgentClimb,
                    (along, from) => RestAt(hatch + direction * along, from),
                    (along, height) => DeckAt(hatch + direction * along, height, out _));
                if (way == null || (best != null && way.Count >= best.Way.Count))
                    continue;

                var stairway = new Stairway { Leaves = leaves, Hatch = hatch, Direction = direction, Way = way };
                if (!TryEnd(stairway, way[0], -direction, out var from2) || !TryEnd(stairway, way[way.Count - 1], direction, out var to))
                    continue;
                stairway.Link = new NavMeshLinkData
                {
                    startPosition = from2,
                    endPosition = to,
                    width = 0f,
                    costModifier = -1f,
                    bidirectional = true,
                    area = 0,
                    agentTypeID = 0
                };
                best = stairway;
            }
            if (best != null)
                CrewDebugLog.Debug(Phase, "steps found at hatch " + hatch.ToString("F2") + " from " + best.At(best.Way[0]).ToString("F2")
                    + " to " + best.At(best.Way[best.Way.Count - 1]).ToString("F2"));
            return best;
        }

        // Where the link meets the deck: a little in from its edge when there is room.
        private bool TryEnd(Stairway stairway, StairwayTrace.Point end, Vector3 onward, out Vector3 world)
        {
            Vector3 local = stairway.At(end);
            int deck = DeckAt(local, local.y, out world);
            if (deck == 0)
                return false;
            if (DeckAt(local + onward * EndInset, local.y, out var inside) == deck)
                world = inside;
            return true;
        }

        // The deck (counted from 1) whose NavMesh is right under a body resting at a height; 0 for none.
        private int DeckAt(Vector3 local, float height, out Vector3 world)
        {
            local.y = height;
            Vector3 point = Root.TransformPoint(local);
            world = point;
            if (!NavMesh.SamplePosition(point, out var hit, 0.3f, NavMesh.AllAreas))
                return 0;
            Vector3 off = hit.position - point;
            off.y = 0f;
            if (off.magnitude > 0.05f)
                return 0;
            world = hit.position;
            Vector3 at = hit.position;
            return _decks.FindIndex(d => Joined(d, at)) + 1;
        }

        private float? RestAt(Vector3 local, float from)
        {
            local.y = from + ProxyNavMeshNavigationProvider.AgentClimb;
            if (!TryRest(local, out float height))
                return null;
            local.y = height + 0.1f;
            int count = Physics.RaycastNonAlloc(Root.TransformPoint(local), Vector3.up, Hits, HeadRoom - 0.1f, Mask, QueryTriggerInteraction.Ignore);
            return Nearest(count) < float.MaxValue ? (float?)null : height;
        }

        // How low a round body let down from here comes to rest: on the floor, or between the sides of the hull.
        private bool TryRest(Vector3 fromLocal, out float height)
        {
            const float radius = ProxyNavMeshNavigationProvider.AgentRadius;
            height = 0f;
            Vector3 center = Root.TransformPoint(fromLocal + Vector3.up * radius);
            float drop = Nearest(Physics.SphereCastNonAlloc(center, radius, Vector3.down, Hits, 5f, Mask, QueryTriggerInteraction.Ignore));
            // A distance of 0 is something the body already touches where it starts: no room for it.
            if (drop <= 0f || drop == float.MaxValue)
                return false;
            height = fromLocal.y - drop;
            return true;
        }

        private static readonly RaycastHit[] Hits = new RaycastHit[32];

        // Only this proxy counts: the one it replaces is still in the same place until the end of the frame.
        private float Nearest(int count)
        {
            float nearest = float.MaxValue;
            for (int i = 0; i < count; i++)
                if (Hits[i].distance < nearest && Hits[i].collider.transform.IsChildOf(Root))
                    nearest = Hits[i].distance;
            return nearest;
        }

        // ------------------------------------------------------------------ open or closed
        private bool IsOpen(Stairway stairway)
        {
            if (!_proxy.WalkCol)
                return false;
            foreach (var leaf in stairway.Leaves)
            {
                if (!leaf || !leaf.enabled || !leaf.gameObject.activeInHierarchy)
                    continue;
                foreach (var point in stairway.Way)
                {
                    // To each side of the middle, where two shut leaves meet and may leave a crack.
                    Vector3 side = Vector3.Cross(Vector3.up, stairway.Direction) * SideCheck;
                    Vector3 head = stairway.At(point) + Vector3.up * HeadRoom;
                    if (Covers(leaf, head + side) || Covers(leaf, head - side))
                        return false;
                }
            }
            return true;
        }

        private bool Covers(Collider leaf, Vector3 headLocal) =>
            leaf.Raycast(new Ray(_proxy.WalkCol.TransformPoint(headLocal), -_proxy.WalkCol.up), out _, HeadRoom - 0.3f);
    }
}
