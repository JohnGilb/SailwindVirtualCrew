using BepInEx.Configuration;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal static class WindowLayoutUtility
    {
        private const float VisibleEdge = 40f;

        private const float FreeMouseHoldSeconds = 0.33f;

        private static bool _crewKeyHeld;
        private static bool _crewKeyFreedMouse;
        private static bool _crewKeyLayerWasVisible;
        private static float _crewKeyDownTime;
        private static bool _modLayerVisible;

        // The game's trade book and mission list are world-space; the mod's windows are a screen overlay drawn over
        // them and in the way of their buttons. While one is open (at the trader or from the Supercargo window) the
        // windows step aside, and come back when it closes.
        internal static bool ModLayerVisible => _modLayerVisible && !GameTradeUiOpen;

        internal static bool GameTradeUiOpen =>
            (EconomyUI.instance && EconomyUI.instance.uiActive) || GameState.inPortMissionList;

        // Stored in the BepInEx config so the lock survives restarting the game and loading a save.
        internal static bool WindowPositionsLocked =>
            Plugin.LockWindowPositions != null && Plugin.LockWindowPositions.Value;

        internal static void SetWindowPositionsLocked(bool locked)
        {
            if (Plugin.LockWindowPositions != null)
                Plugin.LockWindowPositions.Value = locked;
        }

        // The game is paused, or the shipyard's own screen is up: the key is most likely meant for something else there.
        private static bool InMenu =>
            (Plugin.CrewWindowKeyInMenus == null || !Plugin.CrewWindowKeyInMenus.Value)
            && (PlayClock.Paused || GameState.currentShipyard != null);

        // Tap B: show the windows, or hide them (and end free mouse) if already shown.
        // Hold B: show the windows if needed and free the mouse, keeping the windows up on release.
        internal static void TickCrewWindowKey()
        {
            KeyboardShortcut shortcut = Plugin.ToggleCrewWindow.Value;

            if (!_crewKeyHeld)
            {
                // The trade book / mission list owns the cursor (its buttons are clicked through the game's cursor
                // pointer): releasing free mouse here would lock the cursor with the book still open and unclickable.
                // The windows are hidden meanwhile anyway and come back when it closes.
                if (!shortcut.IsDown() || Input.GetMouseButton(0) || TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys
                    || GameTradeUiOpen || InMenu)
                    return;

                _crewKeyHeld = true;
                _crewKeyFreedMouse = false;
                _crewKeyDownTime = Time.unscaledTime;
                _crewKeyLayerWasVisible = _modLayerVisible;
                _modLayerVisible = true;
                return;
            }

            if (Input.GetKey(shortcut.MainKey))
            {
                if (!_crewKeyFreedMouse && Time.unscaledTime - _crewKeyDownTime >= FreeMouseHoldSeconds)
                {
                    _crewKeyFreedMouse = true;
                    FreeMouseMode.Enable();
                }
                return;
            }

            _crewKeyHeld = false;
            if (_crewKeyLayerWasVisible && !_crewKeyFreedMouse && !GameTradeUiOpen)
            {
                _modLayerVisible = false;
                FreeMouseMode.Disable();
            }
        }

        internal static void ClampToScreen(ref Rect rect)
        {
            float minX = Mathf.Min(0f, Screen.width - rect.width);
            float maxX = Mathf.Max(0f, Screen.width - VisibleEdge);
            float minY = 0f;
            float maxY = Mathf.Max(0f, Screen.height - VisibleEdge);

            rect.x = Mathf.Clamp(rect.x, minX, maxX);
            rect.y = Mathf.Clamp(rect.y, minY, maxY);
        }
    }
}
