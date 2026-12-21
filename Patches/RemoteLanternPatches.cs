using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A soft cheat for the player's other ships: a lantern aboard a remote vessel is always lit, and burns no fuel. One with no
    /// fuel left at all stays dark, as the game won't light it.
    /// </summary>
    [HarmonyPatch(typeof(ShipItemLight), "ExtraLateUpdate")]
    internal static class RemoteLanterns
    {
        private static readonly AccessTools.FieldRef<ShipItemLight, bool> On = AccessTools.FieldRefAccess<ShipItemLight, bool>("on");
        private static readonly AccessTools.FieldRef<ShipItemLight, Light> Lamp = AccessTools.FieldRefAccess<ShipItemLight, Light>("light");
        private static readonly System.Action<ShipItemLight, bool> SetLight =
            AccessTools.MethodDelegate<System.Action<ShipItemLight, bool>>(AccessTools.Method(typeof(ShipItemLight), "SetLight"));

        [HarmonyPrefix]
        private static bool Prefix(ShipItemLight __instance)
        {
            if (!__instance.sold || __instance.health <= 0f || !FlotillaService.Aboard(__instance.transform))
                return true;
            if (!On(__instance))
                SetLight(__instance, true);
            // The game's own burning, without the fuel it takes.
            var lamp = Lamp(__instance);
            if (lamp)
                lamp.shadows = Settings.lanternShadows ? LightShadows.Soft : LightShadows.None;
            return false;
        }
    }
}
