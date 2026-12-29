using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What a crewman waiting for hire says about themselves (in-world hiring): their role's two stats, as
    /// advertised (true -1..+3, so often a little better than the truth), put into words instead of numbers.
    /// The words come from the lines files (<c>Lines/recruits.txt</c>), so players can reword them:
    /// <c>recruit.intro</c> (greeting, name and role), <c>recruit.ability.&lt;stat&gt;.&lt;level&gt;</c> (one clause per
    /// advertised stat: str dex con int wis cha, levels 1-8 as the game shows them), <c>recruit.join.good/.poor/.mixed</c> (what joins two
    /// clauses) and <c>recruit.terms</c> (their share). Each part is picked from the crewman's id, so the same recruit
    /// always says the same thing.
    /// </summary>
    public static class RecruitPitch
    {
        /// <summary>
        /// The first boasting tier: an advertised value of 6 or more is above anything true (5 at most), so the words
        /// turn superhuman from here.
        /// </summary>
        public const int BoastTier = 5;

        /// <summary>The highest tier: an advertised 8 (a true 5 talked up by 3), told in unbelievable, supernatural terms.</summary>
        public const int MaxTier = 7;

        /// <summary>The highest advertised level a lines section is written for (<see cref="MaxTier"/> + 1).</summary>
        public const int MaxLevel = MaxTier + 1;

        public const string IntroKey = "recruit.intro";
        public const string TermsKey = "recruit.terms";
        public const string HailKey = "recruit.hail";
        public const string JoinGoodKey = "recruit.join.good";
        public const string JoinPoorKey = "recruit.join.poor";
        public const string JoinMixedKey = "recruit.join.mixed";

        private static readonly string[] Qualities = { "poor", "fair", "decent", "good", "excellent", "unmatched", "superhuman", "legendary" };

        private static readonly Dictionary<string, string> StatNames = new Dictionary<string, string>
        {
            { "S", "Strength" }, { "D", "Dexterity" }, { "Co", "Constitution" },
            { "I", "Intelligence" }, { "W", "Wisdom" }, { "Ch", "Charisma" },
        };

        // Stat codes to the short names the lines use (as in conditions: str dex con int wis cha).
        private static readonly Dictionary<string, string> StatKeys = new Dictionary<string, string>
        {
            { "S", "str" }, { "D", "dex" }, { "Co", "con" }, { "I", "int" }, { "W", "wis" }, { "Ch", "cha" },
        };

        /// <summary>The tier of an advertised value: 0 (poor) for 1 or less, up to <see cref="MaxTier"/> for 8 or more.</summary>
        public static int Tier(int advertised) => Math.Max(0, Math.Min(MaxTier, advertised - 1));

        /// <summary>One word for an advertised value: poor, fair, decent, good, excellent, unmatched, superhuman, legendary.</summary>
        public static string Quality(int advertised) => Qualities[Tier(advertised)];

        /// <summary>A stat code's full name (Strength for S), or the code itself when unknown.</summary>
        public static string StatName(string code) =>
            code != null && StatNames.TryGetValue(code, out var name) ? name : code ?? "";

        /// <summary>
        /// The advertised value as the lines sections number it: the stat as the game shows it, 1 to
        /// <see cref="MaxLevel"/> (anything outside is clamped).
        /// </summary>
        public static int Level(int advertised) => Tier(advertised) + 1;

        /// <summary>The lines section for one stat at one advertised value, e.g. recruit.ability.str.4 for an advertised 4; null for an unknown code.</summary>
        public static string AbilityKey(string code, int advertised) =>
            code != null && StatKeys.TryGetValue(code, out var key) ? "recruit.ability." + key + "." + Level(advertised) : null;

        /// <summary>Every section the pitch and the hail can ask for (for the shipped-lines tests).</summary>
        public static IEnumerable<string> Keys()
        {
            yield return IntroKey;
            yield return TermsKey;
            yield return HailKey;
            yield return JoinGoodKey;
            yield return JoinPoorKey;
            yield return JoinMixedKey;
            foreach (var key in StatKeys.Values)
                for (int level = 1; level <= MaxLevel; level++)
                    yield return "recruit.ability." + key + "." + level;
        }

        /// <summary>The clause <paramref name="crewman"/> uses for one stat, or null for an unknown code or a missing section.</summary>
        public static string Phrase(LineLibrary lines, Crewman crewman, string code, int advertised) =>
            Pick(lines, AbilityKey(code, advertised), Context(crewman), crewman);

        /// <summary>"a Navigator".</summary>
        public static string WithArticle(string roleName) => Article(roleName) + " " + roleName;

        /// <summary>The role's two stats as words, e.g. "Strength: good, Dexterity: excellent".</summary>
        public static string QualityLine(Crewman crewman)
        {
            var parts = new List<string>();
            foreach (var code in StatCodes(crewman))
                parts.Add(StatName(code) + ": " + Quality(crewman.AdvertisedStat(code)));
            return string.Join(", ", parts.ToArray());
        }

        /// <summary>
        /// The tokens a recruit's lines can use, on top of the speaker's own facts (added here when
        /// <paramref name="ctx"/> has none): {role_name} ("First Officer"), {a_role} ("a First Officer") and {share}
        /// (the profit share in percent).
        /// </summary>
        public static LineContext Context(Crewman crewman, LineContext ctx = null)
        {
            ctx = ctx != null ? ctx.Clone() : new LineContext();
            if (crewman == null)
                return ctx;
            if (ctx.Get("name") == null)
                ctx = ctx.WithSpeaker(crewman, false);
            var role = crewman.RoleInfo;
            string roleName = role?.DisplayName ?? crewman.RoleId ?? "";
            ctx.Set("role_name", roleName).Set("a_role", WithArticle(roleName));
            if (role != null)
                ctx.Set("share", role.ProfitSharePercent);
            return ctx;
        }

        /// <summary>
        /// The whole pitch from <paramref name="lines"/>: intro, what they're good at (their role's stats in words) and
        /// what they ask for, as one paragraph. <paramref name="ctx"/> carries the speaker's facts (sex) and the port.
        /// Missing sections are left out; a missing intro falls back to their name and role.
        /// </summary>
        public static string Pitch(Crewman crewman, LineLibrary lines, LineContext ctx = null)
        {
            if (crewman == null)
                return "";
            ctx = Context(crewman, ctx);

            var clauses = new List<string>();
            var good = new List<bool>();
            foreach (var code in StatCodes(crewman))
            {
                int advertised = crewman.AdvertisedStat(code);
                string phrase = Pick(lines, AbilityKey(code, advertised), ctx, crewman);
                if (string.IsNullOrEmpty(phrase))
                    continue;
                clauses.Add(phrase);
                good.Add(Tier(advertised) >= 2);
            }

            string intro = Pick(lines, IntroKey, ctx, crewman) ?? crewman.Name + ", " + ctx.Get("a_role") + ".";
            string about = "";
            if (clauses.Count == 1)
                about = Sentence(clauses[0]);
            else if (clauses.Count >= 2)
            {
                bool mixed = good[0] != good[1];
                string joiner = Pick(lines, mixed ? JoinMixedKey : good[0] ? JoinGoodKey : JoinPoorKey, ctx, crewman)
                                ?? (mixed ? "but" : "and");
                about = Sentence(TrimEnd(clauses[0]) + ", " + Lower(joiner) + " " + Lower(clauses[1]));
            }
            string terms = Pick(lines, TermsKey, ctx, crewman);

            var pieces = new List<string> { intro };
            if (about.Length > 0) pieces.Add(about);
            if (!string.IsNullOrEmpty(terms)) pieces.Add(terms);
            return string.Join(" ", pieces.ToArray());
        }

        // The crewman's line for a section: picked from their id and the key, so it never changes for them.
        private static string Pick(LineLibrary lines, string key, LineContext ctx, Crewman crewman)
        {
            if (lines == null || key == null)
                return null;
            uint seed = StableHash((crewman?.Id ?? crewman?.Name ?? "") + "/" + key);
            return LinePicker.PickSeeded(lines, key, ctx, seed)?.Text;
        }

        /// <summary>Breaks <paramref name="text"/> into lines of at most <paramref name="width"/> characters at spaces.</summary>
        public static string Wrap(string text, int width)
        {
            if (string.IsNullOrEmpty(text) || width <= 0)
                return text ?? "";
            // A line break in the text stays one; each line is wrapped on its own.
            if (text.IndexOf('\n') >= 0)
            {
                var wrapped = new List<string>();
                foreach (var part in text.Split('\n'))
                    wrapped.Add(Wrap(part.TrimEnd('\r'), width));
                return string.Join("\n", wrapped.ToArray());
            }
            var lines = new List<string>();
            var line = "";
            foreach (var word in text.Split(' '))
            {
                if (word.Length == 0)
                    continue;
                if (line.Length > 0 && line.Length + 1 + word.Length > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                    line = line.Length == 0 ? word : line + " " + word;
            }
            if (line.Length > 0)
                lines.Add(line);
            return string.Join("\n", lines.ToArray());
        }

        private static string[] StatCodes(Crewman crewman) =>
            crewman?.RoleInfo?.PrimaryStats ?? new[] { "S", "D" };

        // A clause as a sentence: capitalised, ending in a full stop unless it already ends in . ! or ?
        private static string Sentence(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0) return s;
            s = char.ToUpperInvariant(s[0]) + s.Substring(1);
            char last = s[s.Length - 1];
            return last == '.' || last == '!' || last == '?' ? s : s + ".";
        }

        private static string TrimEnd(string s) => (s ?? "").Trim().TrimEnd('.', ',', ';');

        // Mid-sentence: lowercase the first letter, unless the first word is "I" (I, I'm, I've...).
        private static string Lower(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0 || !char.IsUpper(s[0])) return s;
            if (s[0] == 'I' && (s.Length == 1 || s[1] == ' ' || s[1] == '\'' || s[1] == '\u2019')) return s;
            return char.ToLowerInvariant(s[0]) + s.Substring(1);
        }

        private static string Article(string word) =>
            !string.IsNullOrEmpty(word) && "AEIOUaeiou".IndexOf(word[0]) >= 0 ? "an" : "a";

        // FNV-1a: string.GetHashCode is not stable between runtimes, and the pitch should be.
        private static uint StableHash(string s) => Core.StableHash.Fnv1a(s);
    }
}
