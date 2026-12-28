using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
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

    /// <summary>
    /// While the player is in a shipyard the game holds every ship from turning. A ship under orders sails on meanwhile, and could
    /// not steer.
    /// </summary>
    [HarmonyPatch(typeof(BoatPhysicsSwitcher), "LateUpdate")]
    internal static class LetShipsUnderOrdersTurn
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            Except(instructions, AccessTools.Method(typeof(LetShipsUnderOrdersTurn), nameof(HeldBy)), "ships");

        private static Shipyard HeldBy(Shipyard yard, BoatPhysicsSwitcher ship) =>
            yard && FlotillaService.CaptainOf(ship.transform) != null ? null : yard;

        internal static IEnumerable<CodeInstruction> Except(IEnumerable<CodeInstruction> instructions, System.Reflection.MethodInfo heldBy, string what)
        {
            var yard = AccessTools.Field(typeof(GameState), nameof(GameState.currentShipyard));
            bool found = false;
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (!instruction.LoadsField(yard))
                    continue;
                found = true;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, heldBy);
            }
            if (!found)
                CrewDebugLog.Warn("Flotilla", "The game's hold on " + what + " while in a shipyard was not found: ships under orders can't sail meanwhile.");
        }

        /// <summary>
        /// NAND Fixes (its Spin Fix, on by default) holds the ships too, from another place, so with it the above did nothing: the
        /// brig drifted and went under while the flagship was in the yard (2026-12-28). Its patch is kept off ships under orders.
        /// </summary>
        internal static void KeepNandFixesOff(Harmony harmony)
        {
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("com.nandbrew.nandfixes"))
                return;
            var hold = AccessTools.Method("NANDFixes.Patches.SpinFix:Postfix", new[] { typeof(BoatPerformanceSwitcher), typeof(Rigidbody) });
            if (hold == null)
            {
                CrewDebugLog.Info("Integrations", "NAND Fixes has no hold on ships while in a shipyard.");
                return;
            }
            harmony.Patch(hold, prefix: new HarmonyMethod(typeof(LetShipsUnderOrdersTurn), nameof(NotUnderOrders)));
        }

        private static bool NotUnderOrders(BoatPerformanceSwitcher __0) => !GameState.currentShipyard || FlotillaService.CaptainOf(__0.transform) == null;
    }

    /// <summary>
    /// It also makes the sails of every ship immovable then, and they are jointed to their hulls: the brig hung from hers, without
    /// way, turning and dragged metres under (measured 2026-12-28).
    /// </summary>
    [HarmonyPatch(typeof(Sail), "FixedUpdate")]
    internal static class LetSailsUnderOrdersWork
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            LetShipsUnderOrdersTurn.Except(instructions, AccessTools.Method(typeof(LetSailsUnderOrdersWork), nameof(HeldBy)), "sails");

        private static Shipyard HeldBy(Shipyard yard, Sail sail) =>
            yard && sail.shipRigidbody && FlotillaService.CaptainOf(sail.shipRigidbody.transform) != null ? null : yard;
    }

    /// <summary>
    /// It also hauls in the anchor of every ship then, set or not: one under orders that lies at anchor would lose hers and drift off.
    /// </summary>
    [HarmonyPatch(typeof(Anchor), "ExtraFixedUpdate")]
    internal static class LetShipsUnderOrdersLieAtAnchor
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            LetShipsUnderOrdersTurn.Except(instructions, AccessTools.Method(typeof(LetShipsUnderOrdersLieAtAnchor), nameof(HeldBy)), "anchors");

        // The anchor hangs beside its ship, not under her: its joint knows her.
        private static Shipyard HeldBy(Shipyard yard, Anchor anchor)
        {
            if (!yard)
                return null;
            var joint = anchor.GetComponent<ConfigurableJoint>();
            return joint && joint.connectedBody && FlotillaService.CaptainOf(joint.connectedBody.transform) != null ? null : yard;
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

    /// <summary>
    /// The game outlines contract goods until the player picks them up. It leaves that out when a save loads, but not when
    /// the cargo of a ship back in range is spawned again, so every contract piece aboard her lit up through the hull.
    /// </summary>
    [HarmonyPatch(typeof(SaveablePrefab), "Load")]
    internal static class DimReturnedCargo
    {
        [HarmonyPostfix]
        private static void Postfix(SaveablePrefab __instance)
        {
            if (GameState.loadingBoatLocalItems)
                CarriedCargo.ClearMissionOutline(__instance.GetComponent<ShipItem>());
        }
    }
}
