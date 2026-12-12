using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Pointing at a crewman waiting by a port trader: the game's look text shows who they are (the pointer's
    /// lookText) and the controls line offers the hire key. See <see cref="PortRecruits"/>.
    /// </summary>
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    internal static class RecruitLookTextPatch
    {
        private static readonly System.Reflection.FieldInfo ControlsTextField =
            AccessTools.Field(typeof(LookUI), "controlsText");

        private static void Postfix(LookUI __instance, GoPointerButton button)
        {
            var recruit = button as RecruitPointer;
            if (!recruit || !Settings.controlsTextEnabled)
                return;

            var controlsText = ControlsTextField?.GetValue(__instance) as TextMesh;
            if (controlsText == null)
                return;

            var key = Plugin.HireRecruitKey;
            controlsText.text = "";
            if (key == null || key.Value.MainKey == KeyCode.None)
                LookControlLines.Append(__instance, controlsText, null, "hire from the Crew Roster");
            else
                LookControlLines.Append(__instance, controlsText, key.Value.MainKey.ToString(), "hire");
        }
    }
}
