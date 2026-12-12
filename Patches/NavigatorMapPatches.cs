using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>A map item registering with the save (loaded or made): a navigator map gets its face back.</summary>
    [HarmonyPatch(typeof(SaveablePrefab), "RegisterToSave")]
    internal static class NavigatorMapRegisterPatch
    {
        private static void Postfix(SaveablePrefab __instance)
        {
            var item = __instance != null ? __instance.GetComponent<ShipItem>() : null;
            if (item != null)
                NavigatorMapService.Instance?.OnItemRegistered(item);
        }
    }

    /// <summary>
    /// The ghost shown where a held item would hang on a wall is the item's own mesh at the game's size: a navigator
    /// map on larger paper shows it at the sheet's size (docs/NavigatorMaps.md 2.2).
    /// </summary>
    [HarmonyPatch(typeof(GoPointerTargeter), "Update")]
    internal static class NavigatorMapTargeterPatch
    {
        private static readonly System.Reflection.FieldInfo TargeterField = AccessTools.Field(typeof(GoPointerTargeter), "targeter");

        private static void Postfix(GoPointerTargeter __instance)
        {
            var ghost = TargeterField?.GetValue(__instance) as GameObject;
            if (!ghost)
                return;
            var pointer = __instance.GetComponent<GoPointer>();
            var held = pointer ? pointer.GetHeldItem() : null;
            var map = held ? held.GetComponent<NavigatorMapItem>() : null;
            float s = map ? map.PaperScaleShown : 1f;
            var scale = new Vector3(s, s, 1f);
            if (ghost.transform.localScale != scale)
                ghost.transform.localScale = scale;
        }
    }

    /// <summary>Pointing at a navigator map set out aboard: the controls line offers a redraw by a navigator.</summary>
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    internal static class NavigatorMapLookTextPatch
    {
        private static readonly System.Reflection.FieldInfo ControlsTextField = AccessTools.Field(typeof(LookUI), "controlsText");

        private static void Postfix(LookUI __instance, GoPointerButton button)
        {
            var map = button ? button.GetComponent<NavigatorMapItem>() : null;
            if (map == null || !Settings.controlsTextEnabled)
                return;
            var controlsText = ControlsTextField?.GetValue(__instance) as TextMesh;
            if (controlsText == null)
                return;
            if (!NavigatorMapControls.TryGetLine(map, out string key, out string line))
                return;
            LookControlLines.Append(__instance, controlsText, key, line);
        }
    }

    /// <summary>The map key on a pointed-at navigator map asks a navigator to redraw it.</summary>
    [HarmonyPatch(typeof(GoPointer), "LateUpdate")]
    internal static class NavigatorMapRedrawInputPatch
    {
        private static void Postfix(GoPointer __instance)
        {
            if (__instance == null || __instance.type != GoPointer.PointerType.crosshairMouse || __instance.GetHeldItem() != null)
                return;
            var key = Plugin.NavigatorMapKey;
            if (key == null || key.Value.MainKey == KeyCode.None || !key.Value.IsDown()
                || TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys || ConversationRules.AnyOpen)
                return;
            var item = __instance.GetPointedAtItem();
            var map = item ? item.GetComponent<NavigatorMapItem>() : null;
            if (map != null)
                NavigatorMapControls.RequestRedraw(map);
        }
    }

    internal static class NavigatorMapControls
    {
        /// <summary>The map's hint: a key (none while it is being worked on) and what it does or what is happening.</summary>
        internal static bool TryGetLine(NavigatorMapItem map, out string key, out string line)
        {
            key = null;
            line = null;
            var service = NavigatorMapService.Instance;
            if (service == null || !map.IsOnDisplay)
                return false;
            var task = service.TaskFor(map);
            if (task != null)
            {
                line = task.IsRedraw ? "being redrawn" : "being updated";
                return true;
            }
            if (!System.Linq.Enumerable.Any(NavigatorMapService.Navigators()))
                return false;
            key = NavigatorMapDialog.KeyName;
            line = "ask for a redraw";
            return true;
        }

        internal static void RequestRedraw(NavigatorMapItem map)
        {
            var service = NavigatorMapService.Instance;
            if (service == null)
                return;
            if (service.RequestRedraw(map, out string reason))
            {
                var nav = VirtualCrewManager.Instance?.Navigator;
                if (nav != null)
                    ChatterSystem.TrySay(nav, "nav.map.redraw", CrewChats.Situation(), 1.0, null, 0, force: true);
            }
            else if (!string.IsNullOrEmpty(reason))
                NotificationUi.instance?.ShowNotification("Can't redraw: " + reason);
        }
    }
}
