using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // Frees the cursor without opening the inventory, using the same switch the game's own menus use
    // (MouseLook.ToggleMouseLookAndCursor), so camera look and world clicks pause while it is on.
    //
    // Players also free the cursor the old way, by opening the inventory, and click the mod's windows over it. A
    // window button that starts a conversation (OpenConversation) closes the inventory and keeps the cursor free as
    // free mouse; free mouse then lasts through the conversation and after it, until the windows are hidden (B) or
    // the inventory is opened and closed again (InventoryKeyPatch).
    internal static class FreeMouseMode
    {
        private static bool _active;
        // Free mouse was lent to the conversation a window button opened, and comes back when it ends.
        private static bool _lent;

        public static bool IsActive => _active;

        /// <summary>The game's inventory (or its log or cargo pages) is open and holds the cursor.</summary>
        internal static bool InventoryOpen => PlayerNeedsUI.instance && PlayerNeedsUI.instance.IsActive();

        /// <summary>A game menu other than the inventory holds the cursor: a window button can't take it from there.</summary>
        internal static bool OtherMenuHoldsCursor => GameState.inCursorMenu && !_active && !InventoryOpen && !ConversationRules.AnyOpen;

        public static void Tick()
        {
            // A game menu (inventory, pause, map table, shipyard...) re-locked the cursor when it closed.
            if (_active && (Cursor.lockState == CursorLockMode.Locked || !GameState.inCursorMenu))
                _active = false;
        }

        public static void Enable()
        {
            // Leave the cursor alone while a game menu owns it; that menu will re-lock it on close.
            if (_active || GameState.inCursorMenu || GameState.currentlyLoading || GameState.inBed)
                return;

            _active = true;
            MouseLook.ToggleMouseLookAndCursor(newState: false);
        }

        public static void Disable()
        {
            _lent = false;
            if (!_active)
                return;

            _active = false;
            MouseLook.ToggleMouseLookAndCursor(newState: true);
        }

        /// <summary>
        /// For a window button that starts a conversation: closes the inventory if it is open, keeping the cursor
        /// free, and lends free mouse to the conversation <paramref name="open"/> starts, to have it back when the
        /// conversation ends. Returns what <paramref name="open"/> returned.
        /// </summary>
        internal static T OpenConversation<T>(Func<T> open)
        {
            if (InventoryOpen)
                TakeFromInventory();
            if (!_active)
                return open();

            // A conversation begins only when no menu has the cursor; free mouse steps aside for the moment it takes
            // to begin (the cursor itself stays free, and the conversation keeps it so).
            _active = false;
            GameState.inCursorMenu = false;
            T result;
            try
            {
                result = open();
            }
            finally
            {
                if (ConversationRules.AnyOpen)
                    _lent = true;
                else
                {
                    _active = true;
                    MouseLook.ToggleMouseLookAndCursor(newState: false);
                }
            }
            return result;
        }

        /// <summary>
        /// A conversation is giving the controls back: true if it had free mouse on loan, which is now on again (the
        /// cursor stays free). False when it had none, or a menu or a pause locked the cursor meanwhile.
        /// </summary>
        internal static bool ResumeAfterConversation()
        {
            if (!_lent)
                return false;
            _lent = false;
            if (Cursor.lockState == CursorLockMode.Locked || !GameState.playing || GameState.inBed)
                return false;
            _active = true;
            MouseLook.ToggleMouseLookAndCursor(newState: false);
            return true;
        }

        // Closes the inventory as its key would, but leaves the cursor free and makes it free mouse's.
        private static void TakeFromInventory()
        {
            var ui = PlayerNeedsUI.instance;
            try
            {
                Traverse.Create(ui).Field("active").SetValue(false);
                ui.SwitchToJustNeeds();
                MoveToClosed?.Invoke(ui, null);
            }
            catch (Exception e)
            {
                // Fall back on the game's own close, which re-locks the cursor; free mouse frees it again.
                CrewDebugLog.Warn("FreeMouse", "Couldn't close the inventory quietly: " + e.Message);
                ui.CloseNeedsUI();
                GameState.inCursorMenu = false;
            }
            _active = true;
            MouseLook.ToggleMouseLookAndCursor(newState: false);
        }

        private static readonly MethodInfo MoveToClosed = AccessTools.Method(typeof(PlayerNeedsUI), "MoveToClosedPosition");

        // The inventory key does nothing while another menu has the cursor, free mouse included. With free mouse on
        // (and no conversation open) it hands the cursor to the inventory instead; the inventory re-locks it on
        // closing, which ends free mouse.
        [HarmonyPatch(typeof(PlayerNeedsUI), "Update")]
        internal static class InventoryKeyPatch
        {
            private static void Prefix(PlayerNeedsUI __instance)
            {
                if (!_active || __instance.IsActive() || GameState.inBed || ConversationRules.AnyOpen
                    || (EconomyUI.instance && EconomyUI.instance.uiActive) || GameState.inPortMissionList
                    || (CurrencyExchangeUI.instance && CurrencyExchangeUI.instance.uiActive)
                    || !GameInput.GetKeyDown(InputName.Inventory))
                    return;
                _active = false;
                _lent = false;
                GameState.inCursorMenu = false;
            }
        }
    }
}
