using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Patches
{
    internal static class GPButtonRopeWinchPatches
    {
        private static void InvokeMethod(object obj, string methodName)
            => AccessTools.Method(obj.GetType(), methodName).Invoke(obj, null);

        // One of the frame's steps: the game turns by the whole frame's time, so the input is shared between them.
        private static void ApplyWinchStep(GPButtonRopeWinch instance, WinchTarget target, ref float currentInput, int steps)
        {
            InvokeMethod(instance, "LimitInput");
            InvokeMethod(instance, "ApplyWindResistance");
            InvokeMethod(instance, "LimitTurning");
            InvokeMethod(instance, "AddQuickReleaseInput");
            // Last, as the game's own limits put a floor under the input that would carry the rope past its target.
            currentInput = WinchSteps.Land(currentInput, target.Error, Time.deltaTime / steps, instance.rotationSpeed, instance.gearRatio);
            currentInput /= steps;
            InvokeMethod(instance, "ApplyRotation");
            InvokeMethod(instance, "GetRotationDelta");
            InvokeMethod(instance, "DeltaToLength");
            InvokeMethod(instance, "SendLengthToRope");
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
                // GetPower() is called every step so the power updates
                // continuously rather than being held fixed between ticks. One step a frame
                // at normal speed; several while time is sped up (WinchSteps).
                // The flagship's crew first, then those of the Captain's other ships.
                if (manager.crewWinchInstructions.TryGetValue(__instance, out WinchTarget target) || RemoteWinches.TryGet(__instance, out target))
                {
                    int steps = WinchSteps.For(Time.deltaTime, __instance.rotationSpeed);
                    for (int i = 0; i < steps; i++)
                    {
                        ___currentInput = target.GetPower();
                        ApplyWinchStep(__instance, target, ref ___currentInput, steps);
                    }
                    if ((bool)___ropeEffect)
                        InvokeMethod(__instance, "UpdateMaterial");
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
