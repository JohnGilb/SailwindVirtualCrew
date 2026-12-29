using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What a sailor calls a mooring line ("port bow line"). The game's own names for them are its scene objects'
    /// ("mooring_rope_front_left (1)"), and differ from ship to ship.
    /// </summary>
    public static class MooringLineNames
    {
        private static readonly string[] Bow = { "front", "bow", "fore", "forward" };
        private static readonly string[] Stern = { "back", "stern", "rear", "aft" };
        private static readonly string[] Middle = { "mid", "middle", "center", "centre" };

        /// <param name="objectName">The scene object's name: which end of the ship, when it says.</param>
        /// <param name="side">"port" or "starboard", from where its fairlead is; null when that isn't known.</param>
        public static string Spoken(string objectName, string side)
        {
            var words = Words(objectName);
            string end = words.Any(w => Is(w, Bow)) ? "bow" : words.Any(w => Is(w, Stern)) ? "stern"
                : words.Any(w => Is(w, Middle)) ? "midships" : null;
            string sideWord = side != null ? side.ToLowerInvariant()
                : words.Any(w => Is(w, "left")) ? "port" : words.Any(w => Is(w, "right")) ? "starboard" : null;
            var parts = new[] { sideWord, end, sideWord == null && end == null ? "mooring" : null, "line" };
            return string.Join(" ", parts.Where(p => p != null).ToArray());
        }

        private static bool Is(string word, params string[] any) => Array.IndexOf(any, word) >= 0;

        // "mooring_ropeFrontLeft (1)": mooring, rope, front, left.
        private static List<string> Words(string name)
        {
            var words = new List<string>();
            string word = "";
            foreach (char c in name ?? "")
            {
                if (!char.IsLetter(c) || char.IsUpper(c) && word.Length > 0 && char.IsLower(word[word.Length - 1]))
                {
                    if (word.Length > 0) words.Add(word.ToLowerInvariant());
                    word = "";
                }
                if (char.IsLetter(c)) word += c;
            }
            if (word.Length > 0) words.Add(word.ToLowerInvariant());
            return words;
        }
    }
}
