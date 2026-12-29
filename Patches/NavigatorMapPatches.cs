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

    /// <summary>The Crew - Primary key on a pointed-at navigator map asks a navigator to redraw it.</summary>
    [HarmonyPatch(typeof(GoPointer), "LateUpdate")]
    internal static class NavigatorMapRedrawInputPatch
    {
        private static void Postfix(GoPointer __instance)
        {
            if (__instance == null || __instance.type != GoPointer.PointerType.crosshairMouse || __instance.GetHeldItem() != null)
                return;
            if (!CrewKeys.Down(CrewKeys.Primary)
                || TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys || ConversationRules.AnyOpen)
                return;
            var item = __instance.GetPointedAtItem();
            var map = item ? item.GetComponent<NavigatorMapItem>() : NailedMapLook.Current;
            if (map != null)
                NavigatorMapControls.RequestRedraw(map);
        }
    }

    /// <summary>
    /// A nailed chart looked at with empty hands. The game leaves nailed things alone (nothing is pointed at), so that they
    /// aren't picked up or folded by accident; that stays so, and only the chart's own hint and key work on it.
    /// </summary>
    internal static class NailedMapLook
    {
        private static NavigatorMapItem _map;

        /// <summary>The nailed chart in front of the pointer, or null.</summary>
        internal static NavigatorMapItem Current
        {
            get => _map && _map.Item && _map.Item.nailed ? _map : null;
            set => _map = value;
        }

        /// <summary>Its hint is up (for the harness).</summary>
        internal static bool Shown;
    }

    [HarmonyPatch(typeof(GoPointer), "DoRaycast")]
    internal static class NailedMapRaycastPatch
    {
        private static void Postfix(GoPointer __instance, RaycastHit ___hit, GoPointerButton ___pointedAtButton)
        {
            if (__instance.type != GoPointer.PointerType.crosshairMouse)
                return;
            NailedMapLook.Current = null;
            if (___pointedAtButton || __instance.GetHeldItem() || GameState.inCursorMenu || GameState.sleeping || GameState.inBed || BoatCamera.on
                || !___hit.collider)
                return;
            var item = ___hit.collider.GetComponent<ShipItem>();
            if (!item && ___hit.collider.CompareTag("ItemSubcollider") && ___hit.collider.transform.parent)
                item = ___hit.collider.transform.parent.GetComponent<ShipItem>();
            if (item && item.nailed && !item.unclickable)
                NailedMapLook.Current = item.GetComponent<NavigatorMapItem>();
        }
    }

    /// <summary>The nailed chart's hint, alone: the game shows no text for a nailed item, and its own lines would offer to pick it up.</summary>
    [HarmonyPatch(typeof(GoPointer), "LateUpdate")]
    internal static class NailedMapHintPatch
    {
        private static void Postfix(GoPointer __instance, GoPointerButton ___pointedAtButton)
        {
            if (__instance.type != GoPointer.PointerType.crosshairMouse || !__instance.lookUI)
                return;
            var map = ___pointedAtButton || __instance.GetHeldItem() || GameState.inCursorMenu || !Settings.controlsTextEnabled || ConversationRules.AnyOpen
                ? null : NailedMapLook.Current;
            if (map == null || !NavigatorMapControls.TryGetLine(map, out string key, out string line))
            {
                // The game clears its text each frame nothing is pointed at, and the hints with it (LookControlLines).
                NailedMapLook.Shown = false;
                return;
            }
            NailedMapLook.Shown = true;
            MapLookTextPlacementPatch.ShowHint(__instance.lookUI, map.transform, key, line);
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
            if (DockingSketches.IsDockingChart(map))
            {
                // The First Officer draws it when there is something to draw: nothing to ask for.
                line = DockingSketches.TaskFor(map) != null ? "being drawn" : null;
                return line != null;
            }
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
