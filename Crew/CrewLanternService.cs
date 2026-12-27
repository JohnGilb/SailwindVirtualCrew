using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal static class CrewLanternService
    {
        internal struct FuelBoxRepairResult
        {
            internal int BoxesRefilled;
            internal int OilBottlesRefilled;
        }

        internal const float RefillThreshold = 0.15f;
        private const float ServiceSearchRadius = 4f;
        private const float PreferredStandDistance = 1.2f;

        internal static IEnumerable<ShipItemLight> FindCurrentVesselLanterns()
        {
            foreach (var light in UnityEngine.Object.FindObjectsOfType<ShipItemLight>())
                if (IsServiceableLanternTarget(light))
                    yield return light;
        }

        internal static void TraceRefill(string message)
        {
            CrewDebugLog.Debug("LanternRefill", message);
        }

        internal static bool IsLanternLit(ShipItemLight light)
        {
            return light && light.amount >= 0.5f && light.health > 0f;
        }

        internal static bool NeedsRefill(ShipItemLight light)
        {
            float initialHealth = GetInitialHealth(light);
            return light && initialHealth > 0f && light.health / initialHealth <= RefillThreshold;
        }

        internal static bool CanAcceptFuel(ShipItemLight light, ShipItemLanternFuel fuel)
        {
            return IsCompatibleFuel(light, fuel)
                && IsOnCurrentBoat(fuel)
                && Api.CrewStores.MayUse(fuel, Api.StoreUse.Light);
        }

        internal static bool IsCompatibleFuel(ShipItemLight light, ShipItemLanternFuel fuel)
        {
            return light && fuel && fuel.sold && fuel.oilBottle == light.usesOil
                && (!fuel.oilBottle || fuel.health > 0f);
        }

        /// <summary>
        /// The ship's lanterns and the refills aboard that fit any of them (candles, or oil bottles with oil left), for
        /// the quartermaster's "fuel's running low".
        /// </summary>
        internal static void CountFuel(out int lanterns, out int refills)
        {
            var lights = FindCurrentVesselLanterns().ToList();
            lanterns = lights.Count;
            refills = 0;
            if (lanterns == 0)
                return;
            foreach (var fuel in UnityEngine.Object.FindObjectsOfType<ShipItemLanternFuel>())
                if (lights.Any(l => CanAcceptFuel(l, fuel)))
                    refills += StoredGoods.Pieces(fuel);
        }

        internal static ShipItemLanternFuel FindFuelFor(ShipItemLight light, IEnumerable<ShipItemLanternFuel> excluded = null)
        {
            if (!light)
                return null;

            var excludedSet = excluded != null
                ? new HashSet<ShipItemLanternFuel>(excluded.Where(f => f != null))
                : null;

            foreach (var fuel in UnityEngine.Object.FindObjectsOfType<ShipItemLanternFuel>())
            {
                if (!CanAcceptFuel(light, fuel))
                    continue;
                if (excludedSet != null && excludedSet.Contains(fuel))
                    continue;
                if (StoredGoods.Pieces(fuel) == 0)
                    continue;
                return fuel;
            }

            return null;
        }

        internal static bool TryGetLanternServicePose(ShipItemLight light, out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = Quaternion.identity;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!light || !boat)
                return false;

            Vector3 lanternLocal = boat.InverseTransformPoint(light.transform.position);
            Vector3 outward = lanternLocal;
            outward.y = 0f;
            if (outward.sqrMagnitude < 0.001f)
                outward = Vector3.back;
            outward.Normalize();

            Vector3[] candidates =
            {
                lanternLocal - outward * PreferredStandDistance,
                lanternLocal + outward * PreferredStandDistance,
                lanternLocal + Vector3.right * PreferredStandDistance,
                lanternLocal - Vector3.right * PreferredStandDistance,
                lanternLocal + Vector3.forward * PreferredStandDistance,
                lanternLocal - Vector3.forward * PreferredStandDistance,
                lanternLocal
            };

            foreach (var candidate in candidates)
            {
                if (!CrewNavigationCoordinator.Instance.TryProjectLocalToNavMeshQuiet(candidate, ServiceSearchRadius, out localPosition))
                    continue;

                Vector3 look = lanternLocal - localPosition;
                look.y = 0f;
                localRotation = look.sqrMagnitude >= 0.001f
                    ? Quaternion.LookRotation(look.normalized, Vector3.up)
                    : Quaternion.identity;
                return true;
            }

            localPosition = lanternLocal;
            localRotation = Quaternion.identity;
            return false;
        }

        internal static float EstimateDistanceToLantern(Crewman crewman, ShipItemLight light)
        {
            if (!TryGetLanternServicePose(light, out var localPosition, out _))
                return float.MaxValue;

            return CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(crewman, localPosition, ServiceSearchRadius);
        }

        internal static void SetLight(ShipItemLight light, bool state)
        {
            if (!light)
                return;

            try
            {
                Traverse.Create(light).Method("SetLight", state).GetValue();
                light.UpdateLookText();
            }
            catch (Exception ex)
            {
                CrewDebugLog.Warn("Lanterns", "Failed to set lantern state: " + ex.Message);
            }
        }

        internal static bool LoadFuel(ShipItemLight light, ShipItemLanternFuel fuel)
        {
            if (!IsCompatibleFuel(light, fuel))
            {
                TraceRefill("LoadFuel rejected lantern='" + GetObjectName(light) + "' fuel='" + GetObjectName(fuel) + "'.");
                return false;
            }

            try
            {
                if (!fuel.oilBottle)
                    DetachFuelFromCrate(fuel);

                float before = light.health;
                Traverse.Create(light).Method("LoadFuel", fuel).GetValue();
                if (fuel && light.health <= before + 0.001f)
                    ConsumeFuelDirectly(light, fuel);
                light.UpdateLookText();
                TraceRefill("LoadFuel completed lantern='" + GetObjectName(light) + "' fuel='" + GetObjectName(fuel) + "' health " + before.ToString("0.###") + " -> " + light.health.ToString("0.###") + ".");
                return true;
            }
            catch (Exception ex)
            {
                CrewDebugLog.Warn("Lanterns", "Failed to load lantern fuel: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Aboard the crew's vessel (the active one, whether or not the player is aboard), in a crate or cargo carrier
        /// there, or in the player's inventory while they are aboard it.
        /// </summary>
        internal static bool IsOnCurrentBoat(ShipItem item)
        {
            if (!item || !TryGetVesselTransforms(out var boat, out var root, out bool playerEmbarked))
                return false;

            if (item.currentActualBoat == boat || item.transform.IsChildOf(boat))
                return true;

            if (root && item.transform.IsChildOf(root))
                return true;

            return IsInCrateOnCurrentBoat(item)
                || IsInCargoCarrierOnCurrentBoat(item)
                || (playerEmbarked && item.GetCurrentInventorySlot() >= 0);
        }

        internal static bool IsServiceableLanternTarget(ShipItemLight light)
        {
            return light
                && light.sold
                && IsDirectlyOnCurrentBoat(light)
                && !FindContainingCrate(light)
                && !IsInCargoCarrier(light)
                && light.GetCurrentInventorySlot() < 0
                && light.held == null;
        }

        /// <summary>Set out aboard the current vessel (not in a crate or a cargo carrier); for navigator maps.</summary>
        internal static bool IsDisplayedOnCurrentBoat(ShipItem item) =>
            item && IsDirectlyOnCurrentBoat(item) && !FindContainingCrate(item) && !IsInCargoCarrier(item);

        /// <summary>
        /// A spot on the current boat's NavMesh beside an item (a lantern, a map) facing it, boat-local; false (with
        /// the item's own spot) when none is near.
        /// </summary>
        internal static bool TryGetItemServicePose(Component target, out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = Quaternion.identity;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!target || !boat)
                return false;

            Vector3 targetLocal = boat.InverseTransformPoint(target.transform.position);
            Vector3 outward = targetLocal;
            outward.y = 0f;
            if (outward.sqrMagnitude < 0.001f)
                outward = Vector3.back;
            outward.Normalize();
            // In front of a map's face first (its normal is -forward), then around it.
            Vector3 face = boat.InverseTransformDirection(-target.transform.forward);
            face.y = 0f;
            Vector3[] candidates =
            {
                face.sqrMagnitude > 0.01f ? targetLocal + face.normalized * PreferredStandDistance : targetLocal - outward * PreferredStandDistance,
                targetLocal - outward * PreferredStandDistance,
                targetLocal + outward * PreferredStandDistance,
                targetLocal + Vector3.right * PreferredStandDistance,
                targetLocal - Vector3.right * PreferredStandDistance,
                targetLocal + Vector3.forward * PreferredStandDistance,
                targetLocal - Vector3.forward * PreferredStandDistance,
                targetLocal
            };
            foreach (var candidate in candidates)
            {
                if (!CrewNavigationCoordinator.Instance.TryProjectLocalToNavMeshQuiet(candidate, ServiceSearchRadius, out localPosition))
                    continue;
                Vector3 look = targetLocal - localPosition;
                look.y = 0f;
                localRotation = look.sqrMagnitude >= 0.001f ? Quaternion.LookRotation(look.normalized, Vector3.up) : Quaternion.identity;
                return true;
            }
            localPosition = targetLocal;
            localRotation = Quaternion.identity;
            return false;
        }

        internal static float EstimateDistanceToItem(Crewman crewman, Component target)
        {
            if (!TryGetItemServicePose(target, out var localPosition, out _))
                return float.MaxValue;
            return CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(crewman, localPosition, ServiceSearchRadius);
        }

        internal static FuelBoxRepairResult RefillLanternFuelBoxesOnCurrentVessel()
        {
            var result = new FuelBoxRepairResult();

            foreach (var crate in UnityEngine.Object.FindObjectsOfType<CrateInventory>())
            {
                if (!IsLanternFuelCrateOnCurrentBoat(crate, out var shipCrate, out var prefabFuel))
                    continue;

                int capacity = GetCrateCapacity(shipCrate);
                if (capacity <= 0)
                    continue;

                int containedCount = crate.containedItems != null
                    ? crate.containedItems.Count(item =>
                    {
                        var fuel = item ? item.GetComponent<ShipItemLanternFuel>() : null;
                        return fuel && fuel.oilBottle == prefabFuel.oilBottle;
                    })
                    : 0;
                int targetSealedCount = Mathf.Max(0, capacity - containedCount);
                int currentSealedCount = Mathf.Max(0, Mathf.RoundToInt(shipCrate.amount));

                if (currentSealedCount != targetSealedCount)
                {
                    shipCrate.amount = targetSealedCount;
                    shipCrate.UpdateLookText();
                    if (shipCrate.itemRigidbodyC != null)
                        shipCrate.itemRigidbodyC.UpdateMass();
                    result.BoxesRefilled++;
                }
            }

            foreach (var fuel in UnityEngine.Object.FindObjectsOfType<ShipItemLanternFuel>())
            {
                if (!fuel || !fuel.oilBottle || !fuel.sold || !IsOnCurrentBoat(fuel))
                    continue;

                if (RefillOilBottle(fuel))
                    result.OilBottlesRefilled++;
            }

            if (CrateInventoryUI.instance && CrateInventoryUI.instance.showingUI)
                CrateInventoryUI.instance.RefreshButtons();

            return result;
        }

        // Searching the scene for these takes milliseconds, and the scans below ask for every lantern (or map) in turn,
        // so one search serves the whole frame. What each holds is still read afresh.
        private static CrateInventory[] _crates;
        private static CargoCarrier[] _carriers;
        private static int _cratesFrame = -1, _carriersFrame = -1;

        private static CrateInventory[] Crates()
        {
            if (_crates == null || _cratesFrame != Time.frameCount)
            {
                _crates = UnityEngine.Object.FindObjectsOfType<CrateInventory>();
                _cratesFrame = Time.frameCount;
            }
            return _crates;
        }

        private static CargoCarrier[] Carriers()
        {
            if (_carriers == null || _carriersFrame != Time.frameCount)
            {
                _carriers = UnityEngine.Object.FindObjectsOfType<CargoCarrier>();
                _carriersFrame = Time.frameCount;
            }
            return _carriers;
        }

        internal static CrateInventory FindContainingCrate(ShipItem item)
        {
            foreach (var crate in Crates())
                if (crate && crate.containedItems != null && crate.containedItems.Contains(item))
                    return crate;

            return null;
        }

        internal static string GetObjectName(UnityEngine.Object obj)
        {
            return obj ? obj.name : "<null>";
        }

        private static void ConsumeFuelDirectly(ShipItemLight light, ShipItemLanternFuel fuel)
        {
            if (!IsCompatibleFuel(light, fuel))
                return;

            float initialHealth = GetInitialHealth(light);
            if (initialHealth <= 0f)
                return;

            if (light.usesOil)
            {
                float added = fuel.RequestOil(Mathf.Abs(light.health - initialHealth));
                light.health += added;
            }
            else
            {
                DetachFuelFromCrate(fuel);
                fuel.RequestCandle();
                light.health = initialHealth;
            }
        }

        internal static void DetachFuelFromCrate(ShipItemLanternFuel fuel)
        {
            var crate = FindContainingCrate(fuel);
            if (!crate)
                return;

            crate.WithdrawItem(fuel);
            if (CrateInventoryUI.instance
                && CrateInventoryUI.instance.showingUI
                && CrateInventoryUI.instance.currentCrate == crate)
                CrateInventoryUI.instance.RefreshButtons();
        }

        private static bool IsLanternFuelCrateOnCurrentBoat(
            CrateInventory crate,
            out ShipItemCrate shipCrate,
            out ShipItemLanternFuel prefabFuel)
        {
            shipCrate = null;
            prefabFuel = null;

            if (!crate)
                return false;

            shipCrate = crate.GetComponent<ShipItemCrate>();
            if (!shipCrate || !shipCrate.sold || !IsOnCurrentBoat(shipCrate))
                return false;

            var containedPrefab = shipCrate.GetContainedPrefab();
            prefabFuel = containedPrefab ? containedPrefab.GetComponent<ShipItemLanternFuel>() : null;
            return prefabFuel != null;
        }

        private static int GetCrateCapacity(ShipItemCrate shipCrate)
        {
            if (!shipCrate)
                return 0;

            var saveable = shipCrate.GetComponent<SaveablePrefab>();
            if (saveable != null
                && PrefabsDirectory.instance != null
                && PrefabsDirectory.instance.directory != null
                && saveable.prefabIndex >= 0
                && saveable.prefabIndex < PrefabsDirectory.instance.directory.Length)
            {
                var prefab = PrefabsDirectory.instance.directory[saveable.prefabIndex];
                var prefabCrate = prefab ? prefab.GetComponent<ShipItemCrate>() : null;
                if (prefabCrate)
                    return Mathf.Max(0, Mathf.RoundToInt(prefabCrate.amount));
            }

            return Mathf.Max(0, Mathf.RoundToInt(shipCrate.amount));
        }

        private static bool RefillOilBottle(ShipItemLanternFuel fuel)
        {
            float initialHealth = GetInitialHealth(fuel);
            if (initialHealth <= 0f || fuel.health >= initialHealth)
                return false;

            fuel.health = initialHealth;
            fuel.UpdateLookText();
            if (fuel.itemRigidbodyC != null)
                fuel.itemRigidbodyC.UpdateMass();
            return true;
        }

        /// <summary>
        /// The crew's vessel: its world boat (what items' <c>currentActualBoat</c> points at) and its root. The active
        /// vessel stays the player's boat while they are ashore, so the crew aboard keep tending it.
        /// </summary>
        private static bool TryGetVesselTransforms(out Transform boat, out Transform root, out bool playerEmbarked)
        {
            boat = null;
            root = null;
            if (!CrewBoatContextResolver.TryGetActiveVessel(out var topBoat, out boat, out playerEmbarked))
                return false;
            var purchasableBoat = boat.GetComponentInParent<PurchasableBoat>();
            root = purchasableBoat ? purchasableBoat.transform : (topBoat ? topBoat : boat);
            return true;
        }

        private static bool IsInCrateOnCurrentBoat(ShipItem item)
        {
            var crate = FindContainingCrate(item);
            if (!crate)
                return false;

            var crateItem = crate.GetComponent<ShipItem>();
            return crateItem && IsDirectlyOnCurrentBoat(crateItem);
        }

        private static bool IsInCargoCarrierOnCurrentBoat(ShipItem item)
        {
            foreach (var carrier in Carriers())
            {
                if (!carrier || carrier.cargo == null || !carrier.cargo.Contains(item))
                    continue;

                var carrierItem = carrier.GetComponent<ShipItem>();
                if (carrierItem && IsDirectlyOnCurrentBoat(carrierItem))
                    return true;
            }

            return false;
        }

        private static bool IsInCargoCarrier(ShipItem item)
        {
            foreach (var carrier in Carriers())
                if (carrier && carrier.cargo != null && carrier.cargo.Contains(item))
                    return true;

            return false;
        }

        private static bool IsDirectlyOnCurrentBoat(ShipItem item)
        {
            if (!item || !TryGetVesselTransforms(out var boat, out var root, out _))
                return false;
            return item.currentActualBoat == boat || item.transform.IsChildOf(boat)
                || (root && item.transform.IsChildOf(root));
        }

        private static float GetInitialHealth(ShipItemLight light)
        {
            if (!light)
                return 0f;

            try
            {
                return Traverse.Create(light).Field("initialHealth").GetValue<float>();
            }
            catch
            {
                return 0f;
            }
        }

        private static float GetInitialHealth(ShipItemLanternFuel fuel)
        {
            if (!fuel)
                return 0f;

            try
            {
                return Traverse.Create(fuel).Field("initialHealth").GetValue<float>();
            }
            catch
            {
                return 0f;
            }
        }
    }
}
