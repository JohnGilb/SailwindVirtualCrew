using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>What a crewman on shore leave goes to do (docs/ShoreLeave.md, section 5).</summary>
    internal enum ShoreLeaveActivity
    {
        None,
        /// <summary>At a market stall, looking over the goods.</summary>
        Shop,
        /// <summary>At the tavern's bar with a drink.</summary>
        Tavern,
        /// <summary>Somewhere on the island with a view, looking around (sometimes sitting).</summary>
        Wander,
    }

    /// <summary>A place picked for one crewman: where to stand, what it is, what to look at there.</summary>
    internal sealed class ShoreLeaveSpot
    {
        internal ShoreLeaveActivity Activity;
        internal Vector3 StandWorld;
        internal Quaternion Facing;
        internal float PathMetres;
        internal ShopArea Shop;
        internal Tavern Tavern;
        /// <summary>Tavern: the drink the crewman holds (a copy of something the bar sells, or a cup).</summary>
        internal GameObject DrinkPrefab;
        /// <summary>Wander: sit down on arrival.</summary>
        internal bool Sit;
        /// <summary>Tavern: sitting on a stool or chair, hips here (world), facing <see cref="Facing"/>.</summary>
        internal Vector3? SeatHips;
        /// <summary>
        /// Inside a building the NavMesh doesn't reach (the tavern's room: the game's doorways have gaps a walker
        /// can't cross): the way in, from the last reachable point (the doorway) to just short of the stand, walked
        /// straight. Null when the NavMesh reaches the stand.
        /// </summary>
        internal List<Vector3> WayIn;

        public override string ToString() =>
            Activity + (Shop && !Tavern ? " '" + Shop.name + "'" : "") + (Tavern ? " tavern '" + Tavern.name + "'" : "")
            + " " + PathMetres.ToString("0") + " m" + (Sit ? " (sit)" : "") + (SeatHips.HasValue ? " (seated)" : "") + (WayIn != null ? " (inside)" : "");
    }

    /// <summary>
    /// Finds places for shore leave: open market stalls, the tavern's bar, and spots with a view, all within
    /// <see cref="ShoreLeaveRules.MaxWalkMetres"/> walking from the landing and not where another crewman stands.
    /// </summary>
    internal static class ShoreLeaveSpots
    {
        private const string Phase = "ShoreLeave";
        // Crew keep this far apart at their spots.
        private const float ClaimSpacing = 1.1f;
        // In front of a stall's keeper, where a customer stands.
        private const float CustomerDistance = 1.7f;
        // Side by side at a stall or the bar, this far apart.
        private const float SideBySide = 0.9f;
        // A shop belongs to a tavern (its bar) within this distance of the tavern's room trigger.
        private const float BarReach = 30f;
        // A bar off the NavMesh: the crewman steps straight in from at most this far.
        private const float MaxStepInside = 6f;
        // ...first straight in through the doorway, this far.
        private const float EntryStep = 1.5f;
        // Tavern seats: how often a drinker looks for one, how far from the keeper, how close together two may be,
        // and how far behind the seat the crewman walks to before sitting.
        private const double SeatChance = 0.6;
        private const float SeatSearchRadius = 7f;
        private const float SeatSpacing = 0.6f;
        private const float SeatApproach = 0.5f;
        // How far above or below the bar's floor a tavern's seats may stand (a terrace a step down).
        private const float TerraceStep = 0.6f;
        // Shops and taverns are looked for within this straight-line distance of the landing (a quick first cut).
        private const float SearchRadius = ShoreLeaveRules.MaxWalkMetres + 10f;
        private const float RescanSeconds = 20f;
        // The shops' hours (ShopArea: keepers go home from 18:00 to 07:00).
        private const float OpenHour = 7f, CloseHour = 18f;

        private static readonly Dictionary<object, Vector3> Claims = new Dictionary<object, Vector3>();
        private static List<ShopArea> _shops = new List<ShopArea>();
        private static List<Tavern> _taverns = new List<Tavern>();
        private static float _scannedAt = -999f;
        private static readonly Dictionary<Tavern, KnownDoor> Doors = new Dictionary<Tavern, KnownDoor>();

        /// <summary>A tavern's door as last found, about the tavern (the floating origin moves both). The search takes some 60 ms.</summary>
        private sealed class KnownDoor
        {
            internal bool Found;
            internal Vector3 Inside, Door;
            internal Vector3? Threshold;
            internal float At;
        }

        internal static IReadOnlyList<ShopArea> Shops => _shops;
        internal static IReadOnlyList<Tavern> Taverns => _taverns;

        internal static void Reset()
        {
            Claims.Clear();
            _shops.Clear();
            _taverns.Clear();
            Doors.Clear();
            _scannedAt = -999f;
        }

        internal static void Claim(object who, Vector3 world) => Claims[who] = world;

        internal static void Release(object who) => Claims.Remove(who);

        /// <summary>The floating origin moved the world: move the claims with it.</summary>
        internal static void Translate(Vector3 delta)
        {
            foreach (var key in Claims.Keys.ToList())
                Claims[key] += delta;
        }

        private static bool IsFree(object who, Vector3 world) => IsFree(who, world, ClaimSpacing);

        private static bool IsFree(object who, Vector3 world, float spacing)
        {
            foreach (var claim in Claims)
                if (claim.Key != who && Flat(claim.Value - world).magnitude < spacing)
                    return false;
            // The port's own people keep their places in the port's frame (Citizens).
            return !Citizens.IsTaken(who, world, spacing);
        }

        /// <summary>No crewman on leave has a place within <paramref name="spacing"/> of here.</summary>
        internal static bool IsFreeOfCrew(Vector3 world, float spacing)
        {
            foreach (var claim in Claims)
                if (Flat(claim.Value - world).magnitude < spacing)
                    return false;
            return true;
        }

        /// <summary>
        /// A place in <paramref name="tavern"/> for one of the port's citizens (docs/Citizens.md), reachable from
        /// <paramref name="from"/>; <paramref name="shops"/> are the port's, to find the bar among.
        /// </summary>
        internal static ShoreLeaveSpot TavernPlaceFor(object who, Vector3 from, Tavern tavern, List<ShopArea> shops, System.Random random) =>
            ShoreNavMesh.IsReady && tavern ? TryTavern(who, from, tavern, BarOf(tavern, shops), random) : null;

        /// <summary>Scenery stands between two points (the player, the crew, citizens and items don't count).</summary>
        internal static bool IsBlocked(Vector3 a, Vector3 b) => Blocked(a, b);

        /// <summary>
        /// A building stands between two points. Quicker than <see cref="IsBlocked"/>, and only sure of a yes: people, items,
        /// trees and small things count as nothing in the way, and so does a building's very edge, as its colliders are
        /// cruder than its walls.
        /// </summary>
        internal static bool IsBehindBuilding(Vector3 a, Vector3 b)
        {
            Vector3 d = b - a;
            float length = d.magnitude;
            if (length < 0.01f)
                return false;
            d /= length;
            return Physics.Raycast(a, d, out var near, length, SceneryMask, QueryTriggerInteraction.Ignore) && IsBuilding(near.collider)
                && near.collider.Raycast(new Ray(b, -d), out var far, length) && length - near.distance - far.distance > SolidDepth;
        }

        private const float SolidDepth = 1.5f;
        private static readonly Dictionary<int, bool> _buildings = new Dictionary<int, bool>();

        private static bool IsBuilding(Collider c)
        {
            int id = c.GetInstanceID();
            if (_buildings.TryGetValue(id, out bool building))
                return building;
            if (_buildings.Count > 4000)
                _buildings.Clear();
            string name = c.name.ToLowerInvariant();
            return _buildings[id] = c.bounds.size.y > 3f && !c.attachedRigidbody && !IsMover(c) && !name.Contains("tree") && !name.Contains("palm");
        }

        /// <summary>The ground under a point, within a metre or so of it.</summary>
        internal static bool TryGround(Vector3 point, out Vector3 floor) => TryFloor(point, out floor);

        /// <summary>
        /// Something flat to perch on under a point (a low wall, a step, a crate), not a boat; <paramref name="top"/> is
        /// its surface there.
        /// </summary>
        internal static bool TryLedge(Vector3 point, out Vector3 top)
        {
            top = point;
            if (!TryHit(point + Vector3.up * 1.2f, point - Vector3.up * 0.2f, out var hit) || hit.normal.y < 0.95f)
                return false;
            int layer = hit.collider.gameObject.layer;
            if (layer == LayerMask.NameToLayer("OnlyPlayerCol+Paintable") || layer == LayerMask.NameToLayer("BoatCapsule")
                || hit.collider.GetComponentInParent<BoatRefs>() || hit.collider.GetComponentInParent<ItemRigidbody>())
                return false;
            top = hit.point;
            return true;
        }

        // ------------------------------------------------------------------ the island's shops and taverns

        private static void Rescan(Vector3 landing)
        {
            if (Time.unscaledTime - _scannedAt < RescanSeconds)
                return;
            _scannedAt = Time.unscaledTime;
            _shops = Object.FindObjectsOfType<ShopArea>()
                .Where(s => s && Flat(s.transform.position - landing).magnitude <= SearchRadius)
                .ToList();
            _taverns = Object.FindObjectsOfType<Tavern>()
                .Where(t => t && Flat(t.transform.position - landing).magnitude <= SearchRadius)
                .ToList();
            CrewDebugLog.Debug(Phase, "Within reach of the landing: " + _shops.Count + " shops, " + _taverns.Count + " taverns.");
        }

        internal static bool IsOpen(ShopArea shop)
        {
            if (!shop)
                return false;
            var keeper = shop.GetShopkeeper();
            if (!keeper || !keeper.gameObject.activeInHierarchy)
                return false;
            if (shop.openAtNight || Sun.sun == null)
                return true;
            float hour = Sun.sun.localTime;
            return hour >= OpenHour && hour < CloseHour;
        }

        private static readonly AccessTools.FieldRef<Shopkeeper, Vector3> KeeperShopLocalPos =
            AccessTools.FieldRefAccess<Shopkeeper, Vector3>("shopLocalPos");
        private static readonly AccessTools.FieldRef<Shopkeeper, Quaternion> KeeperShopRotation =
            AccessTools.FieldRefAccess<Shopkeeper, Quaternion>("shopRotation");

        /// <summary>
        /// Where the keeper stands to serve, and which way they face: the post the game keeps for them, not where they
        /// are now (keepers walk home at night and back in the morning, facing the way they walk). Their current pose
        /// until the game has noted the post (Start).
        /// </summary>
        internal static void KeeperPost(Shopkeeper keeper, out Vector3 position, out Vector3 forward)
        {
            position = keeper.transform.position;
            forward = keeper.transform.forward;
            var parent = keeper.transform.parent;
            Quaternion rotation = KeeperShopRotation(keeper);
            if (!parent || rotation == default(Quaternion))
                return;
            position = parent.TransformPoint(KeeperShopLocalPos(keeper));
            forward = rotation * Vector3.forward;
        }

        /// <summary>The tavern's bar: the nearest shop by the tavern that sells something to drink.</summary>
        internal static ShopArea BarOf(Tavern tavern) => BarOf(tavern, _shops);

        internal static ShopArea BarOf(Tavern tavern, List<ShopArea> shops)
        {
            if (!tavern)
                return null;
            return shops
                .Where(s => s && Flat(s.transform.position - tavern.transform.position).magnitude <= BarReach && Drinks(s).Any())
                .OrderBy(s => Flat(s.transform.position - tavern.transform.position).magnitude)
                .FirstOrDefault();
        }

        private static IEnumerable<ShipItemBottle> Drinks(ShopArea shop) =>
            shop && shop.itemsForSale != null
                ? shop.itemsForSale.Where(i => i && !i.sold).Select(i => i.GetComponent<ShipItemBottle>()).Where(b => b)
                : Enumerable.Empty<ShipItemBottle>();

        /// <summary>Something the bar sells to drink, as a prefab to copy; a cup when the bar has nothing on show.</summary>
        internal static GameObject DrinkPrefabFor(ShopArea bar, System.Random random)
        {
            var drinks = Drinks(bar).ToList();
            if (drinks.Count > 0)
            {
                var prefab = CrewTemporaryItems.PrefabFor(drinks[random.Next(drinks.Count)]);
                if (prefab)
                    return prefab;
            }
            return CrewTemporaryItems.FindCupPrefab();
        }

        /// <summary>A shop's goods on show (not yet sold), to look at and talk about.</summary>
        internal static List<ShipItem> Goods(ShopArea shop) =>
            shop && shop.itemsForSale != null ? shop.itemsForSale.Where(i => i && !i.sold).ToList() : new List<ShipItem>();

        /// <summary>A shop item's name as the crew say it: "rum" for "41 rum (Clone)".</summary>
        internal static string ItemName(ShipItem item)
        {
            if (!item)
                return null;
            string name = item.name ?? "";
            name = name.Replace("(Clone)", "").Trim();
            int i = 0;
            while (i < name.Length && (char.IsDigit(name[i]) || name[i] == ' ' || name[i] == '_' || name[i] == '-'))
                i++;
            name = name.Substring(i).Replace('_', ' ').Trim();
            return name.Length > 0 ? name.ToLowerInvariant() : null;
        }

        /// <summary>The price a stall asks for an item ("12 lions"), or null when the keeper can't say yet.</summary>
        internal static string PriceOf(ShopArea shop, ShipItem item)
        {
            var keeper = shop ? shop.GetShopkeeper() : null;
            if (!keeper || !item)
                return null;
            try { return keeper.GetLocalPriceString(item); }
            catch { return null; }   // the keeper hasn't met its region trigger yet
        }

        // ------------------------------------------------------------------ choosing

        /// <summary>
        /// Picks somewhere for <paramref name="who"/> to go from <paramref name="from"/>: a stall, the tavern or a
        /// spot to look around, weighted by the time of day (closed stalls drop out at night). Null when nothing is
        /// reachable (no NavMesh yet).
        /// </summary>
        internal static ShoreLeaveSpot Choose(object who, Vector3 landing, Vector3 from, System.Random random, ShoreLeaveActivity last)
        {
            if (!ShoreNavMesh.IsReady)
                return null;
            Rescan(landing);

            bool night = Sun.sun != null && (Sun.sun.localTime >= CloseHour || Sun.sun.localTime < OpenHour);
            var openShops = _shops.Where(IsOpen).Where(s => !_taverns.Any(t => BarOf(t) == s)).ToList();
            var taverns = _taverns.Where(t => t).ToList();

            // Weights: day mostly the stalls, then wandering, then the tavern; at night the tavern.
            float shopWeight = openShops.Count > 0 ? (night ? 0f : 5f) : 0f;
            float tavernWeight = taverns.Count > 0 ? (night ? 6f : 2f) : 0f;
            float wanderWeight = night ? 1.5f : 3f;
            // Not the same thing twice running if there's a choice.
            if (last == ShoreLeaveActivity.Shop && openShops.Count < 2) shopWeight *= 0.3f;
            if (last == ShoreLeaveActivity.Tavern) tavernWeight *= 0.3f;
            if (last == ShoreLeaveActivity.Wander) wanderWeight *= 0.6f;

            for (int attempt = 0; attempt < 4; attempt++)
            {
                float total = shopWeight + tavernWeight + wanderWeight;
                double roll = random.NextDouble() * total;
                ShoreLeaveSpot spot = null;
                if (roll < shopWeight)
                {
                    spot = TryShop(who, landing, openShops[random.Next(openShops.Count)], random);
                    if (spot == null) shopWeight *= 0.5f;
                }
                else if (roll < shopWeight + tavernWeight)
                {
                    var tavern = taverns[random.Next(taverns.Count)];
                    spot = TryTavern(who, landing, tavern, BarOf(tavern), random);
                    if (spot == null) tavernWeight *= 0.5f;
                }
                else
                {
                    spot = TryWander(who, landing, from, random);
                }
                if (spot != null)
                    return spot;
            }
            return TryWander(who, landing, from, random);
        }

        private static ShoreLeaveSpot TryShop(object who, Vector3 landing, ShopArea shop, System.Random random)
        {
            var keeper = shop.GetShopkeeper();
            Vector3 centre = shop.transform.position, outward = Vector3.forward;
            if (keeper)
            {
                KeeperPost(keeper, out centre, out outward);
                outward = Flat(outward).normalized;
            }
            if (outward.sqrMagnitude < 0.01f) outward = Vector3.forward;
            Vector3 front = centre + outward * CustomerDistance;
            if (!TryStandNear(who, landing, front, outward, out var stand, out float path))
                return null;
            Vector3 look = centre;
            return new ShoreLeaveSpot
            {
                Activity = ShoreLeaveActivity.Shop,
                StandWorld = stand,
                Facing = ShoreWalk.LookRotation(stand, look, Quaternion.identity),
                PathMetres = path,
                Shop = shop,
            };
        }

        private static ShoreLeaveSpot TryTavern(object who, Vector3 landing, Tavern tavern, ShopArea bar, System.Random random)
        {
            var keeper = bar ? bar.GetShopkeeper() : null;
            Vector3 centre, outward;
            if (keeper)
            {
                KeeperPost(keeper, out centre, out outward);
                outward = Flat(outward).normalized;
            }
            else
            {
                // No bar on show: the tavern's room, wherever the crew can get to near it.
                var col = tavern.GetComponent<Collider>();
                centre = col ? col.bounds.center : tavern.transform.position;
                outward = Flat(landing - centre).normalized;
            }
            if (outward.sqrMagnitude < 0.01f) outward = Vector3.forward;
            if (random.NextDouble() < SeatChance)
            {
                var seated = TrySeat(who, landing, tavern, centre, centre + outward * CustomerDistance);
                if (seated != null)
                {
                    seated.Shop = bar;
                    seated.Tavern = tavern;
                    seated.DrinkPrefab = DrinkPrefabFor(bar, random);
                    return seated;
                }
            }
            Vector3 front = centre + outward * CustomerDistance;
            if (!TryStandInside(who, landing, tavern, front, outward, out var stand, out var wayIn, out float path))
            {
                // No room at the bar: by the door, where one can be found, not against whichever wall is nearest the bar.
                Vector3 near = front;
                if (TryFloor(front, out var frontFloor) && !IsJoined(landing, frontFloor)
                    && TryDoorOf(tavern, landing, frontFloor, out var door, out _, out _))
                    near = door;
                if (!TryStandNear(who, landing, near, outward, out stand, out path, inSight: true))
                    return null;
            }
            return new ShoreLeaveSpot
            {
                Activity = ShoreLeaveActivity.Tavern,
                StandWorld = stand,
                Facing = ShoreWalk.LookRotation(stand, centre, Quaternion.identity),
                PathMetres = path,
                Shop = bar,
                Tavern = tavern,
                DrinkPrefab = DrinkPrefabFor(bar, random),
                WayIn = wayIn,
            };
        }

        private static ShoreLeaveSpot TryWander(object who, Vector3 landing, Vector3 from, System.Random random)
        {
            ShoreLeaveSpot best = null;
            float bestScore = float.MinValue;
            for (int i = 0; i < 10; i++)
            {
                if (!ShoreNavMesh.TrySampleRandom(landing, ShoreLeaveRules.MaxWalkMetres, random, out var point))
                    continue;
                if (!IsFree(who, point) || Flat(point - from).magnitude < 8f)
                    continue;
                if (!ShoreNavMesh.TryPathLength(landing, point, out float path) || path > ShoreLeaveRules.MaxWalkMetres)
                    continue;
                // Prefer a view: higher ground and room around (few obstacles within a few metres at eye height).
                float score = (point.y - landing.y) + OpenSides(point) * 2f + (float)random.NextDouble() * 6f;
                if (score <= bestScore)
                    continue;
                bestScore = score;
                Vector3 toSea = Flat(point - landing);
                // Face away from the landing (inland, or out over the view), with some freedom.
                Quaternion facing = toSea.sqrMagnitude > 1f
                    ? Quaternion.LookRotation(toSea.normalized, Vector3.up) * Quaternion.Euler(0f, (float)(random.NextDouble() * 140 - 70), 0f)
                    : Quaternion.Euler(0f, (float)(random.NextDouble() * 360), 0f);
                best = new ShoreLeaveSpot
                {
                    Activity = ShoreLeaveActivity.Wander,
                    StandWorld = point,
                    Facing = facing,
                    PathMetres = path,
                    Sit = random.NextDouble() < 0.4,
                };
            }
            return best;
        }

        // How many of eight directions are open at chest height for 4 m: a spot with a view rather than against a wall.
        private static int OpenSides(Vector3 point)
        {
            int open = 0;
            Vector3 chest = point + Vector3.up * 1.3f;
            for (int i = 0; i < 8; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward;
                if (!Physics.Raycast(chest, dir, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    open++;
            }
            return open;
        }

        // The NavMesh is right here and joined to the landing: a room's floor can be a patch of its own, cut off from
        // the town (the inn at Dragon Cliffs).
        private static bool IsJoined(Vector3 landing, Vector3 floor) =>
            ShoreNavMesh.TrySnap(floor, 0.3f, out var point) && ShoreNavMesh.TryPathLength(landing, point, out _);

        // A free spot near where a customer stands, stepping sideways along the counter until one is free;
        // inSight: with no wall between it and there.
        private static bool TryStandNear(object who, Vector3 landing, Vector3 front, Vector3 outward, out Vector3 stand, out float path, bool inSight = false)
        {
            stand = Vector3.zero;
            path = 0f;
            Vector3 side = Vector3.Cross(Vector3.up, outward).normalized;
            float[] steps = { 0f, 1f, -1f, 2f, -2f, 3f, -3f };
            foreach (float step in steps)
            {
                Vector3 target = front + side * step * SideBySide;
                if (!ShoreNavMesh.TryFindReachableNear(target, landing, ShoreLeaveRules.MaxWalkMetres, 8f, out var point, out path))
                    continue;
                if (!IsFree(who, point) || inSight && (Mathf.Abs(point.y - front.y) > TerraceStep || !SeesIn(point, front)))
                    continue;
                stand = point;
                return true;
            }
            return false;
        }

        /// <summary>
        /// A place at the bar itself, in the room, when the NavMesh stops at the doorway: the floor there, and the
        /// nearest reachable point a short, clear step away. <paramref name="doorway"/> is null when the NavMesh
        /// reaches the bar after all (the stand is then an ordinary reachable point).
        /// </summary>
        private static bool TryStandInside(object who, Vector3 landing, Tavern tavern, Vector3 front, Vector3 outward, out Vector3 stand, out List<Vector3> wayIn, out float path)
        {
            stand = Vector3.zero;
            wayIn = null;
            path = 0f;
            if (!TryFloor(front, out var frontFloor))
                return false;
            if (IsJoined(landing, frontFloor))
                return false;   // the NavMesh reaches the bar: an ordinary stand does
            if (!TryDoorway(tavern, landing, frontFloor, out var door, out var entry, out float doorPath))
                return false;

            Vector3 side = Vector3.Cross(Vector3.up, outward).normalized;
            float[] steps = { 0f, 1f, -1f, 2f, -2f };
            float[] depths = { 0f, 0.9f };
            foreach (float depth in depths)
                foreach (float step in steps)
                {
                    Vector3 target = front + side * step * SideBySide + outward * depth;
                    if (!TryFloor(target, out var floor) || Mathf.Abs(floor.y - frontFloor.y) > 0.35f || !IsFree(who, floor))
                        continue;
                    if (!TryWayTo(door, entry, floor, out wayIn))
                        continue;
                    stand = floor;
                    path = doorPath + Length(wayIn, floor);
                    return true;
                }
            return false;
        }

        // The way into a room off the NavMesh: a reachable point within a few metres of <paramref name="inside"/> that
        // can see into the room (the doorway), and a point a step straight in from it (the doorway itself when that
        // step is blocked). The nearest reachable point is often just outside a wall (Neverdin's inn: behind the
        // bar), so this looks all round for one with a clear line in, taking the shortest walk.
        private static bool TryDoorway(Tavern tavern, Vector3 landing, Vector3 inside, out Vector3 door, out Vector3 entry, out float doorPath)
        {
            entry = Vector3.zero;
            if (!TryDoorOf(tavern, landing, inside, out door, out var threshold, out doorPath))
                return false;
            // Over the threshold onto the room's own patch of NavMesh, when the bake left the doorway cut off.
            if (threshold.HasValue && TryFloor(threshold.Value, out entry) && Mathf.Abs(entry.y - inside.y) <= 0.6f
                && IsClearStep(door, entry))
                return true;
            Vector3 inward = Flat(inside - door);
            float inDistance = Mathf.Min(EntryStep, inward.magnitude);
            entry = door + inward.normalized * inDistance;
            if (!TryFloor(entry, out entry) || Mathf.Abs(entry.y - inside.y) > 0.6f || !IsClearStep(door, entry))
                entry = door;
            return true;
        }

        private const int DoorDirections = 32;
        private const float DoorSearchStep = 0.5f;
        private const float DoorSnap = 0.6f;

        // How far past the room's own cut-off patch of NavMesh to look for ground joined to the shore.
        private const float BeyondThreshold = 3f;

        // Walking out from <paramref name="inside"/> in every direction, the first reachable point each way, kept when
        // nothing stands between it and the room at waist and chest height (a table may hide the knees). The bake
        // often leaves the room's floor as its own island of NavMesh (the door's threshold has a gap of about 0.4 m),
        // sometimes not: walkable ground that sees in but can't be reached is then the <paramref name="threshold"/>,
        // and the search carries on out to the first reachable point that sees it.
        private static bool TryFindDoor(Vector3 landing, Vector3 inside, out Vector3 door, out Vector3? threshold, out float doorPath)
        {
            door = Vector3.zero;
            threshold = null;
            doorPath = float.MaxValue;
            bool found = false;
            for (int i = 0; i < DoorDirections; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, i * 360f / DoorDirections, 0f) * Vector3.forward;
                Vector3? inner = null;
                for (float r = DoorSearchStep; r <= MaxStepInside + (inner.HasValue ? BeyondThreshold : 0f); r += DoorSearchStep)
                {
                    if (!ShoreNavMesh.TrySnap(inside + dir * r, DoorSnap, out var point))
                        continue;
                    if (inner.HasValue && Flat(point - inner.Value).sqrMagnitude < 0.01f)
                        continue;   // still snapping onto the threshold
                    // Walkable ground this way: a door if it sees in, else this direction is walled off.
                    if (Mathf.Abs(point.y - inside.y) > 1.6f || !SeesIn(point, inner ?? inside))
                        break;
                    if (ShoreNavMesh.TryPathLength(landing, point, out float path) && path <= ShoreLeaveRules.MaxWalkMetres)
                    {
                        if (path < doorPath)
                        {
                            door = point;
                            threshold = inner;
                            doorPath = path;
                            found = true;
                        }
                        break;
                    }
                    // Cut off from the shore: the first such point is the threshold; past it, keep going while it's in sight.
                    if (!inner.HasValue)
                    {
                        if (Flat(point - inside).magnitude > MaxStepInside)
                            break;
                        inner = point;
                    }
                }
            }
            return found;
        }

        private static bool SeesIn(Vector3 from, Vector3 to)
        {
            foreach (float h in new[] { 0.9f, 1.3f })
                if (Blocked(from + Vector3.up * h, to + Vector3.up * h))
                    return false;
            return true;
        }

        // From the door to a place off the town's NavMesh, that place left out: round the furniture where the bake has a
        // patch of its own there, else straight in.
        private static bool TryWayTo(Vector3 door, Vector3 entry, Vector3 to, out List<Vector3> way)
        {
            if (TryPatch(door, to, out way))
                return true;
            way = IsClearStep(entry, to) ? WayIn(door, entry) : IsClearStep(door, to) ? new List<Vector3> { door } : null;
            return way != null;
        }

        private static bool TryPatch(Vector3 door, Vector3 to, out List<Vector3> way)
        {
            way = null;
            if (!ShoreNavMesh.TryPatchWay(door, to, DoorSnap, out var corners) || Flat(corners[0] - door).magnitude > BeyondThreshold)
                return false;
            for (int i = 0; i < corners.Count; i++)
            {
                if (!TryFloor(corners[i], out var floor))
                    return false;
                corners[i] = floor;
            }
            // Over the gap at the door, and off the patch's edge at the end.
            if (!IsClearStep(door, corners[0]) || !IsClearStep(corners[corners.Count - 1], to))
                return false;
            if (Flat(corners[corners.Count - 1] - to).magnitude < 0.3f)
                corners.RemoveAt(corners.Count - 1);
            way = new List<Vector3> { door };
            way.AddRange(corners.Where(c => Flat(c - door).magnitude > 0.1f));
            return true;
        }

        private static float Length(List<Vector3> way, Vector3 end)
        {
            float length = (end - way[way.Count - 1]).magnitude;
            for (int i = 1; i < way.Count; i++)
                length += (way[i] - way[i - 1]).magnitude;
            return length;
        }

        // The tavern's door, searched for once and then only checked: people choose the tavern all day long.
        private static bool TryDoorOf(Tavern tavern, Vector3 landing, Vector3 inside, out Vector3 door, out Vector3? threshold, out float doorPath)
        {
            Vector3 about = tavern.transform.position;
            if (Doors.TryGetValue(tavern, out var known) && Flat(known.Inside + about - inside).magnitude < 0.3f)
            {
                door = known.Door + about;
                threshold = known.Threshold + about;
                doorPath = float.MaxValue;
                if (!known.Found && Time.unscaledTime - known.At < RescanSeconds)
                    return false;
                // Still there after another bake, and joined to where this one comes from.
                if (known.Found && ShoreNavMesh.TrySnap(door, 0.3f, out _) && ShoreNavMesh.TryPathLength(landing, door, out doorPath)
                    && doorPath <= ShoreLeaveRules.MaxWalkMetres)
                    return true;
            }
            bool found = TryFindDoor(landing, inside, out door, out threshold, out doorPath);
            Doors[tavern] = new KnownDoor { Found = found, Inside = inside - about, Door = door - about, Threshold = threshold - about, At = Time.unscaledTime };
            return found;
        }

        private static List<Vector3> WayIn(Vector3 door, Vector3 entry)
        {
            var way = new List<Vector3> { door };
            if ((entry - door).sqrMagnitude > 0.01f)
                way.Add(entry);
            return way;
        }

        /// <summary>
        /// A seat near the bar: a small piece of furniture at seat height (the game's taverns use little tables as
        /// stools, so it goes by shape, not name), facing the nearest table, or the keeper when there's none. The
        /// crewman walks to just behind it and sits. Each is measured from the ground it stands on, which may be a
        /// terrace lower than the bar. Null when none is free or none can be reached.
        /// </summary>
        private static ShoreLeaveSpot TrySeat(object who, Vector3 landing, Tavern tavern, Vector3 keeper, Vector3 front)
        {
            if (!TryFloor(front, out var frontFloor))
                return null;
            var furniture = Physics.OverlapSphere(keeper, SeatSearchRadius, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => c && !c.GetComponentInParent<ShipItem>() && !(c.attachedRigidbody && !c.attachedRigidbody.isKinematic))
                .ToList();
            var seats = furniture.Where(c => IsSeatWide(c.bounds.size))
                .OrderBy(c => Flat(c.bounds.center - keeper).magnitude)
                .ToList();

            bool joined = IsJoined(landing, frontFloor);
            Vector3 door = Vector3.zero, entry = Vector3.zero;
            float doorPath = 0f;
            if (!joined && !TryDoorway(tavern, landing, frontFloor, out door, out entry, out doorPath))
                return null;

            foreach (var seat in seats)
            {
                Vector3 centre = seat.bounds.center;
                if (!TryFloorUnder(seat, out var floor) || Mathf.Abs(floor.y - frontFloor.y) > TerraceStep || !IsSeat(seat, floor.y)
                    || !IsFree(who, floor, SeatSpacing))
                    continue;
                var table = furniture.Where(c => IsTable(c, floor.y, seat.bounds.max.y))
                    .OrderBy(t => Flat(t.ClosestPointOnBounds(centre) - centre).magnitude).FirstOrDefault();
                Vector3 toward = table && Flat(table.ClosestPointOnBounds(centre) - centre).magnitude < 1.2f
                    ? Flat(table.bounds.center - centre)
                    : Flat(keeper - centre);
                if (toward.sqrMagnitude < 1e-4f)
                    continue;
                toward.Normalize();
                // Up to the seat from behind it, so the legs go under the table.
                Vector3 behind = floor - toward * SeatApproach;
                if (!TryFloor(behind, out behind) || Mathf.Abs(behind.y - floor.y) > 0.35f)
                    continue;

                List<Vector3> way;
                float path;
                if ((joined || SeesIn(behind, door)) && ShoreNavMesh.TrySnap(behind, 0.3f, out var snapped)
                    && ShoreNavMesh.TryPathLength(landing, snapped, out path) && path <= ShoreLeaveRules.MaxWalkMetres)
                {
                    way = new List<Vector3> { snapped };
                }
                else if (joined)
                {
                    continue;
                }
                else if (TryWayTo(door, entry, behind, out way))
                {
                    path = doorPath + Length(way, behind);
                    way.Add(behind);
                }
                else
                {
                    continue;
                }
                return new ShoreLeaveSpot
                {
                    Activity = ShoreLeaveActivity.Tavern,
                    StandWorld = floor,
                    Facing = Quaternion.LookRotation(toward, Vector3.up),
                    PathMetres = path,
                    WayIn = way,
                    SeatHips = new Vector3(centre.x, seat.bounds.max.y, centre.z),
                };
            }
            return null;
        }

        // No wider than a stool or a chair.
        private static bool IsSeatWide(Vector3 size) => size.x <= 0.9f && size.z <= 0.9f;

        // Seat height above the floor (0.28 to 0.65 m; Dragon Cliffs' chairs are 0.3), with room to sit.
        private static bool IsSeat(Collider c, float floorY)
        {
            var b = c.bounds;
            float height = b.max.y - floorY;
            return height >= 0.28f && height <= 0.65f && IsSeatWide(b.size) && b.min.y >= floorY - 0.2f
                && !Blocked(new Vector3(b.center.x, b.max.y + 0.05f, b.center.z), new Vector3(b.center.x, b.max.y + 1.15f, b.center.z));
        }

        // Table height (0.55 to 1.1 m, or lower beside a low seat) and wider than a stool.
        private static bool IsTable(Collider c, float floorY, float seatTop)
        {
            var b = c.bounds;
            float height = b.max.y - floorY;
            return (height >= 0.55f || b.max.y >= seatTop + 0.15f) && height <= 1.1f && (b.size.x > 0.9f || b.size.z > 0.9f)
                && b.size.x < 4f && b.size.z < 4f && b.min.y >= floorY - 0.2f;
        }

        // What a piece of furniture stands on, under its middle.
        private static bool TryFloorUnder(Collider furniture, out Vector3 floor)
        {
            var b = furniture.bounds;
            floor = new Vector3(b.center.x, float.MinValue, b.center.z);
            bool found = false;
            foreach (var hit in Physics.RaycastAll(new Vector3(b.center.x, b.max.y, b.center.z), Vector3.down, b.size.y + 0.5f, SceneryMask, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider == furniture || IsMover(hit.collider) || hit.normal.y < 0.7f || hit.point.y <= floor.y)
                    continue;
                floor = hit.point;
                found = true;
            }
            return found;
        }

        // The floor under a point (within a metre or so of it), ignoring triggers.
        private static bool TryFloor(Vector3 point, out Vector3 floor)
        {
            floor = point;
            if (!TryHit(point + Vector3.up * 1.2f, point - Vector3.up * 1.2f, out var hit))
                return false;
            if (hit.normal.y < 0.7f)
                return false;
            floor = hit.point;
            return true;
        }

        // Nothing in the way at knee, waist and chest height (doorway lintels are low) on a straight step from the doorway to the floor inside.
        private static bool IsClearStep(Vector3 from, Vector3 to)
        {
            foreach (float h in new[] { 0.4f, 0.9f, 1.3f })
            {
                Vector3 a = from + Vector3.up * h, b = to + Vector3.up * h;
                if (Blocked(a, b))
                    return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ the room's fixed shape
        // Floors, walls, lintels and furniture: what stays put. The player (standing in the doorway to watch, say) and
        // items (the bar's goods, a dropped bottle) aren't part of it, or a spot found depends on where they were.
        // Crew bodies are triggers, so already left out.

        private static int _sceneryMask;
        private static int SceneryMask => _sceneryMask != 0 ? _sceneryMask : (_sceneryMask = ~LayerMask.GetMask("Player", "UI"));

        private static bool IsMover(Collider c) =>
            c is CharacterController || c.attachedRigidbody && c.GetComponentInParent<ShipItem>();

        // The nearest scenery hit going straight from a to b.
        private static bool TryHit(Vector3 a, Vector3 b, out RaycastHit nearest)
        {
            nearest = default(RaycastHit);
            Vector3 d = b - a;
            float length = d.magnitude;
            if (length < 1e-4f)
                return false;
            bool found = false;
            foreach (var hit in Physics.RaycastAll(a, d / length, length, SceneryMask, QueryTriggerInteraction.Ignore))
            {
                if (IsMover(hit.collider) || found && hit.distance >= nearest.distance)
                    continue;
                nearest = hit;
                found = true;
            }
            return found;
        }

        private static bool Blocked(Vector3 a, Vector3 b) => TryHit(a, b, out _);

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v;
        }
    }
}
