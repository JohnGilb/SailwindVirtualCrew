using HarmonyLib;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    [HarmonyPatch(typeof(Sleep), "FallAsleep")]
    internal static class SleepPatches
    {
        private static void Postfix()
        {
            CrewNavigationCoordinator.Instance.ResetLookoutBellCooldown();
        }
    }

    /// <summary>
    /// The steward's Cold Pillow: in a bed aboard, the game's limit on one sleep (4.5 game hours) never comes, so the
    /// player sleeps until fully rested. Everything else that calls Sleep.WakeUp (the crew's alarms, Rouse, a collision,
    /// flooding, hunger and thirst) still wakes them. Inns and houses keep the game's own morning waking.
    /// </summary>
    [HarmonyPatch(typeof(Sleep), "Update")]
    internal static class ColdPillowPatches
    {
        // Well short of the game's 4.5: Update adds the frame's time before it compares.
        private const float HeldSleepHours = 3f;
        // As the game has it: not in the first moments of a sleep.
        private const float MinSleepHours = 0.2f;

        private static void Prefix(Sleep __instance, ref float ___currentSleepDuration)
        {
            if (!Applies())
                return;

            // The game does not look at the sleep bar while a moored ship's sleep skips time: only the limit ends that.
            if (Sleep.timeskipSleep && ___currentSleepDuration > MinSleepHours && PlayerNeeds.sleep >= DrunkenSleepRules.Rested)
            {
                __instance.WakeUp();
                return;
            }

            if (___currentSleepDuration > HeldSleepHours)
                ___currentSleepDuration = HeldSleepHours;
        }

        // Needs switched off (god mode) never fill the sleep bar: the game's limit has to stand.
        private static bool Applies() =>
            GameState.sleeping && GameState.inBed && !GameState.recovering
            && !GameState.sleepingInTavern && !GameState.currentHouse
            && PlayerNeeds.instance && !PlayerNeeds.instance.godMode
            && VirtualCrewManager.Instance.Settings.Steward.ColdPillowEnabled
            && VirtualCrewManager.Instance.Steward != null;
    }

    // WakeUp clears GameState.sleepingInTavern, so capture it beforehand. WakeUp also bails out early while
    // the player is still falling asleep, which eyesFullyClosed guards against.
    [HarmonyPatch(typeof(Sleep), "WakeUp")]
    internal static class InnWakeUpPatches
    {
        private static void Prefix(out bool __state)
        {
            __state = GameState.sleepingInTavern && GameState.eyesFullyClosed;
        }

        private static void Postfix(bool __state)
        {
            if (__state)
                VirtualCrewManager.Instance.RestAllCrewAtInn();
        }
    }
}
