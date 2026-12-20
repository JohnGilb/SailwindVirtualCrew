using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Marking cargo on the dock to be loaded aboard: which items qualify, their LOAD stamp, and queueing the deckhand
    /// task (<see cref="HaulLoadTask"/>).
    ///
    /// Loading everything at once (the Supercargo window) finds all the player's cargo near the boat that isn't aboard,
    /// works out each kind's shape a kind per frame (so a dock full of new goods doesn't stall the game), and queues the
    /// loads box-like cargo first, then barrels, biggest first and like with like. Loads are planned and handed out in
    /// that order, so crates fill the bow-most spots and barrels go in behind them.
    /// </summary>
    internal static class CargoLoadService
    {
        private const string LoadStampName = "VC_HaulLoadStamp";
        // Items further than this from the boat aren't offered for loading. Port NavMesh bakes take in loose cargo
        // within this reach (ShoreNavMesh.BuildWorldBounds), so the deckhands walk around buildings to it.
        internal const float MaxLoadDistance = 150f;

        internal static bool IsMarkedForLoad(ShipItem item)
        {
            return SupercargoTradeService.HasMarker(item, LoadStampName);
        }

        /// <summary>Whether the look prompt should offer loading (or cancelling loading) for this item.</summary>
        internal static bool CanOfferLoad(ShipItem item)
        {
            return IsMarkedForLoad(item) || CanQueueLoad(item, out _);
        }

        internal static bool CanQueueLoad(ShipItem item, out string reason)
        {
            reason = null;
            var manager = VirtualCrewManager.Instance;
            if (!item || manager == null)
                return false;

            // Bought (not a shop's display stock), loose on the dock, and not already on its way.
            if (!item.sold || item.held || item.nailed || item.currentActualBoat)
                return false;

            var body = item.GetItemRigidbody();
            if (!body || body.GetCurrentInventorySlot() != null || manager.HasPendingHaulLoadRequest(item))
                return false;

            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.WorldBoat
                || Vector3.Distance(context.WorldBoat.position, item.transform.position) > MaxLoadDistance)
                return false;

            if (!CrewRoleAvailability.Has(ShipRole.Deckhand))
            {
                reason = "No deckhands to load cargo.";
                return false;
            }

            if (!ShoreRoute.IsBoatHeld())
            {
                reason = MooringReason;
                return false;
            }

            var area = CargoAreaPainter.GetActiveArea();
            if (area == null || area.RunCount == 0)
            {
                reason = "Paint a cargo area to load cargo.";
                return false;
            }

            return true;
        }

        /// <summary>Queues the item for loading, or cancels loading it if it's already queued.</summary>
        internal static bool TryToggleLoad(ShipItem item)
        {
            var manager = VirtualCrewManager.Instance;
            if (!item || manager == null)
                return false;

            if (manager.TryCancelHaulLoadRequestForItem(item))
                return true;

            if (IsMarkedForLoad(item))
            {
                RemoveLoadStamp(item);
                return true;
            }

            if (!CanQueueLoad(item, out string reason))
            {
                // Not held fast: the supercargo (or a deckhand) says so. No deckhands, or no painted area: the banner.
                if (reason == MooringReason)
                    Announce("bark.cargo.not_moored", null, reason);
                else if (reason != null)
                    CrewAnnounce.Banner(reason);
                return false;
            }

            QueueLoad(item, null);
            return true;
        }

        internal static void RemoveLoadStamp(ShipItem item)
        {
            SupercargoTradeService.RemoveMarker(item, LoadStampName);
        }

        internal static void AttachLoadStamp(ShipItem item) =>
            SupercargoTradeService.AttachMarker(item, LoadStampName, "LOAD", new Color(0.1f, 0.55f, 0.15f, 1f));

        private static void QueueLoad(ShipItem item, System.Action<bool> onFirstPlan, CrateInventory crate = null, bool fromWildShore = false)
        {
            AttachLoadStamp(item);
            VirtualCrewManager.Instance.AddHaulLoadTask(new HaulLoadTask(item, onFirstPlan, crate, fromWildShore));
        }

        // ---------------------------------------------------------------- loading everything

        private sealed class BatchEntry
        {
            public ShipItem Item;
            public int Prefab;
            public bool Round;
            public float Volume;
        }

        /// <summary>Cargo to be put in the order it is stowed in: box-like first, then barrels; biggest first; like with like.</summary>
        internal sealed class StowingOrder
        {
            private readonly List<BatchEntry> _entries = new List<BatchEntry>();
            private readonly Dictionary<int, BatchEntry> _shapeByPrefab = new Dictionary<int, BatchEntry>();
            private int _classified;

            internal StowingOrder(IEnumerable<ShipItem> cargo)
            {
                foreach (var item in cargo)
                    _entries.Add(new BatchEntry { Item = item, Prefab = item.GetPrefabIndex() });
            }

            internal ShipItem First => _entries.Select(e => e.Item).FirstOrDefault(i => i);

            /// <summary>
            /// Works out the shapes; true once all are known. A new kind of item costs a measurement, so at most one of those a
            /// call (a frame); kinds already seen are free.
            /// </summary>
            internal bool Measure()
            {
                bool measured = false;
                while (_classified < _entries.Count)
                {
                    var entry = _entries[_classified];
                    if (entry.Prefab >= 0 && _shapeByPrefab.TryGetValue(entry.Prefab, out var known))
                    {
                        entry.Round = known.Round;
                        entry.Volume = known.Volume;
                    }
                    else
                    {
                        if (measured)
                            return false;
                        measured = true;
                        if (entry.Item && CargoPackingSolver.TryClassifyShape(entry.Item, out bool round, out float volume))
                        {
                            entry.Round = round;
                            entry.Volume = volume;
                        }
                        if (entry.Prefab >= 0)
                            _shapeByPrefab[entry.Prefab] = entry;
                    }

                    _classified++;
                }
                return true;
            }

            internal List<ShipItem> Sorted() => _entries.Where(e => e.Item)
                .OrderBy(e => e.Round).ThenByDescending(e => e.Volume).ThenBy(e => e.Prefab).Select(e => e.Item).ToList();
        }

        private sealed class LoadBatch
        {
            public readonly StowingOrder Order;
            public LoadBatch(IEnumerable<ShipItem> cargo) { Order = new StowingOrder(cargo); }
            public bool Queued;
            public int Total;
            public int Resolved;
            public int NoRoom;
            // Scavenging an island (IslandScavengeService): food from the shore, crates first, the quartermaster's news.
            public bool Scavenge;
            public float StartedAt;
        }

        // Scavenging waits this long for the shore to be surveyed (baked) around the food before sending the crew anyway.
        private const float ScavengeSurveyTimeout = 90f;
        // ...and at least this long, so the survey asked for has begun.
        private const float ScavengeSurveyMinimum = 1.5f;

        private static LoadBatch batch;

        internal static bool IsLoadingAll => batch != null;

        /// <summary>The player's cargo near the boat, not aboard, that could be loaded now.</summary>
        internal static List<ShipItem> FindLoadableDockCargo()
        {
            var items = new List<ShipItem>();
            if (!CanQueueAny())
                return items;

            foreach (var item in Object.FindObjectsOfType<ShipItem>())
                if (IsTradeCargo(item) && !IsMarkedForLoad(item) && CanQueueLoad(item, out _))
                    items.Add(item);
            return items;
        }

        // Market and mission goods carry a Good; loose finds (coconuts, driftwood, the player's tools) don't, so the
        // load-all sweep leaves them where they lie. A single item can still be loaded from its look prompt.
        private static bool IsTradeCargo(ShipItem item)
        {
            return item && item.GetComponent<Good>() != null;
        }

        // The checks that don't depend on the item, so a whole scan can be skipped when loading isn't possible.
        private static bool CanQueueAny()
        {
            var manager = VirtualCrewManager.Instance;
            var area = CargoAreaPainter.GetActiveArea();
            return manager != null
                && CrewRoleAvailability.Has(ShipRole.Deckhand)
                && CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo)
                && ShoreRoute.IsBoatHeld()
                && area != null && area.RunCount > 0;
        }

        /// <summary>The player's "load all dock cargo" order (the Supercargo window's button, the command wheel).</summary>
        internal static int OrderLoadAll()
        {
            int count = StartLoadingAll();
            if (count == 0)
                Announce("bark.cargo.no_dock_cargo", null, "No cargo on the dock to load");
            return count;
        }

        /// <summary>Starts loading all of the player's cargo on the dock; the loads are queued over the next few frames.</summary>
        internal static int StartLoadingAll()
        {
            if (batch != null)
                return 0;

            return StartLoading(FindLoadableDockCargo(), announce: true);
        }

        /// <summary>Starts loading those of <paramref name="cargo"/> that can be; none while another batch is being planned.</summary>
        internal static int StartLoading(IEnumerable<ShipItem> cargo, bool announce)
        {
            if (batch != null)
                return 0;

            var items = cargo.Where(i => i && !IsMarkedForLoad(i) && CanQueueLoad(i, out _)).ToList();
            if (items.Count == 0)
                return 0;

            batch = new LoadBatch(items);
            if (!announce)
                return items.Count;
            Announce("bark.cargo.load_plan", new LineContext().Set("count", items.Count),
                "Planning to load " + items.Count + " item" + (items.Count == 1 ? "" : "s") + "...");
            return items.Count;
        }

        /// <summary>
        /// Starts scavenging <paramref name="food"/> (all on one island, see <see cref="IslandScavengeService"/>); the
        /// shore around it is surveyed first, then the loads are queued.
        /// </summary>
        internal static int StartScavenging(List<ShipItem> food)
        {
            if (batch != null || food == null || food.Count == 0)
                return 0;

            batch = new LoadBatch(food) { Scavenge = true, StartedAt = Time.time };
            ShoreNavMesh.SetScavengeTargets(food);
            IslandScavengeService.Announce("bark.cargo.scavenge_plan", new LineContext().Set("count", food.Count),
                "Planning to bring " + food.Count + " item" + (food.Count == 1 ? "" : "s") + " of food aboard...");
            return food.Count;
        }

        private static bool CanQueue(LoadBatch current, ShipItem item) =>
            current.Scavenge ? IslandScavengeService.CanQueueScavenge(item) : CanQueueLoad(item, out _);

        /// <summary>Every frame: works out shapes for a pending batch, then queues its loads in order.</summary>
        internal static void Tick()
        {
            FrozenCargo.Tick();
            if (batch == null || batch.Queued)
                return;

            // Scavenging: the crew walk the island once it's surveyed around the food (or the survey takes too long).
            if (batch.Scavenge)
            {
                float waited = Time.time - batch.StartedAt;
                if (waited < ScavengeSurveyMinimum || (ShoreNavMesh.IsSurveying && waited < ScavengeSurveyTimeout))
                    return;

                // One look for a way ashore, rather than every load giving up on its own: the quartermaster says why not.
                var first = batch.Order.First;
                var quartermaster = VirtualCrewManager.Instance?.Crew.FirstOrDefault(c => c.Role == ShipRole.Quartermaster);
                if (first && !ShoreRoute.TryFind(first.transform.position, out _, quartermaster, forLeave: true, quiet: false))
                {
                    CrewDebugLog.Debug("CargoLoad", "Scavenging called off: no way ashore (" + ShoreNavMesh.StatusLabel + ").");
                    batch = null;
                    return;
                }
            }

            if (!batch.Order.Measure())
                return;

            var current = batch;
            var ordered = current.Order.Sorted().Where(i => CanQueue(current, i)).ToList();

            current.Queued = true;
            current.Total = ordered.Count;
            if (ordered.Count == 0)
            {
                batch = null;
                if (current.Scavenge)
                    IslandScavengeService.Announce("bark.cargo.nothing_to_scavenge", null, "No food on the island to bring aboard.");
                else
                    Announce("bark.cargo.no_dock_cargo", null, "No cargo on the dock to load.");
                return;
            }

            if (!current.Scavenge)
            {
                foreach (var item in ordered)
                    QueueLoad(item, fits => OnBatchItemPlanned(current, fits));
                return;
            }

            // Scavenging: each piece of food gets a crate slot if one can be had; the rest go to the hold, if there's a
            // painted area to plan them into. Crate loads go first: their spot is known already.
            var area = CargoAreaPainter.GetActiveArea();
            bool hold = area != null && area.RunCount > 0;
            var toCrates = new List<KeyValuePair<ShipItem, CrateInventory>>();
            var toHold = new List<ShipItem>();
            foreach (var item in ordered)
            {
                var crate = IslandScavengeService.ClaimCrate(item);
                if (crate)
                    toCrates.Add(new KeyValuePair<ShipItem, CrateInventory>(item, crate));
                else
                    toHold.Add(item);
            }
            CrewDebugLog.Debug("CargoLoad", "Scavenging " + ordered.Count + " items: " + toCrates.Count + " to crates, "
                + toHold.Count + " to the hold" + (hold ? "" : " (no cargo area painted: they stay ashore)") + ".");

            foreach (var pair in toCrates)
                QueueLoad(pair.Key, fits => OnBatchItemPlanned(current, fits), pair.Value, fromWildShore: true);
            foreach (var item in toHold)
            {
                if (hold)
                    QueueLoad(item, fits => OnBatchItemPlanned(current, fits), null, fromWildShore: true);
                else
                    OnBatchItemPlanned(current, false);
            }
        }

        private static void OnBatchItemPlanned(LoadBatch current, bool fits)
        {
            current.Resolved++;
            if (!fits)
                current.NoRoom++;
            if (current.Resolved < current.Total)
                return;

            if (batch == current)
                batch = null;

            int placed = current.Total - current.NoRoom;
            if (current.Scavenge)
            {
                IslandScavengeService.Announce("bark.cargo.scavenge_result",
                    new LineContext().Set("count", placed).Set("total", current.Total).Set("no_room", current.NoRoom),
                    current.NoRoom == 0
                        ? "Bringing " + placed + " item" + (placed == 1 ? "" : "s") + " of food aboard; all fit"
                        : "Bringing " + placed + " of " + current.Total + " items of food aboard; " + current.NoRoom + " don't fit");
                return;
            }
            Announce("bark.cargo.load_result",
                new LineContext().Set("count", placed).Set("total", current.Total).Set("no_room", current.NoRoom),
                current.NoRoom == 0
                    ? "Loading " + placed + " item" + (placed == 1 ? "" : "s") + "; all fit"
                    : "Loading " + placed + " of " + current.Total + " items; " + current.NoRoom + " don't fit");
        }

        private const string MooringReason = "Moor or anchor the boat to load cargo.";

        /// <summary>
        /// Loading news, said by the supercargo (else a deckhand) in their speech balloon; the banner when neither can
        /// be heard.
        /// </summary>
        internal static void Announce(string key, LineContext ctx, string banner) =>
            CrewAnnounce.SayByRole(key, ctx, banner, ShipRole.Supercargo, ShipRole.Deckhand);

        /// <summary>Forgets a batch in progress (a save was loaded); loads already queued carry on as usual.</summary>
        internal static void ClearBatch()
        {
            batch = null;
            IslandScavengeService.ClearClaims();
            ShoreNavMesh.SetScavengeTargets(null);
        }
    }
}
