using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Reads what the game's ship physics used in each step, for <see cref="SleepRecorder"/>. Changes nothing, and returns
    /// at once unless a sleep is being recorded.
    /// </summary>
    [HarmonyPatch]
    internal static class SleepPhysicsStepPatch
    {
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Crest.BoatProbes"), "FixedUpdate");

        private static void Postfix(MonoBehaviour __instance, Vector3[] ____queryPoints, Vector3[] ____queryResultDisps,
            Vector3[] ____queryResultVels, float[] ___appliedBuoyancyForces, float ___addedHullDrag)
        {
            try
            {
                SleepRecorder.OnStep(__instance, ____queryPoints, ____queryResultDisps, ____queryResultVels, ___appliedBuoyancyForces, ___addedHullDrag);
            }
            catch (Exception e)
            {
                CrewDebugLog.WarnKeyed("SleepRecorder", "sleep-step", "A physics step was not recorded: " + e.Message);
            }
        }
    }

    /// <summary>What each splash over the rail added to the bilge, for <see cref="SleepRecorder"/>. Changes nothing.</summary>
    [HarmonyPatch(typeof(BoatDamage), nameof(BoatDamage.Overflow))]
    internal static class SleepOverflowPatch
    {
        // Before other mods' prefixes: RadFixes adds the water in its own and skips the game's.
        [HarmonyPriority(Priority.First)]
        private static void Prefix(BoatDamage __instance, out float __state) => __state = __instance.waterLevel;

        private static void Postfix(BoatDamage __instance, float heightDiff, float __state) =>
            SleepRecorder.OnOverflow(__instance, heightDiff, __state);
    }
}
