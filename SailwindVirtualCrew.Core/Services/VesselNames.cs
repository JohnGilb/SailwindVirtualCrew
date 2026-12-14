using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What a seaman calls a ship, from her scene object's name (docs/LookoutShipReport.md): "BOAT medi small (40)" is a
    /// cog, and so is the NPCs' "BOAT NPC medi small (120)" and Economy Overhaul's "BOAT medi small (40) (trader)".
    /// </summary>
    public static class VesselNames
    {
        public const string Unknown = "ship";

        private static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "dhow small", "dhow" },
            { "dhow medium", "sanbuq" },
            { "dhow large", "baghlah" },
            { "medi small", "cog" },
            { "medi medium", "brig" },
            { "junk small singleroof", "kakam" },
            { "junk medium", "junk" },
            { "junk large", "jong" },
            // The game's fishing boats.
            { "fishing dhow small", "fishing dhow" },
            // Modded hulls.
            { "Shroud Large", "clipper" },
            { "DNG Cutter", "dinghy cutter" },
        };

        private static readonly Regex Marks = new Regex(@"\((\d+|trader|clone|copy|fleet clone)\)", RegexOptions.IgnoreCase);
        private static readonly Regex Prefix = new Regex(@"^\s*(BOAT\s+)?(NPC\s+)?");
        private static readonly string[] Sizes = { "small", "medium", "large" };

        /// <summary>The ship's type in lower case, with no article: "brig". A hull with no name of its own reads size first.</summary>
        public static string Spoken(string objectName)
        {
            string bare = Prefix.Replace(Marks.Replace(objectName ?? "", " "), "");
            var words = bare.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (words.Count == 0)
                return Unknown;
            if (Types.TryGetValue(string.Join(" ", words.ToArray()), out string type))
                return type;
            int size = words.FindIndex(w => Sizes.Contains(w, StringComparer.OrdinalIgnoreCase));
            if (size > 0)
            {
                string word = words[size];
                words.RemoveAt(size);
                words.Insert(0, word);
            }
            return string.Join(" ", words.ToArray()).ToLowerInvariant();
        }

        /// <summary>"a brig", "an old junk".</summary>
        public static string WithArticle(string name) =>
            string.IsNullOrEmpty(name) ? "a " + Unknown : ("aeiou".IndexOf(char.ToLowerInvariant(name[0])) >= 0 ? "an " : "a ") + name;
    }
}
