using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Names for islands with no port (docs/NavigatorMaps.md section 5.6). The game names only port islands; every
    /// island's GameObject carries the developers' working name instead, "island &lt;index&gt; [A|E|M|Lagoon]
    /// (&lt;name&gt;)", e.g. "island 5 A (clear mind)" or "island 30 rock of despair". This turns that into "Clear
    /// Mind" and "Rock of Despair", and gives the region token. Port islands should keep their port's name.
    /// </summary>
    public static class IslandNames
    {
        private static readonly Regex Working = new Regex(@"^\s*island\s+(-?\d+)\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly HashSet<string> Regions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A", "E", "M", "Lagoon" };
        private static readonly HashSet<string> SmallWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "of", "the", "and", "a", "an", "in", "on" };

        /// <summary>
        /// The bed of Fire Fish Lagoon, "island 26 lagoon parent terrain (-1)": pieces of land the game never named,
        /// scattered over kilometres. The name is ours.
        /// </summary>
        public const string ScatteredLandName = "Misty Fragments";

        /// <summary>
        /// Names of ours for game islands the developers left unnamed, by island index. 36 is the lighthouse with the
        /// green flame. Used only while the working name has none, so a name the game adds later wins.
        /// </summary>
        private static readonly Dictionary<int, string> OurNames = new Dictionary<int, string> { { 36, "Spectral Isle" } };

        public static bool IsScatteredLand(string workingName) =>
            workingName != null && workingName.IndexOf("lagoon parent terrain", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// The display name in a working name, or null when it has none ("island 42"). <paramref name="region"/> gets
        /// the region token (A, E, M, Lagoon) or null; <paramref name="index"/> the island index, or -1.
        /// </summary>
        public static string Parse(string workingName, out string region, out int index)
        {
            region = null;
            index = -1;
            if (string.IsNullOrEmpty(workingName))
                return null;
            var m = Working.Match(workingName);
            if (!m.Success)
                return null;
            int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
            string rest = m.Groups[2].Value.Trim();

            // The region token, when the first word is one.
            int space = rest.IndexOfAny(new[] { ' ', '(' });
            string first = space < 0 ? rest : rest.Substring(0, space);
            if (first.Length > 0 && Regions.Contains(first))
            {
                region = first.Length == 1 ? first.ToUpperInvariant() : "Lagoon";
                rest = rest.Substring(first.Length).Trim();
            }

            if (IsScatteredLand(workingName))
                return ScatteredLandName;

            // The parenthesised name, else the rest.
            int open = rest.IndexOf('(');
            int close = open >= 0 ? rest.IndexOf(')', open + 1) : -1;
            string name = open >= 0 && close > open ? rest.Substring(open + 1, close - open - 1) : open >= 0 ? rest.Substring(0, open) : rest;
            name = name.Trim();
            if (name.Length == 0)
            {
                // The bracket held no name; fall back to what precedes it.
                name = open > 0 ? rest.Substring(0, open).Trim() : "";
            }
            if (name.Length == 0 || IsNumber(name))
                return OurNames.TryGetValue(index, out string ours) ? ours : null;
            return TitleCase(SplitCamel(name));
        }

        public static string Parse(string workingName) => Parse(workingName, out _, out _);

        // ------------------------------------------------------------------ islands added by mods

        /// <summary>
        /// The island key every Terra Incognita island shared before they were keyed by name (their island index is
        /// the loading scene's, 0). Saves may still hold records under it; they belong to no one island.
        /// </summary>
        public const string RetiredSharedKey = "scene:0";

        private static readonly Regex TerraIncognita = new Regex(@"^\s*terra incognita\s+([A-Za-z]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// The type of a Terra Incognita island from its GameObject name, as a name: "terra incognita VolcanicBay
        /// (route) #29" is "Volcanic Bay". Null for any other island. The mod gives its islands no names of their own.
        /// </summary>
        public static string TerraIncognitaType(string gameObjectName)
        {
            if (string.IsNullOrEmpty(gameObjectName))
                return null;
            var m = TerraIncognita.Match(gameObjectName);
            return m.Success ? TitleCase(SplitCamel(m.Groups[1].Value)) : null;
        }

        public static bool IsTerraIncognita(string gameObjectName) => TerraIncognitaType(gameObjectName) != null;

        /// <summary>The longest name the Captain may give an island, in characters as read (not UTF-16 units).</summary>
        public const int MaxGivenNameLength = 40;

        /// <summary>
        /// A name the Captain typed, made fit to keep: control characters dropped, runs of spaces made one, trimmed,
        /// and cut to <see cref="MaxGivenNameLength"/> characters (never inside one). Null when nothing is left.
        /// </summary>
        public static string CleanGivenName(string typed)
        {
            if (typed == null)
                return null;
            var sb = new StringBuilder(typed.Length);
            bool space = false;
            foreach (char c in typed)
            {
                if (char.IsWhiteSpace(c))
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (char.IsControl(c))
                    continue;
                if (space)
                    sb.Append(' ');
                space = false;
                sb.Append(c);
            }
            string name = sb.ToString();
            var info = new StringInfo(name);
            if (info.LengthInTextElements > MaxGivenNameLength)
                name = info.SubstringByTextElements(0, MaxGivenNameLength).TrimEnd();
            return name.Length > 0 ? name : null;
        }

        private static bool IsNumber(string s)
        {
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        }

        // "HappyBay" -> "Happy Bay".
        private static string SplitCamel(string s)
        {
            var sb = new StringBuilder(s.Length + 4);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (i > 0 && char.IsUpper(c) && char.IsLower(s[i - 1]))
                    sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string TitleCase(string s)
        {
            var words = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (i > 0 && SmallWords.Contains(w))
                    words[i] = w.ToLowerInvariant();
                else
                    words[i] = char.ToUpperInvariant(w[0]) + w.Substring(1);
            }
            return string.Join(" ", words);
        }
    }
}
