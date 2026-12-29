using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The navigator's scroll cases (docs/NavigatorMaps.md 13): a charting kit item, three quarters the size, given the
    /// game's own crate inventory with 8 slots for navigators' charts only, kept closest first. Nailed down, a click
    /// takes the closest chart out.
    ///
    /// The game saves a case as a plain charting kit. What is in it is kept here, by instance id, and not in the game's
    /// save: without the mod the charts then lie loose where the case is, rather than belonging to a crate that isn't one.
    /// Owned and ticked by <see cref="NavigatorMapService"/>.
    /// </summary>
    internal sealed class ScrollCaseService
    {
        private const string Phase = "ScrollCase";
        private const float SweepSeconds = 5f, SlowSweepSeconds = 30f, PruneAfterSeconds = 60f;

        private readonly NavigatorMapService _maps;
        private readonly Dictionary<int, ScrollCaseSaveData> _records = new Dictionary<int, ScrollCaseSaveData>();
        private readonly Dictionary<int, ScrollCaseItem> _items = new Dictionary<int, ScrollCaseItem>();
        private float _nextSweep, _restoredAt;
        private bool _pruned;

        internal ScrollCaseService(NavigatorMapService maps) { _maps = maps; }

        internal static ScrollCaseService Instance => NavigatorMapService.Instance?.Cases;

        internal IEnumerable<ScrollCaseItem> Items => _items.Values.Where(i => i);

        /// <summary>The scroll case this object is, or null.</summary>
        internal static ScrollCaseItem CaseOf(Component c)
        {
            var found = c ? c.GetComponent<ScrollCaseItem>() : null;
            return found && found.Record != null ? found : null;
        }

        internal bool IsCase(int instanceId) => instanceId != 0 && _records.ContainsKey(instanceId);

        // ------------------------------------------------------------------ save

        internal void Capture(VirtualCrewSaveData data) =>
            data.scrollCases = _records.Count == 0 ? null
                : _records.Values.Select(r => new ScrollCaseSaveData { instanceId = r.instanceId, charts = r.charts.ToList(), name = r.name }).ToList();

        internal void Restore(VirtualCrewSaveData data)
        {
            _records.Clear();
            if (data.scrollCases != null)
                foreach (var r in data.scrollCases)
                    if (r != null && r.instanceId != 0)
                    {
                        r.charts = r.charts ?? new List<int>();
                        _records[r.instanceId] = r;
                    }
            foreach (var item in _items.Values.ToList())
                if (item)
                    item.Bind(_records.TryGetValue(item.InstanceId, out var record) ? record : null);
            _nextSweep = 0f;
            _restoredAt = Time.realtimeSinceStartup;
            _pruned = false;
        }

        // ------------------------------------------------------------------ items

        /// <summary>A charting kit registered with the save (loaded with its boat, say): it may be a case.</summary>
        internal void OnItemRegistered(ShipItem item)
        {
            if (item is ShipItemInkSet && _records.TryGetValue(NavigatorMapService.InstanceIdOf(item), out var record))
                Attach(item, record);
        }

        private ScrollCaseItem Attach(ShipItem item, ScrollCaseSaveData record)
        {
            var found = item.GetComponent<ScrollCaseItem>();
            var component = found ? found : item.gameObject.AddComponent<ScrollCaseItem>();
            component.Bind(record);
            _items[record.instanceId] = component;
            return component;
        }

        internal void Forget(ScrollCaseItem item)
        {
            if (_items.TryGetValue(item.InstanceId, out var have) && have == item)
                _items.Remove(item.InstanceId);
        }

        private static GameObject KitPrefab()
        {
            var dir = PrefabsDirectory.instance != null ? PrefabsDirectory.instance.directory : null;
            return dir?.FirstOrDefault(p => p && p.GetComponent<ShipItemInkSet>());
        }

        /// <summary>The kit's size in an inventory slot or a crate, before a case scales it.</summary>
        internal static float KitInventoryScale()
        {
            var kit = KitPrefab();
            return kit ? kit.GetComponent<ShipItem>().inventoryScale : 1f;
        }

        /// <summary>Puts a new, empty case in the Captain's hands. Null when they are full or the game can't make one.</summary>
        internal ScrollCaseItem GiveToPlayer()
        {
            var pointer = NavigatorMapService.PlayerPointer();
            if (pointer == null || pointer.GetHeldItem() != null)
                return null;
            var prefab = KitPrefab();
            if (!prefab)
            {
                CrewDebugLog.Warn(Phase, "No charting kit prefab to make a scroll case from.");
                return null;
            }
            var cam = Camera.main;
            Vector3 at = cam ? cam.transform.position + cam.transform.forward * 0.8f - Vector3.up * 0.2f : pointer.transform.position;
            var go = UnityEngine.Object.Instantiate(prefab, at, cam ? cam.transform.rotation : Quaternion.identity);
            var item = go.GetComponent<ShipItem>();
            var saveable = go.GetComponent<SaveablePrefab>();
            item.sold = true;
            saveable.RegisterToSave();
            var record = _records[saveable.instanceId] = new ScrollCaseSaveData { instanceId = saveable.instanceId };
            var component = Attach(item, record);
            try { pointer.PickUpItem(item); }
            catch (Exception e) { CrewDebugLog.Warn(Phase, "Couldn't hand the scroll case over: " + e.Message); }
            CrewDebugLog.Debug(Phase, "Gave scroll case #" + record.instanceId + ".");
            return component;
        }

        // ------------------------------------------------------------------ tick

        /// <summary>Each frame: cases loaded before their records are found, and loaded charts go back in their cases.</summary>
        internal void Tick()
        {
            if (_records.Count == 0)
                return;
            if (_items.Count < _records.Count && Time.realtimeSinceStartup >= _nextSweep)
            {
                _nextSweep = Time.realtimeSinceStartup + (_pruned ? SlowSweepSeconds : SweepSeconds);
                foreach (var kit in OwnedItems.Of<ShipItemInkSet>())
                {
                    int id = NavigatorMapService.InstanceIdOf(kit);
                    if (_records.TryGetValue(id, out var record) && !(_items.TryGetValue(id, out var have) && have))
                        Attach(kit, record);
                }
                Prune();
            }
            foreach (var item in _items.Values)
                if (item && item.Record != null && item.Record.charts.Count > item.Inventory.containedItems.Count)
                    PutBack(item);
        }

        // Once, a minute after loading: a case still not found, that the game no longer knows, is gone (sold, lost overboard).
        private void Prune()
        {
            if (_pruned || Time.realtimeSinceStartup - _restoredAt < PruneAfterSeconds)
                return;
            _pruned = true;
            var known = SaveablePrefab.existingInstanceIds;
            foreach (int id in _records.Keys.Where(k => !_items.ContainsKey(k) && (known == null || !known.Contains(k))).ToList())
                _records.Remove(id);
        }

        // The game saved them as loose items (see the class): each goes in once it has loaded.
        private void PutBack(ScrollCaseItem box)
        {
            if (!IsReady(box.Item))
                return;
            foreach (int id in box.Record.charts.ToList())
            {
                var chart = _maps.ItemFor(id);
                if (!chart || !IsReady(chart.Item) || box.Inventory.containedItems.Contains(chart.Item))
                    continue;
                // Taken by someone before it could go back: it's theirs.
                if (chart.Item.held || chart.Item.GetCurrentInventorySlot() >= 0 || chart.GetComponent<SaveablePrefab>().currentCrateId != 0)
                    box.Record.charts.Remove(id);
                else
                    box.Inventory.InsertItem(chart.Item);
            }
        }

        // The item's body is made when the item starts; putting it in a crate needs one.
        private static bool IsReady(ShipItem item) => item && item.itemRigidbodyC && item.itemRigidbodyC.GetBody();

        // ------------------------------------------------------------------ closest first

        /// <summary>Sorts a case's charts by distance from where the navigators put the ship.</summary>
        internal static void Sort(ScrollCaseItem box)
        {
            var charts = box.Inventory.containedItems;
            charts.RemoveAll(c => !c);
            if (charts.Count < 2)
                return;
            var ship = ShipPlace();
            var sorted = ScrollCaseRules.ClosestFirst(charts, c => DistanceTo(ship, c));
            charts.Clear();
            charts.AddRange(sorted);
        }

        internal static double? DistanceTo(KnownPlace ship, ShipItem chart)
        {
            var map = NavigatorMapService.MapOf(chart);
            return map && map.Record != null ? ScrollCaseRules.Distance(ship, ChartPlace(map.Record), ScrambledSeasCharting.TryOffset) : null;
        }

        /// <summary>
        /// Where the navigators put the ship: at the island she lies at, else by dead reckoning or the last fix. Under way
        /// from an island the reckoning also says how far off it she is, for charts known only by their island.
        /// </summary>
        internal static KnownPlace ShipPlace()
        {
            var place = new KnownPlace();
            var mgr = VirtualCrewManager.Instance;
            var maps = NavigatorMapService.Instance;
            if (mgr == null || maps == null)
                return place;
            var log = maps.Reckoning.Log;
            if (log.PendingIsland != null)
            {
                place.Island = log.PendingIsland;
                if (TakeIslandPosition(place))
                    return place;
            }
            else if (!string.IsNullOrEmpty(log.Open?.anchorIsland))
            {
                place.Island = log.Open.anchorIsland;
                DeadReckoningRules.Offset(log.Open, out place.East, out place.North);
            }
            if (mgr.TryGetNavigatorPosition(out float latitude, out float longitude))
            {
                place.HasPosition = true;
                place.Latitude = latitude;
                place.Longitude = longitude;
            }
            else if (maps.LatestFix(needPosition: true) is NavigatorShipLogEntrySaveData fix)
            {
                place.HasPosition = true;
                place.Latitude = fix.Latitude;
                place.Longitude = fix.Longitude;
            }
            return place;
        }

        /// <summary>The middle of a chart: a depth chart's island, a sketch's reference island, else its frame's centre.</summary>
        internal static KnownPlace ChartPlace(NavigatorMapSaveData map)
        {
            var place = new KnownPlace();
            if (NavigatorMapRules.IsDepthChart(map))
                place.Island = map.depth?.islandKey;
            else if (NavigatorMapRules.IsDockingChart(map))
                place.Island = map.docking?.islandKey;
            else if (NavigatorMapRenderer.IsSketch(map, out string reference))
                place.Island = reference;
            else
            {
                place.HasPosition = true;
                place.Latitude = map.centerLatitude;
                place.Longitude = map.centerLongitude;
                return place;
            }
            TakeIslandPosition(place);
            return place;
        }

        private static bool TakeIslandPosition(KnownPlace place)
        {
            if (place.Island == null || !VirtualCrewManager.Instance.NavigatorLog.Islands.TryGetValue(place.Island, out var island) || !island.HasPosition)
                return false;
            place.HasPosition = true;
            place.Latitude = island.Latitude;
            place.Longitude = island.Longitude;
            return true;
        }
    }

    /// <summary>On a scroll case: its name and contents, and the Captain's clicks on it.</summary>
    internal sealed class ScrollCaseItem : MonoBehaviour
    {
        private static readonly AccessTools.FieldRef<ShipItem, Collider> BoatCollider = AccessTools.FieldRefAccess<ShipItem, Collider>("currentBoatCollider");
        private static readonly AccessTools.FieldRef<ShipItem, Collider> StayedCollider = AccessTools.FieldRefAccess<ShipItem, Collider>("currentlyStayedEmbarkCol");
        private static readonly Action<ShipItem, Collider> EnterBoat = AccessTools.MethodDelegate<Action<ShipItem, Collider>>(AccessTools.Method(typeof(ShipItem), "EnterBoat"));
        private static readonly Action<ShipItem> ExitBoat = AccessTools.MethodDelegate<Action<ShipItem>>(AccessTools.Method(typeof(ShipItem), "ExitBoat"));

        internal ShipItem Item { get; private set; }
        internal CrateInventory Inventory { get; private set; }
        internal ScrollCaseSaveData Record { get; private set; }
        internal int InstanceId { get; private set; }
        internal bool IsFull => Inventory.containedItems.Count >= ScrollCaseRules.Slots;
        internal bool IsOpen => CrateInventoryUI.instance && CrateInventoryUI.instance.showingUI && CrateInventoryUI.instance.currentCrate == Inventory;
        private int _stowedFrame = -1;

        internal void Bind(ScrollCaseSaveData record)
        {
            Record = record;
            if (record == null)
                return;
            InstanceId = record.instanceId;
            Item = GetComponent<ShipItem>();
            Item.name = ScrollCaseRules.DefaultName;
            Item.value = 0;
            Item.inventoryScale = ScrollCaseService.KitInventoryScale() * ScrollCaseRules.Scale;
            var inventory = GetComponent<CrateInventory>();
            Inventory = inventory ? inventory : gameObject.AddComponent<CrateInventory>();
            Describe();
        }

        /// <summary>The name shown when it's looked at, with how many charts are in it.</summary>
        private void Describe()
        {
            int n = Inventory.containedItems.Count;
            Item.description = ScrollCaseRules.CaseName(Record) + "\n" + (n == 0 ? "empty" : n == 1 ? "1 chart" : n + " charts");
        }

        /// <summary>Names the case; nothing usable typed puts its own name back.</summary>
        internal void Rename(string typed)
        {
            Record.name = ScrollCaseRules.GivenName(typed);
            Describe();
        }

        // ------------------------------------------------------------------ contents

        internal bool Takes(ShipItem item) =>
            Inventory.containedItems.Contains(item) || !IsFull && NavigatorMapService.MapOf(item);

        internal void OnInserted(ShipItem item)
        {
            int id = NavigatorMapService.InstanceIdOf(item);
            if (!Record.charts.Contains(id))
                Record.charts.Add(id);
            ScrollCaseService.Sort(this);
            Describe();
        }

        internal void OnWithdrawn(ShipItem item)
        {
            Record.charts.Remove(NavigatorMapService.InstanceIdOf(item));
            Describe();
        }

        private void LateUpdate()
        {
            if (Record == null)
                return;
            foreach (var chart in Inventory.containedItems)
                if (chart)
                    Follow(chart);
        }

        /// <summary>
        /// Keeps a chart on the boat its case is on. The game leaves a crate's contents on the boat they were put in on,
        /// and unloads them with it: a case is carried from ship to ship, so its charts would go missing.
        /// </summary>
        private void Follow(ShipItem chart)
        {
            var mine = Item.Getsaveable();
            var its = chart.Getsaveable();
            // -2 and -3: being unloaded or lost with a boat.
            if (!mine || !its || mine.GetParentObject() < -1 || its.GetParentObject() < -1)
                return;
            if (chart.currentActualBoat != Item.currentActualBoat)
            {
                if (chart.currentActualBoat)
                    ExitBoat(chart);
                if (Item.currentActualBoat && BoatCollider(Item))
                    EnterBoat(chart, BoatCollider(Item));
                chart.itemRigidbodyC.attached = true; // leaving a boat lets go
            }
            StayedCollider(chart) = BoatCollider(Item);
            if (!Item.currentActualBoat && its.GetParentObject() != mine.GetParentObject())
            {
                its.SetParentObject(mine.GetParentObject());
                chart.transform.parent = Item.transform.parent;
            }
        }

        // ------------------------------------------------------------------ the Captain's hands

        internal void Open()
        {
            ScrollCaseService.Sort(this);
            Inventory.OpenCrate();
        }

        /// <summary>The held chart goes in, if there is room.</summary>
        internal void Stow(PickupableItem held)
        {
            var pointer = held ? held.held : null;
            var chart = held as ShipItem;
            if (!pointer || !NavigatorMapService.MapOf(chart))
                return;
            _stowedFrame = Time.frameCount;
            if (IsFull)
            {
                NotificationUi.instance?.ShowNotification("The scroll case is full.");
                return;
            }
            chart.OnDrop();
            pointer.DropItem();
            Inventory.InsertItem(chart);
            if (IsOpen) CrateInventoryUI.instance.RefreshButtons();
        }

        /// <summary>The closest chart comes out into the Captain's hand.</summary>
        internal void TakeClosest(GoPointer pointer)
        {
            // The click that put a chart in doesn't take one out.
            if (_stowedFrame == Time.frameCount || pointer.GetHeldItem() != null)
                return;
            ScrollCaseService.Sort(this);
            var chart = Inventory.containedItems.FirstOrDefault();
            if (!chart)
            {
                NotificationUi.instance?.ShowNotification("The scroll case is empty.");
                return;
            }
            Inventory.WithdrawItem(chart);
            pointer.PickUpItem(chart);
            if (IsOpen) CrateInventoryUI.instance.RefreshButtons();
        }

        private void OnDestroy() => ScrollCaseService.Instance?.Forget(this);
    }
}
