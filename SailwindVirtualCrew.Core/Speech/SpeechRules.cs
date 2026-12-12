using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The director's rules about what may be said when (docs/CrewLinesCatalogue.md section 15), as pure functions so
    /// they are unit tested.
    /// </summary>
    public static class SpeechRules
    {
        /// <summary>The section an alarm uses: it interrupts every line in progress and ignores every limit.</summary>
        public const string CollisionKey = "bark.lookout.collision";

        /// <summary>
        /// During a panic (All Hands on Deck) only alarms, orders and their acknowledgements are spoken: job barks,
        /// failures, the lookout's and the pilot's calls, and the panic call itself. Chat, remarks and moods wait.
        /// </summary>
        public static bool AllowedDuringPanic(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (key == "ack" || key == "preempted" || key == "react.panic" || key == "react.panic.reply"
                || key == "react.player_overboard" || key == "react.player_overboard.reply"
                || key == "react.player_rescued" || key == "react.player_rescued.reply"
                || key == "react.swim_overdue" || key == "react.swim_overdue.reply")
                return true;
            if (Starts(key, "fail.") || Starts(key, "bark."))
                return true;
            return false;
        }

        /// <summary>Whether <paramref name="key"/> is an alarm (it cuts in over anything being said).</summary>
        public static bool IsAlarm(string key) => key == CollisionKey;

        /// <summary>
        /// Whether the player sees a crewman's words: a speaker below decks is silent to a player on deck, and the
        /// reverse. Either side unknown (ashore, no deck reading) counts as the same deck.
        /// </summary>
        public static bool SameDeck(bool? speakerBelow, bool? playerBelow) =>
            !speakerBelow.HasValue || !playerBelow.HasValue || speakerBelow.Value == playerBelow.Value;

        private static bool Starts(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);
    }
}
