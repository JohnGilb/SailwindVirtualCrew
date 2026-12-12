using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Keeps Eastwind's terrain drawn at long range, like the other Aestrin islands.
    ///
    /// An island's IslandPerformanceSwitcher hides its "partial" children (terrain, docks, props) beyond
    /// islandLoadDistance (1.8 km) and keeps its tallTerrain children shown out to fullySunkDistance (30 km). Every
    /// other Aestrin island lists at least one tall mesh or terrain there; Eastwind (island 19) lists nothing, and its
    /// "island mountains eastwind" mesh is switched off in the game data, so beyond 1.8 km the island is not drawn at
    /// all and the lookout (which only sees what is drawn) cannot report it. After the switcher builds its lists, this
    /// moves Eastwind's terrain from the partial list to the tall list.
    /// </summary>
    [HarmonyPatch(typeof(IslandPerformanceSwitcher))]
    internal static class IslandTallTerrainPatches
    {
        private struct Fix
        {
            public int IslandIndex;
            public string ChildName;
        }

        private static readonly Fix[] Fixes =
        {
            new Fix { IslandIndex = 19, ChildName = "Terrain" }, // Eastwind
        };

        [HarmonyPostfix]
        [HarmonyPatch("Start")]
        private static void AfterStart(IslandPerformanceSwitcher __instance)
        {
            Apply(__instance);
        }

        /// <summary>For switchers that started before the patch was applied (a hot reload of the mod).</summary>
        internal static void ApplyToStartedSwitchers()
        {
            foreach (var switcher in Object.FindObjectsOfType<IslandPerformanceSwitcher>())
                Apply(switcher);
        }

        private static void Apply(IslandPerformanceSwitcher switcher)
        {
            if (!switcher)
                return;

            var horizon = switcher.GetComponent<IslandHorizon>();
            if (!horizon)
                return;

            var traverse = Traverse.Create(switcher);
            var partial = traverse.Field("partialHideObjects").GetValue<List<GameObject>>();
            var full = traverse.Field("fullHideObjects").GetValue<List<GameObject>>();
            if (partial == null || full == null)
                return;

            foreach (var fix in Fixes)
            {
                if (horizon.islandIndex != fix.IslandIndex)
                    continue;

                Transform child = switcher.transform.Find(fix.ChildName);
                if (!child || full.Contains(child.gameObject))
                    continue;

                partial.Remove(child.gameObject);
                full.Add(child.gameObject);

                // The switcher only toggles its lists when a state changes, so match the tall state now.
                child.gameObject.SetActive(traverse.Field("fullyHidden").GetValue<bool>());
            }
        }
    }
}
