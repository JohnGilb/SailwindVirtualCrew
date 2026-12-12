using HarmonyLib;
using SailwindVirtualCrew.UI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Escape closes the command wheel without also opening the pause menu. StartMenu.LateUpdate only handles the
    /// Escape/F10 menu toggle, so it is skipped while the wheel is open and on the frame Escape closed it.
    /// </summary>
    [HarmonyPatch(typeof(StartMenu), "LateUpdate")]
    internal static class CommandWheelEscapePatch
    {
        private static bool Prefix() => !CommandWheelController.SwallowEscape;
    }
}
