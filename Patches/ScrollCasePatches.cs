using System;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // The navigator's scroll case (docs/NavigatorMaps.md 13): a charting kit item that is smaller, holds charts and
    // can be nailed down. Everything here leaves other items alone.

    /// <summary>The game sets an item's scale every frame: a case's is three quarters, its physical body's too.</summary>
    [HarmonyPatch(typeof(ItemRigidbody), "LateUpdate")]
    internal static class ScrollCaseSizePatch
    {
        private static void Postfix(ItemRigidbody __instance, ShipItem ___item, Transform ___currentInventorySlot)
        {
            // In a slot or a crate its inventory scale does it.
            if (!(___item is ShipItemInkSet) || ___currentInventorySlot || __instance.inStove || !ScrollCaseService.CaseOf(___item))
                return;
            __instance.transform.localScale = Vector3.one * ScrollCaseRules.Scale;
            ___item.transform.localScale = Vector3.one * ScrollCaseRules.Scale;
        }
    }

    /// <summary>The game saves a case's charts as loose items; the mod's save says which case they are in.</summary>
    [HarmonyPatch(typeof(SaveablePrefab), "PrepareSaveData")]
    internal static class ScrollCaseContentsSavePatch
    {
        private static void Postfix(SaveablePrefab __instance, SavePrefabData __result)
        {
            if (__instance.currentCrateId != 0 && __result != null && ScrollCaseService.Instance?.IsCase(__instance.currentCrateId) == true)
                __result.crateId = 0;
        }
    }

    /// <summary>Only charts go in, and only while there is room, whoever puts them there.</summary>
    [HarmonyPatch(typeof(CrateInventory), "InsertItem")]
    internal static class ScrollCaseInsertPatch
    {
        private static bool Prefix(CrateInventory __instance, ShipItem item)
        {
            var box = ScrollCaseService.CaseOf(__instance);
            return !box || box.Takes(item);
        }

        private static void Postfix(CrateInventory __instance, ShipItem item)
        {
            var box = ScrollCaseService.CaseOf(__instance);
            if (box && __instance.containedItems.Contains(item))
                box.OnInserted(item);
        }
    }

    [HarmonyPatch(typeof(CrateInventory), "WithdrawItem")]
    internal static class ScrollCaseWithdrawPatch
    {
        private static void Postfix(CrateInventory __instance, ShipItem item)
        {
            var box = ScrollCaseService.CaseOf(__instance);
            if (box) box.OnWithdrawn(item);
        }
    }

    [HarmonyPatch(typeof(CrateInventoryUI), "GetCrateDimensions")]
    internal static class ScrollCaseSlotsPatch
    {
        private static void Postfix(CrateInventoryUI __instance, ref Vector2 __result)
        {
            if (ScrollCaseService.CaseOf(__instance.currentCrate))
                __result = new Vector2(ScrollCaseRules.Columns, ScrollCaseRules.Rows);
        }
    }

    /// <summary>Anything but a chart put to an open case's slot stays in hand.</summary>
    [HarmonyPatch(typeof(CrateInventoryButton), "OnActivate", typeof(GoPointer))]
    internal static class ScrollCaseSlotClickPatch
    {
        private static bool Prefix(GoPointer activatingPointer)
        {
            var held = activatingPointer.GetHeldItem();
            var box = held ? ScrollCaseService.CaseOf(CrateInventoryUI.instance.currentCrate) : null;
            if (!box || box.Takes(held as ShipItem))
                return true;
            NotificationUi.instance?.ShowNotification(box.IsFull ? "The scroll case is full." : "Only a navigator's charts go in here.");
            return false;
        }
    }

    /// <summary>A held chart can be put to a case.</summary>
    [HarmonyPatch(typeof(ShipItem), "AllowOnItemClick")]
    internal static class ScrollCaseAllowChartPatch
    {
        private static void Postfix(ShipItem __instance, GoPointerButton lookedAtButton, ref bool __result)
        {
            if (!__result && __instance is ShipItemFoldable && lookedAtButton is ShipItemInkSet
                && ScrollCaseService.CaseOf(lookedAtButton) && NavigatorMapService.MapOf(__instance))
                __result = true;
        }
    }

    /// <summary>A held case is no charting kit: it can't ink a map.</summary>
    [HarmonyPatch(typeof(ShipItemInkSet), "AllowOnItemClick")]
    internal static class ScrollCaseNoInkPatch
    {
        private static void Postfix(ShipItemInkSet __instance, ref bool __result)
        {
            if (__result && ScrollCaseService.CaseOf(__instance))
                __result = false;
        }
    }

    [HarmonyPatch(typeof(ShipItem), "OnItemClick")]
    internal static class ScrollCaseStowPatch
    {
        private static bool Prefix(ShipItem __instance, PickupableItem heldItem, ref bool __result)
        {
            var box = __instance is ShipItemInkSet ? ScrollCaseService.CaseOf(__instance) : null;
            if (!box)
                return true;
            box.Stow(heldItem);
            __result = false; // dropped already, if it went in
            return false;
        }
    }

    /// <summary>The activate key on a case that is set down opens it, as it does a crate.</summary>
    [HarmonyPatch(typeof(ShipItem), "OnAltActivate", new Type[0])]
    internal static class ScrollCaseOpenPatch
    {
        private static void Postfix(ShipItem __instance)
        {
            var box = __instance is ShipItemInkSet && __instance.sold && !__instance.held ? ScrollCaseService.CaseOf(__instance) : null;
            if (box) box.Open();
        }
    }

    [HarmonyPatch(typeof(ShipItem), "OnPickup")]
    internal static class ScrollCasePickupPatch
    {
        private static void Postfix(ShipItem __instance)
        {
            var box = __instance is ShipItemInkSet ? ScrollCaseService.CaseOf(__instance) : null;
            if (box && box.IsOpen)
                CrateInventoryUI.instance.HideInventory(playSound: true);
        }
    }

    /// <summary>The hammer nails big items and wall hangings: a case too.</summary>
    [HarmonyPatch(typeof(ShipItemHammer), "CanNail")]
    internal static class ScrollCaseNailPatch
    {
        private static void Postfix(ShipItem item, ref bool __result)
        {
            if (!__result && item is ShipItemInkSet && item.sold && ScrollCaseService.CaseOf(item))
                __result = true;
        }
    }

    /// <summary>The game lets few nailed items be pointed at with empty hands (crates, barrels, beds): a case too.</summary>
    [HarmonyPatch(typeof(GoPointer), "DoRaycast")]
    internal static class ScrollCaseNailedLookPatch
    {
        private static void Postfix(GoPointer __instance, RaycastHit ___hit, ref GoPointerButton ___pointedAtButton, ref float ___currentLookDistance)
        {
            if (___pointedAtButton || __instance.GetHeldItem() || GameState.inCursorMenu || GameState.sleeping || GameState.inBed || BoatCamera.on
                || !___hit.collider)
                return;
            var item = ___hit.collider.GetComponent<ShipItemInkSet>();
            if (!item || !item.nailed || item.unclickable || !ScrollCaseService.CaseOf(item))
                return;
            ___pointedAtButton = item;
            item.Look(__instance);
            ___currentLookDistance = ___hit.distance;
        }
    }

    /// <summary>A click on a nailed case, which the game can't pick up, takes its closest chart.</summary>
    [HarmonyPatch(typeof(GoPointer), "LateUpdate")]
    internal static class ScrollCaseTakePatch
    {
        private static void Postfix(GoPointer __instance)
        {
            if (!__instance.MainButtonDown() || BoatCamera.on || __instance.GetHeldItem())
                return;
            var item = __instance.GetPointedAtItem();
            var box = item && item.nailed ? ScrollCaseService.CaseOf(item) : null;
            if (box) box.TakeClosest(__instance);
        }
    }

    /// <summary>The rename key on a case that is looked at with empty hands asks what to call it.</summary>
    [HarmonyPatch(typeof(GoPointer), "LateUpdate")]
    internal static class ScrollCaseRenamePatch
    {
        private static void Postfix(GoPointer __instance)
        {
            if (__instance.type != GoPointer.PointerType.crosshairMouse || !ScrollCaseNameDialog.KeyDown || BoatCamera.on || __instance.GetHeldItem())
                return;
            var box = ScrollCaseService.CaseOf(__instance.GetPointedAtItem());
            if (box) ScrollCaseNameDialog.OpenFor(box);
        }
    }

    /// <summary>Pointing at a chart in an open case shows its name; the game's slots have none (placed by <see cref="MapLookTextPlacementPatch"/>).</summary>
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    internal static class ScrollCaseSlotNamePatch
    {
        private static readonly AccessTools.FieldRef<CrateInventoryButton, ShipItem> ItemIn = AccessTools.FieldRefAccess<CrateInventoryButton, ShipItem>("currentItem");
        private static readonly AccessTools.FieldRef<LookUI, TextMesh> HintText = AccessTools.FieldRefAccess<LookUI, TextMesh>("hintText");

        /// <summary>The chart in the open case's slot this button is, or null.</summary>
        internal static ShipItem ChartIn(GoPointerButton button)
        {
            var slot = button as CrateInventoryButton;
            if (!slot || !CrateInventoryUI.instance || !ScrollCaseService.CaseOf(CrateInventoryUI.instance.currentCrate))
                return null;
            var chart = ItemIn(slot);
            return chart && !chart.held ? chart : null;
        }

        private static void Postfix(LookUI __instance, GoPointerButton button)
        {
            if (!Settings.hintTextEnabled)
                return;
            var chart = ChartIn(button);
            if (!chart)
                return;
            // The pointer may come straight from the case, whose lines ("pick up", "open") would stay.
            __instance.ClearText();
            HintText(__instance).text = chart.description;
        }
    }

    /// <summary>What a click and the activate key do to a case, on the game's own two control lines.</summary>
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    internal static class ScrollCaseLookTextPatch
    {
        private static readonly AccessTools.FieldRef<LookUI, TextMesh> ControlsText = AccessTools.FieldRefAccess<LookUI, TextMesh>("controlsText");
        private static readonly AccessTools.FieldRef<LookUI, GoPointer> Pointer = AccessTools.FieldRefAccess<LookUI, GoPointer>("pointer");
        private static readonly Action<LookUI> ShowLeft = AccessTools.MethodDelegate<Action<LookUI>>(AccessTools.Method(typeof(LookUI), "ShowLicon"));
        private static readonly Action<LookUI> ShowRight = AccessTools.MethodDelegate<Action<LookUI>>(AccessTools.Method(typeof(LookUI), "ShowRicon"));
        private static readonly Action<LookUI> HideIcons = AccessTools.MethodDelegate<Action<LookUI>>(AccessTools.Method(typeof(LookUI), "HideIcons"));

        private static void Postfix(LookUI __instance, GoPointerButton button)
        {
            var box = button is ShipItemInkSet && Settings.controlsTextEnabled ? ScrollCaseService.CaseOf(button) : null;
            if (!box)
                return;
            var pointer = Pointer(__instance);
            var held = pointer ? pointer.GetHeldItem() : null;
            string left = null, right = null;
            if (held)
            {
                if (!NavigatorMapService.MapOf(held))
                    return; // a hammer: the game says "lock"
                left = box.IsFull ? null : "put chart in";
            }
            else
            {
                left = !box.Item.nailed ? "pick up" : box.Inventory.containedItems.Count > 0 ? "take closest chart" : null;
                right = "open";
            }
            HideIcons(__instance);
            if (left != null) ShowLeft(__instance);
            if (right != null) ShowRight(__instance);
            ControlsText(__instance).text = left == null && right == null ? "" : left + "\n" + right;
            if (!held && ScrollCaseNameDialog.KeyName != null)
                LookControlLines.Append(__instance, ControlsText(__instance), ScrollCaseNameDialog.KeyName, "rename");
        }
    }
}
