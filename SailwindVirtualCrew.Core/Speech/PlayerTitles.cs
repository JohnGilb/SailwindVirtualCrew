using System;
using System.Collections.Generic;
using System.Text;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What people call the player, from a plain-text file the player edits: a <c>[Formal]</c> and an <c>[Informal]</c>
    /// section, one title per line, <c>#</c> comments. The crew use both; everyone else (a port's citizens, recruits not
    /// hired yet) only the formal ones. With nothing to choose from it is <see cref="Default"/>. Reading never throws: what
    /// can't be read is skipped with a <see cref="LineWarning"/>.
    /// <para>The lines files say "Captain" with a capital wherever they mean the player; <see cref="Address"/> puts the
    /// title in its place. A small "captain" is left alone: some other ship's.</para>
    /// </summary>
    public sealed class PlayerTitles
    {
        public const string Default = "Captain";

        /// <summary>The file as first written for the player.</summary>
        public const string DefaultText =
            "# What people call you.\n" +
            "#\n" +
            "# One title per line, under [Formal] or [Informal]. Add, change or remove any of them.\n" +
            "# - Your crew use titles from both sections. Everyone else (townspeople, sailors looking for work) uses only\n" +
            "#   the formal ones.\n" +
            "# - With more than one to choose from, each line said picks one at random. List a title twice to hear it more.\n" +
            "# - A section left empty isn't used. With none left at all, you are \"Captain\".\n" +
            "# - Lines starting with # are ignored. Changes take effect the next time the game starts. Delete this file to\n" +
            "#   get the original back.\n" +
            "\n" +
            "[Formal]\n" +
            "Captain\n" +
            "Commander\n" +
            "Master Mariner\n" +
            "\n" +
            "[Informal]\n" +
            "Skipper\n";

        private readonly List<string> _formal = new List<string>();
        private readonly List<string> _informal = new List<string>();
        private readonly List<LineWarning> _warnings = new List<LineWarning>();

        public IReadOnlyList<string> Formal => _formal;
        public IReadOnlyList<string> Informal => _informal;
        public IReadOnlyList<LineWarning> Warnings => _warnings;

        public static PlayerTitles Parse(string text, string source = "titles")
        {
            var titles = new PlayerTitles();
            List<string> section = null;
            var lines = (text ?? "").TrimStart('\uFEFF').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i].Trim();
                if (ln.Length == 0 || ln[0] == '#')
                    continue;
                // A heading that lost its brackets is still a heading, not a title.
                string heading = ln.Trim('[', ']', ':', ' ');
                if (heading.Equals("Formal", StringComparison.OrdinalIgnoreCase))
                    section = titles._formal;
                else if (heading.Equals("Informal", StringComparison.OrdinalIgnoreCase))
                    section = titles._informal;
                else if (ln[0] == '[')
                {
                    section = null;
                    titles.Warn(source, i + 1, "unknown section " + ln + ": only [Formal] and [Informal] are used");
                }
                else if (section == null)
                    titles.Warn(source, i + 1, "\"" + ln + "\" is under neither [Formal] nor [Informal]");
                else if (ln.IndexOfAny(new[] { '{', '}' }) >= 0)
                    titles.Warn(source, i + 1, "a title can't have { or } in it");
                else
                    section.Add(ln);
            }
            return titles;
        }

        private void Warn(string source, int line, string message) => _warnings.Add(new LineWarning(source, line, message));

        /// <summary>
        /// A title at random, each as likely as another. <paramref name="formal"/>: only from the formal ones. The random
        /// number is drawn only when there is a choice.
        /// </summary>
        public string Pick(IRandom random, bool formal)
        {
            int informal = formal ? 0 : _informal.Count;
            int n = _formal.Count + informal;
            if (n == 0)
                return Default;
            int i = n == 1 || random == null ? 0 : Math.Min(n - 1, (int)(random.NextDouble() * n));
            return i < _formal.Count ? _formal[i] : _informal[i - _formal.Count];
        }

        /// <summary>Whether <paramref name="text"/> has the player's title in it.</summary>
        public static bool IsIn(string text) => Find(text, 0) >= 0;

        /// <summary><paramref name="text"/> with <paramref name="title"/> for each "Captain" ("Captain's" too, not "Captains").</summary>
        public static string Address(string text, string title)
        {
            int at = Find(text, 0);
            if (at < 0 || title == Default)
                return text;
            var sb = new StringBuilder(text.Length + title.Length);
            int from = 0;
            for (; at >= 0; at = Find(text, from))
            {
                sb.Append(text, from, at - from).Append(title);
                from = at + Default.Length;
            }
            return sb.Append(text, from, text.Length - from).ToString();
        }

        // The next "Captain" that is a word of its own.
        private static int Find(string text, int from)
        {
            if (text == null)
                return -1;
            for (int at = text.IndexOf(Default, from, StringComparison.Ordinal); at >= 0; at = text.IndexOf(Default, at + 1, StringComparison.Ordinal))
            {
                int end = at + Default.Length;
                if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                    return at;
            }
            return -1;
        }
    }
}
