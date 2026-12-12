using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public static class TextInputHotkeySuppressor
    {
        private static readonly HashSet<string> ActiveContexts = new HashSet<string>();
        private static readonly HashSet<string> TypingContexts = new HashSet<string>();

        // Typing can stop for a frame or two without the player meaning to stop (a window rebuild recreates its text
        // box, focus returns the next LateUpdate; script order can run a hotkey check before the window notices focus).
        // The mod's hotkeys stay quiet this long after the last frame anything was typed into.
        private const float TypingGraceSeconds = 0.5f;
        private static float _typingSeenAt = float.NegativeInfinity;

        /// <summary>The mod's own hotkeys stay quiet: a text box is focused (or just was), or a rename is open.</summary>
        public static bool ShouldSuppressFavoriteActionHotkeys => ActiveContexts.Count > 0 || TypingContexts.Count > 0
            || Time.unscaledTime - _typingSeenAt < TypingGraceSeconds;

        /// <summary>
        /// A text box has keyboard focus, so the game's own keys (movement, jump, inventory slots) are held back
        /// too (GameInputSuppressionPatches). Only while focused: an open but unfocused rename box leaves the
        /// player free to walk.
        /// </summary>
        public static bool IsTyping => TypingContexts.Count > 0;

        public static void SetActive(string context, bool active) => Set(ActiveContexts, context, active);

        /// <summary>Whether <paramref name="context"/> has a text box with keyboard focus.</summary>
        public static void SetTyping(string context, bool typing)
        {
            if (typing || TypingContexts.Contains(context ?? ""))
                _typingSeenAt = Time.unscaledTime;
            Set(TypingContexts, context, typing);
        }

        private static void Set(HashSet<string> set, string context, bool on)
        {
            if (string.IsNullOrEmpty(context))
                return;

            if (on)
                set.Add(context);
            else
                set.Remove(context);
        }
    }
}
