using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    public class ColdPillowTests
    {
        [Test]
        public void TheImpactsSleepCheckLooksAtWhatWasHit()
        {
            Type patches = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.ColdPillowBumpPatches", true);
            MethodInfo transpiler = AccessTools.Method(patches, "ImpactTranspiler");
            var original = PatchProcessor.GetOriginalInstructions(AccessTools.Method(typeof(BoatImpactSounds), "Impact"));

            var patched = ((IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[] { original })).ToList();

            var sleeping = AccessTools.Field(typeof(GameState), nameof(GameState.sleeping));
            int check = patched.FindIndex(i => i.opcode == OpCodes.Ldsfld && Equals(i.operand, sleeping));
            Assert.That(check, Is.GreaterThanOrEqualTo(0));
            Assert.That(patched.Count(i => Equals(i.operand, sleeping)), Is.EqualTo(1), "one sleep check");
            Assert.That(patched[check + 1].opcode, Is.EqualTo(OpCodes.Ldarg_1), "the collision");
            Assert.That(patched[check + 2].operand, Is.EqualTo(AccessTools.Method(patches, "WakesPlayer")));
            Assert.That(patched[check + 3].opcode.FlowControl, Is.EqualTo(FlowControl.Cond_Branch), "the answer decides the wake-up");
        }
    }
}
