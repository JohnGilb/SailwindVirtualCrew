using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The game's look ray (<c>GoPointer.DoRaycast</c>) includes layer 24, "WindShadow", which holds only the sails'
    /// wind-shadow boxes; a staysail's is solid (<c>SailShadowCol.Awake</c>), so anything inside a jib's box, such
    /// as the top of a chart hung under it, can't be looked at, picked up or used. The ray leaves that layer out.
    /// </summary>
    [HarmonyPatch(typeof(GoPointer), "DoRaycast")]
    internal static class PointerWindShadowPatch
    {
        internal const int GameMask = -67713029;
        internal const int WindShadowLayer = 24;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool found = false;
            foreach (var instruction in instructions)
            {
                if (!found && instruction.opcode == OpCodes.Ldc_I4 && instruction.operand is int mask && mask == GameMask)
                {
                    instruction.operand = GameMask & ~(1 << WindShadowLayer);
                    found = true;
                }
                yield return instruction;
            }
            if (!found)
                throw new InvalidOperationException("Pointer wind shadow: the look ray's layer mask was not found.");
        }
    }
}
