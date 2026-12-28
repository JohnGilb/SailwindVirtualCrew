using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The quartermaster's "Scavenge Island" order (the command wheel, looking at a Terra Incognita island): the
    /// deckhands bring every piece of food lying on that island aboard, as Load Cargo does with the dock cargo
    /// (<see cref="CargoLoadService"/>, <see cref="HaulLoadTask"/>), except where it goes: into an opened crate aboard
    /// that already holds that food, then into a completely empty crate, and only then into the hold.
    ///
    /// Crate slots are claimed when the loads are queued, so two deckhands never head for the last free slot; a claim
    /// is let go when its load ends however it ends. A crate taken or filled in the meantime sends its load to the hold.
    /// </summary>
    internal static class IslandScavengeService
    {
        // Terra Incognita islands are IslandHorizons named like "terra incognita OasisCrater (route) #24".
        private const string TerraIncognitaPrefix = "terra incognita";
        // How far the Captain's view reaches for an island.
        private const float LookRange = 1500f;
        // Food further than this from the boat is left where it lies.
        internal const float ScavengeReach = 250f;

        // ---------------------------------------------------------------- the island

        /// <summary>The Terra Incognita island the Captain is looking at (the first thing along the view), or false.</summary>
        internal static bool TryFindLookedAtIsland(out Transform island)
        {
            island = null;
            var cam = Camera.main;
            if (cam == null)
                return false;
            if (!Physics.Raycast(cam.transform.position, cam.transform.forward, out RaycastHit hit, LookRange,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return false;
            island = FindTerraIncognitaIsland(hit.collider.transform);
            return island != null;
        }

        private static Transform FindTerraIncognitaIsland(Transform t)
        {
            for (var horizon = t ? t.GetComponentInParent<IslandHorizon>() : null; horizon;
                 horizon = horizon.transform.parent ? horizon.transform.parent.GetComponentInParent<IslandHorizon>() : null)
            {
                if (horizon.name.StartsWith(TerraIncognitaPrefix, System.StringComparison.OrdinalIgnoreCase))
                    return horizon.transform;
            }
            return null;
        }

        /// <summary>Whether the wheel offers Scavenge Island for this island: the order could be given and there's food to fetch.</summary>
        internal static bool CanOffer(Transform island)
        {
            return island && !CargoLoadService.IsLoadingAll && CanScavengeAny() && FindScavengeableFood(island).Count > 0;
        }

        // The checks that don't depend on the item.
        private static bool CanScavengeAny()
        {
            var manager = VirtualCrewManager.Instance;
            return manager != null
                && manager.Crew.Any(c => c.Role == ShipRole.Deckhand)
                && CrewRoleAvailability.HasAwakeCrew(ShipRole.Quartermaster)
                && ShoreRoute.IsBoatHeld();
        }

        /// <summary>The food lying on <paramref name="island"/>, within reach of the boat, that could be fetched now.</summary>
        internal static List<ShipItem> FindScavengeableFood(Transform island)
        {
            var items = new List<ShipItem>();
            if (!island || !CanScavengeAny())
                return items;

            foreach (var food in Object.FindObjectsOfType<ShipItemFood>())
                if (food.transform.IsChildOf(island) && !CargoLoadService.IsMarkedForLoad(food) && CanQueueScavenge(food))
                    items.Add(food);
            return items;
        }

        /// <summary>As <see cref="CargoLoadService.CanQueueLoad"/>, for food ashore: a longer reach, and no painted area needed (it may go in a crate).</summary>
        internal static bool CanQueueScavenge(ShipItem item)
        {
            var manager = VirtualCrewManager.Instance;
            if (!item || manager == null)
                return false;
            if (!item.sold || item.held || item.nailed || item.currentActualBoat)
                return false;
            var body = item.GetItemRigidbody();
            if (!body || body.GetCurrentInventorySlot() != null || manager.HasPendingHaulLoadRequest(item))
                return false;
            var context = CrewBoatContextResolver.Resolve();
            return context != null && context.WorldBoat
                && Vector3.Distance(context.WorldBoat.position, item.transform.position) <= ScavengeReach
                && ShoreRoute.IsBoatHeld();
        }

        /// <summary>The Captain's order: fetch all the food on <paramref name="island"/>.</summary>
        internal static int OrderScavenge(Transform island)
        {
            if (!island)
                return 0;
            if (!ShoreRoute.IsBoatHeld())
            {
                Announce("bark.cargo.not_moored", null, "Moor or anchor the boat to scavenge.");
                return 0;
            }

            int count = CargoLoadService.StartScavenging(FindScavengeableFood(island));
            if (count == 0)
                Announce("bark.cargo.nothing_to_scavenge", null, "No food on the island to bring aboard");
            return count;
        }

        /// <summary>Scavenging news, said by the quartermaster (else a deckhand); the banner when neither can be heard.</summary>
        internal static void Announce(string key, LineContext ctx, string banner) =>
            CrewAnnounce.SayByRole(key, ctx, banner, ShipRole.Quartermaster, ShipRole.Deckhand);

        // ---------------------------------------------------------------- crates

        // Items on their way to each crate (claimed slots).
        private static readonly Dictionary<CrateInventory, List<ShipItem>> Claims = new Dictionary<CrateInventory, List<ShipItem>>();

        /// <summary>
        /// Claims a slot for <paramref name="food"/>: in an opened crate aboard that already holds (or is promised)
        /// that kind of food, the one with most of it first; else in a completely empty crate, one made for that food
        /// first. Between equals, the quartermaster's. Null when there's none, and it goes in the hold.
        /// </summary>
        internal static CrateInventory ClaimCrate(ShipItem food)
        {
            if (!food)
                return null;
            int prefab = food.GetPrefabIndex();
            var crates = CratesAboard().Where(c => FreeSlots(c) > 0).ToList();

            CrateInventory best = crates
                .Select(c => new { Crate = c, Same = CountKind(c, prefab) })
                .Where(x => x.Same > 0)
                .OrderByDescending(x => x.Same)
                .ThenByDescending(x => IsQuartermasters(x.Crate))
                .Select(x => x.Crate)
                .FirstOrDefault();

            if (!best)
                best = crates
                    .Where(IsEmpty)
                    .OrderByDescending(c => MadeFor(c) == prefab)
                    .ThenByDescending(IsQuartermasters)
                    .FirstOrDefault();

            if (best)
                AddClaim(best, food);
            return best;
        }

        /// <summary>The opened crates aboard in the quartermaster's care.</summary>
        internal static List<CrateInventory> QuartermasterCrates() => CratesAboard().Where(IsQuartermasters).ToList();

        /// <summary>
        /// Claims a slot for <paramref name="food"/> in any of <paramref name="crates"/> with room, chosen as a resupply
        /// chooses: with most of its own kind, then an empty crate made for it, then any empty one, then the roomiest.
        /// Null when all are full.
        /// </summary>
        internal static CrateInventory ClaimCrate(ShipItem food, IEnumerable<CrateInventory> crates)
        {
            if (!food)
                return null;
            int prefab = food.GetPrefabIndex();
            var best = crates
                .Where(c => c && FreeSlots(c) > 0)
                .OrderByDescending(c => CountKind(c, prefab))
                .ThenByDescending(c => IsEmpty(c) && MadeFor(c) == prefab)
                .ThenByDescending(IsEmpty)
                .ThenByDescending(FreeSlots)
                .FirstOrDefault();
            if (best)
                AddClaim(best, food);
            return best;
        }

        private static bool IsEmpty(CrateInventory crate) => ContainedCount(crate) == 0 && ClaimCount(crate) == 0;

        private static void AddClaim(CrateInventory crate, ShipItem food)
        {
            if (!Claims.TryGetValue(crate, out var list))
                Claims[crate] = list = new List<ShipItem>();
            list.Add(food);
        }

        /// <summary>Lets go of <paramref name="food"/>'s claimed slot, if it has one.</summary>
        internal static void ReleaseCrate(ShipItem food)
        {
            foreach (var pair in Claims.ToList())
            {
                if (!pair.Key)
                {
                    Claims.Remove(pair.Key);
                    continue;
                }
                if (pair.Value.Remove(food) && pair.Value.Count == 0)
                    Claims.Remove(pair.Key);
            }
        }

        /// <summary>Whether <paramref name="crate"/> can still take <paramref name="food"/>, which has a slot claimed in it.</summary>
        internal static bool CrateStillTakes(CrateInventory crate, ShipItem food)
        {
            if (!crate || !IsUsableCrate(crate))
                return false;
            int others = Claims.TryGetValue(crate, out var list) ? list.Count(i => i && i != food) : 0;
            return ContainedCount(crate) + others < CrateSlots.Visible(crate);
        }

        /// <summary>Puts <paramref name="food"/>, already aboard, into <paramref name="crate"/> as the crate's window would.</summary>
        internal static void InsertIntoCrate(CrateInventory crate, ShipItem food)
        {
            crate.InsertItem(food);
            if (CrateInventoryUI.instance && CrateInventoryUI.instance.showingUI && CrateInventoryUI.instance.currentCrate == crate)
                CrateInventoryUI.instance.RefreshButtons();
        }

        /// <summary>Forgets every claim (a save was loaded).</summary>
        internal static void ClearClaims() => Claims.Clear();

        private static IEnumerable<CrateInventory> CratesAboard()
        {
            foreach (var crate in Object.FindObjectsOfType<CrateInventory>())
                if (IsUsableCrate(crate))
                    yield return crate;
        }

        // An opened crate (sealed ones hold no items, only a count) of the Captain's, aboard, not in anyone's hands.
        private static bool IsUsableCrate(CrateInventory crate)
        {
            var shipCrate = crate ? crate.GetComponent<ShipItemCrate>() : null;
            if (!shipCrate || !shipCrate.sold || shipCrate.held || shipCrate.amount > 0f)
                return false;
            var good = shipCrate.GetComponent<Good>();
            if (good && good.GetMissionIndex() > -1)
                return false;
            return VirtualCrewManager.IsItemOnActiveVessel(shipCrate);
        }

        /// <summary>Visible slots neither filled nor claimed.</summary>
        internal static int FreeSlots(CrateInventory crate) => CrateSlots.Visible(crate) - ContainedCount(crate) - ClaimCount(crate);

        private static int ContainedCount(CrateInventory crate) =>
            crate.containedItems == null ? 0 : crate.containedItems.Count(i => i);

        private static int ClaimCount(CrateInventory crate) =>
            Claims.TryGetValue(crate, out var list) ? list.Count(i => i) : 0;

        private static int CountKind(CrateInventory crate, int prefab)
        {
            int count = crate.containedItems == null ? 0 : crate.containedItems.Count(i => i && i.GetPrefabIndex() == prefab);
            if (Claims.TryGetValue(crate, out var list))
                count += list.Count(i => i && i.GetPrefabIndex() == prefab);
            return count;
        }

        // The prefab index of what the crate was sold holding, or -1.
        private static int MadeFor(CrateInventory crate)
        {
            var contained = crate.GetComponent<ShipItemCrate>()?.GetContainedPrefab();
            var saveable = contained ? contained.GetComponent<SaveablePrefab>() : null;
            return saveable ? saveable.prefabIndex : -1;
        }

        private static bool IsQuartermasters(CrateInventory crate) => CrateOwners.IsOwnedBy(crate, ShipRole.Quartermaster);
    }
}
