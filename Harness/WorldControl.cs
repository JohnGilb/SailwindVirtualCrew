using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Freezes for nondeterministic world systems (harness mode only). Each freeze is a Harmony
    /// prefix that skips the system's Update while active; setting values is done by the commands.
    /// </summary>
    internal static class WorldControl
    {
        /// <summary>When set, Wind.Update is skipped and the wind is held at this vector (direction it blows toward, m/s).</summary>
        public static Vector3? FrozenWind;

        /// <summary>When true, WeatherStorms.Update is skipped so the weather set chosen by the 'weather' command stays.</summary>
        public static bool WeatherFrozen;

        /// <summary>Sun.initialTimescale as the game set it, captured the first time 'time' changes it.</summary>
        public static float? OriginalSunTimescale;

        public static void Apply(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(Wind), "Update"), prefix: new HarmonyMethod(typeof(WorldControl), nameof(WindUpdatePrefix)));
            harmony.Patch(AccessTools.Method(typeof(WeatherStorms), "Update"), prefix: new HarmonyMethod(typeof(WorldControl), nameof(StormsUpdatePrefix)));
        }

        private static bool WindUpdatePrefix(Wind __instance)
        {
            if (!FrozenWind.HasValue) return true;
            Vector3 w = FrozenWind.Value;
            Wind.currentWind = w;
            Wind.currentBaseWind = w;
            if (w.sqrMagnitude > 0.0001f) __instance.transform.LookAt(__instance.transform.position + w);
            Wind.windRotation = __instance.transform.rotation;
            __instance.outCurrentMagnitude = w.magnitude;
            return false;
        }

        private static bool StormsUpdatePrefix() => !WeatherFrozen;
    }
}
