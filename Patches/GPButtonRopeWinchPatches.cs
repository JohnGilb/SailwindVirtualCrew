using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew.Patches
{
    internal static class GPButtonRopeWinchPatches
    {
        private static void InvokeMethod(object obj, string methodName)
            => AccessTools.Method(obj.GetType(), methodName).Invoke(obj, null);

        private static void ApplyWinchMotion(GPButtonRopeWinch instance, LineRenderer ropeEffect)
        {
            InvokeMethod(instance, "LimitInput");
            InvokeMethod(instance, "ApplyWindResistance");
            InvokeMethod(instance, "LimitTurning");
            InvokeMethod(instance, "AddQuickReleaseInput");
            InvokeMethod(instance, "ApplyRotation");
            InvokeMethod(instance, "GetRotationDelta");
            InvokeMethod(instance, "DeltaToLength");
            InvokeMethod(instance, "SendLengthToRope");
            if ((bool)ropeEffect)
                InvokeMethod(instance, "UpdateMaterial");
        }

        // The VR grab handle; IsGrabbed throws while its grabbable isn't set up yet.
        private static bool RotHandleGrabbed(GPButtonRopeWinch winch)
        {
            try { return winch.rotHandle && winch.rotHandle.IsGrabbed(); }
            catch (System.NullReferenceException) { return false; }
        }

        [HarmonyPatch(typeof(GPButtonRopeWinch), "Update")]
        public static class GPButtonRopeWinchUpdatePatch
        {
            [HarmonyPrefix]
            public static bool Update(GPButtonRopeWinch __instance, LineRenderer ___ropeEffect, ref float ___currentInput)
            {
                var manager = VirtualCrewManager.Instance;

                // Crew work requests drive specific winches, leaving every other winch to the player.
                // GetPower() is called every frame so the P controller output updates
                // continuously rather than being held fixed between ticks.
                if (manager.crewWinchInstructions.TryGetValue(__instance, out WinchTarget target))
                {
                    ___currentInput = target.GetPower();
                    ApplyWinchMotion(__instance, ___ropeEffect);
                    return false;
                }

                // The Captain working it by hand: the heel limit's plan leaves this sail alone for a while.
                if (__instance.IsCliked() || __instance.IsStickyClicked() || RotHandleGrabbed(__instance))
                    HeelTrimDirector.NoteCaptainHands(__instance);

                return true;
            }
        }
    }
}
