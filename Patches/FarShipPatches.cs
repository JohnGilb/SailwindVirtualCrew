using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>A remote vessel that is being reckoned stays frozen until her captain lets her go (docs/Flotilla.md, Freezing and waking).</summary>
    [HarmonyPatch(typeof(BoatHorizon), "UpdateKinematic")]
    internal static class HoldFrozenShips
    {
        // First: other mods lift a ship that has just been let go.
        [HarmonyPostfix, HarmonyPriority(Priority.First)]
        private static void Postfix(Rigidbody ___rigidbody)
        {
            if (___rigidbody && !___rigidbody.isKinematic && FlotillaService.Holds(___rigidbody.transform))
                ___rigidbody.isKinematic = true;
        }
    }

    /// <summary>A remote ship takes no damage while she docks or departs (docs/Flotilla.md, Docking).</summary>
    [HarmonyPatch(typeof(BoatDamage), "Impact")]
    internal static class SpareShipsInHarbour
    {
        [HarmonyPrefix]
        private static bool Prefix(BoatDamage __instance, Collider other, float force)
        {
            var captain = FlotillaService.CaptainOf(__instance.transform);
            if (captain == null || !captain.Spared)
                return true;
            captain.Struck(other, force);
            return false;
        }
    }

    /// <summary>The game switches a ship off altogether beyond 10 km; not one under orders.</summary>
    [HarmonyPatch(typeof(BoatHorizonPerformanceSwitcher), "SetHidden")]
    internal static class KeepShipsUnderOrders
    {
        private static void Prefix(BoatHorizon horizon, ref bool newState)
        {
            if (!newState && FlotillaService.CaptainOf(horizon.transform.parent) != null)
                newState = true;
        }
    }

    /// <summary>
    /// The cargo of a ship out of range is put away with its place in the ship but its attitude in the world, so a ship that has
    /// turned since would get every crate back askew. This keeps how she lay when it was put away, and turns it with her.
    /// </summary>
    [HarmonyPatch]
    internal static class TurnStowedCargo
    {
        private static readonly Dictionary<BoatLocalItems, Quaternion> Lay = new Dictionary<BoatLocalItems, Quaternion>();

        /// <summary>Forgets ships that are gone. Not the rest: a load puts their cargo away before the mods hear of it.</summary>
        internal static void Prune()
        {
            foreach (var gone in Lay.Keys.Where(k => !k).ToList())
                Lay.Remove(gone);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(BoatLocalItems), "CacheCurrentItems")]
        private static void PutAway(BoatLocalItems __instance) => Lay[__instance] = __instance.transform.rotation;

        // As the save has it: the hull has been set down as it was saved.
        [HarmonyPostfix, HarmonyPatch(typeof(BoatLocalItems), "AddCachedItemFromSaveData")]
        private static void Loaded(BoatLocalItems __instance) => Lay[__instance] = __instance.transform.rotation;

        [HarmonyPostfix, HarmonyPatch(typeof(BoatLocalItems), "CacheItemsOnSinking")]
        private static void Sunk(BoatLocalItems __instance) => Lay.Remove(__instance);

        [HarmonyPrefix, HarmonyPatch(typeof(BoatLocalItems), "SpawnCachedItems")]
        private static void BringBack(BoatLocalItems __instance, List<SavePrefabData> ___cachedItems)
        {
            Turn(__instance, ___cachedItems);
            Lay.Remove(__instance);
        }

        // The save writes it beside how the hull lies then.
        [HarmonyPrefix, HarmonyPatch(typeof(BoatLocalItems), "GetCachedItems")]
        private static void Saved(BoatLocalItems __instance, List<SavePrefabData> ___cachedItems) => Turn(__instance, ___cachedItems);

        private static void Turn(BoatLocalItems ship, List<SavePrefabData> items)
        {
            if (items == null || !Lay.TryGetValue(ship, out var was))
                return;
            var now = ship.transform.rotation;
            var turned = now * Quaternion.Inverse(was);
            if (Quaternion.Angle(now, was) < 0.01f)
                return;
            foreach (var item in items)
            {
                Quaternion lay = item.rotation;
                item.rotation = turned * lay;
            }
            Lay[ship] = now;
        }
    }
}
