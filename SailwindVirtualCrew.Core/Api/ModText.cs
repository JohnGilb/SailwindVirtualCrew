using System.Text;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Text from other mods, made fit to show. Not for other mods: public only because the plugin is another assembly.</summary>
    public static class ModText
    {
        public const int LongestName = 40;

        /// <summary>
        /// A name on one line: no tags (some of our text takes them), line breaks as spaces, and no longer than
        /// <see cref="LongestName"/>. Null for nothing usable.
        /// </summary>
        public static string Name(string given)
        {
            if (string.IsNullOrWhiteSpace(given))
                return null;
            var clean = new StringBuilder(LongestName);
            bool gap = false;
            foreach (char c in given)
            {
                if (c == '<' || c == '>')
                    continue;
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    gap = clean.Length > 0;
                    continue;
                }
                if (clean.Length + (gap ? 2 : 1) > LongestName)
                    break;
                if (gap)
                    clean.Append(' ');
                gap = false;
                clean.Append(c);
            }
            if (clean.Length > 0 && char.IsHighSurrogate(clean[clean.Length - 1]))
                clean.Length--; // half a character
            return clean.Length == 0 ? null : clean.ToString();
        }
    }
}
