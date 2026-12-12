using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Virtual key presses at the game's own input layer (GameInput in Oculus.VR, keyed by InputName). The
    /// game then runs its real pointer raycast, click, pick-up and movement code, as if a player pressed
    /// the bound key. Postfixes OR the virtual state into GameInput.GetKeyDown/GetKey/GetKeyUp.
    /// </summary>
    internal static class VirtualInput
    {
        private sealed class Press
        {
            public int DownFrame;
            public int UpFrame; // first frame the key is no longer held (GetKeyUp fires here)
        }

        private static readonly Dictionary<InputName, Press> Presses = new Dictionary<InputName, Press>();

        public static void Apply(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(GameInput), nameof(GameInput.GetKeyDown), new[] { typeof(InputName) }),
                postfix: new HarmonyMethod(typeof(VirtualInput), nameof(DownPostfix)));
            harmony.Patch(AccessTools.Method(typeof(GameInput), nameof(GameInput.GetKey), new[] { typeof(InputName) }),
                postfix: new HarmonyMethod(typeof(VirtualInput), nameof(HeldPostfix)));
            harmony.Patch(AccessTools.Method(typeof(GameInput), nameof(GameInput.GetKeyUp), new[] { typeof(InputName) }),
                postfix: new HarmonyMethod(typeof(VirtualInput), nameof(UpPostfix)));
        }

        public static string[] Names => Enum.GetNames(typeof(InputName));

        /// <summary>Press <paramref name="input"/> from the next frame, held for <paramref name="frames"/> frames. Returns the release frame.</summary>
        public static int Schedule(string input, int frames)
        {
            var key = (InputName)Enum.Parse(typeof(InputName), input, true);
            int down = Time.frameCount + 1;
            var p = new Press { DownFrame = down, UpFrame = down + Math.Max(1, frames) };
            Presses[key] = p;
            return p.UpFrame;
        }

        public static void ReleaseAll() => Presses.Clear();

        private static void DownPostfix(InputName __0, ref bool __result)
        {
            if (!__result && Presses.TryGetValue(__0, out Press p) && Time.frameCount == p.DownFrame) __result = true;
        }

        private static void HeldPostfix(InputName __0, ref bool __result)
        {
            if (!__result && Presses.TryGetValue(__0, out Press p) && Time.frameCount >= p.DownFrame && Time.frameCount < p.UpFrame) __result = true;
        }

        private static void UpPostfix(InputName __0, ref bool __result)
        {
            if (!__result && Presses.TryGetValue(__0, out Press p) && Time.frameCount == p.UpFrame) __result = true;
        }
    }
}
