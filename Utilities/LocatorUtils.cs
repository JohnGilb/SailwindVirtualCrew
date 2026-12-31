using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal static class LocatorUtils
    {
        private const float LegacyItemScanRadius = 20f;
        private const float DuplicateBedSleepPositionTolerance = 0.25f;

        public static int[] findItemCounts(string[] targetItemNames)
        {
            Transform vesselReference = CrewBoatContextResolver.GetActiveTopBoat()
                ?? CrewBoatContextResolver.GetActiveWorldBoat();
            float maxDistSqr = 100f * 100f;

            int[] counts = new int[targetItemNames.Length];

            List<ShipItem> allItems = OwnedItems.AndForSale<ShipItem>();

            foreach (ShipItem item in allItems)
            {
                if (CrewTemporaryItems.IsTemporary(item))
                    continue;

                for (int i = 0; i < targetItemNames.Length; i++)
                {
                    if (item.name != targetItemNames[i])
                        continue;

                    bool inInventory = item.GetCurrentInventorySlot() != -1 || item.held != null;
                    bool isClose = vesselReference
                        && (item.transform.position - vesselReference.position).sqrMagnitude <= maxDistSqr;

                    if (inInventory || isClose)
                        counts[i]++;
                }
            }

            return counts;
        }

        public static bool[] findItem(string[] targetItemNames)
        {
            int[] counts = findItemCounts(targetItemNames);
            bool[] found = new bool[counts.Length];
            for (int i = 0; i < counts.Length; i++)
                found[i] = counts[i] > 0;
            return found;
        }

        public static bool[] FindItemsOnCurrentVessel(string[] targetItemNames)
        {
            if (targetItemNames == null || targetItemNames.Length == 0)
                return new bool[0];

            var items = ItemsOnCurrentVessel();
            return targetItemNames.Select(name => items.Any(item => item.name == name)).ToArray();
        }

        /// <summary>Every item available on the current vessel (see IsItemAvailableOnCurrentVessel). Searches the scene.</summary>
        public static List<ShipItem> ItemsOnCurrentVessel() =>
            OwnedItems.AndForSale<ShipItem>().Where(IsItemAvailableOnCurrentVessel).ToList();

        /// <summary>What the Captain owns of a kind, available on the current vessel or carried (nothing that is for sale).</summary>
        internal static IEnumerable<T> OwnedOnCurrentVessel<T>() where T : ShipItem =>
            OwnedItems.Of<T>().Where(i => IsItemAvailableOnCurrentVessel(i));

        public static List<ShipItemOar> FindOarsOnCurrentVessel()
        {
            var oars = new List<ShipItemOar>();
            foreach (ShipItemOar oar in OwnedItems.Of<ShipItemOar>())
            {
                if (oar && oar.sold && !CrewTemporaryItems.IsTemporary(oar) && IsPlacedOnCurrentVessel(oar))
                    oars.Add(oar);
            }

            return oars;
        }

        private static List<ShipItemBed> _itemBeds;
        private static List<GPButtonBed> _buttonBeds;
        private static float _bedsFoundAt = float.MinValue;
        private static Transform _bedsFoundOn;

        /// <summary>
        /// The beds aboard. Searching the scene for them takes milliseconds, so a caller that asks every second can pass
        /// how old (seconds) the list of all beds may be; which of them are aboard is always worked out afresh.
        /// </summary>
        public static List<UnityEngine.Component> FindBedsOnBoat(float maxAge = 0f)
        {
            float age = Time.unscaledTime - _bedsFoundAt;
            var ship = CrewBoatContextResolver.GetActiveTopBoat();
            if (_itemBeds == null || age < 0f || age >= maxAge || ship != _bedsFoundOn)
            {
                _bedsFoundOn = ship;
                _itemBeds = OwnedItems.Of<ShipItemBed>();
                _buttonBeds = ButtonBeds();
                _bedsFoundAt = Time.unscaledTime;
            }

            var beds = new List<UnityEngine.Component>();
            var sleepTransforms = new HashSet<Transform>();
            var sleepPositions = new List<Vector3>();

            foreach (ShipItemBed bed in _itemBeds)
            {
                if (IsBedOnCurrentVessel(bed))
                    AddUniqueBed(beds, sleepTransforms, sleepPositions, bed);
            }

            foreach (GPButtonBed bed in _buttonBeds)
            {
                if (IsBedOnCurrentVessel(bed))
                    AddUniqueBed(beds, sleepTransforms, sleepPositions, bed);
            }

            return beds;
        }

        // Built into the ship, or on a piece of mods' furniture, which may not be under her.
        private static List<GPButtonBed> ButtonBeds()
        {
            var beds = new List<GPButtonBed>();
            var ship = CrewBoatContextResolver.GetActiveTopBoat();
            if (ship)
                ship.GetComponentsInChildren(beds);
            var seen = new HashSet<GPButtonBed>(beds);
            foreach (var item in OwnedItems.Of<ShipItem>())
                if (!(item is ShipItemBed))
                    foreach (var bed in item.GetComponentsInChildren<GPButtonBed>())
                        if (seen.Add(bed))
                            beds.Add(bed);
            return beds;
        }

        public static int CountBeds()
        {
            return FindBedsOnBoat().Count;
        }

        public static float FindBestSpyglassZoomOnCurrentVessel()
        {
            var spyglass = FindBestSpyglassOnCurrentVessel();
            return spyglass ? Mathf.Max(1f, GetSpyglassZoom(spyglass)) : 1f;
        }

        public static ShipItemSpyglass FindBestSpyglassOnCurrentVessel()
        {
            ShipItemSpyglass best = null;
            float bestZoom = 1f;

            foreach (var spyglass in OwnedItems.AndForSale<ShipItemSpyglass>())
            {
                if (!IsItemAvailableOnCurrentVessel(spyglass))
                    continue;

                float zoom = GetSpyglassZoom(spyglass);
                if (best == null || zoom > bestZoom)
                {
                    best = spyglass;
                    bestZoom = zoom;
                }
            }

            return best;
        }

        // First item with this name available on the current vessel (see IsItemAvailableOnCurrentVessel).
        public static ShipItem FindItemOnCurrentVessel(string itemName)
        {
            if (string.IsNullOrEmpty(itemName))
                return null;

            foreach (ShipItem item in OwnedItems.AndForSale<ShipItem>())
            {
                if (item.name == itemName && IsItemAvailableOnCurrentVessel(item))
                    return item;
            }

            return null;
        }

        // A fixed eye field of view to measure magnification against, so the player's FOV setting doesn't change
        // how well the lookout sees.
        private const float SpyglassReferenceFov = 60f;

        // The game's ShipItemSpyglass.maxZoom isn't a magnification: it's the camera field of view (degrees) at full
        // zoom, so smaller means stronger (level 1: 24, level 2: 18, level 3: 8). Convert it to an angular
        // magnification against SpyglassReferenceFov and round up: 3x, 4x and 9x.
        private static float GetSpyglassZoom(ShipItemSpyglass spyglass)
        {
            float fov = Traverse.Create(spyglass).Field("maxZoom").GetValue<float>();
            if (fov <= 0f || fov >= SpyglassReferenceFov)
                return 1f;

            float magnification = Mathf.Tan(SpyglassReferenceFov * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            return Mathf.Max(1f, Mathf.Ceil(magnification - 0.001f));
        }

        public static float FindBestLookoutSpyglassZoomOnCurrentVessel()
        {
            return FindBestSpyglassZoomOnCurrentVessel();
        }

        // Lenient: also accepts carried items and items near the boat, so the navigator can
        // "borrow" a better spyglass from the island. Use IsPlacedOnCurrentVessel for anything
        // crew must physically use aboard (beds, oars).
        private static bool IsItemAvailableOnCurrentVessel(ShipItem item)
        {
            if (!item || CrewTemporaryItems.IsTemporary(item))
                return false;

            if (ShipItemBelongsToCurrentVessel(item))
                return true;

            if (item.GetCurrentInventorySlot() != -1 || item.held != null)
                return true;

            return IsNearCurrentVesselReference(item.transform);
        }

        // True if a bed returned by FindBedsOnBoat is still aboard the current vessel.
        public static bool IsBedStillOnBoat(UnityEngine.Component bed)
        {
            if (bed is ShipItemBed shipBed)
                return IsBedOnCurrentVessel(shipBed);
            if (bed is GPButtonBed buttonBed)
                return IsBedOnCurrentVessel(buttonBed);
            return false;
        }

        // Beds deliberately skip the proximity fallback: a bed unloaded onto the dock is still
        // close to the boat, but must not be slept in. Same applies to oars.
        private static bool IsBedOnCurrentVessel(ShipItemBed bed)
        {
            return IsPlacedOnCurrentVessel(bed) && Api.CrewRestFrame.Allows(bed);
        }

        private static bool IsBedOnCurrentVessel(GPButtonBed bed)
        {
            if (!bed || !Api.CrewRestFrame.Allows(bed))
                return false;

            if (bed.GetComponentInParent<ShipItemBed>())
                return false;

            // Modded furniture beds are ShipItems carrying a GPButtonBed.
            var item = bed.GetComponentInParent<ShipItem>();
            if (item)
                return IsPlacedOnCurrentVessel(item);

            return IsTransformOnCurrentVessel(bed.transform);
        }

        // Downtime items: a ship item placed aboard (not held, not in the inventory, not on the dock), or anything
        // else under the crew's boat.
        internal static bool IsPlacedAboard(Transform transform)
        {
            if (!transform)
                return false;
            var item = transform.GetComponentInParent<ShipItem>();
            return item ? IsPlacedOnCurrentVessel(item) : IsTransformOnCurrentVessel(transform);
        }

        private static bool IsPlacedOnCurrentVessel(ShipItem item)
        {
            if (!item)
                return false;

            if (item.held != null || item.GetCurrentInventorySlot() != -1)
                return false;

            return ShipItemBelongsToCurrentVessel(item);
        }

        private static void AddUniqueBed(
            List<UnityEngine.Component> beds,
            HashSet<Transform> sleepTransforms,
            List<Vector3> sleepPositions,
            UnityEngine.Component bed)
        {
            Transform sleepTransform = GetBedSleepTransform(bed);
            if (sleepTransform && !sleepTransforms.Add(sleepTransform))
                return;

            Vector3 sleepPosition = sleepTransform ? sleepTransform.position : bed.transform.position;
            float toleranceSqr = DuplicateBedSleepPositionTolerance * DuplicateBedSleepPositionTolerance;
            foreach (var existingPosition in sleepPositions)
            {
                if ((existingPosition - sleepPosition).sqrMagnitude <= toleranceSqr)
                    return;
            }

            sleepPositions.Add(sleepPosition);
            beds.Add(bed);
        }

        internal static Transform GetBedSleepTransform(UnityEngine.Component bed)
        {
            var shipBed = bed as ShipItemBed;
            if (shipBed && shipBed.sleepPos)
                return shipBed.sleepPos;

            var buttonBed = bed as GPButtonBed;
            if (buttonBed && buttonBed.sleepPos)
                return buttonBed.sleepPos;

            return bed ? bed.transform : null;
        }

        private static bool ShipItemBelongsToCurrentVessel(ShipItem item)
        {
            if (!item)
                return false;

            if (IsTransformOnCurrentVessel(item.transform)
             || IsTransformOnCurrentVessel(item.currentActualBoat)
             || IsTransformOnCurrentVessel(item.currentWalkCol))
                return true;

            int sceneIndex = GetCurrentVesselSceneIndex();
            if (sceneIndex >= 0)
            {
                var saveable = item.GetComponent<SaveablePrefab>();
                if (saveable && saveable.GetParentObject() == sceneIndex)
                    return true;
            }

            return false;
        }

        private static bool IsTransformOnCurrentVessel(Transform transform)
        {
            if (!transform)
                return false;

            Transform worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (worldBoat && (transform == worldBoat || transform.IsChildOf(worldBoat)))
                return true;

            Transform topBoat = CrewBoatContextResolver.GetActiveTopBoat();
            return topBoat && (transform == topBoat || transform.IsChildOf(topBoat));
        }

        private static int GetCurrentVesselSceneIndex()
        {
            Transform topBoat = CrewBoatContextResolver.GetActiveTopBoat();
            if (!topBoat)
                return -1;

            var saveable = topBoat.GetComponent<SaveableObject>();
            return saveable ? saveable.sceneIndex : -1;
        }

        private static bool IsNearCurrentVesselReference(Transform transform)
        {
            if (!transform)
                return false;

            Transform reference = CrewBoatContextResolver.GetActiveTopBoat()
                ?? CrewBoatContextResolver.GetActiveWorldBoat();
            if (!reference)
                return false;

            float maxDistSqr = LegacyItemScanRadius * LegacyItemScanRadius;
            return (transform.position - reference.position).sqrMagnitude <= maxDistSqr;
        }
    }
}
