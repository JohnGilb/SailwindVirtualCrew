using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Corrects walk-collider objects the game leaves enabled although their visible counterpart on the boat is not.
    ///
    /// The large dhow ships with the hold post and deck collar for its second main mast position (x = 6) active in the
    /// walk collider, while the visible boat has them inactive and no part option toggles either copy. The player walks
    /// into an invisible post in the middle of the hold, and the cargo painter treats it as structure. After the game
    /// applies a boat's parts (on load and at the shipyard), each listed walk-collider object is made to match the
    /// visible object at the same path, so should a future game version start toggling them, that still carries over.
    ///
    /// Only listed objects are touched: many objects share a path between the two copies yet differ on purpose
    /// (simplified collision hulls, collider-only roofs), so mirroring everything would break boats.
    /// </summary>
    [HarmonyPatch(typeof(BoatCustomParts))]
    internal static class WalkColliderFixPatches
    {
        private const string Phase = "WalkColFix";

        private struct Fix
        {
            public string WalkColName;
            public string Path;
        }

        private static readonly Fix[] Fixes =
        {
            new Fix { WalkColName = "dhow large", Path = "structure/Cube_050" },
            new Fix { WalkColName = "dhow large", Path = "structure/Cylinder_014" },
        };

        [HarmonyPostfix]
        [HarmonyPatch(nameof(BoatCustomParts.RefreshParts))]
        private static void AfterRefreshParts(BoatCustomParts __instance)
        {
            Apply(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(BoatCustomParts.RefreshPartsWithOrder))]
        private static void AfterRefreshPartsWithOrder(BoatCustomParts __instance)
        {
            Apply(__instance);
        }

        private static void Apply(BoatCustomParts parts)
        {
            if (!parts)
                return;

            var refs = parts.GetComponent<BoatRefs>() ?? parts.GetComponentInParent<BoatRefs>();
            if (!refs || !refs.walkCol || !refs.boatModel)
                return;

            foreach (var fix in Fixes)
            {
                if (refs.walkCol.name != fix.WalkColName)
                    continue;

                var walk = refs.walkCol.Find(fix.Path);
                var visible = refs.boatModel.Find(fix.Path);
                if (!walk || !visible)
                {
                    CrewDebugLog.Warn(Phase, "'" + fix.WalkColName + "/" + fix.Path + "' not found (walk=" + (walk != null)
                        + " visible=" + (visible != null) + "); the game may have changed this boat.");
                    continue;
                }

                bool active = visible.gameObject.activeSelf;
                if (walk.gameObject.activeSelf == active)
                    continue;

                walk.gameObject.SetActive(active);
                CrewDebugLog.Debug(Phase, "Set walk collider '" + fix.WalkColName + "/" + fix.Path + "' active=" + active + " to match the visible boat.");
            }
        }
    }
}
