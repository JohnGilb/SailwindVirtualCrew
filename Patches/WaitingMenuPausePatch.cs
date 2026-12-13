using HarmonyLib;

namespace SailwindVirtualCrew
{
    // The game's menu remembers the time scale it paused and restores it on closing. Suspend a wait first, so it is
    // never the wait's fast time that comes back.
    [HarmonyPatch(typeof(StartMenu), "GameToSettings")]
    internal static class WaitingMenuPausePatch
    {
        private static void Prefix() => PlayerWaitingState.SuspendForMenu();
    }
}
