using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    [HarmonyPatch(typeof(Sleep), "FallAsleep")]
    internal static class SleepPatches
    {
        private static void Postfix()
        {
            CrewNavigationCoordinator.Instance.ResetLookoutBellCooldown();
        }
    }

    /// <summary>
    /// The steward's Cold Pillow: in a bed aboard, the game's limit on one sleep (4.5 game hours) never comes, so the
    /// player sleeps until fully rested, and bumps from loose items (flotsam) do not wake them (ColdPillowBumpPatches).
    /// Everything else that calls Sleep.WakeUp (the crew's alarms, Rouse, hitting a ship, the land or a port, flooding,
    /// hunger and thirst) still wakes them. Inns and houses keep the game's own morning waking.
    /// </summary>
    [HarmonyPatch(typeof(Sleep), "Update")]
    internal static class ColdPillowPatches
    {
        // Well short of the game's 4.5: Update adds the frame's time before it compares.
        private const float HeldSleepHours = 3f;
        // As the game has it: not in the first moments of a sleep.
        private const float MinSleepHours = 0.2f;

        private static void Prefix(Sleep __instance, ref float ___currentSleepDuration)
        {
            if (!Applies())
                return;

            // Keep them coming until the wake-up call: topped up before the game looks at the bar.
            WakeUpCall.Tick();

            // The game does not look at the sleep bar while a moored ship's sleep skips time: only the limit ends that.
            if (Sleep.timeskipSleep && ___currentSleepDuration > MinSleepHours && PlayerNeeds.sleep >= DrunkenSleepRules.Rested)
            {
                __instance.WakeUp();
                return;
            }

            if (___currentSleepDuration > HeldSleepHours)
                ___currentSleepDuration = HeldSleepHours;
        }

        // Needs switched off (god mode) never fill the sleep bar: the game's limit has to stand.
        private static bool Applies() => InEffect() && PlayerNeeds.instance && !PlayerNeeds.instance.godMode;

        /// <summary>The player is asleep in a bed aboard, with Cold Pillow on and a steward in the crew.</summary>
        internal static bool InEffect() =>
            GameState.sleeping && GameState.inBed && !GameState.recovering
            && !GameState.sleepingInTavern && !GameState.currentHouse
            && VirtualCrewManager.Instance.Settings.Steward.ColdPillowEnabled
            && VirtualCrewManager.Instance.Steward != null;
    }

    /// <summary>
    /// Cold Pillow: the player sleeps through the ship bumping loose items, such as the flotsam the game drops in its
    /// path (they never damage the hull). The bump is still heard. Ships, land and port structures wake them as before.
    /// </summary>
    [HarmonyPatch(typeof(BoatImpactSounds))]
    internal static class ColdPillowBumpPatches
    {
        // Impact wakes a sleeping player on any strong hit: have its sleep check look at what was hit.
        [HarmonyPatch("Impact")]
        [HarmonyTranspiler]
        internal static IEnumerable<CodeInstruction> ImpactTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            FieldInfo sleeping = AccessTools.Field(typeof(GameState), nameof(GameState.sleeping));
            MethodInfo wakes = AccessTools.Method(typeof(ColdPillowBumpPatches), nameof(WakesPlayer));
            bool found = false;
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (instruction.opcode == OpCodes.Ldsfld && Equals(instruction.operand, sleeping))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Call, wakes);
                    found = true;
                }
            }

            if (!found)
                throw new InvalidOperationException("Cold Pillow: the impact's sleep check was not found.");
        }

        // An item under the keel counts as running aground, which wakes the player too.
        [HarmonyPatch("IsScraping")]
        [HarmonyPostfix]
        private static void IsScrapingPostfix(ref Collider __result)
        {
            if (SleptThrough(__result))
                __result = null;
        }

        private static bool WakesPlayer(bool sleeping, Collision collision) =>
            sleeping && !SleptThrough(collision.collider);

        internal static bool SleptThrough(Collider hit) =>
            hit && ColdPillowPatches.InEffect() && IsLooseItem(hit);

        // An item's physics body and its visible object are separate; a contact finds the one, a raycast the other.
        internal static bool IsLooseItem(Collider hit) =>
            hit.GetComponentInParent<ItemRigidbody>() || hit.GetComponentInParent<ShipItem>();
    }

    // WakeUp clears GameState.sleepingInTavern, so capture it beforehand. WakeUp also bails out early while
    // the player is still falling asleep, which eyesFullyClosed guards against.
    [HarmonyPatch(typeof(Sleep), "WakeUp")]
    internal static class InnWakeUpPatches
    {
        private static void Prefix(out bool __state)
        {
            __state = GameState.sleepingInTavern && GameState.eyesFullyClosed;
        }

        private static void Postfix(bool __state)
        {
            if (!GameState.sleeping)
                WakeUpCall.NoteWoke();
            if (__state)
                VirtualCrewManager.Instance.RestAllCrewAtInn();
        }
    }
}
