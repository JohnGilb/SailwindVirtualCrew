using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>A place for one citizen, in the port's frame (the floating origin moves the port, not these).</summary>
    internal sealed class CitizenSpot
    {
        internal CitizenActivity Activity;
        /// <summary>Where they stand, or the floor under the seat they sit on.</summary>
        internal Vector3 Stand;
        internal Vector3 LookAt;
        internal ShopArea Shop;
        internal Tavern Tavern;
        /// <summary>A seat: its top above the floor, and where to walk up to before sitting down.</summary>
        internal bool Seated;
        internal float SeatHeight;
        /// <summary>The last stretch, off the NavMesh (into the tavern, up to a seat), walked straight; the first is reachable.</summary>
        internal List<Vector3> WayIn;
        /// <summary>Who has taken it, or null.</summary>
        internal object TakenBy;

        /// <summary>The last point that can be walked to along the NavMesh.</summary>
        internal Vector3 Reach => WayIn != null && WayIn.Count > 0 ? WayIn[0] : Stand;
    }

    /// <summary>
    /// The places a port's citizens can be: in front of the stalls, on furniture out of doors, at open corners of the
    /// streets, and where crates are set down. Found once after each bake of the port's NavMesh, a little a frame, so
    /// choosing where to go later costs a list lookup and one path.
    /// </summary>
    internal sealed class CitizenSpots
    {
        private const string Phase = "Citizens";
        internal const float TownRadius = 110f;
        private const float CustomerDistance = 1.6f;
        private const float SideBySide = 0.95f;
        private const float SpotSpacing = 0.85f;
        // For the usual crowd; a larger one gets more corners, closer together.
        private const float StrollSpacing = 5f, TightestStrollSpacing = 2.4f;
        private const int MaxStrolls = 30;
        private const int MaxSeats = 24;
        private const int MaxLedges = 16;
        private const int MaxCrateSpots = 12, MaxCrateSpotsInCrowd = 26, MaxQuaySpots = 12, MaxQuaySpotsInCrowd = 36;
        private const float HubSnap = 2f;
        // Crates keep this clear of a bollard, so the Captain can get at it.
        private const float BollardClearance = 2f;

        private readonly Transform _root;
        private readonly PortDude _dude;
        private readonly System.Random _random;
        // The most citizens there will be, and that against the usual (at least 1).
        private readonly int _crowd;
        private readonly float _crowding;
        private int CrateSpotsWanted => Mathf.Min(MaxCrateSpotsInCrowd, Mathf.RoundToInt(MaxCrateSpots * _crowding));

        internal List<CitizenSpot> Stalls { get; } = new List<CitizenSpot>();
        internal List<CitizenSpot> Seats { get; } = new List<CitizenSpot>();
        internal List<CitizenSpot> Strolls { get; } = new List<CitizenSpot>();
        /// <summary>Where crates stand or may be set down: the crate's own place.</summary>
        internal List<CitizenSpot> CrateSpots { get; } = new List<CitizenSpot>();
        /// <summary>The mooring bollards: where ships lie and cargo comes and goes.</summary>
        internal List<Vector3> Bollards { get; private set; } = new List<Vector3>();
        private List<Vector3> _allBollards = new List<Vector3>();
        internal List<ShopArea> Shops { get; private set; } = new List<ShopArea>();
        internal List<Tavern> Taverns { get; private set; } = new List<Tavern>();
        internal Vector3 Hub { get; private set; }
        internal bool Found { get; private set; }
        internal int Places => Stalls.Count + Seats.Count + Strolls.Count;

        internal CitizenSpots(Transform root, PortDude dude, System.Random random, int crowd)
        {
            _crowd = crowd;
            _crowding = Mathf.Max(1f, crowd / (float)CitizenRules.UsualCrowd);
            _root = root;
            _dude = dude;
            _random = random;
        }

        internal Vector3 World(Vector3 local) => local + _root.position;
        internal Vector3 Local(Vector3 world) => world - _root.position;

        /// <summary>Looks the port over; each step is a small piece of work. The NavMesh must be ready.</summary>
        internal IEnumerator Survey()
        {
            Vector3 centre = _dude.transform.position;
            Shops = UnityEngine.Object.FindObjectsOfType<ShopArea>()
                .Where(s => s && Flat(s.transform.position - centre).magnitude <= TownRadius + 20f).ToList();
            yield return null;
            Taverns = UnityEngine.Object.FindObjectsOfType<Tavern>()
                .Where(t => t && Flat(t.transform.position - centre).magnitude <= TownRadius + 20f).ToList();
            yield return null;
            _allBollards = UnityEngine.Object.FindObjectsOfType<GPButtonDockMooring>().Where(d => d).Select(d => Local(d.transform.position)).ToList();
            var docks = _allBollards.Where(d => Flat(World(d) - centre).magnitude <= TownRadius).ToList();
            Bollards = docks;
            yield return null;

            // Somewhere from which most of the town can be walked to: the bake has islands (roofs, rooms behind a
            // threshold, the trader's own office), and a hub on one of those would leave the town empty.
            var marks = new List<Vector3> { Local(centre + Flat(_dude.transform.forward).normalized * 2.5f) };
            marks.AddRange(Shops.Select(s => Local(Front(s, 0f, out _))));
            marks.AddRange(docks.Where((d, i) => i % Mathf.Max(1, docks.Count / 4) == 0));
            var snapped = new List<Vector3>();
            foreach (var m in marks)
            {
                if (ShoreNavMesh.TrySnap(World(m), HubSnap, out var p))
                    snapped.Add(Local(p));
                yield return null;
            }
            var reached = new int[snapped.Count];
            for (int i = 0; i < snapped.Count; i++)
            {
                for (int j = i + 1; j < snapped.Count; j++)
                {
                    if (ShoreNavMesh.TryPathLength(World(snapped[i]), World(snapped[j]), out _))
                    {
                        reached[i]++;
                        reached[j]++;
                    }
                    yield return null;
                }
                // More than half the town from here: as good a hub as any.
                if (reached[i] * 2 > snapped.Count)
                    break;
            }
            if (snapped.Count == 0)
            {
                CrewDebugLog.Debug(Phase, "No ground to walk on in this town.");
                yield break;
            }
            Hub = snapped[Array.IndexOf(reached, reached.Max())];

            foreach (var shop in Shops)
            {
                // The tavern's bar is for drinkers (ShoreLeaveSpots finds the way in).
                if (Taverns.Any(t => ShoreLeaveSpots.BarOf(t, Shops) == shop))
                    continue;
                foreach (float step in new[] { 0f, 1f, -1f })
                {
                    Vector3 front = Front(shop, step * SideBySide, out var keeper);
                    if (ShoreNavMesh.TrySnap(front, 0.7f, out var p) && Reachable(p))
                        Add(Stalls, new CitizenSpot { Activity = CitizenActivity.Shop, Stand = Local(p), LookAt = Local(keeper), Shop = shop }, SpotSpacing);
                    yield return null;
                }
                // Goods come and go beside the stall.
                foreach (float step in new[] { 2.6f, -2.6f })
                {
                    if (CrateSpots.Count < CrateSpotsWanted && ShoreNavMesh.TrySnap(Front(shop, step, out _), 0.7f, out var p) && Reachable(p))
                        AddCrateSpot(p);
                    yield return null;
                }
            }

            var warehouse = Warehouse();
            var crateMarks = new List<Vector3> { centre + Flat(_dude.transform.forward).normalized * 4f + Flat(_dude.transform.right).normalized * 2f };
            if (warehouse.HasValue) crateMarks.Add(warehouse.Value);
            foreach (var mark in crateMarks)
            {
                if (ShoreNavMesh.TrySnap(mark, 2.5f, out var p) && Reachable(p))
                    AddCrateSpot(p);
                yield return null;
            }

            // All along the quays, where the player sees people carry cargo.
            int quay = 0, quayWanted = docks.Count > 0 ? Mathf.Min(MaxQuaySpotsInCrowd, Mathf.RoundToInt(MaxQuaySpots * _crowding)) : 0;
            for (int i = 0; i < quayWanted * 6 && quay < quayWanted; i++)
            {
                if (ShoreNavMesh.TrySampleNear(World(docks[_random.Next(docks.Count)]), 9f, _random, out var p) && Reachable(p) && AddCrateSpot(p))
                    quay++;
                yield return null;
            }

            var seats = FindSeats();
            while (seats.MoveNext())
                yield return null;

            // Corners and streets with room around them, near the stalls for the most part.
            int most = Mathf.Max(MaxStrolls, _crowd * 2);
            float spacing = Mathf.Max(TightestStrollSpacing, StrollSpacing / Mathf.Sqrt(_crowding));
            float around = Mathf.Min(30f, 16f * Mathf.Sqrt(_crowding));
            // A full town ends the search: 160 misses on end.
            for (int i = 0, misses = 0; i < 160 * _crowding && Strolls.Count < most && misses < 160; i++)
            {
                misses++;
                bool byStall = Stalls.Count > 0 && i % 3 != 0;
                Vector3 about = World(byStall ? Stalls[_random.Next(Stalls.Count)].Stand : Hub);
                if (ShoreNavMesh.TrySampleNear(about, byStall ? around : TownRadius * 0.8f, _random, out var p)
                    && IsApart(Strolls, Local(p), spacing) && IsApart(Stalls, Local(p), 1.6f) && HasRoom(p) && Reachable(p))
                {
                    misses = 0;
                    Vector3 toHub = Flat(World(Hub) - p);
                    Vector3 facing = Quaternion.Euler(0f, _random.Next(-100, 101), 0f) * (toHub.sqrMagnitude > 1f ? toHub.normalized : Vector3.forward);
                    Strolls.Add(new CitizenSpot { Activity = CitizenActivity.Stroll, Stand = Local(p), LookAt = Local(p + facing * 8f) });
                }
                yield return null;
            }

            var ledges = FindLedges();
            while (ledges.MoveNext())
                yield return null;
            Found = Places > 0;
            CrewDebugLog.Debug(Phase, "Looked over " + (_dude && _dude.GetPort() ? _dude.GetPort().GetPortName() : "the port") + ": " + Describe());
        }

        internal string Describe() => Shops.Count + " shops with " + Stalls.Count + " places in front, " + Taverns.Count + " taverns, "
            + Seats.Count + " seats, " + Strolls.Count + " street corners, " + CrateSpots.Count + " places for crates";

        /// <summary>A place in the tavern, at the bar or on a stool, or null when there's none free or no way in.</summary>
        internal CitizenSpot TavernPlace(object who)
        {
            if (Taverns.Count == 0)
                return null;
            var found = ShoreLeaveSpots.TavernPlaceFor(who, World(Hub), Taverns[_random.Next(Taverns.Count)], Shops, _random);
            if (found == null)
                return null;
            var spot = new CitizenSpot
            {
                Activity = CitizenActivity.Tavern,
                Stand = Local(found.StandWorld),
                LookAt = Local(found.StandWorld + found.Facing * Vector3.forward * 1.5f),
                Shop = found.Shop,
                Tavern = found.Tavern,
                WayIn = found.WayIn?.Select(Local).ToList(),
            };
            if (found.SeatHips.HasValue)
            {
                spot.Seated = true;
                spot.SeatHeight = found.SeatHips.Value.y - found.StandWorld.y;
            }
            return spot;
        }

        // ---------------------------------------------------------------- finding

        private static Vector3 Front(ShopArea shop, float aside, out Vector3 keeperAt)
        {
            Vector3 outward = Vector3.forward;
            keeperAt = shop.transform.position;
            var keeper = shop.GetShopkeeper();
            if (keeper)
                ShoreLeaveSpots.KeeperPost(keeper, out keeperAt, out outward);
            outward = Flat(outward).sqrMagnitude > 0.01f ? Flat(outward).normalized : Vector3.forward;
            return keeperAt + outward * CustomerDistance + Vector3.Cross(Vector3.up, outward) * aside;
        }

        private Vector3? Warehouse()
        {
            var market = _dude.GetPort() ? _dude.GetPort().GetComponent<IslandMarket>() : null;
            var area = market ? market.GetWarehouseArea() : null;
            if (!area)
                return null;
            var col = area.GetComponent<Collider>();
            return col ? col.bounds.center : area.transform.position;
        }

        private bool Reachable(Vector3 world) =>
            ShoreNavMesh.TryPathLength(World(Hub), world, out float length) && length < TownRadius * 2f;

        private static bool Add(List<CitizenSpot> list, CitizenSpot spot, float spacing)
        {
            if (!IsApart(list, spot.Stand, spacing))
                return false;
            list.Add(spot);
            return true;
        }

        private bool AddCrateSpot(Vector3 world) =>
            IsClearOfBollards(Local(world)) && HasRoom(world) && Add(CrateSpots, new CitizenSpot { Activity = CitizenActivity.Haul, Stand = Local(world), LookAt = Local(world) }, 2.2f);

        private bool IsClearOfBollards(Vector3 local)
        {
            foreach (var b in _allBollards)
                if ((b - local).sqrMagnitude < BollardClearance * BollardClearance)
                    return false;
            return true;
        }

        private static bool IsApart(List<CitizenSpot> list, Vector3 local, float spacing)
        {
            foreach (var s in list)
                if ((s.Stand - local).sqrMagnitude < spacing * spacing)
                    return false;
            return true;
        }

        // Open on most sides at chest height: not in a doorway, a passage or a corner.
        private static bool HasRoom(Vector3 world)
        {
            int open = 0;
            for (int i = 0; i < 6; i++)
                if (!ShoreLeaveSpots.IsBlocked(world + Vector3.up * 1.2f, world + Vector3.up * 1.2f + Quaternion.Euler(0f, i * 60f, 0f) * Vector3.forward * 1.3f))
                    open++;
            return open >= 5;
        }

        // Furniture to sit on, by shape (the game's stools are small tables): a top at knee height no wider than a stool,
        // clear above, beside ground that can be walked to, with room in front for the legs.
        private IEnumerator FindSeats()
        {
            var colliders = Physics.OverlapSphere(World(Hub), TownRadius, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => c && (IsSeatSized(c.bounds.size) || IsBenchSized(c.bounds.size)) && !c.attachedRigidbody && !c.GetComponentInParent<ShipItem>() && !c.GetComponentInParent<ItemRigidbody>()
                    && !c.GetComponentInParent<BoatRefs>() && !c.GetComponentInParent<RecruitPointer>()).ToList();
            yield return null;
            for (int i = colliders.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                var t = colliders[i]; colliders[i] = colliders[j]; colliders[j] = t;
            }
            foreach (var c in colliders)
            {
                if (Seats.Count >= MaxSeats)
                    yield break;
                if (!c)
                    continue;
                var b = c.bounds;
                if (!IsSeatSized(b.size))
                {
                    // Crates, benches and the like: perch on an edge, from whichever side can be walked up to.
                    for (int d = 0; d < 8; d++)
                    {
                        Vector3 into = Quaternion.Euler(0f, d * 45f, 0f) * Vector3.forward;
                        Vector3 outside = b.ClosestPoint(b.center - into * 5f) - into * 0.3f;
                        outside.y = b.min.y + 0.05f;
                        if (ShoreNavMesh.TrySnap(outside, 0.4f, out var beside) && ShoreLeaveSpots.TryGround(beside, out beside) && AddPerch(beside, into))
                            break;
                    }
                    yield return null;
                    continue;
                }
                Vector3 bottom = new Vector3(b.center.x, b.min.y, b.center.z);
                if (!ShoreNavMesh.TrySnap(bottom, 1.1f, out var ground))
                    continue;
                float height = b.max.y - ground.y;
                if (height < 0.28f || height > 0.68f || Mathf.Abs(b.min.y - ground.y) > 0.25f
                    || ShoreLeaveSpots.IsBlocked(new Vector3(b.center.x, b.max.y + 0.05f, b.center.z), new Vector3(b.center.x, b.max.y + 1.1f, b.center.z)))
                {
                    yield return null;
                    continue;
                }
                if (TrySeatFacing(b, ground.y, out var facing, out var stand) && Reachable(stand))
                {
                    Vector3 at = new Vector3(b.center.x, ground.y, b.center.z);
                    Add(Seats, new CitizenSpot
                    {
                        Activity = CitizenActivity.Sit,
                        Stand = Local(at),
                        LookAt = Local(at + facing * 4f),
                        Seated = true,
                        SeatHeight = height,
                        WayIn = new List<Vector3> { Local(stand) },
                    }, 0.8f);
                }
                yield return null;
            }
        }

        // Low walls, steps and crates by the streets: from the edge of the walkable ground, a flat top at seat height
        // half a step on, deep enough to sit on.
        private IEnumerator FindLedges()
        {
            for (int i = 0; i < 1500 && Seats.Count < MaxLedges; i++)
            {
                Vector3 about = World(Stalls.Count > 0 && i % 3 != 0 ? Stalls[_random.Next(Stalls.Count)].Stand : Hub);
                if (!ShoreNavMesh.TrySampleNear(about, i % 3 != 0 ? 22f : TownRadius * 0.7f, _random, out var sample)
                    || !ShoreNavMesh.TryFindEdge(sample, out var p) || !ShoreLeaveSpots.TryGround(p, out p))
                    continue;
                int first = _random.Next(12);
                for (int d = 0; d < 12; d++)
                    if (AddPerch(p, Quaternion.Euler(0f, (first + d) * 30f, 0f) * Vector3.forward))
                        break;
                yield return null;
            }
        }

        private bool AddPerch(Vector3 ground, Vector3 into)
        {
            if (!TryPerch(ground, into, out var seat, out float height) || !IsApart(Stalls, Local(ground), 1.8f) || !Reachable(ground))
                return false;
            return Add(Seats, new CitizenSpot
            {
                Activity = CitizenActivity.Sit,
                Stand = Local(seat),
                LookAt = Local(seat - into * 4f),
                Seated = true,
                SeatHeight = height,
                WayIn = new List<Vector3> { Local(ground) },
            }, 1.1f);
        }

        // Room to sit at seat height on what begins within half a metre of here in one direction, facing back this way.
        private static bool TryPerch(Vector3 ground, Vector3 into, out Vector3 seat, out float height)
        {
            seat = Vector3.zero;
            height = 0f;
            Vector3 front = ground + into * 0.45f, back = ground + into * 0.72f;
            if (!ShoreLeaveSpots.TryLedge(front, out var a) || !ShoreLeaveSpots.TryLedge(back, out var b))
                return false;
            height = a.y - ground.y;
            Vector3 side = Vector3.Cross(Vector3.up, into) * 0.22f;
            if (height < 0.28f || height > 0.68f || Mathf.Abs(a.y - b.y) > 0.04f
                || !ShoreLeaveSpots.TryLedge(a + side, out var l) || !ShoreLeaveSpots.TryLedge(a - side, out var r)
                || Mathf.Abs(l.y - a.y) > 0.04f || Mathf.Abs(r.y - a.y) > 0.04f)
                return false;
            Vector3 hips = ground + into * 0.55f;
            seat = new Vector3(hips.x, ground.y, hips.z);
            return !ShoreLeaveSpots.IsBlocked(new Vector3(hips.x, a.y + 0.08f, hips.z), new Vector3(hips.x, a.y + 1.1f, hips.z))
                && !ShoreLeaveSpots.IsBlocked(hips + Vector3.up * (height + 0.4f), hips - into * 1.2f + Vector3.up * (height + 0.4f));
        }

        private static bool IsSeatSized(Vector3 size) =>
            size.y > 0.25f && size.y < 0.75f && size.x > 0.28f && size.z > 0.28f && size.x < 0.95f && size.z < 0.95f;

        private static bool IsBenchSized(Vector3 size) =>
            size.y > 0.3f && size.y < 0.75f && size.x > 0.35f && size.z > 0.35f && size.x < 3f && size.z < 3f;

        // The side with the most open view whose ground in front can be stood on.
        private static bool TrySeatFacing(Bounds b, float floorY, out Vector3 facing, out Vector3 stand)
        {
            facing = stand = Vector3.zero;
            float best = 0f;
            Vector3 hips = new Vector3(b.center.x, b.max.y + 0.35f, b.center.z);
            for (int i = 0; i < 8; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward;
                Vector3 front = new Vector3(b.center.x, floorY, b.center.z) + dir * 0.75f;
                if (ShoreLeaveSpots.IsBlocked(hips, hips + dir * 0.9f) || !ShoreNavMesh.TrySnap(front, 0.35f, out var ground)
                    || Mathf.Abs(ground.y - floorY) > 0.25f)
                    continue;
                float view = ShoreLeaveSpots.IsBlocked(hips, hips + dir * 6f) ? 1f : 2f;
                view += Mathf.Repeat((b.center.x + b.center.z) * 7.3f + i * 0.37f, 0.9f);   // neighbours needn't all face one way
                if (view <= best)
                    continue;
                best = view;
                facing = dir;
                stand = ground;
            }
            return best > 0f;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v;
        }
    }
}
