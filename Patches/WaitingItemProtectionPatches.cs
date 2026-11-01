using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace SailwindVirtualCrew
{
    // Reuse the game's sleep protection for items and prevent player from "leaving" the ship.
    [HarmonyPatch]
    internal static class WaitingItemProtectionPatches
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ItemRigidbody), "FixedUpdate");
            yield return AccessTools.Method(typeof(ShipItem), "ExtraFixedUpdate");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            FieldInfo sleeping = AccessTools.Field(typeof(GameState), nameof(GameState.sleeping));
            MethodInfo protectedSleep = AccessTools.Method(typeof(WaitingItemProtectionPatches),
                nameof(IsSleepingOrWaiting));
            bool found = false;
            foreach (var instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ldsfld && Equals(instruction.operand, sleeping))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = protectedSleep;
                    found = true;
                }
                yield return instruction;
            }

            if (!found)
                throw new InvalidOperationException("Waiting item protections: vanilla sleep check was not found.");
        }

        private static bool IsSleepingOrWaiting()
        {
            return GameState.sleeping || PlayerWaitingState.IsActive;
        }
    }
}
